using NUnit.Framework;
using StardewMAPI.Nx.Patcher.Cli;

namespace StardewMAPI.Nx.Patcher.Tests;

[TestFixture]
public sealed class PatcherCliTests
{
    [Test]
    public void Cli_ScanAndApply_EndToEnd()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string targetDirectory = Path.Combine(workspace, "target");
            Directory.CreateDirectory(targetDirectory);
            File.Copy(TestPaths.FixtureTargetAssembly, Path.Combine(targetDirectory, "FixtureTarget.dll"));
            string outputDirectory = Path.Combine(workspace, "out");
            string scanJson = Path.Combine(workspace, "scan.json");
            string reportJson = Path.Combine(workspace, "report.json");

            int scanExit = Program.Main(["scan", TestPaths.FixtureModAssembly, "--json", scanJson]);
            Assert.That(scanExit, Is.EqualTo(0));
            Assert.That(File.Exists(scanJson), Is.True);
            var scan = PatcherJson.Deserialize<PatchScanResult>(File.ReadAllText(scanJson));
            Assert.That(scan, Is.Not.Null);
            Assert.That(scan!.PatchCount, Is.EqualTo(20));
            Assert.That(scan.DynamicCallCount, Is.EqualTo(3));

            int applyExit = Program.Main(
            [
                "apply",
                "--mod", TestPaths.FixtureModAssembly,
                "--target-dir", targetDirectory,
                "--output-dir", outputDirectory,
                "--report", reportJson,
            ]);
            Assert.That(applyExit, Is.EqualTo(0));
            Assert.That(File.Exists(reportJson), Is.True);
            var report = PatcherJson.Deserialize<PatchApplicationReport>(File.ReadAllText(reportJson));
            Assert.That(report, Is.Not.Null);
            Assert.That(report!.AppliedCount, Is.EqualTo(12));
            Assert.That(report.SkippedCount, Is.EqualTo(3));
            Assert.That(report.UnsupportedCount, Is.EqualTo(5));
            Assert.That(File.Exists(Path.Combine(outputDirectory, "FixtureTarget.dll")), Is.True);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    [Test]
    public void Cli_InvalidArguments_ReturnsUsageExitCode()
    {
        Assert.That(Program.Main([]), Is.EqualTo(2));
        Assert.That(Program.Main(["scan"]), Is.EqualTo(2));
        Assert.That(Program.Main(["scan", "--unknown"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t"]), Is.EqualTo(2));
        Assert.That(Program.Main(["unknown-command"]), Is.EqualTo(2));
    }
}
