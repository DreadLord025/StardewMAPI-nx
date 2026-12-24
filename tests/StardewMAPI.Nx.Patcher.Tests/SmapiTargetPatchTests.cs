using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// Verifies Patcher can resolve and patch a target assembly supplied through a second target directory
/// (the stage_patch.sh smapi-target layout): mods that Harmony-patch SMAPI internals such as
/// ModContentManager.HandleUnknownFileType are applied instead of reported as "target assembly
/// 'StardewModdingAPI' was not found".
/// </summary>
[TestFixture]
public sealed class SmapiTargetPatchTests
{
    private static string SmapiTargetAssembly => Path.Combine(AppContext.BaseDirectory, "StardewModdingAPI.dll");

    private static string SmapiModAssembly => Path.Combine(AppContext.BaseDirectory, "FixtureSmapiMod.dll");

    [Test]
    public void Apply_FindsAndPatchesSmapiAssemblyInAdditionalTargetDirectory()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string gameTargetDirectory = Path.Combine(workspace, "game-managed");
            string smapiTargetDirectory = Path.Combine(workspace, "smapi-target");
            string outputDirectory = Path.Combine(workspace, "out");
            Directory.CreateDirectory(gameTargetDirectory);
            Directory.CreateDirectory(smapiTargetDirectory);
            // The game managed set carries no StardewModdingAPI.dll; the dedicated SMAPI target dir does.
            File.Copy(TestPaths.FixtureTargetAssembly, Path.Combine(gameTargetDirectory, "FixtureTarget.dll"));
            File.Copy(SmapiTargetAssembly, Path.Combine(smapiTargetDirectory, "StardewModdingAPI.dll"));

            PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
            {
                ModAssemblyPaths = [SmapiModAssembly],
                TargetDirectories = [gameTargetDirectory, smapiTargetDirectory],
                OutputDirectory = outputDirectory,
            });

            Assert.That(report.Errors, Is.Empty);
            Assert.That(report.TargetDirectories, Is.EquivalentTo(new[] { Path.GetFullPath(gameTargetDirectory), Path.GetFullPath(smapiTargetDirectory) }));
            Assert.That(report.Applied.Select(entry => entry.Patch.SourceType), Does.Contain("FixtureSmapiMod.HandleUnknownFileTypePatch"));
            Assert.That(report.Skipped.Select(entry => entry.Reason), Does.Not.Contain("target assembly 'StardewModdingAPI' was not found in the target directories"));
            string patchedSmapi = Path.Combine(outputDirectory, "StardewModdingAPI.dll");
            Assert.That(File.Exists(patchedSmapi), Is.True);
            Assert.That(report.TargetAssembliesWritten, Does.Contain(Path.GetFullPath(patchedSmapi)));
            // The unrelated game target directory must not be rewritten.
            Assert.That(report.TargetAssembliesWritten, Does.Not.Contain(Path.GetFullPath(Path.Combine(outputDirectory, "FixtureTarget.dll"))));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }
}
