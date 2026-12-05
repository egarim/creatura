namespace Creatura.Cells.Tests;

/// <summary>
/// T-CRE-04, the API of the acceptance criteria: a teammate's owner key trusted through <see cref="Keys.AddTrustedOwner"/>
/// lets <see cref="CellHome.Append"/> take its entries, an unknown key is still refused with
/// <see cref="InvalidSignatureException"/>; a hub kept as a folder is pushed to and pulled from by
/// <see cref="LedgerSync"/> under paths built with <see cref="Path.Combine(string, string)"/>; and the console's Context
/// (<see cref="ConsoleContext"/>) says whose claim and whose hand-off each line is.
/// </summary>
public sealed class TeamHubTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly FakeVessel VesselA = new("raw-vessel-hub-a", "anvil");
    private static readonly FakeVessel VesselB = new("raw-vessel-hub-b", "bellows");

    /// <summary>An owner's home with its owner key and one endorsed cell.</summary>
    private sealed class Owner : IDisposable
    {
        private readonly TempHome _dir = new();

        public Owner(FakeVessel vessel, string creatura)
        {
            Home = new CellHome(_dir.Path);
            Key = Home.EnsureOwner(out _);
            Cell = Home.Endorse(Home.OpenCell(vessel, Position.InProcess(creatura), creatura));
        }

        public CellHome Home { get; }

        public OwnerKey Key { get; }

        public LocalCell Cell { get; }

        public string Id => Keys.OwnerIdOf(Key.PublicKey);

        /// <summary>A ledger of this owner alone, for writing entries signed under this owner's key.</summary>
        public WorkLedger Ledger() => new(Key.PublicKey);

        public void Dispose()
        {
            Cell.Dispose();
            Key.Dispose();
            _dir.Dispose();
        }
    }

    /// <summary>Criterion 1: B's key added to A's trusted set makes A's home take an entry signed under B.</summary>
    [Fact]
    public void AHomeThatTrustsATeammatesOwnerKeyAppendsTheirEntry()
    {
        using var a = new Owner(VesselA, "alpha");
        using var b = new Owner(VesselB, "beta");
        var entry = b.Ledger().Append(b.Cell, new ClaimPayload("measure the river"), T0);

        var keys = a.Home.Keys;
        Assert.True(keys.AddTrustedOwner(b.Id, b.Key.PublicKey));
        Assert.False(keys.AddTrustedOwner(b.Id, b.Key.PublicKey));
        Assert.True(keys.TrustedOwners.ContainsKey(b.Id));

        var ledger = a.Home.Append(entry, b.Key.PublicKey);
        Assert.Contains(entry, ledger.Entries);

        // Kept in the home: a new CellHome on it (a restart) trusts B and holds the entry.
        var reopened = new CellHome(a.Home.Root);
        Assert.Equal(new[] { a.Key.PublicKey, b.Key.PublicKey }.Order(), reopened.Keys.PublicKeys.Order());
        var stored = reopened.Keys.Ledger();
        Assert.Empty(reopened.Ledger.LoadInto(stored).Rejected);
        Assert.Contains(entry, stored.Entries);

        // An id that is not the key's is refused, not trusted.
        using var c = OwnerKey.Generate();
        Assert.Throws<ArgumentException>(() => a.Home.Keys.AddTrustedOwner(b.Id, c.PublicKey));
        Assert.False(a.Home.Keys.Trusts(c.PublicKey));
    }

    /// <summary>Criterion 2: with no teammate trusted, an entry under an unknown owner key is refused as an untrusted owner; the owner's own entries still go in.</summary>
    [Fact]
    public void AHomeWithNoTeammatesRefusesAnUnknownOwnersEntry()
    {
        using var a = new Owner(VesselA, "alpha");
        using var b = new Owner(VesselB, "beta");
        var theirs = b.Ledger().Append(b.Cell, new ClaimPayload("measure the river"), T0);

        var refused = Assert.Throws<InvalidSignatureException>(() => a.Home.Append(theirs, b.Key.PublicKey));
        Assert.Contains("untrusted owner", refused.Message);
        Assert.DoesNotContain(theirs.Id, LedgerOf(a).Entries.Select(e => e.Id));

        // Naming the home's own key as the signer of B's entry is refused too: that key did not endorse its cell.
        Assert.Throws<InvalidSignatureException>(() => a.Home.Append(theirs, a.Key.PublicKey));

        // Single owner, unchanged: the owner's own entry goes in, and the ledger's own Append still refuses B's cell as before.
        var mine = a.Ledger().Append(a.Cell, new ClaimPayload("draw the map"), T0);
        Assert.Contains(mine, a.Home.Append(mine, a.Key.PublicKey).Entries);
        Assert.Throws<InvalidOperationException>(() => new WorkLedger(a.Key.PublicKey).Append(b.Cell, new ClaimPayload("no"), T0));
        Assert.Equal(new[] { a.Key.PublicKey }, a.Home.Keys.PublicKeys);
    }

    /// <summary>Criterion 3: a delta file written in a hub made with Path.Combine is read by Pull, every entry of it.</summary>
    [Fact]
    public void PullReadsTheHubsDeltaFile()
    {
        using var temp = new TempHome();
        using var a = new Owner(VesselA, "alpha");
        var hub = Path.Combine(temp.Path, "hub");
        Directory.CreateDirectory(Path.Combine(hub, LedgerSync.DeltasDirectory));

        var written = a.Ledger();
        written.Append(a.Cell, new HelloPayload(a.Cell.Identity), T0);
        written.Append(a.Cell, new ClaimPayload("draw the map"), T0.AddMinutes(1));
        var file = Path.GetFullPath(Path.Combine(hub, LedgerSync.DeltasDirectory, "from-alpha" + LedgerSync.DeltaSuffix));
        new JsonLedgerStore(file).Save(written);
        Assert.Equal(file, LedgerSync.DeltaFile(hub, "from-alpha"));

        var store = a.Ledger();
        var pulled = LedgerSync.Pull(store, hub);
        Assert.Equal(2, pulled.Added);
        Assert.Empty(pulled.Rejected);
        Assert.Equal(written.Entries, store.Entries);
        Assert.Equal(written.Digest(), store.Digest());

        // The same hub named with the other system's separator reads the same file.
        var otherWay = OperatingSystem.IsWindows() ? hub.Replace('\\', '/') : hub.Replace('/', '\\');
        Assert.Equal([file], LedgerSync.DeltaFiles(otherWay));
        Assert.Equal(2, LedgerSync.Pull(store, otherWay).Duplicates);
    }

    /// <summary>Criterion 4: one entry pushed to a hub made with Path.Combine comes back from a Pull of the same path.</summary>
    [Fact]
    public void PushThenPullFromTheSameHubYieldsTheEntry()
    {
        using var temp = new TempHome();
        using var a = new Owner(VesselA, "alpha");
        var hub = Path.Combine(temp.Path, "hub");

        var store = a.Ledger();
        var claim = store.Append(a.Cell, new ClaimPayload("draw the map"), T0);
        var pushed = LedgerSync.Push(store, hub);
        Assert.Equal(1, pushed.Sent);
        Assert.Equal(Path.GetFullPath(Path.Combine(hub, LedgerSync.DeltasDirectory)), Path.GetDirectoryName(pushed.DeltaFile));
        Assert.True(File.Exists(pushed.DeltaFile));
        Assert.Equal(new HubPushReport(0, null), LedgerSync.Push(store, hub));

        var elsewhere = a.Ledger();
        Assert.Equal(1, LedgerSync.Pull(elsewhere, hub).Added);
        Assert.Equal(claim, Assert.Single(elsewhere.Entries));
    }

    /// <summary>Criterion 5: the Context of a ledger with A's claim and B's hand-off names both owners, with the entries' ids.</summary>
    [Fact]
    public void TheContextOfATwoOwnerLedgerSaysClaimByAndHandOffFrom()
    {
        using var a = new Owner(VesselA, "alpha");
        using var b = new Owner(VesselB, "beta");
        var ledger = new WorkLedger(a.Key.PublicKey, b.Key.PublicKey);
        var claim = ledger.Append(a.Cell, new ClaimPayload("draw the map"), T0);
        var handOff = ledger.Append(b.Cell, new HandOffPayload(claim.Id, "the boat is A's"), T0.AddMinutes(1));

        var text = ConsoleContext.Query(ledger);
        Assert.Contains($"claim by {a.Id}  {claim.Id}", text);
        Assert.Contains($"hand-off from {b.Id}  {handOff.Id} on {claim.Id}", text);
        Assert.Equal(ContextView.Render(ContextView.Rows(ledger)), text);
        Assert.Equal(ContextView.Rows(ledger), ContextView.Parse(ContextView.Document(ledger)));
    }

    /// <summary>Criterion 6: two hubs, each with one owner's deltas, synced into one store: one Context query shows both owners' claims and hand-offs.</summary>
    [Fact]
    public void OneContextOverTwoSyncedHubsShowsBothOwners()
    {
        using var temp = new TempHome();
        using var a = new Owner(VesselA, "alpha");
        using var b = new Owner(VesselB, "beta");
        var hubA = Path.Combine(temp.Path, "hub-a");
        var hubB = Path.Combine(temp.Path, "hub-b");

        var onA = a.Ledger();
        var claimA = onA.Append(a.Cell, new ClaimPayload("draw the map"), T0);
        var handOffA = onA.Append(a.Cell, new HandOffPayload(claimA.Id, "the coast is B's"), T0.AddMinutes(1));
        Assert.Equal(2, LedgerSync.Push(onA, hubA).Sent);

        var onB = b.Ledger();
        var claimB = onB.Append(b.Cell, new ClaimPayload("measure the river"), T0.AddMinutes(2));
        var handOffB = onB.Append(b.Cell, new HandOffPayload(claimB.Id, "the boat is A's"), T0.AddMinutes(3));
        Assert.Equal(2, LedgerSync.Push(onB, hubB).Sent);

        // A's home trusts B, then syncs both hubs into one store.
        Assert.True(a.Home.Keys.AddTrustedOwner(b.Id, b.Key.PublicKey));
        var store = a.Home.Keys.Ledger();
        Assert.Empty(LedgerSync.Pull(store, hubA).Rejected);
        Assert.Empty(LedgerSync.Pull(store, hubB).Rejected);
        Assert.Equal(4, store.Count);

        var text = ConsoleContext.Query(store);
        Assert.Contains($"claim by {a.Id}  {claimA.Id}", text);
        Assert.Contains($"hand-off from {a.Id}  {handOffA.Id} on {claimA.Id}", text);
        Assert.Contains($"claim by {b.Id}  {claimB.Id}", text);
        Assert.Contains($"hand-off from {b.Id}  {handOffB.Id} on {claimB.Id}", text);
        Assert.Equal(4, ConsoleContext.Rows(store).Count);

        // Without B's trust, the same two hubs give only A's half.
        var alone = a.Ledger();
        LedgerSync.Pull(alone, hubA);
        Assert.Equal(2, LedgerSync.Pull(alone, hubB).Rejected.Count);
        Assert.DoesNotContain(b.Id, ConsoleContext.Query(alone));
    }

    private static WorkLedger LedgerOf(Owner owner)
    {
        var ledger = owner.Home.Keys.Ledger();
        owner.Home.Ledger.LoadInto(ledger);
        return ledger;
    }
}
