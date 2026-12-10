# Agent definition: the charter

An **agent charter** (`Creatura.AgentCharter`, `src/Creatura/Core/AgentCharter.cs`) is a versioned definition of
one agent: what it is for, what it does and never does, which tools it is granted, its budget and its quality bar.
The control layer enforces the granted tools; the rest is declared, hashed and carried with the agent. Issue #136.

## Fields

A charter is read from a JSON object with camelCase property names.

| JSON field     | Property       | Type            | Meaning |
|----------------|----------------|-----------------|---------|
| `id`           | `Id`           | string, required | The agent's stable name: 1 to 64 ASCII letters, digits, `.`, `_` or `-`. It is written into trace rows as it is, so nothing else is allowed. |
| `version`      | `Version`      | integer ≥ 1, required | The version of this definition. Content under a version never changes (see below). |
| `purpose`      | `Purpose`      | string          | What the agent is for, in one sentence. |
| `does`         | `Does`         | list of strings | What the agent does, in words. |
| `neverDoes`    | `NeverDoes`    | list of strings | What the agent never does, in words or as tool ids. A charter that lists the same entry in `grantedTools` and `neverDoes` is refused when it is read. |
| `grantedTools` | `GrantedTools` | list of tool ids | The only tools the agent may see and call. Every other tool is not granted. |
| `budget`       | `Budget`       | integer ≥ 0     | The attempts the definition allows a round. Declared and hashed; the layer's own budget rules are unchanged. |
| `quality`      | `Quality`      | string          | The quality bar the agent's work is held to. Declared and hashed. |

Missing optional fields read as empty (`""`, `[]`, `0`). A list that is not a list of strings, a missing or unsafe
id, a missing or non-positive version, or a budget that is present but not a whole number from 0 to 2147483647 (a
string such as `"4"`, a fraction, a negative or out-of-range number) is refused with `AgentCharterException`.

The same rules hold for a charter built in code (`new AgentCharter { ... }`): `AgentCharter.Validate()` checks the
id, the version, the budget and the grant/never-does overlap, and `Parse`, `AgentCharterRegistry.Add` and the
`ControlLayer` constructor all call it, so no charter the layer uses skips them. The lists are copied when the
charter is built, so changing the array or list it was built from does not change the charter, its grants or its
hash.

## Content hash

`ContentSha256` is the lowercase hex SHA-256 of the charter's **canonical bytes** (`CanonicalBytes()`):

- compact UTF-8 JSON, no whitespace;
- the properties always in the order `id`, `version`, `purpose`, `does`, `neverDoes`, `grantedTools`, `budget`, `quality`, all of them present;
- the lists in the order the source gives them (the order is part of the content);
- strings escaped as `System.Text.Json`'s `Utf8JsonWriter` does by default.

So whitespace and property order in the source file do not move the hash; any change to any field, the id and
version included, does.

## Versions are immutable

`AgentCharterRegistry` holds the charters loaded so far, keyed by id and version.

- Loading content whose id and version are new registers it.
- Loading the same content again (same `ContentSha256`) returns the charter already held.
- Loading **different content under an id and version already held is refused**: `Load` throws
  `AgentCharterException` naming the id, the version and the held hash, and the first content stays registered
  unchanged. Changed content needs a new version.

## What the control layer does with it

`ControlLayer` takes an optional `charter:` argument.

- **Offer** takes every tool the charter does not grant out of the offer, after the quarantine and after any shaping.
- **Admit** refuses a tool the charter does not grant as `RefusalReason.NotGranted`, before the quarantine and
  visibility checks. The refusal spends budget like every other refusal; the row's detail is
  `refused: not granted by this agent's charter`, and the seat reads
  `REFUSED: {tool} is not available (not granted by this agent's charter). ...`.
- **Trace**: every row the layer records carries the charter as a suffix on its detail,
  ` [charter {id} v{version}]` (`TraceText.WithCharter`).

A tool the charter does not grant is refused in the layer's own words whatever frame renders the other rows, so
every loop, the designs' regulators included, leaves the same **NotGranted row**: `Kind = Blocked`, the tool id as
the action, the detail `refused: not granted by this agent's charter [charter {id} v{version}]`. `row.NotGranted` is
true for that row.

## Charter tags

`CharterTags` (in `ControlLayer.cs`) adds two extension properties:

- `charter.Tag` is `charter {id} v{version}`, the text every row written under the charter carries in brackets.
- `row.Tag` is the tag a `TraceEvent` was written under, read back from its detail; null for a row written without
  a charter.

Rows a regulator writes through `RegulatorContext.Row` carry the tag as well (`RegulatorContext.Charter` is the
layer's charter), so under a charter every row of a run says which definition it was written under.

## Running a design under a charter

`ReferenceLoop` takes the charter as its last argument (`charter:`), validates it and hands the same object to its
`ControlLayer`. The run's **first note** is the charter line, before the regulator's own header:

```
charter {id} v{version} sha256 {ContentSha256}
```

`AgentBuild` carries an optional `Charter`; all six loops in `AgentCatalog` (`levin`, `bach`, `hybrid`, `peterson`,
`orienting`, `adversary`) pass it to their `ReferenceLoop`. A plain agent (a control) cannot enforce a charter and
refuses one with `ArgumentException`, as it refuses a layer or a store.

From the command line:

```bash
creatura run --design bach --world restore --charter restorer.json
```

`--charter <path>` reads the charter JSON file, prints the charter line (`charter {id} v{version} sha256 {hash}`)
after the run's header, and runs the design under it: ungranted tools are not offered and are refused with a
NotGranted row, and every trace row ends in ` [charter {id} v{version}]`. A file that is missing or cannot be read,
a file that is not a valid charter, or a charter given to a plain agent is a usage error: the run does not start
and the command exits **2**.

Without a charter nothing changes: every tool is granted and every row is written exactly as before, which the
golden traces and `AgentCharterTests` hold.
