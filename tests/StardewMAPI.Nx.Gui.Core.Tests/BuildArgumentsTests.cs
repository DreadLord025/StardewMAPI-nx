using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class BuildArgumentsTests
{
    private static readonly CliCapabilities FullNspCapabilities = new(
        SupportsNsp: true,
        SupportsKeys: true,
        SupportsTitleId: true,
        SupportsTitle: true,
        SupportsIcon: true,
        SupportsContentRoot: true);

    private static BuildRequest Request(Action<BuildRequestBuilder>? configure = null)
    {
        var builder = new BuildRequestBuilder();
        configure?.Invoke(builder);
        return builder.Build();
    }

    private sealed class BuildRequestBuilder
    {
        public string RepoRoot { get; set; } = @"C:\repo";

        public string GameDir { get; set; } = @"C:\game";

        public string ModsDir { get; set; } = @"C:\mods";

        public string KeysFile { get; set; } = @"C:\keys\prod.keys";

        public string OutputDir { get; set; } = @"C:\out";

        public string WorkDir { get; set; } = @"C:\work";

        public string TitleId { get; set; } = GuiSettings.DefaultTitleId;

        public string TitleName { get; set; } = "My Stardew Build";

        public string Version { get; set; } = "1.2.3";

        public string IconPath { get; set; } = string.Empty;

        public OutputKind OutputKind { get; set; } = OutputKind.Nsp;

        public ModAotMode ModAot { get; set; } = ModAotMode.Full;

        public AotMode AotMode { get; set; } = AotMode.Fast;

        public bool GenerateContentReaders { get; set; } = true;

        public bool JsonSaves { get; set; }

        public bool Lz4Xnb { get; set; }

        public bool PerformanceLogging { get; set; }

        public bool Fresh { get; set; }

        public DockerMode Docker { get; set; } = DockerMode.Auto;

        public string DockerImage { get; set; } = GuiSettings.DefaultDockerImage;

        public string InputsDir { get; set; } = string.Empty;

        public string ContentRoot { get; set; } = string.Empty;

        public bool ModsPresent { get; set; } = true;

        public BuildRequest Build() => new()
        {
            RepoRoot = RepoRoot,
            GameDir = GameDir,
            ModsDir = ModsDir,
            KeysFile = KeysFile,
            OutputDir = OutputDir,
            WorkDir = WorkDir,
            TitleId = TitleId,
            TitleName = TitleName,
            Version = Version,
            IconPath = IconPath,
            OutputKind = OutputKind,
            ModAot = ModAot,
            AotMode = AotMode,
            GenerateContentReaders = GenerateContentReaders,
            JsonSaves = JsonSaves,
            Lz4Xnb = Lz4Xnb,
            PerformanceLogging = PerformanceLogging,
            Fresh = Fresh,
            Docker = Docker,
            DockerImage = DockerImage,
            InputsDir = InputsDir,
            ContentRoot = ContentRoot,
            ModsPresent = ModsPresent,
        };
    }

    [Fact]
    public void SdPackage_BaselineArgs_AreBuiltInOrder()
    {
        var result = BuildArguments.Build(Request(b => b.OutputKind = OutputKind.SdPackage), CliCapabilities.None);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(
            [
                "build",
                "--game-dir", @"C:\game",
                "--mods-dir", @"C:\mods",
                "--workdir", @"C:\work",
                "--out-dir", @"C:\out",
                "--version", "1.2.3",
                "--full-aot-inputs",
                "--docker-image", GuiSettings.DefaultDockerImage,
                "--no-color",
            ],
            result.Arguments);
        Assert.Equal(@"C:\repo", result.Environment[RepoLocator.RootEnvironmentVariable]);
        Assert.DoesNotContain(BuildArguments.ProdKeysEnvironmentVariable, result.Environment.Keys);
        // CLI without --no-perf-logging: a warning is emitted because diagnostics cannot be disabled.
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("--no-perf-logging", warning);
    }

    [Fact]
    public void SdPackage_Fresh_IsForwarded_AndGameDirIsAlwaysRequired()
    {
        var result = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.Fresh = true;
        }), CliCapabilities.None);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Contains("--fresh", result.Arguments);
        Assert.DoesNotContain("--zip", result.Arguments);
        Assert.DoesNotContain("--from-stage", result.Arguments);

        var noGame = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.GameDir = string.Empty;
        }), CliCapabilities.None);
        Assert.False(noGame.IsValid);
        Assert.Contains(noGame.Errors, error => error.Contains("Game folder", StringComparison.Ordinal));
        Assert.DoesNotContain("--game-dir", noGame.Arguments);
    }

    [Fact]
    public void ModsAndContentReadersToggles_AreForwarded_WithoutZipOrNoBake()
    {
        var result = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.Nsp;
            b.GenerateContentReaders = false;
            b.ModAot = ModAotMode.Minimal;
        }), FullNspCapabilities);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Contains("--minimal-aot-inputs", result.Arguments);
        Assert.DoesNotContain("--full-aot-inputs", result.Arguments);
        Assert.Contains("--no-content-readers", result.Arguments);
        Assert.Contains("--nsp", result.Arguments);
        Assert.DoesNotContain("--no-bake", result.Arguments);
        Assert.DoesNotContain("--zip", result.Arguments);
        Assert.Contains(result.Warnings, warning => warning.Contains("--no-perf-logging", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingOutputFolder_AndMissingGameFolder_AreErrors()
    {
        var result = BuildArguments.Build(Request(b =>
        {
            b.OutputDir = " ";
            b.GameDir = string.Empty;
        }), CliCapabilities.None);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("Output folder", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("Game folder", StringComparison.Ordinal));
    }

    [Fact]
    public void ModAot_Full_AndMinimal_AreFlaggedWhenModsPresent_WithoutCapabilityGate()
    {
        var full = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.ModAot = ModAotMode.Full;
        }), CliCapabilities.None);
        Assert.True(full.IsValid, string.Join("; ", full.Errors));
        Assert.Contains("--full-aot-inputs", full.Arguments);
        Assert.DoesNotContain("--minimal-aot-inputs", full.Arguments);
        Assert.Contains(full.Warnings, warning => warning.Contains("--no-perf-logging", StringComparison.Ordinal));

        var minimal = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.ModAot = ModAotMode.Minimal;
        }), CliCapabilities.None);
        Assert.True(minimal.IsValid, string.Join("; ", minimal.Errors));
        Assert.Contains("--minimal-aot-inputs", minimal.Arguments);
        Assert.DoesNotContain("--full-aot-inputs", minimal.Arguments);
        Assert.Contains(minimal.Warnings, warning => warning.Contains("--no-perf-logging", StringComparison.Ordinal));
    }

    [Fact]
    public void ModAot_WithoutMods_PassesNoFlag_AndNoWarning()
    {
        foreach (var mode in new[] { ModAotMode.Full, ModAotMode.Minimal })
        {
            var result = BuildArguments.Build(Request(b =>
            {
                b.OutputKind = OutputKind.SdPackage;
                b.ModAot = mode;
                b.ModsDir = string.Empty;
            }), CliCapabilities.None);

            Assert.True(result.IsValid, string.Join("; ", result.Errors));
            Assert.Contains(result.Warnings, warning => warning.Contains("--no-perf-logging", StringComparison.Ordinal));
            Assert.DoesNotContain("--mods-dir", result.Arguments);
            Assert.DoesNotContain("--full-aot-inputs", result.Arguments);
            Assert.DoesNotContain("--minimal-aot-inputs", result.Arguments);
        }
    }

    [Fact]
    public void ModAot_EmptyModsFolder_WithModsPresentFalse_PassesNoFlag()
    {
        foreach (var mode in new[] { ModAotMode.Full, ModAotMode.Minimal })
        {
            var result = BuildArguments.Build(Request(b =>
            {
                b.OutputKind = OutputKind.SdPackage;
                b.ModAot = mode;
                b.ModsDir = @"C:\mods";
                b.ModsPresent = false;
            }), CliCapabilities.None);

            Assert.True(result.IsValid, string.Join("; ", result.Errors));
            Assert.Contains("--mods-dir", result.Arguments);
            Assert.DoesNotContain("--full-aot-inputs", result.Arguments);
            Assert.DoesNotContain("--minimal-aot-inputs", result.Arguments);
        }
    }

    [Fact]
    public void DockerModesAndPaths_AreForwarded()
    {
        var force = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.Docker = DockerMode.Force;
            b.InputsDir = @"C:\inputs";
            b.DockerImage = "custom-image:1";
        }), CliCapabilities.None);
        Assert.Contains("--docker", force.Arguments);
        Assert.DoesNotContain("--no-docker", force.Arguments);
        Assert.Equal(@"C:\inputs", force.Arguments[force.Arguments.ToList().IndexOf("--inputs-dir") + 1]);
        Assert.Equal("custom-image:1", force.Arguments[force.Arguments.ToList().IndexOf("--docker-image") + 1]);

        var disable = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.Docker = DockerMode.Disable;
        }), CliCapabilities.None);
        Assert.Contains("--no-docker", disable.Arguments);
        Assert.DoesNotContain("--docker", disable.Arguments);
    }

    [Fact]
    public void Nsp_WithoutCliSupport_IsAnError()
    {
        var result = BuildArguments.Build(Request(), CliCapabilities.None);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("--nsp", StringComparison.Ordinal));
        Assert.DoesNotContain("--nsp", result.Arguments);
    }

    [Fact]
    public void Nsp_WithFullSupport_ForwardsAllNspOptionsAndEnvironment()
    {
        var result = BuildArguments.Build(Request(b =>
        {
            b.TitleId = "0X010053544457ABCD";
            b.ContentRoot = "romfs:/Content";
        }), FullNspCapabilities);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("--no-perf-logging", warning);
        var args = result.Arguments.ToList();
        Assert.Contains("--nsp", args);
        Assert.Equal(@"C:\keys\prod.keys", args[args.IndexOf("--keys") + 1]);
        Assert.Equal("010053544457abcd", args[args.IndexOf("--title-id") + 1]);
        Assert.Equal("My Stardew Build", args[args.IndexOf("--title") + 1]);
        Assert.DoesNotContain("--author", args);
        Assert.Equal(Path.Combine(@"C:\repo", "scripts", "nsp", "icon-256.jpg"), args[args.IndexOf("--icon") + 1]);
        Assert.Equal("romfs:/Content", args[args.IndexOf("--content-root") + 1]);
        Assert.Equal(@"C:\keys\prod.keys", result.Environment[BuildArguments.ProdKeysEnvironmentVariable]);
    }

    [Fact]
    public void Nsp_MissingKeys_AndInvalidTitleId_AreErrors()
    {
        var result = BuildArguments.Build(Request(b =>
        {
            b.KeysFile = "  ";
            b.TitleId = "0100XYZ";
        }), FullNspCapabilities);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("prod.keys is required", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("Title ID", StringComparison.Ordinal));
    }

    [Fact]
    public void Nsp_WithoutOptionalCliFlags_WarnsAndFallsBackToEnv()
    {
        var caps = new CliCapabilities(SupportsNsp: true, SupportsTitleName: true);
        var result = BuildArguments.Build(Request(b => b.IconPath = @"C:\art\custom.jpg"), caps);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Contains("--nsp", result.Arguments);
        Assert.DoesNotContain("--keys", result.Arguments);
        Assert.DoesNotContain("--title-id", result.Arguments);
        Assert.DoesNotContain("--icon", result.Arguments);
        Assert.DoesNotContain("--author", result.Arguments);
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains("author", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("My Stardew Build", result.Arguments[result.Arguments.ToList().IndexOf("--title-name") + 1]);
        Assert.Equal(@"C:\keys\prod.keys", result.Environment[BuildArguments.ProdKeysEnvironmentVariable]);
        Assert.Contains(result.Warnings, warning => warning.Contains("--keys", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Contains("--title-id", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Contains("--icon", StringComparison.Ordinal));
    }

    [Fact]
    public void Nsp_IconAbsolutePath_IsPreserved_AndEmptyUsesRepoDefault()
    {
        var absolute = BuildArguments.Build(Request(b => b.IconPath = @"C:\art\custom.jpg"), FullNspCapabilities);
        Assert.Equal(@"C:\art\custom.jpg", absolute.Arguments[absolute.Arguments.ToList().IndexOf("--icon") + 1]);

        var fallback = BuildArguments.Build(Request(b => b.IconPath = ""), FullNspCapabilities);
        Assert.Equal(Path.Combine(@"C:\repo", "scripts", "nsp", "icon-256.jpg"), fallback.Arguments[fallback.Arguments.ToList().IndexOf("--icon") + 1]);
    }

    [Fact]
    public void ContentRoot_UnsupportedCli_IsWarnedAndIgnored()
    {
        var result = BuildArguments.Build(Request(b => b.ContentRoot = "romfs:/Content"), FullNspCapabilities with { SupportsContentRoot = false });

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.DoesNotContain("--content-root", result.Arguments);
        Assert.Contains(result.Warnings, warning => warning.Contains("--content-root", StringComparison.Ordinal));
    }

    [Fact]
    public void FromSettings_MapsAllFieldsAndDefaultWorkDir()
    {
        var settings = new GuiSettings
        {
            GameDir = " C:\\game ",
            ModsDir = "C:\\mods",
            KeysFile = "C:\\keys\\prod.keys",
            OutputDir = "C:\\out",
            WorkDir = "",
            TitleId = "0100535444570000",
            TitleName = "Title",
            Version = "0.9.0",
            IconPath = "scripts/nsp/icon-256.jpg",
            OutputKind = OutputKind.SdPackage,
            ModAot = ModAotMode.Minimal,
            AotMode = AotMode.Optimized,
            GenerateContentReaders = false,
            JsonSaves = true,
            Lz4Xnb = true,
            Fresh = true,
            Docker = DockerMode.Disable,
            DockerImage = "img:1",
            InputsDir = "C:\\inputs",
            RepoRoot = "C:\\configured-repo",
            CliDll = "C:\\cli\\stardewmapi-nx.dll",
            ContentRoot = "romfs:/Content",
        };

        var request = BuildRequest.FromSettings(settings, resolvedRepoRoot: "C:\\resolved-repo");

        Assert.Equal("C:\\resolved-repo", request.RepoRoot);
        Assert.Equal("C:\\game", request.GameDir);
        Assert.Equal("C:\\mods", request.ModsDir);
        Assert.Equal("C:\\keys\\prod.keys", request.KeysFile);
        Assert.Equal("C:\\out", request.OutputDir);
        Assert.Equal("0100535444570000", request.TitleId);
        Assert.Equal("0.9.0", request.Version);
        Assert.Equal("scripts/nsp/icon-256.jpg", request.IconPath);
        Assert.Equal(GuiSettings.DefaultWorkDir(), request.WorkDir);
        Assert.Equal(OutputKind.SdPackage, request.OutputKind);
        Assert.Equal(ModAotMode.Minimal, request.ModAot);
        Assert.Equal(AotMode.Optimized, request.AotMode);
        Assert.False(request.GenerateContentReaders);
        Assert.True(request.JsonSaves);
        Assert.True(request.Lz4Xnb);
        Assert.True(request.Fresh);
        Assert.Equal(DockerMode.Disable, request.Docker);
        Assert.Equal("img:1", request.DockerImage);
        Assert.Equal("C:\\inputs", request.InputsDir);
        Assert.Equal("romfs:/Content", request.ContentRoot);
        Assert.Equal("Title", request.TitleName);
    }

    [Fact]
    public void FormatForDisplay_QuotesArgumentsWithSpaces()
    {
        var text = BuildArguments.FormatForDisplay(["build", "--game-dir", @"C:\My Games\Stardew Valley", "--title", "My \"Build\""]);

        Assert.Equal("build --game-dir \"C:\\My Games\\Stardew Valley\" --title \"My \\\"Build\\\"\"", text);
    }

    [Fact]
    public void ResolveIconPath_KeepsWindowsAbsolutePaths_OnEveryPlatform()
    {
        Assert.Equal(@"C:\art\custom.jpg", BuildArguments.ResolveIconPath(@"C:\art\custom.jpg", @"C:\repo"));
        Assert.Equal(@"C:\art\custom.jpg", BuildArguments.ResolveIconPath(@"  C:\art\custom.jpg  ", null));
        Assert.Equal(@"\\server\share\icon.jpg", BuildArguments.ResolveIconPath(@"\\server\share\icon.jpg", @"C:\repo"));
        Assert.Equal("C:/art/custom.jpg", BuildArguments.ResolveIconPath("C:/art/custom.jpg", null).Replace('\\', '/'));
    }

    [Fact]
    public void ResolveIconPath_ResolvesRelativePathsWithPlatformSeparators()
    {
        var repo = Path.Combine(Path.GetTempPath(), "StardewMAPI-nx-repo-test");
        var expected = Path.Combine(repo, "scripts", "nsp", "icon-256.jpg");

        Assert.Equal(expected, BuildArguments.ResolveIconPath("scripts/nsp/icon-256.jpg", repo));
        Assert.Equal(expected, BuildArguments.ResolveIconPath(@"scripts\nsp\icon-256.jpg", repo));
        Assert.Equal(expected, BuildArguments.ResolveIconPath("", repo));
        Assert.Equal(Path.Combine("scripts", "nsp", "icon-256.jpg"), BuildArguments.ResolveIconPath("scripts/nsp/icon-256.jpg", null));
    }

    [Fact]
    public void ResolveIconPath_KeepsUnixAbsolutePaths_OnNonWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal("/opt/icons/icon.jpg", BuildArguments.ResolveIconPath("/opt/icons/icon.jpg", "/repo"));
    }

    [Fact]
    public void AotMode_Optimized_RequiresCliSupport_AndForwardsTheFlag()
    {
        var unsupported = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.AotMode = AotMode.Optimized;
        }), CliCapabilities.None);
        Assert.False(unsupported.IsValid);
        Assert.Contains(unsupported.Errors, error => error.Contains("--aot-mode optimized", StringComparison.Ordinal));
        Assert.DoesNotContain("--aot-mode", unsupported.Arguments);

        var supported = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.AotMode = AotMode.Optimized;
        }), new CliCapabilities(SupportsAotMode: true, SupportsPerfLogging: true));
        Assert.True(supported.IsValid, string.Join("; ", supported.Errors));
        var args = supported.Arguments.ToList();
        Assert.Equal("optimized", args[args.IndexOf("--aot-mode") + 1]);
        Assert.Empty(supported.Warnings);

        var fast = BuildArguments.Build(Request(b => b.OutputKind = OutputKind.SdPackage), new CliCapabilities(SupportsAotMode: true, SupportsPerfLogging: true));
        Assert.True(fast.IsValid, string.Join("; ", fast.Errors));
        Assert.DoesNotContain("--aot-mode", fast.Arguments);
    }

    [Fact]
    public void JsonSaves_IsForwardedOnlyWhenTheCliAdvertisesIt()
    {
        var unsupported = BuildArguments.Build(Request(b => b.JsonSaves = true), FullNspCapabilities);
        Assert.False(unsupported.IsValid);
        Assert.Contains(unsupported.Errors, error => error.Contains("--json-saves", StringComparison.Ordinal));
        Assert.DoesNotContain("--json-saves", unsupported.Arguments);

        var supported = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.JsonSaves = true;
        }), FullNspCapabilities with { SupportsJsonSaves = true });
        Assert.True(supported.IsValid, string.Join("; ", supported.Errors));
        Assert.Contains("--json-saves", supported.Arguments);

        var off = BuildArguments.Build(Request(b => b.OutputKind = OutputKind.SdPackage), FullNspCapabilities with { SupportsJsonSaves = true });
        Assert.True(off.IsValid, string.Join("; ", off.Errors));
        Assert.DoesNotContain("--json-saves", off.Arguments);
    }

    [Fact]
    public void Lz4Xnb_DefaultOff_IsForwardedOnlyWhenRequestedAndAdvertised()
    {
        var off = BuildArguments.Build(Request(b => b.OutputKind = OutputKind.SdPackage), FullNspCapabilities with { SupportsLz4Xnb = true });
        Assert.True(off.IsValid, string.Join("; ", off.Errors));
        Assert.DoesNotContain("--lz4-xnb", off.Arguments);

        var offNsp = BuildArguments.Build(Request(), FullNspCapabilities with { SupportsLz4Xnb = true });
        Assert.True(offNsp.IsValid, string.Join("; ", offNsp.Errors));
        Assert.DoesNotContain("--lz4-xnb", offNsp.Arguments);

        var unsupported = BuildArguments.Build(Request(b => b.Lz4Xnb = true), FullNspCapabilities);
        Assert.False(unsupported.IsValid);
        Assert.Contains(unsupported.Errors, error => error.Contains("--lz4-xnb", StringComparison.Ordinal));
        Assert.DoesNotContain("--lz4-xnb", unsupported.Arguments);

        var supported = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.Lz4Xnb = true;
        }), FullNspCapabilities with { SupportsLz4Xnb = true });
        Assert.True(supported.IsValid, string.Join("; ", supported.Errors));
        Assert.Contains("--lz4-xnb", supported.Arguments);
        Assert.DoesNotContain("--lz4-xnb-categories", supported.Arguments);

        var supportedNsp = BuildArguments.Build(Request(b => b.Lz4Xnb = true), FullNspCapabilities with { SupportsLz4Xnb = true });
        Assert.True(supportedNsp.IsValid, string.Join("; ", supportedNsp.Errors));
        Assert.Contains("--lz4-xnb", supportedNsp.Arguments);
        Assert.Contains("--nsp", supportedNsp.Arguments);
    }

    [Fact]
    public void PerformanceLogging_DefaultOff_PassesNoPerfLogging_AndOptInPassesPerfLogging()
    {
        var caps = FullNspCapabilities with { SupportsPerfLogging = true };

        var off = BuildArguments.Build(Request(b => b.OutputKind = OutputKind.SdPackage), caps);
        Assert.True(off.IsValid, string.Join("; ", off.Errors));
        Assert.Contains("--no-perf-logging", off.Arguments);
        Assert.DoesNotContain("--perf-logging", off.Arguments);

        var on = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.PerformanceLogging = true;
        }), caps);
        Assert.True(on.IsValid, string.Join("; ", on.Errors));
        Assert.Contains("--perf-logging", on.Arguments);
        Assert.DoesNotContain("--no-perf-logging", on.Arguments);

        // Older CLIs without --perf-logging/--no-perf-logging get neither flag and a warning that
        // performance diagnostics cannot be disabled (their default stays).
        var legacy = BuildArguments.Build(Request(b => b.OutputKind = OutputKind.SdPackage), FullNspCapabilities);
        Assert.True(legacy.IsValid, string.Join("; ", legacy.Errors));
        Assert.DoesNotContain("--perf-logging", legacy.Arguments);
        Assert.DoesNotContain("--no-perf-logging", legacy.Arguments);
        Assert.Contains(legacy.Warnings, warning => warning.Contains("--no-perf-logging", StringComparison.Ordinal));
    }

    [Fact]
    public void AllControls_SupportedCli_MapsEveryOptionToCliArguments()
    {
        var caps = new CliCapabilities(
            SupportsNsp: true,
            SupportsKeys: true,
            SupportsTitleId: true,
            SupportsTitle: true,
            SupportsIcon: true,
            SupportsContentRoot: true,
            SupportsFullModAot: true,
            SupportsMinimalModAot: true,
            SupportsJsonSaves: true,
            SupportsAotMode: true,
            SupportsLz4Xnb: true,
            SupportsPerfLogging: true);
        var result = BuildArguments.Build(Request(b =>
        {
            b.GameDir = @"C:\game";
            b.ModsDir = @"C:\mods";
            b.KeysFile = @"C:\keys\prod.keys";
            b.OutputDir = @"C:\out";
            b.WorkDir = @"C:\work";
            b.TitleId = "0100AABBCCDD0000";
            b.TitleName = "My Farm";
            b.Version = "2.3.4";
            b.IconPath = @"C:\art\icon.jpg";
            b.OutputKind = OutputKind.Nsp;
            b.ModAot = ModAotMode.Full;
            b.AotMode = AotMode.Optimized;
            b.GenerateContentReaders = false;
            b.JsonSaves = true;
            b.Lz4Xnb = true;
            b.PerformanceLogging = true;
            b.Fresh = true;
            b.Docker = DockerMode.Force;
            b.DockerImage = "custom-image:1";
            b.InputsDir = @"C:\inputs";
            b.ContentRoot = "romfs:/Content";
        }), caps);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Empty(result.Warnings);
        var args = result.Arguments.ToList();
        Assert.Equal("build", args[0]);
        Assert.Equal(@"C:\game", ArgAfter(args, "--game-dir"));
        Assert.Equal(@"C:\mods", ArgAfter(args, "--mods-dir"));
        Assert.Equal(@"C:\work", ArgAfter(args, "--workdir"));
        Assert.Equal(@"C:\out", ArgAfter(args, "--out-dir"));
        Assert.Equal("2.3.4", ArgAfter(args, "--version"));
        Assert.DoesNotContain("--no-bake", args);
        Assert.Contains("--no-content-readers", args);
        Assert.Equal("optimized", ArgAfter(args, "--aot-mode"));
        Assert.Contains("--json-saves", args);
        Assert.Contains("--lz4-xnb", args);
        Assert.Contains("--perf-logging", args);
        Assert.DoesNotContain("--no-perf-logging", args);
        Assert.Contains("--full-aot-inputs", args);
        Assert.DoesNotContain("--minimal-aot-inputs", args);
        Assert.Contains("--fresh", args);
        Assert.DoesNotContain("--from-stage", args);
        Assert.Contains("--docker", args);
        Assert.DoesNotContain("--no-docker", args);
        Assert.Equal(@"C:\inputs", ArgAfter(args, "--inputs-dir"));
        Assert.Equal("custom-image:1", ArgAfter(args, "--docker-image"));
        Assert.Equal("romfs:/Content", ArgAfter(args, "--content-root"));
        Assert.DoesNotContain("--zip", args);
        Assert.Contains("--nsp", args);
        Assert.Equal("0100aabbccdd0000", ArgAfter(args, "--title-id"));
        Assert.Equal("My Farm", ArgAfter(args, "--title"));
        Assert.DoesNotContain("--author", args);
        Assert.Equal(@"C:\art\icon.jpg", ArgAfter(args, "--icon"));
        Assert.Equal(@"C:\keys\prod.keys", ArgAfter(args, "--keys"));
        Assert.Equal("--no-color", args[^1]);
        Assert.Equal(@"C:\repo", result.Environment[RepoLocator.RootEnvironmentVariable]);
        Assert.Equal(@"C:\keys\prod.keys", result.Environment[BuildArguments.ProdKeysEnvironmentVariable]);
    }

    [Fact]
    public void SdPackage_IgnoresNspOnlyFields_AndStillForwardsSharedOptions()
    {
        var caps = new CliCapabilities(
            SupportsNsp: true,
            SupportsKeys: true,
            SupportsTitleId: true,
            SupportsTitle: true,
            SupportsIcon: true,
            SupportsContentRoot: true,
            SupportsJsonSaves: true,
            SupportsAotMode: true,
            SupportsLz4Xnb: true,
            SupportsFullModAot: true,
            SupportsPerfLogging: true);
        var result = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.TitleId = "not-a-valid-title-id";
            b.TitleName = "Ignored title";
            b.IconPath = @"C:\missing.jpg";
            b.KeysFile = string.Empty;
            b.AotMode = AotMode.Optimized;
            b.JsonSaves = true;
            b.Lz4Xnb = true;
            b.Docker = DockerMode.Disable;
            b.DockerImage = string.Empty;
        }), caps);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Empty(result.Warnings);
        var args = result.Arguments.ToList();
        Assert.DoesNotContain("--nsp", args);
        Assert.DoesNotContain("--keys", args);
        Assert.DoesNotContain("--title-id", args);
        Assert.DoesNotContain("--title", args);
        Assert.DoesNotContain("--author", args);
        Assert.DoesNotContain("--icon", args);
        Assert.DoesNotContain("--docker-image", args);
        Assert.DoesNotContain("--zip", args);
        Assert.DoesNotContain(BuildArguments.ProdKeysEnvironmentVariable, result.Environment.Keys);
        Assert.Contains("--no-docker", args);
        Assert.Equal("optimized", ArgAfter(args, "--aot-mode"));
        Assert.Contains("--json-saves", args);
        Assert.Contains("--lz4-xnb", args);
    }

    private static string? ArgAfter(IReadOnlyList<string> arguments, string name)
    {
        for (var i = 0; i < arguments.Count - 1; i++)
        {
            if (string.Equals(arguments[i], name, StringComparison.Ordinal))
            {
                return arguments[i + 1];
            }
        }

        return null;
    }

    [Fact]
    public void FromSettings_NormalizesQuotedPaths_AndResolvesRelativePathsAgainstRepoRoot()
    {
        var settings = new GuiSettings
        {
            GameDir = "\"C:\\Games\\Stardew Valley\"",
            ModsDir = "mods",
            KeysFile = " \"C:\\keys\\prod.keys\" ",
            OutputDir = "out",
            WorkDir = "work",
            InputsDir = "inputs",
            RepoRoot = "C:\\repo",
        };

        var request = BuildRequest.FromSettings(settings, resolvedRepoRoot: "C:\\repo");

        Assert.Equal("C:\\Games\\Stardew Valley", request.GameDir);
        Assert.Equal("C:\\keys\\prod.keys", request.KeysFile);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(Path.Combine("C:\\repo", "mods"), request.ModsDir);
            Assert.Equal(Path.Combine("C:\\repo", "out"), request.OutputDir);
            Assert.Equal(Path.Combine("C:\\repo", "work"), request.WorkDir);
            Assert.Equal(Path.Combine("C:\\repo", "inputs"), request.InputsDir);
        }

        // Build() itself also strips wrapping quotes from hand-built requests.
        var result = BuildArguments.Build(request with
        {
            GameDir = "\"C:\\Games\\Stardew Valley\"",
            OutputDir = "\"C:\\out\"",
            TitleId = GuiSettings.DefaultTitleId,
            KeysFile = "\"C:\\keys\\prod.keys\"",
            IconPath = "\"C:\\art\\icon.jpg\"",
            ModsDir = string.Empty,
            WorkDir = "C:\\work",
            JsonSaves = false,
        }, FullNspCapabilities with { SupportsPerfLogging = true });
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(@"C:\Games\Stardew Valley", ArgAfter(result.Arguments, "--game-dir"));
        Assert.Equal(@"C:\out", ArgAfter(result.Arguments, "--out-dir"));
        Assert.Equal(@"C:\keys\prod.keys", ArgAfter(result.Arguments, "--keys"));
        Assert.Equal(@"C:\art\icon.jpg", ArgAfter(result.Arguments, "--icon"));
    }

    [Fact]
    public void PathUtil_RecognizesAbsolutePathsFromBothPlatforms()
    {
        Assert.True(PathUtil.IsAbsolute(@"C:\art\custom.jpg"));
        Assert.True(PathUtil.IsAbsolute("C:/art/custom.jpg"));
        Assert.True(PathUtil.IsAbsolute(@"\\server\share\icon.jpg"));
        Assert.True(PathUtil.IsAbsolute("/opt/icons/icon.jpg"));
        Assert.False(PathUtil.IsAbsolute(@"scripts\nsp\icon-256.jpg"));
        Assert.False(PathUtil.IsAbsolute("scripts/nsp/icon-256.jpg"));
        Assert.Equal(Path.Combine("root", "a", "b", "c.dll"), PathUtil.CombineRelative("root", @"a\b/c.dll"));
        Assert.Equal(Path.Combine(@"C:\repo", "scripts", "nsp", "icon-256.jpg"), PathUtil.CombineRelative(@"C:\repo", "scripts/nsp/icon-256.jpg"));
    }
}
