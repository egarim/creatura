using System.Collections.ObjectModel;
using System.Text;

namespace Creatura.Operator;

/// <summary>The kinds of ledger entry the Context view counts.</summary>
public enum ContextEntryKind
{
    Claim,
    Turn,
    Handoff,
    Offer,
}

/// <summary>One ledger entry as the Context view sees it: its id, its kind and the owner who wrote it.</summary>
public sealed record ContextEntry(string Id, ContextEntryKind Kind, string Owner);

/// <summary>The shared totals: how many entries of each kind the ledger holds, across every owner.</summary>
public sealed record ContextTotals(int Claims, int Turns, int Handoffs, int Offers);

/// <summary>
/// The Context view's model (docs/design-console.md, U6): the shared totals over every owner's entries, and the
/// detailed entries of the current owner alone, in ledger order. Read-only: <see cref="Entries"/> cannot be added to
/// or removed from once built.
/// </summary>
public sealed class ContextViewModel(string owner, ContextTotals totals, IList<ContextEntry> entries)
{
    public string Owner { get; } = owner;

    public ContextTotals Totals { get; } = totals;

    public ReadOnlyCollection<ContextEntry> Entries { get; } = new(entries);

    /// <summary>The view as text: the shared totals, then the current owner's entries, one line each.</summary>
    public string Render()
    {
        var text = new StringBuilder();
        text.AppendLine($"Context for {Owner} (read-only)");
        text.AppendLine("Shared totals (all owners)");
        text.AppendLine($"  Claims: {Totals.Claims}");
        text.AppendLine($"  Turns: {Totals.Turns}");
        text.AppendLine($"  Handoffs: {Totals.Handoffs}");
        text.AppendLine($"  Offers: {Totals.Offers}");
        text.AppendLine("Your entries");
        foreach (var entry in Entries) text.AppendLine($"  {entry.Id} ({entry.Owner})");
        return text.ToString();
    }
}

/// <summary>Builds the Context view from the ledger's entries; reads them, never changes them.</summary>
public static class ContextView
{
    public static ContextViewModel ForOwner(string owner, IEnumerable<ContextEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(entries);
        int claims = 0, turns = 0, handoffs = 0, offers = 0;
        var mine = new List<ContextEntry>();
        foreach (var entry in entries)
        {
            switch (entry.Kind)
            {
                case ContextEntryKind.Claim: claims++; break;
                case ContextEntryKind.Turn: turns++; break;
                case ContextEntryKind.Handoff: handoffs++; break;
                case ContextEntryKind.Offer: offers++; break;
            }
            if (string.Equals(entry.Owner, owner, StringComparison.Ordinal)) mine.Add(entry);
        }
        return new ContextViewModel(owner, new ContextTotals(claims, turns, handoffs, offers), mine);
    }
}
