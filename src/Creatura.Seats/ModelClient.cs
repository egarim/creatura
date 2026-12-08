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
    /// either the USD or the token limit is refused before the transport sees it, and is not retried.
    /// </summary>
    public RunLimit? Limit { get; init; }

    /// <summary>What this client's calls have spent, one run's totals; a fresh, empty meter unless a caller shares one.</summary>
    public RunMeter Meter { get; init; } = new();

    /// <summary>
    /// Where an owner stop is read from before every call: a directory holding <c>stop.json</c>, or the file itself.
    /// Null means no stop is checked. The file is read on every call, so a stop written after this client was built
    /// refuses the next call.
    /// </summary>
    public string? StopPath { get; init; }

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
                return ModelReply.Failure(0, 0, FormattableString.Invariant($"owner stop at {StopPath} could not be read: {exception.GetType().Name}: {Secrets.Scrub(exception.Message)}"));
            }

            if (stop is not null)
                return ModelReply.Failure(0, 0, FormattableString.Invariant($"run stopped by owner '{stop.Owner}' at {stop.Timestamp:O}: {stop.Reason}"));
        }

        if (Limit is not { } limit) return null;

        var quote = endpoint.Cost(promptEstimate, maxTokens);
        if (limit.MaxUsd is { } maxUsd)
        {
            if (quote is null)
                return ModelReply.Failure(0, 0, $"run limit: {endpoint.Name} has no endpoint price, so a USD limit cannot be quoted");
            if (Meter.Usd + quote.Value > maxUsd)
                return ModelReply.Failure(0, 0, FormattableString.Invariant(
                    $"run limit: {Meter.Usd:0.######} USD spent + {quote.Value:0.######} quoted exceeds {maxUsd:0.######} USD"));
        }

        if (limit.MaxTokens is { } maxTokensLimit)
        {
            var requested = promptEstimate + maxTokens;
            if (Meter.Tokens + requested > maxTokensLimit)
                return ModelReply.Failure(0, 0, FormattableString.Invariant(
                    $"run limit: {Meter.Tokens} tokens used + {requested} requested exceeds {maxTokensLimit} tokens"));
        }

        return null;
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
