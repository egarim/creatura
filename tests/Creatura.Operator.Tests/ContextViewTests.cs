using Creatura.Operator;

namespace Creatura.Operator.Tests;

/// <summary>The Context view (docs/design-console.md, U6): shared totals across owners, details for the current owner only.</summary>
public class ContextViewTests
{
    private static List<ContextEntry> Ledger() =>
    [
        new("claim-1", ContextEntryKind.Claim, "alice"),
        new("claim-3", ContextEntryKind.Claim, "bob"),
        new("turn-2", ContextEntryKind.Turn, "alice"),
        new("offer-4", ContextEntryKind.Offer, "bob"),
    ];

    [Fact]
    public void TotalsCountEveryOwnerAndEntriesHoldOnlyTheCurrentOwners()
    {
        var view = ContextView.ForOwner("alice", Ledger());

        Assert.Equal(2, view.Totals.Claims);
        Assert.Equal(1, view.Totals.Turns);
        Assert.Equal(1, view.Totals.Offers);
        Assert.Equal(0, view.Totals.Handoffs);
        Assert.Equal(["claim-1", "turn-2"], view.Entries.Select(e => e.Id));
        Assert.All(view.Entries, e => Assert.Equal("alice", e.Owner));
    }

    [Fact]
    public void RenderedTextShowsTheCurrentOwnersEntriesAndNoOneElses()
    {
        var text = ContextView.ForOwner("alice", Ledger()).Render();

        Assert.Contains("claim-1 (alice)", text);
        Assert.Contains("turn-2 (alice)", text);
        Assert.DoesNotContain("claim-3 (bob)", text);
        Assert.DoesNotContain("offer-4 (bob)", text);
    }

    [Fact]
    public void ForOwnerDoesNotChangeTheEntries()
    {
        var entries = Ledger();
        var before = entries.ToList();

        ContextView.ForOwner("alice", entries);

        Assert.Equal(before.Count, entries.Count);
        Assert.Equal(before, entries);
    }

    [Fact]
    public void AnEmptyLedgerShowsZeroTotalsAndNoEntries()
    {
        var view = ContextView.ForOwner("alice", []);
        var lines = view.Render().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        Assert.Empty(view.Entries);
        var shared = Array.IndexOf(lines, "Shared totals (all owners)");
        Assert.True(shared >= 0);
        Assert.Equal(["Claims: 0", "Turns: 0", "Handoffs: 0", "Offers: 0"], lines[(shared + 1)..(shared + 5)]);
        Assert.Equal("Your entries", lines[^1]);
    }

    [Fact]
    public void EntriesCannotBeAddedToOrRemovedFrom()
    {
        var view = ContextView.ForOwner("alice", Ledger());
        var asCollection = (ICollection<ContextEntry>)view.Entries;
        var asList = (IList<ContextEntry>)view.Entries;

        Assert.True(asCollection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => asCollection.Add(new("turn-9", ContextEntryKind.Turn, "alice")));
        Assert.Throws<NotSupportedException>(() => asCollection.Remove(view.Entries[0]));
        Assert.Throws<NotSupportedException>(() => asList.RemoveAt(0));
        Assert.Throws<NotSupportedException>(() => asCollection.Clear());
        Assert.Equal(2, view.Entries.Count);
    }

    [Fact]
    public void TheDesignDocDescribesTheContextView()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Creatura.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var doc = File.ReadAllText(Path.Combine(dir.FullName, "docs", "design-console.md"));

        var start = doc.IndexOf("\n## Context\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/design-console.md has no \"## Context\" section");
        var end = doc.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        var section = end < 0 ? doc[start..] : doc[start..end];
        Assert.Contains("read-only", section);
        Assert.Contains("across all owners", section);
        Assert.Contains("only for the current owner", section);
    }
}
