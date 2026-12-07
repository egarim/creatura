using System.Text.Json;
using System.Text.Json.Serialization;

namespace Creatura.Seats;

/// <summary>
/// A run's ceiling, quoted from the endpoint's published prices before a call is sent. Both limits are optional and
/// independent: <see cref="MaxUsd"/> caps the money the run may spend, <see cref="MaxTokens"/> caps the prompt and
/// completion tokens it may consume. A null limit is no limit. The numbers are the providers' public list prices per
/// million tokens, the same ones <see cref="ModelEndpoint.InputPerMillion"/> and <see cref="ModelEndpoint.OutputPerMillion"/>
/// hold; a run with a USD limit cannot be metered on an endpoint whose price is unknown.
/// </summary>
public sealed class RunLimit
{
    /// <param name="maxUsd">The most the run may spend, in USD; null for no money limit.</param>
    /// <param name="maxTokens">The most prompt and completion tokens the run may consume; null for no token limit.</param>
    public RunLimit(decimal? maxUsd = null, long? maxTokens = null)
    {
        if (maxUsd is < 0m) throw new ArgumentOutOfRangeException(nameof(maxUsd), "a run's USD limit cannot be negative");
        if (maxTokens is < 0) throw new ArgumentOutOfRangeException(nameof(maxTokens), "a run's token limit cannot be negative");
        MaxUsd = maxUsd;
        MaxTokens = maxTokens;
    }

    /// <summary>A USD limit written as a plain literal (<c>new RunLimit(maxUsd: 1.00)</c>); held as decimal.</summary>
    public RunLimit(double maxUsd) : this((decimal)maxUsd, null) { }

    /// <summary>A whole-dollar USD limit written as an integer literal; held as decimal.</summary>
    public RunLimit(long maxUsd) : this((decimal)maxUsd, null) { }

    /// <summary>The most the run may spend, in USD; null for no money limit.</summary>
    public decimal? MaxUsd { get; }

    /// <summary>The most prompt and completion tokens the run may consume; null for no token limit.</summary>
    public long? MaxTokens { get; }

    public bool IsUnlimited => MaxUsd is null && MaxTokens is null;
}

/// <summary>
/// What one run has spent so far: USD from the endpoint's prices and the prompt plus completion tokens of every call.
/// The client records a call after it returns; <see cref="RecordUsage"/> is public so a caller that bills outside the
/// client (a judge, a replayed call) can move the same meter. Guarded, because a lost update under-counts a run.
/// </summary>
public sealed class RunMeter
{
    private readonly object _gate = new();
    private decimal _usd;
    private long _tokens;

    /// <summary>Money spent so far, in USD; zero at the start of a run.</summary>
    public decimal Usd
    {
        get { lock (_gate) return _usd; }
    }

    /// <summary>Prompt plus completion tokens used so far; zero at the start of a run.</summary>
    public long Tokens
    {
        get { lock (_gate) return _tokens; }
    }

    /// <summary>Adds one call's cost and token count to the run's totals.</summary>
    public void RecordUsage(decimal usd, long tokens)
    {
        if (usd < 0m) throw new ArgumentOutOfRangeException(nameof(usd), "usage cannot be negative");
        if (tokens < 0) throw new ArgumentOutOfRangeException(nameof(tokens), "usage cannot be negative");
        lock (_gate)
        {
            _usd += usd;
            _tokens += tokens;
        }
    }

    /// <summary><see cref="RecordUsage(decimal, long)"/> for a cost written as a plain literal (<c>RecordUsage(1.50, 340)</c>).</summary>
    public void RecordUsage(double usd, long tokens) => RecordUsage((decimal)usd, tokens);

    /// <summary><see cref="RecordUsage(decimal, long)"/> for a whole-dollar cost written as an integer literal.</summary>
    public void RecordUsage(long usd, long tokens) => RecordUsage((decimal)usd, tokens);

    /// <summary>
    /// A prompt's token estimate for a quote: four characters of message content per token, rounded up. It is deliberately
    /// cheap and slightly conservative; the provider's reported usage replaces it once the call returns.
    /// </summary>
    public static long EstimatePromptTokens(IReadOnlyList<ChatMessage> messages)
    {
        long characters = 0;
        foreach (var message in messages) characters += message.Content?.Length ?? 0;
        return (characters + 3) / 4;
    }
}

/// <summary>
/// An owner's stop of a run, persisted as <c>stop.json</c> so it outlives the process that wrote it and is seen by the
/// next call. The file is the record of why: <c>reason</c>, <c>owner</c>, and the <c>timestamp</c> the stop was written.
/// A client pointed at the stop's directory refuses every call while the file is there; removing the file resumes the run.
/// </summary>
public sealed record OwnerStop(
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("owner")] string Owner,
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp)
{
    public const string FileName = "stop.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The stop file for a directory, or <paramref name="directoryOrFile"/> itself when it already names one.</summary>
    public static string PathFor(string directoryOrFile) =>
        string.Equals(System.IO.Path.GetFileName(directoryOrFile), FileName, StringComparison.OrdinalIgnoreCase)
            ? directoryOrFile
            : System.IO.Path.Combine(directoryOrFile, FileName);

    /// <summary>Writes this stop to <c>stop.json</c> in <paramref name="directory"/> (creating it when needed).</summary>
    public void Write(string directory)
    {
        var path = PathFor(directory);
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json) + "\n");
    }

    /// <summary>Writes an owner's stop and returns it, the shorthand for <c>new OwnerStop(...).Write(directory)</c>.</summary>
    public static OwnerStop Write(string directory, string reason, string owner, DateTimeOffset timestamp)
    {
        var stop = new OwnerStop(reason, owner, timestamp);
        stop.Write(directory);
        return stop;
    }

    /// <summary>The stop in <paramref name="directory"/>, or null when no stop file is there.</summary>
    public static OwnerStop? Read(string directory)
    {
        var path = PathFor(directory);
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<OwnerStop>(File.ReadAllText(path))
            ?? throw new FormatException($"{path}: not an owner stop");
    }
}
