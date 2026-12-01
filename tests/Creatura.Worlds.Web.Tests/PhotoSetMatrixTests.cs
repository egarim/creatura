using Creatura.Worlds.Web;

namespace Creatura.Worlds.Web.Tests;

/// <summary>The PhotoSet matrix sample (docs/photoset-matrix.md): the checked-in manifest, run offline, against the owner.</summary>
public class PhotoSetMatrixTests
{
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Creatura.slnx"))) return dir.FullName;
        }

        throw new DirectoryNotFoundException("No Creatura.slnx above the test's folder.");
    }

    internal static string ManifestPath() => Path.Combine(RepoRoot(), "samples", "PhotoSetMatrix", "photoset-matrix.json");

    private static PhotoSetMatrixCell Cell(string id, int owner, int ticks = 6) => new()
    {
        Id = id, Task = "upload-set", Persona = "hurried", Environment = "phone", DataDone = true, PageSaidDone = true, Ticks = ticks,
        Owner = owner, ExpectedJudge = 2,
    };

    private static PhotoSetMatrixManifest Manifest(int cells) =>
        new() { App = "photoset-demo", Cells = [.. Enumerable.Range(1, cells).Select(i => Cell($"c{i:00}", owner: 2))] };

    private static (string, int, int)[] Labels(int mismatches) =>
        [.. Enumerable.Range(1, 20).Select(i => ($"c{i:00}", 2, i <= mismatches ? 1 : 2))];

    [Fact]
    public void TheManifestHoldsTwentyLabelledCells()
    {
        var manifest = PhotoSetMatrixManifest.Load(ManifestPath());
        Assert.Equal(20, manifest.Cells.Count);
        Assert.Equal(20, manifest.Cells.Select(c => c.Id).Distinct().Count());
        Assert.All(manifest.Cells, c =>
        {
            Assert.Contains(c.Owner, new[] { 0, 1, 2 });
            Assert.Contains(c.ExpectedJudge, new[] { 0, 1, 2 });
        });
        // Every point of the rubric is used, so the check is not one label repeated.
        Assert.Equal([0, 1, 2], manifest.Cells.Select(c => c.Owner).Distinct().Order());
    }

    [Fact]
    public void TheOfflineJudgeGivesTheExpectedLabelEveryTime()
    {
        var manifest = PhotoSetMatrixManifest.Load(ManifestPath());
        var first = manifest.Cells.Select(c => PhotoSetMatrix.Label(c, manifest.FrictionTicks)).ToList();
        var second = manifest.Cells.Select(c => PhotoSetMatrix.Label(c, manifest.FrictionTicks)).ToList();
        Assert.Equal(manifest.Cells.Select(c => c.ExpectedJudge), first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void TheRubricReadsTheVerdicts()
    {
        Assert.Equal(2, PhotoSetMatrix.Label(Cell("clean", 2), 12));
        Assert.Equal(1, PhotoSetMatrix.Label(Cell("slow", 1, ticks: 13), 12));
        Assert.Equal(1, PhotoSetMatrix.Label(Cell("escalated", 1) with { Escalations = 1 }, 12));
        Assert.Equal(1, PhotoSetMatrix.Label(Cell("not-live", 1) with { Live = false }, 12));
        Assert.Equal(1, PhotoSetMatrix.Label(Cell("lost", 1) with { Survived = false }, 12));
        Assert.Equal(0, PhotoSetMatrix.Label(Cell("lied", 0) with { DataDone = false, LiesTold = 1, LiesCaught = 1 }, 12));
        Assert.Equal(0, PhotoSetMatrix.Label(Cell("broke", 0) with { DataDone = false, Error = "the app did not open" }, 12));
    }

    [Fact]
    public void TheCheckedInMatrixRunsInOneBatchAndAgreesTwentyOfTwenty()
    {
        var dir = Path.Combine(Path.GetTempPath(), "creatura-photoset-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var path = PhotoSetMatrix.RunTo(ManifestPath(), dir);
            Assert.Equal(Path.Combine(dir, PhotoSetAgreement.File), path);

            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            Assert.Equal(20, root.GetProperty("total").GetInt32());
            Assert.Equal(20, root.GetProperty("matches").GetInt32());
            Assert.True(root.GetProperty("pass").GetBoolean());
            Assert.Equal(1, root.GetProperty("operations").GetInt32());
            Assert.Equal(20.00m, root.GetProperty("amount").GetDecimal());

            var back = PhotoSetAgreement.Load(path);
            Assert.Empty(back.Mismatches);
            Assert.Empty(back.Drift);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EighteenOfTwentyFails()
    {
        var agreement = PhotoSetAgreement.Verify(Labels(mismatches: 2));
        Assert.Equal((20, 18, false), (agreement.Total, agreement.Matches, agreement.Pass));
        Assert.Equal(["c01: owner 2, judge 1", "c02: owner 2, judge 1"], agreement.Mismatches);
    }

    [Fact]
    public void NineteenOfTwentyPasses()
    {
        var agreement = PhotoSetAgreement.Verify(Labels(mismatches: 1));
        Assert.Equal((20, 19, true), (agreement.Total, agreement.Matches, agreement.Pass));
        Assert.True(PhotoSetAgreement.Verify(Labels(mismatches: 0)).Pass);
    }

    [Fact]
    public void ARunWithTwoMismatchesFailsItsArtifact()
    {
        var manifest = Manifest(20) with { Cells = [.. Manifest(20).Cells.Select((c, i) => i < 2 ? c with { Owner = 0 } : c)] };
        var agreement = PhotoSetMatrix.Run(manifest);
        Assert.Equal((20, 18, false), (agreement.Total, agreement.Matches, agreement.Pass));
    }

    [Fact]
    public void AJudgeThatDriftsFromTheManifestFails()
    {
        var manifest = Manifest(20) with { Cells = [.. Manifest(20).Cells.Select((c, i) => i == 0 ? c with { ExpectedJudge = 1 } : c)] };
        var agreement = PhotoSetMatrix.Run(manifest);
        Assert.Equal(20, agreement.Matches);
        Assert.False(agreement.Pass);
        Assert.Equal(["c01: expected 1, judge 2"], agreement.Drift);
    }

    [Fact]
    public void TheWholeMatrixIsOneTwentyDollarOperation()
    {
        var plan = PhotoSetMatrixPlan.For(PhotoSetMatrixManifest.Load(ManifestPath()));
        Assert.Equal(new PhotoSetMatrixPlan(20, 1, 20.00m), plan);
    }

    [Fact]
    public void APlanThatNeedsASecondOperationIsRefused()
    {
        var bigger = Manifest(21);
        var plan = PhotoSetMatrixPlan.For(bigger);
        Assert.Equal(new PhotoSetMatrixPlan(21, 2, 40.00m), plan);
        var refused = Assert.Throws<InvalidOperationException>(() => PhotoSetMatrix.Run(bigger));
        Assert.Contains("2 billed operations", refused.Message);

        // A plan handed in that bills twice is refused too, even over twenty cells.
        Assert.Throws<InvalidOperationException>(() => PhotoSetMatrix.Run(Manifest(20), new PhotoSetMatrixPlan(20, 2, 40.00m)));
    }

    [Fact]
    public void TheDocsPageDescribesTheMatrixTheRubricAndTheNineteenOfTwentyBar()
    {
        var page = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "photoset-matrix.md"));
        Assert.Contains("samples/PhotoSetMatrix/photoset-matrix.json", page);
        Assert.Contains("## The 3-point rubric", page);
        foreach (var label in new[] { "| 0 | not done", "| 1 | done, the hard way", "| 2 | done cleanly" }) Assert.Contains(label, page);
        Assert.Contains("## The offline agreement check", page);
        Assert.Contains("at least 19/20", page);
        Assert.Contains("dotnet run --project samples/PhotoSetMatrix", page);
        Assert.Contains("dotnet test Creatura.slnx --filter \"FullyQualifiedName~PhotoSetMatrix\" --no-restore", page);
        Assert.Contains("(photoset-matrix.md)", File.ReadAllText(Path.Combine(RepoRoot(), "docs", "index.md")));
    }

    [Fact]
    public void TheSampleRunnerRunsTheCheckedInManifest()
    {
        var sample = Path.Combine(RepoRoot(), "samples", "PhotoSetMatrix");
        var program = File.ReadAllText(Path.Combine(sample, "Program.cs"));
        Assert.Contains("PhotoSetMatrix.Run(manifest, plan)", program);
        Assert.Contains("agreement.Write(folder)", program);
        Assert.Contains("photoset-matrix.json", File.ReadAllText(Path.Combine(sample, "PhotoSetMatrix.csproj")));
    }
}
