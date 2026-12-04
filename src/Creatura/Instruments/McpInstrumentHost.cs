using System.Text.Json;
using System.Text.Json.Nodes;

namespace Creatura.Instruments;

/// <summary>
/// The Creatura host's MCP server for one creature's instruments: JSON-RPC 2.0, one message per line (the MCP stdio
/// framing). It answers <c>initialize</c>, <c>ping</c>, <c>tools/list</c> (each instrument as a tool with a name, a
/// description, an input schema and <c>deterministic: true</c>) and <c>tools/call</c> (runs the instrument and appends
/// the use to the <see cref="InstrumentLedger"/> before it answers). Transport security and authorization are the
/// transport's; this class only speaks the protocol.
/// </summary>
public sealed class McpInstrumentHost
{
    public const string ProtocolVersion = "2025-06-18";

    /// <summary>The key under a tool result's <c>_meta</c> that carries the ledger entry the call appended.</summary>
    public const string LedgerMetaKey = "creatura/ledger";

    private readonly Dictionary<string, Instrument> _instruments = new(StringComparer.Ordinal);

    public McpInstrumentHost(string creature, InstrumentLedger ledger, params IEnumerable<Instrument> instruments)
    {
        if (string.IsNullOrWhiteSpace(creature)) throw new ArgumentException("a host serves a named creature", nameof(creature));
        Creature = creature;
        Ledger = ledger;
        foreach (var instrument in instruments)
            if (!_instruments.TryAdd(instrument.Name, instrument)) throw new ArgumentException($"two instruments named {instrument.Name}", nameof(instruments));
    }

    /// <summary>The creature whose uses this host records.</summary>
    public string Creature { get; }

    public InstrumentLedger Ledger { get; }

    public IReadOnlyCollection<Instrument> Instruments => _instruments.Values;

    /// <summary>Handles one JSON-RPC message; returns the response line, or null for a notification.</summary>
    public string? Handle(string message)
    {
        JsonObject request;
        try
        {
            request = JsonNode.Parse(message) as JsonObject ?? throw new JsonException("not an object");
        }
        catch (JsonException)
        {
            return Error(null, -32700, "parse error");
        }

        var id = request["id"]?.DeepClone();
        var method = request["method"]?.GetValueKind() == JsonValueKind.String ? request["method"]!.GetValue<string>() : null;
        if (method is null) return Error(id, -32600, "invalid request");
        if (!request.ContainsKey("id")) return null; // a notification, such as notifications/initialized: nothing to answer

        var parameters = request["params"] as JsonObject ?? [];
        return method switch
        {
            "initialize" => Result(id, new JsonObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                ["serverInfo"] = new JsonObject { ["name"] = "creatura-instruments", ["version"] = "1.0.0" },
            }),
            "ping" => Result(id, []),
            "tools/list" => Result(id, new JsonObject { ["tools"] = new JsonArray(_instruments.Values.Select(ToolOf).ToArray<JsonNode?>()) }),
            "tools/call" => Call(id, parameters),
            _ => Error(id, -32601, $"method not found: {method}"),
        };
    }

    /// <summary>Serves line-delimited JSON-RPC until the reader ends or the token is cancelled.</summary>
    public async Task ServeAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested && await input.ReadLineAsync(cancellationToken) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (Handle(line) is not { } response) continue;
            await output.WriteLineAsync(response.AsMemory(), cancellationToken);
            await output.FlushAsync(cancellationToken);
        }
    }

    /// <summary>An instrument as an MCP tool.</summary>
    public static JsonObject ToolOf(Instrument instrument) => new()
    {
        ["name"] = instrument.Name,
        ["description"] = instrument.Description,
        ["inputSchema"] = instrument.InputSchema.DeepClone(),
        ["deterministic"] = instrument.Deterministic,
        // The standard hints say the same thing in MCP's own words: no side effects, the same call gives the same answer.
        ["annotations"] = new JsonObject { ["readOnlyHint"] = true, ["idempotentHint"] = true, ["openWorldHint"] = false },
    };

    private string Call(JsonNode? id, JsonObject parameters)
    {
        var name = parameters["name"]?.GetValueKind() == JsonValueKind.String ? parameters["name"]!.GetValue<string>() : null;
        if (name is null || !_instruments.TryGetValue(name, out var instrument)) return Error(id, -32602, $"unknown tool: {name}");
        var arguments = parameters["arguments"] switch
        {
            JsonObject given => (JsonObject)given.DeepClone(),
            null => [],
            _ => null,
        };
        if (arguments is null) return Error(id, -32602, "arguments must be an object");

        // An input the schema refuses, or an instrument that fails, is a tool error the creature can read, not a use: nothing is recorded.
        if (instrument.Check(arguments) is { } reason)
            return Result(id, new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"{instrument.Name}: {reason}" }),
                ["isError"] = true,
            });

        JsonNode? output;
        try
        {
            output = instrument.Run(arguments);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or ArithmeticException)
        {
            return Result(id, new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"{instrument.Name} failed: {e.Message}" }),
                ["isError"] = true,
            });
        }
        var entry = Ledger.Append(Creature, instrument.Name, arguments, output);
        return Result(id, new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = entry.Outcome }),
            ["structuredContent"] = new JsonObject { ["result"] = output?.DeepClone() },
            ["isError"] = false,
            ["_meta"] = new JsonObject
            {
                [LedgerMetaKey] = new JsonObject
                {
                    ["sequence"] = entry.Sequence,
                    ["hash"] = entry.Hash,
                    ["previousHash"] = entry.PreviousHash,
                },
            },
        });
    }

    private static string Result(JsonNode? id, JsonObject result) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();

    private static string Error(JsonNode? id, int code, string message) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();
}
