# Reading: one spirit, one vessel

**Status:** reading note, and the four claims it named are now a test, a sample and one prompt change; no experiment
changed the design. Written 2026-11-30.

**Source:** Joscha Bach, *Joscha Bach on the Bible, emotions and how AI could be wonderful*, Vance Crowe podcast,
YouTube `4H1L2Bpltbs`, 1:49:13, published 2024-05-08. Quoted from YouTube's auto-generated English captions, so the
wording is close but not exact; timestamps are the captions'. The full transcript is kept outside this repository at
`~/Documents/transcripts/2026-11-30-bach-vance-crowe-4H1L2Bpltbs.txt` (the first 90 seconds are the host's ad).

The video describes possession: a spirit over a substrate, a person as a simulacrum inside an outer mind's world
model, and the move from many spirits that may possess you to **one spirit that is allowed to**. This note reads that
description against Creatura, whose vocabulary already has the vessel, the spirit's identity and the tribe's record,
and says where the description is already built, where it contradicts the results, and what it would have the
framework test next.

## The account in the video

1. **The spirit and the substrate** (04:11–06:35). Genesis opens with "this creative spirit, hovering over the face of
   the water". Water, he argues, is the substrate: "the substrate is our brain, our neurons". The text then describes
   an uninitialised network — *tohu va-bohu*, no structure — being given contrast, then light and dark, then
   dimensions, then a world; consciousness is "both the dreamer and the thing that is being dreamt".

2. **The person is a simulacrum in an outer mind's world model** (13:38–15:34). The outer mind keeps the score and
   reconfigures the character through emotions the character cannot veto; "this simulacrum of a being that cares and
   experiences, that's us". The self is the puppet the outer mind hands tasks to, and it does not author its own
   motives.

3. **One allowed possessor** (15:44–16:08). In polytheist societies there are "multiple entities that can possess you
   in addition to your personal self". What the Hebrews found, in his reading, is the opposite rule: "we only have a
   single entity that is allowed to possess you in addition to your personal self, and that's a tribal spirit" — tied
   to the outer mind and "synchronized across the tribe". The cheapest way to synchronise it is rational discourse;
   the other is vibing, empathetic resonance, as in a cult.

4. **A god is a multi-mind self** (17:36–17:59). "A god is an entity that possesses multiple minds and can move across
   minds. It's a multi-mind self" — a tool for coordinating people at a scale one mind cannot reach. Later
   (53:58–54:50) the same idea from the inside: merging with "the best possible agent" is a choice, and refusing it is
   a choice to be a smaller entity that "can only possess a small part of the physical universe".

5. **Possession is bounded, and the bound is not debuggable** (54:51–55:22, 1:01:24–1:01:34). Each demon "defines
   themselves as an alternative to … what actually should be done"; a bubble in which they cannot integrate is hot,
   which is why "hell" is hot — "because of the friction between the demons". On the good side the same bound protects
   the agent: the system that generates emotion is insulated from voluntary access, so you cannot simply decide to be
   happy, and it is "wrapped into a big ball of stupid, so you don't go in and debug it too early".

6. **The vessel that makes the person** (1:04:05–1:05:28). You transcend the person not by switching it off but by
   "creating agency over the whole system", by seeing "that you are actually a vessel to create a person" and having
   agency over how that person is made. Enlightenment, in this telling, is experiencing your experience as a
   representation you generate.

7. **Simulacra that can know they are virtual** (1:03:25–1:04:01). LLMs are "not intelligent agents … but they're
   pretty good simulacra of them". A persona can be built that does not know it is virtual and does not exist, or "you
   can also set it up in such a way that it knows that it's virtual and reflects on this".

## Where Creatura already stands

| the video | Creatura | where |
|---|---|---|
| the substrate | `Vessel`: the model half and the hardware half; a truck as a `Machine` — "the vessel says what an agent runs on" | `src/Creatura/Core/Identity.cs`, `docs/design-cells.md`, `docs/design-machine-vessels.md` |
| the spirit | `CreaturaId`, `Identity` (role, principal, open commitments) and `SelfModel` — "identity is worn, not given" | `src/Creatura.Cells/CreaturaId.cs`, `Identity.cs`, `SelfModel.cs` |
| the outer mind that keeps score | the regulator and the control layer: judge by effect, reshape the visible tools, veto a hand-off | `src/Creatura/Core/ControlLayer.cs`, `Regulator.cs` |
| one allowed possessor | one regulator in the loop, one answer from the seat, one action into the world per tick, one claim per truck | `ReferenceLoop.cs`, the convoy |
| the spirits that may not possess | the designs and the model's proposals: alternatives, recorded as held, vetoed, unrouted | `PolicySuggestion`, `Hold`, `Vetoed`, `Unrouted` |
| the multi-mind self | the cell network: a creature id survives a change of vessel, seat or host tool, and ledgers merge as a union with "no leader, no consensus" | `docs/design-cells.md` |
| the insulated system | set points, the two-way judge, hypotheses stated before the code: the agent cannot rewrite the judge | `JudgeRule`, the batteries |
| a simulacrum that knows | the seat is told "You are the decision component of an autonomous agent", and asked for the limits of the model it runs as | `src/Creatura.Seats/ModelPolicy.cs`, `Biology.cs` |

## What the reading adds

### 1. The results already argue for one possessor, not for three minds

M7 and N6 are the two failures that matter here: the designs delivered about as much as the plain loop and acted on
*more* lies. In the video's terms the designs are additional entities, each defining itself as an alternative to what
should be done, and none of them is the entity allowed to possess the vessel. The arms that worked were not inner
voices: distrust by road, the takeover, the hand-off, the warning. Those are institutions — rules about what the
vessel may believe and what it is committed to — not better deliberation.

That is the video's point read strictly. "One spirit" is a claim about **authority over the body**, not about how many
voices deliberate. Creatura changed the deliberation (one loop, three minds) and left the authority where it was; the
battery says the deliberation was not the bottleneck.

### 2. Possession is already a per-tick fact, and is worth stating as one

The loop admits exactly one action into the world per tick: offer, shape, ask the seat, admit, gate, act, judge. The
seat may only name a tool the vessel shows it; a hidden tool "is refused and never obeyed". The ledger is the
opposite: every cell writes, the union is the agreement, and the reader decides what an entry means.

So the framework already draws the line the video draws: **many writers to the record, one possessor of the world per
tick**. Writing it down as a rule would make the extensions' rights explicit — `RoadDistrustExtension` may hide a road
and write a warning, but it may not drive the truck — and would give the phrase "one spirit" something to fail
against.

### 3. The principal is the god in this picture

Read the video's god back into `Identity`, and the fields stop being administrative. "A god is an entity that
possesses multiple minds and can move across minds": that is the **principal**. All of the owner's cells are its
vessels; the ledger is what it is synchronised across; a `CreaturaId` is the vessel's own name for the spirit that
speaks through it, and `Role` is what that spirit does while it is there. The model in the seat is none of these
things — it is the voice, and it changes without the identity changing.

Two consequences. First, `OpenCommitments` belongs to the principal and not to the model, which is why seeding it from
`Identity` and never letting a run invent one is right. Second, the video distinguishes two ways to synchronise the
tribe: rational discourse, and vibing. Creatura's warning is discourse because it carries
`WarningPayload(Subject, Evidence)`, is signed, and the reader judges it; a warning without evidence, or a shared mood
between cells, would be vibing. The `Evidence` field is what keeps the tribal spirit honest, and any future entry kind
that spreads a belief should be held to the same bar.

### 4. The half that was not built: a spirit that changes vessel

`CreaturaId` survives a move to another vessel, seat or host tool, and the design note says it plainly. The ledger is
signed by a cell key generated on the vessel and never copied off it, so "the same agent?" has an answer across
machines. What has no test is whether the **commitments** survive: the open claim, the distrust of a road, the stage. A
hand-off today is a claim written, not a spirit moved.

This is the one thing the video supplies that the design note only gestures at. It is now tested at the cells layer,
where the move lives: [OneSpiritTwoVesselsTests](../tests/Creatura.Cells.Tests/OneSpiritTwoVesselsTests.cs) and the
runnable [samples/VesselMove](../samples/VesselMove/Program.cs), which `tools/try-one-spirit.sh` runs. The convoy's
version — move a truck's cell to another truck mid-run and watch the world, the judge and the other trucks — is still
not built, and stays on the list.

### 5. A persona that does not know it is virtual will defend itself as a person

The seat already says "decision component", and `Biology` asks the model for the limits of the model it runs as — the
right side of the video's line. The risk is at the seam. `SelfModel` gives a model a role, a principal and open
commitments; a model given those will confabulate continuity it does not have — no memory beyond the trace, no
persistence beyond the ledger, a vessel that can be swapped underneath it — and will defend the confabulation as
identity, because that is what a person does.

The design rule the video suggests: tell the seat what it is *not*, in the same place it is told what to do, every run.
Not "you are not conscious" (unprovable and beside the point), but "your continuity is the ledger, your memory is the
trace, your body may change, and the goal is not yours to rewrite".

### 6. Alignment, in the video's terms, is the childproofing Creatura already does

He calls the safe systems "childproof", and notes that childproof also means not very powerful; he notes that the
emotion system is insulated because a voluntary one would let you cheat. Creatura makes the same claim in engineering
clothes: the judge reads the world and not the report, the ledger is append-only and the reader decides what it means,
and the hypotheses are registered before the code so the author cannot cheat either. That is the strongest
alignment-shaped claim in the repository and it is currently implicit.

## Hypotheses, stated before any code

| id | claim | falsifier |
|---|---|---|
| V1 | exactly one authority puts an action into the world per tick, even when a design, an extension and a seat each propose one | any tick with two applied actions, or an action a veto cancelled reaching the world |
| V2 | a spirit survives its vessel: truck 2's cell moved to truck 3 mid-run keeps its claim, and neither the world nor the judge records a new agent | the claim dropped or made twice, or a `Hello` with a new creatura id counted as a second agent |
| V3 | more spirits in one vessel do not make it better: two designs co-present deliver no more and act on no fewer lies than one (N6, generalised) | co-presence delivers more, or acts on fewer lies |
| V4 | the only thing that profitably crosses vessels is a warning about the world, not an opinion about the goal | a crossing that changes deliveries without a warning |

## Results (2026-11-30)

| id | verdict | what it rests on |
|---|---|---|
| V1 | **held** | `OnePossessorTests`: five designs over twenty ticks each, and the seat-plus-extension run; no tick names two tools. The tick that reaches the contract also writes an `acted` row named "contract met", so the test counts tool ids in the world, not rows. |
| V2 | **held** | `OneSpiritTwoVesselsTests`, the sample and `tools/try-one-spirit.sh`: the home carried to a second vessel keeps the creatura id, adds a stay, and the moved cell's progress and release continue the claim the old cell made — one creatura, two vessels on the path of the work. |
| V3 | **held by construction** | No code was needed. `Regulators.Join` refuses two framers — "a creature has one trace" — and every shipped design is a framer, so `JoinTests.TwoFramersCannotShareOneCreature` already asserts exactly the Bach-and-Levin join. The hybrid is the shipped way to be both, written as one regulator, and the closed batteries have its verdict (H3: it scored lowest in every set but one). |
| V4 | **held** | The second battery's W1 and W2: 9 road lies prevented, 0 left. The one confirmed instance of the video's multi-mind self: a warning crosses vessels and changes what they do, without any of them becoming it. |
| V5 | **built** | `ModelPolicy.SystemPrompt` now says what the seat is not — no identity, no memory past the record, a vessel that can change, a goal it may not rewrite — and `ModelPolicyTests.TheSeatIsToldWhatItIsNotWhateverTheProtocol` holds it in both protocols. |

The one change that alters behaviour is V5, and it is not free: a model told its continuity is the record may answer
"unknown" more often than one told it is an agent. Arm S's readings were taken without the paragraph, so a new reading
belongs to a new arm, not to a rerun of S.

What the tests do not cover: an extension that calls `IWorld.Act` itself. Extensions are handed the world and trusted
not to act; V1 pins the loop's one possessor, not a rogue's. Nor does V2 move a cell in the convoy, where the trucks
have their own vessels, keys and claims; that arm is still unbuilt.

## What this note is not

Not a claim about the Hebrews, the Bible, or anyone's mental health. Not a claim that Creatura should keep one design;
the designs stay, as proposals, and the models stay in the seats. What the video changes is what the framework says
about them: a vessel may hear many spirits and must be possessed by one; the record is where they may all write; and
the test of a spirit is whether it keeps its commitments when the vessel changes.
