using System.Globalization;
using System.Text.Json.Nodes;

namespace Creatura.Cells;

/// <summary>One claim or hand-off as the Context shows it: when, which event, whose cell, which owner endorsed it, the claim it is about, its words, and its own entry id.</summary>
public sealed record ContextRow(DateTimeOffset At, string Event, string Cell, string Name, string Owner, string Claim, string Text, string Id);

/// <summary>
/// The Context: the claims and hand-offs of the verified ledger, oldest first, each with the fingerprint of the owner
/// whose key endorsed its cell, so a team's ledger, written under several owner keys (<see cref="CellHome.TrustTeammate"/>),
/// says whose work is whose. A view, never the record: a pure function of the ledger, the same on every home that holds
/// the same entries. What <c>creatura cell context</c> writes and <c>creatura-console context</c> shows.
/// </summary>
public static class ContextView
{
    public const string Format = "creatura.context/1";

    public static IReadOnlyList<ContextRow> Rows(WorkLedger ledger)
    {
        var names = ActivityStream.ActorNames(ledger);
        var rows = new List<ContextRow>();
        foreach (var entry in ledger.Entries)
        {
            if (ledger.IsRevoked(entry.Cell)) continue;
            var (label, claim, text) = entry.Kind switch
            {
                EntryKind.Claim => ("claim", entry.Id, entry.Body<ClaimPayload>().Goal),
                EntryKind.HandOff => ("hand-off", entry.ClaimRef ?? "", entry.Body<HandOffPayload>().Reason),
                _ => ((string?)null, "", ""),
            };
            if (label is null) continue;
            rows.Add(new ContextRow(entry.Timestamp, label, entry.Cell, names[entry.Cell], entry.Endorsement.OwnerFingerprint, claim, text, entry.Id));
        }
        return rows;
    }

    /// <summary>The Context as JSON: what <c>creatura cell context --json</c> writes and the console reads.</summary>
    public static string Document(WorkLedger ledger)
    {
        var entries = new JsonArray();
        foreach (var r in Rows(ledger))
        {
            entries.Add(new JsonObject
            {
                ["at"] = CellJson.Stamp(r.At),
                ["event"] = r.Event,
                ["cell"] = r.Cell,
                ["name"] = r.Name,
                ["owner"] = r.Owner,
                ["claim"] = r.Claim,
                ["text"] = r.Text,
                ["id"] = r.Id,
            });
        }
        return new JsonObject
        {
            ["format"] = Format,
            ["owners"] = new JsonArray([.. ledger.TrustedOwners.Select(CellKey.FingerprintOf).Order(StringComparer.Ordinal).Select(f => (JsonNode)f)]),
            ["entries"] = entries,
        }.ToJsonString();
    }

    /// <summary>The rows of a <c>creatura.context/1</c> document, as <see cref="Rows"/> made them.</summary>
    public static IReadOnlyList<ContextRow> Parse(string json)
    {
        var doc = JsonNode.Parse(json)!.AsObject();
        if ((string?)doc["format"] != Format) throw new FormatException($"not a {Format} document but {(string?)doc["format"] ?? "nothing"}");
        return [.. doc["entries"]!.AsArray().Select(n => n!.AsObject()).Select(o => new ContextRow(
            DateTimeOffset.Parse((string)o["at"]!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
            (string)o["event"]!, (string)o["cell"]!, (string)o["name"]!, (string)o["owner"]!, (string)o["claim"]!, (string)o["text"]!, (string?)o["id"] ?? ""))];
    }

    /// <summary>
    /// The Context as text: one line per entry, its time (UTC), then <c>claim by &lt;owner&gt;</c> or
    /// <c>hand-off from &lt;owner&gt;</c> (the owner's id, <see cref="Keys.OwnerIdOf"/>), the entry's id (and the
    /// claim a hand-off is on), the cell and its words.
    /// </summary>
    public static string Render(IReadOnlyList<ContextRow> rows)
    {
        if (rows.Count == 0) return "no claims or hand-offs in this ledger yet\n";
        var lines = rows.Select(r => r.Event == "claim"
            ? $"{CellJson.Stamp(r.At)}  claim by {r.Owner}  {r.Claim}  {r.Name} ({r.Cell}): {r.Text}"
            : $"{CellJson.Stamp(r.At)}  hand-off from {r.Owner}  {r.Id} on {r.Claim}  {r.Name} ({r.Cell}): {r.Text}");
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }
}

/// <summary>
/// The console's Context query over one ledger: the claims and hand-offs of every owner it trusts, merged from as many
/// hubs as it was synced with (<see cref="LedgerSync.Pull"/>), as <see cref="ContextView.Render"/> writes them.
/// </summary>
public static class ConsoleContext
{
    public static IReadOnlyList<ContextRow> Rows(WorkLedger store) => ContextView.Rows(store);

    public static string Query(WorkLedger store) => ContextView.Render(ContextView.Rows(store));
}
