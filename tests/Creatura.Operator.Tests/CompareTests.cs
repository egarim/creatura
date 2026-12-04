using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Creatura.Operator;

namespace Creatura.Operator.Tests;

/// <summary>The Compare view (docs/design-console.md, U4): the compare service, the page CompareScreen draws, and the console's /compare route.</summary>
public class CompareTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheServiceFindsTheClaimAddedForTheFirstRunAndTheOfferRemovedForTheSecond()
    {
        var first = RunModel.Read(new StringReader(Lines(
            """{"kind":"drive","truck":"Truck 1","road":"r01"}""",
            """{"kind":"claim","truck":"Truck 1","village":"alba"}""")));
        var second = RunModel.Read(new StringReader(Lines(
            """{"kind":"drive","truck":"Truck 1","road":"r01"}""",
            """{"kind":"offer","truck":"Truck 1","village":"alba"}""")));

        var diff = RunCompare.Compare("first", first, "second", second).Entries;

        Assert.Equal(2, diff.Count);
        var added = Assert.Single(diff, d => d.Change == EntryChange.Added);
        Assert.Equal("claim", added.Type);
        Assert.Equal("A", added.Run);
        var removed = Assert.Single(diff, d => d.Change == EntryChange.Removed);
        Assert.Equal("offer", removed.Type);
        Assert.Equal("B", removed.Run);
        Assert.DoesNotContain(diff, d => d.Type == "drive");
    }

    [Fact]
    public void AnEntryBothRunsHaveTwiceButOneHasThreeTimesIsAddedOnce()
    {
        var claim = """{"kind":"claim","truck":"Truck 1","village":"alba"}""";
        var a = RunModel.Read(new StringReader(Lines(claim, claim, claim)));
        var b = RunModel.Read(new StringReader(Lines(claim, claim)));

        var entry = Assert.Single(RunCompare.Diff(a, b));
        Assert.Equal(new EntryDiff(EntryChange.Added, "claim", "Truck 1", "claim alba", "A"), entry);
        Assert.Empty(RunCompare.Diff(a, a));
    }

    [Fact]
    public void TheMetricsAreTurnsVerdictDurationAndLedgerEntryCountWithTheirDifference()
    {
        var a = RunModel.Read(new StringReader(Replay(served: true)));
        var b = RunModel.Read(new StringReader(Replay(served: false, extraTick: true)));

        var result = RunCompare.Compare("a", a, "b", b);

        Assert.Equal(["turns", "verdict", "duration", "ledger entry count"], result.Metrics.Select(m => m.Metric));
        Assert.Equal(new MetricRow("turns", "2", "3", "+1"), result.Metrics[0]);
        Assert.Equal(new MetricRow("verdict", "Completed", "Failed", "differs"), result.Metrics[1]);
        Assert.Equal(new MetricRow("duration", "00:01:30", "00:02:00", "+00:00:30"), result.Metrics[2]);
        Assert.Equal(new MetricRow("ledger entry count", "2", "3", "+1"), result.Metrics[3]);

        var back = RunCompare.Compare("b", b, "a", a);
        Assert.Equal("-1", back.Metrics[0].Difference);
        Assert.Equal("-00:00:30", back.Metrics[2].Difference);
        Assert.Equal("same", RunCompare.Compare("a", a, "a2", a).Metrics[1].Difference);
        Assert.Equal("Running", RunSummary.Of("open", RunModel.Read(new StringReader(Lines("""{"kind":"drive","truck":"Truck 1"}""")))).Verdict);
    }

    [Fact]
    public void TheTableHasTheFourColumnsAndEscapesWhatTheRunsSay()
    {
        var odd = new CompareResult(new RunSummary("a", "<b>odd</b>", null, null, 0, 0), new RunSummary("b", "Completed", null, null, 0, 0),
            [new MetricRow("verdict", "<b>odd</b>", "Completed", "differs")], []);

        var html = CompareScreen.Table(odd);

        Assert.StartsWith("<table data-testid=\"comparison-table\">", html);
        Assert.Contains("<tr><th>metric</th><th>Run A value</th><th>Run B value</th><th>difference</th></tr>", html);
        Assert.Contains("&lt;b&gt;odd&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>", html);
    }

    [Fact]
    public async Task TheEndpointServesTheViewWithItsTwoSelectorsAndTheCompareButton()
    {
        var dir = Folder();
        try
        {
            var catalog = new RunCatalog([dir]);
            await using var web = await WebConsole.StartAsync(null, catalog);
            using var http = new HttpClient { BaseAddress = web.Address };

            var response = await http.GetAsync("/compare");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
            var html = await response.Content.ReadAsStringAsync();

            Assert.Contains("data-testid=\"u4-compare\"", html);
            var form = Regex.Match(html, "<form method=\"get\" action=\"/compare\">(.*?)</form>", RegexOptions.Singleline);
            Assert.True(form.Success, "one form that asks /compare again");
            foreach (var (name, testId) in new[] { ("a", "run-selector-a"), ("b", "run-selector-b") })
            {
                var select = Regex.Match(form.Value, $"<select name=\"{name}\" data-testid=\"{testId}\">(.*?)</select>", RegexOptions.Singleline);
                Assert.True(select.Success, $"a select {testId} inside the form");
                var values = Regex.Matches(select.Groups[1].Value, "<option value=\"([^\"]*)\"").Select(m => m.Groups[1].Value).Where(v => v.Length > 0).ToList();
                Assert.Equal(catalog.List().Select(r => r.Id), values);
            }

            Assert.Contains("<button type=\"submit\" data-testid=\"compare-button\">Compare</button>", form.Value);
            Assert.DoesNotContain("comparison-table", html);
            Assert.DoesNotContain("compare-error", html);

            // The run screen links each run to its Compare, the run as Run A.
            var page = await (await http.GetAsync("/")).Content.ReadAsStringAsync();
            Assert.Contains("\"/compare?a=\" + encodeURIComponent(id)", page);
            Assert.Equal("/compare?a=a%26b", CompareScreen.Link("a&b"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task CompareWithTwoDifferentRunsShowsTheComparisonTable()
    {
        var dir = Folder();
        try
        {
            var catalog = new RunCatalog([dir]);
            var a = IdOf(catalog, "served.jsonl");
            var b = IdOf(catalog, "unserved.jsonl");
            await using var web = await WebConsole.StartAsync(null, catalog);
            using var http = new HttpClient { BaseAddress = web.Address };

            // The Compare button submits the form: a GET with both selects' values.
            var response = await http.GetAsync($"/compare?a={a}&b={b}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();

            Assert.Contains("data-testid=\"u4-compare\"", html);
            Assert.Contains("<table data-testid=\"comparison-table\">", html);
            Assert.Contains("<tr><th>metric</th><th>Run A value</th><th>Run B value</th><th>difference</th></tr>", html);
            Assert.Contains("<tr><td>turns</td><td>2</td><td>3</td><td>+1</td></tr>", html);
            Assert.Contains("<tr><td>verdict</td><td>Completed</td><td>Failed</td><td>differs</td></tr>", html);
            Assert.Contains("<tr><td>duration</td><td>00:01:30</td><td>00:02:00</td><td>+00:00:30</td></tr>", html);
            Assert.Contains("<tr><td>ledger entry count</td><td>2</td><td>3</td><td>+1</td></tr>", html);
            Assert.DoesNotContain("compare-error", html);

            // The picked runs stay picked.
            Assert.Contains($"<option value=\"{a}\" selected>", Regex.Match(html, "<select name=\"a\".*?</select>", RegexOptions.Singleline).Value);
            Assert.Contains($"<option value=\"{b}\" selected>", Regex.Match(html, "<select name=\"b\".*?</select>", RegexOptions.Singleline).Value);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task CompareWithTheSameRunTwiceShowsTheErrorAndNoTable()
    {
        var dir = Folder();
        try
        {
            var catalog = new RunCatalog([dir]);
            var a = IdOf(catalog, "served.jsonl");
            await using var web = await WebConsole.StartAsync(null, catalog);
            using var http = new HttpClient { BaseAddress = web.Address };

            var response = await http.GetAsync($"/compare?a={a}&b={a}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();

            Assert.Contains("<p class=\"error\" data-testid=\"compare-error\">Select two different runs to compare</p>", html);
            Assert.DoesNotContain("comparison-table", html);
            Assert.DoesNotContain("<table", html);

            var half = await (await http.GetAsync($"/compare?a={a}")).Content.ReadAsStringAsync();
            Assert.Contains("data-testid=\"compare-error\">Select two runs to compare</p>", half);
            Assert.DoesNotContain("<table", half);

            var unknown = await http.GetAsync($"/compare?a={a}&b=missing");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            var unknownHtml = await unknown.Content.ReadAsStringAsync();
            Assert.Contains("data-testid=\"compare-error\">unknown run: missing</p>", unknownHtml);
            Assert.DoesNotContain("<table", unknownHtml);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ComparingTwoRunDirectoriesLeavesEveryFileAsItWas()
    {
        var root = Path.Combine(Path.GetTempPath(), "creatura-compare-" + Guid.NewGuid().ToString("N"));
        var dirA = Path.Combine(root, "run-a");
        var dirB = Path.Combine(root, "run-b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);
        try
        {
            File.WriteAllText(Path.Combine(dirA, "replay.jsonl"), Replay(served: true) + "\n");
            File.WriteAllText(Path.Combine(dirA, "ledger.jsonl"), """{"kind":"claim","village":"alba"}""" + "\n");
            File.WriteAllText(Path.Combine(dirB, "replay.jsonl"), Replay(served: false, extraTick: true) + "\n");
            File.WriteAllText(Path.Combine(dirB, "ledger.jsonl"), """{"kind":"offer","village":"alba"}""" + "\n");

            var before = Hashes(dirA, dirB);
            var catalog = new RunCatalog([dirA, dirB]);
            var entryA = catalog.List().Single(r => r.Path == dirA);
            var entryB = catalog.List().Single(r => r.Path == dirB);

            var result = RunCompare.Compare(entryA, entryB);
            Assert.Equal("Completed", result.A.Verdict);
            Assert.Equal("Failed", result.B.Verdict);

            // And through the page.
            await using (var web = await WebConsole.StartAsync(null, catalog))
            {
                using var http = new HttpClient { BaseAddress = web.Address };
                Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/compare?a={entryA.Id}&b={entryB.Id}")).StatusCode);
            }

            var after = Hashes(dirA, dirB);
            Assert.Equal(4, before.Count);
            Assert.Equal(before, after);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Every file under the folders, by path, with the SHA-256 of its bytes.</summary>
    private static SortedDictionary<string, string> Hashes(params string[] dirs)
    {
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var dir in dirs)
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                hashes[file] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        return hashes;
    }

    private static string IdOf(RunCatalog catalog, string file) => catalog.List().Single(r => Path.GetFileName(r.Path) == file).Id;

    /// <summary>A replay whose one tick holds the events given.</summary>
    private static string Lines(params string[] events) => string.Join("\n",
        """{"type":"header","format":"creatura.replay/1","scenario":"convoy","seed":1,"arm":"A","maxTicks":5,"trucks":[{"name":"Truck 1","start":"depot","fuelCapacity":10}]}""",
        """{"type":"tick","tick":1,"events":[""" + string.Join(",", events) + "]}");

    /// <summary>A convoy-shaped run of two ticks (three with <paramref name="extraTick"/>) with ledger events, ending served or not.</summary>
    private static string Replay(bool served, bool extraTick = false)
    {
        string At(int seconds) => T0.AddSeconds(seconds).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        var lines = new List<string>
        {
            """{"type":"header","format":"creatura.replay/1","scenario":"convoy","seed":1,"arm":"A","maxTicks":5,"trucks":[{"name":"Truck 1","start":"depot","fuelCapacity":10}]}""",
            $$"""{"type":"tick","tick":1,"events":[{"kind":"claim","truck":"Truck 1","village":"alba","at":"{{At(0)}}"},{"kind":"drive","truck":"Truck 1","road":"r01","at":"{{At(30)}}"}]}""",
            $$"""{"type":"tick","tick":2,"events":[{"kind":"release","truck":"Truck 1","village":"alba","at":"{{At(90)}}"}]}""",
        };
        if (extraTick) lines.Add($$"""{"type":"tick","tick":3,"events":[{"kind":"claim","truck":"Truck 1","village":"brea","at":"{{At(120)}}"}]}""");
        lines.Add($$"""{"type":"end","measures":{"allServed":{{(served ? "true" : "false")}}},"outcome":["done"]}""");
        return string.Join("\n", lines);
    }

    private static string Folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "creatura-compare-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "served.jsonl"), Replay(served: true) + "\n");
        File.WriteAllText(Path.Combine(dir, "unserved.jsonl"), Replay(served: false, extraTick: true) + "\n");
        return dir;
    }
}
