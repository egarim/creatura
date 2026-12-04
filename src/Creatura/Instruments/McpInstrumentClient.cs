using System.Text.Json.Nodes;

namespace Creatura.Instruments;

/// <summary>A tool as an MCP client sees it in <c>tools/list</c>.</summary>
public sealed record McpTool(string Name, string Description, JsonObject InputSchema, bool Deterministic);

/// <summary>
/// What a <c>tools/call</c> answered: the result (<c>structuredContent.result</c>), whether it is an error, its text,
/// and the ledger entry the host appended (sequence and hash), null when nothing was recorded.
/// </summary>
public sealed record McpToolResult(JsonNode? Result, bool IsError, string Text, long? LedgerSequence, string? LedgerHash);

/// <summary>
/// The creature's side of the MCP conversation with the Creatura host: initialize, list tools, call one. It speaks
/// JSON-RPC lines through an exchange function, so it runs over the host's stdio framing (<see cref="Over"/>) or in
/// process (<see cref="InProcess"/>) the same way.
/// </summary>
public sealed class McpInstrumentClient
{
    private readonly Func<string, CancellationToken, Task<string?>> _exchange;
    private long _nextId;

    public McpInstrumentClient(Func<string, CancellationToken, Task<string?>> exchange) => _exchange = exchange;

    /// <summary>A client that hands each line straight to the host.</summary>
    public static McpInstrumentClient InProcess(McpInstrumentHost host) => new((line, _) => Task.FromResult(host.Handle(line)));

    /// <summary>A client over a line-delimited stream pair: writes a request, reads its response line (notifications get none).</summary>
    public static McpInstrumentClient Over(TextWriter toHost, TextReader fromHost)
    {
        var gate = new SemaphoreSlim(1, 1);
        return new McpInstrumentClient(async (line, ct) =>
        {
            await gate.WaitAsync(ct);
            try
            {
                await toHost.WriteLineAsync(line.AsMemory(), ct);
                await toHost.FlushAsync(ct);
                if (JsonNode.Parse(line)?["id"] is null) return null;
                return await fromHost.ReadLineAsync(ct);
            }
            finally
            {
                gate.Release();
            }
        });
    }

    /// <summary>The MCP handshake: <c>initialize</c>, then <c>notifications/initialized</c>. Returns the protocol version the host speaks.</summary>
    public async Task<string> InitializeAsync(string clientName = "creature", CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = McpInstrumentHost.ProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = clientName, ["version"] = "1.0.0" },
        }, cancellationToken);
        await _exchange(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }.ToJsonString(), cancellationToken);
        return result["protocolVersion"]!.GetValue<string>();
    }

    public async Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync("tools/list", [], cancellationToken);
        return result["tools"]!.AsArray().Select(t => new McpTool(
            t!["name"]!.GetValue<string>(),
            t["description"]?.GetValue<string>() ?? "",
            (JsonObject)t["inputSchema"]!.DeepClone(),
            t["deterministic"]?.GetValue<bool>() ?? false)).ToList();
    }

    public async Task<McpToolResult> CallToolAsync(string name, JsonObject arguments, CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments.DeepClone() }, cancellationToken);
        var text = string.Concat(result["content"]?.AsArray().Select(c => c?["text"]?.GetValue<string>()) ?? []);
        var ledger = result["_meta"]?[McpInstrumentHost.LedgerMetaKey];
        return new McpToolResult(
            result["structuredContent"]?["result"]?.DeepClone(),
            result["isError"]?.GetValue<bool>() ?? false,
            text,
            ledger?["sequence"]?.GetValue<long>(),
            ledger?["hash"]?.GetValue<string>());
    }

    private async Task<JsonObject> RequestAsync(string method, JsonObject parameters, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
        var line = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString();
        var response = await _exchange(line, cancellationToken) ?? throw new InvalidOperationException($"{method}: the host did not answer");
        var message = JsonNode.Parse(response)!.AsObject();
        if (message["error"] is { } error) throw new InvalidOperationException($"{method}: {error["message"]?.GetValue<string>()} ({error["code"]})");
        return message["result"]!.AsObject();
    }
}
