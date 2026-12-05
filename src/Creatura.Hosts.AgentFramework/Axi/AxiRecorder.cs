namespace Creatura.Hosts.AgentFramework.Axi;

/// <summary>A proposal with the events and outcomes recorded for it, each in the order they were added.</summary>
public sealed record AxiProposalRecord(TaskProposal Proposal, IReadOnlyList<AgentEvent> Events, IReadOnlyList<Outcome> Outcomes);

/// <summary>
/// Keeps AXI records in memory in the order they are added: capability candidates, task proposals, agent events and
/// outcomes. Nothing leaves the process. Safe to call from several threads.
/// </summary>
public sealed class AxiRecorder
{
    private readonly object _gate = new();
    private readonly List<object> _entries = [];

    /// <summary>Every record added so far, in order.</summary>
    public IReadOnlyList<object> Entries { get { lock (_gate) return [.. _entries]; } }

    public void Add(CapabilityCandidate candidate) => Append(candidate);

    public void Add(TaskProposal proposal) => Append(proposal);

    public void Add(AgentEvent agentEvent) => Append(agentEvent);

    public void Add(Outcome outcome) => Append(outcome);

    /// <summary>
    /// The proposal with <paramref name="proposalId"/> and the events and outcomes that name it; null when no such
    /// proposal was added. If the id was proposed twice, the first proposal is returned.
    /// </summary>
    public AxiProposalRecord? GetProposal(string proposalId)
    {
        lock (_gate)
        {
            var proposal = _entries.OfType<TaskProposal>().FirstOrDefault(p => p.ProposalId == proposalId);
            if (proposal is null) return null;
            var events = _entries.OfType<AgentEvent>().Where(e => e.ProposalId == proposalId).ToList();
            var outcomes = _entries.OfType<Outcome>().Where(o => o.ProposalId == proposalId).ToList();
            return new AxiProposalRecord(proposal, events, outcomes);
        }
    }

    private void Append(object entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate) _entries.Add(entry);
    }
}
