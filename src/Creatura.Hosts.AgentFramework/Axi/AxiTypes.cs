using System.Text.Json;
using System.Text.Json.Serialization;

namespace Creatura.Hosts.AgentFramework.Axi;

/// <summary>A capability the agent offers to take on: a name the tasks refer to, and what it does.</summary>
public sealed record AxiCapabilityCandidate(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description);

/// <summary>A task proposed for a capability: its id, the capability's name, and the capability's input as JSON.</summary>
public sealed record AxiTaskProposal(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("capability")] string Capability,
    [property: JsonPropertyName("payload")] JsonElement Payload);

/// <summary>What an <see cref="AxiAgentEvent"/> reports.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AxiAgentEventType>))]
public enum AxiAgentEventType
{
    /// <summary>A capability was proposed; <see cref="AxiAgentEvent.Data"/> is the <see cref="AxiCapabilityCandidate"/>.</summary>
    CapabilityProposed,

    /// <summary>A task was proposed; <see cref="AxiAgentEvent.Data"/> is the <see cref="AxiTaskProposal"/>.</summary>
    TaskProposed,

    /// <summary>A proposed task's outcome was recorded; <see cref="AxiAgentEvent.Data"/> is the <see cref="AxiOutcome"/>.</summary>
    OutcomeRecorded,
}

/// <summary>An event the AXI host emits: its type and the record it is about.</summary>
public sealed record AxiAgentEvent(
    [property: JsonPropertyName("eventType")] AxiAgentEventType EventType,
    [property: JsonPropertyName("data")] object Data);

/// <summary>
/// How a proposed task ended: the proposal and capability it answers, whether the capability's handler ran to the end,
/// and notes (the handler's output when it succeeded, the reason when it did not).
/// </summary>
public sealed record AxiOutcome(
    [property: JsonPropertyName("proposalId")] string ProposalId,
    [property: JsonPropertyName("capability")] string Capability,
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("notes")] string Notes);
