using System.Security.Cryptography;
using System.Text.Json;

namespace Creatura;

/// <summary>
/// A versioned agent definition: who the agent is (<see cref="Id"/>, <see cref="Version"/>), what it is for, what it
/// does and never does, the tools it is granted, its budget and its quality bar. The control layer enforces the
/// granted tools: an ungranted tool is not offered and is refused on call as <see cref="RefusalReason.NotGranted"/>.
/// The content is pinned by <see cref="ContentSha256"/> over <see cref="CanonicalBytes"/>; a
/// <see cref="AgentCharterRegistry"/> refuses changed content under a version it already holds.
/// See docs/AGENT-DEFINITION.md.
/// </summary>
public sealed record AgentCharter
{
    public required string Id { get; init; }

    public required int Version { get; init; }

    public string Purpose { get; init; } = "";

    public IReadOnlyList<string> Does { get; init; } = [];

    public IReadOnlyList<string> NeverDoes { get; init; } = [];

    /// <summary>Tool ids this agent may see and call. Everything else is not granted.</summary>
    public IReadOnlyList<string> GrantedTools { get; init; } = [];

    /// <summary>The attempts the definition allows a round. Declared and hashed; the layer's budget rules are unchanged.</summary>
    public int Budget { get; init; }

    /// <summary>The quality bar the agent's work is held to, in words. Declared and hashed.</summary>
    public string Quality { get; init; } = "";

    public bool Grants(string toolId) => GrantedTools.Contains(toolId, StringComparer.Ordinal);

    /// <summary>
    /// The canonical form: compact UTF-8 JSON with the properties in the order id, version, purpose, does, neverDoes,
    /// grantedTools, budget, quality; the lists in their given order; the default JSON escaping.
    /// </summary>
    public byte[] CanonicalBytes()
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("id", Id);
            w.WriteNumber("version", Version);
            w.WriteString("purpose", Purpose);
            WriteList(w, "does", Does);
            WriteList(w, "neverDoes", NeverDoes);
            WriteList(w, "grantedTools", GrantedTools);
            w.WriteNumber("budget", Budget);
            w.WriteString("quality", Quality);
            w.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>The lowercase hex SHA-256 of <see cref="CanonicalBytes"/>.</summary>
    public string ContentSha256 => Convert.ToHexStringLower(SHA256.HashData(CanonicalBytes()));

    /// <summary>Read a charter from JSON (camelCase property names). Throws <see cref="AgentCharterException"/> when it is not a valid charter.</summary>
    public static AgentCharter Parse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            throw new AgentCharterException($"charter is not valid JSON: {e.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new AgentCharterException("charter must be a JSON object");

            var id = String(root, "id");
            if (string.IsNullOrWhiteSpace(id)) throw new AgentCharterException("charter needs an id");
            if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version < 1)
                throw new AgentCharterException($"charter {id} needs a version of 1 or more");

            var charter = new AgentCharter
            {
                Id = id,
                Version = version,
                Purpose = String(root, "purpose"),
                Does = List(root, "does"),
                NeverDoes = List(root, "neverDoes"),
                GrantedTools = List(root, "grantedTools"),
                Budget = root.TryGetProperty("budget", out var b) && b.ValueKind == JsonValueKind.Number && b.TryGetInt32(out var budget) ? budget : 0,
                Quality = String(root, "quality"),
            };

            var both = charter.GrantedTools.Intersect(charter.NeverDoes, StringComparer.Ordinal).ToList();
            if (both.Count > 0) throw new AgentCharterException($"charter {id} v{version} both grants and never does: {string.Join(", ", both)}");
            return charter;
        }
    }

    private static void WriteList(Utf8JsonWriter w, string name, IReadOnlyList<string> items)
    {
        w.WriteStartArray(name);
        foreach (var item in items) w.WriteStringValue(item);
        w.WriteEndArray();
    }

    private static string String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";

    private static IReadOnlyList<string> List(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null) return [];
        if (p.ValueKind != JsonValueKind.Array) throw new AgentCharterException($"charter field {name} must be a list of strings");
        return p.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String
            ? e.GetString()!
            : throw new AgentCharterException($"charter field {name} must be a list of strings")).ToList();
    }
}

/// <summary>A charter that cannot be read, or changed content under a version already loaded.</summary>
public sealed class AgentCharterException(string message) : Exception(message);

/// <summary>
/// The charters loaded so far, by id and version. A version is immutable: loading the same content again returns the
/// charter already held; loading different content under an id and version already held is refused and the first
/// content stays.
/// </summary>
public sealed class AgentCharterRegistry
{
    private readonly Dictionary<(string Id, int Version), AgentCharter> _charters = [];

    public IReadOnlyCollection<AgentCharter> Charters => _charters.Values;

    public AgentCharter? Get(string id, int version) => _charters.GetValueOrDefault((id, version));

    /// <summary>Parse and register a charter. Throws <see cref="AgentCharterException"/> when the version is already held with other content.</summary>
    public AgentCharter Load(string json) => Add(AgentCharter.Parse(json));

    public AgentCharter Add(AgentCharter charter)
    {
        var key = (charter.Id, charter.Version);
        if (_charters.TryGetValue(key, out var held))
        {
            if (held.ContentSha256 == charter.ContentSha256) return held;
            throw new AgentCharterException(
                $"charter {charter.Id} v{charter.Version} is already loaded with content {held.ContentSha256}; changed content needs a new version");
        }

        _charters[key] = charter;
        return charter;
    }
}
