# Design: instruments, deterministic capabilities creatures use over MCP

**Status:** built 2026-11-30 (T-CRE-03). Code in `src/Creatura/Instruments/`, tests in
`tests/Creatura.Tests/InstrumentTests.cs`.

## What an instrument is

An instrument is a capability a creature uses whose answer depends on its inputs alone: the same inputs give the same
output every time. It has a name, a description, an input schema (a JSON Schema object) and a pure function. There is
no other kind: an instrument never reads the network, the clock or a file, and never changes anything outside itself.
That is what makes its use evidence: anyone holding the ledger can run the same instrument on the recorded inputs and
get the recorded output.

```csharp
var add = Instrument.Add();                      // a + b, the reference instrument
var echo = Instrument.Echo();                    // instruments.echo: returns its "text" input unchanged
var upper = Instrument.Declare("upper", "Upper-cases a text.",
    new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "string" } },
        ["required"] = new JsonArray("text"),
    },
    inputs => JsonValue.Create(inputs["text"]!.GetValue<string>().ToUpperInvariant()));
```

`Instrument.Deterministic` is always `true`. `Instrument.Check` refuses inputs that miss a required property or have
the wrong primitive type.

## How a creature uses one: MCP

The Creatura host serves a creature's instruments as MCP tools (`McpInstrumentHost`): JSON-RPC 2.0, one message per
line, the MCP stdio framing (`ServeAsync` over a reader and a writer). The creature's side is `McpInstrumentClient`,
over the same framing (`McpInstrumentClient.Over`) or in process (`McpInstrumentClient.InProcess`).

```csharp
var ledger = new InstrumentLedger();
var host = new McpInstrumentHost("ada", ledger, Instrument.Add());
var client = McpInstrumentClient.InProcess(host);

await client.InitializeAsync();                  // initialize, then notifications/initialized
var tools = await client.ListToolsAsync();       // add: description, inputSchema, deterministic = true
var answer = await client.CallToolAsync("add", new JsonObject { ["a"] = 2, ["b"] = 3 });
// answer.Result is 5; answer.LedgerSequence and answer.LedgerHash name the entry the call appended
```

`tools/list` gives each instrument as a tool:

```json
{"name":"add","description":"Adds two numbers: returns a + b.",
 "inputSchema":{"type":"object","properties":{"a":{"type":"number"},"b":{"type":"number"}},"required":["a","b"]},
 "deterministic":true,
 "annotations":{"readOnlyHint":true,"idempotentHint":true,"openWorldHint":false}}
```

`instruments.echo` is listed with `"inputSchema":{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}`.

`deterministic` is Creatura's own property; the standard MCP annotations say the same thing in MCP's words for clients
that do not know it.

`tools/call` answers with the output as text (a string as itself, anything else as canonical JSON:
`instruments.echo` with `{"text":"alpha"}` answers `"content":[{"type":"text","text":"alpha"}]`, byte for byte the same
whatever the request id), the output under `structuredContent.result`, and the ledger entry it
appended under `_meta["creatura/ledger"]` (`sequence`, `hash`, `previousHash`). The entry is appended before the
answer is sent, so a creature never holds a result the ledger does not. Inputs the schema refuses, or an instrument that
fails, give a tool error (`isError: true`) and record nothing; an unknown tool is a JSON-RPC error (-32602).

The host speaks the protocol only: authentication, authorization and transport security are the transport's, and
this design does not change them.

## How a creature invokes one: the instrument middleware

`InstrumentMiddleware` is the layer a creature's invocations pass through. `InvokeAsync(instrument, arguments)` sends
each one over MCP to the host (initializing the session on first use); the host records the use before answering, so
the answer the creature gets is already on the ledger. An invocation the host refuses or that fails throws
`InstrumentInvocationException` and records nothing.

```csharp
var middleware = InstrumentMiddleware.For(new McpInstrumentHost("ada", ledger, Instrument.Echo()));
await middleware.InvokeAsync("instruments.echo", new JsonObject { ["text"] = "alpha" });
// ledger.Newest: Type = InstrumentUse, Instrument = "instruments.echo", Arguments = {"text":"alpha"}, Outcome = "alpha"
```

## How the ledger records the evidence

`InstrumentLedger` is append-only and hash-chained. Each `InstrumentEntry` holds:

| field | what |
|---|---|
| `Sequence` | 1, 2, 3, … |
| `Creature` | the creature the host serves |
| `Type` | `InstrumentUse` |
| `Instrument` | the tool's name |
| `Arguments` | the arguments, canonical JSON (properties sorted by name, no whitespace) |
| `Outcome` | the result as text: a string as itself, anything else as canonical JSON |
| `PreviousHash` | the hash of the entry before it; 64 zeros (`InstrumentLedger.Genesis`) for the first |
| `Hash` | SHA-256 (hex) over the sequence, type, creature, instrument, arguments, outcome and previous hash |

`InstrumentLedger.Head` is the last entry's hash and `InstrumentLedger.Newest` the last entry. Arguments are canonical, so `{"b":3,"a":2}` and `{"a":2,"b":3}` are the
same evidence. Numbers are kept as they were written: `2` and `2.0` are recorded as written.

**Repeatability.** Calling `add` with `{a: 2, b: 3}` twice gives `5` twice and two entries with the same instrument,
arguments and outcome; their hashes differ because each links to a different predecessor. Running the instrument on an
entry's `Arguments` gives its `Outcome` again, which is how a reader repeats the evidence.

**Tamper evidence.** `InstrumentLedger.VerifyLink(entry, next)` is true only when the entry's fields still give its
`Hash` and that hash is `next.PreviousHash`. Change an entry's outcome and its fields no longer give its hash; change
its hash and the next entry's `PreviousHash` no longer matches it: either way the link fails, at that entry.
`InstrumentLedger.Verify(entries)` returns the index of the first entry that fails, or null for a whole chain.

**Keeping it.** `ToJsonLines` writes one canonical entry per line; `FromJsonLines` reads them back and refuses a chain
that does not verify, so a file edited by hand is caught on load.

This ledger is separate from the cells' signed work ledger ([design-cells.md](design-cells.md)): it records instrument
uses and changes nothing in the work ledger's trust model, owner keys or entry format.

## Out of scope

Non-deterministic instruments and instruments with side effects (network, file system outside the sandbox); changes
to MCP authentication, authorization or transport security.
