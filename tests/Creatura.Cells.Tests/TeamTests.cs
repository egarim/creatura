using System.Text;
using Creatura.Cells.Hub;
using Creatura.Cells.Sync;
using Creatura.Operator;

namespace Creatura.Cells.Tests;

/// <summary>
/// T-CRE-04, teams: a home trusts a teammate's owner key (<c>creatura cell trust</c>), so its cells, a hub started on
/// it and the console's Context take entries signed under either owner; the trust outlives a restart; and a ledger
/// synced through a folder is the same hash chain whether the folder is named the Windows or the Linux way.
/// </summary>
public sealed class TeamTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static readonly FakeVessel VesselA = new("raw-vessel-team-a", "anvil");
    private static readonly FakeVessel VesselB = new("raw-vessel-team-b", "bellows");

    private static string Run(string home, IVesselSource vessel, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = CellCommand.Run([.. args, "--home", home, "--no-mesh"], output, error, vessel);
        Assert.True(code == 0, $"{string.Join(' ', args)} exited {code}: {error}{output}");
        return output.ToString();
    }

    /// <summary>The creatura command in this process, on one home: what the console runs as a process elsewhere.</summary>
    private sealed class InProcess(string home, IVesselSource source) : ICellCommand
    {
        public (int Code, string Output, string Error) Run(IReadOnlyList<string> args)
        {
            var output = new StringWriter();
            var error = new StringWriter();
            var code = CellCommand.Run([.. args, "--home", home, "--no-mesh"], output, error, source);
            return (code, output.ToString(), error.ToString());
        }
    }

    /// <summary>Two homes, each with its own owner key and one cell, each trusting the other's owner through <c>cell trust --file</c>.</summary>
    private static (string KeyA, string KeyB) Team(TempHome a, TempHome b, TempHome files)
    {
        Run(a.Path, VesselA, "cell", "init", "--creatura", "alpha");
        Run(b.Path, VesselB, "cell", "init", "--creatura", "beta");
        var fileA = Path.Combine(files.Path, "owner-a.txt");
        var fileB = Path.Combine(files.Path, "owner-b.txt");
        Run(a.Path, VesselA, "cell", "owner-key", "--out", fileA);
        Run(b.Path, VesselB, "cell", "owner-key", "--out", fileB);
        Assert.Contains("trusted from now on", Run(a.Path, VesselA, "cell", "trust", "--file", fileB, "--creatura", "alpha"));
        Assert.Contains("trusted from now on", Run(b.Path, VesselB, "cell", "trust", "--file", fileA, "--creatura", "beta"));
        using var ownerA = new CellHome(a.Path).LoadOwner()!;
        using var ownerB = new CellHome(b.Path).LoadOwner()!;
        return (ownerA.PublicKey, ownerB.PublicKey);
    }

    private static WorkLedger LedgerOf(string home, params string[] trusted)
    {
        var ledger = new WorkLedger(trusted);
        new CellHome(home).Ledger.LoadInto(ledger);
        return ledger;
    }

    /// <summary>
    /// Criteria 1, 2 and 5: a hub started on A's home trusts A and the teammate B; B's claim and hand-off, sent to it,
    /// reach A's cell, which records them without a trust error. After a restart (a new process, a new CellHome) A
    /// still trusts B and takes B's next entry. Without the trust, A's cell refuses B's entries.
    /// </summary>
    [Fact]
    public async Task ACellAndItsHubTakeATeammatesEntriesAndKeepTrustingThemAfterARestart()
    {
        using var a = new TempHome();
        using var b = new TempHome();
        using var files = new TempHome();
        var (keyA, keyB) = Team(a, b, files);

        // The hub on A's home trusts both owners: A's own key and the teammate's (criterion 2).
        var launch = HubCommandLine.Parse(["--listen", "127.0.0.1:0", "--home", a.Path]);
        Assert.Equal([keyA, keyB], launch.Options.TrustedOwners);
        Assert.Contains("1 teammate", launch.TrustedFrom);
        Directory.CreateDirectory(Path.GetDirectoryName(launch.Options.DatabasePath)!);
        await using var hub = await RunningHub.StartAsync(launch.Options);
        var url = hub.Url.ToString();

        Run(a.Path, VesselA, "cell", "claim", "--goal", "draw the map", "--creatura", "alpha");
        Run(b.Path, VesselB, "cell", "claim", "--goal", "measure the river", "--creatura", "beta");
        Run(b.Path, VesselB, "cell", "handoff", "--reason", "the boat is A's", "--creatura", "beta");
        var sentB = Run(b.Path, VesselB, "cell", "sync", "--hub", url, "--creatura", "beta");
        Assert.DoesNotContain("the push failed", sentB);
        Assert.Equal(new HubCounts(3, 0, 0), hub.Store.Counts);   // B's hello, claim and hand-off, none rejected

        // A's cell takes them, refusing none (criterion 1), and records them in its own ledger.
        var syncedA = Run(a.Path, VesselA, "cell", "sync", "--hub", url, "--creatura", "alpha");
        Assert.Contains("received     3 new, 0 already held, 0 refused", syncedA);
        var ledgerA = LedgerOf(a.Path, keyA, keyB);
        Assert.Contains(ledgerA.Entries, e => e.Kind == EntryKind.HandOff && e.Endorsement.OwnerPublicKey == keyB);
        Assert.Contains(ledgerA.Entries, e => e.Kind == EntryKind.Claim && e.Endorsement.OwnerPublicKey == keyB);
        Assert.All(ledgerA.Entries, e => Assert.Null(ledgerA.Verify(e)));

        // The hub passes A's claim on to B's cell, which trusts A (criterion 2: propagated to the connected cells).
        Assert.Contains("received     2 new, 0 already held, 0 refused", Run(b.Path, VesselB, "cell", "sync", "--hub", url, "--creatura", "beta"));
        Assert.Equal(LedgerOf(a.Path, keyA, keyB).Digest(), LedgerOf(b.Path, keyA, keyB).Digest());

        // A restart: a new CellHome reads the trust back from the home, and A's cell takes B's next claim (criterion 5).
        Assert.Equal([keyB], new CellHome(a.Path).LoadTeammates());
        Assert.Contains("already trusted", Run(a.Path, VesselA, "cell", "trust", "--key", keyB, "--creatura", "alpha"));
        Run(b.Path, VesselB, "cell", "claim", "--goal", "measure it again", "--creatura", "beta");
        Run(b.Path, VesselB, "cell", "sync", "--hub", url, "--creatura", "beta");
        Assert.Contains("received     1 new, 0 already held, 0 refused", Run(a.Path, VesselA, "cell", "sync", "--hub", url, "--creatura", "alpha"));
        Assert.Contains(LedgerOf(a.Path, keyA, keyB).Entries, e => e.Kind == EntryKind.Claim && e.Body<ClaimPayload>().Goal == "measure it again");

        // Without the trust, B's entries are refused: A's ledger file, read trusting A alone.
        var alone = new WorkLedger(keyA);
        var refused = new CellHome(a.Path).Ledger.LoadInto(alone);
        Assert.NotEmpty(refused.Rejected);
        Assert.DoesNotContain(alone.Entries, e => e.Endorsement.OwnerPublicKey == keyB);
    }

    /// <summary>Criterion 2, on the hub alone: started with several owner keys, it stores and relays every one's entries and refuses an owner it does not trust.</summary>
    [Fact]
    public async Task AHubWithSeveralOwnerKeysRelaysEachOnesEntries()
    {
        using var dirA = new TempHome();
        using var dirB = new TempHome();
        using var dirC = new TempHome();
        var homeA = new CellHome(dirA.Path);
        var homeB = new CellHome(dirB.Path);
        var homeC = new CellHome(dirC.Path);
        using var ownerA = homeA.EnsureOwner(out _);
        using var ownerB = homeB.EnsureOwner(out _);
        using var ownerC = homeC.EnsureOwner(out _);
        using var a = homeA.Endorse(homeA.OpenCell(VesselA, Position.InProcess("alpha"), "alpha"));
        using var b = homeB.Endorse(homeB.OpenCell(VesselB, Position.InProcess("beta"), "beta"));
        using var c = homeC.Endorse(homeC.OpenCell(new FakeVessel("raw-vessel-team-c"), Position.InProcess("gamma"), "gamma"));

        var ledgerA = new WorkLedger(ownerA.PublicKey, ownerB.PublicKey);
        var ledgerB = new WorkLedger(ownerA.PublicKey, ownerB.PublicKey);
        ledgerA.Append(a, new HelloPayload(a.Identity), T0);
        ledgerA.Append(a, new ClaimPayload("draw the map"), T0.AddMinutes(1));
        ledgerB.Append(b, new HelloPayload(b.Identity), T0);
        var claimB = ledgerB.Append(b, new ClaimPayload("measure the river"), T0.AddMinutes(2));
        ledgerB.Append(b, new HandOffPayload(claimB.Id, "the boat is A's"), T0.AddMinutes(3));
        var foreign = new WorkLedger(ownerC.PublicKey).Append(c, new HelloPayload(c.Identity), T0);

        await using var hub = await RunningHub.StartAsync(Path.Combine(dirA.Path, "hub.db"), ownerA.PublicKey, ownerB.PublicKey);
        Assert.False((await LedgerHub.Http(hub.Url, c).PushAsync([LedgerDelta.From(foreign)], CancellationToken.None)).Success);
        var nodeA = new LedgerSyncNode(ledgerA, a.Id, LedgerHub.Http(hub.Url, a));
        var nodeB = new LedgerSyncNode(ledgerB, b.Id, LedgerHub.Http(hub.Url, b));
        foreach (var node in new[] { nodeB, nodeA, nodeB })
        {
            var report = await node.SyncAsync(CancellationToken.None);
            Assert.True(report.Pushed, report.Message);
            Assert.Empty(report.Pulled.Rejected);
        }

        Assert.Equal(5, ledgerA.Count);
        Assert.Equal(ledgerA.Digest(), ledgerB.Digest());
        Assert.Equal(new HubCounts(5, 0, 0), hub.Store.Counts);
    }

    /// <summary>
    /// Criterion 4: two cells trusting each other's owner, a claim by A and a hand-off by B; the console's Context
    /// (<c>creatura-console context</c>) shows both, each with its owner's fingerprint, its time and its event.
    /// </summary>
    [Fact]
    public async Task TheConsolesContextShowsEveryOwnersClaimsAndHandOffs()
    {
        using var a = new TempHome();
        using var b = new TempHome();
        using var files = new TempHome();
        var (keyA, keyB) = Team(a, b, files);
        await using var hub = await RunningHub.StartAsync(Path.Combine(files.Path, "hub.db"), keyA, keyB);
        var url = hub.Url.ToString();

        Run(a.Path, VesselA, "cell", "claim", "--goal", "draw the map", "--creatura", "alpha");
        Run(b.Path, VesselB, "cell", "claim", "--goal", "measure the river", "--creatura", "beta");
        Run(b.Path, VesselB, "cell", "handoff", "--reason", "the boat is A's", "--creatura", "beta");
        Run(b.Path, VesselB, "cell", "sync", "--hub", url, "--creatura", "beta");
        Run(a.Path, VesselA, "cell", "sync", "--hub", url, "--creatura", "alpha");

        var ledger = LedgerOf(a.Path, keyA, keyB);
        var claimA = ledger.Entries.Single(e => e.Kind == EntryKind.Claim && e.Endorsement.OwnerPublicKey == keyA);
        var handOffB = ledger.Entries.Single(e => e.Kind == EntryKind.HandOff);
        var fingerprintA = CellKey.FingerprintOf(keyA);
        var fingerprintB = CellKey.FingerprintOf(keyB);
        Assert.NotEqual(fingerprintA, fingerprintB);

        // The model the screen draws, read through the creatura command as the console does.
        var cli = new InProcess(a.Path, VesselA);
        var snapshot = new ContextModel(cli, ["--creatura", "alpha"]).Read();
        Assert.Null(snapshot.Problem);
        var rowA = Assert.Single(snapshot.Rows, r => r.Event == "claim" && r.Owner == fingerprintA);
        var rowB = Assert.Single(snapshot.Rows, r => r.Event == "hand-off");
        Assert.Equal((claimA.Timestamp, "draw the map"), (rowA.At, rowA.Text));
        Assert.Equal((handOffB.Timestamp, fingerprintB, "the boat is A's"), (rowB.At, rowB.Owner, rowB.Text));
        Assert.Equal(snapshot.Rows.OrderBy(r => r.At).ToList(), snapshot.Rows);

        // What the screen's columns show for each: time, event, owner.
        string Cell(ContextRow row, string column) => ContextScreen.Columns[column](row).ToString()!;
        Assert.Equal([CellJson.Stamp(claimA.Timestamp), "claim", fingerprintA], new[] { "at (UTC)", "event", "owner" }.Select(c => Cell(rowA, c)));
        Assert.Equal([CellJson.Stamp(handOffB.Timestamp), "hand-off", fingerprintB], new[] { "at (UTC)", "event", "owner" }.Select(c => Cell(rowB, c)));

        // The console's own command, printed: both lines, with owner, time and event.
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, ConsoleProgram.Context(["--home", a.Path, "--print"], output, error, redirected: true, cli));
        var lines = output.ToString().Split('\n');
        Assert.Contains(lines, l => l.Contains(CellJson.Stamp(claimA.Timestamp)) && l.Contains("claim by " + fingerprintA) && l.Contains(claimA.Id) && l.Contains("draw the map"));
        Assert.Contains(lines, l => l.Contains(CellJson.Stamp(handOffB.Timestamp)) && l.Contains("hand-off from " + fingerprintB) && l.Contains(handOffB.Id) && l.Contains("the boat is A's"));
        Assert.Contains("hand-off", Run(a.Path, VesselA, "cell", "context", "--creatura", "alpha"));
    }

    /// <summary>
    /// Criteria 3 and 6: a ledger of owners A and B synced from a folder named the Linux way (forward slashes) to one
    /// named the Windows way (backslashes), and back, on whichever system runs the test: both folders end with the
    /// same bytes and the same hash chain, every entry verifies against the two trusted keys, and a home's
    /// <c>cell sync --folder</c> reads the folder named either way.
    /// </summary>
    [Fact]
    public void ALedgerSyncedBetweenWindowsAndLinuxFoldersIsTheSameHashChain()
    {
        using var root = new TempHome();
        using var dirA = new TempHome();
        using var dirB = new TempHome();
        var homeA = new CellHome(dirA.Path);
        var homeB = new CellHome(dirB.Path);
        using var ownerA = homeA.EnsureOwner(out _);
        using var ownerB = homeB.EnsureOwner(out _);
        using var a = homeA.Endorse(homeA.OpenCell(VesselA, Position.InProcess("alpha"), "alpha"));
        using var b = homeB.Endorse(homeB.OpenCell(VesselB, Position.InProcess("beta"), "beta"));
        string[] both = [ownerA.PublicKey, ownerB.PublicKey];

        var linux = root.Path.Replace('\\', '/') + "/linux/team";
        var windows = root.Path.Replace('/', '\\') + "\\windows\\team";
        Assert.Equal(Path.Combine(root.Path, "linux", "team"), LedgerFolder.Native(linux));
        Assert.Equal(Path.Combine(root.Path, "windows", "team"), LedgerFolder.Native(windows));

        // A's vessel writes the Linux folder; B's vessel reads it and writes the Windows folder.
        var onA = new WorkLedger(both);
        onA.Append(a, new HelloPayload(a.Identity), T0);
        onA.Append(a, new ClaimPayload("draw the map"), T0.AddMinutes(1));
        var first = LedgerFolder.Sync(onA, linux);
        Assert.Equal((0, 2), (first.Taken.Added, first.Given));

        var onB = new WorkLedger(both);
        onB.Append(b, new HelloPayload(b.Identity), T0);
        var claimB = onB.Append(b, new ClaimPayload("measure the river"), T0.AddMinutes(2));
        onB.Append(b, new HandOffPayload(claimB.Id, "the boat is A's"), T0.AddMinutes(3));
        var fromLinux = LedgerFolder.Sync(onB, linux);
        Assert.Equal((2, 3), (fromLinux.Taken.Added, fromLinux.Given));
        Assert.Empty(fromLinux.Taken.Rejected);
        Assert.Equal((0, 5), (LedgerFolder.Sync(onB, windows).Taken.Added, onB.Count));

        // And the reverse: a third vessel reads the Windows folder, adds to it, and A reads it back into Linux.
        var onC = new WorkLedger(both);
        Assert.Equal(5, LedgerFolder.Sync(onC, windows).Taken.Added);
        onC.Append(a, new ProgressPayload(onC.Entries.Single(e => e.Kind == EntryKind.Claim && e.Cell == a.Id).Id, "the coast is drawn"), T0.AddMinutes(4));
        LedgerFolder.Sync(onC, windows);
        var back = LedgerFolder.Sync(onA, windows);
        Assert.Equal((4, 0), (back.Taken.Added, back.Given));
        Assert.Empty(back.Taken.Rejected);
        LedgerFolder.Sync(onA, linux);

        // The same bytes in both folders, the same chain of hashes, and every entry verifies against A's and B's keys.
        var linuxFile = Path.Combine(root.Path, "linux", "team", LedgerFolder.FileName);
        var windowsFile = Path.Combine(root.Path, "windows", "team", LedgerFolder.FileName);
        Assert.Equal(File.ReadAllBytes(linuxFile), File.ReadAllBytes(windowsFile));
        Assert.DoesNotContain((byte)'\r', File.ReadAllBytes(windowsFile));
        var fromLinuxFolder = new WorkLedger(both);
        var fromWindowsFolder = new WorkLedger(both);
        Assert.Empty(LedgerFolder.Store(linux).LoadInto(fromLinuxFolder).Rejected);
        Assert.Empty(LedgerFolder.Store(windows).LoadInto(fromWindowsFolder).Rejected);
        Assert.Equal(6, fromLinuxFolder.Count);
        Assert.Equal(fromLinuxFolder.Entries.Select(e => e.Hash()), fromWindowsFolder.Entries.Select(e => e.Hash()));
        Assert.Equal(fromLinuxFolder.Digest(), fromWindowsFolder.Digest());
        Assert.Equal(onA.Digest(), onC.Digest());
        Assert.All(fromWindowsFolder.Entries, e => Assert.Null(fromWindowsFolder.Verify(e)));
        Assert.Equal(new[] { ownerA.PublicKey, ownerB.PublicKey }.Order(), fromWindowsFolder.Entries.Select(e => e.Endorsement.OwnerPublicKey).Distinct().Order());

        // A home that trusts A alone refuses B's half: the trust is what lets the teammate's entries in.
        var aloneA = new WorkLedger(ownerA.PublicKey);
        Assert.Equal(3, LedgerFolder.Store(windows).LoadInto(aloneA).Rejected.Count);

        // The command: a home with a teammate's trust syncs with the folder named the other system's way.
        using var cliHome = new TempHome();
        var vessel = new FakeVessel("raw-vessel-team-d", "dock");
        Run(cliHome.Path, vessel, "cell", "init", "--creatura", "delta");
        Run(cliHome.Path, vessel, "cell", "trust", "--key", ownerA.PublicKey, "--creatura", "delta");
        Run(cliHome.Path, vessel, "cell", "trust", "--key", ownerB.PublicKey, "--creatura", "delta");
        var synced = Run(cliHome.Path, vessel, "cell", "sync", "--folder", OperatingSystem.IsWindows() ? linux : windows, "--creatura", "delta");
        Assert.Contains("received     6 new, 0 already held, 0 refused", synced);
        Assert.Contains("sent         1 entry", synced);   // its own hello, from init
        var again = Run(cliHome.Path, vessel, "cell", "sync", "--folder", OperatingSystem.IsWindows() ? windows : linux, "--creatura", "delta");
        Assert.Contains("received     0 new, 6 already held, 0 refused", again);
        Assert.Equal(File.ReadAllBytes(linuxFile), File.ReadAllBytes(windowsFile));
        Assert.Contains("draw the map", Encoding.UTF8.GetString(File.ReadAllBytes(windowsFile)));
    }
}
