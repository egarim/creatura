using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Creatura.Cells.Sqlite;
using Creatura.Cells.Sync;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Creatura.Cells.Tests;

/// <summary>
/// T-CRE-02 (docs/replaceable-services.md): every outside-facing service is a provider behind a public contract. The
/// cells' container resolves the original class by default, a provider registered in its place is the one callers
/// get, the ledger sync is a contract whose EF provider is picked in configuration, and no assembly but a provider's
/// own constructs it.
/// </summary>
public sealed class ReplaceableServicesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private const string ServiceAttribute = "Creatura.CreaturaServiceAttribute";

    private static LocalCell NewCell(CellHome home, string name) =>
        home.Endorse(home.OpenCell(new FakeVessel("raw-vessel-" + name), Position.InProcess(name), name));

    // ---- AC1: the default provider ---------------------------------------------------------------------------------

    [Fact]
    public void ReplaceableServices_TheContainerResolvesILedgerStoreToSqliteLedgerStoreByDefault()
    {
        using var dir = new TempHome();
        var services = new ServiceCollection().AddCreaturaServices(new CellHome(dir.Path));

        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<ILedgerStore>();

        Assert.IsType<SqliteLedgerStore>(store);
        Assert.Equal(SqliteLedgerStore.For(provider.GetRequiredService<CellHome>()).Path, store.Path);
    }

    [Fact]
    public void ReplaceableServices_TheDefaultLedgerStoreWritesAndReadsAnEntry()
    {
        using var dir = new TempHome();
        using var provider = CreaturaServices.Build(new CellHome(dir.Path));
        var home = provider.GetRequiredService<CellHome>();
        using var owner = home.EnsureOwner(out _);
        using var cell = NewCell(home, "alpha");
        var entry = SignedEntry.Sign(cell, 1, new ClaimPayload("the default store"), T0);

        var store = provider.GetRequiredService<ILedgerStore>();
        store.Append(entry, owner.PublicKey);

        Assert.Equal(entry, store.Read(entry.Cell, entry.Sequence, owner.PublicKey));
        Assert.True(File.Exists(store.Path), "the SQLite file was not written");
    }

    [Fact]
    public void ReplaceableServices_EveryDefaultIsTheOriginalClass()
    {
        using var dir = new TempHome();
        using var provider = CreaturaServices.Build(new CellHome(dir.Path));
        Assert.IsType<SqliteLedgerStore>(provider.GetRequiredService<ILedgerStore>());
        Assert.IsType<PlatformVesselSource>(provider.GetRequiredService<IVesselSource>());
        Assert.IsType<JsonRecordStore>(provider.GetRequiredService<IRecordStore>());
        Assert.All(CreaturaServices.Defaults, pair => Assert.IsType(pair.Value, provider.GetRequiredService(pair.Key)));
    }

    // ---- AC2: a provider swapped in ------------------------------------------------------------------------------

    [Fact]
    public void ReplaceableServices_InMemoryLedgerStoreSwappedInWritesAndReadsWithNoSqliteFile()
    {
        using var dir = new TempHome();
        var services = new ServiceCollection()
            .AddCreaturaServices(new CellHome(dir.Path))
            .AddSingleton<ILedgerStore, InMemoryLedgerStore>();
        using var provider = services.BuildServiceProvider();
        var home = provider.GetRequiredService<CellHome>();
        using var owner = home.EnsureOwner(out _);
        using var cell = NewCell(home, "beta");
        var entry = SignedEntry.Sign(cell, 1, new ClaimPayload("the in-memory store"), T0);

        var store = provider.GetRequiredService<ILedgerStore>();
        store.Append(entry, owner.PublicKey);
        var read = store.Read(entry.Cell, entry.Sequence, owner.PublicKey);

        Assert.IsType<InMemoryLedgerStore>(store);
        Assert.NotNull(read);
        Assert.Equal(entry.Hash(), read.Hash());
        Assert.Equal([entry], ((InMemoryLedgerStore)store).Entries);
        Assert.False(File.Exists(Path.Combine(home.Root, SqliteLedgerStore.FileName)), "the default SQLite store was written");
        Assert.Empty(Directory.GetFiles(dir.Path, "*.db", SearchOption.AllDirectories));
    }

    [Fact]
    public void ReplaceableServices_AProviderRegisteredBeforeTheDefaultsIsKept()
    {
        using var dir = new TempHome();
        var mine = new InMemoryLedgerStore();
        using var provider = new ServiceCollection().AddSingleton<ILedgerStore>(mine).AddCreaturaServices(new CellHome(dir.Path)).BuildServiceProvider();
        Assert.Same(mine, provider.GetRequiredService<ILedgerStore>());
        Assert.IsType<PlatformVesselSource>(provider.GetRequiredService<IVesselSource>());
    }

    [Fact]
    public void ReplaceableServices_TheInMemoryStoreChecksWhatItIsGiven()
    {
        using var dir = new TempHome();
        var home = new CellHome(dir.Path);
        using var owner = home.EnsureOwner(out _);
        using var cell = NewCell(home, "gamma");
        ILedgerStore store = new InMemoryLedgerStore();
        var entry = SignedEntry.Sign(cell, 1, new ClaimPayload("an owner the store does not trust"), T0);

        Assert.Throws<InvalidOperationException>(() => store.Append(entry, "not-an-owner-key"));
        Assert.Null(store.Read(entry.Cell, entry.Sequence, owner.PublicKey));
    }

    // ---- AC3: the ledger sync behind ILedgerSync, EF provider via configuration ----------------------------------------

    private static (string Local, string Remote) TwoLedgers(TempHome dir, CellHome home, string owner)
    {
        using var alpha = NewCell(home, "alpha");
        using var beta = NewCell(home, "beta");
        var local = Path.Combine(dir.Path, "local", SqliteLedgerStore.FileName);
        var remote = Path.Combine(dir.Path, "remote", "ledger.json");
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        Directory.CreateDirectory(Path.GetDirectoryName(remote)!);

        var mine = new WorkLedger([owner]);
        mine.Append(alpha, new HelloPayload(alpha.Identity), T0);
        mine.Append(alpha, new ClaimPayload("local work"), T0.AddMinutes(1));
        CreaturaServices.OpenLedger(local).Save(mine);

        var theirs = new WorkLedger([owner]);
        theirs.Append(beta, new HelloPayload(beta.Identity), T0);
        theirs.Append(beta, new ClaimPayload("remote work"), T0.AddMinutes(2));
        theirs.Append(beta, new HeartbeatPayload(0.5), T0.AddMinutes(3));
        CreaturaServices.OpenLedger(remote).Save(theirs);
        return (local, remote);
    }

    /// <summary>The digest of the ledger at a path, read back from the file with a ledger of its own.</summary>
    private static (string Hash, int Count) Digest(string path, string owner)
    {
        var ledger = new WorkLedger([owner]);
        CreaturaServices.OpenLedger(path).LoadInto(ledger);
        return (LedgerDigest.Of(ledger), ledger.Entries.Count);
    }

    [Fact]
    public async Task ReplaceableServices_ILedgerSyncWithTheEfProviderFromConfigurationBringsTheRemoteHashToTheLocalOne()
    {
        using var dir = new TempHome();
        var deltas = Path.Combine(dir.Path, "deltas.db");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Creatura:LedgerSync:Provider"] = "EF",
            ["Creatura:LedgerSync:ConnectionString"] = $"Data Source={deltas}",
        }).Build();
        using var provider = new ServiceCollection()
            .AddCreaturaServices(new CellHome(dir.Path))
            .AddLedgerSync(configuration)
            .BuildServiceProvider();
        var home = provider.GetRequiredService<CellHome>();
        using var owner = home.EnsureOwner(out _);
        var (local, remote) = TwoLedgers(dir, home, owner.PublicKey);
        Assert.NotEqual(Digest(local, owner.PublicKey).Hash, Digest(remote, owner.PublicKey).Hash);

        var sync = provider.GetRequiredService<ILedgerSync>();
        var result = await sync.SyncAsync(local, remote, CancellationToken.None);

        Assert.IsType<EfLedgerSync>(sync);
        var localAfter = Digest(local, owner.PublicKey);
        var remoteAfter = Digest(remote, owner.PublicKey);
        Assert.Equal(localAfter.Hash, remoteAfter.Hash);
        Assert.Equal(5, localAfter.Count);
        Assert.Equal(5, remoteAfter.Count);
        Assert.True(result.InStep);
        Assert.Equal(localAfter.Hash, result.LocalHash);
        Assert.Equal(remoteAfter.Hash, result.RemoteHash);
        Assert.Equal(2, result.Local.Sent);
        Assert.Equal(3, result.Remote.Sent);
        Assert.Equal(3, result.Local.Pulled.Added);
        Assert.Equal(2, result.Remote.Pulled.Added);
        Assert.Empty(result.Local.Pulled.Rejected);
        Assert.True(File.Exists(deltas), "the EF delta store was not created");

        // The deltas stay in the EF store: a second sync finds the two ledgers in step and adds nothing.
        var again = await sync.SyncAsync(local, remote, CancellationToken.None);
        Assert.Equal(localAfter.Hash, again.LocalHash);
        Assert.Equal(0, again.Local.Pulled.Added + again.Remote.Pulled.Added);
    }

    [Fact]
    public async Task ReplaceableServices_TheMemoryProviderIsTheDefaultAndKeepsNoDatabase()
    {
        using var dir = new TempHome();
        using var provider = new ServiceCollection()
            .AddCreaturaServices(new CellHome(dir.Path))
            .AddLedgerSync(new ConfigurationBuilder().Build())
            .BuildServiceProvider();
        var home = provider.GetRequiredService<CellHome>();
        using var owner = home.EnsureOwner(out _);
        var (local, remote) = TwoLedgers(dir, home, owner.PublicKey);

        var sync = provider.GetRequiredService<ILedgerSync>();
        var result = await sync.SyncAsync(local, remote, CancellationToken.None);

        Assert.IsType<MemoryLedgerSync>(sync);
        Assert.Equal(Digest(local, owner.PublicKey).Hash, Digest(remote, owner.PublicKey).Hash);
        Assert.True(result.InStep);
        Assert.False(File.Exists(remote + ".sync.db"));
    }

    [Fact]
    public async Task ReplaceableServices_TheEfDeltaStoreAndItsFolderAreOwnerOnly()
    {
        using var dir = new TempHome();
        var folder = Path.Combine(dir.Path, "sync-store");
        var deltas = Path.Combine(folder, "deltas.db");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Creatura:LedgerSync:Provider"] = "EF",
            ["Creatura:LedgerSync:ConnectionString"] = $"Data Source={deltas}",
        }).Build();
        using var provider = new ServiceCollection()
            .AddCreaturaServices(new CellHome(dir.Path))
            .AddLedgerSync(configuration)
            .BuildServiceProvider();
        var home = provider.GetRequiredService<CellHome>();
        using var owner = home.EnsureOwner(out _);
        var (local, remote) = TwoLedgers(dir, home, owner.PublicKey);

        await provider.GetRequiredService<ILedgerSync>().SyncAsync(local, remote, CancellationToken.None);

        Assert.True(File.Exists(deltas), "the EF delta store was not created");
        Assert.True(OwnerOnly.IsOwnerOnly(deltas), "the EF delta store is readable by others");
        Assert.True(OwnerOnly.IsOwnerOnly(folder), "the EF delta store's folder is readable by others");
    }

    [Fact]
    public async Task ReplaceableServices_AnExistingEfDeltaStoreNamedByAFileUriIsMadeOwnerOnly()
    {
        using var dir = new TempHome();
        var deltas = Path.Combine(dir.Path, "existing-deltas.db");
        File.WriteAllBytes(deltas, []);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(deltas, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Creatura:LedgerSync:Provider"] = "EF",
            ["Creatura:LedgerSync:ConnectionString"] = $"Data Source={new Uri(deltas).AbsoluteUri}",
        }).Build();
        using var provider = new ServiceCollection()
            .AddCreaturaServices(new CellHome(dir.Path))
            .AddLedgerSync(configuration)
            .BuildServiceProvider();
        var home = provider.GetRequiredService<CellHome>();
        using var owner = home.EnsureOwner(out _);
        var (local, remote) = TwoLedgers(dir, home, owner.PublicKey);

        await provider.GetRequiredService<ILedgerSync>().SyncAsync(local, remote, CancellationToken.None);

        Assert.True(OwnerOnly.IsOwnerOnly(deltas), "an existing EF delta store stays readable by others");
    }

    [Fact]
    public async Task ReplaceableServices_AnExistingOpenEfDeltaStoreFolderIsMadeOwnerOnly()
    {
        using var dir = new TempHome();
        var folder = Path.Combine(dir.Path, "open-sync-store");
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        var deltas = Path.Combine(folder, "deltas.db");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Creatura:LedgerSync:Provider"] = "EF",
            ["Creatura:LedgerSync:ConnectionString"] = $"Data Source={deltas}",
        }).Build();
        using var provider = new ServiceCollection()
            .AddCreaturaServices(new CellHome(dir.Path))
            .AddLedgerSync(configuration)
            .BuildServiceProvider();
        var home = provider.GetRequiredService<CellHome>();
        using var owner = home.EnsureOwner(out _);
        var (local, remote) = TwoLedgers(dir, home, owner.PublicKey);

        await provider.GetRequiredService<ILedgerSync>().SyncAsync(local, remote, CancellationToken.None);

        Assert.True(OwnerOnly.IsOwnerOnly(folder), "an existing open EF delta store folder stays readable by others");
        Assert.True(OwnerOnly.IsOwnerOnly(deltas), "the EF delta store is readable by others");
    }

    [Fact]
    public void ReplaceableServices_TheSqliteLedgerStoreOpensInTheChosenHome()
    {
        using var dir = new TempHome();

        var store = CreaturaServices.Resolve<ILedgerStore>(new CellHome(dir.Path));

        var sqlite = Assert.IsType<SqliteLedgerStore>(store);
        Assert.StartsWith(Path.GetFullPath(dir.Path), Path.GetFullPath(sqlite.Path));
    }

    [Fact]
    public void ReplaceableServices_AnUnknownSyncProviderIsRefused()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Creatura:LedgerSync:Provider"] = "carrier-pigeon" }).Build();
        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLedgerSync(configuration));
        Assert.Contains("carrier-pigeon", error.Message, StringComparison.Ordinal);
    }

    // ---- AC4: no assembly constructs another assembly's outside-facing provider ---------------------------------------

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Creatura.slnx"))) directory = directory.Parent;
            return directory?.FullName ?? throw new DirectoryNotFoundException("Creatura.slnx not found above the test output");
        }
    }

    /// <summary>
    /// Every compiled Creatura assembly: each project under src/ built in this test run's configuration, else the copy
    /// beside the tests. A project that was not built here (Creatura.Tray is built on Windows only) is left out.
    /// </summary>
    private static IReadOnlyDictionary<string, string> CompiledCreaturaAssemblies()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var project in Directory.GetDirectories(Path.Combine(RepositoryRoot, "src")).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(project);
            var csproj = Path.Combine(project, name + ".csproj");
            if (!File.Exists(csproj)) continue;
            // The assembly name, when the project sets one (Creatura.Operator builds creatura-console.dll).
            var assemblyName = System.Xml.Linq.XDocument.Load(csproj).Descendants("AssemblyName").Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);
            name = assemblyName ?? name;
            var bin = Path.Combine(project, "bin", configuration);
            var built = Directory.Exists(bin)
                ? Directory.GetFiles(bin, name + ".dll", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}publish{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
            var beside = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            if (built is not null) found[name] = built;
            else if (File.Exists(beside)) found[name] = beside;
        }
        return found;
    }

    /// <summary>The outside-facing providers: every type marked <see cref="CreaturaServiceAttribute"/>, found by reflection, with its assembly.</summary>
    private static Dictionary<string, (string Assembly, Type Contract)> Providers(IReadOnlyDictionary<string, string> assemblies)
    {
        var providers = new Dictionary<string, (string, Type)>(StringComparer.Ordinal);
        foreach (var (name, file) in assemblies)
        {
            Assembly assembly;
            try
            {
                assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name) ?? Assembly.LoadFrom(file);
            }
            catch (Exception e) when (e is FileLoadException or BadImageFormatException)
            {
                continue;
            }
            Type?[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types; }
            foreach (var type in types.OfType<Type>())
            {
                var marker = type.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == ServiceAttribute);
                if (marker?.ConstructorArguments[0].Value is Type contract) providers[type.FullName!] = (name, contract);
            }
        }
        return providers;
    }

    private static readonly Dictionary<ushort, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => (ushort)o.Value);

    /// <summary>
    /// Where the IL of <paramref name="file"/> constructs a provider of another assembly: a <c>newobj</c> of its
    /// constructor, or a call (or a delegate made) of one of its static methods that returns the class itself.
    /// </summary>
    private static List<string> DirectConstructions(string file, string assemblyName, IReadOnlyDictionary<string, (string Assembly, Type Contract)> providers)
    {
        var found = new List<string>();
        using var pe = new PEReader(File.OpenRead(file));
        var reader = pe.GetMetadataReader();
        var names = new SignatureNames();
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0) continue;
            var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
            while (il.RemainingBytes > 0)
            {
                ushort value = il.ReadByte();
                if (value == 0xFE) value = (ushort)(0xFE00 | il.ReadByte());
                var op = OpCodesByValue[value];
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar: il.Offset += 1; break;
                    case OperandType.InlineVar: il.Offset += 2; break;
                    case OperandType.InlineI8 or OperandType.InlineR: il.Offset += 8; break;
                    case OperandType.InlineSwitch: { var count = il.ReadInt32(); il.Offset += 4 * count; break; }
                    case OperandType.InlineMethod:
                    {
                        var token = MetadataTokens.EntityHandle(il.ReadInt32());
                        if (op != OpCodes.Newobj && op != OpCodes.Call && op != OpCodes.Callvirt && op != OpCodes.Ldftn) break;
                        var (type, member, isStatic, returns) = Describe(reader, token, names);
                        if (!providers.TryGetValue(type, out var provider) || provider.Assembly == assemblyName) break;
                        if (op == OpCodes.Newobj || (isStatic && returns == type))
                            found.Add($"{assemblyName}: {TypeOf(reader, handle)}.{reader.GetString(method.Name)} constructs {type} ({op.Name} {member}) instead of resolving {provider.Contract.Name}");
                        break;
                    }
                    default: il.Offset += 4; break;
                }
            }
        }
        return found;
    }

    private static string TypeOf(MetadataReader reader, MethodDefinitionHandle method) =>
        SignatureNames.FullName(reader, reader.GetMethodDefinition(method).GetDeclaringType());

    private static (string Type, string Member, bool IsStatic, string Returns) Describe(MetadataReader reader, EntityHandle token, SignatureNames names)
    {
        switch (token.Kind)
        {
            case HandleKind.MethodDefinition:
            {
                var method = reader.GetMethodDefinition((MethodDefinitionHandle)token);
                var signature = method.DecodeSignature(names, null);
                return (SignatureNames.FullName(reader, method.GetDeclaringType()), reader.GetString(method.Name), !signature.Header.IsInstance, signature.ReturnType);
            }
            case HandleKind.MemberReference:
            {
                var member = reader.GetMemberReference((MemberReferenceHandle)token);
                var type = member.Parent.Kind switch
                {
                    HandleKind.TypeReference => SignatureNames.FullName(reader, (TypeReferenceHandle)member.Parent),
                    HandleKind.TypeDefinition => SignatureNames.FullName(reader, (TypeDefinitionHandle)member.Parent),
                    HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)member.Parent).DecodeSignature(names, null),
                    _ => "",
                };
                if (member.GetKind() != MemberReferenceKind.Method) return (type, reader.GetString(member.Name), false, "");
                var signature = member.DecodeMethodSignature(names, null);
                return (type, reader.GetString(member.Name), !signature.Header.IsInstance, signature.ReturnType);
            }
            case HandleKind.MethodSpecification:
                return Describe(reader, reader.GetMethodSpecification((MethodSpecificationHandle)token).Method, names);
            default:
                return ("", "", false, "");
        }
    }

    [Fact]
    public void ReplaceableServices_NoAssemblyConstructsAnotherAssemblysOutsideFacingProvider()
    {
        var assemblies = CompiledCreaturaAssemblies();
        foreach (var expected in new[] { "Creatura", "Creatura.Cells", "Creatura.Cells.Sqlite", "Creatura.Cells.Sync", "Creatura.Cells.Hub", "Creatura.Cli", "creatura-console" })
            Assert.True(assemblies.ContainsKey(expected), $"{expected} was not found compiled");

        var providers = Providers(assemblies);
        foreach (var expected in new[] { typeof(SqliteLedgerStore), typeof(JsonLedgerStore), typeof(PlatformVesselSource), typeof(JsonRecordStore), typeof(EfLedgerSync), typeof(MemoryLedgerSync) })
            Assert.True(providers.ContainsKey(expected.FullName!), $"{expected} is not marked as an outside-facing provider");

        var violations = assemblies.SelectMany(a => DirectConstructions(a.Value, a.Key, providers)).ToList();
        Assert.True(violations.Count == 0, "Outside-facing providers constructed outside their assembly:\n" + string.Join("\n", violations));
    }

    [Fact]
    public void ReplaceableServices_TheScanFindsADirectConstruction()
    {
        // This test assembly constructs SqliteLedgerStore with new (Slice3Tests): the scan must see it, or it sees nothing.
        var providers = Providers(CompiledCreaturaAssemblies());
        var test = typeof(ReplaceableServicesTests).Assembly;
        var violations = DirectConstructions(test.Location, test.GetName().Name!, providers);
        Assert.Contains(violations, v => v.Contains($"constructs {typeof(SqliteLedgerStore).FullName} (newobj", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains($"constructs {typeof(SqliteLedgerStore).FullName} (call For)", StringComparison.Ordinal));
    }

    [Fact]
    public void ReplaceableServices_EveryProviderImplementsAPublicContractWithARegisteredProvider()
    {
        var providers = Providers(CompiledCreaturaAssemblies());
        var registered = new ServiceCollection().AddCreaturaServices(new CellHome(Path.GetTempPath())).AddLedgerSync(new ConfigurationBuilder().Build());
        Assert.All(providers, pair =>
        {
            var contract = pair.Value.Contract;
            Assert.True(contract.IsInterface && contract.IsPublic, $"{pair.Key}: {contract} is not a public interface");
            Assert.StartsWith("I", contract.Name, StringComparison.Ordinal);
            Assert.Contains(contract.FullName, AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => SafeTypes(a)).Where(t => t.FullName == pair.Key).SelectMany(t => t.GetInterfaces()).Select(i => i.FullName));
            Assert.Contains(registered, d => d.ServiceType == contract);
        });
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); }
    }

    /// <summary>Type names out of signatures: enough to tell a provider's own type from any other.</summary>
    private sealed class SignatureNames : ISignatureTypeProvider<string, object?>
    {
        public static string FullName(MetadataReader reader, TypeDefinitionHandle handle)
        {
            var type = reader.GetTypeDefinition(handle);
            var declaring = type.GetDeclaringType();
            var name = reader.GetString(type.Name);
            if (!declaring.IsNil) return FullName(reader, declaring) + "+" + name;
            var space = reader.GetString(type.Namespace);
            return space.Length == 0 ? name : space + "." + name;
        }

        public static string FullName(MetadataReader reader, TypeReferenceHandle handle)
        {
            var type = reader.GetTypeReference(handle);
            var name = reader.GetString(type.Name);
            if (type.ResolutionScope.Kind == HandleKind.TypeReference) return FullName(reader, (TypeReferenceHandle)type.ResolutionScope) + "+" + name;
            var space = reader.GetString(type.Namespace);
            return space.Length == 0 ? name : space + "." + name;
        }

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => FullName(reader, handle);

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => FullName(reader, handle);

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[" + new string(',', shape.Rank - 1) + "]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPinnedType(string elementType) => elementType;

        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType + "<" + string.Join(",", typeArguments) + ">";

        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;

        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;

        public string GetFunctionPointerType(MethodSignature<string> signature) => "method*";

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
    }
}
