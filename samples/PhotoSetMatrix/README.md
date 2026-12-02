# PhotoSet matrix (W9)

`photoset-matrix.json` is a 20-cell web-world matrix on a PhotoSet-like photo studio app (fictional data): each cell's
verdicts, the owner's label on the 3-point rubric (0 not done, 1 done the hard way, 2 done cleanly) and the label the
offline judge is expected to give. `PhotoSetMatrix` (src/Creatura.Worlds.Web) runs it in one batch, as one $20.00
billed operation, and writes `agreement.json` with `total`, `matches` and `pass`; a batch passes with at most one
mismatch in twenty.

```sh
dotnet run --project samples/PhotoSetMatrix -- samples/PhotoSetMatrix/photoset-matrix.json runs/photoset-matrix
dotnet test Creatura.slnx --filter "FullyQualifiedName~PhotoSetMatrix" --no-restore
```

See [docs/photoset-matrix.md](../../docs/photoset-matrix.md).
