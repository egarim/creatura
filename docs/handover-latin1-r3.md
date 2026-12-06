# Handover: Latin 1 r3 (issue #47), 2026-12-06

Built by hand on branch `feat/latin1-r3`. **Nothing was run on a paid model.** The paid run waits for joche's go.

## What r3 is

Latin 1 r2 with one change: `ask of <a|b>: <request>`. The request is one free-text field: one line, at most 200
characters counted in code points, NFC-normalized, plain text (no markup, no invisible format characters), kept
verbatim, counted in the message's size. A short filter refuses obvious instructions to the system; it is a hint, not
a security boundary. Every
other field stays typed, `encode()` stays deterministic, and `check goal` still blocks a false done. Why and what
stays: `docs/design-agent-language.md`, "Revision 3".

| file | what |
|---|---|
| `experiments/two-creatures/lang/v3.mjs` | `latin1/r3`; `request()` holds the rules (`ASK_LIMIT`, `MARKUP`, `TO_SYSTEM`) |
| `experiments/two-creatures/lang/v3.test.mjs` | r2's tests moved to the new ask, plus 8 r3 tests |
| board, runner, `model.mjs`, `speak`, `fake.mjs`, `goal.md`, README | switched from v2 to v3, the way v2 replaced v1 |
| `experiments/two-creatures/paid-run.sh` | preflight, the paid run, and cleanup without sudo |

Tests (the repo's command for the language):

```bash
node --test experiments/two-creatures/lang/v0.test.mjs experiments/two-creatures/lang/v1.test.mjs \
  experiments/two-creatures/lang/v2.test.mjs experiments/two-creatures/lang/v3.test.mjs     # 54 of 54
```

Not done here: the fake runs (`FF-MT typed,typed` and others) need Docker and the images built. They are free, and
are the first thing to run on the new computer. `.github/workflows/creatura-js.yml` was left alone (the no-Actions
rule), so CI does not run `v3.test.mjs`.

## Running it off ubuntu-box

ubuntu-box's network failed three times in log #101 (DeepSeek, then Docker Hub, then DeepSeek again). Run on a
computer with a stable network instead:

- **Mac Studio (recommended).** It is in Arizona, so neither the Russian ISP freezes nor Docker Hub's limits apply.
  Mesh address 100.64.0.1. Remote Login (SSH) is **off**, so either joche starts it through RustDesk, or he turns
  Remote Login on and it is reached as `ssh <user>@100.64.0.1`. Docker Desktop (arm64) works: `build.sh` builds for
  arm64. Its bind mounts belong to the user, so the old `sudo rm` problem does not happen there.
- **The Surface's WSL** (arm64, in St. Petersburg). It works, but its network is the Russian one, and DeepSeek or
  Docker Hub stalls there would repeat #101. Use it for the free fake runs.

Needs: Docker (with `--privileged`, for world's Docker-in-Docker), Node 22+, the .NET 10 SDK (for `build.sh` and the
judge's `dotnet run`; or `TC_CREATURA` pointing at a built `creatura`), a Chromium for the web-world judge
(`CREATURA_CHROMIUM` if Playwright's own is missing), `ssh-keygen`, `curl`.

**The key.** Read from an environment variable by name, never printed: `DEEPSEEK_API_KEY`, or `deepseek` (the Mac
Studio's EnvPane name), or `deep_seek_api`; `TC_KEY_VAR=<name>` picks another. `paid-run.sh` puts it into the runner's
environment as `DEEPSEEK_API_KEY`, and the runner gives it only to the creatures' environment. It is never on a command
line and never in the record.

**State and cleanup.** Each run writes `experiments/two-creatures/state/<run>/`: the run's git keys, the experiment
owner's throwaway home, and the creatures' setup. The runner deletes it at the end. On a Linux Docker host, files a
container wrote there as root used to stop that, hence the old `sudo rm state/<run>`. `paid-run.sh clean <run-id>`
removes that run's directory through a container instead, with no sudo. `run --go` cleans only what it made: the state
directories that appeared during it and its own `tc-*` machines. It refuses to start if `tc-*` containers already exist,
because the runner would remove them. It exits non-zero when the run fails. `clean --all` removes every leftover
directory, the `tc-*` containers and the `tc-sandbox` network; use it only when nothing else is running. The record stays in `experiments/two-creatures/results/<run>/` (git-ignored; copy it into
`records/` to keep it).

## The steps

```bash
git clone https://github.com/egarim/creatura && cd creatura && git checkout feat/latin1-r3   # or the merged main
experiments/two-creatures/build.sh                                                # the images, with lang/v3.mjs
experiments/two-creatures/paid-run.sh preflight                                    # free; GET /models proves the key
node experiments/two-creatures/runner/run.mjs --arm FF-MT --agents typed,typed     # free: the fake pair, must be 5/5
experiments/two-creatures/paid-run.sh run --go                                     # PAID, only with joche's go
```

`run --go` is exactly:

```bash
DEEPSEEK_API_KEY=<from the named variable> node runner/run.mjs --arm DD-MT --agents deepseek,deepseek \
  --minutes 45 --budget 1 --check-every 300
```

These are the settings of log #96, #98 and #101, so the run is comparable.

## Cost of one 45-minute run

- **Hard cap: USD 2.** `--budget 1` stops each creature at USD 1. The counter in `agents/model.mjs` now charges cache
  hits at a tenth of the input price, so the cap is what DeepSeek bills.
- **Expected: about USD 0.35 to 0.60 for both creatures.** Log #101 ran the full 45 minutes with a long context. Counted
  at cache prices it cost about USD 0.35 (issue #47). r3 should waste fewer calls on refusals. The 10-minute runs of #96
  and #98 cost USD 0.21 to 0.24.
- The prices are the ones in `model.mjs` (USD 0.28 per million input tokens on a cache miss, 0.028 on a hit, 0.42
  output). Check DeepSeek's current price page before the go.

## After the run

Read `summary.json` (`typed.refusedByReason`, `typed.asks`, `typed.askCharacters`, `usage`), `messages.en.md` and
`digest.en.md`. Check the r3 predictions in the design note: tool rejections under 10% of message calls (r2: 37%);
every landed app claim 5/5. Then add the run to `experiments/log.jsonl` with `tools/xlog.py`, as for #96 to #101, and
comment on issue #47.
