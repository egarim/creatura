using Creatura.Operator;
using Terminal.Gui.App;

// creatura-console: where a person watches the creatures work (docs/design-console.md). Slices U1 and U2: the Run view;
// U3: the Fleet.
//
//   creatura-console run <replay.jsonl | recording folder | two-creatures record> [--follow] [--cell <name>] [--print]
//   creatura-console --watch <replay.jsonl>          the same as run --follow
//   creatura-console convert <two-creatures record> [--out <dir>]
//   creatura-console fleet [--home <dir>] [--store json|sqlite] [--as <creatura>] [--creatura <command>] [--print]
//   creatura-console context [the fleet's options]
//   creatura-console web [--runs <dir>]... [--port <n>] [--no-open] [--hub <url>] [the fleet's options]
//
// --print writes the view as text and leaves (also when the output is not a terminal). Only convert writes, and only
// the replays it is asked for; and an offer from the Fleet, which is `creatura cell offer`'s own entry.
return ConsoleProgram.Run(args, Console.Out, Console.Error, Console.IsOutputRedirected);

namespace Creatura.Operator
{
    public static class ConsoleProgram
    {
        public const string Usage = """
            creatura-console: watch the creatures work (docs/design-console.md)

              creatura-console run <replay.jsonl | folder> [--follow] [--cell <name>] [--print]
                  one run, tick by tick: what each cell saw, was offered, decided, did and was told, and the
                  verdict; blocked rows, refused actions and flags (a lie told or caught, a false claim) marked.
                  A folder is a web world's recording (its replay.jsonl) or a two-creatures record, which opens
                  as both creatures by their clocks, then each one (p switches). --follow keeps reading as the
                  run writes the file; --print writes the view as text and leaves.
              creatura-console --watch <replay.jsonl>
                  the same as run --follow.
              creatura-console convert <two-creatures record> [--out <dir>]
                  writes agent-a.replay.jsonl and agent-b.replay.jsonl (into the record unless --out says).
              creatura-console fleet [--home <dir>] [--store json|sqlite] [--as <creatura>] [--creatura <command>] [--print]
                  who is working on what, now: one row per cell of this home's ledger, read through the creatura
                  command (creatura cell fleet --json; --creatura names it when it is not on the PATH), blocked and
                  stressed cells red, quiet ones dimmed. Enter shows a cell's activity, o offers it a goal (written
                  by creatura cell offer), r reads again. --as reads as that creatura of the home (the one its
                  hooks run as, e.g. claude-code); when the home has one endorsed creatura, that one.
              creatura-console context [--home <dir>] [--store json|sqlite] [--as <creatura>] [--creatura <command>] [--print]
                  the Context: every claim and hand-off of this home's ledger, oldest first, with its time, its
                  event and the owner whose key endorsed its cell, a teammate's (creatura cell trust) included;
                  read through creatura cell context --json. r reads again.
              creatura-console web [--runs <dir>]... [--port <n>] [--no-open] [--hub <url>] [--home <dir>] [--as <creatura>] [--creatura <command>]
                  the same in a browser, on 127.0.0.1 only (default port 7358), opened unless --no-open: the Fleet
                  and every run under the --runs folders (replays, web recordings, two-creatures records) as
                  conversations, live. On the owner's vessel a cell's page offers it a goal, with a file attached
                  through the hub (--hub; by default the one this home last synced with). Ctrl+C stops it.

            Keys: c next cell, p next view of a pair, f stop or resume following, q quit.
            """;

        public static int Run(string[] args, TextWriter output, TextWriter error, bool redirected)
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                output.WriteLine(Usage);
                return args.Length == 0 ? 2 : 0;
            }

            if (args[0] == "convert") return Convert(args[1..], output, error);
            if (args[0] == "fleet") return Fleet(args[1..], output, error, redirected, null);
            if (args[0] == "context") return Context(args[1..], output, error, redirected, null);
            if (args[0] == "web") return Web(args[1..], output, error, null).GetAwaiter().GetResult();

            string? path = null;
            var follow = false;
            var print = redirected;
            string? cell = null;
            var rest = args[0] == "run" ? args[1..] : args;
            for (var i = 0; i < rest.Length; i++)
            {
                switch (rest[i])
                {
                    case "--watch" when i + 1 < rest.Length:
                        path = rest[++i];
                        follow = true;
                        break;
                    case "--follow":
                        follow = true;
                        break;
                    case "--print":
                        print = true;
                        break;
                    case "--cell" when i + 1 < rest.Length:
                        cell = rest[++i];
                        break;
                    case var a when !a.StartsWith("--", StringComparison.Ordinal) && path is null:
                        path = a;
                        break;
                    default:
                        error.WriteLine($"unknown argument '{rest[i]}'");
                        error.WriteLine(Usage);
                        return 2;
                }
            }

            if (path is null)
            {
                error.WriteLine("name a replay file (creatura.replay/1, as the convoy's --replay writes it) or a folder");
                return 2;
            }

            // A two-creatures record: its runs, read from the record as it is.
            if (PairRecord.IsRecord(path))
            {
                var views = PairRecord.Read(path);
                if (cell is not null && !views[0].Model.Cells.Contains(cell))
                {
                    error.WriteLine($"no cell '{cell}' in this record; its cells: {string.Join(", ", views[0].Model.Cells)}");
                    return 2;
                }

                if (print)
                {
                    output.Write(RunText.Render(views[0].Model, cell));
                    return 0;
                }

                using var pairApp = Application.Create().Init();
                using var pairScreen = new RunScreen(pairApp, views, null, cell);
                pairApp.Run(pairScreen);
                return 0;
            }

            // A web world's recording folder: its replay.
            if (Directory.Exists(path))
            {
                var inside = Path.Combine(path, "replay.jsonl");
                if (!File.Exists(inside))
                {
                    error.WriteLine($"{path} is neither a two-creatures record (summary.json and agent transcripts) nor a recording (replay.jsonl)");
                    return 3;
                }

                path = inside;
            }

            if (!follow && !File.Exists(path))
            {
                error.WriteLine($"no replay at {path}");
                return 3;
            }

            var model = new RunModel();
            var follower = new ReplayFollower(path, model);
            follower.Poll();
            if (cell is not null && !follower.Model.Cells.Contains(cell) && follower.Model.Lines > 0)
            {
                error.WriteLine($"no cell '{cell}' in this run; its cells: {string.Join(", ", follower.Model.Cells)}");
                return 2;
            }

            if (print)
            {
                output.Write(RunText.Render(follower.Model, cell));
                return 0;
            }

            using var app = Application.Create().Init();
            using var screen = new RunScreen(app, follower.Model, follow ? follower : null, cell);
            app.Run(screen);
            return 0;
        }

        /// <summary>The Fleet: read through <paramref name="cli"/> (the creatura command as a process when null).</summary>
        public static int Fleet(string[] args, TextWriter output, TextWriter error, bool redirected, ICellCommand? cli)
        {
            var home = new List<string>();
            string? command = null;
            string? creatura = null;
            var print = redirected;
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--home" or "--store" when i + 1 < args.Length:
                        home.Add(args[i]);
                        home.Add(args[++i]);
                        break;
                    case "--creatura" when i + 1 < args.Length:
                        command = args[++i];
                        break;
                    case "--as" when i + 1 < args.Length:
                        creatura = args[++i];
                        break;
                    case "--print":
                        print = true;
                        break;
                    default:
                        error.WriteLine($"unknown argument '{args[i]}'");
                        return 2;
                }
            }

            // Which creatura of the home to read as: its endorsement names the owner the ledger trusts, so reading as
            // another (the command's default, "creatura") would reject every entry. Named, or the home's only one.
            creatura ??= EndorsedCreatura(home.SkipWhile(a => a != "--home").Skip(1).FirstOrDefault()
                ?? Environment.GetEnvironmentVariable("CREATURA_HOME") ?? Creatura.Cells.CellHome.DefaultRoot);
            if (creatura is not null)
            {
                home.Add("--creatura");
                home.Add(creatura);
            }

            var model = new FleetModel(cli ?? new ProcessCellCommand(command), home);
            if (print)
            {
                var snapshot = model.Read();
                if (snapshot.Problem is { } problem)
                {
                    error.WriteLine("the Fleet could not be read: " + problem);
                    return 1;
                }

                output.Write(Creatura.Cells.FleetView.Render(snapshot.Rows, snapshot.At));
                return 0;
            }

            using var app = Application.Create().Init();
            using var screen = new FleetScreen(app, model);
            app.Run(screen);
            return 0;
        }

        /// <summary>The Context: read through <paramref name="cli"/> (the creatura command as a process when null), with the Fleet's options.</summary>
        public static int Context(string[] args, TextWriter output, TextWriter error, bool redirected, ICellCommand? cli)
        {
            var home = new List<string>();
            string? command = null;
            string? creatura = null;
            var print = redirected;
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--home" or "--store" when i + 1 < args.Length:
                        home.Add(args[i]);
                        home.Add(args[++i]);
                        break;
                    case "--creatura" when i + 1 < args.Length:
                        command = args[++i];
                        break;
                    case "--as" when i + 1 < args.Length:
                        creatura = args[++i];
                        break;
                    case "--print":
                        print = true;
                        break;
                    default:
                        error.WriteLine($"unknown argument '{args[i]}'");
                        return 2;
                }
            }

            creatura ??= EndorsedCreatura(home.SkipWhile(a => a != "--home").Skip(1).FirstOrDefault()
                ?? Environment.GetEnvironmentVariable("CREATURA_HOME") ?? Creatura.Cells.CellHome.DefaultRoot);
            if (creatura is not null)
            {
                home.Add("--creatura");
                home.Add(creatura);
            }

            var model = new ContextModel(cli ?? new ProcessCellCommand(command), home);
            if (print)
            {
                var snapshot = model.Read();
                if (snapshot.Problem is { } problem)
                {
                    error.WriteLine("the Context could not be read: " + problem);
                    return 1;
                }

                output.Write(Creatura.Cells.ContextView.Render(snapshot.Rows));
                return 0;
            }

            using var app = Application.Create().Init();
            using var screen = new ContextScreen(app, model);
            app.Run(screen);
            return 0;
        }

        /// <summary>
        /// The page: the Fleet of this home (when it has a cell) and the runs under <c>--runs</c>, served on 127.0.0.1
        /// until stopped (Ctrl+C), or until <paramref name="stop"/> is cancelled.
        /// </summary>
        public static async Task<int> Web(string[] args, TextWriter output, TextWriter error, ICellCommand? cli, CancellationToken stop = default)
        {
            var home = new List<string>();
            var runs = new List<string>();
            string? command = null;
            string? creatura = null;
            string? hub = null;
            var port = 7358;
            var open = true;
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--home" or "--store" when i + 1 < args.Length:
                        home.Add(args[i]);
                        home.Add(args[++i]);
                        break;
                    case "--creatura" when i + 1 < args.Length:
                        command = args[++i];
                        break;
                    case "--as" when i + 1 < args.Length:
                        creatura = args[++i];
                        break;
                    case "--runs" when i + 1 < args.Length:
                        runs.Add(args[++i]);
                        break;
                    case "--hub" when i + 1 < args.Length:
                        hub = args[++i];
                        break;
                    case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p) && p is >= 0 and <= 65535:
                        port = p;
                        i++;
                        break;
                    case "--no-open":
                        open = false;
                        break;
                    default:
                        error.WriteLine($"unknown argument '{args[i]}'");
                        return 2;
                }
            }

            foreach (var r in runs.Where(r => !File.Exists(r) && !Directory.Exists(r))) error.WriteLine($"no runs at {r}; left out");
            var root = home.SkipWhile(a => a != "--home").Skip(1).FirstOrDefault() ?? Environment.GetEnvironmentVariable("CREATURA_HOME") ?? Creatura.Cells.CellHome.DefaultRoot;
            FleetModel? fleet = null;
            if (cli is not null || Directory.Exists(Path.Combine(root, "cells")))
            {
                creatura ??= EndorsedCreatura(root);
                if (creatura is not null)
                {
                    home.Add("--creatura");
                    home.Add(creatura);
                }

                fleet = new FleetModel(cli ?? new ProcessCellCommand(command), home);
            }

            var options = OptionsFor(root, creatura, hub, cli is not null);
            WebConsole web;
            try
            {
                web = await WebConsole.StartAsync(fleet, new RunCatalog(runs.Where(r => File.Exists(r) || Directory.Exists(r)).ToList()), port, options).ConfigureAwait(false);
            }
            catch (IOException) when (port != 0)
            {
                // Kestrel's address-in-use: most often a console already running there.
                error.WriteLine($"port {port} is in use: a console may already be running there (open http://127.0.0.1:{port}/), or pick another with --port <n>");
                return 1;
            }

            await using var running = web;
            output.WriteLine($"console      {web.Address} (127.0.0.1 only; Ctrl+C to stop)");
            output.WriteLine(options.CanOffer ? $"offers       yes, this is the owner's vessel; files through {options.Hub ?? "no hub (--hub <url>)"}" : $"offers       no: {options.OfferNote}");
            output.WriteLine(fleet is null ? $"fleet        none: no cell under {root}" : $"fleet        {root}" + (creatura is null ? "" : $", as {creatura}"));
            output.WriteLine($"runs         {(runs.Count == 0 ? "none (--runs <folder> lists replays, recordings and records)" : string.Join(", ", runs))}");
            if (open) OpenInBrowser(web.Address);
            var done = new TaskCompletionSource();
            using var registration = stop.Register(() => done.TrySetResult());
            ConsoleCancelEventHandler cancel = (_, e) =>
            {
                e.Cancel = true;
                done.TrySetResult();
            };
            Console.CancelKeyPress += cancel;
            try
            {
                await done.Task.ConfigureAwait(false);
            }
            finally
            {
                Console.CancelKeyPress -= cancel;
            }

            return 0;
        }

        /// <summary>
        /// What the page may write on this home: offers when it holds the owner key (owner/owner.key), else a note naming
        /// the owner's key by the fingerprint its endorsement carries; and the hub for files, the one named or the one this
        /// home last synced with (sync/&lt;host&gt;_&lt;port&gt;.json).
        /// </summary>
        public static WebOptions OptionsFor(string root, string? creatura, string? hub, bool assumeOwner = false)
        {
            var owner = assumeOwner || File.Exists(Path.Combine(root, "owner", "owner.key"));
            string? note = null;
            if (!owner)
            {
                var fingerprint = OwnerFingerprint(root, creatura);
                note = "Offers are made on the owner's vessel, the one that holds the owner key" + (fingerprint is null ? "" : $" ({fingerprint})")
                    + ". This vessel was endorsed by it and has no copy, by design: run creatura-console web there to offer.";
            }

            hub ??= LastHub(root);
            return new WebOptions(owner, note, hub is null ? null : hub.TrimEnd('/') + "/", root);
        }

        private static string? OwnerFingerprint(string root, string? creatura)
        {
            if (creatura is null) return null;
            var candidates = new[] { Path.Combine(root, creatura + ".endorsement.json") }
                .Concat(Directory.Exists(Path.Combine(root, "cells")) ? Directory.EnumerateFiles(Path.Combine(root, "cells"), creatura + ".endorsement.json", SearchOption.AllDirectories) : []);
            foreach (var file in candidates.Where(File.Exists))
            {
                try
                {
                    if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))?["ownerPublicKey"]?.GetValue<string>() is { Length: > 0 } key)
                        return Creatura.Cells.CellKey.FingerprintOf(key);
                }
                catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or IOException)
                {
                }
            }

            return null;
        }

        public static string? LastHub(string root)
        {
            var sync = Path.Combine(root, "sync");
            if (!Directory.Exists(sync)) return null;
            var last = Directory.EnumerateFiles(sync, "*_*.json").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (last is null) return null;
            var name = Path.GetFileNameWithoutExtension(last);
            var cut = name.LastIndexOf('_');
            return cut <= 0 || !int.TryParse(name[(cut + 1)..], out var port) ? null : $"http://{name[..cut]}:{port}";
        }

        public static void OpenInBrowser(Uri address)
        {
            try
            {
                if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address.ToString()) { UseShellExecute = true });
                else if (OperatingSystem.IsMacOS()) System.Diagnostics.Process.Start("open", address.ToString());
                else System.Diagnostics.Process.Start("xdg-open", address.ToString());
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
            }
        }

        /// <summary>The home's one endorsed creatura (cells/&lt;vessel&gt;/&lt;creatura&gt;.endorsement.json), or null when it has none or several.</summary>
        public static string? EndorsedCreatura(string homeRoot)
        {
            var cells = Path.Combine(homeRoot, "cells");
            if (!Directory.Exists(cells)) return null;
            var names = Directory.EnumerateFiles(cells, "*.endorsement.json", SearchOption.AllDirectories)
                .Select(f => Path.GetFileName(f)[..^".endorsement.json".Length])
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return names.Count == 1 ? names[0] : null;
        }

        private static int Convert(string[] args, TextWriter output, TextWriter error)
        {
            string? dir = null;
            string? outDir = null;
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
                else if (!args[i].StartsWith("--", StringComparison.Ordinal) && dir is null) dir = args[i];
                else
                {
                    error.WriteLine($"unknown argument '{args[i]}'");
                    return 2;
                }
            }

            if (dir is null || !PairRecord.IsRecord(dir))
            {
                error.WriteLine("name a two-creatures record: a folder with summary.json and agent-a-transcript.jsonl");
                return dir is null ? 2 : 3;
            }

            foreach (var path in PairRecord.Convert(dir, outDir ?? dir)) output.WriteLine("wrote " + path);
            return 0;
        }
    }
}
