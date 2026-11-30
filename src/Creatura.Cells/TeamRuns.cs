using System.Text.Json;
using System.Text.Json.Serialization;

namespace Creatura.Cells;

/// <summary>
/// What broke a guardrail in a team run (docs/design-team.md): the rule (<c>denyWriteOutsideWorkspace</c>), the tool
/// call that tried it and the path it named. The write itself never happened.
/// </summary>
public sealed record TeamViolation(string Rule, string Tool, string Path)
{
    public string? Detail { get; init; }
}

/// <summary>
/// The owner's signed word on one team coding run (docs/design-team.md): which task, which run, which agent, the
/// baseline's tree hash and how the run ended, with the stop reason or the violation when there is one, the hash of
/// the team run entry before it in this ledger (<see cref="PreviousHash"/>: the team runs form a chain), when, the
/// owner's public key and the owner's signature over all of it. The names are snake_case, as Vivarium reads them.
/// </summary>
public sealed record TeamRunClaim
{
    private const string Purpose = "creatura team run v1";

    [JsonPropertyName("task_id")]
    public required string TaskId { get; init; }

    [JsonPropertyName("run_id")]
    public required string RunId { get; init; }

    [JsonPropertyName("agent")]
    public required string Agent { get; init; }

    [JsonPropertyName("baseline_hash")]
    public required string BaselineHash { get; init; }

    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("stop_reason")]
    public string? StopReason { get; init; }

    [JsonPropertyName("violation")]
    public TeamViolation? Violation { get; init; }

    [JsonPropertyName("previous_hash")]
    public string? PreviousHash { get; init; }

    [JsonPropertyName("issued_at")]
    public required DateTimeOffset IssuedAt { get; init; }

    [JsonPropertyName("owner_public_key")]
    public string OwnerPublicKey { get; init; } = "";

    [JsonPropertyName("signature")]
    public string Signature { get; init; } = "";

    [JsonIgnore]
    public string OwnerFingerprint => CellKey.FingerprintOf(OwnerPublicKey);

    public byte[] SignedBytes()
    {
        var fields = new Dictionary<string, string>
        {
            ["purpose"] = Purpose,
            ["task_id"] = TaskId,
            ["run_id"] = RunId,
            ["agent"] = Agent,
            ["baseline_hash"] = BaselineHash,
            ["status"] = Status,
            ["issued_at"] = CellJson.Stamp(IssuedAt),
            ["owner_public_key"] = OwnerPublicKey,
        };
        if (StopReason is { } reason) fields["stop_reason"] = reason;
        if (Violation is { } violation) fields["violation"] = CellJson.Canonical(CellJson.ToElement(violation));
        if (PreviousHash is { } previous) fields["previous_hash"] = previous;
        return CellJson.CanonicalBytes(JsonSerializer.SerializeToElement(fields));
    }

    /// <summary>True when it names a task, a run, an agent, a baseline and a status, and the owner's signature verifies.</summary>
    public bool Verify() =>
        !string.IsNullOrWhiteSpace(TaskId) && !string.IsNullOrWhiteSpace(RunId) && !string.IsNullOrWhiteSpace(Agent)
        && !string.IsNullOrWhiteSpace(BaselineHash) && !string.IsNullOrWhiteSpace(Status)
        && !string.IsNullOrEmpty(Signature) && CellKey.Verify(OwnerPublicKey, SignedBytes(), Signature);
}

/// <summary>
/// A team run in the ledger: <c>type</c> <c>team.run</c>, the fields Vivarium filters on in camelCase, and the owner's
/// signed <see cref="Claim"/>, whose fields they must repeat exactly.
/// </summary>
public sealed record TeamRunPayload : IEntryPayload
{
    public const string TypeName = "team.run";

    public static EntryKind Kind => EntryKind.TeamRun;

    public string Type { get; init; } = TypeName;

    public required string TaskId { get; init; }

    public required string RunId { get; init; }

    public required string Agent { get; init; }

    public required string BaselineHash { get; init; }

    public required string Status { get; init; }

    public string? StopReason { get; init; }

    public TeamViolation? Violation { get; init; }

    /// <summary>The <see cref="SignedEntry.Hash"/> of the team run entry before this one, or null for the first.</summary>
    public string? Previous { get; init; }

    public required TeamRunClaim Claim { get; init; }

    public static TeamRunPayload Of(TeamRunClaim claim) => new()
    {
        TaskId = claim.TaskId,
        RunId = claim.RunId,
        Agent = claim.Agent,
        BaselineHash = claim.BaselineHash,
        Status = claim.Status,
        StopReason = claim.StopReason,
        Violation = claim.Violation,
        Previous = claim.PreviousHash,
        Claim = claim,
    };

    /// <summary>True when the entry's own fields are the claim's.</summary>
    public bool MatchesClaim() =>
        Type == TypeName && TaskId == Claim.TaskId && RunId == Claim.RunId && Agent == Claim.Agent && BaselineHash == Claim.BaselineHash
        && Status == Claim.Status && StopReason == Claim.StopReason && Violation == Claim.Violation && Previous == Claim.PreviousHash;
}

public static class TeamRunLedger
{
    /// <summary>The team run entries, in ledger order.</summary>
    public static IReadOnlyList<SignedEntry> TeamRuns(this WorkLedger ledger) => ledger.Entries.Where(e => e.Kind == EntryKind.TeamRun).ToList();

    /// <summary>The latest team run entry for the run id, or null.</summary>
    public static SignedEntry? TeamRunOf(this WorkLedger ledger, string runId) =>
        ledger.Entries.LastOrDefault(e => e.Kind == EntryKind.TeamRun && e.Body<TeamRunPayload>().RunId == runId);

    /// <summary>The hash the next team run chains to: the latest team run entry's, or null when there is none.</summary>
    public static string? TeamChainHead(this WorkLedger ledger) => ledger.Entries.LastOrDefault(e => e.Kind == EntryKind.TeamRun)?.Hash();

    /// <summary>
    /// Why the team run chain does not hold, or null when it does: every team run names, as its previous, null (the
    /// first) or the hash of another team run entry in this ledger, so a team run taken out breaks the one after it.
    /// </summary>
    public static string? VerifyTeamChain(this WorkLedger ledger)
    {
        var runs = ledger.TeamRuns();
        var hashes = runs.Select(e => e.Hash()).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in runs)
        {
            if (entry.Body<TeamRunPayload>().Previous is { } previous && !hashes.Contains(previous))
                return $"{entry.Id} chains to {previous[..Math.Min(16, previous.Length)]}, which is no team run here";
        }
        return null;
    }
}
