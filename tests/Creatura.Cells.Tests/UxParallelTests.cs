using Creatura.Cli;

namespace Creatura.Cells.Tests;

/// <summary>
/// Two usage errors at the same moment (issue #98). <see cref="UxCommand"/> is static, so the calls share no instance
/// state; what they must not share is the console. Each invocation gets its own <see cref="StringWriter"/>, and the
/// check replaces no process-wide stream: if the usage-error path wrote through <see cref="Console"/>, the two calls
/// would race for one destination and one writer would receive the other's text.
/// </summary>
public sealed class UxParallelTests
{
    [Fact]
    public async Task TwoUsageErrorsInParallel_KeepTheirOwnOutput()
    {
        const string firstMessage = "unknown option for ux run: --parallel-one";
        const string secondMessage = "ux compare takes two reports: before and after";
        var help = $"creatura ux --help for the options{Environment.NewLine}";
        var expectedFirst = $"{firstMessage}{Environment.NewLine}{help}";
        var expectedSecond = $"{secondMessage}{Environment.NewLine}{help}";

        // Repeated so a race, if there were one, is not left to a single lucky interleaving.
        for (var round = 0; round < 20; round++)
        {
            using var firstOutput = new StringWriter();
            using var firstError = new StringWriter();
            using var secondOutput = new StringWriter();
            using var secondError = new StringWriter();
            using var gate = new System.Threading.Barrier(2);

            var first = RunWhenBothReady(gate, ["ux", "run", "--demo", "--parallel-one", "1"], firstOutput, firstError);
            var second = RunWhenBothReady(gate, ["ux", "compare"], secondOutput, secondError);

            var codes = await Task.WhenAll(first, second);

            Assert.Equal(2, codes[0]);
            Assert.Equal(2, codes[1]);
            Assert.Equal("", firstOutput.ToString());
            Assert.Equal("", secondOutput.ToString());
            Assert.Equal(expectedFirst, firstError.ToString());
            Assert.Equal(expectedSecond, secondError.ToString());
            Assert.DoesNotContain(secondMessage, firstError.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(firstMessage, secondError.ToString(), StringComparison.Ordinal);
        }
    }

    /// <summary>Starts both calls from behind one gate, so they enter the usage-error path together.</summary>
    private static Task<int> RunWhenBothReady(System.Threading.Barrier gate, string[] args, TextWriter output, TextWriter error) =>
        Task.Factory.StartNew(
            () =>
            {
                gate.SignalAndWait();
                return UxCommand.Run(args, output, error).GetAwaiter().GetResult();
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
}
