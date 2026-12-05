namespace Creatura.Hosts.AgentFramework.Axi;

/// <summary>
/// Wraps one agent run for a proposal and records it in an <see cref="AxiRecorder"/>: an <see cref="AgentEvent"/> of
/// type <c>started</c> before the run, then an <see cref="Outcome"/>: <c>completed</c> when the run returns,
/// <c>failed</c> (with the exception's message as the summary) when it throws, and the exception is rethrown.
/// It records only; it does not change what the run does.
/// </summary>
public sealed class AxiAgentMiddleware(AxiRecorder recorder, string proposalId, TimeProvider? clock = null)
{
    public const string Started = "started";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long _sequence;

    public async Task RunAsync(Func<CancellationToken, Task> run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        var startedAt = _clock.GetUtcNow();
        var sequence = Interlocked.Increment(ref _sequence);
        recorder.Add(new AgentEvent
        {
            EventId = $"{proposalId}:{sequence}",
            ProposalId = proposalId,
            EventType = Started,
            Sequence = sequence,
            TimestampUtc = startedAt,
        });

        try
        {
            await run(cancellationToken);
        }
        catch (Exception ex)
        {
            recorder.Add(new Outcome
            {
                ProposalId = proposalId,
                Status = Outcome.Failed,
                Summary = ex.Message,
                StartedAtUtc = startedAt,
                FinishedAtUtc = _clock.GetUtcNow(),
            });
            throw;
        }

        recorder.Add(new Outcome
        {
            ProposalId = proposalId,
            Status = Outcome.Completed,
            StartedAtUtc = startedAt,
            FinishedAtUtc = _clock.GetUtcNow(),
        });
    }
}
