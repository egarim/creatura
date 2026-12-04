# Design: team coding control, and the signed record of a team run

**Status:** built (issue #84, task T-CRE-01): the commands below exist, with the signed record of a team run in the
ledger. Tests drive them through stub harnesses; no paid model is called.

## The commands

- `creatura team baseline create --path <repo> --name <name>`: a hash of every file in the repository (symbolic links
  whose target lies outside the folder are ignored, so a baseline never copies data from outside it), written to
  `.creatura/baselines/<name>.json`. Creating the same baseline over an unchanged tree prints `unchanged`.
- `creatura team task add --baseline <name> --title <title> --prompt-file <file> [--guardrails <file>]`: a task
  against a baseline, with a prompt hash and the guardrails file path, written to `.creatura/tasks/<task-id>.json`.
- `creatura team run --task <task-id> --agent <agent> --workspace <dir>` and `creatura team runs --task <task-id>`:
  a run through `claude-code`, `codex` or `deepseek-harness`, its transcript and diff in
  `.creatura/runs/<run-id>/run.json`, and the signed record above appended at the end.
- Guardrails: `denyWriteOutsideWorkspace`, `maxDurationSeconds` and `maxTokens`, stopping a run before a limit is
  crossed and recording the violation or stop reason in the run and in its ledger entry.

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

- Running the three agents against real model services instead of the stub harnesses used by the tests.
