# The staging progress judge

Real progress is a customer's request working on staging. This experiment measures that from the outside: for each
goal, a creature with a real browser tries what the customer asked for on the staging site, and independent model
judges read what the browser saw and say pass, fail or unclear, as the customer would. Merged code, closed issues and
any agent's own report count for nothing here.

It reuses the web world (docs/design-web-worlds.md): `creatura ux run` with a DeepSeek persona in the seat, recorded
with `--record` (a JPEG of every screen and `replay.jsonl`), the same pieces the two-creatures judge runs on.

## Run it

On ubuntu-box (Node 22+, the .NET 10 SDK, Google Chrome at `/usr/bin/google-chrome` or `CREATURA_CHROMIUM`):

```bash
experiments/staging-judge/run-staging-judge.sh                 # in the background (nohup), log in state/run-<time>.log
experiments/staging-judge/run-staging-judge.sh --foreground    # in this shell
experiments/staging-judge/run-staging-judge.sh --foreground --only boutique-answers --cap 0.05 --no-log   # one goal, a try
```

The runner publishes the creatura CLI into `state/cli` once per commit, loads `DEEPSEEK_API_KEY` from
`~/.config/deepseek-gateway/env` (never printed) and runs `judge.mjs`. There is no cron here; the owner schedules it.

**The second judge.** GPT mini joins when `~/.config/staging-judge/env` (or the shell) sets `STAGING_JUDGE_GPT_KEY` and
`STAGING_JUDGE_GPT_URL` (an OpenAI-compatible base, e.g. the LiteLLM gateway), or `LITELLM_API_KEY` and
`LITELLM_BASE_URL`; `STAGING_JUDGE_GPT_MODEL` names it (default `gpt-4.1-mini`). Without them the run has one judge and
every pass is marked **single judge**.

## What it writes

`results/<time>/` (kept out of the repository: it holds screenshots of staging):

- `board.json` and `board.md`: one row per goal with each judge's verdict, why, and a screenshot; the total "passed on
  staging: X of Y"; the tokens and what they cost.
- `shots/<goal>-f<frame>.jpg`: the screen each judge pointed at.
- `<goal>/`: the adapter the goal ran with, the persona's call log (`calls.jsonl`), the recording (`record/`, open it in
  `tools/web-viewer/index.html`), the cell and the CLI's output.

It prints one line (`staging-judge: passed on staging X of Y ...`) and adds the run to the experiment log
(`tools/xlog.py add --step SJ --kind check`; `--no-log` for a try).

## The goals

`goals/staging.json`: each goal names the project, the customer, the request in the customer's words, the staging
URL, what the persona tries (`task`, never naming a screen or a button), and the pass criteria. A goal with `needs`
(`test-account`, `owner-session`) is recorded as needing that access and is neither passed nor failed: the judge never
signs in with a real person's account and never invents access.

**Read-only.** Every goal runs behind four `fail` barriers that block POST, PUT, PATCH and DELETE from the browser
(403), so nothing is submitted, paid or written, whatever the persona clicks; the persona is also told to only look.
A goal whose reads need POST may set `"allowPost": true`; none does today.

**How a verdict is made.** Each judge gets the request, the pass criteria, every step the persona took (its own words
included), the text of the last distinct screens and two screenshots (the last screen, and the last screen of the
page before it), and answers `{verdict, why, frame}`. A goal passes only if every judge says pass; pass and fail
together is unclear ("the judges disagree"); fail with no pass is fail. The persona's own "done" counts for nothing.

## Cost

Each run is capped (`--cap`, default USD 0.50) and **fails closed**: a goal starts only if its persona's cap (USD 0.05)
and every judge's worst case still fit, a judge call is made only if its worst-case quote fits, and what could not run
is recorded as "not run: spend cap" with exit code 3. The persona's seat stops itself at its own cap
(`limits.cost`). Prices in `judge.mjs` are set above the providers' lists on purpose (DeepSeek v4-flash USD 0.30 in /
1.20 out per million, GPT mini 0.40 / 1.60), so the cap errs early. A typical run of six goals is a few cents.

## Notes

- DeepSeek v4-flash sometimes answers `{"action": "click", "text": "10"}`; the persona's parser now reads that as
  `click 10` (`PersonAction.Parse`, with a test).
- The persona keeps going after it says done (the web world ends a cell on the data, and these goals have no data
  check): a few extra cheap steps, recorded and shown to the judges.

## Handover: what is next

- **Schedule it** every few hours on ubuntu-box (the owner's call; the runner already uses nohup).
- **Second judge:** put a GPT mini key for the box in `~/.config/staging-judge/env` (mode 600), see above.
- **Nyumba's WhatsApp-at-Publish goal** needs the staging seed account `demo.agent` (Nyumba's `deploy/README.md`;
  passwords in `~/.config/xafbase/nyumba-staging-accounts.txt` on the machine that seeded staging) and a judge that may
  publish a test post on staging. Both are open: the file is not on the box, and this judge is read-only.
- **Boutique's owner screens** need an owner session; not invented.
- **Lecciones and Cosmos** get goals once their READMEs name a public staging URL with a customer flow.
