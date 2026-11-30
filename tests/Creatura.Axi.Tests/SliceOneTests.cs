using System.Diagnostics;
using System.Text.Json.Nodes;
using Creatura.AxiSlice;

namespace Creatura.Axi.Tests;

/// <summary>AXI slice 1 end to end: the host, the command in process, and the sample as a process from the repo root.</summary>
public sealed class SliceOneTests : IDisposable
{
    private const string SpecProposal = """{"type":"task-proposal","proposalId":"p-001","capability":"arithmetic","task":{"operation":"add","a":2,"b":3}}""";

    private readonly string _dir = Directory.CreateTempSubdirectory("axi-slice1-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task TheHostPublishesTaskAcceptedAndOutcomeProducedToItsSubscriber()
    {
        var host = new AgentFrameworkHost(new SingularAgent(new SingularSampleApp()));
        var seen = new List<AgentEvent>();
        host.AgentEvent += seen.Add;

        var outcome = await host.HandleAsync(new TaskProposal("task-proposal", "p-001", "arithmetic", new ArithmeticTask("add", 2, 3)));

        Assert.Equal(new Outcome("o-p-001", "p-001", "accepted", 5m) { Capability = "arithmetic", CandidateId = "c-arithmetic", GoalReached = true }, outcome);
        var types = seen.Select(e => e.EventType).ToList();
        Assert.Equal(["task-received", "task-accepted", "tool-completed", "outcome-produced"], types);
        Assert.All(seen, e => Assert.Equal("p-001", e.ProposalId));
        Assert.Equal(Enumerable.Range(1, seen.Count), seen.Select(e => e.Sequence));
    }

    [Theory]
    [InlineData("subtract", 7, 3, 4)]
    [InlineData("multiply", 6, 7, 42)]
    public async Task TheSingularAppDoesTheOperationTheProposalAsksFor(string operation, int a, int b, int expected)
    {
        var host = new AgentFrameworkHost(new SingularAgent(new SingularSampleApp()));

        var outcome = await host.HandleAsync(new TaskProposal("task-proposal", "p-002", "arithmetic", new ArithmeticTask(operation, a, b)));

        Assert.Equal("accepted", outcome.Status);
        Assert.Equal(expected, outcome.Result);
    }

    [Fact]
    public async Task AProposalForACapabilityTheAppDoesNotOfferIsRejected()
    {
        var host = new AgentFrameworkHost(new SingularAgent(new SingularSampleApp()));
        var seen = new List<AgentEvent>();
        host.AgentEvent += seen.Add;

        var outcome = await host.HandleAsync(new TaskProposal("task-proposal", "p-003", "translation", new ArithmeticTask("add", 1, 1)));

        Assert.Equal("rejected", outcome.Status);
        Assert.Null(outcome.Result);
        Assert.Equal(["task-received", "task-rejected", "outcome-produced"], seen.Select(e => e.EventType));
    }

    [Fact]
    public async Task TheCommandWritesTheOutcomeAndTheAgentEvents()
    {
        var input = Path.Combine(_dir, "task-proposal.json");
        await File.WriteAllTextAsync(input, SpecProposal);
        var output = Path.Combine(_dir, "runs", "latest");
        var (stdout, stderr) = (new StringWriter(), new StringWriter());

        var code = await SliceOne.RunAsync(["--proposal", input, "--out", output], stdout, stderr);

        Assert.Equal(0, code);
        Assert.Equal("", stderr.ToString());
        AssertOutcomeAndEvents(output);
    }

    [Fact]
    public async Task AProposalWithoutProposalIdFailsAndNamesTheField()
    {
        var input = Path.Combine(_dir, "task-proposal.json");
        await File.WriteAllTextAsync(input, """{"type":"task-proposal","capability":"arithmetic","task":{"operation":"add","a":2,"b":3}}""");
        var output = Path.Combine(_dir, "runs", "latest");
        var (stdout, stderr) = (new StringWriter(), new StringWriter());

        var code = await SliceOne.RunAsync(["--proposal", input, "--out", output], stdout, stderr);

        Assert.NotEqual(0, code);
        Assert.Contains("proposalId", stderr.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(output, SliceOne.OutcomeFile)));
    }

    [Fact]
    public void TheSampleInputIsTheSpecsProposal()
    {
        var file = Path.Combine(RepoRoot(), "samples", "Axi", "inputs", "task-proposal.json");

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(SpecProposal), JsonNode.Parse(File.ReadAllText(file))));
    }

    [Fact]
    public async Task TheSampleRunFromTheRepoRootWritesUnderSamplesAxiRunsLatest()
    {
        var root = RepoRoot();

        var (code, _, stderr) = await RunSample(root, "--proposal", "samples/Axi/inputs/task-proposal.json");

        Assert.True(code == 0, stderr);
        AssertOutcomeAndEvents(Path.Combine(root, "samples", "Axi", "runs", "latest"));
    }

    [Fact]
    public async Task TheSampleRunExitsNonZeroAndNamesProposalIdWhenItIsMissing()
    {
        var input = Path.Combine(_dir, "no-id.json");
        await File.WriteAllTextAsync(input, """{"type":"task-proposal","capability":"arithmetic","task":{"operation":"add","a":2,"b":3}}""");

        var (code, stdout, stderr) = await RunSample(RepoRoot(), "--proposal", input, "--out", Path.Combine(_dir, "out"));

        Assert.NotEqual(0, code);
        Assert.Contains("proposalId", stdout + stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDesignDocumentsTheRun()
    {
        var doc = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "design-axi.md"));

        Assert.Contains("dotnet run --project samples/Axi -- --proposal samples/Axi/inputs/task-proposal.json", doc, StringComparison.Ordinal);
        Assert.Contains(SpecProposal, doc, StringComparison.Ordinal);
        Assert.Contains("samples/Axi/runs/latest/outcome.json", doc, StringComparison.Ordinal);
        Assert.Contains("samples/Axi/runs/latest/agent-events.jsonl", doc, StringComparison.Ordinal);
        Assert.Contains("\"eventType\":\"task-accepted\"", doc, StringComparison.Ordinal);
        Assert.Contains("\"eventType\":\"outcome-produced\"", doc, StringComparison.Ordinal);
    }

    private static void AssertOutcomeAndEvents(string dir)
    {
        var outcome = File.ReadAllText(Path.Combine(dir, SliceOne.OutcomeFile));
        Assert.Contains("\"proposalId\":\"p-001\"", outcome, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"accepted\"", outcome, StringComparison.Ordinal);
        Assert.Contains("\"result\":5", outcome, StringComparison.Ordinal);

        var lines = File.ReadAllLines(Path.Combine(dir, SliceOne.EventsFile));
        Assert.All(lines, l => Assert.NotNull(JsonNode.Parse(l)));
        Assert.Contains(lines, l => l.Contains("\"eventType\":\"task-accepted\"", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("\"eventType\":\"outcome-produced\"", StringComparison.Ordinal));
    }

    /// <summary>The sample's own assembly, copied beside the tests, run with the repo root as the working directory.</summary>
    private static async Task<(int Code, string Stdout, string Stderr)> RunSample(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Axi.dll"));
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await p.WaitForExitAsync(timeout.Token);
        return (p.ExitCode, await stdout, await stderr);
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Creatura.slnx"))) return d.FullName;
        throw new InvalidOperationException("no Creatura.slnx above the test output");
    }
}
