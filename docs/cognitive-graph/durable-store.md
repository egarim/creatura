# The cognitive graph: the durable store

Everything here is in `src/Creatura.Graph` (`DurableGraphStore.cs`, `Contribution.cs`), namespace `Creatura.Graph`,
package-free. [The data model](data-model.md) describes the knowledge itself; this describes how it survives a
restart and who it came from.

`InMemoryGraphStore` is rebuilt for every run, which is what an experiment wants. A graph that people contribute to
has to outlive the process, and has to remember who contributed what and on which terms. `DurableGraphStore` is the
in-memory store with a journal behind it: every write the access policy admitted is appended to a JSON-lines file, and
the file is replayed when the store is opened. No database is chosen (issue #109); the contract is still `IGraphStore`.

```csharp
using var store = new DurableGraphStore("data/graph.jsonl", GraphSchema.Benchmark());
var alice = store.Open(new GraphCaller("alice"));

alice.Put(new GraphNode("place:harbour", "Place", GraphCategory.Environmental),
    new Contribution("c-1", "alice")
    {
        SourceMessage = "The harbour opens at six.",
        Consent = true,
        PermittedUses = ["answer-questions"],
    });

store.Open(new GraphCaller("bob")).Review("c-1", ContributionApproval.Approved);
```

## Contributions

A `Contribution` records who gave a piece of knowledge to the graph and on what terms. One node or relationship may
have many: two people telling the graph the same thing are two contributions to one node.

| Field            | Meaning                                                                                      |
|------------------|----------------------------------------------------------------------------------------------|
| `id`             | The contribution's own id. Unique per piece of knowledge.                                    |
| `contributor`    | Who gave it. Always the agent of the caller who recorded it.                                 |
| `knowledge`      | The node or relationship id it is to. Filled in by the store when it comes with a write.     |
| `sourceMessage`  | The message it was given in, redacted on the way in like any other free text.               |
| `mediaReference` | A file name, URI or ledger entry it was given in, when it was not a message. Refused if redaction would change it. |
| `consent`        | Whether the contributor agreed to it being kept.                                             |
| `permittedUses`  | What the contributor agreed it may be used for, e.g. `answer-questions`. Open strings.       |
| `approval`       | `Pending`, `Approved` or `Disputed`.                                                         |
| `reviewedBy`     | Who last approved or disputed it.                                                            |
| `at`             | When it was recorded.                                                                        |

A contribution is refused, and nothing at all is written, when it has no contributor, no source message and no media
reference, no consent, or no permitted use, or when its id, contributor or any permitted use is shaped like a
credential. A media reference is refused on a stricter rule: one that redaction would change is refused outright,
whether or not it matches a known credential shape (a signed URI or a ledger entry can carry a token the redactor
catches and the credential-shape check does not). A reference is a pointer, not free text — scrubbing it would leave a
value that points at nothing — so it is refused rather than rewritten. Knowledge kept without consent is the one thing a
durable graph must never hold, and consent to nothing in particular is not consent.

### Knowledge comes in only with a contribution, from its contributor

The durable store enforces that invariant rather than hoping for it:

- **No knowledge without a contribution.** `Put(GraphNode)` and `Put(GraphEdge)` without a contribution are refused
  (`DurableGraphStore.Uncontributed`), through the session and through `IGraphStore.Open` alike, and nothing is written.
  `IGraphStore.Import` is refused for every node and edge in the snapshot, because a snapshot carries knowledge without
  the contributions behind it; knowledge comes into a durable store one contributed write at a time. There is no other
  ingestion path.
- **The contributor is the caller.** A contribution's `contributor` must equal the session caller's `agent`, or the
  write is refused before the access policy is consulted. A caller cannot claim consent on somebody else's behalf, and
  cannot get round the self-review rule by naming somebody else as the contributor and then approving it. There is no
  relay path: a contribution that somebody passes on for another person has to be recorded by a session opened as that
  person, which is the job of whatever authenticates callers (out of scope here).

### Approval states

Every contribution is recorded as `Pending`, whatever it says: a contribution that arrived approved would have approved
itself. Anybody who may revise the knowledge may then `Review` it to `Approved` or `Disputed` (or back to `Pending`),
except the contributor — nobody approves their own contribution, for the same reason no agent verifies its own claim.
A disputed contribution is kept, because a dispute is a finding too.

Contributions are read through a session (`Contributions(knowledgeId)`, `Contribution(id[, knowledgeId])`) and only by a
caller that may read the knowledge they are to, so the access policy covers them as it covers everything else. Writing
them is covered the same way, and in this order: what the caller sent is checked first (the knowledge it names, source,
consent, permitted uses, secrets); then whether the caller may read and revise the knowledge, with one refusal whatever
the contribution's id; and only then whether the id is taken. Ids are unique per piece of knowledge rather than per store,
so the same id on two pieces of knowledge is two contributions, and a caller can never learn whether an id exists on
knowledge it may not read. When a caller may read two contributions under one id, `Contribution` and `Review` take the
knowledge id to say which.

## The journal

One JSON object per line, UTF-8, `\n`-terminated, in the snapshot's own conventions: camelCase names, enums by name,
nulls left out. Every line has a `kind` and an `at` (the moment the write was first made) and a `caller`
(`agent`, `tenant`, `workspace`); the rest depends on the kind.

| `kind`         | Fields                                    | Write                                   |
|----------------|-------------------------------------------|-----------------------------------------|
| `put-node`     | `node`, `contribution`                    | `Put(GraphNode, Contribution)`          |
| `put-edge`     | `edge`, `contribution`                    | `Put(GraphEdge, Contribution)`          |
| `verify`       | `id`, `evidence`, `verifier`              | `Verify`                                |
| `outcome`      | `id`, `held`                              | `RecordOutcome`                         |
| `supersede`    | `id`, `byId`                              | `Supersede`                             |
| `delete`       | `id`, `reason`                            | `Delete`                                |
| `contribution` | `contribution`                            | `Contribute`, `Review`                  |

```json
{"kind":"put-node","at":"2026-01-05T09:00:00+00:00","caller":{"agent":"alice","tenant":"default","workspace":"default"},"node":{"id":"place:harbour","entityType":"Place","category":"Environmental"},"contribution":{"id":"c-1","contributor":"alice","knowledge":"place:harbour","sourceMessage":"The harbour opens at six.","consent":true,"permittedUses":["answer-questions"],"approval":"Pending","at":"2026-01-05T09:00:00+00:00"}}
{"kind":"contribution","at":"2026-01-05T10:00:00+00:00","caller":{"agent":"bob","tenant":"default","workspace":"default"},"contribution":{"id":"c-1","contributor":"alice","knowledge":"place:harbour","sourceMessage":"The harbour opens at six.","consent":true,"permittedUses":["answer-questions"],"approval":"Approved","reviewedBy":"bob","at":"2026-01-05T09:00:00+00:00"}}
```

A write that adds or revises knowledge always comes with a contribution and is one line, so a crash cannot keep the knowledge without the terms it was given
on, or the other way round. A `contribution` line always carries the whole contribution in its new state.

Only writes the policy admitted are journaled; a refused write leaves the file untouched. Free text is redacted before
it is written, so the journal holds what the store holds and never a secret the store would have scrubbed. A `verify`
whose `verifier` is shaped like a credential, or holds anything redaction would scrub, is refused rather than redacted:
the verifier is a name the self-verification rule matches on, as an id is. A contribution's `mediaReference` is held to
the same rule for the same reason: a reference redaction would change no longer points at the media, so the
contribution is refused and no line is written. Each line is flushed to disk before the write returns.

## Replay on open

Opening a `DurableGraphStore` reads the journal from the top and applies every line to a fresh in-memory store, as the
caller and at the moment recorded on it, so revisions, contradictions, tombstones and the audit come back as they were.
Contributions are keyed by `knowledge` and `id`, and a later line replaces an earlier one, so a contribution reviewed
three times is one contribution in its latest state.

A line that carries a contribution is replayed through the same checks as the write that made it, not merely stored. A
`put-node` or `put-edge` line without a contribution is refused, as is an `import` line. A contribution on a `put-node`
or `put-edge` line, or a new one on a `contribution` line, must be to the knowledge the line names, pass the source,
consent, permitted-use and secret checks, name the line's caller as its contributor, be written by a caller who may
revise that knowledge, and still be `Pending` with no reviewer. A `contribution` line for a contribution already held is a review:
the caller must be allowed to revise the knowledge and must not be the contributor, `reviewedBy` must be that caller (or
absent for `Pending`), the approval must change, and nothing but the approval may differ from what is held.

Every line is replayed through the write path, redaction included: node and edge summaries, attributes and evidence,
`verify` evidence and `delete` reasons are scrubbed exactly as the original write would have scrubbed them, and a
`verify` line with a secret as its verifier is refused. A contribution whose `mediaReference` holds anything redaction
would scrub is refused on replay too, on the same rule as a fresh write. A secret written into the journal by hand
therefore never reaches the in-memory graph, its reads or an export.

- **Idempotent.** Replay reads the file and does not write it, so opening one journal any number of times gives the
  same graph and the same contributions, none of them twice. Recording a contribution under an id the store already
  holds is refused.
- **A torn tail is repaired.** A last line without its newline is what a crash in the middle of an append leaves. If it
  parses it is kept and finished with a newline; if not, it is cut off. This is the only time opening writes the file.
- **Anything else that does not replay is an error.** A line that is not JSON, names an unknown kind, or is refused on
  replay (because the store was opened with a different schema or policy than the one that wrote it, or because the
  line holds a write or a contribution the store would have refused, as a hand-edited journal might) throws
  `InvalidDataException` with the file and line number. A journal that replays to a different graph than the one that
  wrote it has lost knowledge, and saying so is better than carrying on.

## Limits

- The journal is append-only and never compacted. A deletion is a tombstone in memory and a `delete` line on disk; the
  earlier lines that held the content stay in the file. Where a deletion has to remove the bytes, the file has to be
  rewritten, which this store does not do.
- One store owns a journal at a time. Writes within a store are serialized, but nothing coordinates two stores, or two
  processes, appending to the same file.
- Authentication and access control for the file itself are out of scope: whoever can read the file can read the graph.
  The access policy governs sessions, not the disk.

## Test data is fictional

Every name, message, media reference and journal line in the tests and in this document is invented. A durable store
is exactly where real data would end up by accident, so the rule is the repository's (R-PUBLIC1, R-CUST1): no real
person, customer, message or secret goes into a fixture, a test journal or a demo — use invented names and
`SecretCanary` for secrets.
