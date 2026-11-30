using System.Globalization;
using System.Net;
using System.Text;

namespace Creatura.Operator;

/// <summary>
/// What the Compare view shows of one run (docs/design-console.md, U4): its id, whether it ended and how, when its first
/// and last timed rows were written, how many ticks had rows and how many rows were ledger work. Read from the run's
/// recorded lines only; nothing is stored or written.
/// </summary>
public sealed record RunSummary(string Id, string Status, DateTimeOffset? Started, DateTimeOffset? Finished, int Turns, int LedgerEntries)
{
    /// <summary>The event kinds that are ledger work (docs/replay-format.md): a claim, a takeover, a release.</summary>
    public static readonly IReadOnlyList<string> LedgerKinds = ["claim", "takeover", "release"];

    /// <summary>The end measures that say whether the run reached its goal; any of them false makes the run Failed.</summary>
    public static readonly IReadOnlyList<string> SuccessMeasures = ["allServed", "success", "passed"];

    public TimeSpan? Duration => Started is { } s && Finished is { } f ? f - s : null;

    /// <summary>A run's summary from its first view (the whole run; for a pair, both creatures).</summary>
    public static RunSummary Of(string id, RunModel model)
    {
        var status = !model.Ended ? "Running"
            : model.Measures.Any(m => SuccessMeasures.Contains(m.Key) && m.Value == "false") ? "Failed"
            : "Completed";
        var times = model.Rows.Where(r => r.At is not null).Select(r => r.At!.Value).ToList();
        var turns = model.Rows.Where(r => r.Cell != RunModel.Judge).Select(r => r.Tick).Distinct().Count();
        var ledger = model.Rows.Count(r => LedgerKinds.Contains(r.Kind));
        return new RunSummary(id, status, times.Count > 0 ? times.Min() : null, times.Count > 0 ? times.Max() : null, turns, ledger);
    }
}

/// <summary>
/// The Compare view (docs/design-console.md, U4): two runs of the catalog side by side, one row per field, in a fixed
/// order. Every value from a run is HTML-escaped. The page around the table picks the two runs with two selects whose
/// options are the catalog's run ids, sorted.
/// </summary>
public static class CompareScreen
{
    /// <summary>The rows, in the order they are shown.</summary>
    public static readonly IReadOnlyList<string> Fields = ["Status", "Started", "Finished", "Duration", "Turns", "Ledger entries"];

    /// <summary>Where a run's Compare starts, with the run on the left.</summary>
    public static string Link(string left) => "/compare?left=" + Uri.EscapeDataString(left);

    public static string Render(RunSummary left, RunSummary right)
    {
        var sb = new StringBuilder();
        sb.Append("<table class=\"compare\">\n");
        sb.Append("<tr><th>Field</th><th>").Append(E(left.Id)).Append("</th><th>").Append(E(right.Id)).Append("</th></tr>\n");
        foreach (var field in Fields)
            sb.Append("<tr><td>").Append(E(field)).Append("</td><td>").Append(E(Value(left, field))).Append("</td><td>").Append(E(Value(right, field))).Append("</td></tr>\n");
        sb.Append("</table>\n");
        return sb.ToString();
    }

    /// <summary>The whole page: the two selects over <paramref name="ids"/>, then the table.</summary>
    public static string Page(RunSummary left, RunSummary right, IEnumerable<string> ids)
    {
        var sorted = ids.Distinct().Order(StringComparer.Ordinal).ToList();
        var sb = new StringBuilder();
        sb.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<title>creatura console: compare</title>\n");
        sb.Append("<style>body{font:14px system-ui,sans-serif;margin:2em}table{border-collapse:collapse}th,td{border:1px solid #ccc;padding:.3em .8em;text-align:left}</style>\n");
        sb.Append("</head>\n<body>\n<h1>Compare</h1>\n<form method=\"get\" action=\"/compare\">\n");
        Select(sb, "left", sorted, left.Id);
        Select(sb, "right", sorted, right.Id);
        sb.Append("<button type=\"submit\">Compare</button>\n</form>\n");
        sb.Append(Render(left, right));
        sb.Append("<p><a href=\"/\">Back to the console</a></p>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static void Select(StringBuilder sb, string name, IReadOnlyList<string> ids, string selected)
    {
        sb.Append("<select name=\"").Append(name).Append("\">\n");
        foreach (var id in ids)
            sb.Append("<option value=\"").Append(E(id)).Append('"').Append(id == selected ? " selected" : "").Append('>').Append(E(id)).Append("</option>\n");
        sb.Append("</select>\n");
    }

    private static string Value(RunSummary run, string field) => field switch
    {
        "Status" => run.Status,
        "Started" => Time(run.Started),
        "Finished" => Time(run.Finished),
        "Duration" => run.Duration is { } d ? string.Create(CultureInfo.InvariantCulture, $"{(int)d.TotalHours:00}:{d.Minutes:00}:{d.Seconds:00}") : "",
        "Turns" => run.Turns.ToString(CultureInfo.InvariantCulture),
        "Ledger entries" => run.LedgerEntries.ToString(CultureInfo.InvariantCulture),
        _ => "",
    };

    private static string Time(DateTimeOffset? at) => at is { } t ? t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture) : "";

    private static string E(string text) => WebUtility.HtmlEncode(text);
}
