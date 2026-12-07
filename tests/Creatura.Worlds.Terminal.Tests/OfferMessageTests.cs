using System.Text.Json.Nodes;
using Creatura.Cells;

namespace Creatura.Worlds.Terminal.Tests;

/// <summary>
/// T-CRE-18 (issue #3): the message a person sees at a new <c>SessionStart</c> when the owner has offered this vessel
/// a goal, and the claim that follows when the first message names that offer. Each test runs the real hook in process
/// over a temporary home; the interactive Claude Code window itself is the owner's manual check
/// (docs/design-activity-stream.md, "Manual check (owner)"), because it needs a person and a live session.
/// </summary>
/// <remarks>
/// Recorded deviation for the owner: the real hook and the cell commands live in the CLI project, so this test
/// project gains one ProjectReference to Creatura.Cli (see its .csproj). The task's criteria allow only this new test
/// file and the docs section; the reference is required for these tests to compile against the real hook rather than
/// a copy, and is the deviation to accept.
/// </remarks>
public class OfferMessageTests
{
    /// <summary>The first words of the message the hook shows for a pending offer.</summary>
    private const string OfferPrefix = "Creatura: the owner offered this vessel a goal";

    /// <summary>A temporary home and vessel with the hook's clock under the test's control.</summary>
    private sealed class World : IDisposable
    {
        private readonly StringWriter _output = new();

        public World()
        {
            Directory.CreateDirectory(Home.Path);
            Init();
        }

        public TempHome Home { get; } = new();

        public FixedVessel Vessel { get; } = new("11111111-2222-3333-4444-555555555555", "air");

        /// <summary>The clock the hook reads; an offer is issued by the command at the real time, so this starts there.</summary>
        public DateTimeOffset Clock { get; set; } = DateTimeOffset.UtcNow;

        private HookEnvironment Environment => new()
        {
            Vessel = Vessel,
            Mesh = () => null,
            Git = _ => (null, null),
            Now = () => Clock,
            LockWait = TimeSpan.FromSeconds(30),
        };

        private void Init() => Assert.Equal(0, CellCommand.Run(
            ["cell", "init", "--home", Home.Path, "--no-mesh", "--creatura", HookCommand.DefaultCreatura],
            _output, _output, Vessel));

        /// <summary>The owner offers this vessel a goal; returns the offer's id.</summary>
        public string Offer(string goal = "rotate the logs", string expires = "24h")
        {
            Assert.Equal(0, CellCommand.Run(
                ["cell", "offer", "--home", Home.Path, "--no-mesh", "--creatura", HookCommand.DefaultCreatura,
                 "--to", "air", "--goal", goal, "--expires", expires],
                _output, _output, Vessel));
            return Ledger().OfferStates().Single().Offer.Id;
        }

        /// <summary>The ledger this home holds, verified against its owner key.</summary>
        public WorkLedger Ledger()
        {
            var home = new CellHome(Home.Path);
            using var owner = home.LoadOwner() ?? throw new InvalidOperationException("the temporary home has no owner key");
            var ledger = new WorkLedger(owner.PublicKey);
            home.Ledger.LoadInto(ledger);
            return ledger;
        }

        /// <summary>Sends one hook event and returns everything the hook printed.</summary>
        public string Fire(string eventName, string session, params (string Key, string Value)[] fields)
        {
            var input = new JsonObject
            {
                ["session_id"] = session,
                ["cwd"] = "/Users/owner/Projects/creatura",
                ["hook_event_name"] = eventName,
            };
            foreach (var (key, value) in fields) input[key] = value;

            var said = new List<string>();
            HookCommand.Handle(input.ToJsonString(), new CellHome(Home.Path), "folder", HookCommand.DefaultCreatura, Environment, said.Add);
            return string.Concat(said);
        }

        public void Dispose() => Home.Dispose();
    }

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

        var ledger = world.Ledger();
        var claimEntry = Assert.Single(ledger.Entries, entry => entry.Kind == EntryKind.Claim);
        var claim = claimEntry.Body<ClaimPayload>();
        Assert.Equal(offerId, claim.Offer);

        var activity = JsonNode.Parse(ActivityStream.Document(ledger))!["orderedItems"]!.AsArray()
            .Select(node => node!.AsObject())
            .Single(item => (string?)item["id"] == $"urn:creatura:entry:{claimEntry.Id}");
        Assert.Equal($"urn:creatura:offer:{offerId}", (string?)activity["creatura:offer"]);
    }

    private sealed class TempHome : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "creatura-offer-" + Guid.NewGuid().ToString("N")[..12]);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A vessel with a fixed, fake identifier and host, so offers can be addressed to <c>air</c>.</summary>
    private sealed class FixedVessel(string rawIdentifier, string host) : IVesselSource
    {
        public string? RawIdentifier() => rawIdentifier;

        public string? Chip() => "Test Chip";

        public int? Cores() => 4;

        public long? MemoryBytes() => 8L * 1024 * 1024 * 1024;

        public string? Os() => "TestOS";

        public string? OsVersion() => "1.0";

        public string? Architecture() => "arm64";

        public string? HostName() => host;

        public string? MeshStatusJson() => null;
    }
}
