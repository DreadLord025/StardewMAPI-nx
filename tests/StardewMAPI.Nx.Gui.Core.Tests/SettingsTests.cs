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
        Assert.Equal("DreadLord025", GuiSettings.FixedAuthor);
        Assert.Equal("1.00", GuiSettings.DefaultVersion);
        Assert.Equal("1.00", settings.Version);
        Assert.Equal("scripts/nsp/icon-256.jpg", settings.IconPath);
        Assert.Equal(OutputKind.Nsp, settings.OutputKind);
        Assert.Equal(ModAotMode.Full, settings.ModAot);
        Assert.Equal(AotMode.Fast, settings.AotMode);
        Assert.Equal(DockerMode.Auto, settings.Docker);
        Assert.Equal(AppTheme.System, settings.Theme);
        Assert.True(settings.GenerateContentReaders);
        Assert.True(settings.JsonSaves);
        Assert.False(settings.Lz4Xnb);
        Assert.False(settings.Fresh);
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
            Version = "2.0.0",
            IconPath = @"D:\icon.jpg",
            OutputKind = OutputKind.SdPackage,
            ModAot = ModAotMode.Minimal,
            AotMode = AotMode.Optimized,
            GenerateContentReaders = false,
            JsonSaves = false,
            Lz4Xnb = true,
            Fresh = true,
            Theme = AppTheme.Dark,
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
        Assert.Equal(settings.Version, loaded.Version);
        Assert.Equal(settings.IconPath, loaded.IconPath);
        Assert.Equal(OutputKind.SdPackage, loaded.OutputKind);
        Assert.Equal(ModAotMode.Minimal, loaded.ModAot);
        Assert.Equal(AotMode.Optimized, loaded.AotMode);
        Assert.False(loaded.GenerateContentReaders);
        Assert.False(loaded.JsonSaves);
        Assert.True(loaded.Lz4Xnb);
        Assert.True(loaded.Fresh);
        Assert.Equal(AppTheme.Dark, loaded.Theme);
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
              "aotMode": "Optimized",
              "theme": "Dark",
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
        Assert.Equal(AotMode.Optimized, loaded.AotMode);
        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.Equal("0100111122223333", loaded.TitleId);
        Assert.Equal(GuiSettings.DefaultDockerImage, loaded.DockerImage);
    }

    [Fact]
    public void TryLoad_OldSettingsJson_IgnoresRemovedFields_AndDefaultsNewOnes()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.Combine("gui-settings.json");
        File.WriteAllText(path, """
            {
              "gameDir": "C:\\Game",
              "author": "Old Author",
              "bakeMods": false,
              "zip": true,
              "fromStage": "package",
              "version": "0.1.0"
            }
            """);

        Assert.True(SettingsStore.TryLoad(path, out var loaded, out var error));
        Assert.Null(error);
      Assert.Equal("C:\\Game", loaded.GameDir);
        Assert.Equal("1.00", loaded.Version);
        Assert.Equal(AppTheme.System, loaded.Theme);
        Assert.True(loaded.JsonSaves);
        Assert.False(loaded.Lz4Xnb);
        Assert.Equal(ModAotMode.Full, loaded.ModAot);
        var resaved = temp.Combine("resaved.json");
        SettingsStore.Save(resaved, loaded);
        var raw = File.ReadAllText(resaved);
        Assert.DoesNotContain("Old Author", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\"author\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("bakeMods", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("fromStage", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("zip", raw, StringComparison.Ordinal);
    }

    [Fact]
    public void TryLoad_Theme_RoundTripsAllValues()
    {
        using var temp = new TemporaryDirectory();
        foreach (var theme in new[] { AppTheme.System, AppTheme.Light, AppTheme.Dark })
        {
            var path = temp.Combine("theme-" + theme + ".json");
            var settings = GuiSettings.CreateDefault();
            settings.Theme = theme;
            SettingsStore.Save(path, settings);
            Assert.True(SettingsStore.TryLoad(path, out var loaded, out var error));
            Assert.Null(error);
            Assert.Equal(theme, loaded.Theme);
        }
    }

    [Fact]
    public void ThemeSupport_ResolvesSystemTheme_FromWindowsPreference()
    {
        Assert.True(ThemeSupport.IsDark(AppTheme.System, systemUsesLightTheme: false));
        Assert.False(ThemeSupport.IsDark(AppTheme.System, systemUsesLightTheme: true));
        Assert.True(ThemeSupport.IsDark(AppTheme.Dark, systemUsesLightTheme: true));
        Assert.False(ThemeSupport.IsDark(AppTheme.Light, systemUsesLightTheme: false));
    }

    [Fact]
    public void TryLoad_MigratesLegacyDockerImage_AndToleratesNullStrings()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.Combine("gui-settings.json");
        File.WriteAllText(path, """
            {
              "gameDir": null,
              "modsDir": null,
              "dockerImage": "stardewmapi-nx-toolchain:20260219-rel3",
              "workDir": null,
              "titleName": null,
              "contentRoot": null
            }
            """);

        Assert.True(SettingsStore.TryLoad(path, out var loaded, out var error));
        Assert.Null(error);
        Assert.Equal(GuiSettings.DefaultDockerImage, loaded.DockerImage);
        Assert.Equal(string.Empty, loaded.GameDir);
        Assert.Equal(string.Empty, loaded.ModsDir);
        Assert.Equal(string.Empty, loaded.WorkDir);
        Assert.Equal(string.Empty, loaded.ContentRoot);
        Assert.Equal(GuiSettings.DefaultTitleName, loaded.TitleName);
        Assert.Equal(AotMode.Fast, loaded.AotMode);

        var custom = temp.Combine("custom.json");
        File.WriteAllText(custom, """{ "dockerImage": "my-image:1" }""");
        Assert.True(SettingsStore.TryLoad(custom, out var customLoaded, out _));
        Assert.Equal("my-image:1", customLoaded.DockerImage);

        var emptyImage = temp.Combine("empty-image.json");
        File.WriteAllText(emptyImage, """{ "dockerImage": "   " }""");
        Assert.True(SettingsStore.TryLoad(emptyImage, out var emptyLoaded, out _));
        Assert.Equal(GuiSettings.DefaultDockerImage, emptyLoaded.DockerImage);

        var legacyV9023 = temp.Combine("legacy-v9023.json");
        File.WriteAllText(legacyV9023, """{ "dockerImage": "stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023" }""");
        Assert.True(SettingsStore.TryLoad(legacyV9023, out var legacyV9023Loaded, out _));
        Assert.Equal(GuiSettings.DefaultDockerImage, legacyV9023Loaded.DockerImage);
    }

    [Fact]
    public void TryLoad_SettingsWithoutAotMode_DefaultsToFast()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.Combine("gui-settings.json");
        File.WriteAllText(path, """{ "gameDir": "C:\\Game", "modAot": "Minimal" }""");

        Assert.True(SettingsStore.TryLoad(path, out var loaded, out var error));
        Assert.Null(error);
        Assert.Equal(AotMode.Fast, loaded.AotMode);
        Assert.True(loaded.JsonSaves);
        Assert.False(loaded.Lz4Xnb);
        Assert.Equal(AppTheme.System, loaded.Theme);
    }

    [Fact]
    public void Lz4Xnb_IsPersistedAndDefaultsOff()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.Combine("gui-settings.json");
        var saved = GuiSettings.CreateDefault();
        saved.Lz4Xnb = true;
        SettingsStore.Save(path, saved);

        Assert.True(SettingsStore.TryLoad(path, out var loaded, out var error));
        Assert.Null(error);
        Assert.True(loaded.Lz4Xnb);

        File.WriteAllText(path, """{ "gameDir": "C:\\Game" }""");
        Assert.True(SettingsStore.TryLoad(path, out var legacy, out _));
        Assert.False(legacy.Lz4Xnb);
    }

    [Fact]
    public void TryLoad_CorruptJson_BacksUpOriginalBeforeDefaultsCanOverwriteIt()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.Combine("gui-settings.json");
        const string original = "{ \"gameDir\": \"C:\\\\Games\\\\Stardew Valley\", broken";
        File.WriteAllText(path, original);

        Assert.False(SettingsStore.TryLoad(path, out _, out var error));
        Assert.NotNull(error);
        Assert.Contains("backed up", error, StringComparison.OrdinalIgnoreCase);

        var backups = Directory.GetFiles(temp.Path, "gui-settings.json.corrupt-*");
        var backup = Assert.Single(backups);
        Assert.Equal(original, File.ReadAllText(backup));
        Assert.False(File.Exists(path));

        // Defaults can now be saved without destroying the user's original values.
        SettingsStore.Save(path, GuiSettings.CreateDefault());
        Assert.True(File.Exists(path));
        Assert.Equal(original, File.ReadAllText(backup));
    }

    [Fact]
    public void Save_ParallelInstances_UseUniqueTempFilesAndNeverCorruptTheFile()
    {
        using var temp = new TemporaryDirectory();
        var path = temp.Combine("gui-settings.json");
        var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        Parallel.For(0, 32, index =>
        {
            try
            {
                var settings = index % 2 == 0 ? new GuiSettings { TitleName = "A" } : new GuiSettings { TitleName = "B" };
                SettingsStore.Save(path, settings);
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        });

        Assert.Empty(errors);
        Assert.True(SettingsStore.TryLoad(path, out var loaded, out var error));
        Assert.Null(error);
        Assert.True(loaded.TitleName is "A" or "B");
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
        foreach (var leftover in Directory.GetFiles(temp.Path, "*.tmp-*"))
        {
            Assert.Fail("leftover temp file: " + leftover);
        }
    }

    [Fact]
    public void WindowSizing_FitsSmallAndHighDpiWorkAreas_AndKeepsWindowReachable()
    {
        var standard = WindowSizing.Fit(1320, 880, 1060, 680, 0, 0, 1920, 1040);
        Assert.Equal(1320, standard.Width);
        Assert.Equal(880, standard.Height);
        Assert.True(standard.Left >= 0 && standard.Top >= 0);

        foreach (var (workWidth, workHeight) in new[] { (1093.0, 614.0), (1280.0, 672.0), (900.0, 500.0) })
        {
            var fit = WindowSizing.Fit(1320, 880, 1060, 680, 0, 0, workWidth, workHeight);
            Assert.True(fit.Width <= workWidth, $"width {fit.Width} > {workWidth}");
            Assert.True(fit.Height <= workHeight, $"height {fit.Height} > {workHeight}");
            Assert.True(fit.MinWidth <= fit.Width);
            Assert.True(fit.MinHeight <= fit.Height);
            Assert.True(fit.MinHeight <= workHeight);
            Assert.True(fit.Left >= 0 && fit.Top >= 0);
            Assert.True(fit.Left + fit.Width <= workWidth + 0.001);
            Assert.True(fit.Top + fit.Height <= workHeight + 0.001);
        }
    }

    [Fact]
    public void Clone_CopiesValuesIndependently()
    {
        var settings = GuiSettings.CreateDefault();
        settings.GameDir = @"C:\game";
        var clone = settings.Clone();
        clone.GameDir = @"D:\other";
        clone.Fresh = true;
        Assert.Equal(@"C:\game", settings.GameDir);
        Assert.False(settings.Fresh);
        Assert.Equal(@"D:\other", clone.GameDir);
        Assert.True(clone.Fresh);
    }
}
