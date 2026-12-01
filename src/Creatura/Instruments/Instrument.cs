using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Creatura.Instruments;

/// <summary>
/// A deterministic capability a creature uses: a name, what it does, the shape of its inputs (a JSON Schema object)
/// and a pure function from inputs to output. The same inputs give the same output every time, which is what lets
/// the ledger's evidence be repeated (docs/design-instruments.md). There is no other kind: an instrument that reads
/// the network, the clock or a file is not an instrument.
/// </summary>
public sealed class Instrument
{
    private readonly Func<JsonObject, JsonNode?> _run;

    private Instrument(string name, string description, JsonObject inputSchema, Func<JsonObject, JsonNode?> run)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("an instrument needs a name", nameof(name));
        Name = name;
        Description = description;
        InputSchema = inputSchema;
        _run = run;
    }

    public string Name { get; }

    public string Description { get; }

    /// <summary>A JSON Schema object: <c>{"type":"object","properties":{...},"required":[...]}</c>.</summary>
    public JsonObject InputSchema { get; }

    /// <summary>Always true: every instrument is deterministic.</summary>
    public bool Deterministic => true;

    /// <summary>Declares a deterministic instrument. <paramref name="run"/> must be pure: its output depends on its inputs alone.</summary>
    public static Instrument Declare(string name, string description, JsonObject inputSchema, Func<JsonObject, JsonNode?> run) =>
        new(name, description, inputSchema, run);

    /// <summary>The instrument <c>add</c>: <c>a + b</c> for two numbers.</summary>
    public static Instrument Add() => Declare(
        "add",
        "Adds two numbers: returns a + b.",
        new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["a"] = new JsonObject { ["type"] = "number", ["description"] = "The first addend." },
                ["b"] = new JsonObject { ["type"] = "number", ["description"] = "The second addend." },
            },
            ["required"] = new JsonArray("a", "b"),
        },
        inputs => JsonValue.Create(inputs["a"]!.GetValue<double>() + inputs["b"]!.GetValue<double>()));

    /// <summary>The instrument <c>instruments.echo</c>: returns its <c>text</c> input unchanged.</summary>
    public static Instrument Echo() => Declare(
        "instruments.echo",
        "Echoes a text: returns the text it is given, unchanged.",
        new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["text"] = new JsonObject { ["type"] = "string", ["description"] = "The text to echo." },
            },
            ["required"] = new JsonArray("text"),
        },
        inputs => JsonValue.Create(inputs["text"]!.GetValue<string>()));

    /// <summary>
    /// An output as text, the form a tool answer's content and a ledger entry's outcome carry: a string as itself
    /// (no quotes), anything else as canonical JSON.
    /// </summary>
    public static string TextOf(JsonNode? output) =>
        output is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : CanonicalJson.Of(output);

    /// <summary>Why the inputs do not fit <see cref="InputSchema"/> (required properties and primitive types), or null when they do.</summary>
    public string? Check(JsonObject inputs)
    {
        if (InputSchema["required"] is JsonArray required)
        {
            foreach (var name in required.Select(r => r?.GetValue<string>()).OfType<string>())
                if (!inputs.ContainsKey(name) || inputs[name] is null) return $"'{name}' is required";
        }
        if (InputSchema["properties"] is not JsonObject properties) return null;
        foreach (var (name, value) in inputs)
        {
            if (properties[name] is not JsonObject property)
            {
                if (InputSchema["additionalProperties"] is JsonValue extra && extra.TryGetValue<bool>(out var allowed) && !allowed) return $"'{name}' is not an input";
                continue;
            }
            if (property["type"]?.GetValue<string>() is { } type && value is not null && !Fits(value, type)) return $"'{name}' must be a {type}";
        }
        return null;
    }

    /// <summary>Runs the instrument on inputs that fit its schema; throws <see cref="ArgumentException"/> on inputs that do not.</summary>
    public JsonNode? Run(JsonObject inputs)
    {
        if (Check(inputs) is { } reason) throw new ArgumentException($"{Name}: {reason}", nameof(inputs));
        return _run((JsonObject)inputs.DeepClone());
    }

    private static bool Fits(JsonNode value, string type) => (type, value.GetValueKind()) switch
    {
        ("number", JsonValueKind.Number) => true,
        ("integer", JsonValueKind.Number) => value.GetValue<double>() is var d && Math.Floor(d) == d,
        ("string", JsonValueKind.String) => true,
        ("boolean", JsonValueKind.True or JsonValueKind.False) => true,
        ("object", JsonValueKind.Object) => true,
        ("array", JsonValueKind.Array) => true,
        ("null", JsonValueKind.Null) => true,
        _ => false,
    };
}

/// <summary>Canonical JSON: object properties sorted by ordinal name, no whitespace. The form the ledger hashes.</summary>
public static class CanonicalJson
{
    public static string Of(JsonNode? node)
    {
        var text = new StringBuilder();
        Write(node, text);
        return text.ToString();
    }

    private static void Write(JsonNode? node, StringBuilder text)
    {
        switch (node)
        {
            case null:
                text.Append("null");
                break;
            case JsonObject obj:
                text.Append('{');
                var first = true;
                foreach (var (name, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first) text.Append(',');
                    first = false;
                    text.Append(JsonSerializer.Serialize(name)).Append(':');
                    Write(value, text);
                }
                text.Append('}');
                break;
            case JsonArray array:
                text.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0) text.Append(',');
                    Write(array[i], text);
                }
                text.Append(']');
                break;
            default:
                text.Append(node.ToJsonString());
                break;
        }
    }
}
