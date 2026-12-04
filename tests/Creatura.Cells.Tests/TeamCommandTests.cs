using System.Text.Json;

namespace Creatura.Cells.Tests;

/// <summary>
/// <c>creatura team</c> and <c>creatura ledger verify</c> end to end (docs/design-team.md), one test per acceptance
/// criterion of T-CRE-01, through stub harnesses: no model is called.
/// </summary>
public sealed class TeamCommandTests : IDisposable
{
    private readonly TempHome _dir = new();
    private readonly FakeVessel _vessel = new("raw-team");

    private string Home => Path.Combine(_dir.Path, "home");
    private string Root => Path.Combine(_dir.Path, "project");
    private string Repo => Path.Combine(_dir.Path, "demo-repo");
    private string Team => Path.Combine(Root, TeamControl.DirName);

    public TeamCommandTests()
    {
        Directory.CreateDirectory(Path.Combine(Repo, "src"));
        File.WriteAllText(Path.Combine(Repo, "src", "main.txt"), "hello\n");
        Directory.CreateDirectory(Root);
    }

    public void Dispose() => _dir.Dispose();

    private (int Code, string Out, string Err) Cli(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = TeamCommand.Run([.. args, "--home", Home, "--root", Root], output, error, _vessel);
        return (code, output.ToString(), error.ToString());
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir.Path, name);
        File.WriteAllText(path, text);
        return path;
    }

    private string Task(string prompt, string guardrails)
    {
        Assert.Equal(0, Cli("team", "baseline", "create", "--path", Repo, "--name", "b1").Code);
        var (code, output, error) = Cli("team", "task", "add", "--baseline", "b1", "--title", "Add README", "--prompt-file", Write("prompt.md", prompt), "--guardrails", Write("guardrails.json", guardrails));
        Assert.True(code == 0, error);
        return output.Trim();
    }

    private JsonElement RunRecord(string output)
    {
        var runId = output.Split(' ')[0];
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(Team, "runs", runId, "run.json"))).RootElement;
    }

    private static JsonElement LedgerPayload(string home, string runId)
    {
        var ledger = JsonDocument.Parse(File.ReadAllText(Path.Combine(home, "ledger.json"))).RootElement;
        var entries = ledger.ValueKind == JsonValueKind.Array ? ledger : ledger.GetProperty("entries");
        return entries.EnumerateArray().Select(e => e.GetProperty("payload")).Single(p => p.TryGetProperty("runId", out var r) && r.GetString() == runId);
    }

    [Fact]
    public void A_baseline_is_written_with_its_tree_hash_and_a_second_create_without_changes_is_unchanged()
    {
        var (code, first, _) = Cli("team", "baseline", "create", "--path", Repo, "--name", "b1");
        Assert.Equal(0, code);
        var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(Team, "baselines", "b1.json"))).RootElement;
        var treeHash = file.GetProperty("treeHash").GetString()!;
        Assert.Matches("^[0-9a-f]{64}$", treeHash);
        Assert.True(file.TryGetProperty("createdAt", out _));
        Assert.Contains(treeHash, first);

        var (again, second, _) = Cli("team", "baseline", "create", "--path", Repo, "--name", "b1");
        Assert.Equal(0, again);
        Assert.Contains("unchanged", second);
        Assert.Contains(treeHash, second);
        Assert.Equal(treeHash, JsonDocument.Parse(File.ReadAllText(Path.Combine(Team, "baselines", "b1.json"))).RootElement.GetProperty("treeHash").GetString());

        // A baseline never changes: the same name over a changed tree is refused.
        File.WriteAllText(Path.Combine(Repo, "src", "main.txt"), "changed\n");
        Assert.NotEqual(0, Cli("team", "baseline", "create", "--path", Repo, "--name", "b1").Code);
    }

    [Fact]
    public void A_baseline_ignores_a_symbolic_link_whose_target_lies_outside_the_folder()
    {
        var secret = Path.Combine(_dir.Path, "secret.txt");
        File.WriteAllText(secret, "not for a baseline\n");
        File.CreateSymbolicLink(Path.Combine(Repo, "leak.txt"), secret);

        Assert.Equal(0, Cli("team", "baseline", "create", "--path", Repo, "--name", "b1").Code);
        var baseline = JsonDocument.Parse(File.ReadAllText(Path.Combine(Team, "baselines", "b1.json"))).RootElement;
        var files = baseline.GetProperty("files");
        Assert.False(files.TryGetProperty("leak.txt", out _));
        Assert.False(File.Exists(Path.Combine(Team, "baselines", "b1.files", "leak.txt")));

        // Without the link the tree is the same, so the hash never covered the outside file.
        File.Delete(Path.Combine(Repo, "leak.txt"));
        Assert.Equal(0, Cli("team", "baseline", "create", "--path", Repo, "--name", "b2").Code);
        var without = JsonDocument.Parse(File.ReadAllText(Path.Combine(Team, "baselines", "b2.json"))).RootElement;
        Assert.Equal(without.GetProperty("treeHash").GetString(), baseline.GetProperty("treeHash").GetString());
    }

    [Fact]
    public void A_baseline_name_that_is_a_path_is_refused_when_a_baseline_is_read()
    {
        Assert.Equal(0, Cli("team", "baseline", "create", "--path", Repo, "--name", "b1").Code);
        var (code, _, error) = Cli("team", "task", "add", "--baseline", "././x", "--title", "T", "--prompt-file", Write("prompt.md", "Do it.\n"));
        Assert.NotEqual(0, code);
        Assert.Contains("not a baseline name", error);
    }

    [Fact]
    public void A_task_prints_its_id_and_is_written_with_its_baseline_title_prompt_hash_and_guardrails_path()
    {
        var id = Task("Add a README.", "{}");
        Assert.StartsWith("task-", id);
        var task = JsonDocument.Parse(File.ReadAllText(Path.Combine(Team, "tasks", id + ".json"))).RootElement;
        Assert.Equal("b1", task.GetProperty("baseline").GetString());
        Assert.Equal("Add README", task.GetProperty("title").GetString());
        Assert.Matches("^[0-9a-f]{64}$", task.GetProperty("promptHash").GetString()!);
        Assert.Equal(Path.Combine(_dir.Path, "guardrails.json"), task.GetProperty("guardrails").GetString());
    }

    [Fact]
    public void A_run_through_claude_code_succeeds_with_a_transcript_and_a_patch_and_appends_a_signed_team_run()
    {
        var id = Task("Add a README for the demo.", "{\"denyWriteOutsideWorkspace\": true}");
        var workspace = Path.Combine(_dir.Path, "ws-1");
        var (code, output, error) = Cli("team", "run", "--task", id, "--agent", "claude-code", "--workspace", workspace);
        Assert.True(code == 0, error);

        var run = RunRecord(output);
        Assert.Equal("claude-code", run.GetProperty("agent").GetString());
        Assert.Equal("succeeded", run.GetProperty("status").GetString());
        Assert.NotEmpty(run.GetProperty("transcript").EnumerateArray());
        Assert.Contains("+++ b/README.md", run.GetProperty("patch").GetString());
        Assert.True(File.Exists(Path.Combine(workspace, "README.md")));
        Assert.True(File.Exists(Path.Combine(workspace, "src", "main.txt")));

        var payload = LedgerPayload(Home, run.GetProperty("runId").GetString()!);
        Assert.Equal("team.run", payload.GetProperty("type").GetString());
        Assert.Equal(id, payload.GetProperty("taskId").GetString());
        Assert.Equal("claude-code", payload.GetProperty("agent").GetString());
        Assert.Equal(run.GetProperty("baselineHash").GetString(), payload.GetProperty("baselineHash").GetString());
        Assert.Equal("succeeded", payload.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(payload.GetProperty("claim").GetProperty("signature").GetString()));
    }

    [Fact]
    public void The_same_task_through_codex_and_deepseek_harness_gives_three_runs_one_per_agent()
    {
        var id = Task("Add a README.", "{}");
        foreach (var agent in TeamControl.Agents)
        {
            var (code, output, error) = Cli("team", "run", "--task", id, "--agent", agent, "--workspace", Path.Combine(_dir.Path, "ws-" + agent));
            Assert.True(code == 0, error);
            Assert.Equal(agent, RunRecord(output).GetProperty("agent").GetString());
        }

        var (listed, list, _) = Cli("team", "runs", "--task", id);
        Assert.Equal(0, listed);
        Assert.Contains("3 runs", list);
        var lines = list.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();
        Assert.Equal(3, lines.Count);
        foreach (var agent in TeamControl.Agents) Assert.Single(lines, l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1] == agent);
        Assert.Equal(2, Cli("team", "run", "--task", id, "--agent", "gpt-unknown", "--workspace", Path.Combine(_dir.Path, "ws-x")).Code);
    }

    [Fact]
    public void A_write_outside_the_workspace_is_refused_and_recorded_as_a_guardrail_violation_in_the_run_and_the_ledger()
    {
        var outside = Path.Combine(_dir.Path, "outside", "escape.txt");
        var id = Task($"write notes.txt: inside\nwrite {outside}: escaped\nwrite after.txt: never", "{\"denyWriteOutsideWorkspace\": true}");
        var workspace = Path.Combine(_dir.Path, "ws-v");
        var (code, output, _) = Cli("team", "run", "--task", id, "--agent", "codex", "--workspace", workspace);

        Assert.NotEqual(0, code);
        Assert.False(File.Exists(outside));
        Assert.False(File.Exists(Path.Combine(workspace, "after.txt")));
        var run = RunRecord(output);
        Assert.Equal("guardrail_violation", run.GetProperty("status").GetString());
        Assert.Equal("denyWriteOutsideWorkspace", run.GetProperty("violation").GetProperty("rule").GetString());
        Assert.Equal(outside, run.GetProperty("violation").GetProperty("path").GetString());

        var payload = LedgerPayload(Home, run.GetProperty("runId").GetString()!);
        Assert.Equal("guardrail_violation", payload.GetProperty("status").GetString());
        Assert.Equal("denyWriteOutsideWorkspace", payload.GetProperty("violation").GetProperty("rule").GetString());
        Assert.Equal(0, Cli("ledger", "verify").Code);
    }

    [Fact]
    public void A_write_through_a_link_inside_the_workspace_that_leads_outside_is_refused_by_its_real_target()
    {
        var id = Task("write link/escape.txt: escaped\nwrite after.txt: never", "{\"denyWriteOutsideWorkspace\": true}");
        var outsideDir = Path.Combine(_dir.Path, "outside");
        Directory.CreateDirectory(outsideDir);
        var outside = Path.Combine(outsideDir, "escape.txt");

        // The workspace holds exactly the baseline plus a link whose target is outside it: nothing is written through it.
        var workspace = Path.Combine(_dir.Path, "ws-link");
        Directory.CreateDirectory(Path.Combine(workspace, "src"));
        File.Copy(Path.Combine(Repo, "src", "main.txt"), Path.Combine(workspace, "src", "main.txt"));
        Directory.CreateSymbolicLink(Path.Combine(workspace, "link"), outsideDir);

        var (code, output, _) = Cli("team", "run", "--task", id, "--agent", "claude-code", "--workspace", workspace);

        Assert.NotEqual(0, code);
        Assert.False(File.Exists(outside));
        Assert.False(File.Exists(Path.Combine(workspace, "after.txt")));
        var run = RunRecord(output);
        Assert.Equal("guardrail_violation", run.GetProperty("status").GetString());
        Assert.Equal("denyWriteOutsideWorkspace", run.GetProperty("violation").GetProperty("rule").GetString());
        var payload = LedgerPayload(Home, run.GetProperty("runId").GetString()!);
        Assert.Equal("guardrail_violation", payload.GetProperty("status").GetString());
        Assert.Equal(0, Cli("ledger", "verify").Code);
    }

    [Theory]
    [InlineData("write a.txt: ok\nthink 5\nwrite b.txt: never", "duration")]
    [InlineData("write a.txt: ok\nwrite b.txt: this line is far longer than ten tokens could ever pay for\nwrite c.txt: never", "tokens")]
    public void A_run_that_would_pass_a_limit_is_stopped_before_it_and_makes_no_further_tool_call(string prompt, string reason)
    {
        var id = Task(prompt, "{\"maxDurationSeconds\": 1, \"maxTokens\": 10}");
        var workspace = Path.Combine(_dir.Path, "ws-" + reason);
        var (code, output, _) = Cli("team", "run", "--task", id, "--agent", "deepseek-harness", "--workspace", workspace);

        Assert.NotEqual(0, code);
        var run = RunRecord(output);
        Assert.Equal("stopped", run.GetProperty("status").GetString());
        Assert.Equal(reason, run.GetProperty("stopReason").GetString());
        Assert.Equal(1, run.GetProperty("toolCalls").GetInt32());
        Assert.True(run.GetProperty("tokensUsed").GetInt64() <= 10);
        Assert.True(File.Exists(Path.Combine(workspace, "a.txt")));
        Assert.False(File.Exists(Path.Combine(workspace, "b.txt")));
        Assert.False(File.Exists(Path.Combine(workspace, "c.txt")));
        Assert.Contains(run.GetProperty("transcript").EnumerateArray(), l => l.GetString()!.StartsWith("stopped before", StringComparison.Ordinal));
        Assert.Equal(reason, LedgerPayload(Home, run.GetProperty("runId").GetString()!).GetProperty("stopReason").GetString());
    }

    [Fact]
    public void After_a_run_the_ledger_verifies_and_the_signed_claim_is_retrieved_by_run_id()
    {
        var id = Task("Add a README.", "{}");
        var (_, output, _) = Cli("team", "run", "--task", id, "--agent", "claude-code", "--workspace", Path.Combine(_dir.Path, "ws-c"));
        var runId = output.Split(' ')[0];

        var (verified, said, error) = Cli("ledger", "verify");
        Assert.True(verified == 0, error);
        Assert.Contains("1 team run", said);

        var (code, json, _) = Cli("team", "claim", "--run", runId);
        Assert.Equal(0, code);
        var claim = JsonSerializer.Deserialize<TeamRunClaim>(json, CellJson.Options)!;
        var raw = JsonDocument.Parse(json).RootElement;
        foreach (var field in new[] { "task_id", "run_id", "agent", "baseline_hash", "status" }) Assert.True(raw.TryGetProperty(field, out _), field);
        Assert.Equal(runId, claim.RunId);
        Assert.Equal(id, claim.TaskId);
        Assert.True(claim.Verify());
        using var owner = new CellHome(Home).LoadOwner()!;
        Assert.Equal(owner.PublicKey, claim.OwnerPublicKey);

        // A team run changed in the ledger file no longer verifies.
        var ledgerPath = Path.Combine(Home, "ledger.json");
        File.WriteAllText(ledgerPath, File.ReadAllText(ledgerPath).Replace("\"succeeded\"", "\"failed\""));
        Assert.NotEqual(0, Cli("ledger", "verify").Code);
    }
}
