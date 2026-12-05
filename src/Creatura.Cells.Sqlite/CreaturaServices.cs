using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Creatura.Cells.Sqlite;

/// <summary>
/// The service container of the cells (docs/replaceable-services.md): each contract a
/// <see cref="CreaturaServiceAttribute"/> names in the cells' assemblies, mapped to its default provider, the class
/// that provided it before there was a contract. <see cref="AddCreaturaServices"/> registers them with <c>TryAdd</c>,
/// so a provider registered before it wins, and one registered after it replaces the default for every caller that
/// resolves the contract. Assemblies other than a provider's own get it through its contract, never with <c>new</c>.
/// </summary>
public static class CreaturaServices
{
    /// <summary>Contract and default provider, one row per contract this container registers.</summary>
    public static IReadOnlyDictionary<Type, Type> Defaults { get; } = new Dictionary<Type, Type>
    {
        [typeof(ILedgerStore)] = typeof(SqliteLedgerStore),
        [typeof(IVesselSource)] = typeof(PlatformVesselSource),
        [typeof(IRecordStore)] = typeof(JsonRecordStore),
    };

    /// <summary>
    /// The home (<paramref name="home"/>, else <c>~/.creatura</c>) and the default provider of each contract in
    /// <see cref="Defaults"/>, as singletons: the ledger in <c>&lt;home&gt;/ledger.db</c>, this machine as the vessel,
    /// records under <c>&lt;home&gt;/records</c>. Also a <c>Func&lt;string, ILedgerStore&gt;</c> that opens the ledger
    /// at a path (<see cref="OpenLedger"/>), for services that work on ledgers other than the home's.
    /// </summary>
    public static IServiceCollection AddCreaturaServices(this IServiceCollection services, CellHome? home = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (home is not null) services.TryAddSingleton(home);
        else services.TryAddSingleton(_ => new CellHome());
        services.TryAddSingleton<ILedgerStore>(provider => SqliteLedgerStore.For(provider.GetRequiredService<CellHome>()));
        services.TryAddSingleton<IVesselSource, PlatformVesselSource>();
        services.TryAddSingleton<IRecordStore>(provider => provider.GetRequiredService<CellHome>().Records);
        services.TryAddSingleton<Func<string, ILedgerStore>>(OpenLedger);
        return services;
    }

    /// <summary>The default providers for <paramref name="home"/> (else <c>~/.creatura</c>), built into a container.</summary>
    public static ServiceProvider Build(CellHome? home = null) => new ServiceCollection().AddCreaturaServices(home).BuildServiceProvider();

    /// <summary>
    /// The default provider of <typeparamref name="T"/> for <paramref name="home"/>, resolved from a container of its own:
    /// for callers with no container, such as the command. None of the defaults holds anything to dispose.
    /// </summary>
    public static T Resolve<T>(CellHome? home = null) where T : notnull => Build(home).GetRequiredService<T>();

    /// <summary>The ledger at <paramref name="path"/>: SQLite for a <c>.db</c> file, JSON otherwise.</summary>
    public static ILedgerStore OpenLedger(string path) =>
        string.Equals(System.IO.Path.GetExtension(path), ".db", StringComparison.OrdinalIgnoreCase) ? new SqliteLedgerStore(path) : LedgerFiles.Json(path);
}
