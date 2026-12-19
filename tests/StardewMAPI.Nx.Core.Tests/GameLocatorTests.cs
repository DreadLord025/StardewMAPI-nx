using Xunit;

namespace StardewMAPI.Nx.Core.Tests;

public class GameLocatorTests
{
    [Fact]
    public void Validate_CompleteInstall_ReturnsOkAndMetadata()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(
            temp,
            "steamapps/common/Stardew Valley",
            depsJson: TestData.GameDepsJson);
        temp.CreateFile("steamapps/common/Stardew Valley/steam_appid.txt", "413150");

        var result = GameLocator.Locate(gameDir);

        Assert.True(result.Ok);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);

        var game = Assert.IsType<GameInstallInfo>(result.Game);
        Assert.Equal(gameDir, game.GamePath);
        Assert.Equal("1.6.15", game.Version);
        Assert.Equal(GameLauncherHint.Steam, game.LauncherHint);
        Assert.True(game.RequiredFilesPresent);
        Assert.Empty(game.MissingRequiredFiles);
        Assert.Equal(Path.Combine(gameDir, "Stardew Valley.dll"), game.StardewValleyDllPath);
        Assert.Equal(Path.Combine(gameDir, "StardewValley.GameData.dll"), game.StardewValleyGameDataDllPath);
        Assert.Equal(Path.Combine(gameDir, "MonoGame.Framework.dll"), game.MonoGamePath);
        Assert.Equal(Path.Combine(gameDir, "Content"), game.ContentDirPath);
        Assert.Equal(Path.Combine(gameDir, "xTile.dll"), game.XTileDllPath);
        Assert.Equal(Path.Combine(gameDir, "BmFont.dll"), game.BmFontDllPath);
        Assert.Equal(Path.Combine(gameDir, "Stardew Valley.deps.json"), game.DepsJsonPath);
    }

    [Fact]
    public void Validate_MinimalInstallWithDllAndContent_IsAcceptedWithWarnings()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(temp, includeSecondaryFiles: false);

        var result = GameLocator.Validate(gameDir);

        Assert.True(result.Ok);
        Assert.Empty(result.Errors);

        var game = Assert.IsType<GameInstallInfo>(result.Game);
        Assert.False(game.RequiredFilesPresent);
        Assert.Equal(
            ["StardewValley.GameData.dll", "MonoGame.Framework.dll", "xTile.dll", "BmFont.dll"],
            game.MissingRequiredFiles);
        Assert.Equal(4, result.Warnings.Count);
        Assert.Contains(result.Warnings, warning => warning.Contains("MonoGame.Framework.dll"));
        Assert.Null(game.Version);
        Assert.Equal(GameLauncherHint.Unknown, game.LauncherHint);
    }

    [Fact]
    public void Validate_MissingDirectory_Fails()
    {
        using var temp = new TempDirectory();
        var missing = temp.PathOf("DoesNotExist");

        var result = GameLocator.Validate(missing);

        Assert.False(result.Ok);
        Assert.Null(result.Game);
        Assert.Contains(result.Errors, error => error.Contains("was not found"));
    }

    [Fact]
    public void Validate_NullOrEmptyPath_Fails()
    {
        var nullResult = GameLocator.Validate(null);
        var emptyResult = GameLocator.Validate("   ");

        Assert.False(nullResult.Ok);
        Assert.False(emptyResult.Ok);
        Assert.Contains(nullResult.Errors, error => error.Contains("required"));
        Assert.Contains(emptyResult.Errors, error => error.Contains("required"));
    }

    [Fact]
    public void Validate_MissingDllAndContent_Fails()
    {
        using var temp = new TempDirectory();
        var gameDir = temp.CreateDirectory("EmptyFolder");

        var result = GameLocator.Validate(gameDir);

        Assert.False(result.Ok);
        Assert.Equal(2, result.Errors.Count);
        Assert.Contains(result.Errors, error => error.Contains("Stardew Valley.dll"));
        Assert.Contains(result.Errors, error => error.Contains("Content"));

        var game = Assert.IsType<GameInstallInfo>(result.Game);
        Assert.False(game.RequiredFilesPresent);
        Assert.Contains("Stardew Valley.dll", game.MissingRequiredFiles);
        Assert.Contains("Content", game.MissingRequiredFiles);
        Assert.Null(game.StardewValleyDllPath);
        Assert.Null(game.ContentDirPath);
    }

    [Fact]
    public void Validate_PathToDllFile_ResolvesParentDirectory()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(temp, depsJson: TestData.GameDepsJson);
        var dllPath = Path.Combine(gameDir, "Stardew Valley.dll");

        var result = GameLocator.Validate(dllPath);

        Assert.True(result.Ok);
        Assert.Equal(gameDir, result.Game!.GamePath);
    }

    [Fact]
    public void Validate_QuotedPathAndForwardSlashes_AreNormalized()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(temp, depsJson: TestData.GameDepsJson);
        var quoted = "\"" + gameDir.Replace('\\', '/') + "/\"";

        var result = GameLocator.Validate(quoted);

        Assert.True(result.Ok);
        Assert.Equal(gameDir, result.Game!.GamePath);
    }

    [Fact]
    public void Validate_DetectsGogLaunchByMarkerAndPathHint()
    {
        using var temp = new TempDirectory();
        var markerGame = TestData.CreateGameInstall(temp, "GameMarker");
        temp.CreateFile("GameMarker/goggame-413150.info", "{}");

        var markerResult = GameLocator.Validate(markerGame);

        Assert.True(markerResult.Ok);
        Assert.Equal(GameLauncherHint.GOG, markerResult.Game!.LauncherHint);

        var pathGame = TestData.CreateGameInstall(temp, "GOG Games/Stardew Valley");

        var pathResult = GameLocator.Validate(pathGame);

        Assert.True(pathResult.Ok);
        Assert.Equal(GameLauncherHint.GOG, pathResult.Game!.LauncherHint);
    }

    [Fact]
    public void Validate_DetectsSteamLaunchByPathHint()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(temp, "SteamLibrary/steamapps/common/Stardew Valley");

        var result = GameLocator.Validate(gameDir);

        Assert.True(result.Ok);
        Assert.Equal(GameLauncherHint.Steam, result.Game!.LauncherHint);
    }

    [Fact]
    public void Validate_CaseInsensitiveFiles_WorkOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        temp.CreateDirectory("Game");
        temp.CreateFile("Game/stardew valley.dll");
        temp.CreateDirectory("Game/CONTENT");

        var result = GameLocator.Validate(temp.PathOf("Game"));

        Assert.True(result.Ok);
        Assert.NotNull(result.Game!.StardewValleyDllPath);
        Assert.NotNull(result.Game.ContentDirPath);
    }

    [Fact]
    public void Validate_DepsJsonLibrariesEntry_IsRead()
    {
        using var temp = new TempDirectory();
        const string depsJson = """
            {
              "libraries": {
                "Stardew Valley/1.6.8": { "type": "project" }
              }
            }
            """;
        var gameDir = TestData.CreateGameInstall(temp, depsJson: depsJson);

        var result = GameLocator.Validate(gameDir);

        Assert.True(result.Ok);
        Assert.Equal("1.6.8", result.Game!.Version);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Validate_InvalidDepsJson_WarnsAndStillSucceeds()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(temp, depsJson: "{ not valid json");

        var result = GameLocator.Validate(gameDir);

        Assert.True(result.Ok);
        Assert.Null(result.Game!.Version);
        Assert.Contains(result.Warnings, warning => warning.Contains("Stardew Valley.deps.json"));
    }

    [Fact]
    public void Validate_AssemblyVersionFallback_IsUsedWhenDepsJsonMissing()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(temp);
        var assemblyPath = typeof(GameLocator).Assembly.Location;
        File.WriteAllBytes(Path.Combine(gameDir, "Stardew Valley.dll"), File.ReadAllBytes(assemblyPath));

        var result = GameLocator.Validate(gameDir);

        Assert.True(result.Ok);
        Assert.NotNull(result.Game!.Version);
        Assert.Matches(@"^\d+\.\d+", result.Game.Version);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task ValidateAsync_CanceledToken_Throws()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(temp);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => GameLocator.ValidateAsync(gameDir, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task ValidateAsync_ReturnsSameResultAsSync()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(temp, depsJson: TestData.GameDepsJson);

        var result = await GameLocator.ValidateAsync(gameDir);

        Assert.True(result.Ok);
        Assert.Equal("1.6.15", result.Game!.Version);
    }
}
