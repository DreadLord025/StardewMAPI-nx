using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class ScanTests
{
    [Fact]
    public void Scan_Fixture_ReportsEveryPassAvailable_WithRecordedChanges()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string hashBefore = TestWorkspace.Sha256OfFile(input);
        long lengthBefore = new FileInfo(input).Length;

        GamePatchReport report = GamePatcher.Scan(input);

        Assert.Equal("scan", report.Operation);
        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        Assert.Null(report.Output);
        Assert.Equal(11, report.Passes.Count);
        Assert.All(report.Passes, pass =>
        {
            Assert.Equal(GamePatchStatus.Available, pass.Status);
            Assert.False(string.IsNullOrWhiteSpace(pass.Reason));
            Assert.NotEmpty(pass.Changes);
            Assert.All(pass.Changes, change =>
            {
                Assert.False(string.IsNullOrWhiteSpace(change.Method));
                Assert.False(string.IsNullOrWhiteSpace(change.Edit));
                Assert.True(change.InstructionsBefore > 0 || change.Before == "(method not present)");
                Assert.True(change.InstructionsAfter > 0);
                Assert.True(change.InstructionsChanged > 0);
                Assert.True(change.BeforeHash.Length is 64 or 0);
                Assert.Equal(64, change.AfterHash.Length);
                Assert.False(string.IsNullOrWhiteSpace(change.Before));
                Assert.False(string.IsNullOrWhiteSpace(change.After));
            });
        });

        Assert.NotNull(report.Game);
        Assert.Equal(input, report.Game!.AssemblyPath);
        Assert.Equal("FixtureGame", report.Game.AssemblyName);
        Assert.Equal("1.0.0.0", report.Game.AssemblyVersion);
        Assert.True(Guid.TryParse(report.Game.ModuleVersionId, out _));
        Assert.Equal("scan", report.Operation);
        Assert.NotNull(report.Game.FileVersion);
        Assert.Contains(".NETCoreApp", report.Game.TargetFramework, StringComparison.Ordinal);
        Assert.Equal(lengthBefore, report.Game.FileSizeBytes);
        Assert.Equal(hashBefore, report.Game.Sha256);

        // Scan is read-only: the input bytes are untouched.
        Assert.Equal(hashBefore, TestWorkspace.Sha256OfFile(input));

        GamePatchResult localMultiplayer = TestAssert.Pass(report, "disable-local-multiplayer-init");
        Assert.Equal(3, localMultiplayer.Changes.Count);
        Assert.Contains(localMultiplayer.Changes, change => change.Method == "StardewValley.LocalMultiplayer::Initialize()");
        Assert.Contains(localMultiplayer.Changes, change => change.Method == "StardewValley.GameRunner::.ctor()");
        Assert.Contains(localMultiplayer.Changes, change => change.Method.StartsWith("StardewValley.GameRunner::AddGameInstance(", StringComparison.Ordinal));
        GamePatchChange initializeChange = localMultiplayer.Changes.Single(change => change.Method == "StardewValley.LocalMultiplayer::Initialize()");
        Assert.Equal("1 instr: ret", initializeChange.After);

        GamePatchResult glyphs = TestAssert.Pass(report, "switch-controller-glyphs");
        GamePatchChange glyphChange = Assert.Single(glyphs.Changes);
        Assert.Equal("StardewValley.Utility::controllerMapSourceRect(Microsoft.Xna.Framework.Rectangle)", glyphChange.Method);
        Assert.Equal(2, glyphChange.InstructionsBefore);
        Assert.Equal(66, glyphChange.InstructionsAfter);
        Assert.StartsWith("66 instr:", glyphChange.After, StringComparison.Ordinal);

        Assert.Equal(2, TestAssert.Pass(report, "disable-clipboard").Changes.Count);
        Assert.Equal(2, TestAssert.Pass(report, "noop-screenshot").Changes.Count);
        Assert.Single(TestAssert.Pass(report, "disable-deepcloner").Changes);
        Assert.Single(TestAssert.Pass(report, "disable-keyboard-dispatcher").Changes);
        Assert.Single(TestAssert.Pass(report, "disable-process-kill").Changes);
        Assert.Single(TestAssert.Pass(report, "stub-sdk").Changes);
        Assert.Equal(7, TestAssert.Pass(report, "disable-lz4-compression").Changes.Count);
    }

    [Fact]
    public void Scan_AssemblyWithoutGameTypes_ReportsEveryPassSkipped()
    {
        GamePatchReport report = GamePatcher.Scan(TestWorkspace.LibraryAssemblyPath);

        Assert.Empty(report.Errors);
        Assert.NotNull(report.Game);
        Assert.Equal("StardewMAPI.Nx.GamePatcher", report.Game!.AssemblyName);
        Assert.Equal(11, report.Passes.Count);
        Assert.All(report.Passes, pass =>
        {
            Assert.Equal(GamePatchStatus.Skipped, pass.Status);
            Assert.False(string.IsNullOrWhiteSpace(pass.Reason));
            Assert.Contains("not found", pass.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(pass.Changes);
        });
    }

    [Fact]
    public void Scan_MissingFile_ReportsErrorWithoutThrowing()
    {
        using var workspace = new TestWorkspace();

        GamePatchReport report = GamePatcher.Scan(workspace.PathOf("missing/Stardew Valley.dll"));

        Assert.Equal("scan", report.Operation);
        Assert.Null(report.Game);
        Assert.Empty(report.Passes);
        Assert.Null(report.Output);
        Assert.Contains(report.Errors, error => error.Contains("Assembly not found", StringComparison.Ordinal));
    }

    [Fact]
    public void Scan_NonAssemblyFile_ReportsErrorWithoutThrowing()
    {
        using var workspace = new TestWorkspace();
        string bogus = workspace.CreateFile("not-an-assembly.dll", "this is definitely not a PE image");

        GamePatchReport report = GamePatcher.Scan(bogus);

        Assert.Equal("scan", report.Operation);
        Assert.Null(report.Game);
        Assert.Empty(report.Passes);
        Assert.NotEmpty(report.Errors);
    }
}
