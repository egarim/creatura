using System.Text.Json.Serialization;

namespace Creatura.Hosts.AgentFramework.Axi;

/// <summary>A capability an agent offers to take on: its id, its name, what it does, and its input and output shapes.</summary>
public sealed record CapabilityCandidate
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("description")] public string Description { get; init; } = "";
    [JsonPropertyName("inputSchema")] public string InputSchema { get; init; } = "";
    [JsonPropertyName("outputSchema")] public string OutputSchema { get; init; } = "";
}

/// <summary>A task proposed to an agent for one of its capabilities, and why.</summary>
public sealed record TaskProposal
{
    [JsonPropertyName("proposalId")] public string ProposalId { get; init; } = "";
    [JsonPropertyName("agentId")] public string AgentId { get; init; } = "";
    [JsonPropertyName("capabilityId")] public string CapabilityId { get; init; } = "";
    [JsonPropertyName("reason")] public string Reason { get; init; } = "";
    [JsonPropertyName("createdAtUtc")] public DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>Something that happened while a proposal ran; <see cref="Sequence"/> orders a proposal's events.</summary>
public sealed record AgentEvent
{
    [JsonPropertyName("eventId")] public string EventId { get; init; } = "";
    [JsonPropertyName("proposalId")] public string ProposalId { get; init; } = "";
    [JsonPropertyName("eventType")] public string EventType { get; init; } = "";
    [JsonPropertyName("payloadJson")] public string PayloadJson { get; init; } = "";
    [JsonPropertyName("sequence")] public long Sequence { get; init; }
    [JsonPropertyName("timestampUtc")] public DateTimeOffset TimestampUtc { get; init; }
}

/// <summary>How a proposal ended. <see cref="Status"/> is <c>completed</c> or <c>failed</c>.</summary>
public sealed record Outcome
{
    /// <summary>The status of a proposal that ran to the end.</summary>
    public const string Completed = "completed";

    /// <summary>The status of a proposal whose run threw.</summary>
    public const string Failed = "failed";

    [JsonPropertyName("proposalId")] public string ProposalId { get; init; } = "";
    [JsonPropertyName("status")] public string Status { get; init; } = "";
    [JsonPropertyName("summary")] public string Summary { get; init; } = "";
    [JsonPropertyName("resultJson")] public string ResultJson { get; init; } = "";
    [JsonPropertyName("startedAtUtc")] public DateTimeOffset StartedAtUtc { get; init; }
    [JsonPropertyName("finishedAtUtc")] public DateTimeOffset FinishedAtUtc { get; init; }

    /// <summary>True when <see cref="Status"/> is <see cref="Completed"/>; derived, so it is not serialized.</summary>
    [JsonIgnore] public bool IsSuccess => Status == Completed;
}
