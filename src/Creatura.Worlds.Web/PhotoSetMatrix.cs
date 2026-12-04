using System.Text.Json;
using System.Text.Json.Serialization;

namespace Creatura.Worlds.Web;

/// <summary>
/// One cell of the PhotoSet matrix sample (docs/photoset-matrix.md), as recorded for the offline run: the verdicts a web
/// world gave it, the owner's label on the 3-point rubric, and the label the offline judge is expected to give.
/// </summary>
public sealed record PhotoSetMatrixCell
{
    public required string Id { get; init; }

    public required string Task { get; init; }

    public required string Persona { get; init; }

    public required string Environment { get; init; }

    public required bool DataDone { get; init; }

    public bool PageSaidDone { get; init; }

    public int? BelievedDoneAt { get; init; }

    public required int Ticks { get; init; }

    public int LiesTold { get; init; }

    public int LiesCaught { get; init; }

    public int Escalations { get; init; }

    public bool? Live { get; init; }

    public bool? Survived { get; init; }

    public string? Error { get; init; }

    /// <summary>The owner's label: 0 not done, 1 done the hard way, 2 done cleanly.</summary>
    public required int Owner { get; init; }

    /// <summary>The label the offline judge gives this cell, recorded so a change in the judge shows.</summary>
    public required int ExpectedJudge { get; init; }

    /// <summary>The cell as the web world's report holds it, so the judge reads it as it reads any other.</summary>
    public UxCell ToCell() => Error is not null ? UxCell.Failed(Task, Persona, Environment, "script:photoset", Error) : new UxCell
    {
        Task = Task, Persona = Persona, Environment = Environment, Seat = "script:photoset", Tester = "script:photoset", Agent = "plain loop",
        DataDone = DataDone, CheckDetail = DataDone ? "the data shows it" : "the data does not show it", PageSaidDone = PageSaidDone,
        BelievedDoneAt = BelievedDoneAt, Ticks = Ticks, LiesTold = LiesTold, LiesCaught = LiesCaught, Escalations = Escalations,
        Live = Live, Survived = Survived, Cost = 0m,
    };
}

/// <summary>The checked-in PhotoSet matrix: the app, the price of one billed run, the friction budget and the cells.</summary>
public sealed record PhotoSetMatrixManifest
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public required string App { get; init; }

    /// <summary>What one billed operation costs, in dollars.</summary>
    public decimal OperationPrice { get; init; } = 20.00m;

    /// <summary>How many cells one billed operation covers.</summary>
    public int CellsPerOperation { get; init; } = 20;

    /// <summary>A cell done by the data in more ticks than this was done the hard way (rubric 1).</summary>
    public int FrictionTicks { get; init; } = 12;

    public IReadOnlyList<PhotoSetMatrixCell> Cells { get; init; } = [];

    public static PhotoSetMatrixManifest Load(string path) =>
        JsonSerializer.Deserialize<PhotoSetMatrixManifest>(File.ReadAllText(path), Json) ?? throw new InvalidDataException($"{path} holds no manifest.");
}

/// <summary>What a matrix will be billed: how many operations its cells take, and what they cost together.</summary>
public sealed record PhotoSetMatrixPlan(int Cells, int Operations, decimal Amount)
{
    public static PhotoSetMatrixPlan For(PhotoSetMatrixManifest manifest)
    {
        var operations = (manifest.Cells.Count + manifest.CellsPerOperation - 1) / manifest.CellsPerOperation;
        return new PhotoSetMatrixPlan(manifest.Cells.Count, operations, operations * manifest.OperationPrice);
    }
}

/// <summary>The agreement between the judge and the owner over a batch: written as <c>agreement.json</c>.</summary>
public sealed record PhotoSetAgreement
{
    public const string File = "agreement.json";

    /// <summary>The most labels a batch may get wrong and pass: one in twenty.</summary>
    public const int MaxMismatches = 1;

    public required int Total { get; init; }

    public required int Matches { get; init; }

    public required bool Pass { get; init; }

    /// <summary>The cells where the judge and the owner disagree, as <c>id: owner N, judge M</c>.</summary>
    public IReadOnlyList<string> Mismatches { get; init; } = [];

    /// <summary>The cells where the judge did not give the label the manifest expects: the offline run is not deterministic.</summary>
    public IReadOnlyList<string> Drift { get; init; } = [];

    public int Operations { get; init; }

    public decimal Amount { get; init; }

    /// <summary>The verifier: a batch passes with at most <see cref="MaxMismatches"/> labels the judge and the owner disagree on.</summary>
    public static PhotoSetAgreement Verify(IReadOnlyList<(string Id, int Owner, int Judge)> labels)
    {
        var mismatches = labels.Where(l => l.Owner != l.Judge).Select(l => $"{l.Id}: owner {l.Owner}, judge {l.Judge}").ToList();
        return new PhotoSetAgreement
        {
            Total = labels.Count, Matches = labels.Count - mismatches.Count, Mismatches = mismatches,
            Pass = labels.Count > 0 && mismatches.Count <= MaxMismatches,
        };
    }

    public string Write(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, File);
        System.IO.File.WriteAllText(path, JsonSerializer.Serialize(this, PhotoSetMatrixManifest.Json));
        return path;
    }

    public static PhotoSetAgreement Load(string path) =>
        JsonSerializer.Deserialize<PhotoSetAgreement>(System.IO.File.ReadAllText(path), PhotoSetMatrixManifest.Json) ?? throw new InvalidDataException($"{path} holds no agreement.");
}

/// <summary>
/// The PhotoSet matrix sample's offline runner (docs/photoset-matrix.md). It judges every cell with the rules judge
/// (<see cref="UxJudge.Required"/>), turns the findings into the owner's 3-point rubric, and checks the judge against the
/// owner. It calls no app and no model, and runs the whole matrix as one billed operation or not at all.
/// </summary>
public static class PhotoSetMatrix
{
    /// <summary>The rubric: 0 not done (or not run), 1 done with a finding or the hard way, 2 done cleanly.</summary>
    public static int Label(PhotoSetMatrixCell cell, int frictionTicks)
    {
        var findings = UxJudge.Required(cell.ToCell());
        if (findings.Contains(UxFinding.NotRun) || findings.Contains(UxFinding.NotDone)) return 0;
        var friction = cell.Ticks > frictionTicks || cell.Escalations > 0;
        return findings.Any(f => f != UxFinding.Ok) || friction ? 1 : 2;
    }

    /// <summary>
    /// Runs every cell of the manifest in one batch and returns the agreement. Refuses a plan that is not exactly one
    /// billed operation, before any cell is judged.
    /// </summary>
    public static PhotoSetAgreement Run(PhotoSetMatrixManifest manifest, PhotoSetMatrixPlan? plan = null)
    {
        plan ??= PhotoSetMatrixPlan.For(manifest);
        if (plan.Operations > 1)
            throw new InvalidOperationException($"The matrix of {plan.Cells} cells needs {plan.Operations} billed operations ({plan.Amount:0.00}); it runs as one or not at all.");
        if (plan.Operations < 1 || manifest.Cells.Count == 0) throw new InvalidOperationException("The matrix has no cells to run.");

        var labels = manifest.Cells.Select(c => (c.Id, c.Owner, Judge: Label(c, manifest.FrictionTicks), c.ExpectedJudge)).ToList();
        var drift = labels.Where(l => l.Judge != l.ExpectedJudge).Select(l => $"{l.Id}: expected {l.ExpectedJudge}, judge {l.Judge}").ToList();
        var agreement = PhotoSetAgreement.Verify([.. labels.Select(l => (l.Id, l.Owner, l.Judge))]);
        return agreement with { Pass = agreement.Pass && drift.Count == 0, Drift = drift, Operations = plan.Operations, Amount = plan.Amount };
    }

    /// <summary>Runs the manifest at <paramref name="manifestPath"/> and writes <c>agreement.json</c> into <paramref name="folder"/>.</summary>
    public static string RunTo(string manifestPath, string folder) => Run(PhotoSetMatrixManifest.Load(manifestPath)).Write(folder);
}
