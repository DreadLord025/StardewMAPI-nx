using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class BuildManifestReaderTests
{
    private const string Sample = """
        {
          "Schema": "stardewmapi-nx.build/1",
          "Generator": "stardewmapi-nx",
          "Command": "build",
          "Success": true,
          "OutputDir": "C:\\out",
          "Errors": [],
          "Stages": [
            { "Name": "prepare", "Order": 1, "Status": "completed" },
            { "Name": "aot", "Order": 4, "Status": "completed" },
            { "Name": "package", "Order": 6, "Status": "skipped", "SkipReason": "x" }
          ],
          "Artifacts": [
            { "Name": "nro", "Path": "C:\\work\\build\\link\\StardewMAPI-nx.nro", "Bytes": 234897104, "Sha256": "18d79caa" },
            { "Name": "nsp", "Path": "C:\\out\\StardewMAPI-nx-0.1.0.nsp", "Bytes": 678531800, "Sha256": "3d966dd3" },
            { "Name": "no-bytes" },
            { "Path": "C:\\out\\nameless.bin" }
          ]
        }
        """;

    [Fact]
    public void TryParse_ReadsStagesArtifactsAndErrors()
    {
        var summary = BuildManifestReader.TryParse(Sample);

        Assert.NotNull(summary);
        Assert.True(summary.Success);
        Assert.Equal(@"C:\out", summary.OutputDir);
        Assert.Equal(3, summary.Stages.Count);
        Assert.Equal(new ManifestStage("aot", "completed"), summary.Stages[1]);
        Assert.Equal(4, summary.Artifacts.Count);
        Assert.Equal("nsp", summary.Artifacts[1].Name);
        Assert.Equal(@"C:\out\StardewMAPI-nx-0.1.0.nsp", summary.Artifacts[1].Path);
        Assert.Equal(678531800L, summary.Artifacts[1].Bytes);
        Assert.Equal("3d966dd3", summary.Artifacts[1].Sha256);
        Assert.Null(summary.Artifacts[2].Bytes);
        Assert.Null(summary.Artifacts[2].Path);
        Assert.Equal("", summary.Artifacts[3].Name);
        Assert.Empty(summary.Errors);
    }

    [Fact]
    public void TryParse_FailedManifest_ReadsErrorsAndCaseInsensitiveNames()
    {
        var summary = BuildManifestReader.TryParse("""
            { "success": false, "outputDir": "C:\\o", "stages": [], "artifacts": [], "errors": ["[X] boom", 42, "second"] }
            """);

        Assert.NotNull(summary);
        Assert.False(summary.Success);
        Assert.Equal(@"C:\o", summary.OutputDir);
        Assert.Equal(["[X] boom", "second"], summary.Errors);
    }

    [Fact]
    public void TryParse_InvalidOrEmptyJson_ReturnsNull()
    {
        Assert.Null(BuildManifestReader.TryParse(null));
        Assert.Null(BuildManifestReader.TryParse("   "));
        Assert.Null(BuildManifestReader.TryParse("not json"));
        Assert.Null(BuildManifestReader.TryParse("[]"));
        Assert.Null(BuildManifestReader.TryParse("null"));
    }

    [Fact]
    public void TryRead_ReadsFromOutputDirectory_AndNullWhenMissing()
    {
        using var temp = new TemporaryDirectory();
        var outputDir = temp.Combine("out");
        Directory.CreateDirectory(outputDir);
        Assert.Null(BuildManifestReader.TryRead(outputDir));
        Assert.Null(BuildManifestReader.TryRead(" "));
        Assert.Null(BuildManifestReader.TryRead(null));

        File.WriteAllText(Path.Combine(outputDir, "build-manifest.json"), Sample);
        var summary = BuildManifestReader.TryRead(outputDir);
        Assert.NotNull(summary);
        Assert.True(summary.Success);

        File.WriteAllText(Path.Combine(outputDir, "build-manifest.json"), "{ broken");
        Assert.Null(BuildManifestReader.TryRead(outputDir));
    }
}
