# Design: team coding control, and the signed record of a team run

**Status:** in progress (issue #84, task T-CRE-01). The first slice is built: the signed record of a team run in the
ledger. Baselines, tasks, the run command over Claude Code, Codex and DeepSeek Harness, and the guardrails come in
later slices.

## The goal

Team coding control lets the owner fix a baseline of a repository, write coding tasks against it, and have three
agents (`claude-code`, `codex`, `deepseek-harness`) run each task under guardrails. Every run ends as a record in the
hash-chained ledger, signed by the owner, so Vivarium can read which agent ran which task from which baseline and how
it ended, without trusting the machine that ran it.

## The signed record (built)

A team run travels as a ledger entry of kind `TeamRun` (`src/Creatura.Cells/TeamRuns.cs`). Its payload carries:

- `type`: always `team.run`;
- `taskId`, `runId`, `agent`, `baselineHash`, `status`: the fields Vivarium filters on;
- `stopReason` (`duration` or `tokens`) when the run was stopped, and `violation` (rule, tool, path) when a
  guardrail was broken;
- `previous`: the hash of the team run entry before it in this ledger, or null for the first, so team runs form a
  chain of their own and one taken out breaks the next;
- `claim`: the owner's signed word, a `TeamRunClaim` with the same fields in snake_case (`task_id`, `run_id`,
  `agent`, `baseline_hash`, `status`, `stop_reason`, `violation`, `previous_hash`), `issued_at`,
  `owner_public_key` and `signature`.

The owner signs the claim with `OwnerKey.SignTeamRun`, under the same signing scheme as every other owner-signed
entry. The ledger takes a team run only when the claim's key is an owner it trusts, the signature verifies, and the
entry's own fields are exactly the claim's. Nothing in the hash chain or the owner trust model changes.

To read a run back, `ledger.TeamRunOf(runId)` gives its entry; `TeamChainHead` gives the hash the next run chains
to; `VerifyTeamChain` says why the team run chain does not hold, or null when it does. The activity stream shows a
team run as `creatura:TeamRun`.

## Left for later slices

- `creatura team baseline create`: a tree hash of a repository, written to `.creatura/baselines/<name>.json`.
- `creatura team task add`: a task against a baseline, with a prompt hash and a guardrails file.
- `creatura team run` and `creatura team runs`: a run through one of the three agents, its transcript and diff,
  and the signed record above appended at the end. Tests use stub harnesses; no paid model calls.
- Guardrails: `denyWriteOutsideWorkspace`, `maxDurationSeconds` and `maxTokens`, stopping a run before a limit is
  crossed and recording the violation or stop reason in the run and in its ledger entry.
