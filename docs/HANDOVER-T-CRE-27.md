# Handover: T-CRE-27 — designs run under a charter (#136)

## What ships

A design can now run under an agent charter (docs/AGENT-DEFINITION.md), and the charter is enforced in every loop:

- `creatura run --charter <path>` reads a charter JSON file, prints `charter {id} v{n} sha256 {hash}` after the
  run's header, and runs the design under it. A missing or unreadable file, an invalid charter, or a charter given
  to a plain agent (a control) exits with code **2** before the run starts.
- The run's **first note** is the same charter line, `charter {id} v{n} sha256 {hash}`.
- A tool the charter does not grant is not offered, and when the seat names it anyway the control layer refuses it
  and writes a **NotGranted row**: `Kind = Blocked`, the tool id as the action, the detail
  `refused: not granted by this agent's charter [charter {id} v{n}]`. The layer writes this row itself, whatever
  frame the regulator renders, so all six loops leave the same row. The seat's history line reads
  `{tool} → refused: not granted by this agent's charter`.
- Every row of a chartered run carries the charter tag, the rows a regulator writes through
  `RegulatorContext.Row` included.

Without a charter nothing changes: no note, no tag, and the frame renders every refusal as before, so the golden
traces and `AgentCharterTests` hold unchanged.

## API

| Member | What it is |
| --- | --- |
| `ReferenceLoop(..., AgentCharter? charter = null)` | the charter as the last argument; handed as the same object to the `ControlLayer`; `ReferenceLoop.Charter` |
| `AgentBuild(..., AgentCharter? Charter = null)` | passed by all six catalog loops; a plain agent refuses it |
| `AgentCatalog.Factory(..., AgentCharter? charter = null)` | a factory with the charter bound |
| `RegulatorContext.Charter` | the layer's charter; `RegulatorContext.Row` appends its tag |
| `charter.Tag` | `charter {id} v{n}` (extension property, `CharterTags`) |
| `charter.Note` | `charter {id} v{n} sha256 {hash}` (extension property) |
| `row.Tag` | the charter tag a `TraceEvent` was written under, or null (extension property) |
| `row.NotGranted` | true for the layer's NotGranted refusal row (extension property) |

`Tag` lives on extension properties because `AgentCharter` and `TraceEvent` keep their shape: the tag is read from
the row's detail, where `TraceText.WithCharter` has always put it.

## Files

| File | Change |
| --- | --- |
| `src/Creatura/Core/ReferenceLoop.cs` | `charter` parameter, first note, charter to the layer, not-granted history line |
| `src/Creatura/Core/ControlLayer.cs` | the layer writes the NotGranted row itself; `CharterTags` |
| `src/Creatura/Core/Regulator.cs` | `RegulatorContext.Charter`; `Row` tags rows |
| `src/Creatura.Worlds/AgentCatalog.cs` | `AgentBuild.Charter`, passed by the six loops, refused by controls |
| `src/Creatura.Cli/RunCommand.cs` | `--charter`, the charter line, exit 2 on a bad file |
| `tests/Creatura.Cells.Tests/RunCharterTests.cs` | the acceptance checks below |
| `docs/AGENT-DEFINITION.md` | tags, the first note, `--charter`, NotGranted rows |

## Tests

`tests/Creatura.Cells.Tests/RunCharterTests.cs`:

1. `ReferenceLoop_WithCharter_EmitsCharterFirstNote`: the first note is `charter {id} v{n} sha256 {hash}`.
2. `ReferenceLoop_PassesCharterToControlLayer`: the layer the regulator sees holds the same charter object.
3. `AgentCatalog_AllSixLoops_UseAgentBuildCharter`: each of the six loops holds `AgentBuild.Charter`; a control refuses it.
4. `ControlLayer_Admit_UngrantedTool_WritesNotGrantedRowWithTag`: the refusal row is NotGranted and its `Tag` is `charter.Tag`.
5. `RegulatorContext_Row_TagsCharterRows`: a row written through `RegulatorContext.Row`, and every other row, carries `charter.Tag`.
6. `RunCommand_ValidCharter_PrintsCharterLine`: `creatura run --charter` prints the charter line and exits 0.
7. `RunCommand_BadCharterFile_Exits2`: a missing file, a directory, an invalid charter and a control all exit 2.

Also: `EveryLoop_RefusesAnUngrantedTool_WithATaggedNotGrantedRow` runs all six loops with a seat that names an
ungranted tool, and `ReferenceLoop_WithoutCharter_LeavesTheNotesAndRowsAsTheyWere` holds the no-charter run.

```bash
dotnet test tests/Creatura.Cells.Tests/Creatura.Cells.Tests.csproj --filter "FullyQualifiedName~RunCharterTests"
```

## Not changed

- The golden expectation files and `AgentCharterTests` are untouched and pass.
- No changes to `WebConsoleTests`, `UxCommandTests` or `Creatura.Worlds.Web.Tests`.
- `--charter` is the only new flag. The sample charter in the tests is fictional; no pricing, business model or
  customer data is added.
