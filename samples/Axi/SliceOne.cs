// AXI slice 1 (T-CRE-12, docs/design-axi.md "Slice 1: a task proposal against the Singular sample app"): one task
// proposal, as a JSON file, against the Singular sample app's one capability candidate, run by Creatura's control layer
// on Microsoft Agent Framework (the AgentFrameworkHost), offline. The run writes the AXI agent events (JSON lines) and
// one outcome (JSON) under samples/Axi/runs/latest, or under --out.
//
//   dotnet run --project samples/Axi -- --proposal samples/Axi/inputs/task-proposal.json [--out <dir>]
//
// Exit codes: 0 accepted and a result produced; 1 rejected or no result; 2 the input is missing or invalid.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Creatura.Hosts.AgentFramework;

namespace Creatura.AxiSlice;

/// <summary>The JSON shapes of slice 1, and the options every read and write uses.</summary>
public static class AxiJson
{
    public const string SchemaVersion = "axi-slice1/v1";

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>One line: no indentation (agent-events.jsonl).</summary>
    public static string Line<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>What the Singular app offers an agent: a capability, by id, in a schema version.</summary>
public sealed record CapabilityCandidate(string CandidateId, string Capability, string SchemaVersion)
{
    public string Type { get; init; } = "capability-candidate";

    public IReadOnlyList<string> Operations { get; init; } = [];
}

/// <summary>The arithmetic task a proposal carries.</summary>
public sealed record ArithmeticTask(string Operation, decimal A, decimal B);

/// <summary>A task proposal: which capability, and the task to run with it.</summary>
public sealed record TaskProposal(string Type, string ProposalId, string Capability, ArithmeticTask Task);

/// <summary>One AXI agent event, as the host publishes it.</summary>
public sealed record AgentEvent(int Sequence, string EventType, string ProposalId, string? Capability = null, string? CandidateId = null, string? Detail = null)
{
    public string Type { get; init; } = "agent-event";
}

/// <summary>The outcome of one proposal: accepted or rejected, and the result when there is one.</summary>
public sealed record Outcome(string OutcomeId, string ProposalId, string Status, decimal? Result)
{
    public string Type { get; init; } = "outcome";

    public string? Capability { get; init; }

    public string? CandidateId { get; init; }

    public bool GoalReached { get; init; }

    public string? Reason { get; init; }
}

/// <summary>Checks a task proposal's JSON field by field, so a message can name what is missing or wrong.</summary>
public static class TaskProposalValidator
{
    public static readonly IReadOnlyList<string> Operations = ["add", "subtract", "multiply"];

    /// <summary>The proposal, or the reasons it is not one (each naming its field).</summary>
    public static (TaskProposal? Proposal, IReadOnlyList<string> Errors) Validate(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException e)
        {
            return (null, [$"not JSON: {e.Message}"]);
        }

        if (root is not JsonObject o) return (null, ["the proposal must be a JSON object"]);

        var errors = new List<string>();
        var type = Text(o, "type", errors);
        if (type is not null && type != "task-proposal") errors.Add($"field 'type' must be \"task-proposal\", not \"{type}\"");
        var proposalId = Text(o, "proposalId", errors);
        var capability = Text(o, "capability", errors);

        ArithmeticTask? task = null;
        if (!o.TryGetPropertyValue("task", out var t) || t is null) errors.Add("missing required field: task");
        else if (t is not JsonObject to) errors.Add("field 'task' must be an object");
        else
        {
            var operation = Text(to, "operation", errors, "task.");
            if (operation is not null && !Operations.Contains(operation))
                errors.Add($"field 'task.operation' must be one of {string.Join(", ", Operations)}, not \"{operation}\"");
            var a = Number(to, "a", errors);
            var b = Number(to, "b", errors);
            if (operation is not null && a is not null && b is not null) task = new ArithmeticTask(operation, a.Value, b.Value);
        }

        return errors.Count > 0 ? (null, errors) : (new TaskProposal(type!, proposalId!, capability!, task!), []);
    }

    private static string? Text(JsonObject o, string name, List<string> errors, string prefix = "")
    {
        if (!o.TryGetPropertyValue(name, out var n) || n is null) { errors.Add($"missing required field: {prefix}{name}"); return null; }
        if (n is not JsonValue v || !v.TryGetValue<string>(out var s)) { errors.Add($"field '{prefix}{name}' must be a string"); return null; }
        if (string.IsNullOrWhiteSpace(s)) { errors.Add($"field '{prefix}{name}' must not be empty"); return null; }
        return s;
    }

    private static decimal? Number(JsonObject o, string name, List<string> errors)
    {
        if (!o.TryGetPropertyValue(name, out var n) || n is null) { errors.Add($"missing required field: task.{name}"); return null; }
        if (n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<decimal>(out var d)) return d;
        errors.Add($"field 'task.{name}' must be a number");
        return null;
    }
}

/// <summary>
/// The Singular sample app: an app that declares one capability candidate, <c>arithmetic</c>, and does the arithmetic
/// when an agent calls it. In-process and offline; it stands where a Singular app stands on the wire.
/// </summary>
public sealed class SingularSampleApp
{
    public IReadOnlyList<CapabilityCandidate> Candidates { get; } =
        [new("c-arithmetic", "arithmetic", AxiJson.SchemaVersion) { Operations = TaskProposalValidator.Operations }];

    public decimal Compute(ArithmeticTask task) => task.Operation switch
    {
        "add" => task.A + task.B,
        "subtract" => task.A - task.B,
        "multiply" => task.A * task.B,
        _ => throw new ArgumentException($"unknown operation '{task.Operation}'", nameof(task)),
    };
}

/// <summary>
/// The Singular agent: the sample app's capability as a Creatura world, run by Creatura's control layer on Microsoft
/// Agent Framework (<see cref="ControlledAgent"/>, offline, the planner in the model's seat). The control layer judges the
/// call the usual way: the result counts only when the app's registry gained <see cref="ResultReady"/>.
/// </summary>
public sealed class SingularAgent(SingularSampleApp app)
{
    public const string ResultReady = "result.ready";

    public SingularSampleApp App => app;

    public CapabilityCandidate? Match(string capability) => app.Candidates.FirstOrDefault(c => c.Capability == capability);

    public async Task<(AgentRun Run, decimal? Result)> RunAsync(ArithmeticTask task, IAgentExtension observer, CancellationToken ct = default)
    {
        var world = new ArithmeticWorld(app, task);
        var agent = ControlledAgent.Offline(ArithmeticWorld.Goal(task), AgentOptions.With(observer));
        var run = await agent.RunAsync(world, maxTicks: 4, ct);
        return (run, world.Has(ResultReady) ? world.Result : null);
    }

    /// <summary>One tool, the operation the proposal asks for, which promises <see cref="ResultReady"/>.</summary>
    private sealed class ArithmeticWorld(SingularSampleApp app, ArithmeticTask task)
        : CatalogueWorld([new Tool($"arithmetic.{task.Operation}", [], [ResultReady], "read")], [])
    {
        public decimal? Result { get; private set; }

        public static AgentTask Goal(ArithmeticTask task) => new(
            $"arithmetic {task.Operation}", $"The app computed {task.Operation} of the two numbers.", f => f.Contains(ResultReady),
            w => w.Has(ResultReady) ? 1 : 0, w => w.Has(ResultReady) ? 1 : 0, [$"arithmetic.{task.Operation}"]);

        protected override ActionOutcome Land(Tool tool, string? observation)
        {
            Result = app.Compute(task);
            return base.Land(tool, Result.Value.ToString(CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>
/// The Application Framework host side of slice 1: it takes a task proposal, matches it against the Singular agent's
/// capability candidates, runs it, and publishes AXI agent events to whoever subscribes (<see cref="AgentEvent"/>).
/// </summary>
public sealed class AgentFrameworkHost(SingularAgent agent)
{
    private int _sequence;

    public event Action<AgentEvent>? AgentEvent;

    public SingularAgent Agent => agent;

    public async Task<Outcome> HandleAsync(TaskProposal proposal, CancellationToken ct = default)
    {
        var outcomeId = $"o-{proposal.ProposalId}";
        Publish("task-received", proposal.ProposalId, proposal.Capability);
        var candidate = agent.Match(proposal.Capability);
        if (candidate is null)
        {
            Publish("task-rejected", proposal.ProposalId, proposal.Capability, detail: "capability.unknown");
            var rejected = new Outcome(outcomeId, proposal.ProposalId, "rejected", null) { Capability = proposal.Capability, Reason = "capability.unknown" };
            Publish("outcome-produced", proposal.ProposalId, proposal.Capability, detail: rejected.Status);
            return rejected;
        }

        Publish("task-accepted", proposal.ProposalId, candidate.Capability, candidate.CandidateId);
        var observer = new Observer(this, proposal.ProposalId, candidate);
        var (run, result) = await agent.RunAsync(proposal.Task, observer, ct);
        var outcome = new Outcome(outcomeId, proposal.ProposalId, "accepted", result)
        {
            Capability = candidate.Capability,
            CandidateId = candidate.CandidateId,
            GoalReached = run.GoalReached,
            Reason = result is null ? "no-result" : null,
        };
        Publish("outcome-produced", proposal.ProposalId, candidate.Capability, candidate.CandidateId, outcome.Status);
        return outcome;
    }

    private void Publish(string type, string proposalId, string? capability, string? candidateId = null, string? detail = null) =>
        AgentEvent?.Invoke(new AgentEvent(++_sequence, type, proposalId, capability, candidateId, detail));

    /// <summary>The control layer's verdicts, as agent events. Observer only: it changes nothing in the run.</summary>
    private sealed class Observer(AgentFrameworkHost host, string proposalId, CapabilityCandidate candidate) : IAgentExtension
    {
        public string Name => "axi-slice1-events";

        public void AfterAction(TickContext context, Tool tool, ActionOutcome outcome, ActionVerdict verdict) =>
            host.Publish(verdict switch { ActionVerdict.Landed => "tool-completed", ActionVerdict.Lied => "tool-lied", _ => "tool-failed" },
                proposalId, candidate.Capability, candidate.CandidateId, tool.Id);
    }
}

/// <summary>The command: read the proposal file, run it on the host, write the events and the outcome.</summary>
public static class SliceOne
{
    public const string EventsFile = "agent-events.jsonl";
    public const string OutcomeFile = "outcome.json";

    /// <summary>samples/Axi/runs/latest, from the project directory recorded at build time; else beside the working directory.</summary>
    public static string DefaultOutput()
    {
        var project = typeof(SliceOne).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "AxiProjectDirectory")?.Value;
        return Path.Combine(project is { Length: > 0 } && Directory.Exists(project) ? project : Directory.GetCurrentDirectory(), "runs", "latest");
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken ct = default)
    {
        string? proposalPath = null;
        string? outDir = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--proposal" when i + 1 < args.Length: proposalPath = args[++i]; break;
                case "--out" when i + 1 < args.Length: outDir = args[++i]; break;
                default:
                    await error.WriteLineAsync($"unknown or incomplete argument: {args[i]}");
                    await error.WriteLineAsync("usage: --proposal <task-proposal.json> [--out <dir>]");
                    return 2;
            }
        }

        if (proposalPath is null) { await error.WriteLineAsync("usage: --proposal <task-proposal.json> [--out <dir>]"); return 2; }
        if (!File.Exists(proposalPath)) { await error.WriteLineAsync($"no proposal file at {proposalPath}"); return 2; }

        var (proposal, errors) = TaskProposalValidator.Validate(await File.ReadAllTextAsync(proposalPath, ct));
        if (proposal is null)
        {
            await error.WriteLineAsync($"invalid task proposal ({proposalPath}):");
            foreach (var e in errors) await error.WriteLineAsync($"  - {e}");
            return 2;
        }

        var dir = outDir ?? DefaultOutput();
        Directory.CreateDirectory(dir);
        var eventsPath = Path.Combine(dir, EventsFile);
        var outcomePath = Path.Combine(dir, OutcomeFile);
        // "latest" holds this run only: an earlier run's files never read as this one's.
        File.Delete(eventsPath);
        File.Delete(outcomePath);

        var app = new SingularSampleApp();
        var host = new AgentFrameworkHost(new SingularAgent(app));
        var lines = new List<string>();
        host.AgentEvent += e => lines.Add(AxiJson.Line(e));

        foreach (var c in app.Candidates) await output.WriteLineAsync(AxiJson.Line(c));
        var outcome = await host.HandleAsync(proposal, ct);

        await File.WriteAllLinesAsync(eventsPath, lines, ct);
        await File.WriteAllTextAsync(outcomePath, AxiJson.Line(outcome) + Environment.NewLine, ct);
        foreach (var l in lines) await output.WriteLineAsync(l);
        await output.WriteLineAsync(AxiJson.Line(outcome));
        await output.WriteLineAsync($"wrote {outcomePath} and {eventsPath}");
        return outcome is { Status: "accepted", Result: not null } ? 0 : 1;
    }
}
