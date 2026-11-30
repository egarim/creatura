using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Creatura.Instruments;

/// <summary>
/// One use of an instrument, as evidence: who used it, which instrument, the inputs and the output (both canonical
/// JSON), the hash of the entry before it and this entry's own hash. <see cref="Hash"/> is SHA-256 over the canonical
/// form of every other field, so changing any of them, or the hash itself, breaks the link to the next entry.
/// </summary>
public sealed record InstrumentEntry(long Sequence, string Creature, string Instrument, string Inputs, string Output, string PreviousHash, string Hash)
{
    /// <summary>The hash the entry's fields give; equal to <see cref="Hash"/> unless the entry was changed.</summary>
    public string ComputeHash() => InstrumentLedger.HashOf(Sequence, Creature, Instrument, Inputs, Output, PreviousHash);

    public JsonNode? InputsNode => JsonNode.Parse(Inputs);

    public JsonNode? OutputNode => JsonNode.Parse(Output);

    /// <summary>The entry as one canonical JSON line.</summary>
    public string ToJson() => CanonicalJson.Of(new JsonObject
    {
        ["sequence"] = Sequence,
        ["creature"] = Creature,
        ["instrument"] = Instrument,
        ["inputs"] = JsonNode.Parse(Inputs),
        ["output"] = JsonNode.Parse(Output),
        ["previousHash"] = PreviousHash,
        ["hash"] = Hash,
    });

    public static InstrumentEntry Parse(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        return new InstrumentEntry(
            node["sequence"]!.GetValue<long>(),
            node["creature"]!.GetValue<string>(),
            node["instrument"]!.GetValue<string>(),
            CanonicalJson.Of(node["inputs"]),
            CanonicalJson.Of(node["output"]),
            node["previousHash"]!.GetValue<string>(),
            node["hash"]!.GetValue<string>());
    }
}

/// <summary>
/// The hash-chained ledger of instrument uses. Each entry carries the hash of the one before it (the first carries
/// <see cref="Genesis"/>), so an entry whose output or hash was changed no longer matches the next entry's
/// <see cref="InstrumentEntry.PreviousHash"/>: <see cref="VerifyLink"/> and <see cref="Verify"/> find it. Append-only.
/// </summary>
public sealed class InstrumentLedger
{
    /// <summary>The previous hash of the first entry: 64 zeros.</summary>
    public static readonly string Genesis = new('0', 64);

    private readonly List<InstrumentEntry> _entries = [];
    private readonly Lock _gate = new();

    public IReadOnlyList<InstrumentEntry> Entries
    {
        get { lock (_gate) return _entries.ToList(); }
    }

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>The hash of the last entry, or <see cref="Genesis"/> when there is none.</summary>
    public string Head
    {
        get { lock (_gate) return _entries.Count == 0 ? Genesis : _entries[^1].Hash; }
    }

    /// <summary>Records one use and links it to the head.</summary>
    public InstrumentEntry Append(string creature, string instrument, JsonNode? inputs, JsonNode? output)
    {
        lock (_gate)
        {
            var sequence = _entries.Count + 1;
            var previous = _entries.Count == 0 ? Genesis : _entries[^1].Hash;
            var inputsText = CanonicalJson.Of(inputs);
            var outputText = CanonicalJson.Of(output);
            var entry = new InstrumentEntry(sequence, creature, instrument, inputsText, outputText, previous,
                HashOf(sequence, creature, instrument, inputsText, outputText, previous));
            _entries.Add(entry);
            return entry;
        }
    }

    /// <summary>
    /// True when <paramref name="entry"/> is what <paramref name="next"/> says came before it: its fields still give
    /// its hash, and that hash is the next entry's previous hash.
    /// </summary>
    public static bool VerifyLink(InstrumentEntry entry, InstrumentEntry next) =>
        entry.ComputeHash() == entry.Hash && next.PreviousHash == entry.Hash && next.Sequence == entry.Sequence + 1;

    /// <summary>The index of the first entry that does not verify against its neighbours, or null when the whole chain does.</summary>
    public static int? Verify(IReadOnlyList<InstrumentEntry> entries)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (i == 0 && (entry.PreviousHash != Genesis || entry.Sequence != 1)) return 0;
            if (entry.ComputeHash() != entry.Hash) return i;
            if (i + 1 < entries.Count && !VerifyLink(entry, entries[i + 1])) return i;
        }
        return null;
    }

    /// <summary>Verifies this ledger's own entries.</summary>
    public int? Verify() => Verify(Entries);

    /// <summary>The ledger as JSON lines, one canonical entry per line.</summary>
    public string ToJsonLines() => string.Concat(Entries.Select(e => e.ToJson() + "\n"));

    /// <summary>Reads JSON lines back. Throws <see cref="InvalidDataException"/> when the chain does not verify.</summary>
    public static InstrumentLedger FromJsonLines(string text)
    {
        var entries = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(InstrumentEntry.Parse).ToList();
        if (Verify(entries) is { } broken) throw new InvalidDataException($"instrument ledger entry {broken + 1} does not verify");
        var ledger = new InstrumentLedger();
        ledger._entries.AddRange(entries);
        return ledger;
    }

    internal static string HashOf(long sequence, string creature, string instrument, string inputs, string output, string previousHash)
    {
        var canonical = string.Join("\n", sequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
            JsonSerializer.Serialize(creature), JsonSerializer.Serialize(instrument), inputs, output, previousHash);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
