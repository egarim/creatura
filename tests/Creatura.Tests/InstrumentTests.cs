using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Creatura.Instruments;

namespace Creatura.Tests;

/// <summary>
/// T-CRE-03: deterministic instruments, declared to a creature over MCP, each use recorded in the hash-chained
/// instrument ledger (docs/design-instruments.md). The creature's client talks to the Creatura host over the MCP stdio
/// framing (JSON-RPC lines on a pipe pair) and in process; both give the same answers and the same ledger.
/// </summary>
public class InstrumentTests
{
    private static JsonObject TwoAndThree() => new() { ["a"] = 2, ["b"] = 3 };

    /// <summary>A host serving the creature's instruments on one pipe pair, and the creature's client on the other ends.</summary>
    private sealed class PipedSession : IAsyncDisposable
    {
        private readonly AnonymousPipeServerStream _toHost = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream _toClient = new(PipeDirection.Out);
        private readonly AnonymousPipeClientStream _hostIn;
        private readonly AnonymousPipeClientStream _clientIn;
        private readonly StreamWriter _clientOut;
        private readonly Task _serving;

        public PipedSession(McpInstrumentHost host)
        {
            _hostIn = new AnonymousPipeClientStream(PipeDirection.In, _toHost.ClientSafePipeHandle);
            _clientIn = new AnonymousPipeClientStream(PipeDirection.In, _toClient.ClientSafePipeHandle);
            var hostOut = new StreamWriter(_toClient, new UTF8Encoding(false));
            _clientOut = new StreamWriter(_toHost, new UTF8Encoding(false));
            _serving = host.ServeAsync(new StreamReader(_hostIn, Encoding.UTF8), hostOut);
            Client = McpInstrumentClient.Over(_clientOut, new StreamReader(_clientIn, Encoding.UTF8));
        }

        public McpInstrumentClient Client { get; }

        public async ValueTask DisposeAsync()
        {
            await _clientOut.DisposeAsync(); // the host reads the end of its input and stops
            await _serving.WaitAsync(TimeSpan.FromSeconds(10));
            await _toClient.DisposeAsync();
            await _hostIn.DisposeAsync();
            await _clientIn.DisposeAsync();
        }
    }

    [Fact]
    public async Task ACreatureCallsAddOverMcpAndTheLedgerRecordsTheUse()
    {
        var ledger = new InstrumentLedger();
        var host = new McpInstrumentHost("ada", ledger, Instrument.Add());
        await using var session = new PipedSession(host);
        var client = session.Client;

        Assert.Equal(McpInstrumentHost.ProtocolVersion, await client.InitializeAsync());
        var headBefore = ledger.Head;

        var answer = await client.CallToolAsync("add", TwoAndThree());

        Assert.False(answer.IsError);
        Assert.Equal(5d, answer.Result!.GetValue<double>());
        Assert.Equal("5", answer.Text);

        var entry = Assert.Single(ledger.Entries);
        Assert.Equal("add", entry.Instrument);
        Assert.Equal("ada", entry.Creature);
        Assert.Equal(InstrumentEntryType.InstrumentUse, entry.Type);
        Assert.Equal("""{"a":2,"b":3}""", entry.Arguments);
        Assert.Equal("5", entry.Outcome);
        Assert.Equal(headBefore, entry.PreviousHash);
        Assert.Equal(InstrumentLedger.Genesis, entry.PreviousHash);
        Assert.Equal(entry.ComputeHash(), entry.Hash);
        Assert.Equal(entry.Hash, ledger.Head);
        Assert.Equal(1, answer.LedgerSequence);
        Assert.Equal(entry.Hash, answer.LedgerHash);
        Assert.Null(ledger.Verify());
    }

    [Fact]
    public async Task ReplayingTheSameAddGivesFiveAgainAndTwoLinkedIdenticalEntries()
    {
        var ledger = new InstrumentLedger();
        await using var session = new PipedSession(new McpInstrumentHost("ada", ledger, Instrument.Add()));
        var client = session.Client;
        await client.InitializeAsync();

        var first = await client.CallToolAsync("add", TwoAndThree());
        var replay = await client.CallToolAsync("add", TwoAndThree());

        Assert.Equal(5d, first.Result!.GetValue<double>());
        Assert.Equal(5d, replay.Result!.GetValue<double>());

        var entries = ledger.Entries;
        Assert.Equal(2, entries.Count);
        Assert.Equal(entries[0].Instrument, entries[1].Instrument);
        Assert.Equal(entries[0].Arguments, entries[1].Arguments);
        Assert.Equal(entries[0].Outcome, entries[1].Outcome);
        Assert.NotEqual(entries[0].Hash, entries[1].Hash); // same evidence, distinct uses: the chain position differs

        // Each entry verifies against its predecessor's hash.
        Assert.Equal(InstrumentLedger.Genesis, entries[0].PreviousHash);
        Assert.Equal(entries[0].ComputeHash(), entries[0].Hash);
        Assert.Equal(entries[1].ComputeHash(), entries[1].Hash);
        Assert.True(InstrumentLedger.VerifyLink(entries[0], entries[1]));
        Assert.Null(ledger.Verify());
    }

    [Fact]
    public async Task TheRecordedEvidenceRepeats_RunningTheEntryAgainGivesItsOutput()
    {
        var ledger = new InstrumentLedger();
        var add = Instrument.Add();
        var client = McpInstrumentClient.InProcess(new McpInstrumentHost("ada", ledger, add));
        await client.InitializeAsync();
        await client.CallToolAsync("add", TwoAndThree());
        await client.CallToolAsync("add", new JsonObject { ["a"] = -1.5, ["b"] = 4 });

        foreach (var entry in ledger.Entries)
        {
            var again = add.Run(entry.ArgumentsNode);
            Assert.Equal(entry.Outcome, Instrument.TextOf(again));
        }
    }

    [Fact]
    public async Task ListingToolsShowsEachInstrumentWithNameDescriptionSchemaAndDeterministic()
    {
        var upper = Instrument.Declare("upper", "Upper-cases a text.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray("text"),
            },
            inputs => JsonValue.Create(inputs["text"]!.GetValue<string>().ToUpperInvariant()));
        await using var session = new PipedSession(new McpInstrumentHost("ada", new InstrumentLedger(), Instrument.Add(), upper));
        await session.Client.InitializeAsync();

        var tools = await session.Client.ListToolsAsync();

        Assert.Equal(["add", "upper"], tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
            Assert.Equal("object", t.InputSchema["type"]!.GetValue<string>());
            Assert.True(t.Deterministic);
        });
        var add = tools.Single(t => t.Name == "add");
        Assert.Equal("number", add.InputSchema["properties"]!["a"]!["type"]!.GetValue<string>());
        Assert.Equal(["a", "b"], add.InputSchema["required"]!.AsArray().Select(r => r!.GetValue<string>()));
    }

    [Fact]
    public void TheRawToolsListCarriesDeterministicTrueOnEveryTool()
    {
        var host = new McpInstrumentHost("ada", new InstrumentLedger(), Instrument.Add());
        var response = JsonNode.Parse(host.Handle("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")!)!;
        var tool = Assert.Single(response["result"]!["tools"]!.AsArray())!;
        Assert.Equal("add", tool["name"]!.GetValue<string>());
        Assert.True(tool["deterministic"]!.GetValue<bool>());
        Assert.NotNull(tool["description"]);
        Assert.NotNull(tool["inputSchema"]);
    }

    [Theory]
    [InlineData("outcome")]
    [InlineData("hash")]
    public async Task ChangingAnEntrysOutcomeOrHashFailsItsLinkToTheNextEntry(string field)
    {
        var ledger = new InstrumentLedger();
        var client = McpInstrumentClient.InProcess(new McpInstrumentHost("ada", ledger, Instrument.Add()));
        await client.InitializeAsync();
        for (var i = 0; i < 3; i++) await client.CallToolAsync("add", TwoAndThree());
        var entries = ledger.Entries.ToList();
        Assert.True(InstrumentLedger.VerifyLink(entries[1], entries[2]));

        entries[1] = field == "outcome"
            ? entries[1] with { Outcome = "6" }
            : entries[1] with { Hash = new string('f', 64) };

        Assert.False(InstrumentLedger.VerifyLink(entries[1], entries[2]));
        Assert.True(InstrumentLedger.VerifyLink(entries[0], entries[1])); // the entry before it is untouched: only the changed entry fails
        Assert.True(InstrumentLedger.VerifyLink(entries[1] with { Outcome = ledger.Entries[1].Outcome, Hash = ledger.Entries[1].Hash }, entries[2]));
        Assert.Equal(1, InstrumentLedger.Verify(entries));
    }

    [Fact]
    public async Task AnEditedLedgerFileIsRefusedWhenReadBack()
    {
        var ledger = new InstrumentLedger();
        var client = McpInstrumentClient.InProcess(new McpInstrumentHost("ada", ledger, Instrument.Add()));
        await client.InitializeAsync();
        await client.CallToolAsync("add", TwoAndThree());
        await client.CallToolAsync("add", TwoAndThree());

        var text = ledger.ToJsonLines();
        var restored = InstrumentLedger.FromJsonLines(text);
        Assert.Equal(ledger.Entries, restored.Entries);
        Assert.Equal(ledger.Head, restored.Head);

        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines[0] = lines[0].Replace("\"outcome\":\"5\"", "\"outcome\":\"6\"", StringComparison.Ordinal);
        var error = Assert.Throws<InvalidDataException>(() => InstrumentLedger.FromJsonLines(string.Join("\n", lines)));
        Assert.Contains("entry 1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InputsTheSchemaRefusesAreAToolErrorAndRecordNothing()
    {
        var ledger = new InstrumentLedger();
        var client = McpInstrumentClient.InProcess(new McpInstrumentHost("ada", ledger, Instrument.Add()));
        await client.InitializeAsync();

        var missing = await client.CallToolAsync("add", new JsonObject { ["a"] = 2 });
        var wrongType = await client.CallToolAsync("add", new JsonObject { ["a"] = "two", ["b"] = 3 });

        Assert.True(missing.IsError);
        Assert.Contains("'b' is required", missing.Text, StringComparison.Ordinal);
        Assert.True(wrongType.IsError);
        Assert.Null(missing.LedgerSequence);
        Assert.Equal(0, ledger.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.CallToolAsync("subtract", TwoAndThree()));
    }

    [Fact]
    public void InputsAreRecordedCanonically_KeyOrderDoesNotChangeTheEvidence()
    {
        var host = new McpInstrumentHost("ada", new InstrumentLedger(), Instrument.Add());
        host.Handle("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"add","arguments":{"b":3,"a":2}}}""");
        host.Handle("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"add","arguments":{"a":2,"b":3}}}""");
        var entries = host.Ledger.Entries;
        Assert.Equal(entries[0].Arguments, entries[1].Arguments);
        Assert.Equal("""{"a":2,"b":3}""", entries[0].Arguments);
    }

    [Fact]
    public void NotificationsGetNoAnswerAndUnknownMethodsAnError()
    {
        var host = new McpInstrumentHost("ada", new InstrumentLedger(), Instrument.Add());
        Assert.Null(host.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        var error = JsonNode.Parse(host.Handle("""{"jsonrpc":"2.0","id":7,"method":"resources/list"}""")!)!;
        Assert.Equal(-32601, error["error"]!["code"]!.GetValue<int>());
        Assert.Equal(7, error["id"]!.GetValue<int>());
        var parse = JsonNode.Parse(host.Handle("not json")!)!;
        Assert.Equal(-32700, parse["error"]!["code"]!.GetValue<int>());
    }

    // ---- Acceptance criteria: instruments.echo over MCP, recorded through the instrument middleware ----

    [Fact]
    public void ToolsListIncludesInstrumentsEchoWithAStringTextThatIsRequired()
    {
        var host = new McpInstrumentHost("ada", new InstrumentLedger(), Instrument.Echo(), Instrument.Add());

        var response = JsonNode.Parse(host.Handle("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")!)!;

        Assert.Equal(1, response["id"]!.GetValue<int>());
        var echo = Assert.Single(response["result"]!["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "instruments.echo")!;
        var schema = echo["inputSchema"]!;
        Assert.Equal("string", schema["properties"]!["text"]!["type"]!.GetValue<string>());
        Assert.Contains("text", schema["required"]!.AsArray().Select(r => r!.GetValue<string>()));
    }

    [Fact]
    public void ToolsCallOnInstrumentsEchoAnswersAlphaAsTextAndTheSameParamsGiveByteIdenticalContent()
    {
        var host = new McpInstrumentHost("ada", new InstrumentLedger(), Instrument.Echo());

        var first = JsonNode.Parse(host.Handle("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"instruments.echo","arguments":{"text":"alpha"}}}""")!)!;
        var again = JsonNode.Parse(host.Handle("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"instruments.echo","arguments":{"text":"alpha"}}}""")!)!;

        Assert.Equal(2, first["id"]!.GetValue<int>());
        Assert.Equal(3, again["id"]!.GetValue<int>());
        var content = first["result"]!["content"]!.ToJsonString();
        Assert.Equal("""[{"type":"text","text":"alpha"}]""", content);
        Assert.Equal(content, again["result"]!["content"]!.ToJsonString());
        Assert.False(first["result"]!["isError"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ACreatureInvokingEchoThroughTheMiddlewareLeavesAnInstrumentUseEntryOnTheChain()
    {
        var ledger = new InstrumentLedger();
        var client = McpInstrumentClient.InProcess(new McpInstrumentHost("ada", ledger, Instrument.Add(), Instrument.Echo()));
        var middleware = new InstrumentMiddleware(client);
        await middleware.InvokeAsync("add", TwoAndThree()); // an earlier use, so the echo links to a real predecessor
        var previous = ledger.Head;
        var arguments = new JsonObject { ["text"] = "alpha" };

        var answer = await middleware.InvokeAsync("instruments.echo", arguments);

        Assert.Equal("alpha", answer.Text);
        var newest = ledger.Newest!;
        Assert.Equal(ledger.Entries[^1], newest);
        Assert.Equal(InstrumentEntryType.InstrumentUse, newest.Type);
        Assert.Equal("InstrumentUse", newest.Type.ToString());
        Assert.Equal("instruments.echo", newest.Instrument);
        Assert.Equal(CanonicalJson.Of(arguments), newest.Arguments);
        Assert.True(JsonNode.DeepEquals(arguments, newest.ArgumentsNode));
        Assert.Equal("alpha", newest.Outcome);

        // The chain rule: its fields give its hash, it links to the entry before it, and the whole chain verifies.
        Assert.Equal(previous, newest.PreviousHash);
        Assert.Equal(newest.ComputeHash(), newest.Hash);
        Assert.True(InstrumentLedger.VerifyLink(ledger.Entries[^2], newest));
        Assert.Equal(newest.Hash, answer.LedgerHash);
        Assert.Null(ledger.Verify());
        Assert.Equal(ledger.Entries, InstrumentLedger.FromJsonLines(ledger.ToJsonLines()).Entries);
    }

    [Fact]
    public async Task TheMiddlewareOverTheStdioFramingRecordsTheSameEchoUse()
    {
        var ledger = new InstrumentLedger();
        await using var session = new PipedSession(new McpInstrumentHost("ada", ledger, Instrument.Echo()));
        var middleware = new InstrumentMiddleware(session.Client);

        await middleware.InvokeAsync("instruments.echo", new JsonObject { ["text"] = "alpha" });

        var entry = Assert.Single(ledger.Entries);
        Assert.Equal((InstrumentEntryType.InstrumentUse, "instruments.echo", """{"text":"alpha"}""", "alpha"),
            (entry.Type, entry.Instrument, entry.Arguments, entry.Outcome));
        Assert.Equal(InstrumentLedger.Genesis, entry.PreviousHash);
        Assert.Null(ledger.Verify());
    }

    [Fact]
    public async Task AnInvocationTheHostRefusesThroughTheMiddlewareThrowsAndRecordsNothing()
    {
        var ledger = new InstrumentLedger();
        var middleware = InstrumentMiddleware.For(new McpInstrumentHost("ada", ledger, Instrument.Echo()));

        var refused = await Assert.ThrowsAsync<InstrumentInvocationException>(() => middleware.InvokeAsync("instruments.echo", new JsonObject { ["text"] = 7 }));

        Assert.Equal("instruments.echo", refused.Instrument);
        Assert.Equal(0, ledger.Count);
        Assert.Null(ledger.Newest);
    }
}
