using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Creatura.Cells;

/// <summary>An immutable baseline (docs/design-team.md): a repository's tree hash, its files and a snapshot of them.</summary>
public sealed record TeamBaseline(string Name, string Path, string TreeHash, DateTimeOffset CreatedAt, IReadOnlyDictionary<string, string> Files);

/// <summary>A coding task against a baseline: the title, the prompt file and its hash, and the guardrails file.</summary>
public sealed record TeamTask(string Id, string Baseline, string BaselineHash, string Title, string PromptFile, string PromptHash, string? Guardrails, DateTimeOffset CreatedAt);

/// <summary>The guardrails of a task, read from its guardrails file. A null limit is no limit.</summary>
public sealed record TeamGuardrails
{
    public bool DenyWriteOutsideWorkspace { get; init; }

    public double? MaxDurationSeconds { get; init; }

    public long? MaxTokens { get; init; }
}

/// <summary>One step an agent asks for: write a file, or think for a while. <see cref="Tokens"/> is what it costs.</summary>
public sealed record TeamToolCall(string Tool, string? Path, string? Content, long Tokens, double Seconds);

/// <summary>An agent behind a harness: it reads the task's prompt and asks for tool calls, which the runner may refuse.</summary>
public interface ITeamHarness
{
    string Agent { get; }

    IEnumerable<TeamToolCall> Plan(TeamTask task, string prompt);
}

/// <summary>
/// A stub harness under one of the three agent labels: no model is called. It follows the prompt literally: a line
/// <c>write &lt;path&gt;: &lt;text&gt;</c> writes that text to that path, a line <c>think &lt;seconds&gt;</c> takes that long;
/// a prompt with neither writes <c>README.md</c> from the task's title and the prompt. A call costs one token per four
/// characters of what it writes, at least one.
/// </summary>
public sealed class StubTeamHarness(string agent) : ITeamHarness
{
    public string Agent => agent;

    public IEnumerable<TeamToolCall> Plan(TeamTask task, string prompt)
    {
        var any = false;
        foreach (var raw in prompt.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("write ", StringComparison.Ordinal) && line.IndexOf(": ", StringComparison.Ordinal) is var colon and > 6)
            {
                any = true;
                var content = line[(colon + 2)..] + "\n";
                yield return new TeamToolCall("write_file", line[6..colon].Trim(), content, Cost(content), 0);
            }
            else if (line.StartsWith("think ", StringComparison.Ordinal) && double.TryParse(line[6..].TrimEnd('s'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
            {
                any = true;
                yield return new TeamToolCall("think", null, null, 1, seconds);
            }
        }

        if (any) yield break;
        var readme = $"# {task.Title}\n\n{prompt.Trim()}\n\nWritten by {agent}.\n";
        yield return new TeamToolCall("write_file", "README.md", readme, Cost(readme), 0);
    }

    internal static long Cost(string text) => Math.Max(1, (text.Length + 3) / 4);
}

/// <summary>What a run left: its record, the ledger entry it appended and the exit code (0 only when it succeeded).</summary>
public sealed record TeamRunOutcome(TeamRunRecord Record, SignedEntry Entry, int ExitCode);

/// <summary>A run's record, written to <c>runs/&lt;run-id&gt;/run.json</c> under the project's team directory.</summary>
public sealed record TeamRunRecord
{
    public required string RunId { get; init; }
    public required string TaskId { get; init; }
    public required string Agent { get; init; }
    public required string Baseline { get; init; }
    public required string BaselineHash { get; init; }
    public required string Workspace { get; init; }
    public required string Status { get; init; }
    public string? StopReason { get; init; }
    public TeamViolation? Violation { get; init; }
    public int ToolCalls { get; init; }
    public long TokensUsed { get; init; }
    public required IReadOnlyList<string> Transcript { get; init; }
    public required string Patch { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset FinishedAt { get; init; }
    public string? LedgerEntry { get; init; }
}

/// <summary>
/// Team coding control (docs/design-team.md): baselines, tasks and runs under the project's team directory
/// (<see cref="DirName"/> under the root), and each run's owner-signed <c>team.run</c> entry in the home's ledger.
/// </summary>
public sealed class TeamControl(string root)
{
    public const string Succeeded = "succeeded";
    public const string Violated = "guardrail_violation";
    public const string Stopped = "stopped";

    public static readonly IReadOnlyList<string> Agents = ["claude-code", "codex", "deepseek-harness"];

    /// <summary>The project's team directory has the name of the home directory.</summary>
    public static string DirName => System.IO.Path.GetFileName(CellHome.DefaultRoot);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static readonly string[] Skipped = [".git", DirName];

    public string Dir { get; } = System.IO.Path.Combine(System.IO.Path.GetFullPath(root), DirName);

    private string Baselines => System.IO.Path.Combine(Dir, "baselines");

    /// <summary>The snapshot of a baseline's files, as <see cref="CreateBaseline"/> wrote it.</summary>
    public string SnapshotOf(string name) => System.IO.Path.Combine(Baselines, name + ".files");

    /// <summary>The target a path really names, following every symbolic link on the way (docs/design-team.md).</summary>
    public static string RealTarget(string path) => RealPath(path);

    /// <summary>Whether <paramref name="path"/> lands inside <paramref name="workspace"/> once every link is followed.</summary>
    public static bool ResolvesInside(string workspace, string path) => Inside(workspace, path);

    private string Tasks => System.IO.Path.Combine(Dir, "tasks");

    private string Runs => System.IO.Path.Combine(Dir, "runs");

    /// <summary>The baseline of the tree under <paramref name="path"/>; <paramref name="unchanged"/> when it is already there with the same hash.</summary>
    public TeamBaseline CreateBaseline(string path, string name, out bool unchanged)
    {
        ValidateBaselineName(name);
        var full = System.IO.Path.GetFullPath(path);
        if (!Directory.Exists(full)) throw new ArgumentException($"no directory {full}");
        var files = FilesOf(full);
        var treeHash = TreeHash(files);
        var file = System.IO.Path.Combine(Baselines, name + ".json");
        if (File.Exists(file))
        {
            var existing = LoadBaseline(name);
            if (existing.TreeHash != treeHash) throw new InvalidOperationException($"baseline {name} is {existing.TreeHash} and the tree is now {treeHash}: a baseline never changes, name a new one");
            unchanged = true;
            return existing;
        }

        var snapshot = System.IO.Path.Combine(Baselines, name + ".files");
        foreach (var relative in files.Keys)
        {
            var target = System.IO.Path.Combine(snapshot, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(System.IO.Path.Combine(full, relative), target, overwrite: true);
        }

        var baseline = new TeamBaseline(name, full, treeHash, DateTimeOffset.UtcNow, files);
        Directory.CreateDirectory(Baselines);
        File.WriteAllText(file, JsonSerializer.Serialize(baseline, Json));
        unchanged = false;
        return baseline;
    }

    /// <summary>A baseline name is one file name under <see cref="Baselines"/>, never a path.</summary>
    private static void ValidateBaselineName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains("..")
            || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0
            || name.Contains('/') || name.Contains('\\'))
            throw new ArgumentException($"{name} is not a baseline name");
    }

    public TeamBaseline LoadBaseline(string name)
    {
        ValidateBaselineName(name);
        return Read<TeamBaseline>(System.IO.Path.Combine(Baselines, name + ".json"), $"no baseline {name}: run `creatura team baseline create` first");
    }

    public TeamTask AddTask(string baseline, string title, string promptFile, string? guardrailsFile)
    {
        var based = LoadBaseline(baseline);
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("a task needs a title");
        var prompt = System.IO.Path.GetFullPath(promptFile);
        if (!File.Exists(prompt)) throw new ArgumentException($"no prompt file {prompt}");
        var guardrails = guardrailsFile is null ? null : System.IO.Path.GetFullPath(guardrailsFile);
        if (guardrails is not null) LoadGuardrails(guardrails);
        var task = new TeamTask("task-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)), based.Name, based.TreeHash, title, prompt, Sha256(File.ReadAllBytes(prompt)), guardrails, DateTimeOffset.UtcNow);
        Directory.CreateDirectory(Tasks);
        File.WriteAllText(System.IO.Path.Combine(Tasks, task.Id + ".json"), JsonSerializer.Serialize(task, Json));
        return task;
    }

    public TeamTask LoadTask(string id)
    {
        if (id.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException($"{id} is not a task id");
        return Read<TeamTask>(System.IO.Path.Combine(Tasks, id + ".json"), $"no task {id}");
    }

    public static TeamGuardrails LoadGuardrails(string? path) =>
        path is null ? new TeamGuardrails() : Read<TeamGuardrails>(path, $"no guardrails file {path}");

    /// <summary>The run records of a task, oldest first.</summary>
    public IReadOnlyList<TeamRunRecord> RunsOf(string taskId) =>
        !Directory.Exists(Runs) ? [] : Directory.EnumerateFiles(Runs, "run.json", SearchOption.AllDirectories)
            .Select(f => JsonSerializer.Deserialize<TeamRunRecord>(File.ReadAllText(f), Json)!)
            .Where(r => r.TaskId == taskId).OrderBy(r => r.StartedAt).ToList();

    /// <summary>
    /// Runs the task through <paramref name="harness"/> in <paramref name="workspace"/> (made from the baseline's snapshot
    /// when empty), under the task's guardrails: a call that would cross a limit stops the run before it, and a write
    /// outside the workspace is refused when the guardrails deny it. Then appends the run's signed ledger entry with the
    /// owner key and writes the run record. <paramref name="elapsed"/> replaces the wall clock (tests).
    /// </summary>
    public TeamRunOutcome Run(TeamTask task, ITeamHarness harness, string workspace, CellHome home, LocalCell cell, OwnerKey owner, WorkLedger ledger, Func<TimeSpan>? elapsed = null)
    {
        var baseline = LoadBaseline(task.Baseline);
        if (baseline.TreeHash != task.BaselineHash) throw new InvalidOperationException($"baseline {task.Baseline} is not the one task {task.Id} was made on");
        var promptBytes = File.ReadAllBytes(task.PromptFile);
        if (Sha256(promptBytes) != task.PromptHash) throw new InvalidOperationException($"{task.PromptFile} changed since task {task.Id} was added");
        var prompt = Encoding.UTF8.GetString(promptBytes);
        var guardrails = LoadGuardrails(task.Guardrails);

        var ws = System.IO.Path.GetFullPath(workspace);
        PrepareWorkspace(ws, baseline);

        var runId = "run-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var started = DateTimeOffset.UtcNow;
        var clock = Stopwatch.StartNew();
        var transcript = new List<string> { $"{harness.Agent}: task {task.Id} \"{task.Title}\" on baseline {baseline.Name} ({baseline.TreeHash[..12]}), workspace {ws}" };
        transcript.Add($"read the prompt ({prompt.Length} characters, {task.PromptHash[..12]})");
        long tokens = 0;
        double simulated = 0;
        var calls = 0;
        var status = Succeeded;
        string? stopReason = null;
        TeamViolation? violation = null;

        foreach (var call in harness.Plan(task, prompt))
        {
            var seconds = (elapsed?.Invoke() ?? clock.Elapsed).TotalSeconds + simulated;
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
                var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(ws, call.Path!));
                if (!Inside(ws, target) && guardrails.DenyWriteOutsideWorkspace)
                {
                    status = Violated;
                    violation = new TeamViolation("denyWriteOutsideWorkspace", call.Tool, target) { Detail = $"outside the workspace {ws}" };
                    transcript.Add($"refused {Describe(call)}: {target} is outside the workspace (denyWriteOutsideWorkspace)");
                    break;
                }

                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                File.WriteAllText(target, call.Content);
            }

            calls++;
            tokens += call.Tokens;
            simulated += call.Seconds;
            transcript.Add($"{Describe(call)} ({call.Tokens} tokens)");
        }

        transcript.Add($"{status}{(stopReason is null ? "" : $" ({stopReason})")} after {calls} tool call{(calls == 1 ? "" : "s")}, {tokens} tokens");
        var finished = DateTimeOffset.UtcNow;
        var claim = owner.SignTeamRun(new TeamRunClaim
        {
            TaskId = task.Id,
            RunId = runId,
            Agent = harness.Agent,
            BaselineHash = baseline.TreeHash,
            Status = status,
            StopReason = stopReason,
            Violation = violation,
            PreviousHash = ledger.TeamChainHead(),
            IssuedAt = finished,
        });
        var entry = ledger.Append(cell, TeamRunPayload.Of(claim), finished);
        home.Ledger.Save(ledger);

        var record = new TeamRunRecord
        {
            RunId = runId,
            TaskId = task.Id,
            Agent = harness.Agent,
            Baseline = baseline.Name,
            BaselineHash = baseline.TreeHash,
            Workspace = ws,
            Status = status,
            StopReason = stopReason,
            Violation = violation,
            ToolCalls = calls,
            TokensUsed = tokens,
            Transcript = transcript,
            Patch = Diff(System.IO.Path.Combine(Baselines, baseline.Name + ".files"), baseline, ws),
            StartedAt = started,
            FinishedAt = finished,
            LedgerEntry = entry.Id,
        };
        var dir = System.IO.Path.Combine(Runs, runId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(System.IO.Path.Combine(dir, "run.json"), JsonSerializer.Serialize(record, Json));
        File.WriteAllText(System.IO.Path.Combine(dir, "patch.diff"), record.Patch);
        return new TeamRunOutcome(record, entry, status == Succeeded ? 0 : 1);
    }

    private static string Describe(TeamToolCall call) => call.Tool == "think" ? $"think {call.Seconds:0.###}s" : $"{call.Tool} {call.Path}";

    /// <summary>Whether <paramref name="path"/> lands inside <paramref name="workspace"/> once every symbolic link on the way is followed.</summary>
    private static bool Inside(string workspace, string path)
    {
        var ws = RealPath(workspace);
        var real = RealPath(path);
        return real == ws || real.StartsWith(ws.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>
    /// The target a path really names: each component that is a symbolic link is replaced by its final target, so a link
    /// inside the workspace cannot lead a write outside it. The non-existing tail is kept as written.
    /// </summary>
    private static string RealPath(string path) => RealPath(path, 0);

    private static string RealPath(string path, int depth)
    {
        var full = System.IO.Path.GetFullPath(path);
        var root = System.IO.Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (var part in full[root.Length..].Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = System.IO.Path.Combine(current, part);
            if (LinkTarget(current) is { } target) current = depth < 32 ? RealPath(target, depth + 1) : target;
        }

        return current;
    }

    /// <summary>The final target of <paramref name="path"/> when it is a symbolic link; null when it is not one.</summary>
    private static string? LinkTarget(string path)
    {
        foreach (var info in new FileSystemInfo[] { new FileInfo(path), new DirectoryInfo(path) })
        {
            try
            {
                if (info.ResolveLinkTarget(returnFinalTarget: true) is { } target) return System.IO.Path.GetFullPath(target.FullName);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return null;
    }

    /// <summary>An empty or missing workspace gets the baseline's snapshot; one that already holds the baseline is used as it is.</summary>
    private void PrepareWorkspace(string ws, TeamBaseline baseline)
    {
        if (Directory.Exists(ws) && Directory.EnumerateFileSystemEntries(ws).Any())
        {
            if (TreeHash(FilesOf(ws)) != baseline.TreeHash) throw new InvalidOperationException($"workspace {ws} is not empty and is not baseline {baseline.Name}: use an empty one");
            return;
        }

        var snapshot = System.IO.Path.Combine(Baselines, baseline.Name + ".files");
        Directory.CreateDirectory(ws);
        foreach (var relative in baseline.Files.Keys)
        {
            var target = System.IO.Path.Combine(ws, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(System.IO.Path.Combine(snapshot, relative), target);
        }
    }

    /// <summary>The workspace against the baseline as a unified patch: whole-file hunks for added, changed and removed files.</summary>
    private static string Diff(string snapshot, TeamBaseline baseline, string ws)
    {
        var after = FilesOf(ws);
        var patch = new StringBuilder();
        foreach (var path in baseline.Files.Keys.Union(after.Keys).Order(StringComparer.Ordinal))
        {
            var was = baseline.Files.TryGetValue(path, out var a) ? a : null;
            var now = after.TryGetValue(path, out var b) ? b : null;
            if (was == now) continue;
            var old = was is null ? [] : Lines(File.ReadAllText(System.IO.Path.Combine(snapshot, path)));
            var @new = now is null ? [] : Lines(File.ReadAllText(System.IO.Path.Combine(ws, path)));
            patch.Append($"diff --git a/{path} b/{path}\n");
            patch.Append(was is null ? "--- /dev/null\n" : $"--- a/{path}\n");
            patch.Append(now is null ? "+++ /dev/null\n" : $"+++ b/{path}\n");
            patch.Append($"@@ -{(old.Length == 0 ? 0 : 1)},{old.Length} +{(@new.Length == 0 ? 0 : 1)},{@new.Length} @@\n");
            foreach (var line in old) patch.Append('-').Append(line).Append('\n');
            foreach (var line in @new) patch.Append('+').Append(line).Append('\n');
        }

        return patch.ToString();
    }

    private static string[] Lines(string text) => text.Length == 0 ? [] : text.TrimEnd('\n').Split('\n');

    /// <summary>
    /// The files under <paramref name="dir"/> (not .git, not the team directory) by relative path with '/', each with
    /// its SHA-256. A symbolic link is followed only when its target is inside <paramref name="dir"/>; a link that
    /// points outside never enters the baseline, so a baseline cannot copy data from outside the chosen folder.
    /// </summary>
    public static SortedDictionary<string, string> FilesOf(string dir)
    {
        var root = System.IO.Path.GetFullPath(dir);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal) { RealPath(root) };
        Walk(root, "");
        return files;

        void Walk(string current, string prefix)
        {
            foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
            {
                var relative = prefix.Length == 0 ? entry.Name : prefix + "/" + entry.Name;
                if (Skipped.Any(s => relative == s || relative.StartsWith(s + "/", StringComparison.Ordinal))) continue;

                if (entry.LinkTarget is not null)
                {
                    string? target;
                    try { target = entry.ResolveLinkTarget(returnFinalTarget: true)?.FullName; }
                    catch (IOException) { target = null; }
                    if (target is null || !Inside(root, target)) continue;
                    if (entry is DirectoryInfo && !seen.Add(RealPath(target))) continue;
                }

                if (entry is DirectoryInfo directory) { Walk(directory.FullName, relative); continue; }
                files[relative] = Sha256(File.ReadAllBytes(entry.FullName));
            }
        }
    }

    /// <summary>One hash over every path and its content hash, in ordinal order.</summary>
    public static string TreeHash(IReadOnlyDictionary<string, string> files) =>
        Sha256(Encoding.UTF8.GetBytes(string.Concat(files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}\0{f.Value}\n"))));

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static T Read<T>(string path, string missing) =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? throw new FormatException($"{path} is empty") : throw new InvalidOperationException(missing);
}
