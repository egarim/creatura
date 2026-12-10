# Run limits and owner stops

A run can be given a ceiling before it starts, and an owner can stop it with a reason that outlives the process.
Both live in `Creatura.Seats` and are enforced by `ModelClient.ChatAsync` before a request is sent, and reported
to the loop by `RunHaltExtension`.

## On the command line

`creatura run` takes the ceiling and the stop directory directly:

```bash
creatura run --design bach --world restore --seat model:deepseek-chat --max-usd 1.00
creatura run --design bach --world restore --seat model:deepseek-chat --max-tokens 100000
creatura run --design bach --world restore --stop-dir runs/case-1
```

- `--max-usd <n>` stops the run before a call that would take its spend over `n` USD.
- `--max-tokens <n>` stops the run before a call that would take prompt plus completion tokens over `n`.
- `--stop-dir <dir>` watches `<dir>/stop.json`; the marker may be written before the run or while it is running.
- With no limit flag and no stop marker the run behaves exactly as it did before.
- A run stopped this way writes a `control/halt` trace row and a `halt:` note, prints its `limits:` and `spent:`
  lines when a ceiling was set plus a `halted:` line, and **exits with code 3**. A run that simply finishes, with
  or without reaching the goal, still exits 0; a usage error exits 2.

## The limit

`RunLimit` holds either or both limits:

```csharp
var limit = new RunLimit(maxUsd: 1.00m, maxTokens: 500);
```

- `maxUsd` caps the money the run may spend.
- `maxTokens` caps prompt plus completion tokens the run may consume.
- `null` (or an omitted argument) is no limit. A negative limit is refused when it is constructed.

`RunMeter` holds what the run has spent:

```csharp
var meter = new RunMeter();   // 0 USD, 0 tokens
meter.RecordUsage(1.50m, 340);
// meter.Usd == 1.50, meter.Tokens == 340
```

`ModelClient` records every returned call in its meter. A successful call uses the provider's reported
prompt and completion tokens and the endpoint's `InputPerMillion` / `OutputPerMillion` prices; a successful call
that reports no tokens falls back to the quote. Set `ModelClient.Limit` to enforce a ceiling and
`ModelClient.Meter` to share one meter between clients:

```csharp
var client = new ModelClient { Limit = limit };
```

## What "quote before sending" means

For each call the client estimates the prompt at four characters of message content per token, then prices
that estimate plus the call's `maxTokens` with the endpoint's prices. Before the transport is called it refuses
the call when:

- the meter plus the quote would exceed `maxUsd`;
- the meter plus the estimated prompt plus `maxTokens` would exceed `maxTokens`, or
- `maxUsd` is set but the endpoint has no published price (`InputPerMillion` or `OutputPerMillion` is null).

A refusal is a failed `ModelReply` with status 0 and an error starting `run limit:`; the transport is never
called and the refusal is not retried. The provider's normal retry rule (one retry for a dropped connection,
401, 408, 429 or 5xx) is unchanged for calls that are sent.

## The owner stop

`OwnerStop` is persisted as `stop.json`, so the reason survives the process that wrote it:

```csharp
OwnerStop.Write(runDirectory, "maintenance", "ada", DateTimeOffset.UtcNow);
```

The file is JSON:

```json
{
  "reason": "maintenance",
  "owner": "ada",
  "timestamp": "2026-12-07T12:30:00+02:00"
}
```

Point a client at the stop directory (or at the file itself) and every call reads it first:

```csharp
var client = new ModelClient { StopPath = runDirectory };
```

While `stop.json` exists the client refuses with `run stopped by owner 'ada' ...: maintenance`, before the
transport is called. Delete the file to resume the run. A malformed stop file also refuses the call, rather
than letting a run continue past a stop that cannot be read.

`ModelClient.Halted` is sticky: once a call has been refused by a stop or a limit, every later check reports
halted even if the marker is removed or the client is reused. `RunHaltExtension` reads the stop directory on
every check, so a marker written between calls is seen even before the next call, and reports the halt to
`ReferenceLoop`, which asks it at the tick's start and again after the seat.

### The `stop` command

`creatura stop` writes or removes the marker for a run directory (or a `stop.json` path):

```bash
creatura stop runs/case-1 --reason maintenance --owner ada
creatura stop runs/case-1 --clear
```

- `--reason <text>` is what the run's notes and refusal say; the default is `stopped by owner`.
- `--owner <name>` names who stopped it; the default is `owner`.
- `--clear` removes `stop.json` instead of writing it, so the next run does not stop.
- The file is written with `DateTimeOffset.UtcNow` as its timestamp. Exit codes: 0 written or cleared, 2 a usage error.

## Scope

These limits apply to `ModelClient.ChatAsync` and the loop's `RunHaltExtension`. They do not change the
transports, their normal retry behaviour, or the web-world demo and its stub transports. Prices are the
endpoints' public list prices or a test's own fixture; no customer data or secrets belong in a limit, a stop
file, or this document.
