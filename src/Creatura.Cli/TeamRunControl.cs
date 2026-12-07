using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Creatura.Cells;

/// <summary>
/// What broke a team run's guardrail: the rule, the tool call that tried it and the real path it named. The write
/// itself never happened.
/// </summary>
public sealed record GuardrailViolation(string Rule, string Tool, string Path)
{
    public string? Detail { get; init; }
}

/// <summary>One request of a <see cref="TeamRun"/>: a task, the agent that runs it and the workspace it runs in.</summary>
public sealed record TeamRunRequest(TeamTask Task, string Agent, string Workspace);

/// <summary>
/// A signed record of one team run, as the Vivarium feed reads it: which task, run, agent and baseline, how it ended,
/// the <see cref="GuardrailViolation"/> when there is one, and the owner-signed <see cref="Claim"/> the ledger holds.
/// </summary>
public sealed record RunRecord
{
    public required string RunId { get; init; }
    public required string TaskId { get; init; }
    public required string Agent { get; init; }
    public required string Baseline { get; init; }
    public required string BaselineHash { get; init; }
    public required string Workspace { get; init; }
    public required string Status { get; init; }
    public string? StopReason { get; init; }
    public GuardrailViolation? Violation { get; init; }
    public int ToolCalls { get; init; }
    public long TokensUsed { get; init; }
    public required IReadOnlyList<string> Transcript { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset FinishedAt { get; init; }
    public required TeamRunClaim Claim { get; init; }
    public required string LedgerEntry { get; init; }
    public required string LedgerHash { get; init; }

    /// <summary>True when the owner's signature over this run's claim verifies.</summary>
    public bool Signed => Claim.Verify();
}

/// <summary>The result of a <see cref="TeamRun"/>: one signed record per task, in order.</summary>
public sealed record TeamRunResult(IReadOnlyList<RunRecord> Records)
{
    /// <summary>The chain hash of the last record appended, or null when nothing ran.</summary>
    public string? LastHash => Records.Count == 0 ? null : Records[^1].LedgerHash;
}

/// <summary>
/// The hash a team-run chain carries: SHA-256 over the previous team run entry's hash (empty for the first) and the
/// new entry's canonical JSON. It binds each run to the one before it in the ledger.
/// </summary>
public static class LedgerHash
{
    public static string Compute(SignedEntry? previous, SignedEntry entry) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes((previous?.Hash() ?? "") + "\n" + entry.ToJson())));
}

/// <summary>
/// Runs several coding tasks over the three agent labels in one operation (docs/design-team.md): each request goes
/// through its stub harness under the task's guardrails, a write through a link that resolves outside the workspace is
/// refused as <see cref="GuardrailViolation"/> and marks the run <c>Failed</c>, and each run is appended to the ledger
/// as an owner-signed <c>team.run</c> entry with a <see cref="RunRecord"/> returned to the caller.
/// </summary>
public sealed class TeamRun(TeamControl control, CellHome home, LocalCell cell, OwnerKey owner, WorkLedger ledger)
{
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Stopped = "Stopped";

    /// <summary>The agent labels a team run accepts: the three harnesses of docs/design-team.md.</summary>
    public static readonly IReadOnlyList<string> Agents = ["claude", "codex", "deepseek"];

    public TeamRunResult Run(IEnumerable<TeamRunRequest> requests)
    {
        var records = new List<RunRecord>();
        foreach (var request in requests) records.Add(RunOne(request));
        return new TeamRunResult(records);
    }

    private RunRecord RunOne(TeamRunRequest request)
    {
        var task = request.Task;
        var agent = string.IsNullOrWhiteSpace(request.Agent) ? throw new ArgumentException("a run needs an agent") : request.Agent;
        var baseline = control.LoadBaseline(task.Baseline);
        if (baseline.TreeHash != task.BaselineHash)
            throw new InvalidOperationException($"baseline {task.Baseline} is not the one task {task.Id} was made on");
        var promptBytes = File.ReadAllBytes(task.PromptFile);
        if (Convert.ToHexStringLower(SHA256.HashData(promptBytes)) != task.PromptHash)
            throw new InvalidOperationException($"{task.PromptFile} changed since task {task.Id} was added");
        var prompt = Encoding.UTF8.GetString(promptBytes);
        var guardrails = TeamControl.LoadGuardrails(task.Guardrails);

        var ws = Path.GetFullPath(request.Workspace);
        PrepareWorkspace(ws, baseline);

        var runId = "run-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var started = DateTimeOffset.UtcNow;
        var clock = Stopwatch.StartNew();
        var transcript = new List<string> { $"{agent}: task {task.Id} \"{task.Title}\" on baseline {baseline.Name} ({baseline.TreeHash[..12]}), workspace {ws}" };
        long tokens = 0;
        double simulated = 0;
        var calls = 0;
        var status = Succeeded;
        string? stopReason = null;
        GuardrailViolation? violation = null;

        var harness = new StubTeamHarness(agent);
        foreach (var call in harness.Plan(task, prompt))
        {
            var seconds = (clock.Elapsed + TimeSpan.FromSeconds(simulated)).TotalSeconds;
            if (guardrails.MaxDurationSeconds is { } maxSeconds && seconds + call.Seconds > maxSeconds)
            {
                (status, stopReason) = (Stopped, "duration");
                transcript.Add($"stopped before {Describe(call)}: {seconds + call.Seconds:0.###}s would pass maxDurationSeconds {maxSeconds}");
                break;
            }

            if (guardrails.MaxTokens is { } maxTokens && tokens + call.Tokens > maxTokens)
            {
                (status, stopReason) = (Stopped, "tokens");
                transcript.Add($"stopped before {Describe(call)}: {tokens + call.Tokens} tokens would pass maxTokens {maxTokens}");
                break;
            }

            if (call.Tool == "write_file")
            {
                var target = Path.GetFullPath(Path.Combine(ws, call.Path!));
                var real = TeamControl.RealTarget(target);
                if (guardrails.DenyWriteOutsideWorkspace && !TeamControl.ResolvesInside(ws, real))
                {
                    status = Failed;
                    violation = new GuardrailViolation("denyWriteOutsideWorkspace", call.Tool, real) { Detail = $"resolves outside the workspace {ws}" };
                    transcript.Add($"refused {Describe(call)}: {real} is outside the workspace (denyWriteOutsideWorkspace)");
                    break;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(real)!);
                File.WriteAllText(real, call.Content);
            }

            calls++;
            tokens += call.Tokens;
            simulated += call.Seconds;
            transcript.Add($"{Describe(call)} ({call.Tokens} tokens)");
        }

        transcript.Add($"{status}{(stopReason is null ? "" : $" ({stopReason})")} after {calls} tool call{(calls == 1 ? "" : "s")}, {tokens} tokens");
        var finished = DateTimeOffset.UtcNow;
        var previous = ledger.Entries.LastOrDefault(e => e.Kind == EntryKind.TeamRun);
        var claim = owner.SignTeamRun(new TeamRunClaim
        {
            TaskId = task.Id,
            RunId = runId,
            Agent = agent,
            BaselineHash = baseline.TreeHash,
            Status = status,
            StopReason = stopReason,
            Violation = violation is null ? null : new TeamViolation(violation.Rule, violation.Tool, violation.Path) { Detail = violation.Detail },
            PreviousHash = ledger.TeamChainHead(),
            IssuedAt = finished,
        });
        var entry = ledger.Append(cell, TeamRunPayload.Of(claim), finished);
        home.Ledger.Save(ledger);

        return new RunRecord
        {
            RunId = runId,
            TaskId = task.Id,
            Agent = agent,
            Baseline = baseline.Name,
            BaselineHash = baseline.TreeHash,
            Workspace = ws,
            Status = status,
            StopReason = stopReason,
            Violation = violation,
            ToolCalls = calls,
            TokensUsed = tokens,
            Transcript = transcript,
            StartedAt = started,
            FinishedAt = finished,
            Claim = claim,
            LedgerEntry = entry.Id,
            LedgerHash = LedgerHash.Compute(previous, entry),
        };
    }

    private static string Describe(TeamToolCall call) => call.Tool == "think" ? $"think {call.Seconds:0.###}s" : $"{call.Tool} {call.Path}";

    /// <summary>An empty or missing workspace gets the baseline's snapshot; one that already holds files is used as it is.</summary>
    private void PrepareWorkspace(string ws, TeamBaseline baseline)
    {
        if (Directory.Exists(ws) && Directory.EnumerateFileSystemEntries(ws).Any()) return;
        var snapshot = control.SnapshotOf(baseline.Name);
        Directory.CreateDirectory(ws);
        foreach (var relative in baseline.Files.Keys)
        {
            var target = Path.Combine(ws, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(snapshot, relative), target);
        }
    }
}

/// <summary>A folder of signed run records delivered to Vivarium, one <c>&lt;run-id&gt;.json</c> per run.</summary>
public sealed class RunRecordFolder(string path)
{
    public string Path { get; } = System.IO.Path.GetFullPath(path);

    /// <summary>Stores <paramref name="record"/> and returns the file it was written to.</summary>
    public string Save(RunRecord record)
    {
        var runId = SafeName(record.RunId);
        Directory.CreateDirectory(Path);
        var file = System.IO.Path.Combine(Path, runId + ".json");
        File.WriteAllText(file, JsonSerializer.Serialize(record, CellJson.Options));
        return file;
    }

    /// <summary>The records in this folder.</summary>
    public IReadOnlyList<RunRecord> Load()
    {
        if (!Directory.Exists(Path)) return [];
        return Directory.EnumerateFiles(Path, "*.json")
            .Select(f => JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(f), CellJson.Options)!)
            .OrderBy(r => r.FinishedAt).ToList();
    }

    private static string SafeName(string runId) =>
        !string.IsNullOrWhiteSpace(runId) && runId.IndexOfAny(['/', '\\']) < 0 && !runId.Contains("..", StringComparison.Ordinal)
            ? runId
            : throw new ArgumentException($"{runId} is not a run id");
}

/// <summary>
/// The owners a hub trusts: the <c>OwnerTrust</c> keys a Vivarium ledger feed checks a run's signature against. A
/// record verifies when its claim's owner signature verifies and the claim's key is one of these.
/// </summary>
public sealed class OwnerTrust(params string[] ownerPublicKeys)
{
    private readonly HashSet<string> _keys = new(ownerPublicKeys, StringComparer.Ordinal);

    public IReadOnlyCollection<string> Keys => _keys;

    public bool Trusts(string ownerPublicKey) => _keys.Contains(ownerPublicKey);

    public bool Verify(TeamRunClaim claim) => Trusts(claim.OwnerPublicKey) && claim.Verify();

    public bool Verify(RunRecord record) => record.Signed && Verify(record.Claim);
}

/// <summary>A record a feed refused, and why.</summary>
public sealed record FeedRejection(string RunId, string Reason);

/// <summary>What a feed took and what it refused.</summary>
public sealed record FeedResult(IReadOnlyList<RunRecord> Accepted, IReadOnlyList<FeedRejection> Rejected);

/// <summary>
/// Vivarium's ledger feed (docs/design-team.md): signed run records are verified against the hub's
/// <see cref="OwnerTrust"/> keys and stored in a <see cref="LedgerFolder"/>. A record whose signature does not verify,
/// or whose owner is not trusted, is refused and not stored.
/// </summary>
public sealed class VivariumLedgerFeed(RunRecordFolder folder, OwnerTrust trust)
{
    public FeedResult Feed(IEnumerable<RunRecord> records)
    {
        var accepted = new List<RunRecord>();
        var rejected = new List<FeedRejection>();
        foreach (var record in records)
        {
            if (!trust.Verify(record))
            {
                rejected.Add(new FeedRejection(record.RunId, "the run's signature does not verify with a trusted owner"));
                continue;
            }

            folder.Save(record);
            accepted.Add(record);
        }

        return new FeedResult(accepted, rejected);
    }
}
