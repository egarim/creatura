# Replaceable services: a contract and its providers

Every Creatura service that reaches outside the process (the disk, the machine, the network) sits behind a public
interface, the *contract*, and the class that does the work is one *provider* of it. Callers depend on the contract
only, so a host puts another provider in its place, in its container, without changing a caller. This is the shape
the ledger sync already has: SyncFramework talks to an `IDeltaStore`, and the hub gives it its own store
(`HubDeltaStore`) where an EF Core store or the in-memory one would otherwise go.

## The contracts and their default providers

| Contract | Default provider | What it reaches |
| --- | --- | --- |
| `ILedgerStore` | `SqliteLedgerStore` (`<home>/ledger.db`) | the work ledger on disk |
| `IVesselSource` | `PlatformVesselSource` | this machine's hardware and its mesh client |
| `IRecordStore` | `JsonRecordStore` (`<home>/records`) | creatures' records on disk |

The default provider is the class each service was before there was a contract; nothing about it changed.
`JsonLedgerStore` is the other provider of `ILedgerStore` that ships, and a `CellHome` built without a store still
keeps its ledger in `ledger.json`, as before.

A provider says which contract it provides with `[CreaturaService]`:

```csharp
[CreaturaService(typeof(ILedgerStore))]
public sealed class SqliteLedgerStore : ILedgerStore { ... }
```

A test (`ReplaceableServicesTests`) finds every class with the attribute in every Creatura assembly and fails when its
contract is not a public interface named `I...` that the class implements, or when the contract has no default
provider.

## Registering the defaults

`AddCreaturaServices` (in `Creatura.Cells.Sqlite`) registers the home and one default provider per contract, as
singletons, with `TryAdd`:

```csharp
using Creatura.Cells;
using Creatura.Cells.Sqlite;
using Microsoft.Extensions.DependencyInjection;

using var services = new ServiceCollection()
    .AddCreaturaServices(new CellHome("my-home"))   // the default home when none is given
    .BuildServiceProvider();

var store = services.GetRequiredService<ILedgerStore>();   // a SqliteLedgerStore on my-home/ledger.db
store.Append(entry, owner.PublicKey);                      // merged with every check, then saved
var same = store.Read(entry.Cell, entry.Sequence, owner.PublicKey);
```

`Append` and `Read` take the owners whose entries the store may hold: a ledger admits only cells those owners
endorsed. `LoadInto` and `Save` remain for callers that hold a whole `WorkLedger`.

## Using a provider of your own

Implement the contract and register it. Registered **before** `AddCreaturaServices`, it is kept and the default is
not added; registered **after**, it is the one the container resolves. The callers stay as they are.

```csharp
/// <summary>A ledger store that keeps its entries in memory, for a test or a short-lived tool.</summary>
public sealed class MemoryLedgerStore : ILedgerStore
{
    private readonly List<SignedEntry> _entries = [];

    public string Path => "memory://ledger";

    public MergeResult LoadInto(WorkLedger ledger) => ledger.Merge(_entries);

    public void Save(WorkLedger ledger)
    {
        _entries.Clear();
        _entries.AddRange(ledger.Entries);
    }
}

using var services = new ServiceCollection()
    .AddSingleton<ILedgerStore, MemoryLedgerStore>()          // yours, first
    .AddCreaturaServices(new CellHome("my-home"))             // the defaults for everything else
    .BuildServiceProvider();

var store = services.GetRequiredService<ILedgerStore>();      // the MemoryLedgerStore
```

A provider needs only `LoadInto`, `Save` and `Path`: `Append` and `Read` have default bodies built on them, which a
provider may replace with faster ones of its own.

To ship a provider in a library, mark it with `[CreaturaService(typeof(ILedgerStore))]`; to add a new outside-facing
service, give it a contract, mark its provider, and add the pair to `CreaturaServices.Defaults` and
`AddCreaturaServices`, or the test above fails.
