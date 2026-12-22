using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class PreflightRefreshTests
{
    private static GuiSettings Baseline()
    {
        var settings = GuiSettings.CreateDefault();
        settings.GameDir = @"C:\game";
        settings.ModsDir = @"C:\mods";
        settings.KeysFile = @"C:\keys\prod.keys";
        settings.OutputDir = @"C:\out";
        settings.WorkDir = @"C:\work";
        settings.IconPath = "scripts/nsp/icon-256.jpg";
        settings.CliDll = @"C:\repo\cli\stardewmapi-nx.dll";
        settings.RepoRoot = @"C:\repo";
        settings.Docker = DockerMode.Auto;
        settings.DockerImage = GuiSettings.DefaultDockerImage;
        return settings;
    }

    [Fact]
    public void HasRelevantChanges_IsTrueForEveryPreflightInput()
    {
        var changes = new (string Name, Action<GuiSettings> Apply)[]
        {
            ("GameDir", s => s.GameDir = @"D:\other-game"),
            ("ModsDir", s => s.ModsDir = @"D:\other-mods"),
            ("KeysFile", s => s.KeysFile = @"D:\other.keys"),
            ("OutputDir", s => s.OutputDir = @"D:\other-out"),
            ("WorkDir", s => s.WorkDir = @"D:\other-work"),
            ("IconPath", s => s.IconPath = @"D:\icon.jpg"),
            ("CliDll", s => s.CliDll = @"D:\other-cli.dll"),
            ("RepoRoot", s => s.RepoRoot = @"D:\other-repo"),
            ("DockerImage", s => s.DockerImage = "other-image:1"),
            ("OutputKind", s => s.OutputKind = OutputKind.SdPackage),
            ("AotMode", s => s.AotMode = AotMode.Optimized),
            ("Docker", s => s.Docker = DockerMode.Disable),
            ("Zip", s => s.Zip = true),
            ("GenerateContentReaders", s => s.GenerateContentReaders = false),
            ("JsonSaves", s => s.JsonSaves = true),
            ("BakeMods", s => s.BakeMods = false),
            ("ModAot", s => s.ModAot = ModAotMode.Full),
            ("TitleId", s => s.TitleId = "0100111122223333"),
            ("FromStage", s => s.FromStage = "link"),
            ("ContentRoot", s => s.ContentRoot = "romfs:/Content"),
            ("InputsDir", s => s.InputsDir = @"D:\inputs"),
        };

        foreach (var (name, apply) in changes)
        {
            var before = Baseline();
            var after = Baseline();
            apply(after);
            Assert.True(PreflightRefresh.HasRelevantChanges(before, after), name + " should trigger a preflight refresh");
            Assert.False(PreflightRefresh.Snapshot(before).Equals(PreflightRefresh.Snapshot(after)), name + " should change the PreflightRequest snapshot");
        }
    }

    [Fact]
    public void HasRelevantChanges_IsFalseForFieldsPreflightDoesNotUse()
    {
        var changes = new (string Name, Action<GuiSettings> Apply)[]
        {
            ("TitleName", s => s.TitleName = "Another title"),
            ("Author", s => s.Author = "Someone else"),
            ("Version", s => s.Version = "9.9.9"),
            ("Fresh", s => s.Fresh = true),
        };

        foreach (var (name, apply) in changes)
        {
            var before = Baseline();
            var after = Baseline();
            apply(after);
            Assert.False(PreflightRefresh.HasRelevantChanges(before, after), name + " should not trigger a preflight refresh");
        }
    }

    [Fact]
    public void HasRelevantChanges_NormalizesWhitespaceAndDefaults()
    {
        var before = Baseline();
        var after = Baseline();
        after.GameDir = "  " + after.GameDir + "  ";
        after.OutputDir = after.OutputDir + "\t";
        Assert.False(PreflightRefresh.HasRelevantChanges(before, after));

        var blankWork = Baseline();
        blankWork.WorkDir = string.Empty;
        var defaultWork = Baseline();
        defaultWork.WorkDir = GuiSettings.DefaultWorkDir();
        Assert.False(PreflightRefresh.HasRelevantChanges(blankWork, defaultWork));

        var blankImage = Baseline();
        blankImage.DockerImage = string.Empty;
        var defaultImage = Baseline();
        defaultImage.DockerImage = GuiSettings.DefaultDockerImage;
        Assert.False(PreflightRefresh.HasRelevantChanges(blankImage, defaultImage));
    }

    [Fact]
    public void ShouldRefresh_ComparesAgainstLastAppliedSnapshot_AndHonorsForce()
    {
        var settings = Baseline();
        var current = PreflightRefresh.Snapshot(settings);

        Assert.True(PreflightRefresh.ShouldRefresh(null, current));
        Assert.False(PreflightRefresh.ShouldRefresh(current, PreflightRefresh.Snapshot(Baseline())));
        Assert.True(PreflightRefresh.ShouldRefresh(current, PreflightRefresh.Snapshot(Baseline()), force: true));

        var changed = Baseline();
        changed.OutputDir = @"D:\elsewhere";
        Assert.True(PreflightRefresh.ShouldRefresh(current, PreflightRefresh.Snapshot(changed)));

        var changedBack = Baseline();
        changedBack.OutputDir = @"D:\elsewhere";
        changedBack.OutputDir = @"C:\out";
        Assert.False(PreflightRefresh.ShouldRefresh(current, PreflightRefresh.Snapshot(changedBack)));
    }

    [Fact]
    public void Snapshot_EqualsFromSettings()
    {
        var settings = Baseline();
        settings.GameDir = "  C:\\game  ";

        Assert.Equal(PreflightRequest.FromSettings(settings), PreflightRefresh.Snapshot(settings));
    }
}
