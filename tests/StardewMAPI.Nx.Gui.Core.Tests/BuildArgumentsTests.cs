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
        SupportsAuthor: true,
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

        public string Author { get; set; } = "Tester";

        public string Version { get; set; } = "1.2.3";

        public string IconPath { get; set; } = string.Empty;

        public OutputKind OutputKind { get; set; } = OutputKind.Nsp;

        public ModAotMode ModAot { get; set; } = ModAotMode.Minimal;

        public AotMode AotMode { get; set; } = AotMode.Fast;

        public bool BakeMods { get; set; } = true;

        public bool GenerateContentReaders { get; set; } = true;

        public bool JsonSaves { get; set; }

        public bool Zip { get; set; }

        public bool Fresh { get; set; }

        public string FromStage { get; set; } = string.Empty;

        public DockerMode Docker { get; set; } = DockerMode.Auto;

        public string DockerImage { get; set; } = GuiSettings.DefaultDockerImage;

        public string InputsDir { get; set; } = string.Empty;

        public string ContentRoot { get; set; } = string.Empty;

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
            Author = Author,
            Version = Version,
            IconPath = IconPath,
            OutputKind = OutputKind,
            ModAot = ModAot,
            AotMode = AotMode,
            BakeMods = BakeMods,
            GenerateContentReaders = GenerateContentReaders,
            JsonSaves = JsonSaves,
            Zip = Zip,
            Fresh = Fresh,
            FromStage = FromStage,
            Docker = Docker,
            DockerImage = DockerImage,
            InputsDir = InputsDir,
            ContentRoot = ContentRoot,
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
                "--docker-image", GuiSettings.DefaultDockerImage,
                "--no-color",
            ],
            result.Arguments);
        Assert.Equal(@"C:\repo", result.Environment[RepoLocator.RootEnvironmentVariable]);
        Assert.DoesNotContain(BuildArguments.ProdKeysEnvironmentVariable, result.Environment.Keys);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void SdPackage_Zip_IsForwarded_AndFreshFromStageToggles()
    {
        var result = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.Zip = true;
            b.Fresh = true;
            b.FromStage = "PACKAGE";
            b.GameDir = string.Empty;
        }), CliCapabilities.None);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Contains("--zip", result.Arguments);
        Assert.Contains("--fresh", result.Arguments);
        Assert.Equal("package", result.Arguments[result.Arguments.ToList().IndexOf("--from-stage") + 1]);
        Assert.DoesNotContain("--game-dir", result.Arguments);
    }

    [Fact]
    public void ModsAndContentReadersToggles_AreForwarded_AndZipAppliesToNspToo()
    {
        var result = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.Nsp;
            b.Zip = true;
            b.BakeMods = false;
            b.GenerateContentReaders = false;
        }), FullNspCapabilities);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Contains("--no-bake", result.Arguments);
        Assert.Contains("--no-content-readers", result.Arguments);
        Assert.Contains("--zip", result.Arguments);
        Assert.Contains("--nsp", result.Arguments);
        Assert.Contains(result.Warnings, warning => warning.Contains("Bake mods", StringComparison.Ordinal));
    }

    [Fact]
    public void FromStageNsp_RequiresNspCapability_AndIsAcceptedWithIt()
    {
        var unsupported = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.FromStage = "nsp";
        }), CliCapabilities.None);
        Assert.False(unsupported.IsValid);
        Assert.Contains(unsupported.Errors, error => error.Contains("'nsp'", StringComparison.Ordinal));

        var supported = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.Nsp;
            b.FromStage = "nsp";
            b.GameDir = string.Empty;
        }), FullNspCapabilities);
        Assert.True(supported.IsValid, string.Join("; ", supported.Errors));
        Assert.Equal("nsp", supported.Arguments[supported.Arguments.ToList().IndexOf("--from-stage") + 1]);
        Assert.DoesNotContain("--game-dir", supported.Arguments);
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
    public void InvalidFromStage_IsError()
    {
        var result = BuildArguments.Build(Request(b => b.FromStage = "bogus"), CliCapabilities.None);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("Invalid 'from stage'", StringComparison.Ordinal));
    }

    [Fact]
    public void FromStageBake_DoesNotRequireGameFolder()
    {
        var result = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.FromStage = "bake";
            b.GameDir = string.Empty;
        }), CliCapabilities.None);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.DoesNotContain("--game-dir", result.Arguments);
    }

    [Fact]
    public void ModAot_Full_IsAnErrorWithoutCliSupport_AndFlaggedWhenSupported()
    {
        var unsupported = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.ModAot = ModAotMode.Full;
        }), CliCapabilities.None);
        Assert.False(unsupported.IsValid);
        Assert.Contains(unsupported.Errors, error => error.Contains("Full mod AOT", StringComparison.Ordinal));
        Assert.DoesNotContain("--full-aot-inputs", unsupported.Arguments);

        var supported = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.ModAot = ModAotMode.Full;
        }), new CliCapabilities(SupportsFullModAot: true));
        Assert.True(supported.IsValid, string.Join("; ", supported.Errors));
        Assert.Contains("--full-aot-inputs", supported.Arguments);

        var minimal = BuildArguments.Build(Request(b => b.OutputKind = OutputKind.SdPackage), FullNspCapabilities);
        Assert.DoesNotContain("--full-aot-inputs", minimal.Arguments);
    }

    [Fact]
    public void ModAot_Full_WithoutMods_IsWarnedAndHasNoEffect()
    {
        var result = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.ModAot = ModAotMode.Full;
            b.ModsDir = string.Empty;
        }), CliCapabilities.None);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Contains(result.Warnings, warning => warning.Contains("no mods folder", StringComparison.Ordinal));
        Assert.DoesNotContain("--mods-dir", result.Arguments);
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
        Assert.Empty(result.Warnings);
        var args = result.Arguments.ToList();
        Assert.Contains("--nsp", args);
        Assert.Equal(@"C:\keys\prod.keys", args[args.IndexOf("--keys") + 1]);
        Assert.Equal("010053544457abcd", args[args.IndexOf("--title-id") + 1]);
        Assert.Equal("My Stardew Build", args[args.IndexOf("--title") + 1]);
        Assert.Equal("Tester", args[args.IndexOf("--author") + 1]);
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
            Author = "Author",
            Version = "0.9.0",
            IconPath = "scripts/nsp/icon-256.jpg",
            OutputKind = OutputKind.SdPackage,
            ModAot = ModAotMode.Full,
            AotMode = AotMode.Optimized,
            BakeMods = false,
            GenerateContentReaders = false,
            JsonSaves = true,
            Zip = true,
            Fresh = true,
            FromStage = "aot",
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
        Assert.Equal(ModAotMode.Full, request.ModAot);
        Assert.Equal(AotMode.Optimized, request.AotMode);
        Assert.False(request.BakeMods);
        Assert.False(request.GenerateContentReaders);
        Assert.True(request.JsonSaves);
        Assert.True(request.Zip);
        Assert.True(request.Fresh);
        Assert.Equal("aot", request.FromStage);
        Assert.Equal(DockerMode.Disable, request.Docker);
        Assert.Equal("img:1", request.DockerImage);
        Assert.Equal("C:\\inputs", request.InputsDir);
        Assert.Equal("romfs:/Content", request.ContentRoot);
        Assert.Equal("Title", request.TitleName);
        Assert.Equal("Author", request.Author);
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
        }), new CliCapabilities(SupportsAotMode: true));
        Assert.True(supported.IsValid, string.Join("; ", supported.Errors));
        var args = supported.Arguments.ToList();
        Assert.Equal("optimized", args[args.IndexOf("--aot-mode") + 1]);
        Assert.Empty(supported.Warnings);

        var fast = BuildArguments.Build(Request(b => b.OutputKind = OutputKind.SdPackage), new CliCapabilities(SupportsAotMode: true));
        Assert.True(fast.IsValid, string.Join("; ", fast.Errors));
        Assert.DoesNotContain("--aot-mode", fast.Arguments);
    }

    [Fact]
    public void AotMode_Optimized_AfterAotStage_IsWarnedButStillValid()
    {
        var optimized = new CliCapabilities(SupportsAotMode: true);
        var link = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.AotMode = AotMode.Optimized;
            b.FromStage = "link";
            b.GameDir = string.Empty;
        }), optimized);
        Assert.True(link.IsValid, string.Join("; ", link.Errors));
        Assert.Contains("--aot-mode", link.Arguments);
        Assert.Contains(link.Warnings, warning => warning.Contains("only changes the aot stage", StringComparison.Ordinal));

        var aot = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.AotMode = AotMode.Optimized;
            b.FromStage = "aot";
            b.GameDir = string.Empty;
        }), optimized);
        Assert.True(aot.IsValid, string.Join("; ", aot.Errors));
        Assert.Empty(aot.Warnings);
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
    public void AllControls_SupportedCli_MapsEveryOptionToCliArguments()
    {
        var caps = new CliCapabilities(
            SupportsNsp: true,
            SupportsKeys: true,
            SupportsTitleId: true,
            SupportsTitle: true,
            SupportsAuthor: true,
            SupportsIcon: true,
            SupportsContentRoot: true,
            SupportsFullModAot: true,
            SupportsJsonSaves: true,
            SupportsAotMode: true);
        var result = BuildArguments.Build(Request(b =>
        {
            b.GameDir = @"C:\game";
            b.ModsDir = @"C:\mods";
            b.KeysFile = @"C:\keys\prod.keys";
            b.OutputDir = @"C:\out";
            b.WorkDir = @"C:\work";
            b.TitleId = "0100AABBCCDD0000";
            b.TitleName = "My Farm";
            b.Author = "Tester";
            b.Version = "2.3.4";
            b.IconPath = @"C:\art\icon.jpg";
            b.OutputKind = OutputKind.Nsp;
            b.ModAot = ModAotMode.Full;
            b.AotMode = AotMode.Optimized;
            b.BakeMods = false;
            b.GenerateContentReaders = false;
            b.JsonSaves = true;
            b.Zip = true;
            b.Fresh = true;
            b.FromStage = "prepare";
            b.Docker = DockerMode.Force;
            b.DockerImage = "custom-image:1";
            b.InputsDir = @"C:\inputs";
            b.ContentRoot = "romfs:/Content";
        }), caps);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Single(result.Warnings);
        Assert.Contains("Bake mods", result.Warnings[0], StringComparison.Ordinal);
        var args = result.Arguments.ToList();
        Assert.Equal("build", args[0]);
        Assert.Equal(@"C:\game", ArgAfter(args, "--game-dir"));
        Assert.Equal(@"C:\mods", ArgAfter(args, "--mods-dir"));
        Assert.Equal(@"C:\work", ArgAfter(args, "--workdir"));
        Assert.Equal(@"C:\out", ArgAfter(args, "--out-dir"));
        Assert.Equal("2.3.4", ArgAfter(args, "--version"));
        Assert.Contains("--no-bake", args);
        Assert.Contains("--no-content-readers", args);
        Assert.Equal("optimized", ArgAfter(args, "--aot-mode"));
        Assert.Contains("--json-saves", args);
        Assert.Contains("--full-aot-inputs", args);
        Assert.Contains("--fresh", args);
        Assert.Equal("prepare", ArgAfter(args, "--from-stage"));
        Assert.Contains("--docker", args);
        Assert.DoesNotContain("--no-docker", args);
        Assert.Equal(@"C:\inputs", ArgAfter(args, "--inputs-dir"));
        Assert.Equal("custom-image:1", ArgAfter(args, "--docker-image"));
        Assert.Equal("romfs:/Content", ArgAfter(args, "--content-root"));
        Assert.Contains("--zip", args);
        Assert.Contains("--nsp", args);
        Assert.Equal("0100aabbccdd0000", ArgAfter(args, "--title-id"));
        Assert.Equal("My Farm", ArgAfter(args, "--title"));
        Assert.Equal("Tester", ArgAfter(args, "--author"));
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
            SupportsAuthor: true,
            SupportsIcon: true,
            SupportsContentRoot: true,
            SupportsJsonSaves: true,
            SupportsAotMode: true,
            SupportsFullModAot: true);
        var result = BuildArguments.Build(Request(b =>
        {
            b.OutputKind = OutputKind.SdPackage;
            b.TitleId = "not-a-valid-title-id";
            b.TitleName = "Ignored title";
            b.Author = "Ignored author";
            b.IconPath = @"C:\missing.jpg";
            b.KeysFile = string.Empty;
            b.AotMode = AotMode.Optimized;
            b.JsonSaves = true;
            b.Zip = true;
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
        Assert.DoesNotContain(BuildArguments.ProdKeysEnvironmentVariable, result.Environment.Keys);
        Assert.Contains("--no-docker", args);
        Assert.Equal("optimized", ArgAfter(args, "--aot-mode"));
        Assert.Contains("--json-saves", args);
        Assert.Contains("--zip", args);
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
