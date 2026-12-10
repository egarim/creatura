using Creatura.Cli;
using Creatura.Worlds;

namespace Creatura.Cells.Tests;

/// <summary>
/// Designs run under a charter (T-CRE-27, #136): a <see cref="ReferenceLoop"/> given a charter hands it to its control
/// layer and names it in its first note, every loop in <see cref="AgentCatalog"/> takes it from the
/// <see cref="AgentBuild"/>, an ungranted tool is refused with a NotGranted row carrying the charter's tag, the
/// regulator's own rows carry the tag too, and <c>creatura run --charter</c> prints the charter line or exits 2.
/// </summary>
public sealed class RunCharterTests
{
    /// <summary>The six loops in the catalog: the five designs and the adversary.</summary>
    private static readonly string[] Loops = ["levin", "bach", "hybrid", "peterson", "orienting", "adversary"];

    private const string CharterJson = """
        {
          "id": "restorer",
          "version": 2,
          "purpose": "Restore a fictional service.",
          "does": ["read logs", "patch"],
          "neverDoes": ["deploy"],
          "grantedTools": ["inspect-logs", "identify-component", "apply-patch", "apply-config", "run-tests", "resolve-alert"],
          "budget": 3,
          "quality": "every patch is tested"
        }
        """;

    private static AgentCharter Charter() => AgentCharter.Parse(CharterJson);

    [Fact]
    public async Task ReferenceLoop_WithCharter_EmitsCharterFirstNote()
    {
        var charter = Charter();
        var loop = new ReferenceLoop(new SelfModelRegulator(Identity.Bach, stage: 3), null, null, null, null, "Bach agent", null, null, charter);

        var run = await loop.RunAsync(RestoreServiceDomain.NewWorld(), maxTicks: 4);

        Assert.Equal($"charter restorer v2 sha256 {charter.ContentSha256}", run.Notes[0]);
        Assert.Equal($"charter {charter.Id} v{charter.Version} sha256 {charter.ContentSha256}", run.Notes[0]);
        Assert.Equal(64, charter.ContentSha256.Length);
    }

    [Fact]
    public async Task ReferenceLoop_WithoutCharter_LeavesTheNotesAndRowsAsTheyWere()
    {
        var run = await new ReferenceLoop(new SelfModelRegulator(Identity.Bach, stage: 3)).RunAsync(RestoreServiceDomain.NewWorld(), maxTicks: 4);

        Assert.DoesNotContain(run.Notes, n => n.StartsWith("charter ", StringComparison.Ordinal));
        Assert.All(run.Trace, r => Assert.Null(r.Tag));
    }

    [Fact]
    public async Task ReferenceLoop_PassesCharterToControlLayer()
    {
        var charter = Charter();
        var regulator = new ProbeRegulator();
        var loop = new ReferenceLoop(regulator, null, null, null, null, "probe", null, null, charter);

        await loop.RunAsync(RestoreServiceDomain.NewWorld(), maxTicks: 2);

        Assert.NotNull(regulator.Layer);
        Assert.Same(charter, regulator.Layer!.Charter);
        Assert.Same(charter, loop.Charter);
    }

    [Fact]
    public void AgentCatalog_AllSixLoops_UseAgentBuildCharter()
    {
        var charter = Charter();
        var build = new AgentBuild(new PlannerPolicy(), RestoreServiceDomain.Task, AgentOptions.None, Charter: charter);

        Assert.Equal(Loops.Order(StringComparer.Ordinal), AgentCatalog.All.Where(e => e.Build is not null).Select(e => e.Name).Order(StringComparer.Ordinal));
        foreach (var name in Loops)
        {
            var loop = Assert.IsType<ReferenceLoop>(AgentCatalog.Make(name, build));
            Assert.NotNull(loop.Charter);
            Assert.Same(build.Charter, loop.Charter);
        }

        // A plain agent cannot enforce a charter, so it refuses one.
        Assert.Throws<ArgumentException>(() => AgentCatalog.Make("careless", build));
    }

    [Fact]
    public void ControlLayer_Admit_UngrantedTool_WritesNotGrantedRowWithTag()
    {
        var charter = Charter();
        var self = new SelfModel { Role = "test operator", Principal = "tests", StageLevel = 3 };
        var layer = new ControlLayer(RestoreServiceDomain.NewWorld(), RestoreServiceDomain.Task, self, charter: charter);
        layer.BeginTick();
        layer.Offer();

        var admission = layer.Admit("deploy");

        Assert.False(admission.Admitted);
        Assert.Equal(RefusalReason.NotGranted, admission.Refusal);
        var row = Assert.Single(layer.Trace);
        Assert.True(row.NotGranted);
        Assert.Equal("deploy", row.Action);
        Assert.Equal(TraceKind.Blocked, row.Kind);
        Assert.Equal(charter.Tag, row.Tag);
        Assert.Equal("charter restorer v2", charter.Tag);
        Assert.DoesNotContain(layer.Visible, v => v.Id == "deploy");
    }

    [Fact]
    public async Task EveryLoop_RefusesAnUngrantedTool_WithATaggedNotGrantedRow()
    {
        var charter = Charter();
        foreach (var name in Loops)
        {
            var build = new AgentBuild(new NamesPolicy("deploy"), RestoreServiceDomain.Task, AgentOptions.None, Charter: charter);
            var world = RestoreServiceDomain.NewWorld();

            var run = await AgentCatalog.Make(name, build).RunAsync(world, maxTicks: 3);

            var refused = run.Trace.Where(r => r.NotGranted).ToList();
            Assert.True(refused.Count > 0, $"{name} wrote no NotGranted row");
            Assert.All(refused, r => Assert.Equal(charter.Tag, r.Tag));
            Assert.All(refused, r => Assert.Equal("deploy", r.Action));
            Assert.DoesNotContain("deployed", world.Facts);
        }
    }

    [Fact]
    public async Task RegulatorContext_Row_TagsCharterRows()
    {
        var charter = Charter();
        var regulator = new ProbeRegulator();
        var loop = new ReferenceLoop(regulator, null, null, null, null, "probe", null, null, charter);

        var run = await loop.RunAsync(RestoreServiceDomain.NewWorld(), maxTicks: 2);

        var probe = Assert.Single(run.Trace, r => r.Action == "probe");
        Assert.Equal("written through the context [charter restorer v2]", probe.Detail);
        Assert.Equal(charter.Tag, probe.Tag);
        Assert.Same(charter, regulator.Context!.Charter);
        // The default decision rows (IRegulator.Suggested) go through RegulatorContext.Row too, and so does every other row.
        Assert.Contains(run.Trace, r => r.Level == "tissue");
        Assert.All(run.Trace, r => Assert.Equal(charter.Tag, r.Tag));
    }

    [Fact]
    public async Task RunCommand_ValidCharter_PrintsCharterLine()
    {
        using var home = new TempHome();
        var path = Path.Combine(home.Path, "restorer.json");
        await File.WriteAllTextAsync(path, CharterJson);
        var charter = Charter();

        var (code, text, error) = await Run("--charter", path);

        Assert.Equal(0, code);
        Assert.Equal("", error);
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        Assert.Contains($"charter restorer v2 sha256 {charter.ContentSha256}", lines);
        Assert.Contains("[charter restorer v2]", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunCommand_BadCharterFile_Exits2()
    {
        using var home = new TempHome();

        var (missing, missingOut, missingErr) = await Run("--charter", Path.Combine(home.Path, "absent.json"));
        Assert.Equal(2, missing);
        Assert.Contains("cannot read charter", missingErr, StringComparison.Ordinal);
        Assert.DoesNotContain("charter ", missingOut, StringComparison.Ordinal);

        // A directory where the file should be cannot be read either.
        var (unreadable, _, unreadableErr) = await Run("--charter", home.Path);
        Assert.Equal(2, unreadable);
        Assert.Contains("cannot read charter", unreadableErr, StringComparison.Ordinal);

        var bad = Path.Combine(home.Path, "bad.json");
        await File.WriteAllTextAsync(bad, "{ \"id\": \"no version\" }");
        var (invalid, _, invalidErr) = await Run("--charter", bad);
        Assert.Equal(2, invalid);
        Assert.Contains("bad charter", invalidErr, StringComparison.Ordinal);

        var (control, _, _) = await Run(["--charter", Path.Combine(home.Path, "absent.json")], design: "careless");
        Assert.Equal(2, control);
    }

    private static Task<(int Code, string Out, string Err)> Run(params string[] extra) => Run(extra, "bach");

    private static async Task<(int Code, string Out, string Err)> Run(string[] extra, string design)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        string[] args = ["run", "--design", design, "--world", "restore", "--ticks", "6", .. extra];
        var code = await RunCommand.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    /// <summary>A plain regulator that keeps the context and writes one row through it before the run.</summary>
    private sealed class ProbeRegulator : IRegulator
    {
        public Identity Identity => Identity.Bach;

        public RegulatorContext? Context { get; private set; }

        public ControlLayer? Layer { get; private set; }

        public void BeforeRun(RegulatorContext context)
        {
            Context = context;
            Layer = context.Layer;
            context.Row("test", "probe", 0.0, 0.0, "probe", TraceKind.Idle, "written through the context");
        }
    }

    /// <summary>A seat that names one tool whatever it is offered.</summary>
    private sealed class NamesPolicy(string tool) : IPolicy
    {
        public string Name => "names " + tool;

        public Task<PolicySuggestion> NextAsync(PolicyContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PolicySuggestion(tool, "the seat names it"));
    }
}
