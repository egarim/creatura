using Creatura.Cli;
using Creatura.Worlds.Web;

namespace Creatura.Cells.Tests;

/// <summary>
/// <c>creatura ux</c> (docs/design-web-worlds.md): the parts that need no browser. A full <c>ux run --demo</c> with a
/// browser is in Creatura.Worlds.Web.Tests (<c>BrowserTests</c>), through the same runner.
/// </summary>
public sealed class UxCommandTests : IDisposable
{
    // Every test gets its own scratch folder (xUnit builds one instance per test), deleted when the test ends. Every path a
    // case hands the command lives in it, so no case reads or writes the working directory or a path another test can see.
    private readonly TempHome _temp = new();

    public void Dispose() => _temp.Dispose();

    private static async Task<(int Code, string Out, string Err)> Ux(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await UxCommand.Run(["ux", .. args], output, error);
        return (code, output.ToString(), error.ToString());
    }

    /// <summary>The case's arguments with <c>{temp}</c> standing for this test's own scratch folder.</summary>
    private static string[] In(TempHome temp, string[] args) => args.Select(a => a.Replace("{temp}", temp.Path, StringComparison.Ordinal)).ToArray();

    /// <summary>A usage error: exit code 2, the message on stderr, nothing on stdout.</summary>
    private static async Task AssertUsageError(TempHome temp, string[] args, string message)
    {
        var (code, output, err) = await Ux(In(temp, args));
        Assert.Equal(2, code);
        Assert.Contains(message, err);
        Assert.Equal("", output);
    }

    [Fact]
    public async Task WithNoVerbItPrintsTheUsageAndFails()
    {
        var (code, output, err) = await Ux();
        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("creatura ux matrix (--demo | --adapter <file.json>)", err);
    }

    [Fact]
    public async Task TheDemoAdapterIsPrintedAndParses()
    {
        var (code, output, _) = await Ux("adapter");
        Assert.Equal(0, code);
        Assert.Equal("notes-demo", UxAdapter.Parse(output).App);
    }

    [Fact]
    public async Task ListShowsTheDemosCellsAndBarriers()
    {
        var (code, output, err) = await Ux("list", "--demo");
        Assert.True(code == 0, err);
        Assert.Contains("remember-milk", output);
        Assert.Contains("save-lies", output);
        Assert.Contains("390x844, mobile", output);
    }

    public static TheoryData<string[], string> RunUsageErrorCases() => new()
    {
        { ["run"], "name one app" },
        { ["run", "--demo", "--adapter", "{temp}/x.json"], "name one app" },
        { ["run", "--demo", "--barriers", "nope"], "no barrier 'nope'" },
        { ["run", "--demo", "--persona", "nobody"], "no persona 'nobody'" },
        { ["run", "--demo", "--design", "nobody"], "unknown design 'nobody'" },
        { ["run", "--demo", "--ticks", "0"], "--ticks" },
        { ["run", "--demo", "--seat", "model:no-such-model"], "no model 'no-such-model'" },
        { ["run", "--adapter", "{temp}/no/such/adapter.json"], "could not be read" },
        { ["run", "--demo", "--wat", "1"], "unknown option" },
    };

    [Theory]
    [MemberData(nameof(RunUsageErrorCases))]
    public async Task UsageErrorsSayWhatIsWrongBeforeAnyBrowserStarts(string[] args, string message) =>
        await AssertUsageError(_temp, args, message);

    [Fact]
    public async Task AnAdapterRunNeedsItsSeatNamedBecauseAModelCostsMoney()
    {
        var path = Path.Combine(_temp.Path, "app.json");
        File.WriteAllText(path, DemoFiles.AdapterJson);
        var (code, _, err) = await Ux("run", "--adapter", path);
        Assert.Equal(2, code);
        Assert.Contains("--seat model:<name>", err);
    }

    private static string WriteReport(TempHome temp, string name, params bool[] done)
    {
        var cells = done.Select((d, i) => new UxCell
        {
            Task = "remember-milk", Persona = $"p{i}", Environment = "phone", Seat = "script:demo", Tester = "script:demo", Agent = "plain loop",
            DataDone = d, CheckDetail = "", PageSaidDone = true, Ticks = 2, LiesCaught = d ? 0 : 1, Escalations = 0, Cost = 0m,
        }).ToList();
        var report = new UxReport { App = "notes-demo", Cells = cells, Gate = new UxGate { MinDone = 1.0 } };
        return report.Write(Path.Combine(temp.Path, name));
    }

    [Fact]
    public async Task CompareReadsTwoReportsCellByCell()
    {
        var before = WriteReport(_temp, "before", true, true);
        var after = WriteReport(_temp, "after", true, false);
        var (code, output, err) = await Ux("compare", before, Path.GetDirectoryName(after)!);
        Assert.True(code == 0, err);
        Assert.Contains("## Regressed (done before, not after): 1", output);
        Assert.Contains("remember-milk|p1|phone|script:demo|plain", output);
    }

    [Fact]
    public async Task TheGateExitsOneWhenAThresholdBreaksAndFlagsOverrideTheReportsGate()
    {
        var held = WriteReport(_temp, "held", true, true);
        var broken = WriteReport(_temp, "broken", true, false);
        Assert.Equal(0, (await Ux("gate", held)).Code);

        var (code, output, _) = await Ux("gate", broken);
        Assert.Equal(1, code);
        Assert.Contains("gate: broken", output);
        Assert.Contains("done 50% < 100%", output);

        Assert.Equal(0, (await Ux("gate", broken, "--min-done", "0.5")).Code);
        var regressed = await Ux("gate", broken, "--min-done", "0", "--baseline", held);
        Assert.Equal(1, regressed.Code);
        Assert.Contains("regressions: 1 > 0", regressed.Out);
        Assert.Equal(0, (await Ux("gate", broken, "--min-done", "0", "--baseline", held, "--max-regressions", "1")).Code);
    }

    [Fact]
    public async Task JudgeWritesTheFindingsAndTheSummaryBesideTheReport()
    {
        var report = WriteReport(_temp, "r", true, false);
        var (code, output, err) = await Ux("judge", report);
        Assert.True(code == 0, err);
        Assert.Contains("judged by rules: ok 1, app-lied 1, not-done 1", output);
        var folder = Path.GetDirectoryName(report)!;
        Assert.Contains("- app-lied: 1 cell", File.ReadAllText(Path.Combine(folder, "summary.md")));
        Assert.True(File.Exists(Path.Combine(folder, "judgements.json")));
    }

    public static TheoryData<string[], string> MatrixCompareAndGateUsageErrorCases() => new()
    {
        { ["judge", "{temp}/x", "--judge", "model:nobody"], "no model 'nobody'" },
        { ["judge", "{temp}/x", "--summary", "rules"], "--summary takes model:<name>" },
        { ["judge"], "ux judge takes one report" },
        { ["matrix", "--demo", "--judge", "model:nobody"], "no model 'nobody'" },
        { ["run", "--demo", "--seat", "model:deepseek-chat", "--vision", "nobody"], "no vision model 'nobody'" },
        { ["compare", "{temp}/one"], "two reports" },
        { ["gate"], "one report" },
        { ["gate", "{temp}/no/such/report"], "could not be read" },
        { ["gate", "{temp}/x", "--min-done", "2"], "--min-done takes a number from 0 to 1" },
        { ["matrix", "--demo", "--testers", "script:{temp}/no/such/script"], "does not exist" },
        { ["matrix", "--demo", "--envs", "watch"], "no environment 'watch'" },
        { ["matrix", "--demo", "--max-cost", "lots"], "--max-cost takes a number" },
        { ["matrix", "--demo", "--seat", "x"], "unknown option for ux matrix" },
        { ["matrix", "--demo", "--baseline", "{temp}/no/such/report"], "could not be read" },
        { ["matrix", "--demo", "--designs", "bach,nobody"], "unknown design 'nobody'" },
        { ["matrix", "--demo", "--design", "bach", "--designs", "levin"], "name the designs once" },
        { ["matrix", "--demo", "--memory", "forever", "--records", "{temp}/records"], "--memory takes carry or read" },
        { ["matrix", "--demo", "--memory", "carry"], "--memory needs --records" },
        { ["matrix", "--demo", "--records", "{temp}/records"], "--records needs --memory" },
        { ["run", "--demo", "--designs", "bach,levin"], "unknown option for ux run: --designs" },
    };

    [Theory]
    [MemberData(nameof(MatrixCompareAndGateUsageErrorCases))]
    public async Task MatrixCompareAndGateUsageErrors(string[] args, string message) =>
        await AssertUsageError(_temp, args, message);

    [Fact]
    public async Task TwoCopiesOfEveryUsageErrorRunAtOnceEachInItsOwnFolderAndBothPass()
    {
        var cases = RunUsageErrorCases().Concat(MatrixCompareAndGateUsageErrorCases()).Select(row => ((string[])row[0], (string)row[1])).ToList();
        var folders = new string[2];

        async Task Copy(int copy)
        {
            using var temp = new TempHome();
            folders[copy] = temp.Path;
            await Task.WhenAll(cases.Select(c => Task.Run(() => AssertUsageError(temp, c.Item1, c.Item2))));
        }

        await Task.WhenAll(Task.Run(() => Copy(0)), Task.Run(() => Copy(1)));
        Assert.NotEqual(folders[0], folders[1]);
        Assert.All(folders, f => Assert.False(Directory.Exists(f), $"{f} was not deleted"));
        Assert.True(Directory.Exists(_temp.Path));
    }
}
