namespace Creatura.Hosts.AgentFramework.Axi;

/// <summary>
/// The AXI flow on the Agent Framework host: capabilities are proposed, tasks are proposed for them, every proposal
/// emits an <see cref="AxiAgentEvent"/>, and a proposed task's <see cref="AxiOutcome"/> is recorded. A task runs only
/// through a handler registered for its capability; with none, its outcome is recorded as a failure that says so.
/// The host keeps every event and outcome in order; it is safe to call from several threads.
/// </summary>
public sealed class AxiAgentHost
{
    private readonly object _gate = new();
    private readonly List<AxiCapabilityCandidate> _capabilities = [];
    private readonly Dictionary<string, Func<AxiTaskProposal, string>> _handlers = new(StringComparer.Ordinal);
    private readonly List<AxiAgentEvent> _events = [];
    private readonly List<AxiOutcome> _outcomes = [];

    /// <summary>Raised for every event, after it is recorded in <see cref="Events"/>.</summary>
    public event Action<AxiAgentEvent>? EventRaised;

    /// <summary>The capabilities proposed so far, in order.</summary>
    public IReadOnlyList<AxiCapabilityCandidate> Capabilities { get { lock (_gate) return [.. _capabilities]; } }

    /// <summary>Every event emitted so far, in order.</summary>
    public IReadOnlyList<AxiAgentEvent> Events { get { lock (_gate) return [.. _events]; } }

    /// <summary>Every outcome recorded so far, in order.</summary>
    public IReadOnlyList<AxiOutcome> Outcomes { get { lock (_gate) return [.. _outcomes]; } }

    /// <summary>Registers (or replaces) the handler that runs tasks for a capability; it returns the task's output.</summary>
    public void RegisterHandler(string capability, Func<AxiTaskProposal, string> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate) _handlers[capability] = handler;
    }

    /// <summary>Proposes a capability and emits <see cref="AxiAgentEventType.CapabilityProposed"/> with it.</summary>
    public AxiAgentEvent ProposeCapability(AxiCapabilityCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        lock (_gate) _capabilities.Add(candidate);
        return Emit(new AxiAgentEvent(AxiAgentEventType.CapabilityProposed, candidate));
    }

    /// <summary>
    /// Proposes a task: emits <see cref="AxiAgentEventType.TaskProposed"/>, runs the capability's handler if one is
    /// registered, records the outcome and emits <see cref="AxiAgentEventType.OutcomeRecorded"/>. A handler that throws
    /// gives a failed outcome with the exception's message; the exception does not escape.
    /// </summary>
    public AxiOutcome ProposeTask(AxiTaskProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        Emit(new AxiAgentEvent(AxiAgentEventType.TaskProposed, proposal));

        Func<AxiTaskProposal, string>? handler;
        lock (_gate) _handlers.TryGetValue(proposal.Capability, out handler);

        AxiOutcome outcome;
        if (handler is null)
        {
            outcome = new AxiOutcome(proposal.Id, proposal.Capability, false, $"no handler registered for capability '{proposal.Capability}'");
        }
        else
        {
            try
            {
                outcome = new AxiOutcome(proposal.Id, proposal.Capability, true, handler(proposal) ?? "");
            }
            catch (Exception ex)
            {
                outcome = new AxiOutcome(proposal.Id, proposal.Capability, false, $"handler failed: {ex.Message}");
            }
        }

        lock (_gate) _outcomes.Add(outcome);
        Emit(new AxiAgentEvent(AxiAgentEventType.OutcomeRecorded, outcome));
        return outcome;
    }

    private AxiAgentEvent Emit(AxiAgentEvent e)
    {
        lock (_gate) _events.Add(e);
        EventRaised?.Invoke(e);
        return e;
    }
}
