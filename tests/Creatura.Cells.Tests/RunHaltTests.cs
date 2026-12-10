using System.Net;
using System.Text;
using System.Text.Json;
using Creatura.Cli;
using Creatura.Seats;
using Creatura.Worlds;

namespace Creatura.Cells.Tests;

/// <summary>
/// A limited or owner-stopped run ends (T-CRE-26): the loop asks <see cref="IAgentExtension.Halt"/> at the tick's
/// start and again after the seat, a refusal made by <see cref="ModelClient"/> is sticky, and <c>creatura run</c>
/// with <c>--max-usd</c>, <c>--max-tokens</c> or <c>--stop-dir</c> writes one <c>control/halt</c> row and exits 3.
/// <c>creatura stop</c> writes and clears the marker.
/// </summary>
public sealed class RunHaltTests
{
    [Fact]
    public async Task TheLoopAsksHaltAtTickStartAndAfterTheSeatAndWritesOneRowAndNote()
    {
        // One observable log records the order: the tick-start check, the seat, then the check after the seat.
        var log = new List<string>();
        var extension = new SecondCallHalt(log);
        var agent = AgentCatalog.Make("bach", new AgentBuild(new RecordingPolicy(log), RestoreServiceDomain.Task, AgentOptions.With(extension), 1));

        var run = await agent.RunAsync(RestoreServiceDomain.NewWorld(), maxTicks: 5);

        // The first check (tick start) passed, the seat chose, and the second check (after the seat) ended the run:
        // not two checks at the tick's start, and not two before the seat.
        Assert.Equal(["halt", "seat", "halt"], log);
        Assert.Equal(2, extension.Calls);
        Assert.Equal(1, run.Ticks);
        var halts = run.Trace.Where(r => r.Level == "control" && r.Action == TraceText.Halt).ToList();
        Assert.Single(halts);
        Assert.Contains(run.Notes, n => n == "halt: run stopped by a limit or an owner stop");
    }

    [Fact]
    public async Task ModelClientHaltedIsStickyAndRunHaltReportsIt()
    {
        using var home = new TempHome();
        var handler = new StubHandler(StubHandler.Reply("{}", 10, 10));
        var client = new ModelClient(new HttpClient(handler), keys: _ => "test-key")
        {
            RetryDelay = TimeSpan.Zero,
            StopPath = home.Path,
        };
        OwnerStop.Write(home.Path, "maintenance", "ada", new DateTimeOffset(2026, 12, 7, 12, 30, 0, TimeSpan.Zero));

        var refused = await client.ChatAsync(Endpoint(), [new("user", "hello")], null, jsonMode: true, maxTokens: 10);

        Assert.True(refused.Failed);
        Assert.True(client.Halted);
        Assert.Contains("ada", client.HaltReason);
        Assert.Contains("maintenance", client.HaltReason);
        Assert.Empty(handler.Requests);

        // Removing the marker does not revive the same client: the halt is sticky.
        File.Delete(Path.Combine(home.Path, OwnerStop.FileName));
        Assert.True(client.Halted);

        var extension = new RunHaltExtension(client, stopPath: home.Path);
        Assert.True(extension.Halt(Context()));

        // And the client's halt is still reported on every later check.
        Assert.True(client.Halted);
        Assert.True(extension.Halt(Context()));
    }

    [Fact]
    public async Task MaxUsdStopsTheRunWritesLimitsSpentHaltedAndExitsThree()
    {
        // The stub reports half a million prompt and half a million completion tokens at 1 USD per million each,
        // so the first call spends exactly 1.00 USD and the second quote crosses a 1.00 USD ceiling.
        var handler = new StubHandler(StubHandler.Reply("{\"tool\":\"inspect-logs\",\"why\":\"work\"}", 500_000, 500_000));
        var client = Client(handler);
        var resolver = new SeatResolver(client, Catalog());

        var (code, text, error) = await Run(resolver, client, "--max-usd", "1.0");

        Assert.True(code == 3, error);
        Assert.Contains("limits:", text);
        Assert.Contains("spent:", text);
        Assert.Contains("halted:", text);
        Assert.Equal(1.0m, client.Meter.Usd);

        // The first call spent exactly the ceiling and the second was refused before the transport saw it, so the
        // limit is what stopped the run rather than a run that happened to end at equality.
        Assert.Single(handler.Requests);
        Assert.True(client.Halted);
        Assert.Contains("run limit", client.HaltReason);
        Assert.Contains("exceeds", client.HaltReason);
    }

    [Fact]
    public async Task MaxTokensStopsTheRunWritesLimitsSpentHaltedAndExitsThree()
    {
        // The first call reports 100,000 tokens, exactly the ceiling; the next quote can only cross it.
        var handler = new StubHandler(StubHandler.Reply("{\"tool\":\"inspect-logs\",\"why\":\"work\"}", 90_000, 10_000));
        var client = Client(handler);
        var resolver = new SeatResolver(client, Catalog());

        var (code, text, error) = await Run(resolver, client, "--max-tokens", "100000");

        Assert.True(code == 3, error);
        Assert.Contains("limits:", text);
        Assert.Contains("spent:", text);
        Assert.Contains("halted:", text);
        Assert.Equal(100_000L, client.Meter.Tokens);

        // The first call used exactly the ceiling and the second was refused before the transport saw it, so the
        // token limit is what stopped the run rather than a run that happened to end at equality.
        Assert.Single(handler.Requests);
        Assert.True(client.Halted);
        Assert.Contains("run limit", client.HaltReason);
        Assert.Contains("tokens", client.HaltReason);
    }

    [Fact]
    public async Task StopDirWrittenDuringTheRunIsDetectedAfterTheSeatAndExitsThree()
    {
        using var home = new TempHome();
        var handler = new StubHandler(
            StubHandler.Reply("{\"tool\":\"inspect-logs\",\"why\":\"work\"}", 100, 10),
            onFirstRequest: () => OwnerStop.Write(home.Path, "maintenance", "ada", DateTimeOffset.UtcNow));
        var client = Client(handler);
        var resolver = new SeatResolver(client, Catalog());

        // --trace so the halt row the loop recorded is printed, not hidden among the shown rows.
        var (code, text, error) = await Run(resolver, client, "--stop-dir", home.Path, "--trace");

        Assert.True(code == 3, error);
        Assert.Single(handler.Requests);

        // The loop recorded the control/halt row and the note, and both name the stop that ended the run.
        Assert.Contains(text.Split('\n'), line =>
            line.Contains("control", StringComparison.Ordinal)
            && line.Contains("halt", StringComparison.Ordinal)
            && line.Contains("run stopped by a limit or an owner stop", StringComparison.Ordinal));
        Assert.Contains("· halt: run stopped by a limit or an owner stop", text);
        Assert.Contains("maintenance", text);
        Assert.Contains("halted:", text);
    }

    [Fact]
    public async Task StopWritesAndClearsTheMarkerSoTheNextRunDoesNotStop()
    {
        using var home = new TempHome();
        var output = new StringWriter();
        var error = new StringWriter();

        Assert.Equal(0, RunCommand.Stop(["stop", home.Path, "--reason", "maintenance", "--owner", "ada"], output, error));
        var stop = OwnerStop.Read(home.Path);
        Assert.NotNull(stop);
        Assert.Equal("maintenance", stop.Reason);
        Assert.Equal("ada", stop.Owner);
        Assert.True(File.Exists(Path.Combine(home.Path, OwnerStop.FileName)));

        // While the marker is there, a run watching the directory stops with code 3.
        var (stopped, stoppedText, stoppedError) = await Run(null, null, "--stop-dir", home.Path);
        Assert.True(stopped == 3, stoppedError);
        Assert.Contains("halted:", stoppedText);
        Assert.Contains("maintenance", stoppedText);

        // --clear removes it, and the next run does not stop.
        Assert.Equal(0, RunCommand.Stop(["stop", home.Path, "--clear"], output, error));
        Assert.Null(OwnerStop.Read(home.Path));
        Assert.False(File.Exists(Path.Combine(home.Path, OwnerStop.FileName)));

        var (resumed, resumedText, resumedError) = await Run(null, null, "--stop-dir", home.Path);
        Assert.True(resumed == 0, resumedError);
        Assert.DoesNotContain("halted:", resumedText);
    }

    private static async Task<(int Code, string Out, string Err)> Run(SeatResolver? resolver, ModelClient? client, params string[] extra)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        string[] args = ["run", "--design", "bach", "--world", "restore", "--ticks", "6", .. extra];
        if (resolver is not null && client is not null) args = [.. args, "--seat", "model:stub"];
        var code = await RunCommand.Run(args, output, error, resolver, client);
        return (code, output.ToString(), error.ToString());
    }

    private static ModelClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler), keys: _ => "test-key") { RetryDelay = TimeSpan.Zero };

    private static ModelCatalog Catalog() =>
        new([Endpoint()], [], "test");

    private static ModelEndpoint Endpoint() =>
        new("stub", Provider.OpenAiCompatible, "https://stub.example", "stub", null, false, false, 1m, 1m);

    private static TickContext Context() => new()
    {
        Agent = "halt-test",
        World = RestoreServiceDomain.NewWorld(),
        Task = RestoreServiceDomain.Task,
        Tick = 1,
        MaxTicks = 5,
        Notes = [],
        Trace = [],
    };

    /// <summary>Asks to halt on the second check: the tick's first check passes and the one after the seat stops the run.</summary>
    private sealed class SecondCallHalt : IAgentExtension
    {
        private readonly List<string> _log;

        public SecondCallHalt(List<string> log) => _log = log;

        public int Calls { get; private set; }

        public string Name => "fake-halt";

        public bool Halt(TickContext context)
        {
            _log.Add("halt");
            return ++Calls >= 2;
        }
    }

    /// <summary>A seat that is observably asked: the planner's choice, logged between the loop's two halt checks.</summary>
    private sealed class RecordingPolicy : IPolicy
    {
        private readonly List<string> _log;
        private readonly PlannerPolicy _inner = new();

        public RecordingPolicy(List<string> log) => _log = log;

        public string Name => "recording";

        public Task<PolicySuggestion> NextAsync(PolicyContext context, CancellationToken cancellationToken = default)
        {
            _log.Add("seat");
            return _inner.NextAsync(context, cancellationToken);
        }
    }

    /// <summary>A stub transport: one OpenAI-compatible reply, and an optional side effect on the first request.</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly string _body;
        private readonly Action? _onFirstRequest;
        private int _sent;

        public StubHandler(string body, Action? onFirstRequest = null)
        {
            _body = body;
            _onFirstRequest = onFirstRequest;
        }

        public List<HttpRequestMessage> Requests { get; } = [];

        public static string Reply(string content, int promptTokens, int completionTokens) => JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content }, finish_reason = "stop" } },
            usage = new { prompt_tokens = promptTokens, completion_tokens = completionTokens },
        });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (_sent++ == 0) _onFirstRequest?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
