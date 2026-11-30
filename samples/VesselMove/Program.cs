using Creatura;
using Creatura.Cells;

// One spirit, two vessels (docs/reading-one-spirit-one-vessel.md, V2), as a program:
//
//     dotnet run --project samples/VesselMove
//
// A cell claims work on the first vessel. The whole home is then carried to a second one, as a backup restored on
// another machine would be: the same creatura opens there with a new key and a new stay (C3). This program shows the
// half C3 leaves open — the open commitment survives the move. The claim stays on the old vessel as the fact of where
// the work started, and the moved cell continues it, so the path of the work names one creatura and two vessels.

var root = Path.Combine(Path.GetTempPath(), "creatura-vessel-move-" + Guid.NewGuid().ToString("N")[..8]);
var oldVessel = new FixedVessel("raw-one-spirit-old", "vessel-one");
var newVessel = new FixedVessel("raw-one-spirit-new", "vessel-two");

try
{
    var home = new CellHome(root);
    using var owner = home.EnsureOwner(out _);
    var ledger = new WorkLedger(owner.PublicKey);

    void Line(string label, string value) => Console.WriteLine($"  {label,-11} {value}");
    string Short(string id) => id.Length <= 16 ? id : id[..16] + "…";

    Console.WriteLine("== one spirit, two vessels");
    using var before = home.Init(oldVessel, Position.InProcess("old"), "wanderer");
    Line("vessel one", $"{Short(before.Identity.Hardware.VesselId)} ({oldVessel.RawIdentifier()}, hashed with the home's salt)");
    Line("cell", $"{before.Id}  creatura {before.Identity.Creatura}  key {Short(before.Identity.Fingerprint)}");

    var claim = ledger.Append(before, new ClaimPayload("carry the hub to the new vessel") { Repo = "egarim/creatura", Branch = "main" });
    Line("claim", $"{claim.Id}  \"carry the hub to the new vessel\"");

    Console.WriteLine("-- the whole home is carried to the second vessel: another hardware id, a new key, a new stay");
    using var after = home.Init(newVessel, Position.InProcess("new"), "wanderer");
    Line("vessel two", Short(after.Identity.Hardware.VesselId));
    Line("cell", $"{after.Id}  creatura {after.Identity.Creatura}  key {Short(after.Identity.Fingerprint)}");

    var stays = CellHome.VesselHistoryOf(home.Records.Load("wanderer")!);
    Line("stays", string.Join(", ", stays.Select(s => Short(s.VesselId))));

    Console.WriteLine("-- the moved cell continues the claim it made on the old vessel");
    ledger.Append(after, new ProgressPayload(claim.Id, "opened on the new vessel"));
    ledger.Append(after, new ReleasePayload(claim.Id, "hub carried; the suite is green"));

    var path = ledger.PathOf(claim.Id);
    Line("path", string.Join(" > ", path.Select(e => e.Kind)));
    Line("state", $"{ledger.StateOf(claim.Id)}; {ledger.WhoIsWorkingOn().Count} still working on it");
    Line("creaturas", string.Join(", ", path.Select(e => e.Endorsement.Creatura).Distinct()));
    Line("vessels", string.Join(", ", path.Select(e => Short(e.Endorsement.VesselId)).Distinct()));

    var held = before.Identity.Creatura == after.Identity.Creatura
        && before.Identity.Hardware.VesselId != after.Identity.Hardware.VesselId
        && before.Identity.PublicKey != after.Identity.PublicKey
        && stays.Count == 2
        && path.Select(e => e.Kind).SequenceEqual([EntryKind.Claim, EntryKind.Progress, EntryKind.Release])
        && ledger.StateOf(claim.Id) == ClaimState.Released
        && ledger.WhoIsWorkingOn().Count == 0
        && path.Select(e => e.Endorsement.Creatura).Distinct().Count() == 1
        && path.Select(e => e.Endorsement.VesselId).Distinct().Count() == 2;

    Console.WriteLine(held
        ? "V2 holds: a move is a new stay, not a new agent, and the claim it made is still its own."
        : "V2 failed: the move lost the creatura, the stays, the path or the claim.");
    return held ? 0 : 1;
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
}

/// <summary>A vessel with a known raw identifier, so the program can move the home between two of them.</summary>
internal sealed class FixedVessel(string raw, string host) : IVesselSource
{
    public string? RawIdentifier() => raw;

    public string? Chip() => "Sample Chip";

    public int? Cores() => 4;

    public long? MemoryBytes() => 8L * 1024 * 1024 * 1024;

    public string? Os() => "SampleOS";

    public string? OsVersion() => "1.0";

    public string? Architecture() => "arm64";

    public string? HostName() => host;

    public string? MeshStatusJson() => null;
}
