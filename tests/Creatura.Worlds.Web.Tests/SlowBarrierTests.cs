using System.Diagnostics;
using Creatura.Worlds.Web;
using Xunit.Sdk;

namespace Creatura.Worlds.Web.Tests;

/// <summary>
/// A clock the test moves by hand: a wait asked of it ends only when <see cref="Advance"/> brings the time to its end,
/// and never sleeps. The ends run inline, so what is due has happened when <see cref="Advance"/> returns.
/// </summary>
internal sealed class VirtualBarrierClock : IBarrierClock
{
    private readonly List<(long DueMs, TaskCompletionSource Done)> _pending = [];

    public long NowMs { get; private set; }

    public Task DelayAsync(int ms, CancellationToken cancellationToken = default)
    {
        if (ms <= 0)
            return Task.CompletedTask;
        var done = new TaskCompletionSource();
        _pending.Add((NowMs + ms, done));
        return done.Task;
    }

    /// <summary>
    /// Move the time on and end every wait that is due by then, earliest first. The ends run with no synchronization
    /// context (the test runner's own would queue them instead of running them inline), so they are done on return.
    /// </summary>
    public void Advance(int ms)
    {
        NowMs += ms;
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            foreach (var due in _pending.Where(p => p.DueMs <= NowMs).OrderBy(p => p.DueMs).ToList())
            {
                _pending.Remove(due);
                due.Done.SetResult();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }
}

/// <summary>A clock that moves only when it is waited on, by exactly the wait, and never sleeps. No browser.</summary>
internal sealed class FakeBarrierClock : IBarrierClock
{
    public long NowMs { get; private set; }

    /// <summary>Every wait asked of it, and whether it came back at once (it always should: no wall-clock sleep).</summary>
    public List<(int Ms, bool AtOnce)> Waits { get; } = [];

    public Task DelayAsync(int ms, CancellationToken cancellationToken = default)
    {
        NowMs += ms;
        var done = Task.CompletedTask;
        Waits.Add((ms, done.IsCompleted));
        return done;
    }
}

/// <summary>
/// The slow barrier, run deterministically: a scripted sequence (type, save through the barrier, check) on a fake clock,
/// the trace held to its exact order, and the run the same every time, with no wall-clock wait. No browser.
/// </summary>
public class SlowBarrierTests
{
    private const int DelayMs = 3000;
    private const int StepMs = 1000;

    /// <summary>What the scripted run does and sees, in order: its own actions, the barrier's steps, the app's write.</summary>
    private static async Task<(List<string> Trace, FakeBarrierClock Clock, string? Stored)> RunScriptAsync(int delayMs = DelayMs, int stepMs = StepMs)
    {
        var clock = new FakeBarrierClock();
        var barrier = new SlowBarrier("save-slow", delayMs, clock, stepMs);
        var trace = new List<string>();
        string? typed = null, stored = null;
        string[] script = ["type Buy milk", "save", "check"];
        foreach (var line in script)
        {
            trace.Add($"act {line} at {clock.NowMs}ms");
            switch (line.Split(' ')[0])
            {
                case "type":
                    typed = line["type ".Length..];
                    break;
                case "save":
                    await barrier.PassAsync(e => trace.Add(e.ToString()));
                    stored = typed;
                    trace.Add($"app stored \"{stored}\" at {clock.NowMs}ms");
                    break;
                case "check":
                    trace.Add($"data holds \"{stored}\"");
                    break;
            }
        }

        return (trace, clock, stored);
    }

    private static readonly string[] Expected =
    [
        "act type Buy milk at 0ms",
        "act save at 0ms",
        "enter save-slow at 0ms (3000ms left)",
        "wait save-slow at 0ms (3000ms left)",
        "wait save-slow at 1000ms (2000ms left)",
        "wait save-slow at 2000ms (1000ms left)",
        "release save-slow at 3000ms (0ms left)",
        "app stored \"Buy milk\" at 3000ms",
        "act check at 3000ms",
        "data holds \"Buy milk\"",
    ];

    [Fact]
    public async Task SlowBarrier_DelaysWriteByConfiguredDelay()
    {
        // A 50 ms barrier on a virtual clock; the write is submitted at t=0 and reaches the app only on the release.
        var clock = new VirtualBarrierClock();
        var barrier = new SlowBarrier("save-slow", 50, clock);
        string? stored = null;

        async Task SubmitAsync(string value)
        {
            await barrier.PassAsync().ConfigureAwait(false);
            stored = value;
        }

        Assert.Equal(0, clock.NowMs);
        var write = SubmitAsync("Buy milk");

        clock.Advance(49);
        Assert.Equal(49, clock.NowMs);
        Assert.False(write.IsCompleted, "the write finished before the delay");
        Assert.Null(stored);

        clock.Advance(1);
        Assert.Equal(50, clock.NowMs);
        Assert.True(write.IsCompleted, "the write was still held at the delay");
        await write;
        Assert.Equal("Buy milk", stored);
    }

    [Fact]
    public async Task TheScriptThroughTheSlowBarrierTracesEnterThenEachWaitThenReleaseInThatOrder()
    {
        var (trace, _, stored) = await RunScriptAsync();

        Assert.Equal(Expected, trace);
        Assert.Equal("Buy milk", stored);
        AssertBarrierOrder(trace);
    }

    [Fact]
    public async Task TheSameScriptRunTwiceGivesTheSameTrace()
    {
        var first = await RunScriptAsync();
        var second = await RunScriptAsync();

        Assert.Equal(first.Trace, second.Trace);
        Assert.Equal(first.Clock.Waits, second.Clock.Waits);
        Assert.Equal(Expected, second.Trace);
    }

    [Fact]
    public async Task TheRunIsBoundedAndNeverSleepsOnTheWallClock()
    {
        // A minute of barrier on the fake clock, in steps of 1 s: sixty waits, none of them a sleep.
        var watch = Stopwatch.StartNew();
        var (trace, clock, _) = await RunScriptAsync(delayMs: 60_000, stepMs: 1000);
        watch.Stop();

        Assert.Equal(60, clock.Waits.Count);
        Assert.All(clock.Waits, w => Assert.True(w.AtOnce && w.Ms <= 1000, $"a wait of {w.Ms}ms that did not come back at once"));
        Assert.Equal(60_000, clock.NowMs);
        Assert.Single(trace, t => t.StartsWith("release ", StringComparison.Ordinal));
        Assert.True(watch.ElapsedMilliseconds < 60_000, $"the run took {watch.ElapsedMilliseconds}ms of wall time");
    }

    [Fact]
    public async Task TheLastStepIsShortAndTheBarrierStopsAtTheDelay()
    {
        var clock = new FakeBarrierClock();
        var events = new List<SlowBarrierEvent>();
        var barrier = new SlowBarrier("s", 2500, clock, 1000);

        await barrier.PassAsync(events.Add);

        Assert.Equal(3, barrier.Steps);
        Assert.Equal([1000, 1000, 500], clock.Waits.Select(w => w.Ms));
        Assert.Equal([SlowBarrierStep.Enter, SlowBarrierStep.Wait, SlowBarrierStep.Wait, SlowBarrierStep.Wait, SlowBarrierStep.Release], events.Select(e => e.Step));
        Assert.Equal(2500, events[^1].AtMs);
    }

    [Fact]
    public async Task ABarrierWithNoDelayEntersAndReleasesWithoutWaiting()
    {
        var clock = new FakeBarrierClock();
        var events = new List<SlowBarrierEvent>();

        await new SlowBarrier("s", 0, clock).PassAsync(events.Add);

        Assert.Empty(clock.Waits);
        Assert.Equal([SlowBarrierStep.Enter, SlowBarrierStep.Release], events.Select(e => e.Step));
    }

    [Fact]
    public void TheAdaptersSlowBarrierIsTheOneBuiltAndOnlyASlowOneIs()
    {
        var slow = SlowBarrier.For(new UxBarrier { Id = "save-slow", Kind = UxBarrierKind.Slow, Url = "**/api/notes", DelayMs = 1200 }, new FakeBarrierClock());
        Assert.Equal("save-slow", slow.Id);
        Assert.Equal(1200, slow.DelayMs);
        Assert.Equal(1, slow.Steps);
        Assert.Throws<ArgumentException>(() => SlowBarrier.For(new UxBarrier { Id = "lie", Kind = UxBarrierKind.Lie }, new FakeBarrierClock()));
    }

    [Fact]
    public async Task TheMachinesClockWaitsForRealInShortSteps()
    {
        var events = new List<SlowBarrierEvent>();
        var watch = Stopwatch.StartNew();

        await new SlowBarrier("s", 40, IBarrierClock.System, 20).PassAsync(events.Add);

        Assert.True(watch.ElapsedMilliseconds >= 30, $"waited only {watch.ElapsedMilliseconds}ms");
        Assert.Equal([SlowBarrierStep.Enter, SlowBarrierStep.Wait, SlowBarrierStep.Wait, SlowBarrierStep.Release], events.Select(e => e.Step));
    }

    [Fact]
    public void AReorderedTraceFailsTheOrderCheck()
    {
        AssertBarrierOrder(Expected);
        string[] releasedFirst = [.. Expected.Where(t => !t.StartsWith("release ", StringComparison.Ordinal)).Prepend("release save-slow at 0ms (0ms left)")];
        string[] waitAfterRelease = [.. Expected, "wait save-slow at 3000ms (0ms left)"];
        string[] storedBeforeRelease = ["enter s", "app stored \"x\"", "release s"];

        Assert.ThrowsAny<XunitException>(() => AssertBarrierOrder(releasedFirst));
        Assert.ThrowsAny<XunitException>(() => AssertBarrierOrder(waitAfterRelease));
        Assert.ThrowsAny<XunitException>(() => AssertBarrierOrder(storedBeforeRelease));
    }

    /// <summary>One enter, then only waits, then one release, and the app's write after the release, never before.</summary>
    private static void AssertBarrierOrder(IReadOnlyList<string> trace)
    {
        var barrier = trace.Select((t, i) => (t, i)).Where(x => x.t.Split(' ')[0] is "enter" or "wait" or "release").ToList();
        Assert.True(barrier.Count >= 2, "no barrier in the trace");
        Assert.StartsWith("enter ", barrier[0].t);
        Assert.StartsWith("release ", barrier[^1].t);
        Assert.All(barrier[1..^1], x => Assert.StartsWith("wait ", x.t));
        var stored = trace.Select((t, i) => (t, i)).Where(x => x.t.StartsWith("app stored", StringComparison.Ordinal)).ToList();
        Assert.All(stored, x => Assert.True(x.i > barrier[^1].i, $"the app stored before the barrier released: {x.t}"));
    }
}
