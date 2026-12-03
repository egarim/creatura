// W9 (docs/photoset-matrix.md): runs the checked-in PhotoSet matrix offline in one batch, as one $20.00 billed
// operation, and writes agreement.json (total, matches, pass). Exits 0 when the judge agrees with the owner on at least
// 19 of 20 cells, 1 when it does not, 2 when the plan is refused. Calls no app and no model.
//
//   dotnet run --project samples/PhotoSetMatrix -- [manifest.json] [output folder]
using Creatura.Worlds.Web;

var manifestPath = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "photoset-matrix.json");
var folder = args.Length > 1 ? args[1] : Path.Combine("runs", "photoset-matrix");

var manifest = PhotoSetMatrixManifest.Load(manifestPath);
var plan = PhotoSetMatrixPlan.For(manifest);
Console.WriteLine($"{manifest.App}: {plan.Cells} cells, {plan.Operations} billed operation(s), ${plan.Amount:0.00}");

PhotoSetAgreement agreement;
try
{
    agreement = PhotoSetMatrix.Run(manifest, plan);
}
catch (InvalidOperationException refused)
{
    Console.Error.WriteLine($"refused: {refused.Message}");
    return 2;
}

var path = agreement.Write(folder);
Console.WriteLine($"judge vs owner: {agreement.Matches}/{agreement.Total}, pass {agreement.Pass.ToString().ToLowerInvariant()} -> {path}");
foreach (var line in agreement.Mismatches) Console.WriteLine($"  mismatch {line}");
foreach (var line in agreement.Drift) Console.WriteLine($"  drift {line}");
return agreement.Pass ? 0 : 1;
