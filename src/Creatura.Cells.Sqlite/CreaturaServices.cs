using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Creatura.Cells.Sqlite;

/// <summary>
/// The default providers of the outside-facing services (docs/replaceable-services.md): each contract a
/// <see cref="CreaturaServiceAttribute"/> names, mapped to the class that provided it before there was a contract.
/// <see cref="AddCreaturaServices"/> registers them with <c>TryAdd</c>, so a provider registered before it wins, and
/// one registered after it replaces the default for every caller that resolves the contract.
/// </summary>
public static class CreaturaServices
{
    /// <summary>Contract and default provider, one row per contract.</summary>
    public static IReadOnlyDictionary<Type, Type> Defaults { get; } = new Dictionary<Type, Type>
    {
        [typeof(ILedgerStore)] = typeof(SqliteLedgerStore),
        [typeof(IVesselSource)] = typeof(PlatformVesselSource),
        [typeof(IRecordStore)] = typeof(JsonRecordStore),
    };

    /// <summary>
    /// The home (<paramref name="home"/>, else <c>~/.creatura</c>) and the default provider of each contract in
    /// <see cref="Defaults"/>, as singletons: the ledger in <c>&lt;home&gt;/ledger.db</c>, this machine as the vessel,
    /// records under <c>&lt;home&gt;/records</c>.
    /// </summary>
    public static IServiceCollection AddCreaturaServices(this IServiceCollection services, CellHome? home = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (home is not null) services.TryAddSingleton(home);
        else services.TryAddSingleton(_ => new CellHome());
        services.TryAddSingleton<ILedgerStore>(provider => SqliteLedgerStore.For(provider.GetRequiredService<CellHome>()));
        services.TryAddSingleton<IVesselSource, PlatformVesselSource>();
        services.TryAddSingleton<IRecordStore>(provider => provider.GetRequiredService<CellHome>().Records);
        return services;
    }
}
