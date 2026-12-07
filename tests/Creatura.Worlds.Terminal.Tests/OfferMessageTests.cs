using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;

namespace Creatura.Worlds.Terminal.Tests;

/// <summary>
/// T-CRE-18 (issue #3): the message a person sees at a new <c>SessionStart</c> when the owner has offered this vessel
/// a goal, and the claim that follows when the first message names that offer. Each test runs the real hook and cell
/// commands over a temporary home and a fixed vessel; the interactive Claude Code window itself is the owner's manual
/// check (docs/design-activity-stream.md, "Manual check (owner)"), because it needs a person and a live session.
/// </summary>
/// <remarks>
/// The hook and cell commands are compiled into <c>Creatura.Cli</c>. This project does not reference it, so that the
/// diff stays to this test file and the docs section (the task's rule), and it reaches the real implementation through
/// the built assembly rather than a copy: no behaviour is re-implemented here. The assembly is loaded with its
/// dependencies from the CLI's own output, and the vessel is a fixed one, so the tests never read this machine's
/// hardware (an empty <c>/etc/machine-id</c>, as in a CI sandbox, would otherwise leave no vessel id to init).
/// </remarks>
public class OfferMessageTests
{
    /// <summary>The first words of the message the hook shows for a pending offer.</summary>
    private const string OfferPrefix = "Creatura: the owner offered this vessel a goal";

    private const string Creatura = "claude-code";

    private static readonly Lazy<CellCommands> Real = new(CellCommands.Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// AC 1: a cell with one pending, unexpired offer gets a <c>systemMessage</c> that starts with the offer line and
    /// carries the offer's id.
    /// </summary>
    [Fact]
    public void APendingOfferIsShownAtSessionStartWithItsId()
    {
        using var world = new World();
        var offerId = world.Offer();
        world.Clock = DateTimeOffset.UtcNow.AddMinutes(1);

        var printed = world.Fire("SessionStart", "s-1", ("source", "startup"));

        var json = JsonNode.Parse(printed)!.AsObject();
        Assert.Equal(["systemMessage"], json.Select(pair => pair.Key));
        var message = (string)json["systemMessage"]!;
        Assert.StartsWith(OfferPrefix, message, StringComparison.Ordinal);
        Assert.Contains(offerId, message, StringComparison.Ordinal);
        Assert.StartsWith("of-", offerId, StringComparison.Ordinal);
    }

    /// <summary>AC 2: with no offer at all, the hook prints no message.</summary>
    [Fact]
    public void NoOfferPrintsNoSystemMessage()
    {
        using var world = new World();

        Assert.Equal("", world.Fire("SessionStart", "s-1", ("source", "startup")));
    }

    /// <summary>AC 3: an offer whose expiry is behind the hook's clock is not shown.</summary>
    [Fact]
    public void AnExpiredOfferPrintsNoSystemMessage()
    {
        using var world = new World();
        world.Offer(expires: "1m");
        world.Clock = DateTimeOffset.UtcNow.AddMinutes(2);

        Assert.Equal("", world.Fire("SessionStart", "s-1", ("source", "startup")));
    }

    /// <summary>
    /// AC 4: the first message naming the offer produces a claim whose stream entry cites the offer id.
    /// </summary>
    [Fact]
    public void TheFirstMessageNamingTheOfferWritesAClaimThatCitesIt()
    {
        using var world = new World();
        var offerId = world.Offer();
        world.Clock = DateTimeOffset.UtcNow.AddMinutes(1);

        var shown = world.Fire("SessionStart", "s-1", ("source", "startup"));
        Assert.Contains(offerId, shown, StringComparison.Ordinal);

        Assert.Equal("", world.Fire("UserPromptSubmit", "s-1", ("prompt", $"offer {offerId}")));

        var claim = world.Activity()["orderedItems"]!.AsArray()
            .Select(node => node!.AsObject())
            .Single(item => (string?)item["type"] == "Create" && (string?)item["object"]?["type"] == "creatura:Claim");
        Assert.Equal($"urn:creatura:offer:{offerId}", (string?)claim["creatura:offer"]);
    }

    /// <summary>A temporary home holding one cell, with the hook's clock under the test's control.</summary>
    private sealed class World : IDisposable
    {
        private readonly CellCommands _cli = Real.Value;
        private readonly object _home;
        private readonly object _environment;
        private string _cell = "";

        public World()
        {
            Directory.CreateDirectory(Path);
            _home = _cli.NewCellHome(Path);
            _environment = _cli.NewEnvironment(() => Clock);
            Init();
        }

        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "creatura-offer-" + Guid.NewGuid().ToString("N")[..12]);

        /// <summary>The clock the hook reads; an offer is issued by the command at the real time, so this starts there.</summary>
        public DateTimeOffset Clock { get; set; } = DateTimeOffset.UtcNow;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private void Init()
        {
            Assert.Equal(0, _cli.Run(["cell", "init", "--home", Path, "--no-mesh", "--creatura", Creatura], out var output));
            _cell = output.Split('\n')
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .First(parts => parts.Length > 1 && parts[0] == "cell")[1]
                .TrimEnd(',');
            Assert.StartsWith("cell-", _cell, StringComparison.Ordinal);
        }

        /// <summary>The owner offers this cell a goal; returns the offer's id.</summary>
        public string Offer(string goal = "rotate the logs", string expires = "24h")
        {
            Assert.Equal(0, _cli.Run(
                ["cell", "offer", "--home", Path, "--no-mesh", "--creatura", Creatura,
                 "--to", _cell, "--goal", goal, "--expires", expires], out var output));
            var id = output.Split('\n')
                .SelectMany(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .FirstOrDefault(word => word.StartsWith("of-", StringComparison.Ordinal));
            Assert.NotNull(id);
            return id;
        }

        /// <summary>Sends one hook event and returns everything the hook printed.</summary>
        public string Fire(string eventName, string session, params (string Key, string Value)[] fields)
        {
            var input = new JsonObject
            {
                ["session_id"] = session,
                ["cwd"] = System.IO.Path.Combine(Path, "session"),
                ["hook_event_name"] = eventName,
            };
            foreach (var (key, value) in fields) input[key] = value;

            return _cli.Fire(_home, _environment, input.ToJsonString());
        }

        /// <summary>The ledger's activity stream, the same document <c>creatura cell activity</c> writes.</summary>
        public JsonNode Activity()
        {
            Assert.Equal(0, _cli.Run(["cell", "activity", "--home", Path, "--no-mesh", "--creatura", Creatura], out var output));
            return JsonNode.Parse(output)!;
        }
    }

    /// <summary>
    /// The real cell commands and hook from <c>Creatura.Cli</c>, loaded from its build output with a fixed vessel. The
    /// types are reached by reflection because this test project does not reference the CLI project.
    /// </summary>
    private sealed class CellCommands
    {
        private readonly Type _cellHome;
        private readonly Type _environment;
        private readonly Type _vessel;
        private readonly Type _position;
        private readonly MethodInfo _run;
        private readonly MethodInfo _handle;

        private CellCommands(Type cellHome, Type environment, Type vessel, Type position, MethodInfo run, MethodInfo handle, object fixedVessel)
        {
            _cellHome = cellHome;
            _environment = environment;
            _vessel = vessel;
            _position = position;
            _run = run;
            _handle = handle;
            FixedVessel = fixedVessel;
        }

        public object FixedVessel { get; }

        public static CellCommands Load()
        {
            var assembly = AppContext.BaseDirectory.TrimEnd(System.IO.Path.DirectorySeparatorChar);
            var configuration = new DirectoryInfo(assembly).Parent!.Name;
            var root = RootOf(assembly);
            var directory = System.IO.Path.Combine(root, "src", "Creatura.Cli", "bin", configuration, "net10.0");
            var cliPath = System.IO.Path.Combine(directory, "Creatura.Cli.dll");
            if (!File.Exists(cliPath)) Build(root, configuration);

            AssemblyLoadContext.Default.Resolving += (context, name) =>
            {
                var candidate = System.IO.Path.Combine(directory, name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            };

            var cli = AssemblyLoadContext.Default.LoadFromAssemblyPath(cliPath);
            var cells = AssemblyLoadContext.Default.LoadFromAssemblyPath(System.IO.Path.Combine(directory, "Creatura.Cells.dll"));
            var vessel = cells.GetType("Creatura.Cells.IVesselSource")
                ?? throw new InvalidOperationException("Creatura.Cells.IVesselSource was not found in the built CLI");
            var cellCommand = cli.GetType("Creatura.Cells.CellCommand")
                ?? throw new InvalidOperationException("Creatura.Cells.CellCommand was not found in the built CLI");
            var hookCommand = cli.GetType("Creatura.Cells.HookCommand")
                ?? throw new InvalidOperationException("Creatura.Cells.HookCommand was not found in the built CLI");
            var cellHome = cells.GetType("Creatura.Cells.CellHome")
                ?? throw new InvalidOperationException("Creatura.Cells.CellHome was not found in the built CLI");

            var run = cellCommand.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)
                ?? throw new InvalidOperationException("CellCommand.Run was not found in the built CLI");
            var handle = hookCommand.GetMethod("Handle", BindingFlags.Public | BindingFlags.Static)
                ?? throw new InvalidOperationException("HookCommand.Handle was not found in the built CLI");
            var fixedVessel = DispatchProxy.Create(vessel, typeof(FixedVesselSource));
            return new CellCommands(cellHome, cli.GetType("Creatura.Cells.HookEnvironment")!, vessel, cells.GetType("Creatura.Cells.Position")!, run, handle, fixedVessel);
        }

        public int Run(string[] args, out string output)
        {
            var text = new StringWriter();
            var code = (int)_run.Invoke(null, [args, text, text, FixedVessel])!;
            output = text.ToString();
            return code;
        }

        /// <summary>A <c>CellHome</c> over <paramref name="path"/>, using the default JSON ledger.</summary>
        public object NewCellHome(string path) => Activator.CreateInstance(_cellHome, [path, null])!;

        /// <summary>A hook environment with the fixed vessel and <paramref name="now"/> as its clock.</summary>
        public object NewEnvironment(Func<DateTimeOffset> now)
        {
            var environment = Activator.CreateInstance(_environment)!;
            _environment.GetProperty("Vessel")!.SetValue(environment, FixedVessel);
            _environment.GetProperty("Now")!.SetValue(environment, now);
            _environment.GetProperty("LockWait")!.SetValue(environment, TimeSpan.FromSeconds(30));
            var mesh = typeof(Func<>).MakeGenericType(_position);
            var none = Expression.Lambda(mesh, Expression.Constant(null, _position)).Compile();
            _environment.GetProperty("Mesh")!.SetValue(environment, none);
            return environment;
        }

        /// <summary>Handles one event against <paramref name="home"/>; returns what the hook printed.</summary>
        public string Fire(object home, object environment, string json)
        {
            var said = new List<string>();
            _handle.Invoke(null, [json, home, "folder", Creatura, environment, (Action<string>)said.Add]);
            return string.Concat(said);
        }

        private static string RootOf(string start)
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                if (File.Exists(System.IO.Path.Combine(directory.FullName, "Creatura.slnx")))
                    return directory.FullName;
            throw new DirectoryNotFoundException($"Creatura.slnx was not found above {start}");
        }

        private static void Build(string root, string configuration)
        {
            var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";
            var start = new ProcessStartInfo(dotnet)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add(System.IO.Path.Combine(root, "src", "Creatura.Cli", "Creatura.Cli.csproj"));
            start.ArgumentList.Add("--configuration");
            start.ArgumentList.Add(configuration);
            start.ArgumentList.Add("--nologo");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet build did not start");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("dotnet build of Creatura.Cli did not finish in 5 minutes");
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"dotnet build of Creatura.Cli exited {process.ExitCode}: {stderr.Result}{stdout.Result}");
        }
    }

    /// <summary>A vessel with a fixed, fake identifier and host, so offers can be addressed to it anywhere.</summary>
    public class FixedVesselSource : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            "RawIdentifier" => "11111111-2222-3333-4444-555555555555",
            "Chip" => "Test Chip",
            "Cores" => 4,
            "MemoryBytes" => 8L * 1024 * 1024 * 1024,
            "Os" => "TestOS",
            "OsVersion" => "1.0",
            "Architecture" => "arm64",
            "HostName" => "air",
            "MeshStatusJson" => null,
            _ => throw new MissingMethodException(targetMethod.Name),
        };
    }
}
