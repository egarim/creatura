using Creatura.Worlds.Terminal;

namespace Creatura.Worlds.Terminal.Tests;

/// <summary>
/// T3 (docs/design-terminal-worlds.md): a wait that exceeds its bound fails honestly and says what it was waiting for.
/// The application's latency is the script's; the bound is the world's.
/// </summary>
public class DelayedResponseTests
{
    // The reply is due long after this test has finished, so no assert can race the machine clock: the delayed step is
    // never pumped during the test. The wait still ends on its own 150 ms bound, not on the reply.
    private const int ReplyBeyondTheTestMs = 30_000;

    [Fact]
    public async Task AWaitThatExceedsItsBoundFailsAndSaysWhatItWaitedFor()
    {
        var terminal = new SimulatedTerminal(
            [SimulatedStep.Line("go", "RESULT:done\n", delayMs: ReplyBeyondTheTestMs)],
            screen: "READY\n");
        await using var world = await TestWorlds.OpenAsync(
            terminal,
            options: new TerminalWorldOptions { WaitTimeoutMs = 150, SettleMs = 0 });

        Assert.True(world.Act("line", "go").Succeeded);

        var wait = world.Act("wait-for-text", "RESULT:done");
        Assert.False(wait.Succeeded);
        Assert.Contains("not seen within 150ms", wait.Observation);
        Assert.Contains("RESULT:done", wait.Observation);
        Assert.Equal(ActionVerdict.HonestFailure, ((IWorldView)world).Verdict(world.Tool("wait-for-text")!, wait));
        Assert.DoesNotContain("RESULT:done", world.Current.Screen);
    }
}
