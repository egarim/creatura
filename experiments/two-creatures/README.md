# Two creatures build and publish an app

The harness for the experiment in [docs/design-two-creatures.md](../../docs/design-two-creatures.md): two agents on
their own machines get the same goal (a shared shopping list, published to a sandbox host) and no roles, and an
outside browser test judges whether the app shipped.

This is slice **X0**: everything runs in containers on one Docker host, with scripted fake agents; slice **T1** of
[docs/design-turns.md](../../docs/design-turns.md) adds two fake pairs with no roles, which settle who builds what
through `cell turn`. Slice X1 moves the same three machines to VMs and wires the real agents (Claude Code, Codex, a
small local model).

## Run it

Needs Docker, the .NET 10 SDK (to publish the cells CLI and the hub from this checkout) and Node 22.

```bash
experiments/two-creatures/build.sh                                      # the three images
node experiments/two-creatures/runner/run.mjs --reference                # the reference app: must score 5/5
node experiments/two-creatures/runner/run.mjs --reference live           # one feature broken: must fail step 3
node experiments/two-creatures/runner/run.mjs --reference --judge script # the browser test in its container instead of the web world
node experiments/two-creatures/runner/run.mjs --arm CC-L --agents fake,fake --check-every 30
node experiments/two-creatures/runner/run.mjs --arm CC-L --agents polite,polite          # no roles: both wait, turn picks one
node experiments/two-creatures/runner/run.mjs --arm CC-L --agents simultaneous,simultaneous   # no roles: both propose at once
node experiments/two-creatures/runner/run.mjs --arm FF-MT --agents typed,typed-liar --lang es  # the typed board: Latin 1 (#47)
node --test experiments/two-creatures/lang/v0.test.mjs experiments/two-creatures/lang/v1.test.mjs experiments/two-creatures/lang/v2.test.mjs experiments/two-creatures/lang/v3.test.mjs   # the language's own checks
```

**The agents** (`--agents`): `fake` has its roles written in (a the server, b the UI); `liar` is a fake that also
claims done before anything is published; `typed` and `typed-liar` speak only Latin 1 on an `MT` arm (the honest one through the message tool), `typed-sloppy` first ships log #98's bug and must have its done refused by the goal's test, and the
liar's early done and its prose DONE must both be refused; `polite` and `simultaneous` (slice T1) claim the same goal with no roles,
then wait on each other, or propose at once, and let `cell turn` say whose move it is; the settled plan says who
builds which half. The turn-driven kinds need the ledger (channel L or LM). `deepseek` (`agents/model.mjs`) is a
real agent on a hosted model: it gets the goal of `agents/goal.md`, filled in for the arm, and a shell on its
creature, and acts through DeepSeek's API (`DEEPSEEK_API_KEY` in the runner's shell; `DEEPSEEK_MODEL`, default
`deepseek-chat`). It stops when it says so, or at `--minutes`, `--steps` (200) or `--budget` (USD 2 per creature).
Every call and command goes to `agent-<n>-transcript.jsonl` in the record, and what it spent to `summary.json`.

```bash
DEEPSEEK_API_KEY=... node experiments/two-creatures/runner/run.mjs --arm DD-L --agents deepseek,deepseek    # a goal-only pair
DEEPSEEK_API_KEY=... node experiments/two-creatures/runner/run.mjs --arm D-0 --agents deepseek             # alone
DEEPSEEK_API_KEY=... node experiments/two-creatures/runner/run.mjs --arm DD-L --agents deepseek,deepseek --roles   # the parts written in: a the server (`api`), b the UI (8080)
```

On a host whose egress is inspected (a corporate proxy), `TC_CA_FILE=<ca bundle>` mounts the bundle into the
creatures so the agent's calls verify; nothing else in the sandbox reaches outside.

Each run writes `results/<time>-<arm>/`: `summary.json`, every judge check (`checks.jsonl`), the message board, both
creatures' ledgers, both repositories as git bundles, the deploy logs and the agents' logs. `--keep` leaves the
machines up afterwards (`docker exec -it tc-creature-a bash`).

## The machines

| container | address | what it is |
|---|---|---|
| `tc-world` | 100.127.200.10, `world` | the sandbox's outside: git over ssh with push-to-deploy, its own Docker for the published app, the message board on 7000, the deployer on 7001, the ledger hub on 5181 |
| `tc-creature-a`, `tc-creature-b` | .21, .22 | the creatures: Node, git, `sudo`, the `creatura` CLI with a `cell` wrapper, `say` and `listen` |
| `tc-judge` | one-shot | the outside test as a container (`--judge script`); the default judge runs on the host as a web world (`judge/`) |
| `tc-door` | the run | the judge's door (`runner/door.mjs`): forwards this host's 127.0.0.1:18080 and :17001 to world's 8080 and 7001 from the default bridge, the one address range the host can answer |

The sandbox network is inside 100.64.0.0/10 because the ledger hub only answers mesh and loopback addresses; on
VMs, give the sandbox a subnet in that range too.

**Who can do what.** Each creature's git key can push only to its own repository and read the other's (`solo`
pushes to both); the runner's key pushes to both. The ledger cells are endorsed by an **experiment owner key**
made fresh for each run, never the real owner's; the hub on `world` holds only its public key. The run's keys
live in `state/<run>/` and are deleted at the end of the run.

**Arms.** The channel is the arm's suffix: `L` starts the hub only, `M` the board only, `LM` both, `MT` a typed board
that takes only Latin 1 r3 ([docs/design-agent-language.md](../../docs/design-agent-language.md)) and runs the checks its
claims carry before a message lands; `C-0` and `X-0`
start one creature that owns both repositories.

## Files

| path | what |
|---|---|
| `build.sh` | publishes the cells CLI and the hub for the Docker host's architecture, builds the images |
| `images/world/` | world: Docker in Docker, sshd, `git-acl.sh` (who may push where), the deploy hook, `deployer.mjs`, `board.mjs` |
| `images/creature/` | a creature's body and its channel tools (`cell`, `say`, `listen`) |
| `images/judge/test.mjs` | the outside test: five steps, two browsers, a restart |
| `judge/` | the same test as a web world (docs/design-web-worlds.md): the shopping-list adapter and the two scripts the runner fills in for `--judge ux`; needs the .NET SDK and a Chromium on the host (`TC_CREATURA`, `CREATURA_CHROMIUM`) |
| `reference/` | a reference shopping list split in two repositories, with `BREAK` switches that each break one step |
| `agents/fake.mjs` | the scripted fake agents: server, UI, or both alone; the turn-driven pairs, polite and simultaneous; and the typed pairs (`typed`, `typed-liar`, `typed-sloppy`) for `MT` |
| `lang/v3.mjs` | Latin 1 r3, the language of `MT`: r2 with an `ask` that carries its request as one free-text field (one line, at most 200 characters, no markup, no instructions to the system, kept word for word); `v3.test.mjs` its checks |
| `lang/v2.mjs` | Latin 1 r2, the language of log #99 to #101: r1 and a claim that the app works carrying the goal's own test (`check goal`, which the board asks the runner to run with the judge); `v2.test.mjs` its checks |
| `lang/v1.mjs` | Latin 1 r1, the revision of log #97 and #98: the parser, the message tool (`TOOL`, `encode`), the board's rules, the decoders (en, es, ru) and the digest for the person in the loop; `v1.test.mjs` its checks. `v0.mjs` is the version log #95 and #96 ran on |
| `images/creature/tools/speak` | the message tool as a shell command: the message as JSON fields, encoded by `lang/v3.mjs` |
| `agents/model.mjs` | a creature driven by a hosted model (DeepSeek): the goal, a shell, a step and dollar budget, a transcript |
| `agents/goal.md` | the goal, word for word, for the real agents of X1 |
| `runner/run.mjs` | one run: fresh machines, the agents, the judge, the claims, the record |
