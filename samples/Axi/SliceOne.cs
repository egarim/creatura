// AXI slice 1 (T-CRE-12, docs/design-axi.md "Slice 1 against a Singular sample app"): the Singular sample app offers a
// capability candidate; AxiSlice1Runner proposes a task for it; the Application Framework host side (AgentFrameworkHost)
// runs the task with Creatura's control layer on Microsoft Agent Framework, offline, and publishes one `task.proposed`
// and one `task.outcome` agent event per candidate. Four JSON shapes go over the line: capability candidate, task
// proposal, agent event, outcome.
//
//   dotnet run --project samples/Axi -- --slice1 [--agent agent-1] [--out <dir>]
//
// Exit codes: 0 every outcome accepted ("Slice 1 complete"); 1 an outcome was rejected; 2 a bad argument.
// Offline only: no network, no file input; the one input is the command line, and the host accepts a task only for a
// candidate the app offered to the host's own agent.
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Creatura.Hosts.AgentFramework;

namespace Creatura.AxiSlice;

/// <summary>The JSON options every slice 1 read and write uses: camelCase, strict on read.</summary>
public static class AxiJson
{
    /// <summary>The ISO-8601 form every timestamp is written in: UTC, milliseconds, <c>Z</c>.</summary>
    public const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // A message is read whole or not at all: no unknown keys, no missing required key, no null where none is allowed.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        MaxDepth = 8,
        Converters = { new TimestampConverter() },
    };

    /// <summary>The four message types of slice 1, by the name their fixtures use.</summary>
    public static readonly IReadOnlyDictionary<string, Type> MessageTypes = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["capability-candidate"] = typeof(CapabilityCandidate),
        ["task-proposal"] = typeof(TaskProposal),
        ["agent-event"] = typeof(AgentEvent),
        ["outcome"] = typeof(Outcome),
    };

    /// <summary>One line: no indentation (agent-events.jsonl).</summary>
    public static string Line<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static string Line(object value, Type type) => JsonSerializer.Serialize(value, type, Options);

    /// <summary>Reads one message; throws <see cref="JsonException"/> when it is not one (naming the field).</summary>
    public static T Read<T>(string json) where T : IAxiMessage => (T)Read(json, typeof(T));

    public static object Read(string json, Type type)
    {
        var value = JsonSerializer.Deserialize(json, type, Options) ?? throw new JsonException($"a {type.Name} must be a JSON object, not null");
        if (value is IAxiMessage m) m.Check();
        return value;
    }

    internal static void NotEmpty(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new JsonException($"field '{field}' must not be empty");
    }

    /// <summary>Timestamps: read any ISO-8601 date-time with an offset, write <see cref="TimestampFormat"/>.</summary>
    private sealed class TimestampConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.TryGetDateTimeOffset(out var t)
                ? t
                : throw new JsonException("a timestamp must be an ISO-8601 date-time string");

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture));
    }
}

/// <summary>A slice 1 message: it checks what the serializer cannot (no empty ids).</summary>
public interface IAxiMessage
{
    void Check();
}

/// <summary>What the Singular app offers an agent: one capability, to one agent, at a time.</summary>
public sealed record CapabilityCandidate(string CandidateId, string Capability, string AgentId) : IAxiMessage
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public void Check()
    {
        AxiJson.NotEmpty(CandidateId, "candidateId");
        AxiJson.NotEmpty(Capability, "capability");
        AxiJson.NotEmpty(AgentId, "agentId");
    }
}

/// <summary>What a proposal asks the capability to do: an operation on two numbers.</summary>
public sealed record ProposalBody(string Capability, string Operation, decimal A, decimal B);

/// <summary>A task proposed for a candidate. <c>status</c> is <c>proposed</c>, then <c>accepted</c> or <c>rejected</c>.</summary>
public sealed record TaskProposal(string TaskId, string CandidateId, ProposalBody Proposal, string Status) : IAxiMessage
{
    public const string Proposed = "proposed";
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";

    public void Check()
    {
        AxiJson.NotEmpty(TaskId, "taskId");
        AxiJson.NotEmpty(CandidateId, "candidateId");
        AxiJson.NotEmpty(Proposal.Capability, "proposal.capability");
        AxiJson.NotEmpty(Proposal.Operation, "proposal.operation");
        if (Status is not (Proposed or Accepted or Rejected)) throw new JsonException($"field 'status' must be proposed, accepted or rejected, not \"{Status}\"");
    }
}

/// <summary>One AXI agent event, as the host publishes it: <c>task.proposed</c> or <c>task.outcome</c>.</summary>
public sealed record AgentEvent(string EventId, string Type, DateTimeOffset Timestamp, string AgentId, string TaskId, string CandidateId) : IAxiMessage
{
    public const string TaskProposed = "task.proposed";
    public const string TaskOutcome = "task.outcome";

    public void Check()
    {
        AxiJson.NotEmpty(EventId, "eventId");
        AxiJson.NotEmpty(AgentId, "agentId");
        AxiJson.NotEmpty(TaskId, "taskId");
        AxiJson.NotEmpty(CandidateId, "candidateId");
        if (Type is not (TaskProposed or TaskOutcome)) throw new JsonException($"field 'type' must be task.proposed or task.outcome, not \"{Type}\"");
    }
}

/// <summary>The outcome of one task: accepted or not, why, and the result when there is one.</summary>
public sealed record Outcome(string TaskId, string CandidateId, string AgentId, bool Accepted, string Rationale, DateTimeOffset Timestamp) : IAxiMessage
{
    public decimal? Result { get; init; }

    public void Check()
    {
        AxiJson.NotEmpty(TaskId, "taskId");
        AxiJson.NotEmpty(CandidateId, "candidateId");
        AxiJson.NotEmpty(AgentId, "agentId");
        AxiJson.NotEmpty(Rationale, "rationale");
    }
}

/// <summary>
/// The Singular sample app: it offers one capability, <c>singular.sample</c> (add, subtract or multiply two numbers), and
/// does the arithmetic when an agent calls it. In-process and offline; it stands where a Singular app stands on the wire.
/// </summary>
public sealed class SingularSampleApp(TimeProvider? clock = null)
{
    public const string Capability = "singular.sample";

    public static readonly IReadOnlyList<string> Operations = ["add", "subtract", "multiply"];

    public TimeProvider Clock { get; } = clock ?? TimeProvider.System;

    /// <summary>The candidates the app offers an agent: one, <c>c1</c>.</summary>
    public IReadOnlyList<CapabilityCandidate> Candidates(string agentId) =>
        [new("c1", Capability, agentId) { Timestamp = Clock.GetUtcNow() }];

    public bool Offers(string capability) => capability == Capability;

    public decimal Compute(ProposalBody task) => task.Operation switch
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

    public async Task<(bool GoalReached, decimal? Result)> RunAsync(ProposalBody task, CancellationToken ct = default)
    {
        var world = new SampleWorld(app, task);
        var run = await ControlledAgent.Offline(SampleWorld.Goal(task)).RunAsync(world, maxTicks: 4, ct);
        return (run.GoalReached, world.Has(ResultReady) ? world.Result : null);
    }

    /// <summary>One tool, the operation the proposal asks for, which promises <see cref="ResultReady"/>.</summary>
    private sealed class SampleWorld(SingularSampleApp app, ProposalBody task)
        : CatalogueWorld([new Tool($"{SingularSampleApp.Capability}.{task.Operation}", [], [ResultReady], "read")], [])
    {
        public decimal? Result { get; private set; }

        public static AgentTask Goal(ProposalBody task) => new(
            $"{SingularSampleApp.Capability} {task.Operation}", $"The app computed {task.Operation} of the two numbers.", f => f.Contains(ResultReady),
            w => w.Has(ResultReady) ? 1 : 0, w => w.Has(ResultReady) ? 1 : 0, [$"{SingularSampleApp.Capability}.{task.Operation}"]);

        protected override ActionOutcome Land(Tool tool, string? observation)
        {
            Result = app.Compute(task);
            return base.Land(tool, Result.Value.ToString(CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>
/// The Application Framework host side of slice 1. It serves one configured agent: it takes a task proposed for one of
/// that agent's candidates, publishes <c>task.proposed</c>, runs the task on the Singular agent, and publishes
/// <c>task.outcome</c> to whoever subscribes (<see cref="AgentEvent"/>). A candidate offered to another agent, a
/// capability the app does not offer, or an operation it does not know is rejected, with the reason as the rationale.
/// </summary>
public sealed class AgentFrameworkHost(SingularAgent agent, string agentId)
{
    public event Action<AgentEvent>? AgentEvent;

    public string AgentId => agentId;

    public SingularAgent Agent => agent;

    private TimeProvider Clock => agent.App.Clock;

    public async Task<Outcome> HandleAsync(CapabilityCandidate candidate, TaskProposal proposal, CancellationToken ct = default)
    {
        Publish(AxiSlice.AgentEvent.TaskProposed, proposal);
        var task = proposal.Proposal;
        string rationale;
        decimal? result = null;
        if (candidate.AgentId != agentId)
            rationale = $"candidate {candidate.CandidateId} was offered to agent {candidate.AgentId}, not to {agentId}";
        else if (proposal.CandidateId != candidate.CandidateId)
            rationale = $"task {proposal.TaskId} names candidate {proposal.CandidateId}, not {candidate.CandidateId}";
        else if (!agent.App.Offers(candidate.Capability) || task.Capability != candidate.Capability)
            rationale = $"the Singular sample app offers no capability '{task.Capability}' for candidate {candidate.CandidateId}";
        else if (!SingularSampleApp.Operations.Contains(task.Operation))
            rationale = $"capability {task.Capability} has no operation '{task.Operation}' (it has {string.Join(", ", SingularSampleApp.Operations)})";
        else
        {
            var (goal, value) = await agent.RunAsync(task, ct);
            result = value;
            var numbers = $"{task.Operation}({Format(task.A)}, {Format(task.B)})";
            rationale = goal && value is { } v
                ? $"the control layer saw {SingularAgent.ResultReady} in the app registry: {numbers} = {Format(v)}"
                : $"the control layer saw no {SingularAgent.ResultReady} in the app registry for {numbers}";
        }

        var outcome = new Outcome(proposal.TaskId, proposal.CandidateId, agentId, result is not null, rationale, Clock.GetUtcNow()) { Result = result };
        Publish(AxiSlice.AgentEvent.TaskOutcome, proposal);
        return outcome;
    }

    private static string Format(decimal d) => d.ToString(CultureInfo.InvariantCulture);

    private void Publish(string type, TaskProposal proposal) =>
        AgentEvent?.Invoke(new AgentEvent(Guid.NewGuid().ToString(), type, Clock.GetUtcNow(), agentId, proposal.TaskId, proposal.CandidateId));
}

/// <summary>
/// Slice 1, one candidate at a time: it stands for Singular's proposal step (one task per candidate, no negotiation),
/// hands the task to the host and keeps the host's agent events and outcomes.
/// </summary>
public sealed class AxiSlice1Runner
{
    public const string DefaultAgentId = "agent-1";

    private readonly List<AgentEvent> _events = [];
    private readonly List<Outcome> _outcomes = [];
    private int _tasks;

    public AxiSlice1Runner(SingularSampleApp? app = null, string agentId = DefaultAgentId)
    {
        App = app ?? new SingularSampleApp();
        Host = new AgentFrameworkHost(new SingularAgent(App), agentId);
        Host.AgentEvent += _events.Add;
    }

    public SingularSampleApp App { get; }

    public AgentFrameworkHost Host { get; }

    public string AgentId => Host.AgentId;

    /// <summary>The task each proposal carries: add 2 and 3 unless set.</summary>
    public (string Operation, decimal A, decimal B) ProposedTask { get; init; } = ("add", 2, 3);

    public IReadOnlyList<AgentEvent> Events => _events;

    public IReadOnlyList<Outcome> Outcomes => _outcomes;

    /// <summary>Proposes one task for the candidate, runs it on the host, and returns the proposal with its final status.</summary>
    public async Task<TaskProposal> RunAsync(CapabilityCandidate candidate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var proposal = new TaskProposal($"t{++_tasks}", candidate.CandidateId, new ProposalBody(candidate.Capability, ProposedTask.Operation, ProposedTask.A, ProposedTask.B), TaskProposal.Proposed);
        var outcome = await Host.HandleAsync(candidate, proposal, ct);
        _outcomes.Add(outcome);
        return proposal with { Status = outcome.Accepted ? TaskProposal.Accepted : TaskProposal.Rejected };
    }
}

/// <summary>The command: run every candidate the app offers, write the events and the final outcome, say so.</summary>
public static class SliceOne
{
    public const string EventsFile = "agent-events.jsonl";
    public const string OutcomeFile = "outcome.json";
    public const string Complete = "Slice 1 complete";
    private const string Usage = "usage: --slice1 [--agent <agent-id>] [--out <dir>]";

    /// <summary>samples/Axi/runs/latest, from the project directory recorded at build time; else beside the working directory.</summary>
    public static string DefaultOutput()
    {
        var project = typeof(SliceOne).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "AxiProjectDirectory")?.Value;
        return Path.Combine(project is { Length: > 0 } && Directory.Exists(project) ? project : Directory.GetCurrentDirectory(), "runs", "latest");
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken ct = default)
    {
        var agentId = AxiSlice1Runner.DefaultAgentId;
        string? outDir = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--slice1": break;
                case "--agent" when i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]): agentId = args[++i]; break;
                case "--out" when i + 1 < args.Length: outDir = args[++i]; break;
                default:
                    await error.WriteLineAsync($"unknown or incomplete argument: {args[i]}");
                    await error.WriteLineAsync(Usage);
                    return 2;
            }
        }

        var dir = outDir ?? DefaultOutput();
        Directory.CreateDirectory(dir);
        var eventsPath = Path.Combine(dir, EventsFile);
        var outcomePath = Path.Combine(dir, OutcomeFile);
        // "latest" holds this run only: an earlier run's files never read as this one's.
        File.Delete(eventsPath);
        File.Delete(outcomePath);

        var runner = new AxiSlice1Runner(agentId: agentId);
        foreach (var candidate in runner.App.Candidates(agentId))
        {
            await output.WriteLineAsync(AxiJson.Line(candidate));
            await output.WriteLineAsync(AxiJson.Line(await runner.RunAsync(candidate, ct)));
        }

        var final = runner.Outcomes[^1];
        await File.WriteAllLinesAsync(eventsPath, runner.Events.Select(AxiJson.Line), ct);
        await File.WriteAllTextAsync(outcomePath, AxiJson.Line(final) + Environment.NewLine, ct);
        foreach (var e in runner.Events) await output.WriteLineAsync(AxiJson.Line(e));
        await output.WriteLineAsync(AxiJson.Line(final));
        if (runner.Outcomes.Any(o => !o.Accepted))
        {
            await error.WriteLineAsync($"slice 1 rejected: {string.Join("; ", runner.Outcomes.Where(o => !o.Accepted).Select(o => o.Rationale))}");
            return 1;
        }

        await output.WriteLineAsync(Complete);
        return 0;
    }
}
