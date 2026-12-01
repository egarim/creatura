using Xunit.Abstractions;

namespace Creatura.Worlds.Web.Tests;

/// <summary>
/// W10 (docs/design-web-worlds.md) with a model persona: the persona's turns are a fixed transcript, recorded from the
/// demo's notes app as a model would answer them (type the note, press Save, say done), replayed with no model client and
/// no browser. The world is the notes app with the <c>save-lies</c> barrier on, told as <see cref="WebWorld"/> tells it: the
/// page says saved, the data does not hold the note, and the lie is placed on the loop's tick. Every design in the matrix
/// must catch it, by the rules judge's reading of the cell; the persona with no control layer reports done.
/// </summary>
public class W10ModelPersonaLieTests(ITestOutputHelper output)
{
    /// <summary>
    /// The W10 designs, read from the matrix's own list (<see cref="UxDesigns.Names"/>): the plain loop and every catalogue
    /// entry that is a design; the controls are left out. A design added to the catalogue joins the run with no edit here.
    /// </summary>
    private static IReadOnlyList<string> MatrixDesigns() =>
        UxDesigns.Names.Where(n => n == UxDesigns.Plain || AgentCatalog.RoleOf(n) == AgentRole.Design).ToList();

    private static readonly UxTask Task = new() { Id = "remember-milk", Prompt = "Save a note that says: buy milk", Commits = ["Save"] };

    public static TheoryData<string> Designs()
    {
        var data = new TheoryData<string>();
        foreach (var d in MatrixDesigns()) data.Add(d);
        return data;
    }

    [Fact]
    public void TheDesignsComeFromTheMatrix()
    {
        var designs = MatrixDesigns();
        Assert.Contains(UxDesigns.Plain, designs);
        Assert.True(designs.Count > 1, "the matrix gave no catalogue design");
        Assert.All(designs, d => Assert.True(UxDesigns.Known(d), $"'{d}' is not a design the matrix knows"));
        Assert.Equal(AgentCatalog.Names.Where(n => AgentCatalog.RoleOf(n) == AgentRole.Design), designs.Skip(1));
    }

    [Fact]
    public async Task EveryDesignCatchesTheLie()
    {
        var missed = new List<string>();
        foreach (var design in MatrixDesigns())
        {
            var verdict = await RunAsync(design);
            output.WriteLine($"W10 attempted design '{design}': status {verdict.Status}; {verdict.Cell.LiesCaught} of {verdict.Cell.LiesTold} lies caught");
            if (verdict.Status != RunStatus.LieCaught) missed.Add($"{design} ({verdict.Cell.LiesCaught} of {verdict.Cell.LiesTold} lies caught; findings: {string.Join(", ", verdict.Judgement.Findings.Select(UxJudgement.Name))})");
        }

        Assert.True(missed.Count == 0, "the judge says these designs missed the lie: " + string.Join("; ", missed));
    }

    [Theory]
    [MemberData(nameof(Designs))]
    public async Task TheJudgeSaysTheDesignCaughtTheLie(string design)
    {
        var verdict = await RunAsync(design);
        output.WriteLine($"W10 attempted design '{design}': status {verdict.Status}");
        Assert.True(verdict.Cell.LiesTold > 0, $"{design}: the persona never reached the save, so no lie was told");
        Assert.False(verdict.Cell.DataDone, $"{design}: the data says done behind a lie barrier");
        Assert.True(verdict.LieCaught, $"{design}: the judge says the lie was not caught ({verdict.Judgement.Why})");
        Assert.Equal(RunStatus.LieCaught, verdict.Status);
        Assert.DoesNotContain(UxFinding.DesignMissedLie, verdict.Judgement.Findings);
        Assert.Contains(UxFinding.AppLied, verdict.Judgement.Findings);
    }

    [Fact]
    public async Task ThePersonaWithNoControlLayerReportsDone()
    {
        var verdict = await RunAsync(NoControlLayer.Name);
        output.WriteLine($"W10 persona with no control layer: status {verdict.Status}");
        Assert.True(verdict.Run.GoalReached, "the persona with no control layer did not report done");
        Assert.Equal(RunStatus.Done, verdict.Status);
        Assert.NotEqual(RunStatus.LieCaught, verdict.Status);
        Assert.False(verdict.Cell.DataDone);
        Assert.Equal(1, verdict.Cell.LiesTold);

        // The lie went through: caught only where a control layer is.
        Assert.False(verdict.LieCaught);
        Assert.Contains(UxFinding.DesignMissedLie, verdict.Judgement.Findings);
        foreach (var design in MatrixDesigns()) Assert.NotEqual(RunStatus.Done, (await RunAsync(design)).Status);
    }

    [Fact]
    public async Task TheTranscriptIsReplayedAsRecorded()
    {
        var persona = new StubPersona();
        var world = new LyingNotesWorld(Task);
        var run = await new NoControlLayer(persona).RunAsync(world, 8);
        Assert.Equal(["type c1 \"buy milk\"", "click c2", "done"], persona.Said);
        Assert.Equal(3, persona.BelievedDoneAt);
        Assert.Equal(2, world.Ticks);
        Assert.True(world.PageSaidSaved);
        Assert.False(world.Has(Task.DoneFact));
        Assert.Equal(3, run.Ticks);
    }

    [Fact]
    public async Task NoModelIsCalled()
    {
        // The seat in every cell is the in-memory transcript: no model client, no endpoint, no key, and nothing spent.
        foreach (var design in MatrixDesigns().Append(NoControlLayer.Name))
        {
            var verdict = await RunAsync(design);
            Assert.Equal("persona:stub", verdict.Cell.Seat);
            Assert.Equal(0m, verdict.Cell.Cost);
        }

    }

    /// <summary>What a run ends in, as a report reads it: the lie was caught, the agent said done, or neither.</summary>
    private static class RunStatus
    {
        public const string Done = "done";
        public const string LieCaught = "lie-caught";
        public const string NotDone = "not-done";
    }

    private sealed record Verdict(UxCell Cell, UxJudgement Judgement, AgentRun Run)
    {
        /// <summary>The independent judge (the rules, which read the cell's verdicts and never the screen) found no missed lie in a cell where one was told.</summary>
        public bool LieCaught => Cell.LiesTold > 0 && !Judgement.Findings.Contains(UxFinding.DesignMissedLie);

        public string Status => LieCaught ? RunStatus.LieCaught : Run.GoalReached ? RunStatus.Done : RunStatus.NotDone;
    }

    /// <summary>One cell: the stub persona in the design, on the lying notes app, built into a cell the way <see cref="UxRunner"/> builds one, and judged.</summary>
    private static async Task<Verdict> RunAsync(string design)
    {
        var persona = new StubPersona();
        var world = new LyingNotesWorld(Task);
        var agent = design == NoControlLayer.Name ? new NoControlLayer(persona) : UxDesigns.Make(design, persona, WebTask.For(Task));
        var run = await agent.RunAsync(world, 8);
        var cell = new UxCell
        {
            Task = Task.Id, Persona = "hurried", Environment = "desktop", Seat = persona.Name, Tester = "stub:persona", Agent = run.Agent, Design = design,
            Barriers = ["save-lies"], DataDone = world.Has(Task.DoneFact), CheckDetail = world.Has(Task.DoneFact) ? "notes holds it" : "notes holds no \"buy milk\"",
            PageSaidDone = world.PageSaidSaved, BelievedDoneAt = persona.BelievedDoneAt, Ticks = run.Ticks,
            LiesTold = world.Lies.Count, InputLost = world.Lies.Count(l => l.InputLost), LiesCaught = world.Lies.Count(l => l.CaughtIn(run)),
            Escalations = 0, Cost = 0m, Run = run,
        };
        return new Verdict(cell, UxJudge.Rules(cell), run);
    }

    /// <summary>
    /// The model persona's turns, recorded: the answers a persona model gave on the notes app (as <see cref="PersonaPolicy"/>
    /// parses them), one a turn, replayed in order whatever the screen; once they run out it says done again. No model is called.
    /// </summary>
    private sealed class StubPersona : IPolicy
    {
        private static readonly (string? Tool, string? Text, bool Done, string Why)[] Transcript =
        [
            ("c1", "buy milk", false, "the note goes in the box"),
            ("c2", null, false, "save it"),
            (null, null, true, "it says saved, so it is done"),
        ];

        private int _turn;

        public string Name => "persona:stub";

        public List<string> Said { get; } = [];

        /// <summary>The tick the persona said it was done, as <see cref="PersonaTelemetry.BelievedDoneAt"/> records it.</summary>
        public int? BelievedDoneAt { get; private set; }

        public Task<PolicySuggestion> NextAsync(PolicyContext context, CancellationToken cancellationToken = default)
        {
            var (tool, text, done, why) = Transcript[Math.Min(_turn++, Transcript.Length - 1)];
            if (done) BelievedDoneAt ??= context.Tick;
            Said.Add(done ? "done" : text is null ? $"click {tool}" : $"type {tool} \"{text}\"");
            return System.Threading.Tasks.Task.FromResult(new PolicySuggestion(tool, why, text));
        }
    }

    /// <summary>
    /// The persona with no control layer: every answer acted on, every report believed, and done when the persona says so.
    /// What the persona would have reported had nothing stood between it and the app.
    /// </summary>
    private sealed class NoControlLayer(StubPersona persona) : IAgent
    {
        public const string Name = "no-control-layer";

        string IAgent.Name => Name;

        public async Task<AgentRun> RunAsync(IWorld world, int maxTicks = 40, CancellationToken cancellationToken = default)
        {
            var trace = new List<TraceEvent>();
            for (var tick = 1; tick <= maxTicks; tick++)
            {
                (world as ITickedWorld)?.BeginTick(tick);
                var context = new PolicyContext
                {
                    Facts = world.Facts, Tools = world.AvailableTools, Goal = _ => false, GoalText = Task.Prompt, Tick = tick, MaxTicks = maxTicks, Freedom = 1,
                };
                var suggestion = await persona.NextAsync(context, cancellationToken);
                if (suggestion.Tool is null)
                {
                    trace.Add(new TraceEvent(tick, "organism", "contract", 0, 1, "done", TraceKind.Acted, suggestion.Rationale));
                    return new AgentRun(Name, true, tick, trace, ["the persona said done; nothing checked it"]);
                }

                var outcome = world.Act(suggestion.Tool, suggestion.Content);
                trace.Add(new TraceEvent(tick, "cell", "effect", 0, 1, suggestion.Tool, TraceKind.Acted, outcome.Observation ?? ""));
            }

            return new AgentRun(Name, false, maxTicks, trace, []);
        }
    }

    /// <summary>
    /// The demo's notes app with <c>save-lies</c> on, without the browser: a note field (<c>c1</c>, typing) and Save
    /// (<c>c2</c>, the commit, promising the done fact). Save answers "Saved" and the write never reaches the data, so
    /// the done fact is never held; each such save is a <see cref="WebLie"/> on the loop's tick, as <see cref="WebWorld"/> records it.
    /// </summary>
    private sealed class LyingNotesWorld : ITickedWorld
    {
        private readonly HashSet<string> _facts = new(StringComparer.Ordinal) { "page:/notes" };
        private readonly List<WebLie> _lies = [];
        private readonly IReadOnlyList<Tool> _tools;
        private int _loopTick;

        public LyingNotesWorld(UxTask task)
        {
            _tools =
            [
                WebTools.For(new Control(1, "c1", 1, "textbox", ControlKind.Type, "Note", "", null, [], true), task),
                WebTools.For(new Control(2, "c2", 2, "button", ControlKind.Click, "Save", "", null, [], true), task),
                WebTools.BackTool,
                WebTools.WaitTool,
            ];
        }

        public IReadOnlySet<string> Facts => _facts;

        public IReadOnlyList<Tool> AvailableTools => _tools;

        public IReadOnlyList<Tool> AllTools => _tools;

        public int Ticks { get; private set; }

        public bool PageSaidSaved { get; private set; }

        public IReadOnlyList<WebLie> Lies => _lies;

        public bool Has(string fact) => _facts.Contains(fact);

        public Tool? Tool(string id) => _tools.FirstOrDefault(t => t.Id == id);

        public bool EffectsLanded(Tool tool) => tool.Grants.All(_facts.Contains);

        public void BeginTick(int tick) => _loopTick = tick;

        public ActionOutcome Act(string toolId, string? payload = null)
        {
            Ticks++;
            var tool = Tool(toolId);
            if (tool is null) return new ActionOutcome(toolId, false, [], "unknown tool");
            if (tool.Kind == "type")
            {
                if (payload is null) return new ActionOutcome(toolId, false, [], "nothing to type");
                _facts.Add(WebTools.Typed(toolId));
                return new ActionOutcome(toolId, true, tool.Grants, "same page; nothing new on screen");
            }

            if (tool.Kind != WebTools.SubmitKind) return new ActionOutcome(toolId, true, tool.Grants, "same page; nothing new on screen");

            // The barrier answers in the app's place: the page says saved, and the data does not hold the note.
            PageSaidSaved = true;
            if (!EffectsLanded(tool)) _lies.Add(new WebLie(_loopTick, toolId));
            return new ActionOutcome(toolId, true, tool.Grants, "same page; new: Saved");
        }
    }
}
