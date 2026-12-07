using System.Security.Cryptography;
using System.Text;
using Creatura;

namespace Creatura.Tests;

/// <summary>
/// The agent charter (#136): a versioned definition loaded from JSON, pinned by a content SHA-256, immutable per
/// version, and enforced by the control layer: ungranted tools are not offered and are refused as not granted, and
/// the rows carry the charter's id and version. Without a charter the layer writes what it always wrote.
/// </summary>
public class AgentCharterTests
{
    private const string Json = """
        {
          "id": "researcher",
          "version": 3,
          "purpose": "Gather sources and keep notes for a fictional report.",
          "does": ["fetch public pages", "write notes"],
          "neverDoes": ["shell", "send messages"],
          "grantedTools": ["fetch", "note"],
          "budget": 4,
          "quality": "every note cites its source"
        }
        """;

    /// <summary>The canonical bytes of <see cref="Json"/>, written out by hand: compact, fixed property order.</summary>
    private const string Canonical =
        "{\"id\":\"researcher\",\"version\":3,\"purpose\":\"Gather sources and keep notes for a fictional report.\"," +
        "\"does\":[\"fetch public pages\",\"write notes\"],\"neverDoes\":[\"shell\",\"send messages\"]," +
        "\"grantedTools\":[\"fetch\",\"note\"],\"budget\":4,\"quality\":\"every note cites its source\"}";

    /// <summary>The refusal row the layer has always written for an unknown tool, with no charter (HostFrame, tick 1).</summary>
    private const string GoldenRefusalRow = "1 organism/visibility Blocked teleport: refused: no such tool";

    /// <summary>The feedback the seat has always read for an unknown tool.</summary>
    private const string GoldenRefusalFeedback = "REFUSED: teleport is not available (no such tool). Choose among the tools offered.";

    private static readonly AgentTask CharterTask = new("charter test", "never met", _ => false, _ => 0.0, _ => 1.0, []);

    private static World ToolWorld() => new(
        [
            new Tool("fetch", [], ["page.fetched"], "read"),
            new Tool("note", [], ["note.written"], "write"),
            new Tool("shell", [], ["shell.ran"], "write"),
        ],
        []);

    private static ControlLayer Layer(World world, AgentCharter? charter)
    {
        var self = new SelfModel { Role = "test operator", Principal = "tests", StageLevel = 3 };
        var layer = new ControlLayer(world, CharterTask, self, charter: charter);
        layer.BeginTick();
        return layer;
    }

    private static AgentCharter Grants(string id, int version, params string[] tools) =>
        new() { Id = id, Version = version, GrantedTools = tools };

    [Fact]
    public void ACharterLoadsFromJsonWithEveryFieldAndItsContentHash()
    {
        var charter = AgentCharter.Parse(Json);

        Assert.Equal("researcher", charter.Id);
        Assert.Equal(3, charter.Version);
        Assert.Equal("Gather sources and keep notes for a fictional report.", charter.Purpose);
        Assert.Equal(["fetch public pages", "write notes"], charter.Does);
        Assert.Equal(["shell", "send messages"], charter.NeverDoes);
        Assert.Equal(["fetch", "note"], charter.GrantedTools);
        Assert.Equal(4, charter.Budget);
        Assert.Equal("every note cites its source", charter.Quality);

        Assert.Equal(Canonical, Encoding.UTF8.GetString(charter.CanonicalBytes()));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical))), charter.ContentSha256);

        // Whitespace and property order in the source do not move the hash; content does.
        var reordered = AgentCharter.Parse("""{"quality":"every note cites its source","budget":4,"grantedTools":["fetch","note"],"neverDoes":["shell","send messages"],"does":["fetch public pages","write notes"],"purpose":"Gather sources and keep notes for a fictional report.","version":3,"id":"researcher"}""");
        Assert.Equal(charter.ContentSha256, reordered.ContentSha256);
        Assert.NotEqual(charter.ContentSha256, (charter with { Budget = 5 }).ContentSha256);
    }

    [Fact]
    public void ChangedContentUnderAnExistingVersionIsRefusedAndTheFirstContentStays()
    {
        var registry = new AgentCharterRegistry();
        var first = registry.Load("""{"id":"a","version":1,"purpose":"first","grantedTools":["fetch"]}""");

        var refused = Assert.Throws<AgentCharterException>(() =>
            registry.Load("""{"id":"a","version":1,"purpose":"changed","grantedTools":["fetch","shell"]}"""));
        Assert.Contains("a v1", refused.Message, StringComparison.Ordinal);

        var held = registry.Get("a", 1)!;
        Assert.Same(first, held);
        Assert.Equal("first", held.Purpose);
        Assert.Equal(["fetch"], held.GrantedTools);
        Assert.Single(registry.Charters);

        // The same content again is the same charter; changed content under a new version is a new charter.
        Assert.Same(first, registry.Load("""{ "id": "a", "version": 1, "purpose": "first", "grantedTools": ["fetch"] }"""));
        var second = registry.Load("""{"id":"a","version":2,"purpose":"changed","grantedTools":["fetch","shell"]}""");
        Assert.Equal("changed", second.Purpose);
        Assert.Equal("first", registry.Get("a", 1)!.Purpose);
    }

    [Fact]
    public void ACharterThatGrantsWhatItNeverDoesIsRefused()
    {
        Assert.Throws<AgentCharterException>(() => AgentCharter.Parse("""{"id":"x","version":1,"neverDoes":["shell"],"grantedTools":["shell"]}"""));
        Assert.Throws<AgentCharterException>(() => AgentCharter.Parse("""{"id":"x"}"""));
        Assert.Throws<AgentCharterException>(() => AgentCharter.Parse("not json"));
    }

    [Theory]
    [InlineData("x\n5 organism/visibility Allowed fetch: forged")]
    [InlineData("a b")]
    [InlineData("a]")]
    [InlineData("   ")]
    [InlineData("")]
    public void AnIdOutsideTheSafeCharsetIsRefusedEverywhere(string id)
    {
        var json = $$"""{"id":{{System.Text.Json.JsonSerializer.Serialize(id)}},"version":1}""";
        Assert.Throws<AgentCharterException>(() => AgentCharter.Parse(json));
        Assert.Throws<AgentCharterException>(() => new AgentCharterRegistry().Add(Grants(id, 1, "fetch")));
        Assert.Throws<AgentCharterException>(() => Layer(ToolWorld(), Grants(id, 1, "fetch")));
        Assert.Throws<AgentCharterException>(() => AgentCharter.Parse($$"""{"id":"{{new string('a', AgentCharter.MaxIdLength + 1)}}","version":1}"""));
        Assert.Equal("a.b_c-9", AgentCharter.Parse("""{"id":"a.b_c-9","version":1}""").Id);
    }

    [Fact]
    public void ACharterBuiltInCodeKeepsTheSameRules()
    {
        var registry = new AgentCharterRegistry();
        Assert.Throws<AgentCharterException>(() => registry.Add(Grants("a", 0, "fetch")));
        Assert.Throws<AgentCharterException>(() => registry.Add(Grants("a", -1, "fetch")));
        Assert.Throws<AgentCharterException>(() => registry.Add(Grants("a", 1, "fetch") with { Budget = -1 }));
        Assert.Throws<AgentCharterException>(() => registry.Add(Grants("a", 1, "shell") with { NeverDoes = ["shell"] }));
        Assert.Throws<AgentCharterException>(() => Layer(ToolWorld(), Grants("a", 0, "fetch")));
        Assert.Empty(registry.Charters);
    }

    [Theory]
    [InlineData("\"4\"")]
    [InlineData("4.5")]
    [InlineData("-1")]
    [InlineData("2147483648")]
    [InlineData("null")]
    public void AMalformedBudgetIsRefused(string budget)
    {
        Assert.Throws<AgentCharterException>(() => AgentCharter.Parse($$"""{"id":"a","version":1,"budget":{{budget}}}"""));
        Assert.Equal(0, AgentCharter.Parse("""{"id":"a","version":1}""").Budget);
    }

    [Fact]
    public void ChangingTheListACharterWasBuiltFromDoesNotChangeTheCharter()
    {
        var tools = new[] { "fetch" };
        var never = new List<string> { "shell" };
        var registry = new AgentCharterRegistry();
        var charter = registry.Add(new AgentCharter { Id = "a", Version = 1, GrantedTools = tools, NeverDoes = never });
        var hash = charter.ContentSha256;

        tools[0] = "shell";
        never.Add("fetch");

        Assert.Equal(["fetch"], charter.GrantedTools);
        Assert.Equal(["shell"], charter.NeverDoes);
        Assert.Equal(hash, charter.ContentSha256);
        Assert.False(charter.Grants("shell"));
        Assert.False(Layer(ToolWorld(), charter).Admit("shell").Admitted);
    }

    [Fact]
    public void OfferHidesToolsTheCharterDoesNotGrant()
    {
        var world = ToolWorld();
        var layer = Layer(world, Grants("researcher", 1, "fetch", "note"));

        // The candidate offer is the world's three tools; the charter leaves two.
        Assert.Equal(["fetch", "note", "shell"], world.AvailableTools.Select(t => t.Id));
        Assert.Equal(["fetch", "note"], layer.Offer().Select(t => t.Id));
        Assert.Equal(["fetch", "note"], layer.Offer(candidates => candidates).Select(t => t.Id));
        Assert.False(layer.IsVisible("shell"));
    }

    [Fact]
    public void AdmitRefusesAnUngrantedToolAsNotGranted()
    {
        var layer = Layer(ToolWorld(), Grants("researcher", 1, "fetch"));
        layer.Offer();

        var admission = layer.Admit("shell");
        Assert.False(admission.Admitted);
        Assert.Equal(RefusalReason.NotGranted, admission.Refusal);
        Assert.Contains("shell", admission.Feedback, StringComparison.Ordinal);
        Assert.Contains("not granted", admission.Feedback, StringComparison.Ordinal);

        var row = Assert.Single(layer.Trace);
        var text = TraceText.Row(row);
        Assert.Contains("shell", text, StringComparison.Ordinal);
        Assert.Contains("not granted", text, StringComparison.Ordinal);
        Assert.Equal(TraceKind.Blocked, row.Kind);
        Assert.Equal(1, layer.Failures);

        Assert.True(layer.Admit("fetch").Admitted);
    }

    [Fact]
    public void TheTraceRecordCarriesTheChartersIdAndVersion()
    {
        var layer = Layer(ToolWorld(), Grants("agent-a", 7, "fetch"));
        layer.Offer();
        layer.Admit("shell");

        var row = Assert.Single(layer.Trace);
        Assert.Equal("refused: not granted by this agent's charter [charter agent-a v7]", row.Detail);
        Assert.Contains("agent-a", row.Detail, StringComparison.Ordinal);
        Assert.Contains("v7", row.Detail, StringComparison.Ordinal);
        Assert.EndsWith(TraceText.WithCharter("", layer.Charter).Trim(), TraceText.Row(row), StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutACharterTheTraceIsUnchanged()
    {
        var world = ToolWorld();
        var layer = Layer(world, charter: null);

        Assert.Equal(["fetch", "note", "shell"], layer.Offer().Select(t => t.Id));
        Assert.True(layer.Admit("shell").Admitted);
        var refused = layer.Admit("teleport");

        Assert.Equal(RefusalReason.NoSuchTool, refused.Refusal);
        Assert.Equal(GoldenRefusalFeedback, refused.Feedback);
        var row = Assert.Single(layer.Trace);
        Assert.Equal(GoldenRefusalRow, TraceText.Row(row));
        Assert.Equal(TraceText.Refused(RefusalReason.NoSuchTool), row.Detail);
        Assert.Null(layer.Charter);
    }
}
