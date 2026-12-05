using System.Security.Cryptography;
using System.Text;

namespace Creatura.Cells;

/// <summary>What one <see cref="LedgerSync.Push"/> did: how many entries it wrote, and the delta file it wrote them to (null when the hub held them all).</summary>
public sealed record HubPushReport(int Sent, string? DeltaFile);

/// <summary>
/// A ledger hub kept as a folder (a shared drive, a mounted share), as Windows and Linux both name it: its
/// <c>deltas</c> directory holds one file per push, <c>&lt;hash&gt;.delta.json</c>, each in the form of
/// <see cref="JsonLedgerStore"/> (canonical entries, LF line ends), so the same bytes are read on either system. A
/// delta is never trusted: every entry pulled from one is verified by the ledger against the owners it trusts,
/// teammates' included (<see cref="Keys"/>). Deltas from several owners merge into one ledger.
/// </summary>
public static class LedgerSync
{
    public const string DeltasDirectory = "deltas";

    public const string DeltaSuffix = ".delta.json";

    /// <summary>The hub's delta directory, absolute, for a hub path written with either separator.</summary>
    public static string DeltasOf(string hubPath) => Path.GetFullPath(Path.Combine(LedgerFolder.Native(hubPath), DeltasDirectory));

    /// <summary>The delta file named <paramref name="name"/> in the hub (a push names it by its content's hash).</summary>
    public static string DeltaFile(string hubPath, string name) => Path.GetFullPath(Path.Combine(DeltasOf(hubPath), name + DeltaSuffix));

    /// <summary>The hub's delta files, in name order; none when the hub has no delta directory yet.</summary>
    public static IReadOnlyList<string> DeltaFiles(string hubPath)
    {
        var deltas = DeltasOf(hubPath);
        return Directory.Exists(deltas)
            ? [.. Directory.EnumerateFiles(deltas, "*" + DeltaSuffix).Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>
    /// Merges every entry of the hub's delta files into <paramref name="store"/>, each verified; returns what it took
    /// and what it refused. A file that is not a ledger file is refused whole, named by its file name.
    /// </summary>
    public static MergeResult Pull(WorkLedger store, string hubPath)
    {
        ArgumentNullException.ThrowIfNull(store);
        int added = 0, duplicates = 0, conflicts = 0;
        var rejected = new List<Rejection>();
        foreach (var file in DeltaFiles(hubPath))
        {
            IReadOnlyList<SignedEntry> entries;
            try
            {
                entries = new JsonLedgerStore(file).Load();
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or FormatException or KeyNotFoundException or InvalidOperationException or NotSupportedException)
            {
                rejected.Add(new Rejection(Path.GetFileName(file), "not a ledger delta file"));
                continue;
            }
            var merged = store.Merge(entries);
            added += merged.Added;
            duplicates += merged.Duplicates;
            conflicts += merged.Conflicts;
            rejected.AddRange(merged.Rejected);
        }
        return new MergeResult(added, duplicates, rejected, conflicts);
    }

    /// <summary>
    /// Writes the entries of <paramref name="store"/> the hub's deltas do not hold yet to one new delta file, named by
    /// the hash of its entries, so pushing the same entries twice writes one file. Nothing when the hub holds them all.
    /// </summary>
    public static HubPushReport Push(WorkLedger store, string hubPath)
    {
        ArgumentNullException.ThrowIfNull(store);
        var held = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in DeltaFiles(hubPath))
        {
            try
            {
                foreach (var entry in new JsonLedgerStore(file).Load()) held.Add(entry.Hash());
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or FormatException or KeyNotFoundException or InvalidOperationException or NotSupportedException)
            {
                // A file that is no delta holds nothing; Pull refuses it.
            }
        }

        var delta = new WorkLedger(store.TrustedOwners);
        var fresh = store.Entries.Where(e => !held.Contains(e.Hash())).ToList();
        if (fresh.Count == 0) return new HubPushReport(0, null);
        delta.MergeVerified(fresh);

        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", fresh.Select(e => e.Hash())))))[..32];
        OwnerOnly.CreateDirectory(LedgerFolder.Native(hubPath));
        OwnerOnly.CreateDirectory(DeltasOf(hubPath));
        var path = DeltaFile(hubPath, name);
        new JsonLedgerStore(path).Save(delta);
        return new HubPushReport(fresh.Count, path);
    }
}
