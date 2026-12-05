using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BIT.Data.Sync;
using BIT.Data.Sync.Client;
using BIT.Data.Sync.EventArgs;
using BIT.Data.Sync.Imp;
using BIT.Data.Sync.Server;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Creatura.Cells.Sync;

/// <summary>
/// The ledger sync as a contract (docs/replaceable-services.md): brings two ledgers on disk to the same entries, both
/// ways, through a SyncFramework delta store. Which store is the provider's business, as in SyncFramework itself,
/// where an <see cref="IDeltaStore"/> is kept in memory or through EF Core: <see cref="MemoryLedgerSync"/> and
/// <see cref="EfLedgerSync"/>. A host picks one in configuration (<see cref="LedgerSyncServices.AddLedgerSync"/>).
/// </summary>
public interface ILedgerSync
{
    /// <summary>
    /// Pushes what each ledger holds to the delta store, pulls what the other pushed, merges it with every check of
    /// <see cref="WorkLedger.Merge(IEnumerable{SignedEntry})"/> and saves both. Afterwards both ledgers hold the same
    /// entries, so their <see cref="LedgerDigest"/> is the same.
    /// </summary>
    Task<LedgerSyncResult> SyncAsync(string localLedger, string remoteLedger, CancellationToken cancellationToken = default);
}

/// <summary>What one <see cref="ILedgerSync.SyncAsync"/> did: the report of each side and each ledger's digest afterwards.</summary>
public sealed record LedgerSyncResult(LedgerSyncReport Local, LedgerSyncReport Remote, string LocalHash, string RemoteHash)
{
    /// <summary>True when both ledgers ended with the same entries.</summary>
    public bool InStep => string.Equals(LocalHash, RemoteHash, StringComparison.Ordinal);
}

/// <summary>
/// The digest of what a ledger holds: SHA-256 over each entry's hash in (cell, sequence) order. Two ledgers with the
/// same digest hold the same entries. Computed from the entries; it adds nothing to them.
/// </summary>
public static class LedgerDigest
{
    public static string Of(WorkLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        var text = new StringBuilder();
        foreach (var entry in ledger.Entries.OrderBy(e => e.Cell, StringComparer.Ordinal).ThenBy(e => e.Sequence))
        {
            text.Append(entry.Id).Append(' ').Append(entry.Hash()).Append('\n');
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}

/// <summary>
/// The work both providers share: each ledger a <see cref="LedgerSyncNode"/> of one SyncFramework server, in process,
/// over the delta store the provider opens. Local pushes, remote pushes and pulls, local pulls.
/// </summary>
public abstract class DeltaStoreLedgerSync(Func<string, ILedgerStore> openLedger, Func<IReadOnlyCollection<string>> trustedOwners) : ILedgerSync
{
    /// <summary>The delta store for one sync of <paramref name="remoteLedger"/>; disposed afterwards when it is disposable.</summary>
    protected abstract IDeltaStore OpenDeltaStore(string remoteLedger);

    public async Task<LedgerSyncResult> SyncAsync(string localLedger, string remoteLedger, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localLedger);
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteLedger);
        var localPath = Path.GetFullPath(localLedger);
        var remotePath = Path.GetFullPath(remoteLedger);
        if (string.Equals(localPath, remotePath, StringComparison.Ordinal)) throw new ArgumentException("the local and the remote ledger are the same file", nameof(remoteLedger));
        var owners = trustedOwners();
        if (owners.Count == 0) throw new InvalidOperationException("a ledger sync needs at least one trusted owner key (Creatura:LedgerSync:TrustedOwners, or a home with an owner)");

        var localStore = openLedger(localPath);
        var remoteStore = openLedger(remotePath);
        var local = new WorkLedger(owners);
        var remote = new WorkLedger(owners);
        localStore.LoadInto(local);
        remoteStore.LoadInto(remote);

        var store = OpenDeltaStore(remotePath);
        try
        {
            var server = new SyncFrameworkServer(new SyncServerNode(store, null, LedgerHub.NodeId));
            var localNode = new LedgerSyncNode(local, "ledger:" + localPath, new SyncFrameworkInMemoryClient(server, LedgerHub.NodeId));
            var remoteNode = new LedgerSyncNode(remote, "ledger:" + remotePath, new SyncFrameworkInMemoryClient(server, LedgerHub.NodeId));

            var pushed = await localNode.SyncAsync(cancellationToken).ConfigureAwait(false);
            var remoteReport = await remoteNode.SyncAsync(cancellationToken).ConfigureAwait(false);
            var pulled = await localNode.PullAsync(cancellationToken).ConfigureAwait(false);
            var localReport = pushed with { Pulled = Sum(pushed.Pulled, pulled) };

            localStore.Save(local);
            remoteStore.Save(remote);
            return new LedgerSyncResult(localReport, remoteReport, LedgerDigest.Of(local), LedgerDigest.Of(remote));
        }
        finally
        {
            switch (store)
            {
                case IAsyncDisposable disposable: await disposable.DisposeAsync().ConfigureAwait(false); break;
                case IDisposable disposable: disposable.Dispose(); break;
            }
        }
    }

    private static MergeResult Sum(MergeResult a, MergeResult b) =>
        new(a.Added + b.Added, a.Duplicates + b.Duplicates, [.. a.Rejected, .. b.Rejected], a.Conflicts + b.Conflicts);
}

/// <summary>The ledger sync through SyncFramework's own in-memory delta store, new for every sync: nothing is kept between runs.</summary>
[CreaturaService(typeof(ILedgerSync))]
public sealed class MemoryLedgerSync(Func<string, ILedgerStore> openLedger, Func<IReadOnlyCollection<string>> trustedOwners)
    : DeltaStoreLedgerSync(openLedger, trustedOwners)
{
    protected override IDeltaStore OpenDeltaStore(string remoteLedger) => new MemoryDeltaStore();
}

/// <summary>
/// The ledger sync through an EF Core delta store (<see cref="EfDeltaStore"/>) in SQLite: the deltas stay in the
/// database after the sync, so a later sync, of these ledgers or others, finds them there.
/// </summary>
[CreaturaService(typeof(ILedgerSync))]
public sealed class EfLedgerSync(Func<string, ILedgerStore> openLedger, Func<IReadOnlyCollection<string>> trustedOwners, string? connectionString)
    : DeltaStoreLedgerSync(openLedger, trustedOwners)
{
    /// <summary>The database a sync uses when no connection string is configured: beside the remote ledger.</summary>
    public static string DefaultConnectionString(string remoteLedger) =>
        new SqliteConnectionStringBuilder { DataSource = remoteLedger + ".sync.db" }.ToString();

    protected override IDeltaStore OpenDeltaStore(string remoteLedger)
    {
        // No pooling: a pooled connection keeps the file open after the sync, and a caller may move or delete it.
        var builder = new SqliteConnectionStringBuilder(connectionString ?? DefaultConnectionString(remoteLedger)) { Pooling = false };
        // The delta store holds ledger entries and operations: create it, and its folder, owner-only before SQLite
        // does, so its own files (the WAL and shared memory) inherit the mode; a file that already exists is restricted
        // to its owner too, and so is a folder that already exists. In-memory databases have nothing to guard.
        var path = DatabaseFile(builder.DataSource);
        if (path is not null)
        {
            OwnerOnly.RestrictDirectory(Path.GetDirectoryName(path)!);
            try
            {
                if (!File.Exists(path)) OwnerOnly.WriteNew(path, []);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another process created it first.
            }
            OwnerOnly.Restrict(path);
        }
        var options = new DbContextOptionsBuilder<LedgerDeltaDbContext>().UseSqlite(builder.ToString()).Options;
        var context = new LedgerDeltaDbContext(options);
        context.Database.EnsureCreated();
        return new EfDeltaStore(context);
    }

    /// <summary>The full path of the database file a data source names, a <c>file:</c> URI included; null for an in-memory database.</summary>
    internal static string? DatabaseFile(string? dataSource)
    {
        if (string.IsNullOrEmpty(dataSource) || string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase)) return null;
        if (!dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(dataSource);
        var query = dataSource.IndexOf('?');
        var parameters = query < 0 ? "" : dataSource[(query + 1)..];
        if (parameters.Split('&').Any(p => string.Equals(p, "mode=memory", StringComparison.OrdinalIgnoreCase))) return null;
        var location = query < 0 ? dataSource : dataSource[..query];
        var path = location.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            ? new Uri(location).LocalPath
            : Uri.UnescapeDataString(location["file:".Length..]);
        return string.IsNullOrEmpty(path) || path == ":memory:" ? null : Path.GetFullPath(path);
    }
}

/// <summary>One delta in <see cref="LedgerDeltaDbContext"/>; its index is <see cref="Number"/>.</summary>
public sealed class LedgerDeltaRow
{
    public long Number { get; set; }

    public string DeltaId { get; set; } = "";

    public string Identity { get; set; } = "";

    public double Epoch { get; set; }

    public byte[] Operation { get; set; } = [];
}

/// <summary>A client's cursors in <see cref="LedgerDeltaDbContext"/>.</summary>
public sealed class LedgerDeltaCursorRow
{
    public string Identity { get; set; } = "";

    public string? Processed { get; set; }

    public string? Pushed { get; set; }
}

/// <summary>The EF Core model of the delta store: the deltas, one row per delta id, and the clients' cursors.</summary>
public sealed class LedgerDeltaDbContext(DbContextOptions<LedgerDeltaDbContext> options) : DbContext(options)
{
    public DbSet<LedgerDeltaRow> Deltas => Set<LedgerDeltaRow>();

    public DbSet<LedgerDeltaCursorRow> Cursors => Set<LedgerDeltaCursorRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LedgerDeltaRow>(row =>
        {
            row.ToTable("deltas");
            row.HasKey(d => d.Number);
            row.Property(d => d.Number).ValueGeneratedOnAdd();
            row.HasIndex(d => d.DeltaId).IsUnique();
        });
        modelBuilder.Entity<LedgerDeltaCursorRow>(row =>
        {
            row.ToTable("cursors");
            row.HasKey(c => c.Identity);
        });
    }
}

/// <summary>
/// A SyncFramework delta store over EF Core, as SyncFramework's own EF store is: the deltas in a
/// <see cref="LedgerDeltaDbContext"/>. A delta id is stored once, whoever pushes it; indexes are the row number,
/// zero-padded, so they sort as strings and survive a restart.
/// </summary>
public sealed class EfDeltaStore(LedgerDeltaDbContext context) : DeltaStoreBase(new MemorySequenceService(new YearSequencePrefixStrategy())), IAsyncDisposable
{
    public LedgerDeltaDbContext Context { get; } = context;

    public override async Task SaveDeltasAsync(IEnumerable<IDelta> deltas, CancellationToken cancellationToken = default)
    {
        foreach (var delta in deltas)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var saving = new SavingDeltaEventArgs(delta);
            OnSavingDelta(saving);
            if (!saving.CustomHandled && !await Context.Deltas.AnyAsync(d => d.DeltaId == delta.DeltaId, cancellationToken).ConfigureAwait(false))
            {
                Context.Deltas.Add(new LedgerDeltaRow { DeltaId = delta.DeltaId, Identity = delta.Identity ?? "", Epoch = delta.Epoch, Operation = delta.Operation ?? [] });
                await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            OnSavedDelta(new SavedDeltaEventArgs(delta, saving.CustomHandled));
        }
    }

    public override async Task<IEnumerable<IDelta>> GetDeltasFromOtherClients(string startIndex, string identity, CancellationToken cancellationToken = default)
    {
        var start = NumberOf(startIndex);
        return Read(await Context.Deltas.AsNoTracking().Where(d => d.Number > start && d.Identity != identity).OrderBy(d => d.Number).ToListAsync(cancellationToken).ConfigureAwait(false));
    }

    public override async Task<IEnumerable<IDelta>> GetDeltasAsync(string startIndex, CancellationToken cancellationToken = default)
    {
        var start = NumberOf(startIndex);
        return Read(await Context.Deltas.AsNoTracking().Where(d => d.Number > start).OrderBy(d => d.Number).ToListAsync(cancellationToken).ConfigureAwait(false));
    }

    public override async Task<IEnumerable<IDelta>> GetDeltasByIdentityAsync(string startIndex, string identity, CancellationToken cancellationToken = default)
    {
        var start = NumberOf(startIndex);
        return Read(await Context.Deltas.AsNoTracking().Where(d => d.Number > start && d.Identity == identity).OrderBy(d => d.Number).ToListAsync(cancellationToken).ConfigureAwait(false));
    }

    public override Task<int> GetDeltaCountAsync(string startIndex, string identity, CancellationToken cancellationToken = default)
    {
        var start = NumberOf(startIndex);
        return Context.Deltas.CountAsync(d => d.Number > start && d.Identity == identity, cancellationToken);
    }

    public override async Task<IDelta> GetDeltaAsync(string deltaId, CancellationToken cancellationToken)
    {
        var row = await Context.Deltas.AsNoTracking().FirstOrDefaultAsync(d => d.DeltaId == deltaId, cancellationToken).ConfigureAwait(false);
        return row is null ? null! : Read(row);
    }

    public override async Task<string> GetLastProcessedDeltaAsync(string identity, CancellationToken cancellationToken = default) =>
        (await Cursor(identity, cancellationToken).ConfigureAwait(false))?.Processed ?? "-1";

    public override async Task SetLastProcessedDeltaAsync(string Index, string identity, CancellationToken cancellationToken = default)
    {
        var cursor = await EnsureCursor(identity, cancellationToken).ConfigureAwait(false);
        cursor.Processed = Index;
        await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async Task<string> GetLastPushedDeltaAsync(string identity, CancellationToken cancellationToken = default) =>
        (await Cursor(identity, cancellationToken).ConfigureAwait(false))?.Pushed ?? "";

    public override async Task SetLastPushedDeltaAsync(string Index, string identity, CancellationToken cancellationToken = default)
    {
        var cursor = await EnsureCursor(identity, cancellationToken).ConfigureAwait(false);
        cursor.Pushed = Index;
        await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public override Task ResetDeltasStatusAsync(string identity, CancellationToken cancellationToken = default) =>
        Context.Cursors.Where(c => c.Identity == identity).ExecuteDeleteAsync(cancellationToken);

    public override Task PurgeDeltasAsync(string identity, CancellationToken cancellationToken = default) =>
        Context.Deltas.Where(d => d.Identity == identity).ExecuteDeleteAsync(cancellationToken);

    public override Task PurgeDeltaStoreAsync(CancellationToken cancellationToken) => Context.Deltas.ExecuteDeleteAsync(cancellationToken);

    public ValueTask DisposeAsync() => Context.DisposeAsync();

    /// <summary>The number in an index; anything that is not one ("-1", "", null) means from the start.</summary>
    public static long NumberOf(string? index) => long.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    public static string IndexOf(long n) => n.ToString("D19", CultureInfo.InvariantCulture);

    private static List<IDelta> Read(List<LedgerDeltaRow> rows) => [.. rows.Select(Read)];

    private static IDelta Read(LedgerDeltaRow row) => new Delta
    {
        Index = IndexOf(row.Number),
        DeltaId = row.DeltaId,
        Identity = row.Identity,
        Epoch = row.Epoch,
        Date = DateTimeOffset.FromUnixTimeMilliseconds((long)row.Epoch).UtcDateTime,
        Operation = row.Operation,
    };

    private Task<LedgerDeltaCursorRow?> Cursor(string identity, CancellationToken cancellationToken) =>
        Context.Cursors.AsNoTracking().FirstOrDefaultAsync(c => c.Identity == identity, cancellationToken);

    private async Task<LedgerDeltaCursorRow> EnsureCursor(string identity, CancellationToken cancellationToken)
    {
        var cursor = await Context.Cursors.FirstOrDefaultAsync(c => c.Identity == identity, cancellationToken).ConfigureAwait(false);
        if (cursor is null)
        {
            cursor = new LedgerDeltaCursorRow { Identity = identity };
            Context.Cursors.Add(cursor);
        }
        return cursor;
    }
}

/// <summary>
/// Registers <see cref="ILedgerSync"/> from configuration, section <c>Creatura:LedgerSync</c>:
/// <list type="bullet">
/// <item><c>Provider</c>: <c>Memory</c> (the default) or <c>EF</c> (also <c>EfCore</c>).</item>
/// <item><c>ConnectionString</c>: the SQLite database of the EF provider; by default <c>&lt;remote ledger&gt;.sync.db</c>.</item>
/// <item><c>TrustedOwners</c>: the owner public keys whose cells' entries the ledgers admit; by default the owner of
/// the <see cref="CellHome"/> in the container.</item>
/// </list>
/// The ledgers are opened through the <c>Func&lt;string, ILedgerStore&gt;</c> in the container
/// (<c>AddCreaturaServices</c> registers one for SQLite and JSON), else as JSON files.
/// </summary>
public static class LedgerSyncServices
{
    public const string Section = "Creatura:LedgerSync";

    /// <summary>Contract and the providers a configuration names, by <c>Provider</c> value.</summary>
    public static IReadOnlyDictionary<string, Type> Providers { get; } = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase)
    {
        ["Memory"] = typeof(MemoryLedgerSync),
        ["EF"] = typeof(EfLedgerSync),
        ["EfCore"] = typeof(EfLedgerSync),
    };

    public static IServiceCollection AddLedgerSync(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        var name = section["Provider"] is { Length: > 0 } configured ? configured : "Memory";
        if (!Providers.TryGetValue(name, out var provider))
            throw new InvalidOperationException($"{Section}:Provider is {string.Join(" or ", Providers.Keys)}, not {name}");
        var connectionString = section["ConnectionString"] is { Length: > 0 } text ? text : null;
        var configuredOwners = section.GetSection("TrustedOwners").GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Length > 0).ToList();

        services.TryAddSingleton<ILedgerSync>(container =>
        {
            var open = container.GetService<Func<string, ILedgerStore>>() ?? LedgerFiles.Json;
            IReadOnlyCollection<string> Owners()
            {
                if (configuredOwners.Count > 0) return configuredOwners;
                using var owner = container.GetService<CellHome>()?.LoadOwner();
                return owner is null ? [] : [owner.PublicKey];
            }
            return provider == typeof(EfLedgerSync) ? new EfLedgerSync(open, Owners, connectionString) : new MemoryLedgerSync(open, Owners);
        });
        return services;
    }
}
