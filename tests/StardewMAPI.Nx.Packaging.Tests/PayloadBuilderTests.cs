using System.Text;

namespace StardewMAPI.Nx.Packaging.Tests;

public sealed class PayloadBuilderTests
{
    private static readonly DateTimeOffset FixedTimestamp = new(2026, 12, 19, 9, 30, 0, TimeSpan.Zero);

    private static string CreateFakeGame(TempDirectory temp)
    {
        temp.WriteText("game/Content/Data/Objects.json", "{\"fake\":true}");
        temp.WriteText("game/Content/Maps/Farm.tmx", "<map/>");
        temp.WriteText("game/Content/nested/deep/Readme.txt", "nested content");
        return temp.Combine("game");
    }

    private static string CreateValidNro(TempDirectory temp, string relativePath = "build/StardewMAPI-nx.nro")
    {
        var bytes = new byte[32];
        "HOMEBREW"u8.CopyTo(bytes);
        "NRO0"u8.CopyTo(bytes.AsSpan(SdPayloadBuilder.NroMagicOffset));
        bytes[SdPayloadBuilder.NroMagicOffset + 4] = 1;
        bytes[SdPayloadBuilder.NroMagicOffset + 5] = 2;
        return temp.WriteBytes(relativePath, bytes);
    }

    private static string CreateOverlay(TempDirectory temp)
    {
        temp.WriteBytes("overlay/glyphs/button-a.png", [1, 2, 3, 4, 5]);
        temp.WriteText("overlay/ui/strings.txt", "Press A");
        return temp.Combine("overlay");
    }

    [Fact]
    public async Task DryRun_ReturnsPlannedFileListAndWritesNothing()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var overlay = CreateOverlay(temp);
        var nro = CreateValidNro(temp);
        var dll = temp.WriteBytes("mods/ExampleMod/ExampleMod.dll", [0x4D, 0x5A, 1, 2, 3]);
        var output = temp.Combine("out", "sd-root");

        var options = new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            NativeNroPath = nro,
            SwitchOverlayDir = overlay,
            ModManifest =
            [
                new ModManifest
                {
                    Id = "Example.Mod",
                    Name = "Example Mod",
                    Version = "1.0.0",
                    Dll = dll,
                    Flags = ["aot"],
                },
            ],
            Renderer = Renderer.Vulkan,
            DryRun = true,
            GameVersion = "1.6.15.13",
            ToolVersion = "0.1.0",
            MonoVersion = "mono-nx-test",
            SmapiVersion = "4.5.2",
            BuildTimestamp = FixedTimestamp,
        };

        var result = await SdPayloadBuilder.BuildAsync(options);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.True(result.DryRun);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        Assert.False(Directory.Exists(output));

        var expected = new[]
        {
            "BUILD-REPORT.md",
            "switch/StardewMAPI-nx.nro",
            "switch/StardewMAPI-nx/Content/Data/Objects.json",
            "switch/StardewMAPI-nx/Content/Maps/Farm.tmx",
            "switch/StardewMAPI-nx/Content/nested/deep/Readme.txt",
            "switch/StardewMAPI-nx/mods-builtin.json",
            "switch/StardewMAPI-nx/overlay/glyphs/button-a.png",
            "switch/StardewMAPI-nx/overlay/ui/strings.txt",
            "switch/StardewMAPI-nx/saves/.keep",
            "switch/StardewMAPI-nx/version.json",
        };

        Assert.Equal(expected, result.Files.Select(file => file.RelativePath).ToArray());
        Assert.All(result.Files, file => Assert.False(file.Written));
        Assert.All(result.Files, file => Assert.False(File.Exists(file.FullPath)));
        Assert.Equal(result.Files.Sum(file => file.SizeBytes), result.TotalBytes);
        Assert.True(result.TotalBytes > 0);
        Assert.Equal(64, result.PlanHash.Length);
        Assert.Matches("^[0-9a-f]{64}$", result.PlanHash);
        Assert.Equal(PlanHash.Compute(result.Plan), result.PlanHash);
        Assert.Equal(Path.GetFullPath(output), result.OutputDir);
    }

    [Fact]
    public async Task DryRun_DefaultsToolVersionTo100()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = temp.Combine("out", "sd-root"),
            GamePath = game,
            DryRun = true,
        });

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal("1.00", SdPayloadBuilder.DefaultToolVersion);
        Assert.Equal("1.00", result.Plan.ToolVersion);
    }

    [Fact]
    public async Task Build_CopiesContentOverlayAndNro_AndWritesMetadata()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var overlay = CreateOverlay(temp);
        var nro = CreateValidNro(temp);
        var dllA = temp.WriteBytes("mods/ModA/ModA.dll", [1, 2, 3, 4, 5, 6, 7, 8]);
        var dllB = temp.WriteBytes("mods/ModB/ModB.dll", [9, 10, 11]);
        var hashA = Sha256Util.ComputeFileHash(dllA);
        var hashB = Sha256Util.ComputeFileHash(dllB);
        var output = temp.Combine("out", "sd-root");

        var options = new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            NativeNroPath = nro,
            SwitchOverlayDir = overlay,
            ModManifest =
            [
                new ModManifest
                {
                    Id = "Content.Pack",
                    Name = "Content Pack",
                    Version = "3.0.0",
                    ContentPack = true,
                    ContentPackFor = "Mod.A",
                },
                new ModManifest
                {
                    Id = "Mod.A",
                    Name = "Mod A",
                    Version = "1.0.0",
                    Dll = dllA,
                    OrderIndex = 1,
                    Flags = ["aot", "harmony"],
                    ContentPacks =
                    [
                        new BakedContentPack
                        {
                            UniqueId = "Pack.Inner",
                            Name = "Pack Inner",
                            Version = "1.0.0",
                            ForUniqueId = "Mod.A",
                        },
                    ],
                },
                new ModManifest
                {
                    Id = "Mod.B",
                    Name = "Mod B",
                    Version = "2.0.0",
                    Dll = dllB,
                    OrderIndex = 0,
                },
            ],
            Renderer = Renderer.OpenGl,
            DryRun = false,
            GameVersion = "1.6.15.13",
            ToolVersion = "1.2.3",
            MonoVersion = "mono-nx-test",
            SmapiVersion = "4.5.2",
            SelectedPlugins = ["SwitchSmapi"],
            BuildTimestamp = FixedTimestamp,
        };

        var result = await SdPayloadBuilder.BuildAsync(options);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.False(result.DryRun);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        Assert.True(Directory.Exists(output));
        Assert.All(result.Files, file => Assert.True(file.Written));
        Assert.All(result.Files, file => Assert.True(File.Exists(file.FullPath), file.RelativePath));
        Assert.Equal(result.Files.Sum(file => file.SizeBytes), result.TotalBytes);

        // Content copied recursively and byte-identical.
        Assert.Equal(
            "{\"fake\":true}",
            await File.ReadAllTextAsync(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "Data", "Objects.json")));
        Assert.Equal(
            "nested content",
            await File.ReadAllTextAsync(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "nested", "deep", "Readme.txt")));
        Assert.Equal(
            [1, 2, 3, 4, 5],
            await File.ReadAllBytesAsync(Path.Combine(output, "switch", "StardewMAPI-nx", "overlay", "glyphs", "button-a.png")));
        Assert.Equal("Press A", await File.ReadAllTextAsync(Path.Combine(output, "switch", "StardewMAPI-nx", "overlay", "ui", "strings.txt")));
        Assert.Equal(await File.ReadAllBytesAsync(nro), await File.ReadAllBytesAsync(Path.Combine(output, "switch", "StardewMAPI-nx.nro")));

        var keepPath = Path.Combine(output, "switch", "StardewMAPI-nx", "saves", ".keep");
        Assert.True(File.Exists(keepPath));
        Assert.Equal(0, new FileInfo(keepPath).Length);

        // Bake manifest: deterministic order (Content.Pack and Mod.B share order key 0 -> input order;
        // Mod.A has explicit order 1).
        var manifestJson = await File.ReadAllTextAsync(Path.Combine(output, "switch", "StardewMAPI-nx", "mods-builtin.json"));
        var manifest = PackagingJson.Deserialize<ModBakeManifest>(manifestJson);
        Assert.Equal(["Content.Pack", "Mod.B", "Mod.A"], manifest.Mods.Select(mod => mod.UniqueId).ToArray());
        Assert.Equal([0, 1, 2], manifest.Mods.Select(mod => mod.OrderIndex).ToArray());

        var contentPack = manifest.Mods[0];
        Assert.True(contentPack.ContentPack);
        Assert.Equal("Mod.A", contentPack.ContentPackFor);
        Assert.Null(contentPack.EntryDll);
        Assert.Null(contentPack.EntryDllSha256);

        var modB = manifest.Mods[1];
        Assert.Equal("Mod.B", modB.UniqueId);
        Assert.Equal(dllB, modB.EntryDll);
        Assert.Equal(hashB, modB.EntryDllSha256);
        Assert.False(modB.ContentPack);

        var modA = manifest.Mods[2];
        Assert.Equal(hashA, modA.EntryDllSha256);
        Assert.Equal(["aot", "harmony"], modA.Flags);
        Assert.Equal("Pack.Inner", Assert.Single(modA.ContentPacks).UniqueId);

        // Version metadata.
        var versionJson = await File.ReadAllTextAsync(Path.Combine(output, "switch", "StardewMAPI-nx", "version.json"));
        Assert.Contains("\"renderer\": \"opengl\"", versionJson, StringComparison.Ordinal);
        Assert.Contains("\"toolVersion\": \"1.2.3\"", versionJson, StringComparison.Ordinal);
        Assert.Contains("\"gameVersion\": \"1.6.15.13\"", versionJson, StringComparison.Ordinal);
        Assert.Contains("\"monoVersion\": \"mono-nx-test\"", versionJson, StringComparison.Ordinal);
        Assert.Contains("\"smapiVersion\": \"4.5.2\"", versionJson, StringComparison.Ordinal);
        Assert.Contains("\"buildTimestamp\": \"2026-12-19T09:30:00+00:00\"", versionJson, StringComparison.Ordinal);
        Assert.EndsWith("\n", versionJson, StringComparison.Ordinal);

        var version = PackagingJson.Deserialize<VersionMetadata>(versionJson);
        Assert.Equal("1.2.3", version.ToolVersion);
        Assert.Equal("1.6.15.13", version.GameVersion);
        Assert.Equal(Renderer.OpenGl, version.Renderer);
        Assert.Equal("mono-nx-test", version.MonoVersion);
        Assert.Equal("4.5.2", version.SmapiVersion);
        Assert.Equal(FixedTimestamp, version.BuildTimestamp);
        Assert.Equal(FixedTimestamp.Offset, version.BuildTimestamp.Offset);
        Assert.Equal(result.PlanHash, version.PlanHash);

        // Build report.
        var report = await File.ReadAllTextAsync(Path.Combine(output, "BUILD-REPORT.md"));
        Assert.Contains("# StardewMAPI-nx SD Payload Build Report", report, StringComparison.Ordinal);
        Assert.Contains("opengl", report, StringComparison.Ordinal);
        Assert.Contains(result.PlanHash, report, StringComparison.Ordinal);
        Assert.Contains("Mod.A", report, StringComparison.Ordinal);
        Assert.Contains(hashA, report, StringComparison.Ordinal);
        Assert.Contains("3 file(s)", report, StringComparison.Ordinal);

        // Plan reflects execution.
        Assert.Equal(FixedTimestamp, result.Plan.CreatedAt);
        Assert.Equal("1.2.3", result.Plan.ToolVersion);
        Assert.Equal("1.6.15.13", result.Plan.Game.Version);
        Assert.Equal(Path.GetFullPath(game), result.Plan.Game.Path);
        Assert.Equal(Renderer.OpenGl, result.Plan.Renderer);
        Assert.Equal(["SwitchSmapi"], result.Plan.SelectedPlugins);
        Assert.Equal(
            ["ModA", "ModB"],
            result.Plan.ModRoots.Select(root => Path.GetFileName(root) ?? root).ToArray());
        Assert.Equal(["Content.Pack", "Mod.B", "Mod.A"], result.Plan.Mods.Select(mod => mod.Id).ToArray());
        Assert.All(result.Plan.Stages, stage => Assert.Equal(BuildStageStatus.Done, stage.Status));
        Assert.Equal(PlanHash.Compute(result.Plan), result.PlanHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Build_InvalidNroMagic_ReturnsErrorAndWritesNothing(bool dryRun)
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var badBytes = new byte[32];
        "HOMEBREW"u8.CopyTo(badBytes);
        "BAD!"u8.CopyTo(badBytes.AsSpan(SdPayloadBuilder.NroMagicOffset));
        var badNro = temp.WriteBytes("build/bad.nro", badBytes);
        var output = temp.Combine("out");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            NativeNroPath = badNro,
            DryRun = dryRun,
        });

        Assert.False(result.Success);
        Assert.Empty(result.Files);
        Assert.Equal(0, result.TotalBytes);
        Assert.False(Directory.Exists(output));
        Assert.Contains(result.Errors, error => error.Contains("NRO0", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("magic", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("BAD!", string.Join(" ", result.Errors), StringComparison.Ordinal);
        Assert.Equal(BuildStageStatus.Failed, result.Plan.Stages[0].Status);
        Assert.All(result.Plan.Stages.Skip(1), stage => Assert.Equal(BuildStageStatus.Skipped, stage.Status));
        Assert.NotEmpty(result.Plan.Errors);
        Assert.Equal(PlanHash.Compute(result.Plan), result.PlanHash);
    }

    [Fact]
    public async Task Build_LegacyNroMagicAtOffsetZero_ReturnsMagicError()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var legacyBytes = new byte[32];
        "NRO0"u8.CopyTo(legacyBytes);
        var legacyNro = temp.WriteBytes("build/legacy.nro", legacyBytes);

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = temp.Combine("out"),
            GamePath = game,
            NativeNroPath = legacyNro,
            DryRun = true,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("NRO0", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("offset 0x10", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Build_ShortNroFile_ReturnsMagicError()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var shortNro = temp.WriteBytes("build/short.nro", Encoding.ASCII.GetBytes("NR"));

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = temp.Combine("out"),
            GamePath = game,
            NativeNroPath = shortNro,
            DryRun = true,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("NRO0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_MissingGameDirectory_ReturnsErrorAndWritesNothing()
    {
        using var temp = new TempDirectory();
        var output = temp.Combine("out");
        var missingGame = temp.Combine("no-such-game");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = missingGame,
        });

        Assert.False(result.Success);
        Assert.Empty(result.Files);
        Assert.Equal(0, result.TotalBytes);
        Assert.False(Directory.Exists(output));
        Assert.Contains(result.Errors, error => error.Contains("Game directory not found", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_EmptyGamePath_ReturnsRequiredError()
    {
        using var temp = new TempDirectory();

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = temp.Combine("out"),
            GamePath = "",
        });

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("Game path is required", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_MissingContentDirectory_ReturnsError()
    {
        using var temp = new TempDirectory();
        var game = temp.CreateDirectory("game-without-content");
        var output = temp.Combine("out");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
        });

        Assert.False(result.Success);
        Assert.False(Directory.Exists(output));
        Assert.Contains(result.Errors, error => error.Contains("Game Content directory not found", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DryRun_WithoutNro_WarnsAndOmitsNro()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var output = temp.Combine("out");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            DryRun = true,
        });

        Assert.True(result.Success);
        Assert.Contains(result.Warnings, warning => warning.Contains("Native NRO was not supplied", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Files, file => file.RelativePath == SdPayloadBuilder.NativeNroRelativePath);
        var nativeStage = result.Plan.Stages.Single(stage => stage.Id == "stage-native");
        Assert.Equal(BuildStageStatus.Skipped, nativeStage.Status);
        var contentStage = result.Plan.Stages.Single(stage => stage.Id == "stage-content");
        Assert.Equal(BuildStageStatus.Pending, contentStage.Status);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task Build_ContentSourceDir_OverridesGameContent()
    {
        using var temp = new TempDirectory();
        var game = temp.CreateDirectory("game");
        temp.WriteText("game/Content/ShouldNotBeUsed.txt", "default");
        temp.WriteText("custom-content/OnlyFile.txt", "override");
        var output = temp.Combine("out");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            ContentSourceDir = temp.Combine("custom-content"),
        });

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(
            "override",
            await File.ReadAllTextAsync(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "OnlyFile.txt")));
        Assert.False(File.Exists(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "ShouldNotBeUsed.txt")));
        Assert.Contains(result.Warnings, warning => warning.Contains("Native NRO was not supplied", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_UserContentOverlays_MergeInOrderAndWinPerRelativePath()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        temp.WriteText("game/Content/LooseSprites/ControllerMaps.xnb", "desktop-sheet");
        temp.WriteText("game/Content/ContentHashes.json", "desktop-hashes");
        temp.WriteText("user-content-1/LooseSprites/ControllerMaps.xnb", "overlay-1-sheet");
        temp.WriteText("user-content-1/ContentHashes.json", "hashes-from-overlay-1");
        temp.WriteText("user-content-1/Data/New.txt", "new-from-1");
        temp.WriteText("user-content-2/LooseSprites/ControllerMaps.xnb", "overlay-2-sheet");
        temp.WriteText("user-content-2/Data/New.txt", "new-from-2");
        var overlay1 = temp.Combine("user-content-1");
        var overlay2 = temp.Combine("user-content-2");
        var output = temp.Combine("out");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            UserContentDirs = [overlay1, overlay2],
            DryRun = false,
        });

        Assert.True(result.Success, string.Join("; ", result.Errors));
        string contentRoot = Path.Combine(output, "switch", "StardewMAPI-nx", "Content");
        Assert.Equal("overlay-2-sheet", await File.ReadAllTextAsync(Path.Combine(contentRoot, "LooseSprites", "ControllerMaps.xnb")));
        Assert.Equal("hashes-from-overlay-1", await File.ReadAllTextAsync(Path.Combine(contentRoot, "ContentHashes.json")));
        Assert.Equal("new-from-2", await File.ReadAllTextAsync(Path.Combine(contentRoot, "Data", "New.txt")));
        Assert.True(File.Exists(Path.Combine(contentRoot, "Data", "Objects.json")));

        string[] contentFileEntries = result.Files
            .Where(file => file.RelativePath.StartsWith(SdPayloadBuilder.ContentRelativeDir + "/", StringComparison.Ordinal))
            .Select(file => file.RelativePath)
            .ToArray();
        Assert.Equal(contentFileEntries.Length, contentFileEntries.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(6, contentFileEntries.Length);
        Assert.Equal(
            contentFileEntries.OrderBy(path => path, StringComparer.Ordinal).ToArray(),
            contentFileEntries);

        var userStage = result.Plan.Stages.Single(stage => stage.Id == "stage-user-content");
        Assert.Equal(BuildStageStatus.Done, userStage.Status);
        Assert.Equal([overlay1, overlay2], userStage.Inputs);
        Assert.Contains(result.Plan.Stages.Single(stage => stage.Id == "stage-content").Inputs, path => path == temp.Combine("game", "Content"));
        string report = await File.ReadAllTextAsync(Path.Combine(output, "BUILD-REPORT.md"));
        Assert.Contains("User Content overlays", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_MissingUserContentDirectory_ReturnsError()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var output = temp.Combine("out");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            UserContentDirs = [temp.Combine("does-not-exist")],
        });

        Assert.False(result.Success);
        Assert.False(Directory.Exists(output));
        Assert.Contains(result.Errors, error => error.Contains("User content directory not found", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_DuplicateModIds_ReturnsError()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var output = temp.Combine("out");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            ModManifest =
            [
                new ModManifest { Id = "Same.Id", Name = "A", Version = "1.0.0", ContentPack = true },
                new ModManifest { Id = "same.id", Name = "B", Version = "1.0.0", ContentPack = true },
            ],
        });

        Assert.False(result.Success);
        Assert.False(Directory.Exists(output));
        Assert.Contains(result.Errors, error => error.Contains("Duplicate mod id", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_MissingEntryDll_WarnsAndOmitsHash()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var missingDll = Path.Combine(game, "Mods", "Ghost", "Ghost.dll");
        var output = temp.Combine("out");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            NativeNroPath = CreateValidNro(temp),
            ModManifest =
            [
                new ModManifest { Id = "Ghost.Mod", Name = "Ghost", Version = "1.0.0", Dll = missingDll },
            ],
        });

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains(result.Warnings, warning => warning.Contains("Entry DLL not found", StringComparison.Ordinal));
        var manifest = PackagingJson.Deserialize<ModBakeManifest>(
            await File.ReadAllTextAsync(Path.Combine(output, "switch", "StardewMAPI-nx", "mods-builtin.json")));
        var mod = Assert.Single(manifest.Mods);
        Assert.Null(mod.EntryDllSha256);
        Assert.Contains("Warnings (1)", await File.ReadAllTextAsync(Path.Combine(output, "BUILD-REPORT.md")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_OutputInsideContentSource_ReturnsError()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var content = Path.Combine(game, "Content");
        var output = Path.Combine(content, "out");

        var result = await SdPayloadBuilder.BuildAsync(new PayloadBuildOptions
        {
            OutputDir = output,
            GamePath = game,
            DryRun = true,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("must not be inside the content source", StringComparison.Ordinal));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task Build_DeterministicOutputAcrossRuns()
    {
        using var temp = new TempDirectory();
        var game = CreateFakeGame(temp);
        var nro = CreateValidNro(temp);
        var dll = temp.WriteBytes("mods/Deterministic/Deterministic.dll", [4, 5, 6]);
        var outputA = temp.Combine("out-a");
        var outputB = temp.Combine("out-b");

        PayloadBuildOptions MakeOptions(string output) => new()
        {
            OutputDir = output,
            GamePath = game,
            NativeNroPath = nro,
            ModManifest =
            [
                new ModManifest { Id = "Deterministic.Mod", Name = "Deterministic", Version = "1.0.0", Dll = dll },
            ],
            BuildTimestamp = FixedTimestamp,
            ToolVersion = "0.1.0",
            GameVersion = "1.6.15.13",
            MonoVersion = "mono-nx-test",
            SmapiVersion = "4.5.2",
        };

        var first = await SdPayloadBuilder.BuildAsync(MakeOptions(outputA));
        var second = await SdPayloadBuilder.BuildAsync(MakeOptions(outputB));

        Assert.True(first.Success, string.Join("; ", first.Errors));
        Assert.True(second.Success, string.Join("; ", second.Errors));
        Assert.Equal(first.PlanHash, second.PlanHash);
        Assert.Equal(first.TotalBytes, second.TotalBytes);
        Assert.Equal(
            first.Files.Select(file => file.RelativePath),
            second.Files.Select(file => file.RelativePath));

        static string NormalizeOutput(string path, string output) =>
            path.Replace(output, "<output>", StringComparison.Ordinal).Replace('\\', '/');

        var reportA = NormalizeOutput(await File.ReadAllTextAsync(Path.Combine(outputA, "BUILD-REPORT.md")), outputA);
        var reportB = NormalizeOutput(await File.ReadAllTextAsync(Path.Combine(outputB, "BUILD-REPORT.md")), outputB);
        Assert.Equal(reportA, reportB);

        var manifestA = await File.ReadAllTextAsync(Path.Combine(outputA, "switch", "StardewMAPI-nx", "mods-builtin.json"));
        var manifestB = await File.ReadAllTextAsync(Path.Combine(outputB, "switch", "StardewMAPI-nx", "mods-builtin.json"));
        Assert.Equal(manifestA, manifestB);

        var versionA = await File.ReadAllTextAsync(Path.Combine(outputA, "switch", "StardewMAPI-nx", "version.json"));
        var versionB = await File.ReadAllTextAsync(Path.Combine(outputB, "switch", "StardewMAPI-nx", "version.json"));
        Assert.Equal(versionA, versionB);
    }
}
