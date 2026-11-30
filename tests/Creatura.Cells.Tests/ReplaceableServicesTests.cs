using System.Reflection;
using Creatura.Cells.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Creatura.Cells.Tests;

/// <summary>
/// T-CRE-02 (docs/replaceable-services.md): every outside-facing service is a provider behind a public contract, the
/// container resolves the original class by default, and a provider registered in its place is the one callers get.
/// </summary>
public sealed class ReplaceableServicesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    /// <summary>The class each contract resolved to before there were contracts.</summary>
    private static readonly Dictionary<Type, Type> Originals = new()
    {
        [typeof(ILedgerStore)] = typeof(SqliteLedgerStore),
        [typeof(IVesselSource)] = typeof(PlatformVesselSource),
        [typeof(IRecordStore)] = typeof(JsonRecordStore),
    };

    /// <summary>Every Creatura assembly beside the tests, each one's loadable types.</summary>
    private static IEnumerable<Type> CreaturaTypes()
    {
        var loaded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "Creatura*.dll").Order(StringComparer.Ordinal))
        {
            var name = AssemblyName.GetAssemblyName(file);
            if (name.Name is null || name.Name.EndsWith(".Tests", StringComparison.Ordinal) || !loaded.Add(name.Name)) continue;
            Type?[] types;
            try
            {
                types = Assembly.Load(name).GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types;
            }
            foreach (var type in types)
            {
                if (type is not null) yield return type;
            }
        }
    }

    private static ServiceProvider Container(TempHome dir, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection().AddCreaturaServices(new CellHome(dir.Path));
        more?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static (OwnerKey Owner, LocalCell Cell, SignedEntry Entry) NewEntry(CellHome home, string goal)
    {
        var owner = home.EnsureOwner(out _);
        var cell = home.Endorse(home.OpenCell(new FakeVessel("raw-vessel-services"), Position.InProcess("alpha"), "alpha"));
        var entry = SignedEntry.Sign(cell, 1, new ClaimPayload(goal), T0);
        return (owner, cell, entry);
    }

    [Fact]
    public void ReplaceableServices_EveryOutsideFacingServiceHasContract()
    {
        var services = CreaturaTypes().Where(t => t.GetCustomAttribute<CreaturaServiceAttribute>() is not null).ToList();
        Assert.Contains(typeof(SqliteLedgerStore), services);
        Assert.Contains(typeof(JsonLedgerStore), services);

        var collection = new ServiceCollection().AddCreaturaServices(new CellHome(Path.GetTempPath()));
        Assert.All(services, type =>
        {
            var contract = type.GetCustomAttribute<CreaturaServiceAttribute>()!.Contract;
            Assert.True(contract.IsInterface && contract.IsPublic, $"{type}: {contract} is not a public interface");
            Assert.StartsWith("I", contract.Name, StringComparison.Ordinal);
            Assert.True(contract.IsAssignableFrom(type), $"{type} does not implement {contract}");
            Assert.True(CreaturaServices.Defaults.ContainsKey(contract), $"{contract} has no default provider");
            Assert.Contains(collection, d => d.ServiceType == contract);
        });
    }

    [Fact]
    public void ReplaceableServices_DefaultProviderResolvesAndWorks()
    {
        using var dir = new TempHome();
        using var container = Container(dir);
        var home = container.GetRequiredService<CellHome>();
        var (owner, cell, entry) = NewEntry(home, "the default store");
        using (owner)
        using (cell)
        {
            var store = container.GetRequiredService<ILedgerStore>();
            store.Append(entry, owner.PublicKey);

            Assert.Equal(entry, store.Read(entry.Cell, entry.Sequence, owner.PublicKey));
            Assert.Equal(entry, ((ILedgerStore)new SqliteLedgerStore(store.Path)).Read(entry.Cell, entry.Sequence, owner.PublicKey));
            Assert.Null(store.Read(entry.Cell, 2, owner.PublicKey));
        }
    }

    [Fact]
    public void ReplaceableServices_ProviderSwapIsUsed()
    {
        using var dir = new TempHome();
        var fake = new FakeLedgerStore();
        using var container = Container(dir, services => services.AddSingleton<ILedgerStore>(fake));
        var home = container.GetRequiredService<CellHome>();
        var (owner, cell, entry) = NewEntry(home, "the fake store");
        using (owner)
        using (cell)
        {
            // The consumer: the same code the default test runs, against whatever the container gives.
            var store = container.GetRequiredService<ILedgerStore>();
            Assert.Same(fake, store);
            store.Append(entry, owner.PublicKey);

            Assert.Equal([entry], fake.Appended);
            Assert.Same(entry, store.Read(entry.Cell, entry.Sequence, owner.PublicKey));
            Assert.Equal(1, fake.Reads);
            Assert.False(File.Exists(Path.Combine(home.Root, SqliteLedgerStore.FileName)), "the default store was written");
        }
    }

    [Fact]
    public void ReplaceableServices_DefaultProvidersAreOriginal()
    {
        Assert.Equal(Originals.OrderBy(p => p.Key.Name), CreaturaServices.Defaults.OrderBy(p => p.Key.Name));
        var contracts = CreaturaTypes().Select(t => t.GetCustomAttribute<CreaturaServiceAttribute>()?.Contract).OfType<Type>().ToHashSet();
        Assert.Equal(Originals.Keys.OrderBy(t => t.Name), contracts.OrderBy(t => t.Name));

        using var dir = new TempHome();
        using var container = Container(dir);
        Assert.All(Originals, pair =>
        {
            Assert.IsType(pair.Value, container.GetRequiredService(pair.Key));
            Assert.NotNull(pair.Value.GetCustomAttribute<CreaturaServiceAttribute>());
        });
    }

    [Fact]
    public void ReplaceableServices_ARegistrationBeforeTheDefaultsWins()
    {
        using var dir = new TempHome();
        var fake = new FakeLedgerStore();
        var services = new ServiceCollection().AddSingleton<ILedgerStore>(fake).AddCreaturaServices(new CellHome(dir.Path));
        using var container = services.BuildServiceProvider();
        Assert.Same(fake, container.GetRequiredService<ILedgerStore>());
        Assert.IsType<PlatformVesselSource>(container.GetRequiredService<IVesselSource>());
    }
}

/// <summary>A ledger store in memory: what it was given, handed back as is, with no file and no checks.</summary>
public sealed class FakeLedgerStore : ILedgerStore
{
    public List<SignedEntry> Appended { get; } = [];

    public int Reads { get; private set; }

    public string Path => "fake://ledger";

    public MergeResult LoadInto(WorkLedger ledger) => ledger.Merge(Appended);

    public void Save(WorkLedger ledger)
    {
        Appended.Clear();
        Appended.AddRange(ledger.Entries);
    }

    public void Append(SignedEntry entry, params IEnumerable<string> trustedOwners) => Appended.Add(entry);

    public SignedEntry? Read(string cell, long sequence, params IEnumerable<string> trustedOwners)
    {
        Reads++;
        return Appended.LastOrDefault(e => e.Cell == cell && e.Sequence == sequence);
    }
}
