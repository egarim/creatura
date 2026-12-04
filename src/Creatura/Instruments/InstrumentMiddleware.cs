using System.Text.Json.Nodes;

namespace Creatura.Instruments;

/// <summary>
/// The layer a creature's instrument invocations pass through: each one goes over MCP (<c>tools/call</c>) to the
/// Creatura host, which runs the instrument and appends the use to its <see cref="InstrumentLedger"/> before it answers.
/// A creature holds no outcome the ledger does not: an invocation that was not recorded (a refused input, a failed
/// instrument) comes back as an <see cref="InstrumentInvocationException"/>, not as an outcome.
/// </summary>
public sealed class InstrumentMiddleware
{
    private readonly McpInstrumentClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public InstrumentMiddleware(McpInstrumentClient client) => _client = client;

    /// <summary>A middleware talking to the host in process.</summary>
    public static InstrumentMiddleware For(McpInstrumentHost host) => new(McpInstrumentClient.InProcess(host));

    /// <summary>Invokes the instrument with the arguments; returns the host's answer, whose ledger entry is already appended.</summary>
    public async Task<McpToolResult> InvokeAsync(string instrument, JsonObject arguments, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        var answer = await _client.CallToolAsync(instrument, arguments, cancellationToken);
        if (answer.IsError || answer.LedgerSequence is null) throw new InstrumentInvocationException(instrument, answer.Text);
        return answer;
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized) return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized) return;
            await _client.InitializeAsync(cancellationToken: cancellationToken);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>An instrument invocation the host refused or that failed: nothing was recorded.</summary>
public sealed class InstrumentInvocationException(string instrument, string reason)
    : InvalidOperationException($"{instrument}: {reason}")
{
    public string Instrument { get; } = instrument;
}
