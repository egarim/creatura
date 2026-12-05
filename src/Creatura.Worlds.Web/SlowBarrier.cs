namespace Creatura.Worlds.Web;

/// <summary>
/// The time a slow barrier waits on. The world's is the machine's (<see cref="System"/>); a test hands in a clock of
/// its own that moves only when it is told to wait, so a slow barrier is run without sleeping and always the same way.
/// </summary>
public interface IBarrierClock
{
    /// <summary>Milliseconds since some fixed start.</summary>
    long NowMs { get; }

    /// <summary>Wait this long.</summary>
    Task DelayAsync(int ms, CancellationToken cancellationToken = default);

    /// <summary>The machine's clock: <see cref="Task.Delay(int, CancellationToken)"/>.</summary>
    public static IBarrierClock System { get; } = new SystemBarrierClock();

    private sealed class SystemBarrierClock : IBarrierClock
    {
        public long NowMs => Environment.TickCount64;

        public Task DelayAsync(int ms, CancellationToken cancellationToken = default) => Task.Delay(ms, cancellationToken);
    }
}

/// <summary>What a slow barrier did, in the order it did it.</summary>
public enum SlowBarrierStep
{
    /// <summary>A request reached the barrier.</summary>
    Enter,

    /// <summary>The barrier held it for one step (<see cref="SlowBarrierEvent.LeftMs"/> was still to wait).</summary>
    Wait,

    /// <summary>The barrier let it go on to the app.</summary>
    Release,
}

/// <summary>One thing a slow barrier did: what, on which barrier, when by its clock, and how long it still had to wait.</summary>
public sealed record SlowBarrierEvent(string Barrier, SlowBarrierStep Step, long AtMs, int LeftMs)
{
    public override string ToString() => $"{Step.ToString().ToLowerInvariant()} {Barrier} at {AtMs}ms ({LeftMs}ms left)";
}

/// <summary>
/// The <c>slow</c> barrier's wait: a request enters, is held in steps of at most <see cref="StepMs"/> until
/// <see cref="DelayMs"/> has passed on the clock, and is released to the app. Each of those is told to the
/// <c>trace</c> handed in, so the order is a thing a test can hold it to: enter, a wait per step, release.
/// </summary>
public sealed class SlowBarrier(string id, int delayMs, IBarrierClock clock, int? stepMs = null)
{
    public string Id { get; } = id;

    public int DelayMs { get; } = Math.Max(0, delayMs);

    /// <summary>The longest single wait; the whole delay in one when not given.</summary>
    public int StepMs { get; } = Math.Max(1, stepMs ?? delayMs);

    /// <summary>The barrier for an adapter's <c>slow</c> barrier, on the given clock.</summary>
    public static SlowBarrier For(UxBarrier barrier, IBarrierClock clock, int? stepMs = null) =>
        barrier.Kind == UxBarrierKind.Slow ? new SlowBarrier(barrier.Id, barrier.DelayMs, clock, stepMs)
            : throw new ArgumentException($"{barrier.Id} is a {barrier.Kind} barrier, not a slow one", nameof(barrier));

    /// <summary>How many waits one request is held for: the delay in steps, the last one short.</summary>
    public int Steps => (DelayMs + StepMs - 1) / StepMs;

    /// <summary>
    /// Hold one request for the delay, telling <paramref name="trace"/> what happens as it happens. The waits are counted,
    /// not read off the clock, so the barrier ends after <see cref="Steps"/> waits whatever the clock does.
    /// </summary>
    public async Task PassAsync(Action<SlowBarrierEvent>? trace = null, CancellationToken cancellationToken = default)
    {
        trace?.Invoke(new SlowBarrierEvent(Id, SlowBarrierStep.Enter, clock.NowMs, DelayMs));
        for (var left = DelayMs; left > 0; left -= Math.Min(StepMs, left))
        {
            trace?.Invoke(new SlowBarrierEvent(Id, SlowBarrierStep.Wait, clock.NowMs, left));
            await clock.DelayAsync(Math.Min(StepMs, left), cancellationToken).ConfigureAwait(false);
        }

        trace?.Invoke(new SlowBarrierEvent(Id, SlowBarrierStep.Release, clock.NowMs, 0));
    }
}
