using Creatura.Cli;

namespace Creatura.Cells.Tests;

/// <summary>
/// The single-file guidance for <c>creatura ux</c> (docs/ux-single-file.md): the detector, the message's two fallback
/// commands, and the seam that keeps the guidance out of the way when a Playwright driver is present. No browser and
/// no network are needed.
/// </summary>
public sealed class SingleFileGuidanceTests
{
    private const string ToolRun = "dotnet tool run creatura ux";
    private const string DotnetRun = "dotnet run --project src/Creatura.Cli -- ux";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void IsSingleFileIsTrueForAnEmptyLocation(string? assemblyLocation)
    {
        Assert.True(UxCommand.IsSingleFile(assemblyLocation));
    }

    [Theory]
    [InlineData("/real/path/Creatura.Cli.dll")]
    [InlineData(@"C:\real\path\Creatura.Cli.dll")]
    [InlineData("Creatura.Cli.dll")]
    public void IsSingleFileIsFalseForARealPath(string assemblyLocation)
    {
        Assert.False(UxCommand.IsSingleFile(assemblyLocation));
    }

    [Fact]
    public void FallbackMessageNamesTheMissingDriverAndBothFallbackCommands()
    {
        var message = UxCommand.FallbackMessage();

        Assert.Contains(ToolRun, message);
        Assert.Contains(DotnetRun, message);
        Assert.Contains("Playwright driver", message);
    }

    [Fact]
    public void DriverMissingWhenSingleFileAndNoDriverBesideIt()
    {
        var folder = Path.Combine(Path.GetTempPath(), "creatura-no-driver-" + Guid.NewGuid().ToString("N"));

        Assert.True(UxCommand.DriverMissing("", folder));
    }

    [Fact]
    public void DriverMissingIsFalseWhenTheDriverSitsBesideTheExecutable()
    {
        var folder = Path.Combine(Path.GetTempPath(), "creatura-driver-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, ".playwright"));
        try
        {
            Assert.False(UxCommand.DriverMissing("", folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void GuidanceMessageIsNotReturnedWhenTheDriverIsAvailable()
    {
        // The guidance logic must produce no fallback when a Playwright driver sits beside a single file.
        var folder = Path.Combine(Path.GetTempPath(), "creatura-guidance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, ".playwright"));
        try
        {
            Assert.Null(UxCommand.GuidanceMessage("", folder));
            Assert.Null(UxCommand.GuidanceMessage(typeof(UxCommand).Assembly.Location, Path.GetTempPath()));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void GuidanceMessageIsTheFallbackWhenTheDriverIsMissing()
    {
        var folder = Path.Combine(Path.GetTempPath(), "creatura-guidance-missing-" + Guid.NewGuid().ToString("N"));
        var message = UxCommand.GuidanceMessage("", folder);

        Assert.NotNull(message);
        Assert.Contains(ToolRun, message);
        Assert.Contains(DotnetRun, message);
    }

    [Fact]
    public void GuidanceBranchIsNotTakenWhenTheAssemblyHasARealLocation()
    {
        // dotnet run and the .NET tool have a real assembly location, so no driver check can fire.
        Assert.False(UxCommand.IsSingleFile(typeof(UxCommand).Assembly.Location));
        Assert.False(UxCommand.DriverMissing(typeof(UxCommand).Assembly.Location, Path.GetTempPath()));
    }

    [Fact]
    public async Task RunDoesNotPrintTheFallbackWhenTheGuidanceBranchIsNotTaken()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await UxCommand.Run(["ux", "--help"], output, error);

        Assert.Equal(0, code);
        Assert.Contains("usage: creatura ux", output.ToString());
        Assert.DoesNotContain(ToolRun, output.ToString() + error.ToString());
        Assert.DoesNotContain(DotnetRun, output.ToString() + error.ToString());
    }
}
