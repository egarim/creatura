using System.Diagnostics;

namespace Creatura.Seats;

/// <summary>
/// One client for every catalogued endpoint: the endpoint's <see cref="Provider"/> picks the transport, the endpoint's
/// key name picks the key, and one rule retries. A stalled connection is not a decision: a dropped connection, a
/// 401, a 408, a 429 and every 5xx are tried once more after a pause; any other 4xx is final. Keys are read at call
/// time and never written to a log, a reply or an exception.
/// </summary>
public sealed class ModelClient
{
    private readonly IReadOnlyDictionary<Provider, IModelTransport> _transports;
    private readonly Func<ModelEndpoint, string?> _keys;

    /// <param name="http">The client every default transport shares; a two-minute timeout when null.</param>
    /// <param name="transports">The transports by provider; the three built-in ones over <paramref name="http"/> when null.</param>
    /// <param name="keys">How a key is found for an endpoint; <see cref="ModelEndpoint.ApiKey"/> (the environment) when null.</param>
    public ModelClient(HttpClient? http = null, IEnumerable<IModelTransport>? transports = null, Func<ModelEndpoint, string?>? keys = null)
    {
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        var list = transports?.ToList() ?? [new OllamaTransport(http), new OpenAiCompatibleTransport(http), new AzureFoundryTransport(http)];
        _transports = list.ToDictionary(t => t.Provider);
        _keys = keys ?? (e => e.ApiKey());
    }

    /// <summary>The pause before the one retry. A second by default; a test sets zero.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The run's ceiling, quoted from the endpoint's prices before every call. Null is no limit; a call that would cross
    /// either the USD or the token limit is refused before the transport sees it, and is not retried. A runner may set
    /// it after the client is built, once the command line has been read.
    /// </summary>
    public RunLimit? Limit { get; set; }

    /// <summary>What this client's calls have spent, one run's totals; a fresh, empty meter unless a caller shares one.</summary>
    public RunMeter Meter { get; init; } = new();

    /// <summary>
    /// Where an owner stop is read from before every call: a directory holding <c>stop.json</c>, or the file itself.
    /// Null means no stop is checked. The file is read on every call, so a stop written after this client was built
    /// refuses the next call. A runner may set it after the client is built, once the command line has been read.
    /// </summary>
    public string? StopPath { get; set; }

    private readonly object _haltGate = new();
    private bool _halted;
    private string? _haltReason;

    /// <summary>
    /// True once a call was refused by a limit or an owner stop. Sticky: a stop that is later removed, or a limit
    /// recalculated, does not bring the same client back to life. <see cref="RunHaltExtension"/> reports it to the loop.
    /// </summary>
    public bool Halted
    {
        get { lock (_haltGate) return _halted; }
    }

    /// <summary>Why the client halted: the refusal's message, the first one seen.</summary>
    public string? HaltReason
    {
        get { lock (_haltGate) return _haltReason; }
    }

    /// <summary>Marks the client halted, keeping the first reason; called by the client's own refusals and by the run's halt extension.</summary>
    public void MarkHalted(string reason)
    {
        lock (_haltGate)
        {
            _haltReason ??= reason;
            _halted = true;
        }
    }

    public IReadOnlyCollection<Provider> Providers => _transports.Keys.ToList();

    public IModelTransport TransportFor(Provider provider) =>
        _transports.TryGetValue(provider, out var t) ? t : throw new ArgumentException($"no transport for {provider}; this client has {string.Join(", ", _transports.Keys)}");

    /// <summary>Whether a failed call with this status is tried once more: no response (0), 401, 408, 429, or any 5xx.</summary>
    public static bool Retryable(int status) => status is 0 or 401 or 408 or 429 or >= 500;

    public async Task<ModelReply> ChatAsync(
        ModelEndpoint endpoint,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolSpec>? tools,
        bool jsonMode,
        int maxTokens,
        CancellationToken cancellationToken = default)
    {
        // Quote and check before anything is sent: a stop or a limit crossed is a refusal with no request and no retry.
        var promptEstimate = RunMeter.EstimatePromptTokens(messages);
        if (Refusal(endpoint, promptEstimate, maxTokens) is { } refused) return refused;

        var transport = TransportFor(endpoint.Provider);
        var key = _keys(endpoint);
        if (endpoint.KeyEnv is not null && key is null) return ModelReply.Failure(0, 0, $"no key in {endpoint.KeyEnv}");
        var request = new ModelRequest { Endpoint = endpoint, Messages = messages, Tools = tools, JsonMode = jsonMode, MaxTokens = maxTokens, ApiKey = key };

        ModelReply? last = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                last = await transport.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                last = ModelReply.Failure(sw.Elapsed.TotalSeconds, 0, $"{exception.GetType().Name}: {Secrets.Scrub(exception.Message)}");
            }

            RecordUsage(endpoint, last, promptEstimate, maxTokens);
            if (!last.Failed || !Retryable(last.HttpStatus)) return last;
            if (attempt == 0 && RetryDelay > TimeSpan.Zero) await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
        }

        return last!;
    }

    /// <summary>The refusal for this call, or null when it may be sent: an owner stop, an unpriced endpoint under a USD limit, or a limit the quote would cross.</summary>
    private ModelReply? Refusal(ModelEndpoint endpoint, long promptEstimate, int maxTokens)
    {
        if (StopPath is not null)
        {
            OwnerStop? stop;
            try
            {
                stop = OwnerStop.Read(StopPath);
            }
            catch (Exception exception)
            {
                return Refuse(FormattableString.Invariant($"owner stop at {StopPath} could not be read: {exception.GetType().Name}: {Secrets.Scrub(exception.Message)}"));
            }

            if (stop is not null)
                return Refuse(FormattableString.Invariant($"run stopped by owner '{stop.Owner}' at {stop.Timestamp:O}: {stop.Reason}"));
        }

        if (Limit is not { } limit) return null;

        var quote = endpoint.Cost(promptEstimate, maxTokens);
        if (limit.MaxUsd is { } maxUsd)
        {
            if (quote is null)
                return Refuse($"run limit: {endpoint.Name} has no endpoint price, so a USD limit cannot be quoted");
            if (Meter.Usd + quote.Value > maxUsd)
                return Refuse(FormattableString.Invariant(
                    $"run limit: {Meter.Usd:0.######} USD spent + {quote.Value:0.######} quoted exceeds {maxUsd:0.######} USD"));
        }

        if (limit.MaxTokens is { } maxTokensLimit)
        {
            var requested = promptEstimate + maxTokens;
            if (Meter.Tokens + requested > maxTokensLimit)
                return Refuse(FormattableString.Invariant(
                    $"run limit: {Meter.Tokens} tokens used + {requested} requested exceeds {maxTokensLimit} tokens"));
        }

        return null;
    }

    /// <summary>A refusal that ends the run: it is returned to the caller and leaves the client halted, so a later check cannot miss it.</summary>
    private ModelReply Refuse(string message)
    {
        MarkHalted(message);
        return ModelReply.Failure(0, 0, message);
    }

    /// <summary>Moves the meter by one returned call: the provider's reported tokens and the endpoint's price, or the quote when a successful call reports no tokens.</summary>
    private void RecordUsage(ModelEndpoint endpoint, ModelReply reply, long promptEstimate, int maxTokens)
    {
        if (reply.Failed && reply.PromptTokens is null && reply.CompletionTokens is null) return;
        var prompt = reply.PromptTokens ?? (reply.Failed ? 0 : promptEstimate);
        var completion = reply.CompletionTokens ?? (reply.Failed ? 0 : maxTokens);
        var usd = endpoint.Cost(prompt, completion, reply.CachedTokens ?? 0) ?? 0m;
        Meter.RecordUsage(usd, prompt + completion);
    }

    /// <summary>Kept for callers of the old client; <see cref="Secrets.Scrub"/> is the rule.</summary>
    public static string Scrub(string s) => Secrets.Scrub(s);
}

/// <summary>
/// Tells the loop when a run must stop: an owner stop written to a directory, or a limit the client has already
/// refused. One halt leaves exactly one <c>control/halt</c> row and one note, written by the loop. The client's
/// <see cref="ModelClient.Halted"/> is sticky, so a stop removed between calls does not restart the same run.
/// </summary>
public sealed class RunHaltExtension : IAgentExtension
{
    private readonly ModelClient _client;
    private readonly RunLimit? _limit;
    private readonly RunMeter _meter;
    private readonly string? _stopPath;

    /// <param name="client">The client whose refusals and sticky halt this extension reports.</param>
    /// <param name="limit">The run's ceiling, when the command line set one; the client also enforces it before a call.</param>
    /// <param name="meter">The meter to read; the client's own when null.</param>
    /// <param name="stopPath">A stop directory or <c>stop.json</c> path; null when no owner stop is watched.</param>
    public RunHaltExtension(ModelClient client, RunLimit? limit = null, RunMeter? meter = null, string? stopPath = null)
    {
        _client = client;
        _limit = limit;
        _meter = meter ?? client.Meter;
        _stopPath = stopPath;
    }

    public string Name => "run-halt";

    /// <summary>Why the client halted, once it has: the refusal message, or the stop that was found.</summary>
    public string? Reason => _client.HaltReason;

    public bool Halt(TickContext context)
    {
        // Read the stop on every check: an owner may write it while the run is between calls.
        if (_stopPath is not null)
        {
            try
            {
                if (OwnerStop.Read(_stopPath) is { } stop)
                    _client.MarkHalted(FormattableString.Invariant($"run stopped by owner '{stop.Owner}' at {stop.Timestamp:O}: {stop.Reason}"));
            }
            catch (Exception exception)
            {
                _client.MarkHalted(FormattableString.Invariant($"owner stop at {_stopPath} could not be read: {exception.GetType().Name}: {Secrets.Scrub(exception.Message)}"));
            }
        }

        if (_client.Halted) return true;

        if (_limit is { } limit)
        {
            if (limit.MaxUsd is { } maxUsd && _meter.Usd > maxUsd)
            {
                _client.MarkHalted(FormattableString.Invariant($"run limit: {_meter.Usd:0.######} USD spent exceeds {maxUsd:0.######} USD"));
                return true;
            }

            if (limit.MaxTokens is { } maxTokens && _meter.Tokens > maxTokens)
            {
                _client.MarkHalted(FormattableString.Invariant($"run limit: {_meter.Tokens} tokens used exceeds {maxTokens} tokens"));
                return true;
            }
        }

        return false;
    }
}
