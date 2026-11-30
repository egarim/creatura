using System.Text.Json;

namespace Creatura.Cells.Tests;

/// <summary>Team runs in the ledger (docs/design-team.md): owner-signed, the entry's fields the claim's, chained by hash.</summary>
public sealed class TeamRunLedgerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static TeamRunClaim Unsigned(string run, string? previous = null, string status = "succeeded") => new()
    {
        TaskId = "task-1",
        RunId = run,
        Agent = "claude-code",
        BaselineHash = new string('a', 64),
        Status = status,
        PreviousHash = previous,
        IssuedAt = T0,
    };

    [Fact]
    public void A_signed_team_run_enters_the_ledger_with_its_fields_and_chains_to_the_one_before()
    {
        using var dir = new TempHome();
        var home = new CellHome(dir.Path);
        using var owner = home.EnsureOwner(out _);
        using var cell = home.Endorse(home.OpenCell(new FakeVessel("raw-t"), Position.InProcess("t"), "team"));
        var ledger = new WorkLedger(owner.PublicKey);

        var first = ledger.Append(cell, TeamRunPayload.Of(owner.SignTeamRun(Unsigned("run-1", ledger.TeamChainHead()))), T0);
        var second = ledger.Append(cell, TeamRunPayload.Of(owner.SignTeamRun(Unsigned("run-2", ledger.TeamChainHead()) with
        {
            Status = "guardrail_violation",
            Violation = new TeamViolation("denyWriteOutsideWorkspace", "write_file", "/elsewhere/x"),
        })), T0.AddSeconds(1));

        Assert.Null(ledger.VerifyTeamChain());
        Assert.Equal(first.Hash(), second.Body<TeamRunPayload>().Previous);
        var payload = JsonDocument.Parse(second.Payload.GetRawText()).RootElement;
        Assert.Equal("team.run", payload.GetProperty("type").GetString());
        foreach (var field in new[] { "taskId", "runId", "agent", "baselineHash", "status", "violation" }) Assert.True(payload.TryGetProperty(field, out _), field);
        var claim = payload.GetProperty("claim");
        foreach (var field in new[] { "task_id", "run_id", "agent", "baseline_hash", "status", "signature", "owner_public_key" }) Assert.True(claim.TryGetProperty(field, out _), field);
        Assert.True(ledger.TeamRunOf("run-2")!.Body<TeamRunPayload>().Claim.Verify());

        // A copy of the ledger takes both; without the first, the second's chain does not hold.
        var copy = new WorkLedger(owner.PublicKey);
        Assert.Empty(copy.Merge(ledger.Entries).Rejected);
        var gap = new WorkLedger(owner.PublicKey);
        gap.Merge([second]);
        Assert.NotNull(gap.VerifyTeamChain());
    }

    [Fact]
    public void A_team_run_whose_fields_differ_from_its_claim_or_unsigned_by_the_owner_is_refused()
    {
        using var dir = new TempHome();
        var home = new CellHome(dir.Path);
        using var owner = home.EnsureOwner(out _);
        using var stranger = OwnerKey.Generate();
        using var cell = home.Endorse(home.OpenCell(new FakeVessel("raw-t"), Position.InProcess("t"), "team"));
        var ledger = new WorkLedger(owner.PublicKey);

        var lying = TeamRunPayload.Of(owner.SignTeamRun(Unsigned("run-1", status: "failed"))) with { Status = "succeeded" };
        Assert.Throws<InvalidOperationException>(() => ledger.Append(cell, lying, T0));
        var forged = TeamRunPayload.Of(owner.SignTeamRun(Unsigned("run-1")) with { Status = "failed" });
        Assert.Throws<InvalidOperationException>(() => ledger.Append(cell, forged, T0));
        Assert.Throws<InvalidOperationException>(() => ledger.Append(cell, TeamRunPayload.Of(stranger.SignTeamRun(Unsigned("run-1"))), T0));
        Assert.Equal(0, ledger.Count);
    }
}
