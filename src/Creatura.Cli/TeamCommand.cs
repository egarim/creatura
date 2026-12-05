using System.Text.Json;

namespace Creatura.Cells;

/// <summary>
/// <c>creatura team</c> (docs/design-team.md): baselines, tasks and runs over the three agents under guardrails, each run
/// appended to the home's ledger as an owner-signed <c>team.run</c> entry; and <c>creatura ledger verify</c>. Exit 0 on
/// success, 1 when a run does not succeed or the ledger does not verify, 2 for a usage error.
/// </summary>
public static class TeamCommand
{
    public const string Usage = """
        usage: creatura team <command> [options]

          baseline create --path <dir> --name <name>     an immutable baseline: the tree hash of <dir> and a snapshot of it
          task add --baseline <name> --title <t> --prompt-file <f> [--guardrails <json>]
                                                         a coding task on a baseline; prints its id
          run --task <id> --agent <agent> --workspace <dir>
                                                         a run through claude-code, codex or deepseek-harness (stub harnesses:
                                                         no model is called), its record, and its signed ledger entry
          runs --task <id>                               the run records of a task
          claim --run <id>                               the owner-signed claim of a run, from the ledger, as JSON

          --root <dir>                 the project whose team directory holds baselines, tasks and runs (default: here)
          --home <dir>                 where the owner key and the ledger live (default ~/.creatura, or $CREATURA_HOME)
          --store json|sqlite          where the ledger lives (default json)

        usage: creatura ledger verify [--home <dir>] [--store json|sqlite]
                                       every entry's signature and the team run chain; exit 0 when they hold
        """;

    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(10);

    /// <summary>Runs one command. <paramref name="source"/> replaces this machine's vessel source (tests).</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error, IVesselSource? source = null)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            output.WriteLine(Usage);
            return 0;
        }

        var verb = string.Join(' ', args.Take(args.Length > 1 && args[0] == "team" && args[1] is "baseline" or "task" ? 3 : 2));
        Dictionary<string, string> options;
        Func<CellHome, ILedgerStore>? store;
        try
        {
            options = Options(args[verb.Split(' ').Length..]);
            store = LedgerStores.Factory(options.GetValueOrDefault("--store"));
        }
        catch (ArgumentException e)
        {
            error.WriteLine(e.Message);
            return 2;
        }

        var home = new CellHome(options.GetValueOrDefault("--home") ?? Environment.GetEnvironmentVariable("CREATURA_HOME"), store);
        var team = new TeamControl(options.GetValueOrDefault("--root") ?? Directory.GetCurrentDirectory());
        try
        {
            return verb switch
            {
                "team baseline create" => Baseline(team, options, output),
                "team task add" => Task(team, options, output),
                "team run" => RunTask(team, home, options, output, error, source),
                "team runs" => Runs(team, options, output),
                "team claim" => Claim(home, options, output, error, source),
                "ledger verify" => Verify(home, output, error, source),
                _ => Fail(error, $"unknown command: {verb}"),
            };
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or FormatException or ArgumentException
                                      or UnauthorizedAccessException or JsonException or System.Security.Cryptography.CryptographicException)
        {
            error.WriteLine($"creatura {verb}: {e.Message}");
            return e is ArgumentException ? 2 : 1;
        }
    }

    private static int Baseline(TeamControl team, Dictionary<string, string> o, TextWriter output)
    {
        var baseline = team.CreateBaseline(Required(o, "--path"), Required(o, "--name"), out var unchanged);
        output.WriteLine($"{(unchanged ? "unchanged" : "created")} baseline {baseline.Name} treeHash {baseline.TreeHash} ({baseline.Files.Count} files)");
        return 0;
    }

    private static int Task(TeamControl team, Dictionary<string, string> o, TextWriter output)
    {
        var task = team.AddTask(Required(o, "--baseline"), Required(o, "--title"), Required(o, "--prompt-file"), o.GetValueOrDefault("--guardrails"));
        output.WriteLine(task.Id);
        return 0;
    }

    private static int RunTask(TeamControl team, CellHome home, Dictionary<string, string> o, TextWriter output, TextWriter error, IVesselSource? source)
    {
        var task = team.LoadTask(Required(o, "--task"));
        var agent = Required(o, "--agent");
        if (!TeamControl.Agents.Contains(agent)) throw new ArgumentException($"--agent is {string.Join(", ", TeamControl.Agents)}, not {agent}");
        var workspace = Required(o, "--workspace");

        using var locked = LedgerLock.Acquire(home.Root, LockWait);
        using var cell = home.Init(source, Here);
        using var owner = home.LoadOwner()!;
        var (ledger, _) = Open(home, cell, error);
        var outcome = team.Run(task, new StubTeamHarness(agent), workspace, home, cell, owner, ledger);
        var run = outcome.Record;
        output.WriteLine($"{run.RunId} {run.Agent} {run.Status}{(run.StopReason is { } reason ? $" ({reason})" : "")}{(run.Violation is { } v ? $" ({v.Rule}: {v.Path})" : "")}");
        output.WriteLine($"record  {Path.Combine(team.Dir, "runs", run.RunId, "run.json")}");
        output.WriteLine($"ledger  {outcome.Entry.Id} team.run, owner {owner.Fingerprint}");
        return outcome.ExitCode;
    }

    private static int Runs(TeamControl team, Dictionary<string, string> o, TextWriter output)
    {
        var task = team.LoadTask(Required(o, "--task"));
        var runs = team.RunsOf(task.Id);
        output.WriteLine($"{runs.Count} run{(runs.Count == 1 ? "" : "s")} of {task.Id} \"{task.Title}\"");
        foreach (var run in runs)
            output.WriteLine($"{run.RunId}  {run.Agent,-16}  {run.Status}{(run.StopReason is { } reason ? $" ({reason})" : "")}  {CellJson.Stamp(run.FinishedAt)}");
        return 0;
    }

    private static int Claim(CellHome home, Dictionary<string, string> o, TextWriter output, TextWriter error, IVesselSource? source)
    {
        var runId = Required(o, "--run");
        if (!home.IsInitialized) throw new InvalidOperationException($"no ledger under {home.Root}");
        using var cell = home.OpenCell(source, Here);
        var (ledger, _) = Open(home, cell, error);
        var entry = ledger.TeamRunOf(runId) ?? throw new InvalidOperationException($"no team run {runId} in the ledger");
        var claim = entry.Body<TeamRunPayload>().Claim;
        if (!claim.Verify()) throw new InvalidOperationException($"the claim of {runId} does not verify");
        output.WriteLine(JsonSerializer.Serialize(claim, new JsonSerializerOptions(CellJson.Options) { WriteIndented = true }));
        return 0;
    }

    private static int Verify(CellHome home, TextWriter output, TextWriter error, IVesselSource? source)
    {
        if (!home.IsInitialized)
        {
            error.WriteLine($"no ledger under {home.Root}");
            return 1;
        }

        using var cell = home.OpenCell(source, Here);
        var (ledger, loaded) = Open(home, cell, error);
        var problems = loaded.Rejected.Select(r => r.ToString()).ToList();
        if (ledger.VerifyTeamChain() is { } broken) problems.Add(broken);
        problems.AddRange(ledger.TeamRuns().Where(e => !e.Body<TeamRunPayload>().Claim.Verify()).Select(e => $"{e.Id}: a team run whose claim does not verify"));
        foreach (var problem in problems) error.WriteLine(problem);
        if (problems.Count > 0) return 1;
        output.WriteLine($"verified {ledger.Count} entr{(ledger.Count == 1 ? "y" : "ies")}, {ledger.TeamRuns().Count} team run{(ledger.TeamRuns().Count == 1 ? "" : "s")}, digest {ledger.Digest()[..16]}");
        return 0;
    }

    private static Position Here => new(PositionKind.InProcess) { Channel = "creatura team" };

    /// <summary>The ledger, trusting the home's owner and the owner who endorsed this cell.</summary>
    private static (WorkLedger Ledger, MergeResult Loaded) Open(CellHome home, LocalCell cell, TextWriter error)
    {
        using var owner = home.LoadOwner();
        var ledger = new WorkLedger(new[] { owner?.PublicKey, cell.Identity.Endorsement?.OwnerPublicKey }.OfType<string>().Distinct());
        home.ApplyRevocations(ledger);
        var loaded = LedgerStores.LoadInto(home, home.Ledger, ledger);
        if (loaded.Rejected.Count > 0) error.WriteLine($"{loaded.Rejected.Count} entr{(loaded.Rejected.Count == 1 ? "y" : "ies")} in the ledger did not verify");
        return (ledger, loaded);
    }

    private static Dictionary<string, string> Options(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"unexpected {args[i]}\n\n{Usage}");
            if (i + 1 >= args.Length) throw new ArgumentException($"{args[i]} takes a value");
            options[args[i]] = args[++i];
        }

        return options;
    }

    private static string Required(Dictionary<string, string> o, string name) =>
        o.GetValueOrDefault(name) ?? throw new ArgumentException($"{name} is required\n\n{Usage}");

    private static int Fail(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.WriteLine(Usage);
        return 2;
    }
}
