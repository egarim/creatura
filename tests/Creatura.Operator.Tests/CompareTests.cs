using System.Net;
using System.Text.RegularExpressions;
using Creatura.Operator;
using Creatura.Worlds.Web;

namespace Creatura.Operator.Tests;

/// <summary>The Compare view (docs/design-console.md, U4): the table CompareScreen renders, and the console's /compare route.</summary>
public class CompareTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);

    private static RunSummary Run(string id, string status) => new(id, status, T0, T0.AddMinutes(5), 3, 2);

    [Fact]
    public void TheHeaderNamesBothRunsAndTheStatusRowShowsEach()
    {
        var html = CompareScreen.Render(Run("a", "Completed"), Run("b", "Failed"));

        Assert.StartsWith("<table", html);
        Assert.Contains("<th>Field</th><th>a</th><th>b</th>", html);
        Assert.Contains("<td>Status</td><td>Completed</td><td>Failed</td>", html);
        Assert.Contains("<td>Duration</td><td>00:05:00</td><td>00:05:00</td>", html);
        Assert.Contains("<td>Turns</td><td>3</td><td>3</td>", html);
        Assert.Contains("<td>Ledger entries</td><td>2</td><td>2</td>", html);
        Assert.Contains("<td>Started</td><td>2026-11-03 12:00:00Z</td>", html);
        Assert.Contains("<td>Finished</td><td>2026-11-03 12:05:00Z</td>", html);
    }

    [Fact]
    public void TheRowsComeInTheirFixedOrder()
    {
        var html = CompareScreen.Render(Run("a", "Completed"), Run("b", "Failed"));

        string[] order = ["Status", "Started", "Finished", "Duration", "Turns", "Ledger entries"];
        var at = order.Select(f => html.IndexOf("<td>" + f + "</td>", StringComparison.Ordinal)).ToList();
        Assert.All(at, i => Assert.True(i >= 0));
        for (var i = 1; i < at.Count; i++) Assert.True(at[i - 1] < at[i], $"{order[i - 1]} comes before {order[i]}");
        Assert.True(html.IndexOf("<th>Field</th>", StringComparison.Ordinal) < at[0]);
    }

    [Fact]
    public void RunIdsAndStatusesAreEscaped()
    {
        var html = CompareScreen.Render(Run("<script>", "<b>odd</b>"), Run("b", "Completed"));

        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;b&gt;odd&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>", html);
    }

    [Fact]
    public void ASummaryIsReadFromTheRecordedLines()
    {
        var done = RunModel.Read(new StringReader(Replay(served: true)));
        var failed = RunModel.Read(new StringReader(Replay(served: false)));
        var open = RunModel.Read(new StringReader(string.Join("\n", Replay(served: true).Split('\n').SkipLast(1))));

        var summary = RunSummary.Of("a", done);
        Assert.Equal("Completed", summary.Status);
        Assert.Equal(T0, summary.Started);
        Assert.Equal(T0.AddSeconds(90), summary.Finished);
        Assert.Equal(TimeSpan.FromSeconds(90), summary.Duration);
        Assert.Equal(2, summary.Turns);
        Assert.Equal(2, summary.LedgerEntries);
        Assert.Equal("Failed", RunSummary.Of("b", failed).Status);
        Assert.Equal("Running", RunSummary.Of("c", open).Status);
        Assert.Contains("<td>Started</td><td></td>", CompareScreen.Render(new RunSummary("x", "Running", null, null, 0, 0), summary));
    }

    [Fact]
    public void ARunsCompareLinkPutsItOnTheLeft()
    {
        Assert.Equal("/compare?left=a", CompareScreen.Link("a"));
        Assert.Equal("/compare?left=a%26b", CompareScreen.Link("a&b"));
    }

    [Fact]
    public async Task TheRouteComparesTwoRunsOfTheCatalog()
    {
        var dir = Folder();
        try
        {
            var catalog = new RunCatalog([dir]);
            var ids = catalog.List().Select(r => r.Id).ToList();
            Assert.Equal(3, ids.Count);
            var a = catalog.List().Single(r => Path.GetFileName(r.Path) == "served.jsonl").Id;
            var b = catalog.List().Single(r => Path.GetFileName(r.Path) == "unserved.jsonl").Id;

            await using var web = await WebConsole.StartAsync(null, catalog);
            using var http = new HttpClient { BaseAddress = web.Address };

            var ok = await http.GetAsync($"/compare?left={a}&right={b}");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Equal("text/html", ok.Content.Headers.ContentType!.MediaType);
            var html = await ok.Content.ReadAsStringAsync();
            Assert.Contains($"<th>Field</th><th>{a}</th><th>{b}</th>", html);
            Assert.Contains("<td>Status</td><td>Completed</td><td>Failed</td>", html);
            Assert.Contains("<td>Ledger entries</td><td>2</td><td>2</td>", html);

            // Two selects, left and right, each offering every run id of the catalog, sorted.
            var sorted = ids.Order(StringComparer.Ordinal).ToList();
            foreach (var name in new[] { "left", "right" })
            {
                var select = Regex.Match(html, $"<select name=\"{name}\">(.*?)</select>", RegexOptions.Singleline);
                Assert.True(select.Success, $"a select named {name}");
                var values = Regex.Matches(select.Groups[1].Value, "<option value=\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
                Assert.Equal(sorted, values);
            }

            Assert.Contains($"<option value=\"{a}\" selected>", Regex.Match(html, "<select name=\"left\">(.*?)</select>", RegexOptions.Singleline).Value);
            Assert.Contains($"<option value=\"{b}\" selected>", Regex.Match(html, "<select name=\"right\">(.*?)</select>", RegexOptions.Singleline).Value);

            var missing = await http.GetAsync($"/compare?left={a}&right=missing");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal("unknown run: missing", await missing.Content.ReadAsStringAsync());

            foreach (var query in new[] { "", $"?left={a}", $"?right={b}", "?left=&right=" })
            {
                var bad = await http.GetAsync("/compare" + query);
                Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
                Assert.Equal("left and right are required", await bad.Content.ReadAsStringAsync());
            }

            // The run screen links each run to its Compare, the run on the left.
            var page = await (await http.GetAsync("/")).Content.ReadAsStringAsync();
            Assert.Contains("\"/compare?left=\" + encodeURIComponent(id)", page);
            Assert.Contains("a.href = compareLink(entry.id)", page);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>The run screen of a run, drawn in a browser, links to its Compare (skipped with no Chromium).</summary>
    [PageFact]
    [Trait("Category", "Browser")]
    public async Task TheRunScreenLinksToItsCompare()
    {
        var dir = Folder();
        try
        {
            var catalog = new RunCatalog([dir]);
            var a = catalog.List()[0].Id;
            await using var web = await WebConsole.StartAsync(null, catalog);
            await using var browser = await WebBrowser.LaunchAsync();
            var page = await browser.Browser.NewPageAsync();
            await page.GotoAsync(web.Address + "#/run/" + a);
            await page.WaitForSelectorAsync("a.compare");
            Assert.Equal("/compare?left=" + a, await page.GetAttributeAsync("a.compare", "href"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>A convoy-shaped run of two ticks with two ledger events, ending served or not.</summary>
    private static string Replay(bool served)
    {
        string At(int seconds) => T0.AddSeconds(seconds).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        return string.Join("\n",
            """{"type":"header","format":"creatura.replay/1","scenario":"convoy","seed":1,"arm":"A","maxTicks":5,"trucks":[{"name":"Truck 1","start":"depot","fuelCapacity":10}]}""",
            $$"""{"type":"tick","tick":1,"events":[{"kind":"claim","truck":"Truck 1","village":"alba","at":"{{At(0)}}"},{"kind":"drive","truck":"Truck 1","road":"r01","at":"{{At(30)}}"}]}""",
            $$"""{"type":"tick","tick":2,"events":[{"kind":"release","truck":"Truck 1","village":"alba","at":"{{At(90)}}"}]}""",
            $$"""{"type":"end","measures":{"allServed":{{(served ? "true" : "false")}}},"outcome":["done"]}""");
    }

    private static string Folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "creatura-compare-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "served.jsonl"), Replay(served: true) + "\n");
        File.WriteAllText(Path.Combine(dir, "unserved.jsonl"), Replay(served: false) + "\n");
        File.WriteAllText(Path.Combine(dir, "open.jsonl"), string.Join("\n", Replay(served: true).Split('\n').SkipLast(1)) + "\n");
        return dir;
    }
}
