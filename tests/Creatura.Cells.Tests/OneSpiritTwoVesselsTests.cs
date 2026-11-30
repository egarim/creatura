using Creatura;
using Creatura.Cells;

namespace Creatura.Cells.Tests;

/// <summary>
/// V2 (docs/reading-one-spirit-one-vessel.md): one spirit, two vessels — and the half C3 leaves open.
/// <see cref="PreRegisteredTests"/> already says the moved creatura keeps its id, its record and a new key on the new
/// vessel. This says the other half: its open commitment survives the move too. The claim was signed on the old
/// vessel and stays there as a fact of where the work started; the moved cell continues it with a progress and a
/// release under the same creatura id. Falsifier: the moved cell cannot continue the claim, or the path of the work
/// stops naming one creatura.
/// </summary>
public class OneSpiritTwoVesselsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AMovedCreaturaContinuesTheClaimItMadeOnTheOldVessel()
    {
        using var dir = new TempHome();
        var home = new CellHome(dir.Path);
        using var owner = home.EnsureOwner(out _);
        var ledger = new WorkLedger(owner.PublicKey);

        using var before = home.Init(new FakeVessel("raw-one-spirit-old"), Position.InProcess("old"), "wanderer", T0);
        var claim = ledger.Append(before, new ClaimPayload("carry the hub to the new vessel") { Repo = "egarim/creatura", Branch = "main" }, T0);

        // The whole home is carried to the second vessel: same creatura, another vessel id and key (C3).
        using var after = home.Init(new FakeVessel("raw-one-spirit-new"), Position.InProcess("new"), "wanderer", T0.AddHours(1));
        Assert.Equal(before.Identity.Creatura, after.Identity.Creatura);
        Assert.NotEqual(before.Identity.Hardware.VesselId, after.Identity.Hardware.VesselId);
        Assert.NotEqual(before.Identity.PublicKey, after.Identity.PublicKey);

        // The commitment survives: the moved cell, with the new key, continues the claim the old cell made.
        ledger.Append(after, new ProgressPayload(claim.Id, "opened on the new vessel"), T0.AddHours(1));
        ledger.Append(after, new ReleasePayload(claim.Id, "hub carried; the suite is green"), T0.AddHours(2));

        Assert.Equal([EntryKind.Claim, EntryKind.Progress, EntryKind.Release], ledger.PathOf(claim.Id).Select(e => e.Kind));
        Assert.Equal(ClaimState.Released, ledger.StateOf(claim.Id));
        Assert.Empty(ledger.WhoIsWorkingOn());

        // One creatura, two vessels: the claim says where the work started, the path says where it was carried, and
        // the two cell keys on it are the old vessel's and the new one's.
        var path = ledger.PathOf(claim.Id);
        Assert.Equal(new[] { before.Identity.Creatura.Value }, path.Select(e => e.Endorsement.Creatura).Distinct());
        Assert.Equal(new[] { before.Identity.Hardware.VesselId, after.Identity.Hardware.VesselId }, path.Select(e => e.Endorsement.VesselId).Distinct());
        Assert.Equal(2, path.Select(e => e.Cell).Distinct().Count());
    }
}
