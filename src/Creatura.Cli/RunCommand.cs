using System.Globalization;
using Creatura.Bench;
using Creatura.Seats;
using Creatura.Worlds;

namespace Creatura.Cli;

/// <summary>
/// <c>creatura run</c>: one design on one world with no code (docs/design-onboarding.md), from the catalogs the
/// runners use: <see cref="AgentCatalog"/>, <see cref="WorldCatalog"/> and the seats of <see cref="SeatResolver"/>. The
/// default seat is the planner, so nothing leaves the machine unless <c>--seat model:&lt;name&gt;</c> asks for it. The
/// output is the same on every run with the planner. A run may be limited with <c>--max-usd</c> and
/// <c>--max-tokens</c>, and an owner may stop it through <c>--stop-dir</c>. A design runs under an agent charter with
/// <c>--charter</c>: only the charter's granted tools are offered and admitted (docs/AGENT-DEFINITION.md). Exit codes: 0 ran (whether or not the goal
/// was reached), 2 a usage error, 3 stopped by a limit or an owner stop.
/// </summary>
public static class RunCommand
{
    public const string Usage = """
        usage: creatura run --design <name> --world <name> [options]
               creatura run --list

          --design <name>              a design or a control from the catalog (creatura run --list)
          --world <name>               a world from the catalog
          --barriers none|all|<ids>    which of the world's barriers are on: switch ids joined with +, e.g. patchlies;
                                       default: the ones the world turns on by default
          --seat bfs|scripted:<path>|model:<name>
                                       who chooses the actions (default bfs, the built-in planner; a model costs money)
          --ticks <n>                  at most n ticks (default 40)
          --seed <n>                   for an agent that draws on a random source (default 1)
          --max-usd <n>                stop the run before a call that would take it over n USD
          --max-tokens <n>             stop the run before a call that would take it over n tokens
          --stop-dir <dir>             watch <dir>/stop.json; an owner stop written during the run ends it
          --charter <path>             run the design under the agent charter in this JSON file: ungranted tools
                                       are not offered and are refused
          --trace                      every row of the trace, not only the first 12 actions

        A run stopped by a limit or an owner stop exits with code 3.
        """;

    public const string StopUsage = """
        usage: creatura stop <dir|stop.json> [options]

          --reason <text>   why the run stops (default: stopped by owner)
          --owner <name>    who stopped it (default: owner)
          --clear           remove the stop marker instead of writing one
        """;

    private const int ShownRows = 12;

    public static async Task<int> Run(string[] args, TextWriter output, TextWriter error, SeatResolver? seats = null, ModelClient? modelClient = null)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            output.WriteLine(Usage);
            return 0;
        }
        if (args.Contains("--list"))
        {
            List(output, (seats ?? new SeatResolver()).Catalog);
            return 0;
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--trace") { options["--trace"] = ""; continue; }
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length) return Fail(error, $"unexpected argument: {args[i]}");
            options[args[i]] = args[++i];
        }
        var unknown = options.Keys.Except(["--design", "--world", "--barriers", "--seat", "--ticks", "--seed", "--trace", "--max-usd", "--max-tokens", "--stop-dir", "--charter"]).ToList();
        if (unknown.Count > 0) return Fail(error, $"unknown option: {string.Join(", ", unknown)}");
        if (!options.TryGetValue("--design", out var design)) return Fail(error, $"--design is needed; known: {string.Join(", ", AgentCatalog.Names)}");
        if (!options.TryGetValue("--world", out var worldId)) return Fail(error, $"--world is needed; known: {string.Join(", ", WorldCatalog.Names)}");
        if (AgentCatalog.TryFind(design) is null) return Fail(error, $"unknown design '{design}'; known: {string.Join(", ", AgentCatalog.Names)}");
        if (WorldCatalog.TryFind(worldId) is not { } manifest) return Fail(error, $"unknown world '{worldId}'; known: {string.Join(", ", WorldCatalog.Names)}");

        BarrierSet barriers;
        if (options.TryGetValue("--barriers", out var set))
        {
            var ids = manifest.Barriers.Select(b => b.Id).ToList();
            var wrong = set is "none" or "all" ? [] : set.Split('+').Where(id => !ids.Contains(id)).ToList();
            if (wrong.Count > 0) return Fail(error, $"{worldId} has no barrier {string.Join(", ", wrong)}; its barriers: {string.Join(", ", ids)}, or none, or all");
            barriers = BarrierSet.Parse(manifest, set);
        }
        else barriers = BarrierSet.Defaults(manifest);

        if (!Number(options, "--ticks", 40, out var ticks) || ticks < 1) return Fail(error, "--ticks takes a whole number of at least 1");
        if (!Number(options, "--seed", 1, out var seed)) return Fail(error, "--seed takes a whole number");

        decimal? maxUsd = null;
        if (options.TryGetValue("--max-usd", out var usdText))
        {
            if (!decimal.TryParse(usdText, NumberStyles.Number, CultureInfo.InvariantCulture, out var usd) || usd < 0m)
                return Fail(error, "--max-usd takes a non-negative amount in USD, e.g. 1.00");
            maxUsd = usd;
        }

        long? maxTokens = null;
        if (options.TryGetValue("--max-tokens", out var tokensText))
        {
            if (!long.TryParse(tokensText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tokens) || tokens < 0)
                return Fail(error, "--max-tokens takes a whole number of at least 0");
            maxTokens = tokens;
        }

        AgentCharter? charter = null;
        if (options.TryGetValue("--charter", out var charterPath))
        {
            if (AgentCatalog.Find(design).Build is null) return Fail(error, $"'{design}' is a plain agent: it cannot run under a charter");
            try
            {
                charter = AgentCharter.Parse(File.ReadAllText(charterPath));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return Fail(error, $"cannot read charter {charterPath}: {e.Message}");
            }
            catch (AgentCharterException e)
            {
                return Fail(error, $"bad charter {charterPath}: {e.Message}");
            }
        }

        var limit = maxUsd is null && maxTokens is null ? null : new RunLimit(maxUsd, maxTokens);
        var stopDir = options.GetValueOrDefault("--stop-dir");
        var client = modelClient ?? new ModelClient();
        client.Limit = limit;
        client.StopPath = stopDir;

        var seat = options.GetValueOrDefault("--seat") ?? "bfs";
        IPolicy policy;
        try
        {
            var resolver = seats ?? new SeatResolver(client);
            var spec = new SeatSpec(seat);
            if (SeatResolver.KindOf(spec) == SeatKind.Model
                && resolver.Catalog.TryFind(SeatResolver.ModelName(spec)) is { } endpoint && SeatFactory.MissingKey(endpoint) is { } missing)
            {
                return Fail(error, $"{endpoint.Name} needs a key in {missing}: set it and retry, or leave out --seat to use the planner");
            }
            policy = resolver.Resolve(spec);
        }
        catch (ArgumentException e)
        {
            return Fail(error, e.Message);
        }

        var on = manifest.Barriers.Where(b => barriers.On(b.Id)).Select(b => b.Id).ToList();
        output.WriteLine($"{design} on {worldId} ({manifest.Task.Name}); barriers: {(on.Count == 0 ? "none" : string.Join(", ", on))}; seat: {policy.Name}; up to {ticks} ticks");
        if (SeatResolver.KindOf(new SeatSpec(seat)) == SeatKind.Model) output.WriteLine("the seat is a model: each tick is a call to it, at its price");
        if (charter is not null) output.WriteLine(charter.Note);

        // A limit or a stop directory is enforced as the loop runs: the client refuses before a call, and the extension
        // reports the halt to the loop so the run ends with a control/halt row instead of another action.
        RunHaltExtension? halt = null;
        IAgentExtension[] extensions = [];
        if (limit is not null || stopDir is not null)
        {
            halt = new RunHaltExtension(client, limit, client.Meter, stopDir);
            extensions = [halt];
        }

        var agent = AgentCatalog.Make(design, new AgentBuild(policy, manifest.Task, extensions.Length == 0 ? AgentOptions.None : AgentOptions.With(extensions), seed, Charter: charter));
        AgentRun run;
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // Creatura's own texts are written in TraceText.Culture; a design or world of someone else's may format in
            // the current culture, so the run happens in the same one and reads the same on every machine.
            CultureInfo.CurrentCulture = TraceText.Culture;
            run = await agent.RunAsync(manifest.NewWorld(barriers), ticks);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        output.WriteLine();
        output.WriteLine($"  {"tick",-5}{"level",-10}{"stress",-8}{"free",-7}{"action",-22}{"kind",-11}detail");
        var rows = options.ContainsKey("--trace") ? run.Trace : run.Trace.Where(r => r.Kind != TraceKind.Idle).Take(ShownRows).ToList();
        foreach (var row in rows)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {row.Tick,-5}{row.Level,-10}{row.Stress,-8:F2}{row.Freedom,-7:F2}{row.Action,-22}{row.Kind,-11}{row.Detail}"));
        }
        var hidden = run.Trace.Count(r => r.Kind != TraceKind.Idle) - rows.Count(r => r.Kind != TraceKind.Idle);
        if (hidden > 0) output.WriteLine($"  ... {hidden} more (--trace shows every row)");

        output.WriteLine();
        output.WriteLine($"{run.Agent}: goal {(run.GoalReached ? "reached" : "not reached")} in {run.Ticks} tick{(run.Ticks == 1 ? "" : "s")}; " +
            $"{run.Blocks} blocked, {run.Escalations} escalation{(run.Escalations == 1 ? "" : "s")}");
        foreach (var note in run.Notes) output.WriteLine($"  · {note}");

        var halted = run.Trace.Any(r => r.Level == "control" && r.Action == TraceText.Halt);
        if (limit is not null)
        {
            output.WriteLine();
            output.WriteLine($"limits: {DescribeLimit(limit)}");
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"spent: {client.Meter.Usd:0.######} USD, {client.Meter.Tokens} tokens"));
        }

        if (halted) output.WriteLine($"halted: {halt?.Reason ?? "run stopped by a limit or an owner stop"}");
        return halted ? 3 : 0;
    }

    /// <summary>The limits line: only the ceilings that were set, in the units they were written in.</summary>
    private static string DescribeLimit(RunLimit limit)
    {
        var parts = new List<string>();
        if (limit.MaxUsd is { } usd) parts.Add(string.Create(CultureInfo.InvariantCulture, $"max usd {usd:0.######}"));
        if (limit.MaxTokens is { } tokens) parts.Add($"max tokens {tokens}");
        return string.Join(", ", parts);
    }

    /// <summary><c>creatura stop</c>: write or remove an owner's stop marker (<c>stop.json</c>) for a run directory.</summary>
    public static int Stop(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            output.WriteLine(StopUsage);
            return 0;
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        string? target = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--clear") { options["--clear"] = ""; continue; }
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length) return StopFail(error, $"option {args[i]} needs a value");
                options[args[i]] = args[++i];
                continue;
            }

            if (target is not null) return StopFail(error, $"unexpected argument: {args[i]}");
            target = args[i];
        }

        var unknown = options.Keys.Except(["--clear", "--reason", "--owner"]).ToList();
        if (unknown.Count > 0) return StopFail(error, $"unknown option: {string.Join(", ", unknown)}");
        if (target is null) return StopFail(error, "a directory (or stop.json path) is needed");

        var path = OwnerStop.PathFor(target);
        if (options.ContainsKey("--clear"))
        {
            if (File.Exists(path)) File.Delete(path);
            output.WriteLine($"stop cleared: {path}");
            return 0;
        }

        var reason = options.GetValueOrDefault("--reason") ?? "stopped by owner";
        var owner = options.GetValueOrDefault("--owner") ?? "owner";
        OwnerStop.Write(target, reason, owner, DateTimeOffset.UtcNow);
        output.WriteLine($"stop written: {path}");
        return 0;
    }

    private static int StopFail(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.WriteLine("creatura stop --help for the options");
        return 2;
    }

    private static void List(TextWriter output, ModelCatalog models)
    {
        output.WriteLine("designs:   " + string.Join(", ", AgentCatalog.All.Where(a => a.Role == AgentRole.Design).Select(a => a.Name)));
        output.WriteLine("controls:  " + string.Join(", ", AgentCatalog.All.Where(a => a.Role == AgentRole.Control).Select(a => a.Name)));
        output.WriteLine();
        output.WriteLine("worlds, with their barriers (* on by default):");
        foreach (var world in WorldCatalog.All)
        {
            var barriers = world.Barriers.Select(b => $"{b.Id}{(b.DefaultOn ? "*" : "")} ({b.Role.ToString().ToLowerInvariant()})");
            output.WriteLine($"  {world.Id,-14}{world.Task.Name}");
            if (world.Barriers.Count > 0) output.WriteLine($"  {"",-14}{string.Join(", ", barriers)}");
        }
        output.WriteLine();
        output.WriteLine($"seats: bfs (the planner, the default), scripted:<file>, or a model from {models.Source}:");
        foreach (var model in models.Endpoints)
        {
            var key = model.KeyEnv is null ? "no key needed" : $"key in {model.KeyEnv}";
            output.WriteLine($"  model:{model.Name,-24}{key}{(model.Vision ? "; sees images" : "")}");
        }
    }

    private static bool Number(Dictionary<string, string> options, string name, int fallback, out int value)
    {
        value = fallback;
        return !options.TryGetValue(name, out var text) || int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static int Fail(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.WriteLine("creatura run --help for the options");
        return 2;
    }
}
