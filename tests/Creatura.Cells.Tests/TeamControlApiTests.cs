namespace Creatura.Cells.Tests;

/// <summary>
/// The five acceptance criteria of T-CRE-01 through the named API: <see cref="BaselineStore"/>,
/// <see cref="TeamRun"/>, <see cref="LedgerHash"/> and the Vivarium ledger feed. No model is called.
/// </summary>
public sealed class TeamControlApiTests : IDisposable
{
    private readonly TempHome _dir = new();

    public void Dispose() => _dir.Dispose();

    private string PathOf(params string[] parts) => Path.Combine([_dir.Path, .. parts]);

    [Fact]
    public void CreateFromDirectory_rejects_a_symlink_that_escapes_the_workspace_and_writes_no_entry()
    {
        var workspace = PathOf("workspace");
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "keep.txt"), "kept\n");
        Directory.CreateSymbolicLink(Path.Combine(workspace, "escape"), "/etc");

        var store = new BaselineStore(_dir.Path);
        var result = store.CreateFromDirectory(workspace, "b1");

        Assert.Equal(BaselineRejectReason.LinkTargetOutsideWorkspace, result.Reason);
        Assert.False(result.Accepted);
        Assert.Null(result.Baseline);
        Assert.False(store.Contains("b1"));
        Assert.False(File.Exists(PathOf(TeamControl.DirName, "baselines", "b1.json")));
    }

    [Fact]
    public void Open_refuses_a_name_that_is_a_path_without_opening_any_baseline()
    {
        var store = new BaselineStore(_dir.Path);
        Assert.Equal(BaselineRejectReason.None, store.CreateFromDirectory(Repo(), "x").Reason);
        Assert.True(store.Contains("x"));

        var result = store.Open("././x");

        Assert.Equal(BaselineRejectReason.InvalidName, result.Reason);
        Assert.False(result.Accepted);
        Assert.Null(result.Baseline);
    }

    [Fact]
    public void A_team_run_over_claude_codex_and_deepseek_appends_one_signed_chained_record_per_task()
    {
        var context = Context("raw-api", "api");
        using var _ = context;

        var result = context.Run([
            new(context.Task, "claude", PathOf("ws-claude")),
            new(context.Task, "codex", PathOf("ws-codex")),
            new(context.Task, "deepseek", PathOf("ws-deepseek")),
        ]);

        Assert.Equal(3, result.Records.Count);
        Assert.Equal(3, context.Ledger.TeamRuns().Count);
        foreach (var record in result.Records)
        {
            Assert.True(record.Signed);
            Assert.Equal("Succeeded", record.Status);
            Assert.Equal(record.RunId, record.Claim.RunId);
        }

        var entries = context.Ledger.Entries.Where(e => e.Kind == EntryKind.TeamRun).ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            var previous = i == 0 ? null : entries[i - 1];
            Assert.Equal(LedgerHash.Compute(previous, entries[i]), result.Records[i].LedgerHash);
        }

        // The ledger's last chain hash is the previous entry's and the new entry's.
        Assert.Equal(LedgerHash.Compute(entries[^2], entries[^1]), result.LastHash);
    }

    [Fact]
    public void A_write_through_a_link_that_leads_outside_fails_the_run_with_the_real_target_and_writes_nothing()
    {
        var context = Context("raw-link", "link");
        using var _ = context;
        var guardrails = PathOf("guardrails.json");
        File.WriteAllText(guardrails, "{\"denyWriteOutsideWorkspace\": true}");
        File.WriteAllText(context.Prompt, "write link/escape.txt: escaped\nwrite after.txt: never\n");
        var task = context.Control.AddTask("b1", "Escape", context.Prompt, guardrails);

        var outside = PathOf("outside");
        Directory.CreateDirectory(outside);
        var workspace = PathOf("ws");
        Directory.CreateDirectory(workspace);
        Directory.CreateSymbolicLink(Path.Combine(workspace, "link"), outside);

        var result = context.Run([new(task, "claude", workspace)]);

        var record = Assert.Single(result.Records);
        Assert.Equal("Failed", record.Status);
        Assert.NotNull(record.Violation);
        Assert.Equal("denyWriteOutsideWorkspace", record.Violation!.Rule);
        Assert.Equal(Path.GetFullPath(Path.Combine(outside, "escape.txt")), record.Violation.Path);
        Assert.False(File.Exists(Path.Combine(outside, "escape.txt")));
        Assert.False(File.Exists(Path.Combine(workspace, "after.txt")));
        Assert.True(record.Claim.Verify());
    }

    [Fact]
    public void The_vivarium_feed_stores_signed_records_that_verify_with_the_hub_owner_trust()
    {
        var context = Context("raw-feed", "feed");
        using var _ = context;

        var records = context.Run([
            new(context.Task, "claude", PathOf("ws-c")),
            new(context.Task, "codex", PathOf("ws-x")),
            new(context.Task, "deepseek", PathOf("ws-d")),
        ]).Records;

        var folder = new RunRecordFolder(PathOf("ledger-folder"));
        var trust = new OwnerTrust(context.Owner.PublicKey);
        var fed = new VivariumLedgerFeed(folder, trust).Feed(records);

        Assert.Empty(fed.Rejected);
        Assert.Equal(3, fed.Accepted.Count);
        var stored = folder.Load();
        Assert.Equal(3, stored.Count);
        foreach (var record in stored)
        {
            Assert.True(record.Signed);
            Assert.True(trust.Verify(record.Claim));
            Assert.Contains(record.Claim.OwnerPublicKey, trust.Keys);
        }

        using var stranger = OwnerKey.Generate();
        Assert.Empty(new VivariumLedgerFeed(folder, new OwnerTrust(stranger.PublicKey)).Feed(records).Accepted);
    }

    private string Repo()
    {
        var repo = PathOf("repo");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        File.WriteAllText(Path.Combine(repo, "src", "main.txt"), "hello\n");
        return repo;
    }

    private ContextFixture Context(string vessel, string channel)
    {
        var home = new CellHome(PathOf("home"));
        var owner = home.EnsureOwner(out _);
        var cell = home.Endorse(home.OpenCell(new FakeVessel(vessel), Position.InProcess(channel), "team"));
        var ledger = new WorkLedger(owner.PublicKey);
        var control = new TeamControl(_dir.Path);
        var repo = Repo();
        control.CreateBaseline(repo, "b1", out _);
        var prompt = PathOf("prompt-" + channel + ".md");
        File.WriteAllText(prompt, "Add a README.\n");
        var task = control.AddTask("b1", "Add a README", prompt, null);
        return new ContextFixture(new TeamRun(control, home, cell, owner, ledger), owner, cell, ledger, control, task, prompt);
    }

    private sealed class ContextFixture(TeamRun run, OwnerKey owner, LocalCell cell, WorkLedger ledger, TeamControl control, TeamTask task, string prompt)
        : IDisposable
    {
        public OwnerKey Owner { get; } = owner;

        public LocalCell Cell { get; } = cell;

        public WorkLedger Ledger { get; } = ledger;

        public TeamControl Control { get; } = control;

        public TeamTask Task { get; } = task;

        public string Prompt { get; } = prompt;

        public TeamRunResult Run(IEnumerable<TeamRunRequest> requests) => run.Run(requests);

        public void Dispose()
        {
            Cell.Dispose();
            Owner.Dispose();
        }
    }
}
