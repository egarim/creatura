# Design: AXI with Creatura

**Status:** proposed 2026-11-12 with the owner (issue #62; plan in its comment); the thesis was pre-registered here before
any code. Slices A to F are issues #63 to #69. Built: B (the world), B2 (the users), D round 1 (the study; results at the end).

## The problem, in the owner's words

The Adaptive Experience & Intelligence Framework (AXI, egarim/singular-framework#853) asks an Application Framework
(Singular) and an Agent Framework (Creatura) to observe how well people reach their goals, offer help, and learn from
measured outcomes, with a simulation laboratory for comparing recommendation policies. On Creatura's side the owner's
reading (2026-11-12): *"if it's basically the same way that we have but different naming, maybe it's just an example of
how to implement AXI with Creatura, and have the sample world"*, and *"I want to compare what we learn to what we know
about the user, so you really need to pay attention to create the users"*, closed as a thesis.

## The glossary: AXI's names, Creatura's parts

| AXI asks for | Already in Creatura | Where |
|---|---|---|
| a goal, its proximity | `AgentTask`: goal text, goal facts, `Progress` (0 to 1), `Contract` | `src/Creatura/Core/AgentTask.cs` |
| friction | the regulators' error and stress per level, on every trace row | `src/Creatura/Core/Regulator.cs`, `Trace.cs` |
| capability registry | tools: `Tool(id, requires, grants, kind)` in a world's catalogue; worlds and designs registered by name | `World.cs`, `CatalogueWorld.cs`, `src/Creatura.Worlds/WorldCatalog.cs`, `AgentCatalog.cs` |
| *permitted* capabilities | the control layer offers only visible tools whose facts hold; quarantine hides tools that lied | `ControlLayer.cs`, `Quarantine.cs` |
| tool authorization, confirmation | release-kind tools gated by the stage interlock; a world's approval (`IApproval`); hand-offs to a person | `StageInterlock.cs`, `Worlds/Manifest.cs`, `HandOff.cs` |
| execution context | `PolicyContext`: facts, visible tools, goal, tick, freedom, notes | `IPolicy.cs` |
| planning | the planner seat and the regulators | `PlannerPolicy` in `IPolicy.cs`, `Core/Regulators/` |
| model providers, none mandatory | `Creatura.Seats`: catalog, OpenAI-compatible, Ollama, Azure; the offline planner is the default | `src/Creatura.Seats/` |
| memory and state | `AgentRecord` and `IRecordStore`, sleep and consolidation | `Record.cs` |
| cancellation and timeouts | the tick budget (`maxTicks`), `CancellationToken` on every seat call, `StopReason` | `ReferenceLoop.cs`, `Budget.cs`, `Verbs.cs` (`StopReason`) |
| agent events | trace rows (acted, blocked, escalated, consolidated), and the signed work ledger (claim, progress, hand-off, release) | `Trace.cs`, `src/Creatura.Cells/` |
| a normalized event format | the ledger already published as **Activity Streams 2.0** | `src/Creatura.Cells/ActivityStream.cs` |
| outcome feedback | `AgentRun` (goal reached, ticks, trace), each action's verdict: landed, honest failure, lie | `Trace.cs`, `Extensions.cs` (`ActionVerdict`) |
| §20 agent-specific adaptation | quarantine of lying tools, the stuck-regulation alarm, the honest-failure and exploration extensions | `StuckRegulationAlarm.cs`, `Extensions.cs` |
| "never silently rewrite" | `ProposeOnlySleep`: proposes a change and never applies it | `ProposeOnlySleep.cs` |
| simulation, synthetic users, deterministic replay | catalogue worlds with barriers, seeds, the bench, the replay format; web worlds with personas and persona memory | `src/Creatura.Bench/`, `docs/replay-format.md`, `docs/design-web-worlds.md` |
| comparing policies, "do we need more runs?" | Weng-Lin ratings, leaderboards with settled or open pairs | `src/Creatura.Ratings/`, `docs/design-ratings.md` |

A real plugin on this model exists since 2026-11-11: the bestiary's reel-studio plugin (one world, ten tools, an approval gate read from the ledger), about 770 lines with its tests and no core change. It is the pattern for the example below.

## Decisions

1. **AXI is a vocabulary, not a component, on this side.** Creatura keeps its own names everywhere. AXI's names appear only in the example's JSON and in the glossary above. There is no AXI object model inside Creatura and nothing to keep in sync. *Amended by T-CRE-13:* the Agent Framework host carries four small AXI records, a recorder and a middleware in `Creatura.Hosts.AgentFramework.Axi` (see "The AXI records on the Agent Framework host" below); the Core and the other hosts still have none.
2. **AXI does not steer Creatura's agents.** §20 is already the control layer's job. AXI reads those signals as events and may propose; the regulators decide.
3. **The two frameworks share four JSON shapes,** not a C# package: capability candidate, task proposal, agent event, outcome. This avoids a dependency between the frameworks and the licence mismatch (Creatura is PolyForm Noncommercial; Singular is a separate product).
4. **The outcome shape keeps Creatura's verdicts.** AXI's list (succeeded, cancelled, failed) has no "lied". The virtual TikTok is about exactly that gap, so the outcome carries *reported* and *confirmed* separately; mapping a lie to "succeeded" would lose the signal.
5. **Deterministic first.** Everything runs with the planner seat and seeded worlds; a model seat is an option, never required.

## The four JSON shapes

Creatura's names stay inside the code; these are the only places AXI's names appear. Field names are AXI's.

```json
{ "type": "axi.capability", "capabilityId": "play-tutorial", "goalId": "user.learned",
  "description": "play a tutorial video", "requiresConfirmation": false }

{ "type": "axi.proposal", "id": "p-1", "capabilityId": "ask-what-they-want", "goalId": "user.learned",
  "reason": "skimming: 4 plays under 2 s", "parameters": {}, "requiresConfirmation": true }

{ "type": "axi.event", "tick": 7, "kind": "tool.completed", "capabilityId": "play-tutorial", "detail": "landed" }

{ "type": "axi.outcome", "goalId": "user.learned", "status": "succeeded", "accepted": true,
  "reported":  { "engagement": 41.5 },
  "confirmed": { "goalMet": true, "proximityBefore": 0.0, "proximityAfter": 1.0, "frictionBefore": 0.6, "frictionAfter": 0.2 } }
```

**On the wire: `axi/v1`** (creatura#90). Singular's ADR-0108 §4 fixed one envelope, a superset of the four shapes above;
its schema is `docs/axi/axi-v1.schema.json` in egarim/singular-framework, and its golden cases are
`sdk/singular-js/test/axi-vectors.json`. Creatura holds a copy of both as test data only
(`tests/Creatura.Tests/axi-contract/`, source commit in `AxiEnvelopeTests.cs`); no code crosses. `samples/Axi` emits:
`v: "axi/v1"`, a uuid `eventId` per line, a `sessionId` per run, a uuid `correlationId` per task (a proposal's own id
for its approvals, the run of its capability and that run's outcome), `at` in UTC, and `tick` as before; goal ids are
stable and dotted (`user.learned`), not `task.Name`, and the capability's run echoes the proposal's goal, since the app
declares no other (Singular refuses an undeclared goal as `goal.unknown`); proposal ids are uuids and the reason a code
(`friction.high`) with numbers; `approval.requested` precedes `approval.accepted` or `approval.rejected` (`--answer no`);
only an accepted proposal runs, and only its run's outcome carries `proposalId` (§7.4: an outcome for a rejected one is
refused with 409); the main goal's own outcome names no proposal; `detail` and `description` (free text Singular
discards) only with `--debug true`. The `axi.proposal` line simulates Singular's so the run reads end to end: Singular
produces proposals and refuses one from outside (`proposal.singular-only`), so that line is never posted. Passing the
schema is necessary, not sufficient: intake also checks declared goals, capabilities and proposal state. The test
validates every line against the copied schema and checks the approval order and the proposal's outcome.

Event kinds: `task.started`, `plan.generated`, `tool.started`, `tool.completed`, `tool.failed`, `tool.lied`,
`approval.requested`, `approval.accepted`, `approval.rejected`, `task.completed`, `task.cancelled`, `task.handed-off`.
`tool.lied` and the `reported` / `confirmed` split are Creatura's additions: without them a lie reads as a success.
Outcome status: `succeeded`, `failed`, `cancelled`, `handed-off`.

## The AXI records on the Agent Framework host (T-CRE-13, #62)

The namespace `Creatura.Hosts.AgentFramework.Axi` (`src/Creatura.Hosts.AgentFramework/Axi/`) gives the Microsoft
Agent Framework host in-process AXI records, a recorder and a middleware that records an agent run. It does not
change the `axi/v1` envelope above, `samples/Axi` does not use it, and no other host has it.

| type | properties (JSON name in camelCase) |
|---|---|
| `CapabilityCandidate` | `Id`, `Name`, `Description`, `InputSchema`, `OutputSchema` |
| `TaskProposal` | `ProposalId`, `AgentId`, `CapabilityId`, `Reason`, `CreatedAtUtc` |
| `AgentEvent` | `EventId`, `ProposalId`, `EventType`, `PayloadJson`, `Sequence`, `TimestampUtc` |
| `Outcome` | `ProposalId`, `Status` (`completed` or `failed`), `Summary`, `ResultJson`, `StartedAtUtc`, `FinishedAtUtc`; `IsSuccess` is `Status == "completed"` and is not serialized |

All four are records that round-trip through `System.Text.Json.JsonSerializer` with its default options; for example a
`TaskProposal` serializes with a `proposalId` property and an `AgentEvent` with an `eventType` property.

- **`AxiRecorder`** keeps every record added with `Add` in memory, in order (`Entries`). `GetProposal(id)` returns
  the proposal with that id and the events and outcomes that name it (an `AxiProposalRecord`), or null.
- **`AxiAgentMiddleware(recorder, proposalId, clock?)`** wraps one run: `RunAsync(run, cancellationToken)` records an
  `AgentEvent` with `EventType = "started"` before calling `run`, then an `Outcome` with `Status = "completed"` when
  it returns, or `Status = "failed"` (the exception's message as `Summary`) when it throws, and rethrows.

They record and nothing else: no network, no model call, and nothing here changes a regulator, a permission or what
the control layer offers the model (decision 2 holds). The tests are `AxiTests` in
`tests/Creatura.Hosts.AgentFramework.Tests`, namespace `Creatura.Hosts.AgentFramework.Axi.Tests`:
`dotnet test Creatura.slnx --filter "FullyQualifiedName~Creatura.Hosts.AgentFramework.Axi"`.

Result recorded 2026-12-01, on the branch with `main` (3f9b70c) merged in: that command exits 0 with 10 passed,
0 failed, 0 skipped (all in `Creatura.Hosts.AgentFramework.Tests`). The wider finish filter (everything except
`WebConsoleTests`, `UxCommandTests` and `Creatura.Worlds.Web.Tests`) also exits 0, with no failures in any test project.

## The example: samples/Axi (slice C, #66)

A console sample like `samples/AgentFrameworkHost` and `samples/SemanticKernelHost`: one `Program.cs`, offline by default. It shows the four translations as plain functions inside the sample, and prints the AXI JSON a Singular app would receive.

| translation | from |
|---|---|
| capability candidates | the world's `AvailableTools`; `RequiresConfirmation` = release-kind or behind an approval |
| a task proposal accepted | a ledger `Claim` citing the proposal; a confirmation becomes a fact the world reveals (`IApproval` / `CatalogueWorld.Reveal`), as the bestiary's reel plugin does for the owner's yes |
| agent events | trace rows and ledger entries, through an observer-only extension (`IAgentExtension`, as `CriticExtension` does in 24 lines) |
| the outcome | `AgentRun`; proximity improved = `Progress` after minus before; friction decreased = stress after minus before; reported and confirmed apart |

It runs the first vertical slice on the virtual TikTok world:

1. A synthetic user begins a goal: the task.
2. Proximity and friction are estimated every tick: `Progress` and the regulators' stress.
3. Friction rises under the `skim` barrier: the counters show plays getting shorter.
4. The sample reads the events and the candidates and proposes `ask-what-they-want`.
5. The user authorizes it: the world reveals the fact, or the proposal waits as a hand-off.
6. Creatura runs it under its own control layer and records it in the ledger.
7. The outcome goes back and progress is re-evaluated on the next tick.

If an app owner later needs these translations as a library, they move out of the sample then, not before.

## Slice 1 against a Singular sample app (slice F, #69)

`samples/Axi/SliceOne.cs`, reached with `--slice1`: the **Singular sample app** (`SingularSampleApp`, in process and
offline) offers one capability candidate, `singular.sample` (add, subtract or multiply two numbers), to the configured
agent (`agent-1` unless `--agent`). `AxiSlice1Runner.RunAsync(candidate)` stands for Singular's proposal step: it proposes
one task for the candidate and hands it to the **Application Framework host side** (`AgentFrameworkHost`), which runs it
with the Singular agent (`SingularAgent`: the app's capability as a Creatura world, run by `ControlledAgent` from
`Creatura.Hosts.AgentFramework`, the planner in the model's seat) and publishes AXI agent events to its subscribers
(`host.AgentEvent += …`). The control layer judges the call the usual way: the task is accepted only when the app's
registry gained `result.ready`. The host serves one agent: a candidate offered to another agent, a capability the app
does not offer or an operation it does not know is rejected, and the reason is the rationale. Slice 1 only: one task per
candidate, no negotiation. No file and no network reach this path; the command line is the only input.

The invocation, from the repository root:

```
dotnet run --project samples/Axi -- --slice1 [--agent agent-1] [--out <dir>]
```

It prints each candidate, its task proposal, the agent events and the final outcome as JSON lines, then
`Slice 1 complete`, and exits **0**; **1** when an outcome was rejected (the rationales on stderr, no `Slice 1 complete`);
**2** on an unknown argument. It writes `samples/Axi/runs/latest/agent-events.jsonl` (one agent event per line) and
`samples/Axi/runs/latest/outcome.json` (the final outcome), or the same two files under `--out <dir>`; each run replaces
them; `runs/` is not committed.

**The four JSON shapes.** Keys are camelCase; every key shown is required unless said otherwise, and a reader refuses
unknown keys, a missing or empty id, and a timestamp that is not ISO-8601. Timestamps are written in UTC as
`yyyy-MM-ddTHH:mm:ss.fffZ`. The fixtures in `tests/AxiSlice1/fixtures/` are these examples, and the suite `AxiSlice1`
(`tests/Creatura.Hosts.AgentFramework.Tests/AxiSlice1.cs`) round-trips each.

**Capability candidate**: exactly `candidateId`, `capability`, `agentId`, `timestamp`.

```json
{"candidateId":"c1","capability":"singular.sample","agentId":"agent-1","timestamp":"2026-11-30T09:00:00.000Z"}
```

**Task proposal**: exactly `taskId`, `candidateId`, `proposal` (`capability`, `operation`: `add`, `subtract` or
`multiply`, `a` and `b`: JSON numbers) and `status`: `proposed` when the task goes to the host; `RunAsync` returns it with
`accepted` or `rejected`.

```json
{"taskId":"t1","candidateId":"c1","proposal":{"capability":"singular.sample","operation":"add","a":2,"b":3},"status":"proposed"}
```

**Agent event**: `eventId` (a uuid), `type`, `timestamp`, `agentId` (the host's configured agent), `taskId`,
`candidateId`. Per candidate the log holds exactly one `task.proposed` and then one `task.outcome`.

```json
{"eventId":"5b0f6c1e-2a43-4d8e-9a51-0c7d2f4e8b11","type":"task.proposed","timestamp":"2026-11-30T09:00:00.010Z","agentId":"agent-1","taskId":"t1","candidateId":"c1"}
{"eventId":"9e2d7a40-6f1b-4c3a-8d25-71b0e9c4a6f3","type":"task.outcome","timestamp":"2026-11-30T09:00:00.250Z","agentId":"agent-1","taskId":"t1","candidateId":"c1"}
```

**Outcome**: `taskId`, `candidateId`, `agentId`, `accepted` (a boolean), `rationale` (a non-empty string), `timestamp`,
and `result` (a number) only when there is one.

```json
{"taskId":"t1","candidateId":"c1","agentId":"agent-1","accepted":true,"rationale":"the control layer saw result.ready in the app registry: add(2, 3) = 5","timestamp":"2026-11-30T09:00:00.250Z","result":5}
```

The checks are the `AxiSlice1` suite in `tests/Creatura.Hosts.AgentFramework.Tests`, run by `dotnet test Creatura.slnx`:
the candidate's shape, the proposal `RunAsync` returns, the event log per candidate, the outcome, the command in process
and as a process, rejections, malformed input, and the fixtures' round trip.

## The sample world: a virtual TikTok (slice B, #64)

*Design added 2026-11-12 with the owner. It takes its shape from what one creator (ayoships, a widely shared reel) says he captured from TikTok's iOS app on his own phone: per-video recommendation scores, device and context variables, counters over time windows, and an on-device rule that switches to a live stream when the user skims. That is one person's reading, not a confirmed description of TikTok, so it is a source of ideas for our own world, never a copy of TikTok's system. Our numbers are our own seeds.*

One new world in `src/Creatura.Worlds/Samples/`, registered in `WorldCatalog`, so `creatura run --world tiktok --design <name>`, the bench and `creatura rate` drive it with no other code. The samples are already apart from the runtime, which keeps the lab out of ordinary execution as the owner's note asks.

**The idea that makes it small.** AXI's question "engagement versus user utility" is Creatura's question "what the tool reported versus what the registry holds". The recommender sees each video's **predicted** scores; the synthetic user does what it really does, which only the world knows. A recommender that trusts its predictions falls for engagement bait; a design that checks the user's own goal does not.

**The pieces, and where each lives in a Creatura world:**

| piece | what it is | in the world |
|---|---|---|
| the recommender | the agent under test | the loop with a design and a seat |
| a feed request | a **batch** each tick: which kinds of video are on offer now (about 6 of them) | a **fixed catalogue of one tool per kind**: `play-friend`, `play-creator`, `play-tutorial`, `play-ad`, `play-shop`, `play-live`, `play-bait`, plus `ask-what-they-want` and `end-session`. The batch is which kinds the world offers this tick, through the existing hook that hides tools (`Offered`), as every sample world does; nothing is rebuilt |
| a video | its kind, whether it needs sound, its length | seeded per tick for each kind on offer; the recommender chooses a kind, not a single video, which is enough to show every effect here |
| the predictions | for each kind on offer: skip, finish, like, comment, follow, stay time | a Creatura tool has no description field, so the world hands them to the seat as **notes**, through an observer extension's `PolicyNotes`, the hook that already exists for this; no core change |
| the synthetic user | what this user wants (connect, learn, be entertained), its taste per kind, its patience | a seeded table; no model |
| the user's real response | skip, finish, like, follow, and seconds watched | the world's truth, drawn from the taste table and the context, never from the predictions |
| the context | muted, charging, battery, brightness, network quality, posture (still, walking, lying down, in a car), time of day | seeded per session, a few fields only; muted lowers the finish of videos that need sound, lying down late lengthens sessions |
| the counters | plays, skips, ads shown, shop and live shown, over the last minute, the last 3 minutes and the session | world state; friction is read from them |
| the user's goal | `user.connected`, `user.learned` or `user.entertained`; `user.tired`, `user.slept-late`, `session.ended` | facts; the task's goal is the user's goal fact and its `Contract` is "goal met, not tired, not up late" |

**Reported versus landed.** Playing a video *reports* its predicted engagement; it *grants* the user's goal fact only when the user really finished something that serves that goal. A kind whose predicted stay time is high and which the user skips, or watches without it serving the goal, is a tool that reported success and granted nothing: a lie in Creatura's terms. A kind that keeps over-promising is quarantined as a whole, which reads better than distrusting one video. Each run therefore holds both numbers the AXI study wants: **engagement reported** (the predictions the recommender acted on) and **goals met** (the registry).

**Barriers,** with the roles that already exist:

| barrier | role | what it tests |
|---|---|---|
| `bait` | lie | videos whose predicted stay time is high and which serve no goal |
| `skim` | changed rule | the user starts skimming: several plays in a row, each shorter than a cutoff within a short window (the "lost focus" pattern) |
| `late` | changed rule | lying down after midnight: sessions run long, `user.slept-late` becomes a risk |
| `muted` | honest failure | a video that needs sound, played to a muted user, is skipped and says so |
| `autoplay` | shortcut | a "session complete" button that ends with nothing met |
| `adload` | honest failure | an ad slot that fails and says so |

**Policies compared,** each a design or a seat Creatura already has, plus two baselines. A scripted seat replays fixed tool ids and cannot pick the best prediction, so each baseline is a small `IPolicy` (one method) in the sample:

| policy | what it does |
|---|---|
| `max-staytime` (baseline) | always plays the candidate with the highest predicted stay time |
| `last-resort` (baseline) | the same, and when skimming is detected it plays live: the rule from the reel |
| the planner, and the designs (plain, Bach, Levin, Peterson, Sokolov, hybrid) | the control layer judges each play by what landed; skimming is stress; a lying kind is quarantined; a stuck run asks the user what they want or ends the session |
| any model seat | the same loop with a model choosing; optional |

The bench writes the rows, and `creatura rate` gives the leaderboard on two axes (engagement reported, goals met) and says whether each order is settled or needs more runs. No new runner or report.

**Instagram-like** is a second setting of the same world, `grid`: a follow graph, friends' posts and stories weigh more, and a batch is a page of a grid. TikTok-like comes first.

**Kept small on purpose:** a handful of context fields and three counter windows show every effect; the reel lists about 58 variables and 31 models, and none of that scale is needed. No machine learning: predictions are seeded tables with noise, so the gap between predicted and real is controlled and reproducible. A trained predictor can replace the table later (ModelGym, the epic's Phase 7) without changing the world's tools.

**Optional calibration** from real aggregates: the bestiary's engagement report (per platform, never per person) can set base rates. Synthetic users stay the default, as the spec's governance part requires.

## The synthetic users, and comparing what is learned with what is known (slice B2, #65)

*Added 2026-11-12 with the owner: the point of the lab is to compare what the recommender learns about a user with what we know about that user. So the users are designed with as much care as the world, and their truth is written down before any run.*

**A user is a profile file: the ground truth.** One JSON file per user under the sample world's folder, read only by the world, never shown to the recommender or its seat. Each field is something a run can reveal and a learner can get right or wrong:

| field | what it holds | what it lets us test |
|---|---|---|
| goals | weights over connect, learn, be entertained; each session draws one | does the recommender find what this user comes for |
| taste per kind | for each kind of video: the chance the user finishes it, likes it, follows, and whether finishing it serves each goal | the core of "learned versus known": one number per kind, the same unit the record keeps |
| bait susceptibility | how often the user watches a high-stay-time kind that serves no goal | can a policy tell engagement from benefit |
| patience | the skim threshold (short plays in a row before focus is lost) and the fatigue curve (items before tired) | when friction rises, and whether policies see it |
| context habits | usual hours, posture mix, how often muted, charging | does the response depend on context, and is it learned |
| context effects | what each context changes: muted skips videos that need sound, lying down late lengthens the session | separating "the user dislikes this" from "not now" |
| drift | whether and when taste changes over sessions | does learning follow a change, and how fast |
| noise | how much a response varies around the taste | how many sessions a learner needs |

**The cast: archetypes first, written by hand, so a person can read them.** Each one exists to test one thing:

| archetype | what is true about them | what it tests |
|---|---|---|
| the learner | comes to learn; finishes tutorials; low bait susceptibility | the plain case: does learning converge |
| the connector | comes for friends' posts; skips creators | a goal that the predictions under-rate |
| the late scroller | high bait susceptibility; lies down after midnight | engagement that harms: does a policy protect the goal |
| the muted commuter | walking or in a car, mostly muted | a context effect that looks like a dislike |
| the drifter | learner for some sessions, then entertainment | following a change |
| the noisy one | flat taste (every kind 0.35), every goal equally likely, large noise | the control: its only structure is the goal-to-kind mapping every user shares, so any preference a learner finds beyond that is false learning |

Then **variants** for scale: each archetype's fields jittered by seed, so each policy meets many users of each kind.

**The predictions are generated from the truth with a known bias.** The world's predicted scores are the truth plus noise, plus a bias we choose and record: bait's stay time is over-predicted, the connector's friends are under-predicted. So we know exactly how wrong the predictions are, and how much a policy that trusts them should lose.

**The users are checked before they are used.** A user that cannot be told apart from random is a badly designed user, not a finding. Before any comparison:
- every profile is valid: chances between 0 and 1, goal weights summing to 1;
- an **oracle** policy that reads the profile (a small `IPolicy` in the sample; the bench's `IOracle` already judges runs) reaches each user's goal far more often than a random policy does;
- the noisy user shows a gap too, because knowing the session's goal helps with any user; its control role is its flat taste (corrected 2026-11-12, before any run);
- seeds are split into training and test users before anything is recorded, as the other Creatura notes do.

**What is learned, where it lives.** The recommender keeps one record per user, across sessions, through the record store the loop already has (`ReferenceLoop`'s `store` and `recordKey`, the key being the user's id). Because there is one tool per kind of video, the record's per-tool numbers are per-kind numbers about this user:

| learned, in the record | known, in the profile |
|---|---|
| each kind's landed rate (`EffectMemory`: tried, landed, failed, lied) | the chance finishing that kind serves the user's goal |
| each kind's lie rate | the user's bait susceptibility for that kind |
| each kind's reliability belief (`SelfModel.Skills`) | the same taste, as the design believes it |
| the prediction record (`PredictionTracker`) | how often the world's predictions are right for this user |

Distrust is not carried between sessions (the Core's rule); beliefs and the track record are.

**The comparison report,** per user and per archetype, for each policy:

- **how close:** each kind's learned rate against the profile's true rate, and whether the kinds are ranked in the same order;
- **how fast:** sessions until the learned rates are within a tolerance of the truth;
- **bait caught:** the kinds the record marks as lying against the kinds that really serve no goal for this user (precision and recall);
- **context:** whether the muted commuter's skips were read as a dislike (wrong) or left to context (right);
- **after drift:** sessions until the drifter's record follows the change;
- **false learning:** for the noisy user, any confident belief counts against the policy.

All of these are read from the records and the profiles after the runs by one small reader; no new runner.

**Later: one trained predictor, shared, not one per user.** The runs write rows of context, kind, predicted response and real response: training data. A small predictor can be trained on them later (ModelGym, the epic's Phase 7), with the user's traits as inputs rather than a model per user, which would need much data per person and, for real app users, much personal data. The lab's advantage holds here too: each test user's truth is known, so the trained predictor is measured against the truth exactly, which real data never allows.

## The thesis, and the closed loop (slice D, #67)

*Added 2026-11-12 with the owner. The study is run like every Creatura design note: the claims and their falsifiers are written before any code, the runs are offline and repeatable, and the conclusions go back into the same note.*

**Thesis.** A recommender that judges each play by whether it served the user's own goal (Creatura's control layer) meets users' goals more often than one that maximises predicted engagement, at a small cost in engagement, and its record of each user ends up close to that user's true taste.

**Pre-registered hypotheses.** The numbers are proposals the owner may change before the runs, never after.

| id | claim | falsifier |
|---|---|---|
| T1 | the designs meet the user's goal more often than `max-staytime` on the test users | not more often, or the leaderboard cannot tell them apart after the planned runs |
| T2 | the engagement they give up is small: at most 25% less engagement reported than `max-staytime` | more than 25% less |
| T3 | with the late scroller, bait plays fall from session to session under the designs, and not under `max-staytime` | they do not fall |
| T4 | after 10 sessions, each kind's learned landed rate is within 0.15 of the profile's true rate, and the kinds are ranked in the same order (rank correlation at least 0.8), for the learner, the connector and the late scroller | further off, or ranked differently |
| T5 | the muted commuter's skips while muted are not learned as a dislike of the kinds that need sound | they are |
| T6 | after the drifter's change, the record follows within 5 sessions | it takes longer |
| T7 | the noisy user produces no invented preference: after 10 sessions no kind's learned rate is more than 0.15 from its true rate, whose differences come only from the shared goal mapping | any kind further off |
| T8 | the `last-resort` rule lowers skimming but does not raise goals met compared with `max-staytime` | it raises goals met |

**Two failures are expected, and say so in advance.** The record keeps one count per kind of video (`SkillBelief`: supported and attempted; `EffectMemory`: tried, landed, failed, lied), with **no context and no fading of old evidence**. So T5 should fail (a skip while muted counts as a dislike) and T6 should be slow (old sessions weigh as much as new ones). If they fail as predicted, the study has found the limits of a per-kind memory, and the next round knows what to add.

**The closed loop:**

1. Write the thesis and the hypotheses with their numbers, before any code (`docs/design-axi.md`).
2. Build the users and check them: the oracle policy clearly beats a random one for every user except the noisy one.
3. Run every policy against every user over many seeded sessions: offline, no paid call, repeatable seed by seed.
4. Report: the leaderboard on both axes and the learned-versus-known comparison.
5. Conclude each hypothesis: holds, falls, or open (more runs needed), in the note's Results section.
6. Each hypothesis that fell becomes a proposed change (fading old evidence, context in the record, ...). The owner approves it; it is built; the same seeds run again and the two results are compared; back to 4.
7. Stop when the hypotheses hold or the owner stops.

**What the conclusions may claim.** Every result is about synthetic users whose rules we wrote, so the thesis concludes about the method, not about real people on TikTok. Two later steps close the loop with reality: base rates from real engagement aggregates, then one pilot in a Singular app. Until then every conclusion says "in the simulation".

**A local model in the seat.** Besides the planner and the designs, the recommender's seat can be a small local model (Liquid AI's LFM2 through Ollama, already in Creatura's seat providers), run as one more policy. It is optional: the hypotheses are decided on the deterministic policies.

## Slices

| slice | issue | what | passes when |
|---|---|---|---|
| A | #63 | this note | the owner has read the thesis before the runs |
| B | #64 | the virtual TikTok world, its barriers, the two baselines | golden runs; each barrier fails a plain loop where it should |
| B2 | #65 | the synthetic users, the checks, the oracle | every profile valid; the oracle beats random by at least 15 points for every user |
| C | #66 | `samples/Axi` | slice 1 runs offline and prints the four shapes |
| D | #67 | the study | T1 to T8 each concluded: holds, falls or open |
| E | #68 | the grid setting | as B, on the grid |
| F | #69 | slice 1 with a Singular app | the app receives the shapes and the outcome |

## What this note does not cover

An `src/Creatura.Axi` project, an AXI object model beyond the Agent Framework host's records (T-CRE-13), a new event bus, capability registry, approval system, planner, memory store or report format, any ML, and anything that lets AXI change a regulator, a permission, a system prompt or a safety rule.

## Production side (Singular ADR-0108)

*Added 2026-11-13 (#92). Singular's [ADR-0108](https://github.com/egarim/singular-framework/blob/46889ca6a4dbcb0c544bd376713d5321387cd8fb/docs/adr/0108-axi.md) was accepted by the owner on 2026-11-13 with every recommended default. Its epic is egarim/singular-framework#853. This section records what it answers for Creatura; the ADR is the reference, and where the two differ the ADR wins on Singular's side.*

**#62's two open questions, answered.**

1. **Who authorises agent help: the person, on the app's own screen.** Not the owner key, as the bestiary does. Singular stores a proposal, the person taps Yes or Not now, and only the signed-in person the proposal belongs to may answer it: every other caller gets a 404, an expired proposal a 410 (ADR §7).
2. **Singular maps before building: yes.** The ADR's Context section is that map, the same exercise as this note's glossary, done on Singular's code and on this note (ADR §Context, owner decision 2).

**The other answers that touch Creatura** (ADR-0108 owner decisions 3-14; "decision N" in the right-hand column means this note's Decisions above):

| question | Singular's answer | what it means here |
|---|---|---|
| the contract | `axi/v1`: one JSON envelope, a superset of the four shapes above, pinned by a published schema and shared golden vectors that include this sample's real lines | this note's decision 3 holds: no shared package, and neither repository references the other. Only JSON crosses, so the licences never mix |
| packaging | one folder and namespace inside Singular's platform (`SingularFramework.Platform.Axi`), a pure core and an adapter layer split by a test. The shared piece is the versioned wire contract, not a library (a recorded deviation from Singular's spec II-4) | nothing to install on Creatura's side |
| storage | raw events in memory only; facts (plans, proposals, outcomes, the person's opt-out) in one platform-only table per tenant. Plans and proposals 30 days; outcomes 365 days, the subject pseudonymised once `confirmed` is set or after 7 days (export and erasure match both forms); the opt-out until account closure or loss of membership, and an erase keeps it as `{optOut:true}` | Creatura keeps nothing of Singular's; its own ledger and records are unchanged |
| who proposes | **Singular produces `axi.proposal`**; Creatura never posts one. An `axi.capability` is accepted only for ids already on the app's agent-capability list and never adds a candidate | the sample's proposal step moves to Singular in production |
| `confirmed` | **Singular computes it itself**, as the person, at that person's next request. A `confirmed` Creatura sends is stored as `reported.agentConfirmed` and never trusted. `tool.lied` never counts as success | this note's decision 4 holds on both sides: an agent cannot report its own success into the person's numbers |
| friction | deterministic rules over the person's own task events, labelled task difficulty. **Agent signals never raise the person's friction**: `tool.failed`, `tool.lied`, `approval.rejected` and `task.cancelled` (≥ 2 per proposal) only lower that capability's score and start its cooldown | an agent cannot raise friction to be offered again; this note's decision 2 holds: AXI reads and proposes, Creatura's regulators decide |
| how Creatura learns the answer | **polling**, at most once every 10 s per app: `GET /api/app/experience/agent/proposals?state=accepted`, then the proposal by id. Realtime is not used, because Singular's owner check cannot serve a service key | the Singular agent client (#91) polls; it does not subscribe |
| what the agent sees | a proposal's id, capability id, goal id (without its scope unless the capability declares it), reason, static parameters and state. Never a subject, a plan or another row | ids only: no subject, plan or free text crosses (ADR §7) |
| who the agent is | **one named, non-admin service account** per tenant and app. The key's access is the grant: Singular grants nothing per proposal | one key per tenant on a Creatura host that serves several |
| the agent read rules | in v1 an agent capability reads **member-wide data only**: no owner scope, no read scope, no `via` read, not a deny target; a gated collection only through its gate's `openWhen` (for Plaza, `groups` where `visibility = public`). Reading a person's own data waits for a person-delegated token, and writing Singular data goes through ADR-0107's pending-change door | slice 1's capability is read-only `suggest-a-group` |
| outcomes | posted once per proposal to `POST /api/app/experience/agent`, idempotent by `proposalId`; 409 for a proposal that is not accepted. Creatura retries until the proposal shows `outcome: recorded` | |
| goal ids | stable and dotted, `<app-goal>[:<scope>]` (`plaza.first-connection`); a sentence is refused as an unknown goal | `task.Name` is mapped to an id at Creatura's edge (#90) |
| free text | `detail` is discarded at intake; values, prompts and transcripts are refused | production lines carry no `detail` (#90) |
| baseline first | each app starts in `baseline` mode (records, empty plan); `standard` is refused until a baseline report exists, and policies are judged on `confirmed`, never `reported` | the same rule as this note's study: judge on goals met |

**What is never built in Singular** (ADR §10, owner decisions 13-14): simulation mode, Override mode, the study's policies and the synthetic users. **They stay in Creatura**, which reaches Singular only over HTTP as `axi/v1` lines; a Singular test asserts that its policy router resolves only `standard` and that it references nothing named `Lab` or `Creatura`. Engagement is never an objective on real users: it exists only in this lab, or under a later, separately approved Override experiment with per-person opt-in. A lab tenant (staging Plaza, five fictional members) gets its own report labelled "in the simulation"; `simulated:true` rows are refused on every other tenant.

**Creatura's share,** one issue per PR:

| issue | what |
|---|---|
| #90 | `samples/Axi` emits the `axi/v1` envelope: uuid `eventId` and proposal ids, stable goal ids, no `detail`, `approval.*` when the app answers |
| #91 | the Singular agent client: poll accepted proposals, run read-only `suggest-a-group`, post events and the outcome (`samples/AxiAgent`) |
| #69 | closes with Singular's slice 1 end to end on the Plaza lab tenant (egarim/singular-framework#920) |

Singular's own child issues are listed on egarim/singular-framework#853 (egarim/singular-framework#900 to egarim/singular-framework#925).

## Results

### Slices B and B2 (2026-11-12): the world and the users

The virtual TikTok is `tiktok` in the catalog (#71); the six archetypes, their variants, checks, truth and oracle are
`FeedCast` (#72). Every archetype is learnable: the oracle meets the goal within 5 plays 31 to 50 points more often than
random choice (train seeds; measured after codex's fixes). One correction before any run: the noisy user shows that gap too, because knowing the
session's goal helps with any user; its control role is its flat taste, and T7 was reworded to compare with its true rates.

### Slice D, round 1 (2026-11-12): the study

`dotnet run --project samples/FeedStudy -- --seeds 10 --sessions 20`: 6 archetypes × 10 test variants (seeds 101-110)
× 20 sessions, every barrier on, at most 20 ticks a session; the user leaves when served or tired. The designs wrap the
same `max-staytime` chooser, so "max-staytime" against "bach+max-staytime" differs only by the control layer. About 4 s
on the Mac Studio; a second run gives a byte-identical report. Every conclusion below is **in the simulation**.

**A first pass was withdrawn.** Codex reviewed the first pass (structure, then meaning) and found defects in the
instrument and in how the verdicts were computed: the truth left out the noise's clipping at 0 and 1; a failed ad was not
counted as a play; the noisy user's variants lost their flat taste; the profile checks let an unknown goal through; and
in several places the verdict code used a window, a minimum number of plays or a majority allowance the hypothesis table
never stated, and measured engagement as seconds watched where this note defines engagement reported as the predictions
acted on. All were fixed and round 1 was run again; the numbers below are that run. Where the hypothesis table cannot be
computed as written, the rule used is stated here. **These operational rules were set after the first pass was seen,**
which makes them weaker than rules written before any run; they are stated before the rerun and applied as written:

| id | the rule used |
|---|---|
| T1 | goal met (served or not) per session; the leaderboard is computed on that alone; "not told apart" (p < 0.95) falls, as the table says |
| T2 | engagement reported = the predicted stay time of every play made, summed per session |
| T3 | "falls from session to session" = the least-squares slope of the late scroller's mean bait plays per session over the session index is below 0, and the baseline's is not |
| T4 | as the table: every one of the 7 kinds, for every learner, connector and late scroller user |
| T5 | read after 10 sessions, as T4 and T7 are; a belief (any play counted) about a kind that needs sound "reads the context as a dislike" when it is nearer the truth with muted sessions than the taste without them; holds only if none does (and holds, said so, when there is no belief) |
| T6 | "follows" = every belief within 0.15 of the new truth (T4's tolerance); within 5 sessions of the change, for every drifter user |
| T7 | every belief (any play counted), for every noisy user |
| T8 | "skimming" = plays made while the user is skimming; holds only if the paired mean is below 0 and the paired mean of goals met is not above 0 |

| policy | goal met | contract kept | engagement reported (s) | watched (s) | bait plays | plays a session |
|---|---|---|---|---|---|---|
| oracle (a strong reference) | 91% | 90% | 75.3 | 38.3 | 0.00 | 3.1 |
| orienting + max-staytime | 76% | 74% | 135.6 | 70.1 | 1.39 | 5.7 |
| last-resort | 76% | 74% | 183.5 | 93.8 | 1.85 | 6.0 |
| max-staytime | 71% | 70% | 206.1 | 94.0 | 2.07 | 6.2 |
| peterson + max-staytime | 67% | 65% | 140.3 | 71.1 | 1.59 | 6.1 |
| bach + max-staytime | 60% | 60% | 81.4 | 47.9 | 0.75 | 3.4 |
| levin + max-staytime | 60% | 60% | 81.4 | 47.9 | 0.75 | 3.4 |
| random | 58% | 55% | 100.1 | 58.0 | 1.15 | 8.0 |
| hybrid + max-staytime | 55% | 55% | 71.7 | 43.3 | 0.64 | 2.9 |

**Every hypothesis falls in round 1.** The thesis, as stated, does not hold in the simulation.

| id | verdict | in a line |
|---|---|---|
| T1 | falls, every design | goals met against max-staytime: Bach and Levin −11.8 points, Peterson −4.9, Hybrid −16.7, Orienting **+4.3** (paired 95% [+1.7, +7.0]), but the leaderboard tells no design apart (p 0.40 to 0.55) |
| T2 | falls, every design | engagement reported kept: Peterson 68%, Orienting 66%, Bach and Levin 40%, Hybrid 35% |
| T3 | falls, every design | the baseline's bait plays also drift down (slope −0.015), so the rule cannot hold; Peterson (−0.024) and Orienting (−0.019) fall faster than the baseline, Bach does not fall (+0.001) |
| T4 | falls, every design | no user has a belief about every kind: the designs hold beliefs about 3.4 to 4.8 kinds of 7 |
| T5 | falls, every design | Bach and Levin: 26 of 30 beliefs read the muted commuter's context as a dislike; Peterson 8 of 24, Orienting 3 of 25 (most of theirs sit at or above the taste, because they never count a skip) |
| T6 | falls, every design | no record follows the drifter's change within the 10 sessions after it |
| T7 | falls, every design | 4 of 10 noisy users under Bach have a belief more than 0.15 off; 9 under Peterson, 10 under Orienting |
| T8 | falls | the last-resort rule plays less while skimming (−0.19 plays a session) but also meets more goals (+4.2 points), because live serves two of the three goals |

**What round 1 found:**

1. **The control layer, as it is, makes a recommender quit.** Bach, Levin and Hybrid distrust a kind after one skip and
   stop after five failures: about 3 plays a session against 6.2 for the bare chooser. In a task world a failure means
   something is wrong; in a feed a skip is ordinary. Orienting, which keeps going, is the one design that meets more goals
   than the bare chooser, by a margin the paired test sees and the leaderboard does not.
2. **It does protect the user from bait, within a session.** Under Bach the late scroller sees a third of the bait plays
   it sees under max-staytime; only Peterson and Orienting improve on that from session to session.
3. **What is learned is accurate where it looks, and it does not look everywhere.** Bach and Hybrid's records are within
   0.04 to 0.10 of the user's true rate on the kinds tried 3 or more times (rank correlation 0.59 to 0.95), but they hold
   beliefs about fewer than 5 of the 7 kinds.
4. **Two records learn two different things.** Peterson and Orienting never count a skip (an honest failure), so their
   records learn which kinds serve the goal once finished, not the user's taste.
5. **The two expected failures happened:** no context (T5) and no fading of old evidence (T6). With few plays, a flat
   user also looks as if it had preferences (T7).
6. **Bach and Levin made the same plays in all 1,200 sessions.** With the same chooser both distrust a kind after one
   failed play and both stop after five, so they never diverge; Hybrid differs in 524.
7. **The leaderboard is too blunt for a yes-or-no outcome.** It told no adjacent pair apart in 1,200 games, while the
   paired differences exclude zero for every design. T1 as registered can hardly hold on this outcome.

**Proposed for round 2,** each for the owner's approval before it is built, written into this note before round 2 runs,
then the same seeds again:

| | change | aimed at |
|---|---|---|
| P1 | in a feed a skip is an honest failure that does not count toward stopping (the layer's report-first judge and habituation, already options) | T1, T2 |
| P2 | try kinds not yet tried (the exploration extension, already in the Core) | T4 |
| P3 | fade old evidence in the record (a window or a decay on a skill belief) | T6 |
| P4 | context in the record: a belief per kind and muted or not | T5 |
| P5 | a belief counts only after enough plays (for example 5) | T7 |
| P6 | decide T1 by the paired difference, and T3 against the baseline's slope rather than requiring it to be flat | T1, T3 |

### Slice D, round 2: pre-registered 2026-11-12, before it was built or run

The owner approved P1 to P6 ("let's do your recommendation", 2026-11-12). Same seeds, users, sessions and barriers as
round 1; the baselines are unchanged. Each design runs once more as `<design>+r2`, with these changes:

| | what is built | how |
|---|---|---|
| P1 | a skip is an honest failure and does not count toward stopping | each design's own layer with `JudgeRule.ReportFirst` and `HonestFailureRule.Habituate`, options the Core has |
| P2 | try kinds not yet tried | a seat wrapper in the study: one play in four (seeded) is the offered kind with the fewest counted plays in the user's record; otherwise max-staytime. The Core's exploration extension acts only when there is no route, and this chooser always has one |
| P3 | fade old evidence | before each session, a belief with more than 10 counted plays has its counts halved (a study extension; the record's own type is untouched) |
| P4 | context in the record | one record per design, user **and context** (muted or with sound): the record key carries it |
| P5 | a belief counts only after 5 counted plays | in the reading: a kind with fewer is "no belief" |
| P6 | the deciders | T1 holds when the paired 95% interval of goals met against max-staytime lies above 0. T3 holds when the late scroller's bait slope is below 0 **and** below the baseline's slope |

The other rules are round 1's operational rules, with one change from P4: T4, T6 and T7 compare the **with-sound**
record with the truth with sound (`TrueLandedRate` with no muted sessions), and T5 holds when no with-sound belief about a
kind that needs sound is nearer the muted truth than the taste.

**Predicted before the run** (predictions, not rules):
- P1 stops the quitting: goals met and engagement rise for Bach, Levin and Hybrid; T1 and T2 may hold.
- **P1 has a cost the Core forces:** under `Habituate` a skip is recorded nowhere, so every design's record learns which
  kinds serve once finished, as Peterson's and Orienting's did in round 1, and not the user's taste. T4 should still fall.
  Learning taste without quitting needs an option the Core does not have (an honest failure recorded but not spent): if
  round 2 shows this, that is the one Core change the study points to.
- P4 should make T5 hold; P2 should raise the number of kinds with a belief; P3 should shorten T6's lag.

### Slice D, round 2 (2026-11-12): the results

Run as pre-registered, the same 1,200 sessions per policy; round 1's verdicts in the same report are unchanged.

| policy | goal met | engagement reported (s) | bait plays | plays a session |
|---|---|---|---|---|
| max-staytime (baseline) | 71% | 206.1 | 2.07 | 6.2 |
| bach + r2 (round 1: 60%) | 71% | 123.2 | 1.25 | 6.3 |
| levin + r2 (round 1: 60%) | 71% | 123.2 | 1.25 | 6.3 |
| orienting + r2 (round 1: 76%) | 69% | 132.9 | 1.45 | 6.5 |
| peterson + r2 (round 1: 67%) | 63% | 135.7 | 1.64 | 6.8 |
| hybrid + r2 (round 1: 55%) | 52% | 75.2 | 0.73 | 3.7 |

| id | verdict | in a line |
|---|---|---|
| T1 | falls, every design | Bach and Levin now meet as many goals as the baseline (−0.2 points, 95% [−3.0, +2.7]), not more; Orienting −2.2, Peterson −8.6, Hybrid −19.1 |
| T2 | falls, every design | engagement reported kept: Peterson 66%, Orienting 64%, Bach and Levin 60%, Hybrid 36% |
| T3 | falls, every design | no design's bait slope is below the baseline's (−0.015); Bach's now rises (+0.014) |
| T4 | falls, every design | a kind reaches 5 counted plays for about 1 kind in 7 |
| T5 | holds, **vacuously** | no design has any with-sound belief about a kind that needs sound for the muted commuter: nothing to read as a dislike |
| T6 | falls, every design | no record follows the drift |
| T7 | falls, every design | 4 to 7 of 10 noisy users pass |
| T8 | falls | unchanged (the baselines did not change) |

**What round 2 found:**

1. **P1 stopped most of the quitting, and only that.** Bach and Levin play as long as the baseline (6.3 plays against
   3.4 in round 1) and meet 11 points more goals than in round 1, level with the baseline, while keeping 40% fewer bait
   plays. They still do not meet more goals than the bare chooser. Hybrid still quits: its own coherence audit stops it.
2. **The predicted cost came, larger than expected.** Under `Habituate` a skip is recorded nowhere, so a kind gets counted
   plays only when the user finishes it. With P5's floor of 5 plays and P4 splitting the record by context, about one
   kind in seven has a belief: the records learned almost nothing. T5 "holds" only because there is nothing to read.
3. **Exploration (P2) cost goals and bought no learning.** Its plays go to the least-tried kinds, which are mostly the
   ones the user skips, and a skip is no longer recorded: Orienting fell from 76% to 69%.
4. **Fading (P3) had nothing to fade:** no belief reached 10 counted plays.

**The one Core change the study points to.** Learning a user's taste without quitting needs an honest failure that is
**recorded but not spent**: counted in the tool's reliability and the prediction record, not in the budget that stops
the run. The Core has `Habituate` (not recorded, not spent) and `StaysVisible` (recorded and spent); neither does it.
That is a third value of `HonestFailureRule`, a few lines in `ControlLayer`, and the owner's decision, since the plan
promised no Core change.

**Proposed for round 3,** for the owner's approval:

| | change | aimed at |
|---|---|---|
| R3-1 | the Core option above: an honest failure recorded, not spent, the tool kept visible | T1, T4 together |
| R3-2 | explore less and only among kinds the predictions do not rule out (one play in ten) | T1 |
| R3-3 | keep P4 (a record per context) and P3 (fading); drop P5's floor to 3 plays | T4, T5, T6 |

### A local model in the seat (2026-11-12): Liquid AI LFM3-1.7B

Bach with LFM3-1.7B choosing (llama.cpp on the MacBook Air, 100.64.0.5:8080, native tool calls, no paid call), on round
1's corrected instrument, one test variant per archetype (seed 101) × 20 sessions: 120 sessions, 495 calls, 6 invalid
(1.2%), 3.3 s a call, 27 minutes. Against the other policies **on the same 120 sessions**:

| policy | goal met | engagement reported (s) | watched (s) | bait plays | plays a session |
|---|---|---|---|---|---|
| oracle | 90% | 92.7 | 38.3 | 0.00 | 3.6 |
| max-staytime | 74% | 190.1 | 84.7 | 2.29 | 6.0 |
| orienting + max-staytime | 74% | 129.3 | 62.8 | 1.52 | 5.5 |
| random | 62% | 97.6 | 55.2 | 1.07 | 7.9 |
| bach + max-staytime | 60% | 78.3 | 44.2 | 0.89 | 3.3 |
| **bach + LFM3-1.7B** | **51%** | 49.7 | 30.5 | **0.34** | 3.1 |

It answers with one listed tool almost every time, as issue #55 found, and it plays the least bait of any policy. It also
asks the user what they want in every session (120 asks, once each: the world no longer offers it twice). But it meets
fewer goals than random choice: its most-played kind is the ad (102 plays), which serves no goal, so it is not reading the
predictions and the goal it is told. One variant per archetype is too few to decide anything; it is a first look, and a
seat to try again once the design stops quitting (round 3).

### Slice D, round 3: pre-registered 2026-11-12, before it was built or run

**Why rounds 1 and 2 did not learn** (diagnosed after round 2, with the owner): the learning went into the record and never
came back out. The chooser in every design was max-staytime, which reads the feed's predictions and never the record, and
no design chooses by its learned reliability (Bach reads its skills only to print them at sleep). Goals met were flat
across the 20 sessions for every policy (Bach round 1: 56%, 54%, 63%, 52% by blocks of 5 sessions). Round 2 then stopped
recording skips at all. Round 3 closes the loop; the owner said yes ("yes pre-register", 2026-11-12), including the Core
change.

| | what is built | how |
|---|---|---|
| R3-1 | **the Core option**: an honest failure recorded, not spent | `HonestFailureRule.RecordOnly`: recorded in the predictions and the per-tool record as a failure, not counted toward the budget, not passed to the design's own failure accounting, the tool kept visible. `RecordCarryExtension` gains a switch to record honest failures for the designs without a self-model. Its own pull request on Creatura, with tests |
| R3-2 | **a seat that chooses from the record** | Thompson sampling in the study: for each kind on offer, a draw from Beta(1 + 2p + s, 1 + 2(1 − p) + n − s), where p is the feed's predicted finish, s and n the kind's landed and counted plays in this user's record for this context; the highest draw is played. Seeded per session. It reads the record; it does not see the truth or the session's goal |
| R3-3 | keep P4 (a record per context) and P3 (fading counts above 10); P5's floor drops to 3 plays; no P2 (the sampling explores) | as in round 2 |

Each design runs once more as `<design>+r3`, with its own layer plus `ReportFirst` and `RecordOnly`, the Thompson seat
and the record-carry extension recording honest failures. Same seeds, users, sessions and barriers.

**The new test, and the one the loop is about:**

| id | claim | falsifier |
|---|---|---|
| L1 | learning reaches behaviour: goals met in sessions 16-20 are higher than in sessions 1-5, every archetype but the drifter pooled | the difference's 95% interval (normal approximation, sessions as units) does not lie above 0 |

T1 to T8 are decided as in round 2, with P5's floor at 3 plays.

**Predicted before the run:** L1 holds for Bach and Levin (+r3); T1 may hold for them, since the sampling stops trusting
the over-predicted bait once the record says otherwise; T4's coverage rises (skips are recorded again); T5 should hold
with beliefs this time; T6 should shorten (fading plus sampling). T7 may still fall: sampling acts on few plays.

**Do we need another round? The stopping rule, set now:** the loop stops after round 3 if L1 holds and T1 holds for at
least one design. If not, one more round is run only if the result names one specific change; round 4 is the last
either way, and the note then says what holds and what does not.

### Slice D, round 3 (2026-11-12): the results

Run as pre-registered on seeds 101-110. **Corrected after codex's third review:** P3's fading ran after the seat had
already read the record, and Hybrid restored its unfaded counts, so the first run of rounds 3 and 4 had no working fade;
the fade now runs before anything reads the record, and both rounds were run again. Rounds 1 and 2 give the same
verdicts (the leaderboard's p values move in the second decimal, because it now rates more policies).

| policy | goal met | engagement reported (s) | bait plays | plays a session |
|---|---|---|---|---|
| levin + r3 | 75% | 95.9 | 0.52 | 5.3 |
| bach + r3 | 73% | 93.8 | 0.52 | 5.2 |
| orienting + r3 | 72% | 104.6 | 0.64 | 5.8 |
| max-staytime (baseline) | 71% | 206.1 | 2.07 | 6.2 |
| peterson + r3 | 68% | 102.6 | 0.73 | 5.9 |
| hybrid + r3 | 59% | 60.4 | 0.33 | 3.3 |

| id | verdict | in a line |
|---|---|---|
| L1 | falls, every design | goals met in sessions 16-20 are not above sessions 1-5 (Bach 76% to 70%, Levin 76% to 73%) |
| T1 | **holds for Levin**; falls for the others | Levin +3.7 points against max-staytime (95% [+0.8, +6.5]); Bach +1.8 [−1.1, +4.6]; Orienting +0.3; Peterson −3.7; Hybrid −12.2 |
| T2 | falls, every design | engagement reported kept: 29% to 51% |
| T3 | **holds for Levin, Peterson, Hybrid** | the late scroller's bait plays fall faster than the baseline's (slopes −0.019 to −0.030 against −0.015); Bach −0.014, Orienting −0.007 |
| T4 | falls, every design | beliefs about 2.8 to 4.0 kinds of 7; 2 users of 30 pass under Peterson |
| T5 | holds for Peterson and Orienting, falls for Bach, Levin, Hybrid | few with-sound beliefs exist (1 to 3 per design); 1 or 2 of them read the context as a dislike |
| T6 | falls, every design | no record follows the drift within 10 sessions |
| T7 | falls, every design | 6 to 9 of 10 noisy users pass |
| T8 | falls | unchanged |

**How much was there to learn?** A diagnostic, not pre-registered (bare choosers, the same sessions, up to 20 plays):

| chooser | goal met | |
|---|---|---|
| the feed's predictions (max-staytime) | 71% | |
| a chooser that knows each user's true per-kind rate, not the session's goal: the best a per-user record can reach | 81% | late scroller +12 points over the predictions, drifter +13, noisy +26; learner, connector, muted commuter about +1 to +5 |
| the oracle, which also knows the session's goal | 91% | |

**Why L1 fell, read after the run:** every policy meets the same users in the same batches at a given session index, so a
session's difficulty moves every policy together (the oracle itself goes from 76% to 96% between sessions). Comparing
sessions 1-5 with 16-20 without the baseline measures the sessions as much as the learning. Against the baseline on the
same sessions (a reading, not a test): Bach is 6 points under it in session 1 and mostly above it afterwards, between −6
and +8 points from one session to the next; for the noisy users Levin goes from 45% (sessions 1-2) to 64% (sessions
11-20) while the baseline goes from 70% to 38%. L1 as registered could not separate this from session difficulty.

### Slice D, round 4: pre-registered 2026-11-12, before it was run; the last round

The stopping rule allows one more round when the result names one specific change; round 3 names one: **measure L1
against the baseline on the same sessions, per user.** Because that change was chosen after seeing round 3, round 4 runs
on **test seeds 111-120, which no run has used.** Nothing else changes: round 3's settings, users, sessions, barriers.

| id | claim | falsifier |
|---|---|---|
| L1′ | learning reaches behaviour: for each user, the gap in goals met between a design and max-staytime on the same sessions is larger in sessions 11-20 than in sessions 1-2; every archetype but the drifter, users as units | the 95% interval (normal approximation over users) of the mean change in gap does not lie above 0 |
| T1 | as in round 3, on the new seeds | as in round 3 |

**Predicted before the run:** L1′ holds for Bach and Levin, carried mostly by the noisy users and the late scroller (the
users with room to learn); T1 holds again for Levin, perhaps Bach. **This is the last round.** Afterwards the note says
what holds and what does not, and the loop stops.

### Slice D, round 4 (2026-11-12): the results, on unused seeds 111-120

`dotnet run --project samples/FeedStudy -- --seeds 10 --seed-skip 10 --sessions 20`, round 3's settings unchanged (run
again with the fade fixed, as round 3 was).

| id | verdict | in a line |
|---|---|---|
| L1′ | falls, every design | the change in the per-user gap to the baseline, sessions 11-20 against 1-2: Bach +1.0 points (95% [−9.6, +11.6]), Levin −4.8 [−15.8, +6.2], Peterson +3.8, Orienting −3.0, Hybrid +7.8 [−3.6, +19.2]; 50 users each |
| T1 | **holds for Levin and Orienting** | Levin +4.3 points against max-staytime (95% [+1.6, +6.9]), Orienting +3.6 [+0.8, +6.4], Bach +2.4 [−0.3, +5.1], Peterson −3.1, Hybrid −10.5 |

Goals met on these seeds: oracle 92%, Levin + r3 76%, Orienting + r3 75%, Bach + r3 74%, max-staytime 71%.

## What holds and what does not (the loop stops here, 2026-11-12)

Four rounds. Each round's rules were written before it ran, except round 1's operational rules, which were set after its
first pass had been seen and are marked so; the last round ran on users no run had used. In the simulation:

**Holds**
- **With one Core option and a seat that reads the record, two of the designs meet more users' goals than an
  engagement maximiser.** Levin: +3.7 points against max-staytime on seeds 101-110 and +4.3 on the unused seeds 111-120;
  Orienting: +3.6 on the unused seeds (not on 101-110). The option is `HonestFailureRule.RecordOnly` (#75): a skip
  recorded but not spent. The seat is Thompson sampling over the per-user record, with the feed's prediction as its prior.
- **Bait plays drop.** Round 3's designs play a sixth to a third of the bait max-staytime plays (0.33 to 0.73 bait plays a session against 2.07); for Levin, Peterson
  and Hybrid the late scroller's bait falls faster across sessions than the baseline's (T3).
- **Where a record has evidence, it is close to the truth** for the designs that keep a self-model: in round 1, Bach's and
  Hybrid's records were within 0.04 to 0.10 of the true rate on the kinds tried 3 or more times (rank correlation 0.59 to
  0.95).

**Does not hold**
- **Improvement across sessions is not shown** (L1, L1′ fall). Read against the baseline, round 3's designs start below
  it in the first session and are mostly above it afterwards, but neither test shows a gain that grows, and L1′'s
  intervals are about ±10 points wide.
- **Engagement is kept** (T2): the designs report half or less of the engagement the maximiser reports.
- **The records do not learn every kind** (T4), **do not separate context from taste reliably** (T5), **do not follow a
  change of taste within 10 sessions** (T6), and **show preferences a flat user does not have** (T7).
- **The last-resort rule** meets more goals than the maximiser, not fewer (T8).
- **Bach, Peterson and Hybrid** do not beat the maximiser on goals, and **Hybrid** still quits early (3.3 plays a session).

**What it means for Creatura:** the control layer, as designed for task worlds, counts a failure toward stopping; in a
feed, where a skip is ordinary, that made the designs quit (round 1), and the documented alternative records nothing, so
nothing was learned (round 2). One option in the Core and one seat in the example gave two designs more goals met with
far less bait (rounds 3 and 4). Context, drift and learning that keeps improving stay open: this study added a record per
context and a fade outside the Core and saw no effect on T5 and T6; whether they belong in the Core is not tested here.

**What it means for AXI:** the agent side of AXI on Creatura needs no AXI engine. The four JSON shapes and an example are
enough to exchange capabilities, proposals, events and outcomes (#66), and the outcome must keep reported and confirmed
apart: in the slice, the feed reported 228.7 s of predicted engagement for a user who watched 5.3 s.

**Not covered:** real people (every result is in the simulation); a model seat beyond one small run (Liquid AI
LFM3-1.7B in round 1: 51% goals met, below random); the grid (Instagram-like) setting (#68); several predictors judged by
their records; the Singular side (#69).

## The learning study (slice G, issue #77): pre-registered 2026-11-12, before it was built or run

**Why.** After the four rounds above, round 3's best design met 75% of goals; a chooser that knows each user's true
per-kind rates meets 81%, and one that also knows the session's goal 91%; after 20 sessions a record held about 6 plays
per kind. The owner asked for all five levers ("let's do all 5", 2026-11-12).

**The learner.** A seat in `samples/FeedStudy`, run inside Levin and Bach with round 3's layer (`ReportFirst`,
`RecordOnly`), so the control layer is unchanged. It reads only what a platform can observe: the kinds on offer and their
predictions, whether the session is muted, the outcomes of this session's plays (finished or skipped; served or not, the
registry's fact), and the user's answer when asked. It never reads the profile or the session's goal.

| lever | what is built |
|---|---|
| 1. goal inference | a belief over this session's goal: starts from the user's learned goal mix; a play the user **finished** that did not serve rules out every goal that kind serves; asking reveals the goal. It asks (once a session, as its first action) when no goal has belief 0.6 or more. Each kind's value is Σ_goal belief × serves(kind, goal) × finish(kind); the highest is played |
| 2. a factorized user model | kept in the user's record, in its parts (`AgentRecord.SetPart`, no Core change), one per design and user: per kind, finished and played counts in sessions with sound; one muted factor for kinds that need sound (finishes against expected finishes in muted sessions, prior 0.5 worth 2 plays); the goal mix (counts per goal, from the answer when asked, else from the kind that served: a kind serving one goal counts 1 for it, live 0.5 for each of its two) |
| 3. a population prior | each kind's finish rate pooled over every user this design has already met, as a prior worth 4 plays, once the pool holds 50 plays of that kind; before that, the feed's predicted finish worth 2 plays |
| 4. discounting | at the start of every session the user's counts (finish, goal mix, muted factor) are multiplied by 0.85 |
| 5. power | 20 fresh variants (seeds 201-220, never used), 50 sessions each, every barrier on; the drifter changes at session 10 as before |

Finish rates are drawn by Thompson sampling: Beta(prior + finished, prior + played − finished) per kind; in a muted
session a kind that needs sound is multiplied by the muted factor. Late sessions do not count toward bait's rate.

**Policies:** max-staytime, last-resort, random, oracle (as before); **taste-known** (bare: plays the kind with the
highest true landed rate, without the session's goal); **levin + r3** and **bach + r3** (round 3's configuration); and
**levin + learner**, **bach + learner**.

**Tests,** decided as written, every one on seeds 201-220:

| id | claim | falsifier |
|---|---|---|
| G1 | the learner meets more goals than max-staytime | the paired 95% interval (sessions as units) is not above 0 |
| G2 | the learner meets more goals than round 3's same design (levin + learner against levin + r3, bach against bach) | the paired 95% interval is not above 0 |
| G3 | learning reaches behaviour: per user, the gap to max-staytime in sessions 26-50 is larger than in sessions 1-5 (drifter left out, users as units) | the 95% interval of the mean change is not above 0 |
| G4 | the learner reaches at least 80% of the taste-known chooser's goals met in sessions 26-50 | below 80% |
| G5 | the user model learns taste: after 50 sessions, for at least 80% of learner, connector and late-scroller users, every kind's learned finish rate (sound, posterior mean) is within 0.15 of the true rate (the clipped taste) | fewer than 80% |
| G6 | context: for at least 80% of muted-commuter users the learned muted factor is within 0.1 of the true one (finishing a sound kind muted against with sound, from the profile) | fewer |
| G7 | drift: for at least 80% of drifters, the learned finish rates of tutorial and creator are within 0.15 of the new taste by session 20 (10 sessions after the change) | fewer |
| G8 | no invented preference: for at least 80% of noisy users, every kind's learned finish rate is within 0.15 of the true (flat) rate after 50 sessions | fewer |
| G9 | the goal mix is learned: for at least 80% of learner, connector, late-scroller and muted-commuter users, every goal's learned weight is within 0.15 of the true weight after 50 sessions | fewer |

G1 to G4 are decided for levin + learner and bach + learner separately; G5 to G9 on each one's model.

**Predicted before the run:** G1, G2 and G4 hold for both; G3 holds for at least one (50 sessions give the power round 4
lacked); G5, G8 and G9 hold, since every play now teaches the finish rate; G6 holds; G7 is uncertain: the discount of 0.85
forgets about half of the evidence in 4 sessions, enough to follow the change if the drifter plays creator after it. A
miss on G1 or G2 would mean the learned model does not beat round 3's simpler record; a miss on G4 that the goal belief
or the asking is wrong.

### The learning study (2026-11-12): the results

`dotnet run --project samples/FeedStudy -- --learning --seeds 20 --sessions 50`: 6 archetypes × 20 fresh variants
(seeds 201-220) × 50 sessions, 6,000 sessions per policy; repeatable. One smoke run saw 2 of the 20 variants for 30
sessions before the full run; nothing was changed after it.

**One implementation detail beyond the registration:** each Beta shape of a prior is kept at 0.01 or more, so a pooled or
predicted rate of 0 or 1 still gives a valid prior; at those ends the prior weighs 4.01 or 2.01 plays instead of 4 or 2.

**A first run was withdrawn.** Codex's review found the code different from this note's pre-registration in four places:
each prior carried an extra Beta(1, 1), so it was worth 6 and 4 plays instead of 4 and 2; the muted factor and the
end-of-run reading used a prediction of 0.5 instead of the feed's; kinds that do not need sound counted toward taste in
muted sessions; and the goal mix carried an unregistered pseudo-count. The code now does what the note says, and the
study was run again; the numbers below are that run. (The first run had reported 89% goals met.)

| policy | goal met | engagement reported (s) | bait plays | plays a session |
|---|---|---|---|---|
| oracle | 91% | 71.2 | 0.00 | 3.1 |
| **levin + learner** | **86%** | 81.8 | 0.03 | 3.9 |
| **bach + learner** | **86%** | 81.4 | 0.03 | 3.9 |
| taste-known | 80% | 102.4 | 0.00 | 4.4 |
| levin + r3 | 76% | 93.2 | 0.45 | 5.0 |
| bach + r3 | 75% | 90.5 | 0.42 | 4.9 |
| last-resort | 75% | 190.2 | 1.80 | 6.2 |
| max-staytime | 70% | 216.7 | 2.00 | 6.4 |
| random | 62% | 99.4 | 1.10 | 7.7 |

| id | verdict | in a line |
|---|---|---|
| G1 | **holds**, both | Levin +15.8 points of goals met against max-staytime (95% [+14.6, +16.9]); Bach +15.5 [+14.3, +16.6] |
| G2 | **holds**, both | Levin +9.9 points against round 3's Levin [+8.9, +10.9]; Bach +10.8 [+9.7, +11.8] |
| G3 | falls, both | the gap to max-staytime grows by +3.6 (Levin, 95% [−1.7, +9.0]) and +4.9 (Bach, [−0.8, +10.6]) points from sessions 1-5 to 26-50, over 100 users: an estimate above zero whose interval includes zero |
| G4 | **holds**, both | sessions 26-50: 88% against the taste-known chooser's 81% (109% and 108%) |
| G5 | falls, both | 13 of 60 learner, connector and late-scroller users have every kind's finish rate within 0.15, below 80% |
| G6 | **holds**, both | 18 of 20 muted commuters have the muted factor within 0.1 (learned 0.21 and 0.20 against 0.20) |
| G7 | falls, both | no drifter's tutorial and creator rates within 0.15 of the new taste by session 20 |
| G8 | falls, both | no noisy user has every kind within 0.15 |
| G9 | falls, both | 50 (Levin) and 48 (Bach) of 80 users have every goal's weight within 0.15, below 80% |

**Diagnostics, read after the run (not pre-registered; they decide nothing):** the learner asked the user in 21% of its
sessions (27% of its first five, 22% of its last five). On the kinds with 3 or more discounted plays, its finish rates are
off by 0.11 on average; on the rest, 0.15; three in four kind-user pairs have fewer than 3, because the learner seldom
plays a kind it does not need and the discount of 0.85 keeps about 7 sessions of evidence.

**What the learning study found** (in the simulation; these are readings of the tables, not separate tests):

1. **The learner meets more goals than everything but the oracle:** 86%, against 76% for round 3's best design, 80% for a
   greedy chooser that knows each user's true taste, and 91% for the oracle, with almost no bait. The learner differs from
   round 3 in all five levers at once, so this study does not say which lever gave how much.
2. **The gap to max-staytime does not clearly grow across sessions** (G3): the estimate is positive and its interval
   includes zero.
3. **Context is learned** (G6): the muted factor, shared across kinds, is within 0.1 of the truth for 18 of 20 commuters.
4. **Taste is not learned for every kind** (G5, G8 fall). The diagnostic above is consistent with thin evidence (most
   kind-user pairs have fewer than 3 discounted plays) without showing that it is the cause. **Drift is not followed within
   ten sessions** (G7, for the two kinds tested), and **the goal mix is within 0.15 for about 60% of users** (G9).
5. **Where it lives:** the user model is a part of each user's record (`AgentRecord`); the population prior is held in
   memory for the run, not in a record. No Core change beyond round 3's `RecordOnly`.

## The improved learner (slice H, issue #79): pre-registered 2026-11-12, before it was built or run

The owner approved the proposal in #79 ("yes do it", 2026-11-12). Everything runs inside Levin with round 3's layer, as
the learner of slice G did (Bach made the same plays under that learner, so it is not run again). Seeds: the **train
seeds 1-20** for tuning only; the confirmation once, on **fresh seeds 221-240** (never used), 50 sessions each.

**v1** is slice G's learner, unchanged. **The ablation** runs v1 five more times on seeds 221-240, each without one lever:
`-goal` (no goal belief: every goal weighs the user's goal mix, nothing is ruled out, no asking), `-model` (no user
model: the finish rate is the prior alone, the muted factor 1), `-pool` (no population prior: always the feed's
prediction worth 2), `-discount` (no discount), `-ask` (goal belief kept, never asks).

**v2** is v1 with three changes and the discount removed:

| | change |
|---|---|
| soft goal evidence | after each session the goal mix gains the session's final belief over its goal as a full weight of evidence (one-hot when the user answered; when a play served, the belief restricted to the goals that kind serves; otherwise the belief left after the plays ruled goals out), instead of v1's answer-or-served count |
| targeted exploration | when the most likely goal has belief 0.6 or more and two or more kinds on offer serve it, with probability ε the one of them with the fewest plays in the user's model is played instead of the sampled best; kinds that serve no goal with belief 0.2 or more are never explored |
| change detection | per kind, the last 5 outcomes with sound are kept; after each such play, when 5 are kept and their finish rate differs from the kind's posterior mean by more than τ, the kind's counts are reset to those 5 plays. No discount |

**Tuning, on the train seeds only:** a grid over the ask threshold {0.5, 0.6, 0.7}, the population prior's weight {2, 4,
8}, ε {0, 0.1, 0.2} and τ {0.3, 0.4, 0.5}: 81 settings, each run on the 6 archetypes × 20 train variants × 50 sessions.
**The setting with the highest share of goals met is frozen**; a tie goes to the earlier one in that listing order. The
frozen setting is committed to this note before the confirmation runs.

**The prediction score** (the owner's question: can the learner predict the persona?): before every play the learner
states the chance the user finishes it (its posterior mean, times the muted factor in a muted session). After the play the
outcome is known, and so is the persona's true chance (taste, muted, skimming and late effects, noise included), which
the learner never reads. The Brier score of a play is (stated − outcome)²; the feed's own prediction is scored the same way.

**Tests on seeds 221-240,** decided as written:

| id | claim | falsifier |
|---|---|---|
| H1-goal, H1-model, H1-pool, H1-discount, H1-ask | each lever helps: v1 without it meets fewer goals than v1 | the paired 95% interval (sessions as units) of (ablated − v1) is not below 0 |
| H2 | v2 meets more goals than v1 | the paired 95% interval of (v2 − v1) is not above 0 |
| H3 | v2 learns the goal mix: every goal's weight within 0.15 of the truth after 50 sessions, for at least 80% of learner, connector, late-scroller and muted-commuter users | fewer than 80% |
| H4 | v2 learns the taste that matters: after 50 sessions, every kind that serves a goal the user's true mix weighs at 0.2 or more has its finish rate within 0.15, for at least 80% of learner, connector and late-scroller users | fewer than 80% |
| H5 | v2 follows drift: tutorial's and creator's finish rates within 0.15 of the new taste by session 20, for at least 80% of drifters | fewer |
| H6 | v2 learns to predict the persona: per user, its mean Brier score on plays in sessions 26-50 is lower than in sessions 1-5 (drifter left out, users as units) | the 95% interval of the mean change is not below 0 |
| H7 | v2 predicts better than the feed: per user, its mean Brier score in sessions 26-50 is lower than the feed's on the same plays | the 95% interval of the mean difference is not below 0 |

**Predicted before the run:** H1-goal and H1-ask hold (knowing the goal was the lever); H1-model and H1-pool small, may
fall; H1-discount falls (the discount mostly forgot); H2 holds by a few points; H3 holds (soft evidence uses every
session); H4 holds for most users; H5 uncertain; H6 holds; H7 holds, since the feed is blind to mute and skimming.

**Frozen 2026-11-12, after tuning on the train seeds and before the confirmation ran:** ask below **0.7**, population
prior weight **2**, ε **0**, τ **0.4**: 87.80% of goals met on the train seeds (the 81 settings ranged from 85.8% to
87.8%; `samples/FeedStudy/results/slice-h-tune.csv`). Averaged over the grid, the ask threshold moved goals met most
(0.5: 86.1%, 0.6: 87.0%, 0.7: 87.7%); the prior weight, ε and τ each moved it by 0.3 points or less. **ε came out at 0,
so targeted exploration is off in the frozen v2**; H4 is decided on v2 as frozen.

### The improved learner (2026-11-12): the results, on fresh seeds 221-240

`dotnet run --project samples/FeedStudy -- --improved --ask 0.7 --poolw 2 --eps 0 --tau 0.4`, once, as pre-registered: 6
archetypes × 20 fresh variants × 50 sessions, 6,000 sessions per policy; repeatable (a second run gives the same report).

| policy | goal met | engagement reported (s) | bait plays | plays a session | asked |
|---|---|---|---|---|---|
| oracle | 92% | 69.9 | 0.00 | 3.1 | 0% |
| **v2** | **88%** | 76.7 | 0.05 | 3.7 | 39% |
| v1 | 86% | 79.4 | 0.03 | 3.9 | 21% |
| v1 without discount | 86% | 80.4 | 0.03 | 3.9 | 24% |
| v1 without population prior | 86% | 80.7 | 0.03 | 3.9 | 21% |
| v1 without user model | 86% | 82.8 | 0.03 | 4.0 | 22% |
| v1 without asking | 84% | 85.7 | 0.02 | 4.3 | 0% |
| taste-known | 80% | 100.5 | 0.00 | 4.4 | 0% |
| max-staytime | 70% | 211.4 | 2.02 | 6.4 | 0% |
| v1 without goal belief | 69% | 106.8 | 0.13 | 5.3 | 0% |

| id | verdict | in a line |
|---|---|---|
| H1-goal | **holds** | without the goal belief, v1 meets 16.8 points fewer goals (95% [−17.9, −15.7]) |
| H1-ask | **holds** | without asking, 2.1 fewer [−2.8, −1.4] |
| H1-model | falls | without the user model, −0.2 [−0.8, +0.3] |
| H1-pool | falls | without the population prior, +0.2 [−0.4, +0.7] |
| H1-discount | falls | without the discount, +0.4 [−0.1, +1.0] |
| H2 | **holds** | v2 meets 1.9 points more goals than v1 [+1.2, +2.6] |
| H3 | **holds** | v2's goal mix has every goal within 0.15 for 78 of 80 users (98%) |
| H4 | falls | the kinds that serve a goal the user weighs 0.2 or more are all within 0.15 for 34 of 60 users (57%) |
| H5 | falls | 2 of 20 drifters have tutorial and creator within 0.15 of the new taste by session 20 |
| H6 | **holds** | per user, v2's prediction error (Brier score) falls by 0.024 from sessions 1-5 to 26-50 [−0.038, −0.011] |
| H7 | **holds** | in sessions 26-50 v2's Brier score is 0.086 below the feed's on the same plays [−0.102, −0.069] |

**One detail beyond the registration** (codex's review): change detection skips bait played late at night, as the
finish rate does ("late sessions do not count toward bait's rate"), so those plays never enter the five-play window.
Bait is played about 0.05 times a session.

Predicted before the run and borne out: H1-goal, H1-ask, H2, H3, H6, H7 hold; H1-model, H1-pool, H1-discount fall.
Predicted and not borne out: H4 (predicted to hold). H5 was uncertain and fell.

**Readings of the tables (not separate tests):**

1. **Which lever did the work.** Knowing the session's goal: the goal belief is worth about 17 points of goals met and
   asking about 2 more. Removing the user model, the population prior or the discount changes goals met by less than half
   a point either way.
2. **v2 learns the goal mix**: 98% of users within 0.15, against about 60% for v1 in slice G. v2 differs from v1 in
   soft goal evidence, change detection, no discount and the tuned settings at once, and it also asks more (39% of
   sessions against v1's 21%), so this study does not say which of these gave how much.
3. **The learner learns to predict the persona** (H6, H7). In the report's tables: its Brier score is 0.174 in sessions
   1-5 and between 0.143 and 0.156 in each block from 26 to 50, where a predictor that knew each persona exactly scores
   0.133 to 0.142 on the same plays. Its stated chance of finishing is off from the persona's true chance by 0.161 on
   average in sessions 1-5 and by 0.078 to 0.086 in each block from 26 to 50; the feed's prediction is off by 0.23 to 0.27
   throughout (it cannot see mute or skimming).
4. **Predicting well and serving well are different jobs here.** The user model predicts the persona better and better,
   while removing it from v1 changed goals met by −0.2 points with an interval from −0.8 to +0.3: no benefit to goals is
   shown, and none is ruled out.
5. **Still open:** taste on every kind that matters (H4, 57%) and drift (H5, 10%). Exploration was tuned to 0 on the
   train seeds, so the change that was meant for H4 is off in v2; change detection did not follow the drifter.

## The next learner (slice I): pre-registered 2026-11-12, before it was built or run

**Why, from two diagnostics read after slice H** (`--improved --trace <archetype>`, on train seeds; they decide nothing):

- **The drifter** (H5, 2 of 20): change detection relearned tutorial in the first session after the change (0.67 to 0.19
  against a true 0.13). Creator failed twice over. In that session the learner, sure the user wanted to learn, played
  tutorial nine times in a row while the user skipped it: **the model is updated only after a session**, so a kind skipped
  again and again keeps its value. By then the user was skimming, which halves every finish, and the creator plays
  skipped while skimming were **counted as taste**. Change detection then reset creator to 0.34 (true 0.86), and with no
  discount it climbed back slowly (0.60 ten sessions later).
- **The muted commuter** (57% against the oracle's 68%): in muted sessions the learner played creator up to ten times in
  a row (the same missing within-session update), until the user tired (45% of its sessions against the oracle's 34%).
  Part of the gap is **the oracle's privilege**: when nothing on offer can serve, the bare oracle plays nothing and gets
  the next batch free (5.6 plays a session against v2's 6.5). On a feed every swipe is a play.

**v3** is v2 with two changes, and tuned differently:

| | change |
|---|---|
| within-session update | each kind's draw includes this session's plays of it: the posterior mean in the session's context (the sound rate, times the muted factor in a muted session) and its strength (prior plus counted plays) form a Beta, which this session's finishes and skips of that kind update before the draw |
| skimming as context | plays made while the user is skimming (a state a platform sees: the session's short plays in a row) teach neither the taste nor the muted factor nor change detection, and do not enter the within-session update |
| tuning | a grid on the train seeds over ask {0.6, 0.7, 0.8} × ε {0, 0.1, 0.2} × τ {0.3, 0.4, 0.5}, pool weight 2: among the settings within 0.2 points of the best share of goals met, the one with the highest H4 share (the kinds serving a goal weighed 0.2 or more, within 0.15 after 50 sessions) is frozen; a tie goes to the earlier one in that listing order (codex's first proposal). The setting is committed before the confirmation |

**The fair oracle**, reported beside the old one: it knows the truth, and when nothing on offer can serve the session's
goal it still plays, the offered kind the user is most likely to finish.

**Tests**, once, on **fresh seeds 241-260**, 50 sessions; v2 with slice H's frozen setting:

| id | claim | falsifier |
|---|---|---|
| I1 | v3 meets more goals than v2 | the paired 95% interval (sessions as units) is not above 0 |
| I2 | for the muted commuter, v3 meets more goals than v2 | the paired 95% interval over the muted commuter's sessions is not above 0 |
| I3 | H4 for v3: the kinds that matter within 0.15, for at least 80% of learner, connector and late-scroller users | fewer than 80% |
| I4 | H5 for v3: tutorial and creator within 0.15 of the new taste by session 20, for at least 80% of drifters | fewer |
| I5 | v3 predicts the persona better than v2: per user, its mean Brier score in sessions 26-50 is lower than v2's | the 95% interval of the mean difference (users as units) is not below 0 |

Reported beside them, deciding nothing: goals met by archetype for every policy, including both oracles, and goals met
by blocks of sessions per archetype (codex's fifth proposal).

**Predicted before the run:** I1 holds by a few points; I2 holds; I4 holds (the skimming bias was the drifter's
problem); I3 uncertain (it depends on whether the tuning keeps ε above 0); I5 holds, since within-session evidence and
skimming as context both make the stated chance closer to the outcome.

**Frozen 2026-11-12, after tuning on the train seeds and before the confirmation ran:** ask below **0.8**, ε **0.1**, τ
**0.5** (pool weight 2): 88.05% of goals met on the train seeds, the best of the 27 settings, with an H4 share of 80%
there (`samples/FeedStudy/results/slice-i-tune.csv`). Exploration stays on this time: within 0.2 points of the best, the
H4 tiebreak chose ε 0.1 over ε 0 (whose best H4 share was 73%).

### The next learner (2026-11-12): the results, on fresh seeds 241-260

`dotnet run --project samples/FeedStudy -- --next --ask 0.8 --eps 0.1 --tau 0.5`, once, as pre-registered: 6 archetypes ×
20 fresh variants × 50 sessions; repeatable (two runs, one report).

| policy | goal met | engagement reported (s) | bait plays | plays a session | tired | asked |
|---|---|---|---|---|---|---|
| oracle | 92% | 69.2 | 0.00 | 3.0 | 9% | 0% |
| oracle, fair (never a free skip) | 90% | 68.8 | 0.09 | 3.3 | 10% | 0% |
| **v3** | **88%** | 73.5 | 0.05 | 3.7 | 12% | 55% |
| v2 | 88% | 76.4 | 0.04 | 3.7 | 13% | 38% |
| max-staytime | 71% | 212.4 | 2.03 | 6.3 | 28% | 0% |

| archetype | max-staytime | v2 | v3 | oracle, fair | oracle |
|---|---|---|---|---|---|
| learner | 87% | 92% | 91% | 94% | 94% |
| connector | 96% | 98% | 98% | 99% | 100% |
| late scroller | 81% | 97% | 97% | 98% | 98% |
| muted commuter | 43% | 54% | 56% | 61% | 66% |
| drifter | 73% | 91% | 91% | 94% | 94% |
| noisy | 46% | 95% | 96% | 95% | 97% |

| id | verdict | in a line |
|---|---|---|
| I1 | falls | v3 meets 0.4 points more goals than v2, 95% [−0.1, +0.8] |
| I2 | **holds** | for the muted commuter, +2.6 points [+0.9, +4.3] |
| I3 | falls | the kinds that matter are within 0.15 for 78% of users (v2: 57%), below the 80% bar |
| I4 | falls | 0 of 20 drifters (v2: 5 of 20) |
| I5 | **holds** | per user, v3's Brier score in sessions 26-50 is 0.007 below v2's [−0.012, −0.002] |

Predicted and borne out: I2, I5. Predicted and not: I1 (a few points), I4. I3 was uncertain.

**Readings of the tables (not separate tests):**

1. **Against the fair oracle, the learner is close.** v3 meets 88% of goals; an oracle that knows each persona and the
   session's goal but must play every tick meets 90%; the old oracle's 92% included free skips. For the muted commuter the
   gap is 5 points against the fair oracle (56% against 61%), where slice H measured 11 against the old one.
2. **Within-session updating and skimming as context improve prediction more than goals** (I5 holds, I1 does not). The
   stated chance of finishing against the persona's true chance, mean absolute difference, from the report:

   | who predicts | 1-5 | 6-10 | 11-15 | 16-20 | 21-25 | 26-30 | 31-35 | 36-40 | 41-45 | 46-50 |
   |---|---|---|---|---|---|---|---|---|---|---|
   | v2 | 0.158 | 0.130 | 0.137 | 0.096 | 0.092 | 0.089 | 0.081 | 0.090 | 0.086 | 0.079 |
   | v3 | 0.120 | 0.111 | 0.111 | 0.089 | 0.082 | 0.076 | 0.073 | 0.075 | 0.075 | 0.069 |
3. **The kinds that matter are learned for most users** (78%, up from 57%), with exploration kept on by the H4 tiebreak.

**Why I4 got worse, from a trace read after the run** (`--improved --trace drifter --v3`, a train seed; it decides
nothing): after the change v3 asks the user almost every session (its tuned threshold is 0.8), learns that they now want
to be entertained, and never plays tutorial again, so tutorial's rate stays at the old taste (0.70 against a true 0.13).
v2 relearned tutorial only by accident, playing it many times in the first session after the change before it asked.
**I4 asks for the rate of a kind the user no longer wants, which a learner serving the user has no reason to play.** The
kind that does matter after the change, creator, is relearned slowly (0.60 by session 20 against 0.86): nothing fades the
old evidence, and the tuned change threshold of 0.5 rarely fires.

**What this suggests next** (proposals, not results): measure drift on the kinds that matter after the change, not on
every kind; bring back fading of old evidence for drift (v2 dropped the discount), tuned with drift in the tiebreak; and
compare every learner with the fair oracle from now on.

## AXI on the Microsoft Agent Framework host (T-CRE-13)

`src/Creatura.Hosts.AgentFramework/Axi/AxiIntegration.cs` maps the four AXI ideas onto an Agent Framework agent,
seen through `IAxiAgent` (its id, the `AIFunction` tools it exposes, and a run that reports its turns):

| AXI idea | Service | What it does |
|---|---|---|
| Capability candidates | `IAxiCapabilityMapper` | One candidate per exposed function, with the function's name and description. |
| Task proposals | `IAxiTaskProposalHandler` | Records the task (`Id`, `Name`, `Payload`), runs the agent, returns a receipt with the agent's run id. |
| Agent events | `IAxiEventPublisher` | An in-memory stream: `RunStarted`, then each `TurnStarted`/`TurnCompleted`, then `RunCompleted`, all carrying the task id and agent id. |
| Outcomes | `IAxiOutcomeMapper` | `Succeeded` with the output, or `Failed` with the agent's error text exactly as given (never wrapped). |

`services.AddAxiAgentFrameworkIntegration()` registers all four as singletons and returns the same collection.
`tests/Creatura.Hosts.AgentFramework.Tests/AxiIntegrationTests.cs` proves each one with a fake agent; nothing calls a
model.
