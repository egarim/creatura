namespace Creatura.Cells;

/// <summary>What one <see cref="LedgerFolder.Sync"/> did: the folder's ledger file, what the ledger took from it, how many entries the folder gained, and the digest both now hold.</summary>
public sealed record FolderSyncReport(string File, MergeResult Taken, int Given, string Digest);

/// <summary>
/// A ledger in a folder another vessel also reaches (a shared drive, a mounted share, a stick): its <c>ledger.json</c>,
/// the file <see cref="JsonLedgerStore"/> writes, synced both ways with a ledger here. Every entry that arrives from
/// the folder is verified against the owners this ledger trusts (teammates' included), never taken on trust. The file
/// is the same bytes on Windows and Linux (canonical entries, LF line ends), so a folder written by one is read by the
/// other and both hold the same hash chain.
/// </summary>
public static class LedgerFolder
{
    public const string FileName = "ledger.json";

    /// <summary>
    /// A folder path as this system names it: written with backslashes (Windows) or forward slashes (Linux), either
    /// one, both turned into this system's separator, then made absolute.
    /// </summary>
    public static string Native(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.GetFullPath(path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>The ledger file of a folder named in either form.</summary>
    public static JsonLedgerStore Store(string folder) => new(Path.Combine(Native(folder), FileName));

    /// <summary>
    /// Syncs <paramref name="ledger"/> with the folder: the folder's entries merged into it (each verified), then the
    /// folder's file written with everything the ledger holds. The caller saves <paramref name="ledger"/> to its own store.
    /// </summary>
    public static FolderSyncReport Sync(WorkLedger ledger, string folder)
    {
        var there = Store(folder);
        var held = there.Load();
        var taken = ledger.Merge(held);
        var ids = held.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var given = ledger.Entries.Count(e => !ids.Contains(e.Id));
        there.Save(ledger);
        return new FolderSyncReport(there.Path, taken, given, ledger.Digest());
    }
}
