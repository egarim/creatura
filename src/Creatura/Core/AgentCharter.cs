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
    /// <summary>The longest id a charter may carry.</summary>
    public const int MaxIdLength = 64;

    // The lists are copied in on init, so a caller's array or list cannot change a charter after it is built.
    private readonly string[] _does = [];
    private readonly string[] _neverDoes = [];
    private readonly string[] _grantedTools = [];

    /// <summary>Letters, digits, '.', '_' and '-', at most <see cref="MaxIdLength"/> characters: it is written into trace rows as it is.</summary>
    public required string Id { get; init; }

    public required int Version { get; init; }

    public string Purpose { get; init; } = "";

    public IReadOnlyList<string> Does { get => _does; init => _does = Copy(value); }

    public IReadOnlyList<string> NeverDoes { get => _neverDoes; init => _neverDoes = Copy(value); }

    /// <summary>Tool ids this agent may see and call. Everything else is not granted.</summary>
    public IReadOnlyList<string> GrantedTools { get => _grantedTools; init => _grantedTools = Copy(value); }

    /// <summary>The attempts the definition allows a round. Declared and hashed; the layer's budget rules are unchanged.</summary>
    public int Budget { get; init; }

    /// <summary>The quality bar the agent's work is held to, in words. Declared and hashed.</summary>
    public string Quality { get; init; } = "";

    public bool Grants(string toolId) => _grantedTools.Contains(toolId, StringComparer.Ordinal);

    /// <summary>
    /// Check the rules every charter the layer uses must keep, however it was built: a safe id, a version of 1 or
    /// more, a budget of 0 or more, and no tool both granted and never done. Throws <see cref="AgentCharterException"/>.
    /// </summary>
    public AgentCharter Validate()
    {
        if (!IsSafeId(Id))
            throw new AgentCharterException(
                $"charter id must be 1 to {MaxIdLength} letters, digits, '.', '_' or '-'");
        if (Version < 1) throw new AgentCharterException($"charter {Id} needs a version of 1 or more");
        if (Budget < 0) throw new AgentCharterException($"charter {Id} v{Version} needs a budget of 0 or more");
        var both = _grantedTools.Intersect(_neverDoes, StringComparer.Ordinal).ToList();
        if (both.Count > 0) throw new AgentCharterException($"charter {Id} v{Version} both grants and never does: {string.Join(", ", both)}");
        return this;
    }

    /// <summary>True for an id of 1 to <see cref="MaxIdLength"/> ASCII letters, digits, '.', '_' or '-'.</summary>
    public static bool IsSafeId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= MaxIdLength && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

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
            if (!IsSafeId(id))
                throw new AgentCharterException($"charter id must be 1 to {MaxIdLength} letters, digits, '.', '_' or '-'");
            if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version < 1)
                throw new AgentCharterException($"charter {id} needs a version of 1 or more");

            var budget = 0;
            if (root.TryGetProperty("budget", out var b)
                && (b.ValueKind != JsonValueKind.Number || !b.TryGetInt32(out budget) || budget < 0))
                throw new AgentCharterException($"charter {id} v{version} budget must be a whole number from 0 to {int.MaxValue}");

            return new AgentCharter
            {
                Id = id,
                Version = version,
                Purpose = String(root, "purpose"),
                Does = List(root, "does"),
                NeverDoes = List(root, "neverDoes"),
                GrantedTools = List(root, "grantedTools"),
                Budget = budget,
                Quality = String(root, "quality"),
            }.Validate();
        }
    }

    private static string[] Copy(IReadOnlyList<string>? items) =>
        items is null ? [] : items.Select(i => i ?? throw new AgentCharterException("charter lists cannot hold null")).ToArray();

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

    /// <summary>Register a charter. Throws <see cref="AgentCharterException"/> when it breaks a charter rule or its version is already held with other content.</summary>
    public AgentCharter Add(AgentCharter charter)
    {
        ArgumentNullException.ThrowIfNull(charter);
        charter.Validate();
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
