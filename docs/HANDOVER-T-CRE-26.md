# Handover: T-CRE-26 — a limited or owner-stopped run ends (#138)

## What ships

Creatura runs can now be bounded and stopped by their owner:

- `creatura run --max-usd <n>` stops the run before a model call that would take its spend over `n` USD.
- `creatura run --max-tokens <n>` stops it before a call that would take prompt plus completion tokens over `n`.
- `creatura run --stop-dir <dir>` watches `<dir>/stop.json` while the run is in progress.
- `creatura stop <dir>` writes the marker (`--reason`, `--owner`); `--clear` removes it.
- A run stopped by any of these records one `control/halt` trace row and a `halt:` note and exits with code **3**.
  A run that finishes normally, goal reached or not, still exits 0; a usage error exits 2.

With no limit flag and no stop marker, behaviour is unchanged.

## How the loop learns

`IAgentExtension` gained `bool Halt(TickContext context)` (default `false`) and `ExtensionSet.Halt` asks the
extensions in order. `ReferenceLoop` checks it twice per tick:

1. at the tick's start, before the regulator's work, and
2. after the seat has been asked, before the decision row or any action.

The first true answer writes `RunHaltExtension`'s halt to the trace (`Level = "control"`, `Action = "halt"`) and
to the notes (`halt: run stopped by a limit or an owner stop`) exactly once, then the loop breaks.

`ModelClient.Halted` is sticky: `MarkHalted` keeps the first reason, and every refusal caused by an owner stop
or a crossed limit sets it. `RunHaltExtension` (in `Creatura.Seats`) reads the stop directory on every check,
marks the client halted when a marker is present, and reports the client's halt to the loop. Because the reason
is kept, the CLI's `halted:` line names the stop or the limit that ended the run.

Costs are still quoted before a call, so a limited run never sends a request that would cross its ceiling; the
meter only moves on calls that were actually sent. `creatura run` prints `limits:` and `spent:` lines whenever a
ceiling was set.

## Files

| File | Change |
| --- | --- |
| `src/Creatura/Core/Extensions.cs` | `IAgentExtension.Halt`, `ExtensionSet.Halt` |
| `src/Creatura/Core/ReferenceLoop.cs` | halt checks at tick start and after the seat; one row and note |
| `src/Creatura.Seats/ModelClient.cs` | sticky `Halted`/`HaltReason`/`MarkHalted`; settable `Limit` and `StopPath`; `RunHaltExtension` |
| `src/Creatura.Cli/RunCommand.cs` | `--max-usd`, `--max-tokens`, `--stop-dir`; exit code 3; `creatura stop` |
| `src/Creatura.Cli/Program.cs` | routes `stop` and lists it in the help |
| `tests/Creatura.Cells.Tests/RunHaltTests.cs` | the six acceptance checks below |
| `docs/RUN-LIMITS.md` | the CLI flags, exit code 3, sticky halt and `stop` command |

## Tests

`tests/Creatura.Cells.Tests/RunHaltTests.cs` proves every acceptance criterion:

1. A fake extension halts on the second check: `Halt` is called at tick start and again after the seat, one
   `control/halt` row and one note are written, and the run ends at tick 1.
2. `ModelClient.Halted` is set by an owner-stop refusal, stays true after the marker is deleted, and
   `RunHaltExtension.Halt` keeps reporting it.
3. `--max-usd` with a stub that spends the ceiling on its first call stops the second call, prints
   `limits:`/`spent:`/`halted:`, and exits 3.
4. `--max-tokens` does the same at a token ceiling.
5. `--stop-dir` with a marker written during the model call is detected after the seat, records the halt, and
   exits 3.
6. `creatura stop` writes the given reason and owner, a watching run stops with code 3, `--clear` removes the
   marker, and the next run exits 0.

Run them with:

```bash
dotnet test tests/Creatura.Cells.Tests/Creatura.Cells.Tests.csproj --filter "FullyQualifiedName~RunHaltTests"
```

The full check is `dotnet test Creatura.slnx`.

## Not changed

- No behaviour changes when no limit flag or stop marker is present.
- No files under `tests/Creatura.Tests` and no `Creatura.Tests` goldens are touched.
- No pricing, business model or customer data is added; the stop file holds only a reason, an owner name and a
  timestamp, and keys remain environment-variable names.
