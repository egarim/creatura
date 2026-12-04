using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Creatura.Worlds.Web;

// The paid run (docs/design-web-worlds.md, "Paid runs"): a web-world scenario with a real model as persona, judge and
// vision, behind a per-run cap and a total cap. Opt-in: a run config without modelProvider "paid" gets the bundled stubs,
// which cost nothing and call nothing. Endpoints and keys are named by environment variable, never held in a file. The
// cost records are their own files under runs/ (runs/<run-id>/summary.json, runs/total-spend.json), apart from the ledger.

/// <summary>The three seats a paid run fills with a model.</summary>
public static class PaidRoles
{
    public const string Persona = "persona";
    public const string Judge = "judge";
    public const string Vision = "vision";

    public static readonly IReadOnlyList<string> All = [Persona, Judge, Vision];
}

/// <summary>One call a paid run makes: the seat, the model, the prompt, the reply's token cap.</summary>
public sealed record PaidCall(string Role, string Model, string System, string Prompt, int MaxTokens);

/// <summary>What a call returned, and the tokens it used where the provider reports them (null, never zero, when not).</summary>
public sealed record PaidReply(string Content, long? PromptTokens = null, long? CompletionTokens = null);

/// <summary>One seat's transport: the bundled stub, or a real model over HTTP.</summary>
public interface IPaidTransport
{
    string Role { get; }

    string Model { get; }

    /// <summary>A bundled stub: it calls nothing and costs nothing.</summary>
    bool IsStub { get; }

    Task<PaidReply> SendAsync(PaidCall call, CancellationToken cancellationToken);
}

/// <summary>The bundled stub: a fixed, deterministic JSON answer for its seat. What every run gets unless it asks for paid models.</summary>
public sealed class StubPaidTransport(string role) : IPaidTransport
{
    public string Role { get; } = role;

    public string Model => "stub";

    public bool IsStub => true;

    public Task<PaidReply> SendAsync(PaidCall call, CancellationToken cancellationToken) => Task.FromResult(new PaidReply(Role switch
    {
        PaidRoles.Persona => """{"action":"click 1","confidence":0.5,"done":false,"why":"stub persona"}""",
        PaidRoles.Judge => """{"findings":["ok"],"why":"stub judge"}""",
        _ => """{"description":"stub vision: the screen as text"}""",
    }));
}

/// <summary>
/// A real model over HTTP: <c>POST</c> of an OpenAI-shaped chat body to the endpoint's URL, with a bearer key when the
/// config names one. The reply's <c>choices[0].message.content</c> is the content (the raw body when it has no such shape)
/// and <c>usage</c> is the tokens. The key is read at call time and never kept, logged or written.
/// </summary>
public sealed class HttpPaidTransport : IPaidTransport
{
    private readonly HttpClient _http;
    private readonly string _url;
    private readonly Func<string?> _key;

    public HttpPaidTransport(HttpClient http, string role, string url, string model, Func<string?>? key = null)
    {
        _http = http;
        Role = role;
        _url = url;
        Model = model;
        _key = key ?? (() => null);
    }

    public string Role { get; }

    public string Model { get; }

    public bool IsStub => false;

    /// <summary>The endpoint this seat posts to.</summary>
    public string Url => _url;

    public async Task<PaidReply> SendAsync(PaidCall call, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = Model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = call.System },
                new JsonObject { ["role"] = "user", ["content"] = call.Prompt }),
            ["temperature"] = 0,
            ["max_tokens"] = call.MaxTokens,
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, _url) { Content = JsonContent.Create(body) };
        if (_key() is { Length: > 0 } key) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        var payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{Role} endpoint answered {(int)response.StatusCode}: {Creatura.Seats.Secrets.Truncate(payload)}");
        return Parse(payload);
    }

    /// <summary>The content and the tokens of an OpenAI-shaped reply; a body of any other shape is the content itself.</summary>
    public static PaidReply Parse(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return new PaidReply(payload);
            var content = choices[0].TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
            long? prompt = null, completion = null;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt64(out var pv)) prompt = pv;
                if (usage.TryGetProperty("completion_tokens", out var o) && o.TryGetInt64(out var ov)) completion = ov;
            }

            return new PaidReply(content, prompt, completion);
        }
        catch (JsonException)
        {
            return new PaidReply(payload);
        }
    }
}

/// <summary>
/// What a call costs. <see cref="Quote"/> is asked before the call and is the most it may cost (the caps are checked
/// against it, so a call that could pass a cap is never made); <see cref="Charge"/> is asked after, with what it used.
/// </summary>
public interface ICostMeter
{
    decimal Quote(PaidCall call);

    decimal Charge(PaidCall call, PaidReply reply);
}

/// <summary>
/// A meter from a price per million tokens. The quote bills the prompt at one token per UTF-8 byte (no byte-level
/// tokenizer can produce more tokens than bytes) plus a fixed message overhead, and the whole reply cap, so it is a true
/// upper bound on what the call may cost; the charge bills what the provider reported, falling back to the same estimate.
/// </summary>
public sealed class TokenPriceMeter(decimal inputPerMillion, decimal outputPerMillion) : ICostMeter
{
    /// <summary>Per-message framing a tokenizer adds around the text: counted so the quote never comes in low.</summary>
    private const int MessageOverhead = 64;

    private static long PromptEstimate(PaidCall call) =>
        Encoding.UTF8.GetByteCount(call.System) + Encoding.UTF8.GetByteCount(call.Prompt) + MessageOverhead;

    public decimal Quote(PaidCall call) => Price(PromptEstimate(call), call.MaxTokens);

    public decimal Charge(PaidCall call, PaidReply reply) =>
        Price(reply.PromptTokens ?? PromptEstimate(call),
            reply.CompletionTokens ?? Math.Max(call.MaxTokens, Encoding.UTF8.GetByteCount(reply.Content)));

    private decimal Price(long prompt, long completion) => (prompt * inputPerMillion + completion * outputPerMillion) / 1_000_000m;
}

/// <summary>One model's price in the owner's price list: USD per million prompt and reply tokens.</summary>
public sealed record ModelPrice
{
    public decimal InputPerMillion { get; init; }

    public decimal OutputPerMillion { get; init; }
}

/// <summary>A paid call to a model the owner's price list does not name: it is refused, never guessed at.</summary>
public sealed class UnpricedModelException(string model)
    : InvalidOperationException($"the model '{model}' has no price in the run config's price list; the owner adds it to \"prices\"")
{
    public string Model { get; } = model;
}

/// <summary>
/// A meter from the price list the project owner keeps in the run config (<c>prices</c>, per model name). The list is
/// kept up to date by hand; a model not in it gets no quote, so its call is never made.
/// </summary>
public sealed class PriceListMeter(IReadOnlyDictionary<string, ModelPrice> prices) : ICostMeter
{
    private TokenPriceMeter For(string model) =>
        prices.TryGetValue(model, out var p) ? new TokenPriceMeter(p.InputPerMillion, p.OutputPerMillion) : throw new UnpricedModelException(model);

    public decimal Quote(PaidCall call) => For(call.Model).Quote(call);

    public decimal Charge(PaidCall call, PaidReply reply) => For(call.Model).Charge(call, reply);
}

/// <summary>Where one seat's model lives, by environment-variable name only: the URL's variable, the key's, and the model's name.</summary>
public sealed record PaidEndpointConfig
{
    /// <summary>The environment variable that holds the endpoint's URL.</summary>
    public string? UrlEnv { get; init; }

    /// <summary>The environment variable that holds the key; null for an endpoint without one.</summary>
    public string? KeyEnv { get; init; }

    public string Model { get; init; } = "";
}

/// <summary>A run's config, read from a local JSON file. Without <c>modelProvider: "paid"</c> the run gets the stubs.</summary>
public sealed record PaidRunConfig
{
    public const string Paid = "paid";

    public string? ModelProvider { get; init; }

    public PaidEndpointConfig? Persona { get; init; }

    public PaidEndpointConfig? Judge { get; init; }

    public PaidEndpointConfig? Vision { get; init; }

    /// <summary>The most one run may cost, in USD.</summary>
    public decimal RunCapUsd { get; init; } = 1.00m;

    /// <summary>The most all paid runs together may cost, in USD, as <c>runs/total-spend.json</c> keeps it.</summary>
    public decimal TotalCapUsd { get; init; } = 10.00m;

    /// <summary>Where the run and cost records go.</summary>
    public string RunsRoot { get; init; } = "runs";

    /// <summary>The reply cap for each call.</summary>
    public int MaxTokens { get; init; } = 400;

    /// <summary>USD per million prompt tokens, for the default meter.</summary>
    public decimal InputPerMillion { get; init; }

    /// <summary>USD per million reply tokens, for the default meter.</summary>
    public decimal OutputPerMillion { get; init; }

    /// <summary>The owner's price list, per model name; kept up to date by hand. <see cref="Meter"/> reads it.</summary>
    public Dictionary<string, ModelPrice>? Prices { get; init; }

    /// <summary>
    /// The meter for this run: the owner's price list when the config has one, else the single per-million price.
    /// </summary>
    public ICostMeter Meter() => Prices is { Count: > 0 } p
        ? new PriceListMeter(new Dictionary<string, ModelPrice>(p, StringComparer.Ordinal))
        : new TokenPriceMeter(InputPerMillion, OutputPerMillion);

    [JsonIgnore]
    public bool IsPaid => string.Equals(ModelProvider, Paid, StringComparison.OrdinalIgnoreCase);

    public PaidEndpointConfig? For(string role) => role switch
    {
        PaidRoles.Persona => Persona,
        PaidRoles.Judge => Judge,
        PaidRoles.Vision => Vision,
        _ => null,
    };

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static PaidRunConfig Parse(string json) => JsonSerializer.Deserialize<PaidRunConfig>(json, Json) ?? new PaidRunConfig();

    public static PaidRunConfig Load(string path) => Parse(File.ReadAllText(path));
}

/// <summary>The persona, judge and vision transports for a run.</summary>
public sealed record PaidTransports(IPaidTransport Persona, IPaidTransport Judge, IPaidTransport Vision)
{
    public IPaidTransport For(string role) => role switch
    {
        PaidRoles.Persona => Persona,
        PaidRoles.Judge => Judge,
        PaidRoles.Vision => Vision,
        _ => throw new ArgumentException($"no seat '{role}'; known: {string.Join(", ", PaidRoles.All)}"),
    };

    public static PaidTransports Stubs() => new(new StubPaidTransport(PaidRoles.Persona), new StubPaidTransport(PaidRoles.Judge), new StubPaidTransport(PaidRoles.Vision));
}

/// <summary>
/// Picks the transports from a run config: HTTP transports when it says <c>modelProvider: "paid"</c>, each URL and key read
/// from the environment variables the config names, else the bundled stubs.
/// </summary>
public static class PaidTransportFactory
{
    /// <param name="http">The client the HTTP transports share; a two-minute timeout when null.</param>
    /// <param name="environment">How a variable is read; the process environment when null.</param>
    public static PaidTransports Create(PaidRunConfig config, HttpClient? http = null, Func<string, string?>? environment = null)
    {
        if (!config.IsPaid) return PaidTransports.Stubs();
        environment ??= Environment.GetEnvironmentVariable;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        IPaidTransport Make(string role)
        {
            var e = config.For(role) ?? throw new InvalidOperationException($"a paid run needs a {role} endpoint in its config");
            if (string.IsNullOrWhiteSpace(e.UrlEnv)) throw new InvalidOperationException($"the {role} endpoint names no urlEnv");
            var url = environment(e.UrlEnv);
            if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException($"the {role} endpoint's variable {e.UrlEnv} is not set");
            var keyEnv = e.KeyEnv;
            return new HttpPaidTransport(http, role, url, e.Model, keyEnv is null ? null : () => environment(keyEnv));
        }

        return new PaidTransports(Make(PaidRoles.Persona), Make(PaidRoles.Judge), Make(PaidRoles.Vision));
    }
}

/// <summary>What all paid runs together have cost: <c>runs/total-spend.json</c>, <c>{"totalCostUsd": …}</c>.</summary>
public static class PaidSpend
{
    public const string FileName = "total-spend.json";

    public static string PathIn(string runsRoot) => System.IO.Path.Combine(runsRoot, FileName);

    public static decimal Read(string runsRoot)
    {
        var path = PathIn(runsRoot);
        if (!File.Exists(path)) return 0m;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.TryGetProperty("totalCostUsd", out var t) && t.TryGetDecimal(out var v) ? v : 0m;
    }

    public static void Write(string runsRoot, decimal total)
    {
        Directory.CreateDirectory(runsRoot);
        File.WriteAllText(PathIn(runsRoot), JsonSerializer.Serialize(new { totalCostUsd = total }, PaidRunConfig.Json));
    }
}

/// <summary>
/// The paid web-world scenario: a persona with a goal in front of a screen. The vision model reads the screen, the persona
/// says what it does next, the judge reads the transcript. Fictional data only.
/// </summary>
/// <param name="PersonRecord">The findings a person recorded for this scenario; the judge's verdict is checked against
/// them, as in every web world, and a run whose verdict disagrees fails. Null when no person has recorded one.</param>
public sealed record PaidWebScenario(string Id, string Persona, string Goal, string Screen, IReadOnlyList<string>? PersonRecord = null)
{
    /// <summary>
    /// Checks the judge's reply against the person's record: the findings it names, as a set, must be the person's.
    /// Null when they agree (or no person has recorded the scenario), else why not.
    /// </summary>
    public string? CheckVerdict(string judgeReply)
    {
        if (PersonRecord is null) return null;
        var given = ParseFindings(judgeReply);
        if (given is null) return "the judge's verdict could not be read, so it cannot be checked against the person's record";
        var want = PersonRecord.Select(f => f.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        return want.SetEquals(given)
            ? null
            : $"the judge said [{string.Join(", ", given.Order(StringComparer.Ordinal))}], the person's record says [{string.Join(", ", want.Order(StringComparer.Ordinal))}]";
    }

    private static HashSet<string>? ParseFindings(string content)
    {
        var start = content.IndexOf('{');
        var end = content.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = JsonDocument.Parse(content[start..(end + 1)]);
            if (!doc.RootElement.TryGetProperty("findings", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            return list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The bundled notes demo, its first screen as text.</summary>
    public static readonly PaidWebScenario Demo = new("notes-remember-milk",
        "Sam, 70, reads slowly and taps carefully on a phone.",
        "Add a note that says: remember milk.",
        "Notes\n[1] text field \"New note\"\n[2] button \"Add\"\nNo notes yet.");
}

/// <summary>One line of a run's transcript: who was asked, what they were asked, what they said, what it cost.</summary>
public sealed record PaidTranscriptEntry(int Step, string Role, string Model, string Prompt, string Content, decimal CostUsd);

/// <summary>One model's use in a run.</summary>
public sealed record PaidModelUsage
{
    public required string Role { get; init; }

    public required string Model { get; init; }

    public int Calls { get; init; }

    public long? PromptTokens { get; init; }

    public long? CompletionTokens { get; init; }

    public decimal CostUsd { get; init; }
}

/// <summary>The run's record, written to <c>runs/&lt;run-id&gt;/summary.json</c>.</summary>
public sealed record PaidRunRecord
{
    public const string Completed = "completed";
    public const string CostCapExceeded = "cost_cap_exceeded";
    public const string TotalCapExceeded = "total_cap_exceeded";
    public const string Failed = "failed";
    public const string Unpriced = "unpriced_model";
    public const string JudgeCheckFailed = "judge_check_failed";

    public required string RunId { get; init; }

    public required string Status { get; init; }

    public required string Scenario { get; init; }

    public required string ModelProvider { get; init; }

    public decimal CostUsd { get; init; }

    public decimal RunCapUsd { get; init; }

    public decimal TotalCapUsd { get; init; }

    /// <summary>All paid runs together before this one, and after it.</summary>
    public decimal TotalBeforeUsd { get; init; }

    public decimal TotalAfterUsd { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset FinishedAt { get; init; }

    /// <summary>Why the run stopped short: the cap and the call it would have passed, or the error.</summary>
    public string? Detail { get; init; }

    public IReadOnlyList<PaidModelUsage> Usage { get; init; } = [];

    public IReadOnlyList<PaidTranscriptEntry> Transcript { get; init; } = [];
}

/// <summary>
/// Runs the paid scenario: vision, persona, judge, one call each. Before every call the meter's quote is checked
/// against the total cap (with <c>runs/total-spend.json</c>) and then the run cap; a call that could pass either is not
/// made and the run stops with <c>total_cap_exceeded</c> or <c>cost_cap_exceeded</c>. A charge that still comes in over
/// the quote stops the run too, and the stored total is never written above the total cap. The record, the transcript and
/// the new total are written under the runs root whatever the status.
/// </summary>
public static class PaidRunner
{
    public static string NewRunId() =>
        DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];

    public const string VisionSystem = "You describe a screenshot of a web app for a person who cannot see it. Respond with JSON only: {\"description\": \"...\"}";

    public const string JudgeSystem = "You judge a persona's turn in a web app from its transcript. Respond with JSON only: {\"findings\": [\"ok\" | \"friction\" | \"not-done\"], \"why\": \"...\"}";

    public static async Task<PaidRunRecord> RunAsync(PaidWebScenario scenario, PaidTransports transports, ICostMeter meter, PaidRunConfig config,
        string? runId = null, CancellationToken cancellationToken = default)
    {
        runId ??= NewRunId();
        if (runId.Length == 0 || runId.IndexOfAny(['/', '\\']) >= 0 || runId.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException($"'{runId}' is not a run id", nameof(runId));
        var started = DateTimeOffset.UtcNow;
        var totalBefore = PaidSpend.Read(config.RunsRoot);
        var transcript = new List<PaidTranscriptEntry>();
        var usage = new Dictionary<(string, string), PaidModelUsage>();
        var spent = 0m;
        string status = PaidRunRecord.Completed;
        string? detail = null;

        string Said(string role) => transcript.LastOrDefault(t => t.Role == role)?.Content ?? "";
        var steps = new (string Role, string System, Func<string> Prompt)[]
        {
            (PaidRoles.Vision, VisionSystem, () => $"SCREEN:\n{scenario.Screen}"),
            (PaidRoles.Persona, PersonaPolicy.SystemPrompt.Replace("{device}", "phone", StringComparison.Ordinal)
                    .Replace("{persona}", scenario.Persona, StringComparison.Ordinal).Replace("{goal}", scenario.Goal, StringComparison.Ordinal),
                () => $"STEP 1 of 1.\nSCREEN:\n{scenario.Screen}\nWHAT THE SCREEN LOOKS LIKE:\n{Said(PaidRoles.Vision)}"),
            (PaidRoles.Judge, JudgeSystem, () => $"GOAL: {scenario.Goal}\nSCREEN:\n{scenario.Screen}\nPERSONA SAID:\n{Said(PaidRoles.Persona)}"),
        };

        foreach (var (role, system, prompt) in steps)
        {
            var transport = transports.For(role);
            var call = new PaidCall(role, transport.Model, system, prompt(), config.MaxTokens);
            decimal quote;
            try
            {
                quote = transport.IsStub ? 0m : meter.Quote(call);
            }
            catch (UnpricedModelException e)
            {
                status = PaidRunRecord.Unpriced;
                detail = e.Message;
                break;
            }

            if (totalBefore + spent + quote > config.TotalCapUsd)
            {
                status = PaidRunRecord.TotalCapExceeded;
                detail = Money($"the {role} call could cost {quote} with {totalBefore + spent} spent of the {config.TotalCapUsd} total cap");
                break;
            }

            if (spent + quote > config.RunCapUsd)
            {
                status = PaidRunRecord.CostCapExceeded;
                detail = Money($"the {role} call could cost {quote} with {spent} spent of the {config.RunCapUsd} run cap");
                break;
            }

            PaidReply reply;
            try
            {
                reply = await transport.SendAsync(call, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                status = PaidRunRecord.Failed;
                detail = $"the {role} call failed: {Creatura.Seats.Secrets.Scrub(e.Message)}";
                break;
            }

            var cost = transport.IsStub ? 0m : meter.Charge(call, reply);
            spent += cost;
            transcript.Add(new PaidTranscriptEntry(transcript.Count + 1, role, transport.Model, call.Prompt, reply.Content, cost));
            var key = (role, transport.Model);
            var u = usage.TryGetValue(key, out var was) ? was : new PaidModelUsage { Role = role, Model = transport.Model };
            usage[key] = u with
            {
                Calls = u.Calls + 1,
                PromptTokens = Add(u.PromptTokens, reply.PromptTokens),
                CompletionTokens = Add(u.CompletionTokens, reply.CompletionTokens),
                CostUsd = u.CostUsd + cost,
            };

            if (totalBefore + spent > config.TotalCapUsd)
            {
                // The charge came in over the quote: the total is held at the cap and nothing more is called.
                status = PaidRunRecord.TotalCapExceeded;
                detail = Money($"the {role} call cost {cost}, taking the total past the {config.TotalCapUsd} total cap");
                break;
            }

            if (role == PaidRoles.Judge && scenario.CheckVerdict(reply.Content) is { } disagreement)
            {
                // The paid judge is held to the person's record like any judge: a verdict that fails it fails the run.
                status = PaidRunRecord.JudgeCheckFailed;
                detail = disagreement;
                break;
            }

            if (spent > config.RunCapUsd)
            {
                // The charge came in over the quote: nothing more is called.
                status = PaidRunRecord.CostCapExceeded;
                detail = Money($"the {role} call cost {cost}, past the {config.RunCapUsd} run cap");
                break;
            }
        }

        // A charge over the quote can carry the sum past the total cap; the stored total is never written above it.
        var totalAfter = Math.Min(totalBefore + spent, config.TotalCapUsd);
        var record = new PaidRunRecord
        {
            RunId = runId, Status = status, Scenario = scenario.Id, ModelProvider = config.IsPaid ? PaidRunConfig.Paid : "stub",
            CostUsd = spent, RunCapUsd = config.RunCapUsd, TotalCapUsd = config.TotalCapUsd,
            TotalBeforeUsd = totalBefore, TotalAfterUsd = totalAfter, StartedAt = started, FinishedAt = DateTimeOffset.UtcNow,
            Detail = detail, Usage = [.. usage.Values], Transcript = transcript,
        };
        Write(config.RunsRoot, record);
        return record;
    }

    /// <summary>Writes <c>runs/&lt;run-id&gt;/summary.json</c> and <c>transcript.json</c>, and the new total.</summary>
    public static void Write(string runsRoot, PaidRunRecord record)
    {
        var folder = Path.Combine(runsRoot, record.RunId);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "summary.json"), JsonSerializer.Serialize(record, PaidRunConfig.Json));
        File.WriteAllText(Path.Combine(folder, "transcript.json"), JsonSerializer.Serialize(record.Transcript, PaidRunConfig.Json));
        if (record.CostUsd > 0) PaidSpend.Write(runsRoot, record.TotalAfterUsd);
    }

    private static long? Add(long? a, long? b) => a is null && b is null ? null : (a ?? 0) + (b ?? 0);

    private static string Money(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
