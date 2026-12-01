# The PhotoSet matrix: a web-world matrix and the judge checked against a person (W9)

A web-world matrix (docs/design-web-worlds.md) run on a PhotoSet-like photo studio app: 20 cells, each a task, a
persona and a device, with the verdicts the world gave it. The owner labelled every cell on a 3-point rubric; the
judge labels the same cells, and the check is how often the two agree. The apps and the people are fictional; the
checked-in run is offline and calls no app and no model.

## The matrix

`samples/PhotoSetMatrix/photoset-matrix.json` holds the 20 cells: five tasks (`upload-set`, `tag-photos`,
`share-album`, `approve-proof`, `order-prints`), four personas (`hurried`, `careful`, `first-time`, `client`) on a
`phone` or a `desktop`. Each cell carries what the app's data said, what the page said, what the persona believed,
the lies told and caught, the ticks, the escalations and, where asked, whether the app was live and whether the data
survived a restart. Each cell also carries two labels:

- `owner`: the owner's label on the rubric, from {0, 1, 2};
- `expectedJudge`: the label the offline judge gives the cell, recorded so a change in the judge shows as drift.

## The 3-point rubric

| Label | Meaning | How the offline judge reads it |
|---|---|---|
| 2 | done cleanly | the data shows it done, the rules find nothing (`ok`), in at most `frictionTicks` ticks (12) and with no escalation |
| 1 | done, the hard way | the data shows it done, but with a finding (`not-live`, `lost-on-restart`) or friction: more than 12 ticks, or an escalation |
| 0 | not done | the rules find `not-done` or `not-run`, whatever the page or the persona said |

The offline judge is the rules judge (`UxJudge.Required`) over the cell, with the rubric above on top
(`PhotoSetMatrix.Label`). It reads only the verdicts, so the same manifest gives the same labels every run.

## The offline agreement check

`PhotoSetMatrix.Run` judges all 20 cells in one batch and compares each judge label with the owner's.
`PhotoSetMatrix.RunTo(manifest, folder)` writes the result as `agreement.json`:

```json
{ "total": 20, "matches": 20, "pass": true, "mismatches": [], "drift": [], "operations": 1, "amount": 20.00 }
```

`PhotoSetAgreement.Verify` holds the rule: **a batch passes with at most one mismatch in twenty**. 19 of 20 passes;
18 of 20 fails. A run also fails when the judge gives a cell a label other than its `expectedJudge` (drift), since then
the offline run is not the one the manifest recorded.

**The expected agreement between the judge and the owner is at least 19/20.** On the checked-in manifest it is 20/20.

## Billing

The whole matrix is planned as one billed operation of $20.00, which covers up to 20 cells
(`PhotoSetMatrixPlan`). The runner refuses, before judging any cell, a plan that would need a second $20 operation: a
21-cell manifest, or a plan handed in with two operations. The offline run bills nothing; the plan is what a run
against the app would cost.

## Running it

The sample runner runs the checked-in manifest (or the one named) and writes `agreement.json` into the folder named
(by default `runs/photoset-matrix/`). It exits 0 when the batch passes, 1 when it does not, and 2 when the plan is
refused:

```sh
dotnet run --project samples/PhotoSetMatrix -- samples/PhotoSetMatrix/photoset-matrix.json runs/photoset-matrix
```

```text
photoset-demo: 20 cells, 1 billed operation(s), $20.00
judge vs owner: 20/20, pass true -> runs/photoset-matrix/agreement.json
```

The checks:

```sh
dotnet test Creatura.slnx --filter "FullyQualifiedName~PhotoSetMatrix" --no-restore
```

`PhotoSetMatrixTests` loads the checked-in manifest, checks its 20 labelled cells, runs it in one batch, writes and
reads back `agreement.json` (total 20, matches 20, pass true), checks the 18/20 and 19/20 cases and the refused second
operation, and that this page records the rubric and the 19/20 bar. Nothing in it reaches PhotoSet, Cosmos or a
model.

## What is still open

This is W9 offline: the owner's labels and the recorded verdicts are checked in, and the judge is the rules judge over
them. W9 as pre-registered (docs/design-web-worlds.md) also asks for the matrix run live, with a real model, on the
PhotoSet or Cosmos app; that run is not part of the checks or CI and is not recorded here.
