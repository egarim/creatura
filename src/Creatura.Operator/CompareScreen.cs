using System.Globalization;
using System.Net;
using System.Text;

namespace Creatura.Operator;

/// <summary>
/// What the Compare view shows of one run (docs/design-console.md, U4): its id, its verdict, when its first and last
/// timed rows were written, how many ticks had rows and how many rows were ledger work. Read from the run's recorded
/// lines only; nothing is stored or written.
/// </summary>
public sealed record RunSummary(string Id, string Verdict, DateTimeOffset? Started, DateTimeOffset? Finished, int Turns, int LedgerEntries)
{
    /// <summary>The event kinds that are ledger work (docs/replay-format.md): a claim, a takeover, a release.</summary>
    public static readonly IReadOnlyList<string> LedgerKinds = ["claim", "takeover", "release"];

    /// <summary>The end measures that say whether the run reached its goal; any of them false makes the run Failed.</summary>
    public static readonly IReadOnlyList<string> SuccessMeasures = ["allServed", "success", "passed"];

    public TimeSpan? Duration => Started is { } s && Finished is { } f ? f - s : null;

    /// <summary>A run's summary from its first view (the whole run; for a pair, both creatures).</summary>
    public static RunSummary Of(string id, RunModel model)
    {
        var verdict = !model.Ended ? "Running"
            : model.Measures.Any(m => SuccessMeasures.Contains(m.Key) && m.Value == "false") ? "Failed"
            : "Completed";
        var times = model.Rows.Where(r => r.At is not null).Select(r => r.At!.Value).ToList();
        var turns = model.Rows.Where(r => r.Cell != RunModel.Judge).Select(r => r.Tick).Distinct().Count();
        var ledger = model.Rows.Count(r => LedgerKinds.Contains(r.Kind));
        return new RunSummary(id, verdict, times.Count > 0 ? times.Min() : null, times.Count > 0 ? times.Max() : null, turns, ledger);
    }
}

/// <summary>Whether an entry is in Run A only (<see cref="Added"/>) or in Run B only (<see cref="Removed"/>).</summary>
public enum EntryChange
{
    Added,
    Removed,
}

/// <summary>One entry that the two runs do not share: its change, its type (the event kind), its cell and its act, and the run it is in ("A" or "B").</summary>
public sealed record EntryDiff(EntryChange Change, string Type, string Cell, string Act, string Run);

/// <summary>One row of the comparison table: the metric, each run's value and the difference (Run B against Run A).</summary>
public sealed record MetricRow(string Metric, string A, string B, string Difference);

/// <summary>What comparing two runs gives: both summaries, the metric rows and the entries the runs do not share.</summary>
public sealed record CompareResult(RunSummary A, RunSummary B, IReadOnlyList<MetricRow> Metrics, IReadOnlyList<EntryDiff> Entries);

/// <summary>
/// The compare service of the Compare view (docs/design-console.md, U4). It reads two runs and never writes: the files are
/// opened for reading only, through the same reader as the Run view. An entry is a row of the run, matched between the
/// runs by its type, cell and act (as many times as it occurs); one in Run A only is added, one in Run B only is removed.
/// </summary>
public static class RunCompare
{
    /// <summary>The metrics, in the order the table shows them.</summary>
    public static readonly IReadOnlyList<string> Metrics = ["turns", "verdict", "duration", "ledger entry count"];

    /// <summary>Two runs of the catalog, each read through its first view (the whole run; for a pair, both creatures).</summary>
    public static CompareResult Compare(RunEntry a, RunEntry b) => Compare(a.Id, RunCatalog.Open(a)[0].Model, b.Id, RunCatalog.Open(b)[0].Model);

    public static CompareResult Compare(string idA, RunModel a, string idB, RunModel b)
    {
        var sa = RunSummary.Of(idA, a);
        var sb = RunSummary.Of(idB, b);
        return new CompareResult(sa, sb, [.. Metrics.Select(m => Row(m, sa, sb))], Diff(a, b));
    }

    /// <summary>The entries only one run has: Run A's first (added), then Run B's (removed), each in its run's order.</summary>
    public static IReadOnlyList<EntryDiff> Diff(RunModel a, RunModel b)
    {
        var inB = Count(b);
        var inA = Count(a);
        var result = new List<EntryDiff>();
        foreach (var r in a.Rows)
            if (!Take(inB, r)) result.Add(new EntryDiff(EntryChange.Added, r.Kind, r.Cell, r.Act, "A"));
        foreach (var r in b.Rows)
            if (!Take(inA, r)) result.Add(new EntryDiff(EntryChange.Removed, r.Kind, r.Cell, r.Act, "B"));
        return result;
    }

    private static Dictionary<(string, string, string), int> Count(RunModel model)
    {
        var counts = new Dictionary<(string, string, string), int>();
        foreach (var r in model.Rows) counts[(r.Kind, r.Cell, r.Act)] = counts.GetValueOrDefault((r.Kind, r.Cell, r.Act)) + 1;
        return counts;
    }

    private static bool Take(Dictionary<(string, string, string), int> counts, RunRow r)
    {
        if (counts.GetValueOrDefault((r.Kind, r.Cell, r.Act)) == 0) return false;
        counts[(r.Kind, r.Cell, r.Act)]--;
        return true;
    }

    private static MetricRow Row(string metric, RunSummary a, RunSummary b) => metric switch
    {
        "turns" => new(metric, N(a.Turns), N(b.Turns), Signed(b.Turns - a.Turns)),
        "verdict" => new(metric, a.Verdict, b.Verdict, a.Verdict == b.Verdict ? "same" : "differs"),
        "duration" => new(metric, Time(a.Duration), Time(b.Duration), a.Duration is { } da && b.Duration is { } db ? SignedTime(db - da) : ""),
        "ledger entry count" => new(metric, N(a.LedgerEntries), N(b.LedgerEntries), Signed(b.LedgerEntries - a.LedgerEntries)),
        _ => new(metric, "", "", ""),
    };

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static string Signed(int n) => n > 0 ? "+" + N(n) : N(n);

    private static string Time(TimeSpan? d) => d is { } t ? string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}") : "";

    private static string SignedTime(TimeSpan d) => d < TimeSpan.Zero ? "-" + Time(d.Negate()) : d > TimeSpan.Zero ? "+" + Time(d) : Time(d);
}

/// <summary>
/// The Compare view's page (docs/design-console.md, U4): two selects over the catalog's runs, a Compare button, and then
/// either the comparison table and the entries the runs do not share, or an error. Every value from a run is HTML-escaped.
/// The page has no script: the button submits the two selects back to <c>GET /compare</c>.
/// </summary>
public static class CompareScreen
{
    /// <summary>What the page says when both selects name the same run.</summary>
    public const string SameRun = "Select two different runs to compare";

    /// <summary>What the page says when a select is left empty.</summary>
    public const string MissingRun = "Select two runs to compare";

    /// <summary>Where a run's Compare starts, with the run as Run A.</summary>
    public static string Link(string a) => "/compare?a=" + Uri.EscapeDataString(a);

    /// <summary>The comparison table: metric, Run A value, Run B value, difference.</summary>
    public static string Table(CompareResult result)
    {
        var sb = new StringBuilder();
        sb.Append("<table data-testid=\"comparison-table\">\n");
        sb.Append("<tr><th>metric</th><th>Run A value</th><th>Run B value</th><th>difference</th></tr>\n");
        foreach (var m in result.Metrics)
            sb.Append("<tr><td>").Append(E(m.Metric)).Append("</td><td>").Append(E(m.A)).Append("</td><td>").Append(E(m.B)).Append("</td><td>").Append(E(m.Difference)).Append("</td></tr>\n");
        sb.Append("</table>\n");
        return sb.ToString();
    }

    /// <summary>
    /// The whole page. <paramref name="runs"/> fill both selects; <paramref name="a"/> and <paramref name="b"/> are the
    /// runs picked (selected in their select); then the <paramref name="result"/>, or the <paramref name="error"/>, or nothing yet.
    /// </summary>
    public static string Page(IEnumerable<RunEntry> runs, string? a, string? b, CompareResult? result, string? error)
    {
        var list = runs.ToList();
        var sb = new StringBuilder();
        sb.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<title>creatura console: compare</title>\n");
        sb.Append("<style>body{font:14px system-ui,sans-serif;margin:2em}table{border-collapse:collapse;margin-top:1em}th,td{border:1px solid #ccc;padding:.3em .8em;text-align:left}.error{color:#b00020}</style>\n");
        sb.Append("</head>\n<body>\n<main data-testid=\"u4-compare\">\n<h1>Compare</h1>\n<p>Two runs side by side. Read-only: nothing is written.</p>\n");
        sb.Append("<form method=\"get\" action=\"/compare\">\n");
        Select(sb, "a", "Run A", list, a);
        Select(sb, "b", "Run B", list, b);
        sb.Append("<button type=\"submit\" data-testid=\"compare-button\">Compare</button>\n</form>\n");
        if (error is not null) sb.Append("<p class=\"error\" data-testid=\"compare-error\">").Append(E(error)).Append("</p>\n");
        else if (result is not null)
        {
            sb.Append(Table(result));
            sb.Append("<h2>Entries</h2>\n<ul data-testid=\"comparison-entries\">\n");
            foreach (var d in result.Entries)
                sb.Append("<li>").Append(d.Change == EntryChange.Added ? "added (Run A only): " : "removed (Run B only): ")
                    .Append(E(d.Type)).Append(", ").Append(E(d.Cell)).Append(", ").Append(E(d.Act)).Append("</li>\n");
            if (result.Entries.Count == 0) sb.Append("<li>the two runs have the same entries</li>\n");
            sb.Append("</ul>\n");
        }

        sb.Append("<p><a href=\"/\">Back to the console</a></p>\n</main>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static void Select(StringBuilder sb, string name, string label, IReadOnlyList<RunEntry> runs, string? selected)
    {
        sb.Append("<label>").Append(label).Append(" <select name=\"").Append(name).Append("\" data-testid=\"run-selector-").Append(name).Append("\">\n");
        sb.Append("<option value=\"\">choose a run</option>\n");
        foreach (var r in runs)
            sb.Append("<option value=\"").Append(E(r.Id)).Append('"').Append(r.Id == selected ? " selected" : "").Append('>')
                .Append(E(r.Title)).Append(" (").Append(E(r.Id)).Append(")</option>\n");
        sb.Append("</select></label>\n");
    }

    private static string E(string text) => WebUtility.HtmlEncode(text);
}
