using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Creatura.AxiSlice;

namespace Creatura.Hosts.AgentFramework.Tests;

/// <summary>
/// AXI slice 1 against the Singular sample app (docs/design-axi.md, slice F): the four JSON shapes, the runner, the host's
/// agent events, the outcome and the command, and a round trip of every message type through tests/AxiSlice1/fixtures.
/// </summary>
public sealed class AxiSlice1 : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("axi-slice1-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "AxiSlice1", "fixtures");

    private static CapabilityCandidate SpecCandidate() => new("c1", "singular.sample", "agent-1");

    [Fact]
    public void CapabilityCandidateShape()
    {
        var candidate = Assert.Single(new SingularSampleApp().Candidates("agent-1"));

        var o = JsonNode.Parse(AxiJson.Line(candidate))!.AsObject();

        Assert.Equal(["agentId", "candidateId", "capability", "timestamp"], o.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("c1", (string?)o["candidateId"]);
        Assert.Equal("singular.sample", (string?)o["capability"]);
        Assert.Equal("agent-1", (string?)o["agentId"]);
        AssertIso8601((string?)o["timestamp"]);
    }

    [Fact]
    public async Task RunAsyncReturnsATaskProposalWithItsFourTopLevelKeys()
    {
        var runner = new AxiSlice1Runner();

        var proposal = await runner.RunAsync(SpecCandidate());

        var o = JsonNode.Parse(AxiJson.Line(proposal))!.AsObject();
        Assert.Equal(["candidateId", "proposal", "status", "taskId"], o.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("c1", (string?)o["candidateId"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)o["taskId"]));
        Assert.Equal("singular.sample", (string?)o["proposal"]!["capability"]);
        Assert.Equal("accepted", (string?)o["status"]);
    }

    [Fact]
    public async Task TheEventLogHasOneProposedAndOneOutcomePerCandidate()
    {
        var runner = new AxiSlice1Runner(agentId: "agent-1");
        var candidates = new[] { SpecCandidate(), new CapabilityCandidate("c2", "singular.sample", "agent-1") };

        foreach (var c in candidates) await runner.RunAsync(c);

        foreach (var c in candidates)
        {
            var mine = runner.Events.Where(e => e.CandidateId == c.CandidateId).ToList();
            Assert.Single(mine, e => e.Type == "task.proposed");
            Assert.Single(mine, e => e.Type == "task.outcome");
            Assert.Equal(2, mine.Count);
        }

        Assert.Equal(runner.Events.Count, runner.Events.Select(e => e.EventId).Distinct().Count());
        foreach (var e in runner.Events)
        {
            var o = JsonNode.Parse(AxiJson.Line(e))!.AsObject();
            Assert.False(string.IsNullOrWhiteSpace((string?)o["eventId"]));
            AssertIso8601((string?)o["timestamp"]);
            Assert.Equal("agent-1", (string?)o["agentId"]);
        }
    }

    [Fact]
    public async Task TheHostPublishesItsEventsWithTheConfiguredAgentToASubscriber()
    {
        var runner = new AxiSlice1Runner(agentId: "agent-7");
        var seen = new List<AgentEvent>();
        runner.Host.AgentEvent += seen.Add;

        await runner.RunAsync(new CapabilityCandidate("c1", "singular.sample", "agent-7"));

        Assert.Equal(["task.proposed", "task.outcome"], seen.Select(e => e.Type));
        Assert.All(seen, e => Assert.Equal("agent-7", e.AgentId));
    }

    [Fact]
    public async Task TheOutcomeIsAcceptedWithARationaleAndTheResult()
    {
        var runner = new AxiSlice1Runner();

        await runner.RunAsync(SpecCandidate());

        var o = JsonNode.Parse(AxiJson.Line(Assert.Single(runner.Outcomes)))!.AsObject();
        Assert.Equal(JsonValueKind.True, o["accepted"]!.GetValueKind());
        Assert.Equal(JsonValueKind.String, o["rationale"]!.GetValueKind());
        Assert.False(string.IsNullOrWhiteSpace((string?)o["rationale"]));
        Assert.Equal(5m, (decimal?)o["result"]);
    }

    [Theory]
    [InlineData("subtract", 7, 3, 4)]
    [InlineData("multiply", 6, 7, 42)]
    public async Task TheSingularAppDoesTheOperationTheProposalAsksFor(string operation, int a, int b, int expected)
    {
        var runner = new AxiSlice1Runner { ProposedTask = (operation, a, b) };

        await runner.RunAsync(SpecCandidate());

        Assert.Equal(expected, Assert.Single(runner.Outcomes).Result);
    }

    [Theory]
    [InlineData("c1", "singular.sample", "agent-2", "add", "offered to agent agent-2")]
    [InlineData("c1", "translation", "agent-1", "add", "offers no capability 'translation'")]
    [InlineData("c1", "singular.sample", "agent-1", "divide", "no operation 'divide'")]
    public async Task ACandidateTheHostMayNotRunIsRejectedWithItsReason(string id, string capability, string agent, string operation, string reason)
    {
        var runner = new AxiSlice1Runner { ProposedTask = (operation, 1, 1) };

        var proposal = await runner.RunAsync(new CapabilityCandidate(id, capability, agent));

        var outcome = Assert.Single(runner.Outcomes);
        Assert.Equal("rejected", proposal.Status);
        Assert.False(outcome.Accepted);
        Assert.Null(outcome.Result);
        Assert.Contains(reason, outcome.Rationale, StringComparison.Ordinal);
        Assert.Equal(["task.proposed", "task.outcome"], runner.Events.Select(e => e.Type));
        Assert.All(runner.Events, e => Assert.Equal("agent-1", e.AgentId));
    }

    [Fact]
    public async Task TheCommandPrintsSlice1CompleteAndWritesTheFinalOutcome()
    {
        var (stdout, stderr) = (new StringWriter(), new StringWriter());

        var code = await SliceOne.RunAsync(["--slice1", "--out", _dir], stdout, stderr);

        Assert.Equal(0, code);
        Assert.Equal("", stderr.ToString());
        Assert.Equal("Slice 1 complete", stdout.ToString().TrimEnd().Split('\n')[^1].TrimEnd('\r'));
        AssertFinalOutcome(_dir);
    }

    [Fact]
    public async Task TheCommandRejectsAnUnknownArgument()
    {
        var (stdout, stderr) = (new StringWriter(), new StringWriter());

        var code = await SliceOne.RunAsync(["--slice1", "--bogus"], stdout, stderr);

        Assert.Equal(2, code);
        Assert.Contains("--bogus", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSampleAsAProcessPrintsSlice1CompleteAndExitsZero()
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = _dir, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Axi.dll"));
        foreach (var a in new[] { "--slice1", "--out", _dir }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await p.WaitForExitAsync(timeout.Token);

        Assert.True(p.ExitCode == 0, await stderr);
        Assert.Contains("Slice 1 complete", await stdout, StringComparison.Ordinal);
        AssertFinalOutcome(_dir);
    }

    public static TheoryData<string> Fixtures() => new(Directory.GetFiles(FixtureDir, "*.json").Select(Path.GetFileName).Order(StringComparer.Ordinal)!);

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void EveryFixtureRoundTripsToTheSameJsonObject(string file)
    {
        var json = File.ReadAllText(Path.Combine(FixtureDir, file));
        var type = AxiJson.MessageTypes[file.Split('.')[0]];

        var message = AxiJson.Read(json, type);

        Assert.IsType(type, message);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(AxiJson.Line(message, type))), $"{file} did not round-trip: {AxiJson.Line(message, type)}");
    }

    [Fact]
    public void EveryMessageTypeHasAFixture()
    {
        var covered = Directory.GetFiles(FixtureDir, "*.json").Select(f => Path.GetFileName(f).Split('.')[0]).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(["agent-event", "capability-candidate", "outcome", "task-proposal"], AxiJson.MessageTypes.Keys.Order(StringComparer.Ordinal));
        Assert.All(AxiJson.MessageTypes.Keys, k => Assert.Contains(k, covered));
        Assert.All(covered, k => Assert.Contains(k, AxiJson.MessageTypes.Keys));
    }

    [Fact]
    public void TheSerializerAndAJsonObjectAgreeIgnoringPropertyOrder()
    {
        // The fixture comparison is by JSON object, not by text: the same message with its keys reordered still reads back equal.
        var reordered = """{"timestamp":"2026-11-30T09:00:00.000Z","agentId":"agent-1","capability":"singular.sample","candidateId":"c1"}""";

        var back = AxiJson.Read<CapabilityCandidate>(reordered);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(reordered), JsonNode.Parse(AxiJson.Line(back))));
    }

    [Theory]
    [InlineData("""{"candidateId":"c1","capability":"singular.sample","timestamp":"2026-11-30T09:00:00.000Z"}""", "agentId")]
    [InlineData("""{"candidateId":"","capability":"singular.sample","agentId":"agent-1","timestamp":"2026-11-30T09:00:00.000Z"}""", "candidateId")]
    [InlineData("""{"candidateId":"c1","capability":"singular.sample","agentId":"agent-1","timestamp":"yesterday"}""", "timestamp")]
    [InlineData("""{"candidateId":"c1","capability":"singular.sample","agentId":"agent-1","timestamp":"2026-11-30T09:00:00.000Z","extra":1}""", "extra")]
    [InlineData("""{"candidateId":null,"capability":"singular.sample","agentId":"agent-1","timestamp":"2026-11-30T09:00:00.000Z"}""", "candidateId")]
    public void AMalformedCandidateIsRefusedNamingTheField(string json, string field)
    {
        var e = Assert.ThrowsAny<JsonException>(() => AxiJson.Read<CapabilityCandidate>(json));

        Assert.Contains(field, e.Message + e.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void ADeeplyNestedMessageIsRefused()
    {
        var deep = """{"taskId":"t1","candidateId":"c1","status":"proposed","proposal":""" + new string('[', 64) + new string(']', 64) + "}";

        Assert.ThrowsAny<JsonException>(() => AxiJson.Read<TaskProposal>(deep));
    }

    [Fact]
    public void TheDesignDefinesTheShapesAndTheRun()
    {
        var doc = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "design-axi.md"));

        Assert.Contains("dotnet run --project samples/Axi -- --slice1", doc, StringComparison.Ordinal);
        foreach (var file in Directory.GetFiles(FixtureDir, "*.json").Where(f => !Path.GetFileName(f).Contains(".rejected", StringComparison.Ordinal) && !Path.GetFileName(f).Contains(".accepted", StringComparison.Ordinal)))
            Assert.Contains(File.ReadAllText(file).Trim(), doc, StringComparison.Ordinal);
    }

    private static void AssertFinalOutcome(string dir)
    {
        var o = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, SliceOne.OutcomeFile)))!.AsObject();
        Assert.Equal(JsonValueKind.True, o["accepted"]!.GetValueKind());
        Assert.False(string.IsNullOrWhiteSpace((string?)o["rationale"]));

        var events = File.ReadAllLines(Path.Combine(dir, SliceOne.EventsFile)).Select(l => AxiJson.Read<AgentEvent>(l)).ToList();
        Assert.Equal(["task.proposed", "task.outcome"], events.Select(e => e.Type));
        Assert.All(events, e => Assert.Equal("agent-1", e.AgentId));
    }

    private static void AssertIso8601(string? timestamp)
    {
        Assert.False(string.IsNullOrWhiteSpace(timestamp));
        Assert.True(DateTimeOffset.TryParseExact(timestamp, AxiJson.TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _), $"not ISO-8601: {timestamp}");
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Creatura.slnx"))) return d.FullName;
        throw new InvalidOperationException("no Creatura.slnx above the test output");
    }
}
