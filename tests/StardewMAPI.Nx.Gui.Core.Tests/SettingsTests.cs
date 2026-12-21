using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class SettingsTests
{
    [Fact]
    public void Defaults_HaveExpectedValues()
    {
        var settings = GuiSettings.CreateDefault();

        Assert.Equal("0100535444570000", settings.TitleId);
        Assert.Equal("StardewMAPI-nx", settings.TitleName);
        Assert.Equal("scripts/nsp/icon-256.jpg", settings.IconPath);
        Assert.Equal(OutputKind.Nsp, settings.OutputKind);
        Assert.Equal(ModAotMode.Minimal, settings.ModAot);
        Assert.Equal(DockerMode.Auto, settings.Docker);
        Assert.True(settings.BakeMods);
        Assert.True(settings.GenerateContentReaders);
        Assert.Equal(GuiSettings.DefaultDockerImage, settings.DockerImage);
        Assert.EndsWith(Path.Combine("StardewMAPI-nx", "work"), settings.WorkDir, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DefaultPath_IsAppDataGuiSettingsJson()
    {
        Assert.EndsWith(Path.Combine("StardewMAPI-nx", "gui-settings.json"), SettingsStore.DefaultPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllValues_AndNeverStoresKeyContents()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Combine("nested", "appdata"), "gui-settings.json");
        var settings = new GuiSettings
        {
            GameDir = @"D:\Games\Stardew Valley",
            ModsDir = @"D:\Games\Stardew Valley\Mods",
            KeysFile = @"C:\Users\me\.switch\prod.keys",
            OutputDir = @"D:\out",
            WorkDir = @"D:\work",
            TitleId = "0100aabbccdd0000",
            TitleName = "My Farm",
            Author = "Me",
            Version = "2.0.0",
            IconPath = @"D:\icon.jpg",
            OutputKind = OutputKind.SdPackage,
            ModAot = ModAotMode.Full,
            BakeMods = false,
            GenerateContentReaders = false,
            Zip = true,
            Fresh = true,
            FromStage = "package",
            Docker = DockerMode.Disable,
            DockerImage = "img:test",
            InputsDir = @"D:\inputs",
            RepoRoot = @"D:\repo",
            CliDll = @"D:\repo\cli.dll",
            ContentRoot = "romfs:/Content",
        };

        SettingsStore.Save(path, settings);
        Assert.True(File.Exists(path));
        var rawJson = File.ReadAllText(path);
        Assert.Contains("gui-settings.json", path, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("header_key", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("key_area_key", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("C:\\\\Users\\\\me\\\\.switch\\\\prod.keys", rawJson, StringComparison.OrdinalIgnoreCase);

        Assert.True(SettingsStore.TryLoad(path, out var loaded, out var error));
        Assert.Null(error);
        Assert.Equal(settings.GameDir, loaded.GameDir);
        Assert.Equal(settings.ModsDir, loaded.ModsDir);
        Assert.Equal(settings.KeysFile, loaded.KeysFile);
        Assert.Equal(settings.OutputDir, loaded.OutputDir);
        Assert.Equal(settings.WorkDir, loaded.WorkDir);
        Assert.Equal(settings.TitleId, loaded.TitleId);
        Assert.Equal(settings.TitleName, loaded.TitleName);
        Assert.Equal(settings.Author, loaded.Author);
        Assert.Equal(settings.Version, loaded.Version);
        Assert.Equal(settings.IconPath, loaded.IconPath);
        Assert.Equal(OutputKind.SdPackage, loaded.OutputKind);
        Assert.Equal(ModAotMode.Full, loaded.ModAot);
        Assert.False(loaded.BakeMods);
        Assert.False(loaded.GenerateContentReaders);
        Assert.True(loaded.Zip);
        Assert.True(loaded.Fresh);
        Assert.Equal("package", loaded.FromStage);
        Assert.Equal(DockerMode.Disable, loaded.Docker);
        Assert.Equal("img:test", loaded.DockerImage);
        Assert.Equal(settings.InputsDir, loaded.InputsDir);
        Assert.Equal(settings.RepoRoot, loaded.RepoRoot);
        Assert.Equal(settings.CliDll, loaded.CliDll);
        Assert.Equal(settings.ContentRoot, loaded.ContentRoot);
    }

    [Fact]
    public void TryLoad_MissingFile_ReturnsDefaultsWithoutError()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.Combine("does-not-exist.json");

        Assert.False(SettingsStore.TryLoad(path, out var settings, out var error));
        Assert.Null(error);
        Assert.Equal(GuiSettings.DefaultTitleId, settings.TitleId);
        Assert.False(string.IsNullOrWhiteSpace(settings.WorkDir));
    }

    [Fact]
    public void TryLoad_CorruptJson_ReturnsDefaultsWithError()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.Combine("gui-settings.json");
        File.WriteAllText(path, "{ not valid json");

        Assert.False(SettingsStore.TryLoad(path, out var settings, out var error));
        Assert.NotNull(error);
        Assert.Equal("0100535444570000", settings.TitleId);
        Assert.Equal("0100535444570000", SettingsStore.Load(path).TitleId);
    }

    [Fact]
    public void Load_ReadsHandWrittenJson_WithStringEnumsAndCaseInsensitiveNames()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.Combine("gui-settings.json");
        File.WriteAllText(path, """
            {
              "gameDir": "C:\\Game",
              "outputKind": "SdPackage",
              "docker": "Force",
              "modAot": "Full",
              "titleId": "0100111122223333",
              "unknownFutureSetting": 42
            }
            """);

        Assert.True(SettingsStore.TryLoad(path, out var loaded, out var error));
        Assert.Null(error);
        Assert.Equal(@"C:\Game", loaded.GameDir);
        Assert.Equal(OutputKind.SdPackage, loaded.OutputKind);
        Assert.Equal(DockerMode.Force, loaded.Docker);
        Assert.Equal(ModAotMode.Full, loaded.ModAot);
        Assert.Equal("0100111122223333", loaded.TitleId);
        Assert.Equal(GuiSettings.DefaultDockerImage, loaded.DockerImage);
    }
}
