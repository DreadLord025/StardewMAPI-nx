using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class BuildOrchestrationTests
{
    private sealed class Harness : IDisposable
    {
        public required TemporaryDirectory Temp { get; init; }

        public required string Game { get; init; }

        public required string ModsRoot { get; init; }

        public required bool HasMods { get; init; }

        public required string Workdir { get; init; }

        public required string OutputDir { get; init; }

        public required string MonogameDll { get; init; }

        public required string SmapiDir { get; init; }

        public required string GamePatcherDll { get; init; }

        public required string PatcherDll { get; init; }

        public required string NativeStubsDll { get; init; }

        public required string BakingDll { get; init; }

        public required FakeStageScripts Scripts { get; init; }

        public void Dispose() => Temp.Dispose();
    }

    private static Harness CreateHarness(bool withMods, bool singleModRoot = false)
    {
        var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("Mods");
        if (withMods)
        {
            if (singleModRoot)
            {
                // A single mod folder selected directly: manifest.json at the root and no
                // subdirectories, so HasMods must recognise the root itself as a mod.
                temp.CreateFile("Mods/manifest.json", "{}");
            }
            else
            {
                TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.Clean", name: "Clean Mod");
            }
        }

        var workdir = Path.GetFullPath(temp.PathOf("work"));
        var outputDir = Path.GetFullPath(temp.PathOf("out"));
        temp.CreateDirectory("tools");
        var monogame = temp.CreateFile("tools/MonoGame.Framework.dll", "monogame-compat-stub");
        var smapiDir = temp.CreateDirectory("smapi");
        temp.CreateFile("smapi/StardewModdingAPI.dll", "smapi-nojit-stub");
        var gamePatcher = temp.CreateFile("tools/StardewMAPI.Nx.GamePatcher.Cli.dll", "stub");
        var patcher = temp.CreateFile("tools/StardewMAPI.Nx.Patcher.Cli.dll", "stub");
        var nativeStubs = temp.CreateFile("tools/stardewmapi-nx-native-stubs.dll", "stub");
        var baking = temp.CreateFile("tools/stardewmapi-nx-baking.dll", "stub");
        var scripts = new FakeStageScripts(temp);

        var linkDir = FakeStageScripts.ToBashPath(Path.Combine(workdir, "build", "link"));
        var linkBody = $"mkdir -p '{linkDir}'\nprintf '0123456789abcdefNRO0fake' > '{linkDir}/StardewMAPI-nx.nro'";
        var sdcardDir = FakeStageScripts.ToBashPath(Path.Combine(outputDir, "sdcard", "switch"));
        var packageBody = $"mkdir -p '{sdcardDir}'\nprintf '0123456789abcdefNRO0fake' > '{sdcardDir}/StardewMAPI-nx.nro'\nprintf '{{\"schema\":\"stardewmapi-nx.package/1\"}}\\n' > '{FakeStageScripts.ToBashPath(outputDir)}/package-manifest.json'";
        scripts.WriteAllStages(linkBody, packageBody, FakeStageScripts.NspBody());

        return new Harness
        {
            Temp = temp,
            Game = game,
            ModsRoot = modsRoot,
            HasMods = withMods,
            Workdir = workdir,
            OutputDir = outputDir,
            MonogameDll = monogame,
            SmapiDir = smapiDir,
            GamePatcherDll = gamePatcher,
            PatcherDll = patcher,
            NativeStubsDll = nativeStubs,
            BakingDll = baking,
            Scripts = scripts,
        };
    }

    [Fact]
    public async Task Build_WithSingleModFolderAtRoot_TreatsItAsModsAndRunsBake()
    {
        using var h = CreateHarness(withMods: true, singleModRoot: true);

        var result = await CliRunner.RunAsync(BuildArgs(h));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["prepare", "patch", "bake", "aot", "link", "package"], h.Scripts.RunOrder.ToArray());
        Assert.Equal(h.ModsRoot, ArgAfter(h.Scripts.Find("prepare")!.Arguments, "--mods-dir"));
        var manifestPath = Path.Combine(h.OutputDir, "build-manifest.json");
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        Assert.True(document.RootElement.GetProperty("ModsPresent").GetBoolean());
        Assert.True(document.RootElement.GetProperty("Bake").GetBoolean());
    }

    [Fact]
    public async Task Build_WithMods_RunsCanonicalStagesInOrderAndWritesManifest()
    {
        using var h = CreateHarness(withMods: true);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--version", "1.2.3-test"));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["prepare", "patch", "bake", "aot", "link", "package"], h.Scripts.RunOrder.ToArray());

        var prepare = h.Scripts.Find("prepare")!;
        Assert.Equal(h.Game, ArgAfter(prepare.Arguments, "--game-dir"));
        Assert.Equal(h.ModsRoot, ArgAfter(prepare.Arguments, "--mods-dir"));
        Assert.Equal(h.Workdir, ArgAfter(prepare.Arguments, "--workdir"));
        Assert.Equal("1.2.3-test", ArgAfter(prepare.Arguments, "--version"));
        Assert.DoesNotContain("--clean", prepare.Arguments);

        var patch = h.Scripts.Find("patch")!;
        Assert.Contains("--clean", patch.Arguments);
        Assert.Equal(h.GamePatcherDll, ArgAfter(patch.Arguments, "--gamepatcher-dll"));
        Assert.Equal(h.PatcherDll, ArgAfter(patch.Arguments, "--patcher-dll"));
        Assert.Equal(h.NativeStubsDll, ArgAfter(patch.Arguments, "--nativestubs-dll"));
        Assert.Equal(h.MonogameDll, ArgAfter(patch.Arguments, "--monogame-dll"));
        // Both Switch system hooks and the diagnostics are unconditional in CLI/GUI
        // builds (no GUI toggle): system OSK pass + fps-profile/save-timing log lines.
        Assert.Contains("--switch-osk", patch.Arguments);
        Assert.Contains("--fps-profile", patch.Arguments);
        Assert.Contains("--save-timing", patch.Arguments);
        Assert.DoesNotContain("--content-readers", patch.Arguments);

        var bake = h.Scripts.Find("bake")!;
        Assert.Contains("--clean", bake.Arguments);
        Assert.Equal(h.SmapiDir, ArgAfter(bake.Arguments, "--smapi-dir"));
        Assert.Equal(h.MonogameDll, ArgAfter(bake.Arguments, "--monogame-dll"));
        Assert.Contains("--minimal-aot-inputs", bake.Arguments);

        var aot = h.Scripts.Find("aot")!;
        Assert.Equal(Path.Combine(h.Workdir, "build", "patch", "game", "managed"), ArgAfter(aot.Arguments, "--game-dir"));
        Assert.Equal(Path.Combine(h.Workdir, "build", "bake", "aot-inputs"), ArgAfter(aot.Arguments, "--extra-assemblies-dir"));
        Assert.Equal(h.GamePatcherDll, ArgAfter(aot.Arguments, "--gamepatcher-dll"));
        Assert.Contains("--extra-library-trim", aot.Arguments);

        var link = h.Scripts.Find("link")!;
        Assert.Equal("/BakedMods.dll", link.DefaultAssembly);
        Assert.Equal("1.2.3-test", ArgAfter(link.Arguments, "--version"));

        var package = h.Scripts.Find("package")!;
        Assert.Equal(Path.Combine(h.Workdir, "build", "link", "StardewMAPI-nx.nro"), ArgAfter(package.Arguments, "--nro"));
        Assert.Equal(h.OutputDir, ArgAfter(package.Arguments, "--out-dir"));
        Assert.Equal(Path.Combine(h.Workdir, "build", "bake"), ArgAfter(package.Arguments, "--bake-dir"));
        Assert.Equal(Path.Combine(h.Workdir, "build", "prepare", "mods"), ArgAfter(package.Arguments, "--mods-dir"));
        Assert.DoesNotContain("--zip", package.Arguments);

        Assert.True(File.Exists(Path.Combine(h.OutputDir, "build-plan.json")));
        var manifestPath = Path.Combine(h.OutputDir, "build-manifest.json");
        Assert.True(File.Exists(manifestPath));
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var manifest = document.RootElement;
        Assert.Equal("stardewmapi-nx.build/1", manifest.GetProperty("Schema").GetString());
        Assert.True(manifest.GetProperty("Success").GetBoolean());
        Assert.False(manifest.GetProperty("DryRun").GetBoolean());
        Assert.Equal("1.2.3-test", manifest.GetProperty("Version").GetString());
        Assert.True(manifest.GetProperty("ModsPresent").GetBoolean());
        Assert.True(manifest.GetProperty("Bake").GetBoolean());
        Assert.Equal("skipped", manifest.GetProperty("ContentReaders").GetProperty("Mode").GetString());

        var stages = manifest.GetProperty("Stages").EnumerateArray().ToArray();
        Assert.Equal(["prepare", "patch", "bake", "aot", "link", "package"], stages.Select(static stage => stage.GetProperty("Name").GetString()!).ToArray());
        Assert.All(stages, static stage => Assert.Equal("completed", stage.GetProperty("Status").GetString()));
        Assert.All(stages, static stage => Assert.Equal(0, stage.GetProperty("ExitCode").GetInt32()));

        var artifacts = manifest.GetProperty("Artifacts").EnumerateArray().ToArray();
        var nroPath = Path.Combine(h.Workdir, "build", "link", "StardewMAPI-nx.nro");
        var nroArtifact = artifacts.Single(static artifact => artifact.GetProperty("Name").GetString() == "nro");
        Assert.Equal(Path.GetFullPath(nroPath), nroArtifact.GetProperty("Path").GetString());
        Assert.Equal(Sha256Hex(File.ReadAllBytes(nroPath)), nroArtifact.GetProperty("Sha256").GetString());
        Assert.Equal(new FileInfo(nroPath).Length, nroArtifact.GetProperty("Bytes").GetInt64());
        Assert.Contains(artifacts, static artifact => artifact.GetProperty("Name").GetString() == "package-manifest");
        Assert.Contains(artifacts, static artifact => artifact.GetProperty("Name").GetString() == "sdcard-nro");

        foreach (var stage in new[] { "prepare", "patch", "bake", "aot", "link", "package" })
        {
            Assert.True(File.Exists(Path.Combine(h.Workdir, "logs", $"{stage}.log")), $"Missing log for stage {stage}");
        }

        Assert.Contains("Build completed", result.StdOut);
    }

    [Fact]
    public async Task Build_AotModeOptimized_ForwardsLlvmAndDedupToAotStage_AndRecordsManifest()
    {
        using var h = CreateHarness(withMods: true);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--aot-mode", "optimized"));

        Assert.True(result.ExitCode == 0, result.Output);
        var aot = h.Scripts.Find("aot")!;
        Assert.Contains("--llvm", aot.Arguments);
        Assert.Contains("--aot-dedup", aot.Arguments);
        Assert.Equal(["--llvm", "--aot-dedup"], aot.Arguments.TakeLast(2).ToArray());
        using var document = ReadManifest(h);
        Assert.Equal("optimized", document.RootElement.GetProperty("AotMode").GetString());
    }

    [Fact]
    public async Task Build_AotModeFastOrDefault_DoesNotPassLlvmOrDedup()
    {
        using var h = CreateHarness(withMods: false);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--aot-mode", "FAST"));

        Assert.True(result.ExitCode == 0, result.Output);
        var aot = h.Scripts.Find("aot")!;
        Assert.DoesNotContain("--llvm", aot.Arguments);
        Assert.DoesNotContain("--aot-dedup", aot.Arguments);
        using var document = ReadManifest(h);
        Assert.Equal("fast", document.RootElement.GetProperty("AotMode").GetString());
    }

    [Fact]
    public async Task Build_InvalidAotMode_ReturnsExit2()
    {
        var invalid = await CliRunner.RunAsync("build", "--aot-mode", "turbo");

        Assert.Equal(2, invalid.ExitCode);
        Assert.Contains("Invalid --aot-mode", invalid.StdErr);
        Assert.Contains("fast, optimized", invalid.StdErr);

        var empty = await CliRunner.RunAsync("build", "--aot-mode", "");
        Assert.Equal(2, empty.ExitCode);
        Assert.Contains("requires a non-empty value", empty.StdErr);
    }

    [Fact]
    public async Task Build_Lz4Xnb_DefaultOff_DoesNotForwardFlagToAnyStage()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        h.Scripts.WriteStage("nsp", body: FakeStageScripts.NspBody());

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--no-content", "--keys", nsp.Keys, "--icon", nsp.Icon));

        Assert.True(result.ExitCode == 0, result.Output);
        foreach (var stage in new[] { "prepare", "patch", "aot", "link", "package", "nsp" })
        {
            Assert.Contains(h.Scripts.RunOrder, name => name == stage);
            Assert.DoesNotContain(h.Scripts.Find(stage)!.Arguments, argument => argument.Contains("lz4", StringComparison.OrdinalIgnoreCase));
        }

        using var document = ReadManifest(h);
        Assert.False(document.RootElement.GetProperty("Lz4Xnb").GetBoolean());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("Lz4XnbCategories").ValueKind);
    }

    [Fact]
    public async Task Build_Lz4Xnb_ForwardsToPackageAndNspStages_AndRecordsManifest()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        h.Scripts.WriteStage("nsp", body: FakeStageScripts.NspBody());

        var result = await CliRunner.RunAsync(BuildArgs(
            h,
            "--nsp",
            "--no-content",
            "--lz4-xnb",
            "--lz4-xnb-categories",
            "Data,Maps",
            "--keys",
            nsp.Keys,
            "--icon",
            nsp.Icon));

        Assert.True(result.ExitCode == 0, result.Output);
        var package = h.Scripts.Find("package")!;
        Assert.Contains("--lz4-xnb", package.Arguments);
        Assert.Equal("Data,Maps", ArgAfter(package.Arguments, "--lz4-xnb-categories"));
        var nspStage = h.Scripts.Find("nsp")!;
        Assert.Contains("--lz4-xnb", nspStage.Arguments);
        Assert.Equal("Data,Maps", ArgAfter(nspStage.Arguments, "--lz4-xnb-categories"));
        foreach (var stage in new[] { "prepare", "patch", "aot", "link" })
        {
            Assert.DoesNotContain(h.Scripts.Find(stage)!.Arguments, argument => argument.Contains("lz4", StringComparison.OrdinalIgnoreCase));
        }

        using var document = ReadManifest(h);
        Assert.True(document.RootElement.GetProperty("Lz4Xnb").GetBoolean());
        Assert.Equal("Data,Maps", document.RootElement.GetProperty("Lz4XnbCategories").GetString());
    }

    [Fact]
    public async Task Build_Lz4XnbWithoutCategories_ForwardsBareFlagOnly()
    {
        using var h = CreateHarness(withMods: false);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--lz4-xnb"));

        Assert.True(result.ExitCode == 0, result.Output);
        var package = h.Scripts.Find("package")!;
        Assert.Contains("--lz4-xnb", package.Arguments);
        Assert.DoesNotContain("--lz4-xnb-categories", package.Arguments);
        using var document = ReadManifest(h);
        Assert.True(document.RootElement.GetProperty("Lz4Xnb").GetBoolean());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("Lz4XnbCategories").ValueKind);
    }

    [Fact]
    public async Task Build_DryRun_AndPlan_Lz4Xnb_ExposedInJsonAndPackageStageArgs()
    {
        using var h = CreateHarness(withMods: false);

        var json = await CliRunner.RunAsync(BuildArgs(h, "--dry-run", "--lz4-xnb", "--lz4-xnb-categories", "Data", "--json", "-"));
        Assert.True(json.ExitCode == 0, json.Output);
        using (var document = json.ParseJson())
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("Manifest").GetProperty("Lz4Xnb").GetBoolean());
            Assert.Equal("Data", root.GetProperty("Manifest").GetProperty("Lz4XnbCategories").GetString());
            Assert.True(root.GetProperty("Plan").GetProperty("Lz4Xnb").GetBoolean());
            Assert.Equal("Data", root.GetProperty("Plan").GetProperty("Lz4XnbCategories").GetString());
            var package = root.GetProperty("Plan").GetProperty("Stages").EnumerateArray()
                .Single(static stage => stage.GetProperty("Name").GetString() == "package");
            var arguments = package.GetProperty("Arguments").EnumerateArray().Select(static element => element.GetString()!).ToArray();
            Assert.Contains("--lz4-xnb", arguments);
            Assert.Equal("Data", ArgAfter(arguments, "--lz4-xnb-categories"));
        }

        var defaultPlan = await CliRunner.RunAsync("plan", "--json", "-");
        Assert.Equal(0, defaultPlan.ExitCode);
        using (var document = defaultPlan.ParseJson())
        {
            Assert.False(document.RootElement.GetProperty("Lz4Xnb").GetBoolean());
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("Lz4XnbCategories").ValueKind);
            var package = document.RootElement.GetProperty("Stages").EnumerateArray()
                .Single(static stage => stage.GetProperty("Name").GetString() == "package");
            var arguments = package.GetProperty("Arguments").EnumerateArray().Select(static element => element.GetString()!).ToArray();
            Assert.DoesNotContain("--lz4-xnb", arguments);
        }

        var plan = await CliRunner.RunAsync("plan", "--lz4-xnb", "--json", "-");
        Assert.Equal(0, plan.ExitCode);
        using (var document = plan.ParseJson())
        {
            Assert.True(document.RootElement.GetProperty("Lz4Xnb").GetBoolean());
            var package = document.RootElement.GetProperty("Stages").EnumerateArray()
                .Single(static stage => stage.GetProperty("Name").GetString() == "package");
            var arguments = package.GetProperty("Arguments").EnumerateArray().Select(static element => element.GetString()!).ToArray();
            Assert.Contains("--lz4-xnb", arguments);
        }
    }

    [Fact]
    public async Task Build_Lz4XnbCategoriesWithoutFlag_ReturnsExit2()
    {
        var result = await CliRunner.RunAsync("build", "--lz4-xnb-categories", "Data");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("--lz4-xnb-categories", result.StdErr);
        Assert.Contains("--lz4-xnb", result.StdErr);
    }

    [Fact]
    public async Task Build_PerfLoggingFlags_ControlFpsProfileAndSaveTiming()
    {
        using var h = CreateHarness(withMods: false);

        var off = await CliRunner.RunAsync(BuildArgs(h, "--no-perf-logging"));
        Assert.Equal(0, off.ExitCode);
        var offPatch = h.Scripts.Find("patch")!;
        Assert.DoesNotContain("--fps-profile", offPatch.Arguments);
        Assert.DoesNotContain("--save-timing", offPatch.Arguments);

        using var h2 = CreateHarness(withMods: false);
        var on = await CliRunner.RunAsync(BuildArgs(h2, "--perf-logging"));
        Assert.Equal(0, on.ExitCode);
        var onPatch = h2.Scripts.Find("patch")!;
        Assert.Contains("--fps-profile", onPatch.Arguments);
        Assert.Contains("--save-timing", onPatch.Arguments);

        var conflict = await CliRunner.RunAsync("build", "--perf-logging", "--no-perf-logging");
        Assert.Equal(2, conflict.ExitCode);
        Assert.Contains("--perf-logging", conflict.StdErr);
        Assert.Contains("--no-perf-logging", conflict.StdErr);
    }

    [Fact]
    public async Task Build_DryRun_WithOptimizedAot_PlansLlvmAndDedupInAotCommand()
    {
        using var h = CreateHarness(withMods: false);

        var json = await CliRunner.RunAsync(BuildArgs(h, "--dry-run", "--aot-mode", "optimized", "--json", "-"));
        Assert.True(json.ExitCode == 0, json.Output);
        using var document = json.ParseJson();
        var root = document.RootElement;
        var aot = root.GetProperty("Manifest").GetProperty("Stages").EnumerateArray()
            .Single(static stage => stage.GetProperty("Name").GetString() == "aot");
        var command = aot.GetProperty("Command").EnumerateArray().Select(static element => element.GetString()!).ToArray();
        Assert.Contains("--llvm", command);
        Assert.Contains("--aot-dedup", command);
        Assert.Equal("optimized", root.GetProperty("Manifest").GetProperty("AotMode").GetString());
        Assert.Equal("optimized", root.GetProperty("Plan").GetProperty("AotMode").GetString());

        var plan = await CliRunner.RunAsync("plan", "--aot-mode", "optimized", "--json", "-");
        Assert.Equal(0, plan.ExitCode);
        using var planDocument = plan.ParseJson();
        Assert.Equal("optimized", planDocument.RootElement.GetProperty("AotMode").GetString());

        var human = await CliRunner.RunAsync("build", "--aot-mode", "optimized", "--no-docker", "--dry-run");
        Assert.Contains("optimized (LLVM AOT + generic-instance dedup)", human.StdOut);
        Assert.DoesNotContain("AOT_MODE_IGNORED", human.StdOut);
    }

    [Fact]
    public async Task Build_UserContent_ForwardsOverlayToPackageStage()
    {
        using var h = CreateHarness(withMods: false);
        string userContent = h.Temp.CreateDirectory("glyph-overlay");
        h.Temp.CreateFile("glyph-overlay/LooseSprites/ControllerMaps.xnb", "generated-overlay");

        var result = await CliRunner.RunAsync(BuildArgs(h, "--user-content", userContent));

        Assert.True(result.ExitCode == 0, result.Output);
        var package = h.Scripts.Find("package")!;
        Assert.Equal(Path.GetFullPath(userContent), ArgAfter(package.Arguments, "--user-content"));
        Assert.Equal(["prepare", "patch", "aot", "link", "package"], h.Scripts.RunOrder.ToArray());
    }

    [Fact]
    public async Task Build_WithoutMods_SkipsBakeAndExtraAssemblies()
    {
        using var h = CreateHarness(withMods: false);

        var result = await CliRunner.RunAsync(BuildArgs(h));

        Assert.True(result.ExitCode == 0, $"Exit {result.ExitCode}: {result.Output}");
        Assert.Equal(["prepare", "patch", "aot", "link", "package"], h.Scripts.RunOrder.ToArray());
        Assert.DoesNotContain("--extra-assemblies-dir", h.Scripts.Find("aot")!.Arguments);
        Assert.DoesNotContain("--extra-library-trim", h.Scripts.Find("aot")!.Arguments);
        Assert.Equal(h.GamePatcherDll, ArgAfter(h.Scripts.Find("aot")!.Arguments, "--gamepatcher-dll"));
        Assert.Equal("<unset>", h.Scripts.Find("link")!.DefaultAssembly);
        var package = h.Scripts.Find("package")!.Arguments;
        Assert.DoesNotContain("--bake-dir", package);
        Assert.DoesNotContain("--mods-dir", package);
        Assert.DoesNotContain("--zip", package);

        using var document = ReadManifest(h);
        var manifest = document.RootElement;
        Assert.Equal("1.00", manifest.GetProperty("Version").GetString());
        Assert.False(manifest.GetProperty("ModsPresent").GetBoolean());
        Assert.False(manifest.GetProperty("Bake").GetBoolean());
        var bakeStage = manifest.GetProperty("Stages").EnumerateArray()
            .Single(static stage => stage.GetProperty("Name").GetString() == "bake");
        Assert.Equal("skipped", bakeStage.GetProperty("Status").GetString());
        Assert.Equal("no mods supplied", bakeStage.GetProperty("SkipReason").GetString());
    }

    [Fact]
    public async Task Build_AutoGeneratesContentReaders_AndForwardsToPatch()
    {
        using var h = CreateHarness(withMods: false);
        var crLog = Path.Combine(h.Temp.Path, "content-readers.log");
        var crScript = h.Temp.CreateFile(
            "tools/content-readers-stub.sh",
            $$"""
            #!/usr/bin/env bash
            set -euo pipefail
            { printf 'cr.args='; for arg in "$@"; do printf '<%s>' "$arg"; done; printf '\n'; } >> '{{FakeStageScripts.ToBashPath(crLog)}}'
            args=("$@")
            out=""
            for ((i=0; i<${#args[@]}; i++)); do
              if [[ "${args[$i]}" == "--output" ]]; then out="${args[$((i+1))]}"; fi
            done
            mkdir -p "$out"
            printf 'fake-content-readers' > "$out/ContentReaders.dll"
            """.Replace("\r\n", "\n") + "\n");

        var result = await CliRunner.RunAsync(BuildArgsWithContentReaders(h, "--content-readers-cli", crScript));

        Assert.Equal(0, result.ExitCode);
        var crArgs = ParseAngleArguments(File.ReadAllLines(crLog).Single());
        var contentReadersDir = Path.Combine(h.Workdir, "build", "content-readers");
        Assert.Equal(
            ["generate", "--game-dir", h.Game, "--monogame-dll", h.MonogameDll, "--output", contentReadersDir, "--compile"],
            crArgs.ToArray());

        var generatedDll = Path.Combine(contentReadersDir, "ContentReaders.dll");
        Assert.True(File.Exists(generatedDll));
        var patch = h.Scripts.Find("patch")!;
        Assert.Equal(generatedDll, ArgAfter(patch.Arguments, "--content-readers"));

        using var document = ReadManifest(h);
        var contentReaders = document.RootElement.GetProperty("ContentReaders");
        Assert.Equal("generated", contentReaders.GetProperty("Mode").GetString());
        Assert.Equal(generatedDll, contentReaders.GetProperty("Path").GetString());
        Assert.Equal(Sha256Hex(File.ReadAllBytes(generatedDll)), contentReaders.GetProperty("Sha256").GetString());
        Assert.Equal(new FileInfo(generatedDll).Length, contentReaders.GetProperty("Bytes").GetInt64());
        Assert.True(File.Exists(Path.Combine(h.Workdir, "logs", "content-readers.log")));
    }

    [Fact]
    public async Task Build_ExplicitContentReaders_IsForwardedWithoutGeneration()
    {
        using var h = CreateHarness(withMods: false);
        var dll = h.Temp.CreateFile("tools/ContentReaders.dll", "explicit-content-readers");

        var result = await CliRunner.RunAsync(BuildArgsWithContentReaders(h, "--content-readers", dll));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(dll, ArgAfter(h.Scripts.Find("patch")!.Arguments, "--content-readers"));
        Assert.False(File.Exists(Path.Combine(h.Workdir, "logs", "content-readers.log")));
        using var document = ReadManifest(h);
        var contentReaders = document.RootElement.GetProperty("ContentReaders");
        Assert.Equal("explicit", contentReaders.GetProperty("Mode").GetString());
        Assert.Equal(dll, contentReaders.GetProperty("Path").GetString());
        Assert.Equal(Sha256Hex(File.ReadAllBytes(dll)), contentReaders.GetProperty("Sha256").GetString());
    }

    [Fact]
    public async Task Build_NoContentReaders_SkipsGenerationAndPatchArgument()
    {
        using var h = CreateHarness(withMods: false);

        var result = await CliRunner.RunAsync(BuildArgs(h));

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("--content-readers", h.Scripts.Find("patch")!.Arguments);
        Assert.False(File.Exists(Path.Combine(h.Workdir, "logs", "content-readers.log")));
        using var document = ReadManifest(h);
        var contentReaders = document.RootElement.GetProperty("ContentReaders");
        Assert.Equal("skipped", contentReaders.GetProperty("Mode").GetString());
        Assert.Equal("disabled by --no-content-readers", contentReaders.GetProperty("SkipReason").GetString());
    }

    [Fact]
    public async Task Build_JsonSaves_AutoGeneratesSaveSerialization_AndForwardsToPatch()
    {
        using var h = CreateHarness(withMods: false);
        var genLog = Path.Combine(h.Temp.Path, "save-json.log");
        var stub = WriteSaveJsonStub(h, genLog);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--json-saves", "--save-json-cli", stub));

        Assert.Equal(0, result.ExitCode);
        var genArgs = ParseAngleArguments(File.ReadAllLines(genLog).Single());
        var saveDir = Path.Combine(h.Workdir, "build", "save-serialization");
        Assert.Equal(
            [
                "generate",
                "--game",
                Path.Combine(h.Game, "Stardew Valley.dll"),
                "--ref-dir",
                h.Game,
                "--out",
                saveDir,
                "--tfm",
                "net9.0",
            ],
            genArgs.ToArray());

        var generatedDll = Path.Combine(saveDir, "SaveSerialization.dll");
        Assert.True(File.Exists(generatedDll));
        var patch = h.Scripts.Find("patch")!;
        Assert.Contains("--json-saves", patch.Arguments);
        Assert.Equal(generatedDll, ArgAfter(patch.Arguments, "--save-serialization"));

        using var document = ReadManifest(h);
        var saveSerialization = document.RootElement.GetProperty("SaveSerialization");
        Assert.Equal("generated", saveSerialization.GetProperty("Mode").GetString());
        Assert.Equal(generatedDll, saveSerialization.GetProperty("Path").GetString());
        Assert.Equal(Path.Combine(h.Game, "Stardew Valley.dll"), saveSerialization.GetProperty("GameAssembly").GetString());
        Assert.Equal(Sha256Hex(File.ReadAllBytes(generatedDll)), saveSerialization.GetProperty("Sha256").GetString());
        Assert.Equal(new FileInfo(generatedDll).Length, saveSerialization.GetProperty("Bytes").GetInt64());
        Assert.True(File.Exists(Path.Combine(h.Workdir, "logs", "save-serialization.log")));
    }

    [Fact]
    public async Task Build_JsonSaves_WithMods_PassesModsDirToGenerator()
    {
        using var h = CreateHarness(withMods: true);
        var genLog = Path.Combine(h.Temp.Path, "save-json-mod.log");
        var stub = WriteSaveJsonStub(h, genLog);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--json-saves", "--save-json-cli", stub));

        Assert.Equal(0, result.ExitCode);
        var genArgs = ParseAngleArguments(File.ReadAllLines(genLog).Single());
        var modsIndex = genArgs.ToList().IndexOf("--mods-dir");
        Assert.True(modsIndex >= 0);
        var preparedMods = Path.Combine(h.Workdir, "build", "prepare", "mods");
        Assert.Equal(preparedMods, genArgs[modsIndex + 1]);
        using var document = ReadManifest(h);
        var saveSerialization = document.RootElement.GetProperty("SaveSerialization");
        Assert.Equal("generated", saveSerialization.GetProperty("Mode").GetString());
        Assert.Equal([preparedMods], saveSerialization.GetProperty("ModsDirs").EnumerateArray().Select(static e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task Build_JsonSaves_WithStalePreparedMods_GeneratesAfterPrepareFromFreshPreparedMods()
    {
        using var h = CreateHarness(withMods: true);
        // Simulate an earlier build in the same workdir whose prepared mods contain a different mod set.
        h.Temp.CreateFile("work/build/prepare/mods/StaleMod/manifest.json", "{}");
        var genLog = Path.Combine(h.Temp.Path, "save-json-fresh.log");
        var fakeLog = FakeStageScripts.ToBashPath(h.Scripts.LogPath);
        var stub = h.Temp.CreateFile(
            "tools/save-json-order-stub.sh",
            ("#!/usr/bin/env bash\n"
             + "set -euo pipefail\n"
             + "grep -q '^stage=prepare$' '" + fakeLog + "' || { echo 'prepare did not run first' >&2; exit 7; }\n"
             + "{ printf 'sj.args='; for arg in \"$@\"; do printf '<%s>' \"$arg\"; done; printf '\\n'; } >> '" + FakeStageScripts.ToBashPath(genLog) + "'\n"
             + "args=(\"$@\")\n"
             + "out=\"\"\n"
             + "for ((i=0; i<${#args[@]}; i++)); do\n"
             + "  if [[ \"${args[$i]}\" == \"--out\" ]]; then out=\"${args[$((i+1))]}\"; fi\n"
             + "done\n"
             + "mkdir -p \"$out\"\n"
             + "printf 'fake-save-serialization' > \"$out/SaveSerialization.dll\"\n"));

        var result = await CliRunner.RunAsync(BuildArgs(h, "--json-saves", "--save-json-cli", stub));

        Assert.Equal(0, result.ExitCode);
        var genArgs = ParseAngleArguments(File.ReadAllLines(genLog).Single());
        var modsIndex = genArgs.ToList().IndexOf("--mods-dir");
        Assert.True(modsIndex >= 0);
        var preparedMods = Path.Combine(h.Workdir, "build", "prepare", "mods");
        Assert.Equal(preparedMods, genArgs[modsIndex + 1]);
        Assert.DoesNotContain(h.ModsRoot, genArgs);
        using var document = ReadManifest(h);
        var saveSerialization = document.RootElement.GetProperty("SaveSerialization");
        Assert.Equal("generated", saveSerialization.GetProperty("Mode").GetString());
        Assert.Equal([preparedMods], saveSerialization.GetProperty("ModsDirs").EnumerateArray().Select(static e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task Build_ExplicitSaveSerialization_IsForwardedWithoutGeneration()
    {
        using var h = CreateHarness(withMods: false);
        var dll = h.Temp.CreateFile("tools/SaveSerialization.dll", "explicit-save-serialization");

        var result = await CliRunner.RunAsync(BuildArgs(h, "--save-serialization", dll));

        Assert.Equal(0, result.ExitCode);
        var patch = h.Scripts.Find("patch")!;
        Assert.Contains("--json-saves", patch.Arguments);
        Assert.Equal(dll, ArgAfter(patch.Arguments, "--save-serialization"));
        Assert.False(File.Exists(Path.Combine(h.Workdir, "logs", "save-serialization.log")));
        using var document = ReadManifest(h);
        var saveSerialization = document.RootElement.GetProperty("SaveSerialization");
        Assert.Equal("explicit", saveSerialization.GetProperty("Mode").GetString());
        Assert.Equal(dll, saveSerialization.GetProperty("Path").GetString());
        Assert.Equal(Sha256Hex(File.ReadAllBytes(dll)), saveSerialization.GetProperty("Sha256").GetString());
    }

    [Fact]
    public async Task Build_JsonSaves_GenerationFailure_StopsAfterPrepareBeforePatch()
    {
        using var h = CreateHarness(withMods: false);
        var stub = h.Temp.CreateFile(
            "tools/save-json-fail.sh",
            "#!/usr/bin/env bash\necho 'generator boom' >&2\nexit 4\n");

        var result = await CliRunner.RunAsync(BuildArgs(h, "--json-saves", "--save-json-cli", stub));

        Assert.Equal(4, result.ExitCode);
        Assert.Equal(["prepare"], h.Scripts.RunOrder);
        using var document = ReadManifest(h);
        Assert.False(document.RootElement.GetProperty("Success").GetBoolean());
        var saveSerialization = document.RootElement.GetProperty("SaveSerialization");
        Assert.Equal("generated", saveSerialization.GetProperty("Mode").GetString());
        Assert.Contains("failed with exit code 4", saveSerialization.GetProperty("Error").GetString(), StringComparison.Ordinal);
        var stages = document.RootElement.GetProperty("Stages").EnumerateArray()
            .ToDictionary(static stage => stage.GetProperty("Name").GetString()!, StringComparer.Ordinal);
        Assert.Equal("completed", stages["prepare"].GetProperty("Status").GetString());
        Assert.All(stages.Where(static pair => pair.Key != "prepare"), static pair => Assert.Equal("skipped", pair.Value.GetProperty("Status").GetString()));
    }

    [Fact]
    public async Task Build_DryRun_WithJsonSaves_PlansGenerationAndPatchArguments()
    {
        using var h = CreateHarness(withMods: false);
        var stub = WriteSaveJsonStub(h, Path.Combine(h.Temp.Path, "dry.log"));

        var human = await CliRunner.RunAsync(BuildArgs(h, "--dry-run", "--json-saves", "--save-json-cli", stub));
        Assert.Equal(0, human.ExitCode);
        Assert.False(Directory.Exists(h.Workdir));
        Assert.Contains("save-serialization", human.StdOut);
        Assert.Contains("(generated)", human.StdOut);
        Assert.Contains("--json-saves", human.StdOut);

        var json = await CliRunner.RunAsync(BuildArgs(h, "--dry-run", "--json-saves", "--save-json-cli", stub, "--json", "-"));
        Assert.Equal(0, json.ExitCode);
        using var document = json.ParseJson();
        var manifest = document.RootElement.GetProperty("Manifest");
        var saveSerialization = manifest.GetProperty("SaveSerialization");
        Assert.Equal("generated", saveSerialization.GetProperty("Mode").GetString());
        var command = saveSerialization.GetProperty("Command").EnumerateArray().Select(static e => e.GetString()).ToArray();
        Assert.Contains("generate", command);
        Assert.Contains("--out", command);
        Assert.Contains("--game", command);
        var patch = manifest.GetProperty("Stages").EnumerateArray().Single(static stage => stage.GetProperty("Name").GetString() == "patch");
        var patchCommand = patch.GetProperty("Command").EnumerateArray().Select(static e => e.GetString()).ToArray();
        Assert.Contains("--json-saves", patchCommand);
        Assert.Contains("--save-serialization", patchCommand);
    }

    [Fact]
    public async Task Build_WithoutJsonSaves_SkipsSaveSerializationAndPassesNoFlag()
    {
        using var h = CreateHarness(withMods: false);

        var result = await CliRunner.RunAsync(BuildArgs(h));

        Assert.Equal(0, result.ExitCode);
        var patch = h.Scripts.Find("patch")!;
        Assert.DoesNotContain("--json-saves", patch.Arguments);
        Assert.DoesNotContain("--save-serialization", patch.Arguments);
        using var document = ReadManifest(h);
        var saveSerialization = document.RootElement.GetProperty("SaveSerialization");
        Assert.Equal("skipped", saveSerialization.GetProperty("Mode").GetString());
    }

    private static string WriteSaveJsonStub(Harness h, string logPath)
    {
        var script = h.Temp.CreateFile(
            "tools/save-json-stub.sh",
            ("#!/usr/bin/env bash\n"
             + "set -euo pipefail\n"
             + "{ printf 'sj.args='; for arg in \"$@\"; do printf '<%s>' \"$arg\"; done; printf '\\n'; } >> '" + FakeStageScripts.ToBashPath(logPath) + "'\n"
             + "args=(\"$@\")\n"
             + "out=\"\"\n"
             + "for ((i=0; i<${#args[@]}; i++)); do\n"
             + "  if [[ \"${args[$i]}\" == \"--out\" ]]; then out=\"${args[$((i+1))]}\"; fi\n"
             + "done\n"
             + "mkdir -p \"$out\"\n"
             + "printf 'fake-save-serialization' > \"$out/SaveSerialization.dll\"\n"));
        return script;
    }

    [Fact]
    public async Task Build_DryRun_PrintsPlannedStageCommandsAndWritesNothing()
    {
        using var h = CreateHarness(withMods: true);

        var human = await CliRunner.RunAsync(BuildArgs(h, "--dry-run"));
        Assert.Equal(0, human.ExitCode);
        Assert.False(Directory.Exists(h.OutputDir));
        Assert.False(Directory.Exists(h.Workdir));
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("Dry run", human.StdOut);
        Assert.Contains("No files were written", human.StdOut);
        Assert.Contains("prepare", human.StdOut);

        var json = await CliRunner.RunAsync(BuildArgs(h, "--dry-run", "--json", "-"));
        Assert.Equal(0, json.ExitCode);
        Assert.False(Directory.Exists(h.OutputDir));
        Assert.False(Directory.Exists(h.Workdir));
        Assert.Empty(h.Scripts.ReadLog());
        using var document = json.ParseJson();
        var manifest = document.RootElement.GetProperty("Manifest");
        Assert.True(manifest.GetProperty("DryRun").GetBoolean());
        Assert.True(manifest.GetProperty("Success").GetBoolean());
        var stages = manifest.GetProperty("Stages").EnumerateArray().ToArray();
        Assert.Equal(6, stages.Length);
        Assert.All(stages, static stage => Assert.Equal("planned", stage.GetProperty("Status").GetString()));

        var patch = stages.Single(static stage => stage.GetProperty("Name").GetString() == "patch");
        var command = patch.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()).ToArray();
        Assert.StartsWith("bash", Path.GetFileName(command[0]!), StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("stage_patch.sh", command[1]);
        Assert.False(patch.GetProperty("Docker").GetBoolean());
        Assert.Contains("--clean", patch.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()));
        var aotStage = stages.Single(static stage => stage.GetProperty("Name").GetString() == "aot");
        var aotCommand = aotStage.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
        Assert.Contains("--extra-assemblies-dir", aotCommand);
        Assert.Contains(Path.Combine(h.Workdir, "build", "bake", "aot-inputs"), aotCommand);
        Assert.Contains("--extra-library-trim", aotCommand);
        Assert.Contains("--gamepatcher-dll", aotCommand);
        var bakeStage = stages.Single(static stage => stage.GetProperty("Name").GetString() == "bake");
        Assert.Contains("--minimal-aot-inputs", bakeStage.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()));
        Assert.Empty(manifest.GetProperty("Artifacts").EnumerateArray().ToArray());
    }

    [Fact]
    public async Task Build_PropagatesStageFailureAndStops()
    {
        using var h = CreateHarness(withMods: false);
        h.Scripts.WriteStage("aot", exitCode: 7, body: "printf 'aot failure line\\n' >&2");

        var result = await CliRunner.RunAsync(BuildArgs(h));

        Assert.Equal(7, result.ExitCode);
        Assert.Equal(["prepare", "patch", "aot"], h.Scripts.RunOrder.ToArray());
        Assert.Contains("aot failure line", result.Output);

        var aotLog = Path.Combine(h.Workdir, "logs", "aot.log");
        Assert.True(File.Exists(aotLog));
        Assert.Contains("aot failure line", File.ReadAllText(aotLog));

        using var document = ReadManifest(h);
        var manifest = document.RootElement;
        Assert.False(manifest.GetProperty("Success").GetBoolean());
        var stages = manifest.GetProperty("Stages").EnumerateArray().ToArray();
        var aot = stages.Single(static stage => stage.GetProperty("Name").GetString() == "aot");
        Assert.Equal("failed", aot.GetProperty("Status").GetString());
        Assert.Equal(7, aot.GetProperty("ExitCode").GetInt32());
        Assert.Contains("aot failure line", aot.GetProperty("Tail").EnumerateArray().Select(static line => line.GetString()));
        var link = stages.Single(static stage => stage.GetProperty("Name").GetString() == "link");
        Assert.Equal("skipped", link.GetProperty("Status").GetString());
        Assert.Contains("not run", link.GetProperty("SkipReason").GetString());
        Assert.False(File.Exists(Path.Combine(h.Workdir, "logs", "link.log")));
    }

    [Fact]
    public async Task Build_MissingTool_FailsWithExit3AndWritesManifest()
    {
        using var h = CreateHarness(withMods: false);
        File.Delete(h.PatcherDll);

        var result = await CliRunner.RunAsync(BuildArgs(h));

        Assert.Equal(3, result.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("StardewMAPI.Nx.Patcher.Cli.dll not found", result.StdErr);
        using var document = ReadManifest(h);
        var manifest = document.RootElement;
        Assert.False(manifest.GetProperty("Success").GetBoolean());
        var errors = manifest.GetProperty("Errors").EnumerateArray().Select(static error => error.GetString()!).ToArray();
        Assert.Contains(errors, static error => error.Contains("PATCHER_CLI_NOT_FOUND", StringComparison.Ordinal));
        Assert.All(
            manifest.GetProperty("Stages").EnumerateArray(),
            static stage => Assert.Equal("skipped", stage.GetProperty("Status").GetString()));
    }

    [Fact]
    public async Task Build_MissingStageScript_FailsWithExit3()
    {
        using var h = CreateHarness(withMods: false);
        File.Delete(Path.Combine(h.Scripts.Directory, "stage_package.sh"));

        var result = await CliRunner.RunAsync(BuildArgs(h));

        Assert.Equal(3, result.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("Canonical stage script not found", result.StdErr);
        using var document = ReadManifest(h);
        var errors = document.RootElement.GetProperty("Errors").EnumerateArray().Select(static error => error.GetString()!).ToArray();
        Assert.Contains(errors, static error => error.Contains("STAGE_SCRIPT_NOT_FOUND", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_WithoutGameDir_FailsWithGameDirRequired()
    {
        using var h = CreateHarness(withMods: false);

        var result = await CliRunner.RunAsync(
            "build",
            "--workdir",
            h.Workdir,
            "--output",
            h.OutputDir,
            "--scripts-dir",
            h.Scripts.Directory,
            "--no-docker",
            "--no-content-readers");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("--game-dir", result.StdErr);
        using var document = ReadManifest(h);
        var errors = document.RootElement.GetProperty("Errors").EnumerateArray().Select(static error => error.GetString()!).ToArray();
        Assert.Contains(errors, static error => error.Contains("GAME_DIR_REQUIRED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_SkipsPrepareWhenAlreadyPresent_AndFreshRerunsWithClean()
    {
        using var h = CreateHarness(withMods: false);
        var prepareDir = Path.Combine(h.Workdir, "build", "prepare");
        Directory.CreateDirectory(prepareDir);
        File.WriteAllText(Path.Combine(prepareDir, "prepare.json"), "{\"version\":\"old\"}");

        var first = await CliRunner.RunAsync(BuildArgs(h));
        Assert.Equal(0, first.ExitCode);
        Assert.Equal(["patch", "aot", "link", "package"], h.Scripts.RunOrder.ToArray());
        using (var document = ReadManifest(h))
        {
            var prepare = document.RootElement.GetProperty("Stages").EnumerateArray()
                .Single(static stage => stage.GetProperty("Name").GetString() == "prepare");
            Assert.Equal("skipped", prepare.GetProperty("Status").GetString());
            Assert.Contains("already present", prepare.GetProperty("SkipReason").GetString());
        }

        h.Scripts.ResetLog();
        var second = await CliRunner.RunAsync(BuildArgs(h, "--fresh"));
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(["prepare", "patch", "aot", "link", "package"], h.Scripts.RunOrder.ToArray());
        Assert.Contains("--clean", h.Scripts.Find("prepare")!.Arguments);
        using (var document = ReadManifest(h))
        {
            var prepare = document.RootElement.GetProperty("Stages").EnumerateArray()
                .Single(static stage => stage.GetProperty("Name").GetString() == "prepare");
            Assert.Equal("completed", prepare.GetProperty("Status").GetString());
        }
    }

    [Fact]
    public async Task Build_FullAotInputs_OmitsMinimalFlagAndRejectsConflictingAotInputOptions()
    {
        using var h = CreateHarness(withMods: true);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--full-aot-inputs"));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(["prepare", "patch", "bake", "aot", "link", "package"], h.Scripts.RunOrder.ToArray());
        var bake = h.Scripts.Find("bake")!;
        Assert.DoesNotContain("--minimal-aot-inputs", bake.Arguments);
        var aot = h.Scripts.Find("aot")!;
        Assert.Equal(Path.Combine(h.Workdir, "build", "bake", "aot-inputs"), ArgAfter(aot.Arguments, "--extra-assemblies-dir"));
        Assert.Contains("--extra-library-trim", aot.Arguments);
        Assert.Equal("/BakedMods.dll", h.Scripts.Find("link")!.DefaultAssembly);

        var conflict = await CliRunner.RunAsync("build", "--full-aot-inputs", "--minimal-aot-inputs");
        Assert.Equal(2, conflict.ExitCode);
        Assert.Contains("mutually exclusive", conflict.StdErr);

        using var minimal = CreateHarness(withMods: true);
        var minimalResult = await CliRunner.RunAsync(BuildArgs(minimal, "--minimal-aot-inputs"));
        Assert.True(minimalResult.ExitCode == 0, minimalResult.Output);
        Assert.Contains("--minimal-aot-inputs", minimal.Scripts.Find("bake")!.Arguments);
    }

    [Fact]
    public async Task Build_ContentReadersGenerationFailure_PropagatesExitAndStops()
    {
        using var h = CreateHarness(withMods: false);
        var failingCli = h.Temp.CreateFile(
            "tools/content-readers-fail.sh",
            "#!/usr/bin/env bash\nset -euo pipefail\nprintf 'content readers boom\\n' >&2\nexit 5\n");

        var result = await CliRunner.RunAsync(BuildArgsWithContentReaders(h, "--content-readers-cli", failingCli));

        Assert.Equal(5, result.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("content readers boom", result.Output);
        using var document = ReadManifest(h);
        var manifest = document.RootElement;
        Assert.False(manifest.GetProperty("Success").GetBoolean());
        var contentReaders = manifest.GetProperty("ContentReaders");
        Assert.Equal("generated", contentReaders.GetProperty("Mode").GetString());
        Assert.Contains("exit code 5", contentReaders.GetProperty("Error").GetString());
        var log = Path.Combine(h.Workdir, "logs", "content-readers.log");
        Assert.True(File.Exists(log));
        Assert.Contains("content readers boom", File.ReadAllText(log));
        Assert.All(
            manifest.GetProperty("Stages").EnumerateArray(),
            static stage => Assert.Equal("skipped", stage.GetProperty("Status").GetString()));
    }

    [Fact]
    public async Task Build_RemovedOptionsAndConflictingDockerFlags_ReturnExit2()
    {
        foreach (var removed in new[]
        {
            new[] { "--from-stage", "link" },
            new[] { "--skip", "package" },
            new[] { "--zip" },
            new[] { "--author", "Someone" },
        })
        {
            var result = await CliRunner.RunAsync(["build", .. removed]);
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("Unknown option", result.StdErr);
        }

        var conflictingDocker = await CliRunner.RunAsync("build", "--docker", "--no-docker");
        Assert.Equal(2, conflictingDocker.ExitCode);
        Assert.Contains("mutually exclusive", conflictingDocker.StdErr);
    }

    [Fact]
    public async Task Build_DryRun_DockerWithInputsAndMods_PlansContainerPathsAndHookEnv()
    {
        using var h = CreateHarness(withMods: true);
        var inputs = h.Temp.CreateDirectory("inputs");
        Directory.CreateDirectory(Path.Combine(inputs, "mgruntime", "include"));
        Directory.CreateDirectory(Path.Combine(inputs, "turbo", "lib"));
        h.Temp.CreateFile("inputs/turbo/stubs/switch_elf_stubs.c", "/* stub */");
        Directory.CreateDirectory(Path.Combine(inputs, "vulkan-headers"));

        var args = new List<string>(BuildArgsCore(h, noContentReaders: true).Where(static argument => argument != "--no-docker"))
        {
            "--dry-run",
            "--docker",
            "--inputs-dir",
            inputs,
            "--json",
            "-",
        };
        var result = await CliRunner.RunAsync([.. args]);

        Assert.True(result.ExitCode == 0, result.Output);
        using var document = result.ParseJson();
        var stages = document.RootElement.GetProperty("Manifest").GetProperty("Stages").EnumerateArray().ToArray();

        var aot = stages.Single(static stage => stage.GetProperty("Name").GetString() == "aot");
        Assert.True(aot.GetProperty("Docker").GetBoolean());
        var aotCommand = aot.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
        Assert.Equal("docker", aotCommand[0]);
        Assert.Contains("-v", aotCommand);
        Assert.Contains($"{inputs}:/inputs:ro", aotCommand);
        Assert.Contains("/bin/bash", aotCommand);
        Assert.Contains("/repo/scripts/stage_aot.sh", aotCommand);
        Assert.Contains("--game-dir", aotCommand);
        Assert.Contains("/workdir/build/patch/game/managed", aotCommand);
        Assert.Contains("/workdir/build/bake/aot-inputs", aotCommand);
        Assert.Contains("--extra-library-trim", aotCommand);
        // The harness GamePatcher CLI lives outside the repository root, which is not mounted in the container;
        // stage_aot.sh then falls back to its /repo/src/... default candidate.
        Assert.DoesNotContain("--gamepatcher-dll", aotCommand);
        Assert.DoesNotContain(h.GamePatcherDll, aotCommand);

        var link = stages.Single(static stage => stage.GetProperty("Name").GetString() == "link");
        var linkCommand = link.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
        Assert.Contains("/repo/scripts/stage_link.sh", linkCommand);
        Assert.Contains("/workdir", linkCommand);
        Assert.Contains($"{inputs}:/inputs:ro", linkCommand);
        var environment = link.GetProperty("Environment");
        Assert.Equal("/inputs/mgruntime", environment.GetProperty("MGRUNTIME_LIB_DIR").GetString());
        Assert.Equal("/inputs/mgruntime/include", environment.GetProperty("MGRUNTIME_INCLUDE_DIR").GetString());
        Assert.Equal("/inputs/turbo/lib", environment.GetProperty("VULKAN_LIB_DIR").GetString());
        Assert.Equal("/inputs/vulkan-headers", environment.GetProperty("VULKAN_HEADERS_DIR").GetString());
        Assert.Equal("/inputs/turbo/stubs/switch_elf_stubs.c", environment.GetProperty("EXTRA_SOURCES").GetString());
        Assert.Equal("sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log", environment.GetProperty("LAUNCHER_LOG").GetString());
        Assert.Equal("/BakedMods.dll", environment.GetProperty("DEFAULT_ASSEMBLY").GetString());
    }

    [Fact]
    public void ResolveAotGamePatcherPath_TranslatesRepoPathsOnlyForDocker()
    {
        using var temp = new TemporaryDirectory();
        temp.CreateDirectory("repo");
        var cli = temp.CreateFile("repo/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll", "stub");
        var outside = temp.CreateFile("tools/StardewMAPI.Nx.GamePatcher.Cli.dll", "stub");
        var repoRoot = Path.Combine(temp.Path, "repo");

        Assert.Equal(cli, BuildOrchestrator.ResolveAotGamePatcherPath(cli, useDocker: false, repoRoot));
        Assert.Equal(
            "/repo/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll",
            BuildOrchestrator.ResolveAotGamePatcherPath(cli, useDocker: true, repoRoot));
        Assert.Null(BuildOrchestrator.ResolveAotGamePatcherPath(outside, useDocker: true, repoRoot));
        Assert.Equal(outside, BuildOrchestrator.ResolveAotGamePatcherPath(outside, useDocker: false, repoRoot));
        Assert.Null(BuildOrchestrator.ResolveAotGamePatcherPath(cli, useDocker: true, repoRoot: null));
        Assert.Null(BuildOrchestrator.ResolveAotGamePatcherPath(" ", useDocker: false, repoRoot));
    }

    [Fact]
    public void FindBuiltCli_DiscoversReleaseThenDebugBuilds()
    {
        using var temp = new TemporaryDirectory();
        var release = temp.CreateFile("src/StardewMAPI.Nx.Baking/Cli/bin/Release/net11.0/stardewmapi-nx-baking.dll", "release");
        var debug = temp.CreateFile("src/StardewMAPI.Nx.Baking/Cli/bin/Debug/net11.0/stardewmapi-nx-baking.dll", "debug");

        Assert.Equal(release, BuildOrchestrator.FindBuiltCli(temp.Path, "src/StardewMAPI.Nx.Baking/Cli/bin", "stardewmapi-nx-baking.dll"));
        File.Delete(release);
        Assert.Equal(debug, BuildOrchestrator.FindBuiltCli(temp.Path, "src/StardewMAPI.Nx.Baking/Cli/bin", "stardewmapi-nx-baking.dll"));
        Assert.Null(BuildOrchestrator.FindBuiltCli(temp.Path, "src/StardewMAPI.Nx.Baking/Cli/bin", "missing.dll"));
        Assert.Null(BuildOrchestrator.FindBuiltCli(null, "src/StardewMAPI.Nx.Baking/Cli/bin", "stardewmapi-nx-baking.dll"));
    }

    [Fact]
    public void ResolveBash_ReturnsConfiguredOrDiscoveredExecutable()
    {
        var bash = BuildOrchestrator.ResolveBash();
        Assert.False(string.IsNullOrWhiteSpace(bash));
        if (Path.IsPathRooted(bash))
        {
            Assert.True(File.Exists(bash), $"Resolved bash does not exist: {bash}");
        }
    }

    [Fact]
    public async Task Build_WithNspAndMods_RunsNspAfterPackageAndRecordsManifest()
    {
        using var h = CreateHarness(withMods: true);
        var nsp = CreateNspInputs(h);
        h.Scripts.WriteStage("nsp", body: FakeStageScripts.NspBody());

        var result = await CliRunner.RunAsync(BuildArgs(
            h,
            "--nsp",
            "--keys",
            nsp.Keys,
            "--icon",
            nsp.Icon,
            "--content-dir",
            nsp.ContentDir,
            "--title-id",
            "010012341234ABCD",
            "--title",
            "My NSP",
            "--key-generation",
            "2",
            "--version",
            "1.2.3-test"));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(["prepare", "patch", "bake", "aot", "link", "package", "nsp"], h.Scripts.RunOrder.ToArray());

        var nspInvocation = h.Scripts.Find("nsp")!;
        Assert.Equal(h.Workdir, ArgAfter(nspInvocation.Arguments, "--workdir"));
        Assert.Equal(h.OutputDir, ArgAfter(nspInvocation.Arguments, "--out-dir"));
        Assert.Equal("1.2.3-test", ArgAfter(nspInvocation.Arguments, "--version"));
        Assert.Equal(nsp.Keys, ArgAfter(nspInvocation.Arguments, "--keys"));
        Assert.Equal(nsp.Icon, ArgAfter(nspInvocation.Arguments, "--icon"));
        Assert.Equal(nsp.ContentDir, ArgAfter(nspInvocation.Arguments, "--content-dir"));
        Assert.Equal("010012341234abcd", ArgAfter(nspInvocation.Arguments, "--title-id"));
        Assert.Equal("My NSP", ArgAfter(nspInvocation.Arguments, "--title"));
        Assert.Equal("DreadLord025", ArgAfter(nspInvocation.Arguments, "--author"));
        Assert.Equal("2", ArgAfter(nspInvocation.Arguments, "--key-generation"));
        Assert.DoesNotContain("--no-content", nspInvocation.Arguments);

        Assert.True(File.Exists(Path.Combine(h.Workdir, "logs", "nsp.log")));
        using var document = ReadManifest(h);
        var manifest = document.RootElement;
        Assert.True(manifest.GetProperty("Success").GetBoolean());
        var stages = manifest.GetProperty("Stages").EnumerateArray().ToArray();
        Assert.Equal(["prepare", "patch", "bake", "aot", "link", "package", "nsp"], stages.Select(static stage => stage.GetProperty("Name").GetString()!).ToArray());
        var nspStage = stages.Single(static stage => stage.GetProperty("Name").GetString() == "nsp");
        Assert.Equal("completed", nspStage.GetProperty("Status").GetString());
        Assert.Equal(0, nspStage.GetProperty("ExitCode").GetInt32());

        var nspPath = Path.Combine(h.OutputDir, "StardewMAPI-nx-1.2.3-test.nsp");
        var nspBytes = File.ReadAllBytes(nspPath);
        var nspInfo = manifest.GetProperty("Nsp");
        Assert.True(nspInfo.GetProperty("Requested").GetBoolean());
        Assert.Equal("completed", nspInfo.GetProperty("Status").GetString());
        Assert.Equal("010012341234abcd", nspInfo.GetProperty("TitleId").GetString());
        Assert.False(nspInfo.GetProperty("NoContent").GetBoolean());
        Assert.Equal(Path.GetFullPath(nspPath), nspInfo.GetProperty("NspPath").GetString());
        Assert.Equal(nspBytes.Length, nspInfo.GetProperty("Bytes").GetInt64());
        Assert.Equal(Sha256Hex(nspBytes), nspInfo.GetProperty("Sha256").GetString());
        Assert.Equal(Path.GetFullPath(Path.Combine(h.OutputDir, "nsp-manifest.json")), nspInfo.GetProperty("ManifestPath").GetString());

        var artifacts = manifest.GetProperty("Artifacts").EnumerateArray().ToArray();
        Assert.Contains(artifacts, static artifact => artifact.GetProperty("Name").GetString() == "nsp");
        Assert.Contains(artifacts, static artifact => artifact.GetProperty("Name").GetString() == "nsp-manifest");
        Assert.DoesNotContain(artifacts, static artifact => artifact.GetProperty("Name").GetString() == "nsp-zip");
        Assert.Empty(Directory.GetFiles(h.OutputDir, "*.zip"));
    }

    [Fact]
    public async Task Build_DryRun_WithNsp_PlansNspStageAndWritesNothing()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h);

        var human = await CliRunner.RunAsync(BuildArgs(
            h,
            "--nsp",
            "--keys",
            nsp.Keys,
            "--icon",
            nsp.Icon,
            "--content-dir",
            nsp.ContentDir,
            "--dry-run"));
        Assert.Equal(0, human.ExitCode);
        Assert.False(Directory.Exists(h.OutputDir));
        Assert.False(Directory.Exists(h.Workdir));
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("Dry run", human.StdOut);
        Assert.Contains("planned", human.StdOut);

        var json = await CliRunner.RunAsync(BuildArgs(
            h,
            "--nsp",
            "--keys",
            nsp.Keys,
            "--icon",
            nsp.Icon,
            "--content-dir",
            nsp.ContentDir,
            "--version",
            "9.9.9-dry",
            "--dry-run",
            "--json",
            "-"));
        Assert.Equal(0, json.ExitCode);
        Assert.False(Directory.Exists(h.OutputDir));
        Assert.False(Directory.Exists(h.Workdir));
        Assert.Empty(h.Scripts.ReadLog());
        using var document = json.ParseJson();
        var manifest = document.RootElement.GetProperty("Manifest");
        var stages = manifest.GetProperty("Stages").EnumerateArray().ToArray();
        Assert.Equal(7, stages.Length);
        var nspStage = stages.Single(static stage => stage.GetProperty("Name").GetString() == "nsp");
        Assert.Equal("planned", nspStage.GetProperty("Status").GetString());
        var command = nspStage.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
        Assert.EndsWith("stage_nsp.sh", command[1]);
        Assert.Contains("--keys", nspStage.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()));
        Assert.Contains("--content-dir", nspStage.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()));
        var nspInfo = manifest.GetProperty("Nsp");
        Assert.True(nspInfo.GetProperty("Requested").GetBoolean());
        Assert.Equal("planned", nspInfo.GetProperty("Status").GetString());
        Assert.Equal("9.9.9-dry", manifest.GetProperty("Version").GetString());
    }

    [Fact]
    public async Task Build_Nsp_NoContentSmoke_SkipsContentArgument()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);

        var result = await CliRunner.RunAsync(BuildArgs(
            h,
            "--nsp",
            "--no-content",
            "--keys",
            nsp.Keys,
            "--icon",
            nsp.Icon));

        Assert.True(result.ExitCode == 0, result.Output);
        var nspInvocation = h.Scripts.Find("nsp")!;
        Assert.Contains("--no-content", nspInvocation.Arguments);
        Assert.DoesNotContain("--content-dir", nspInvocation.Arguments);
        using var document = ReadManifest(h);
        var nspInfo = document.RootElement.GetProperty("Nsp");
        Assert.True(nspInfo.GetProperty("NoContent").GetBoolean());
        Assert.Equal("completed", nspInfo.GetProperty("Status").GetString());
        Assert.True(File.Exists(Path.Combine(h.OutputDir, "StardewMAPI-nx-1.00.nsp")));
    }

    [Fact]
    public async Task Build_Nsp_UsesDefaultPreparedContentWhenPrepareSkipped()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        var contentDir = h.Temp.CreateDirectory("work/build/prepare/game/Content");
        h.Temp.CreateFile("work/build/prepare/game/Content/ContentHashes.json", "{}");
        h.Temp.CreateFile("work/build/prepare/prepare.json", "{\"version\":\"1.00\"}");
        h.Scripts.WriteStage("nsp", body: FakeStageScripts.NspBody());

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--keys", nsp.Keys, "--icon", nsp.Icon));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(["patch", "aot", "link", "package", "nsp"], h.Scripts.RunOrder.ToArray());
        var nspInvocation = h.Scripts.Find("nsp")!;
        Assert.DoesNotContain("--content-dir", nspInvocation.Arguments);
        Assert.DoesNotContain("--no-content", nspInvocation.Arguments);
        Assert.True(Directory.Exists(contentDir));
    }

    [Fact]
    public async Task Build_NspStageFailure_PropagatesExitAndManifest()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        h.Scripts.WriteStage("nsp", exitCode: 9, body: "printf 'nsp failure line\\n' >&2");

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--no-content", "--keys", nsp.Keys, "--icon", nsp.Icon));

        Assert.Equal(9, result.ExitCode);
        Assert.Equal("nsp", h.Scripts.RunOrder[^1]);
        var logPath = Path.Combine(h.Workdir, "logs", "nsp.log");
        Assert.True(File.Exists(logPath));
        Assert.Contains("nsp failure line", File.ReadAllText(logPath));
        Assert.Contains("nsp failure line", result.Output);

        using var document = ReadManifest(h);
        var manifest = document.RootElement;
        Assert.False(manifest.GetProperty("Success").GetBoolean());
        var nspStage = manifest.GetProperty("Stages").EnumerateArray().Single(static stage => stage.GetProperty("Name").GetString() == "nsp");
        Assert.Equal("failed", nspStage.GetProperty("Status").GetString());
        Assert.Equal(9, nspStage.GetProperty("ExitCode").GetInt32());
        Assert.Contains("nsp failure line", nspStage.GetProperty("Tail").EnumerateArray().Select(static line => line.GetString()));
        var nspInfo = manifest.GetProperty("Nsp");
        Assert.Equal("failed", nspInfo.GetProperty("Status").GetString());
        Assert.Equal(JsonValueKind.Null, nspInfo.GetProperty("NspPath").ValueKind);
    }

    [Fact]
    public async Task Build_Nsp_PreflightMissingKeys_Exits1WithoutRunningStages()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        var missingKeys = h.Temp.PathOf("nsp/missing-prod.keys");

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--no-content", "--keys", missingKeys, "--icon", nsp.Icon));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("prod.keys not found", result.StdErr);
        using var document = ReadManifest(h);
        var errors = document.RootElement.GetProperty("Errors").EnumerateArray().Select(static error => error.GetString()!).ToArray();
        Assert.Contains(errors, static error => error.Contains("NSP_KEYS_NOT_FOUND", StringComparison.Ordinal));
        Assert.Equal("skipped", document.RootElement.GetProperty("Nsp").GetProperty("Status").GetString());
    }

    [Fact]
    public async Task Build_Nsp_PreflightMissingContentOrHashes_Exits1()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        h.Temp.CreateFile("work/build/prepare/prepare.json", "{\"version\":\"1.00\"}");

        var missing = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--keys", nsp.Keys, "--icon", nsp.Icon));
        Assert.Equal(1, missing.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        using (var document = ReadManifest(h))
        {
            var errors = document.RootElement.GetProperty("Errors").EnumerateArray().Select(static error => error.GetString()!).ToArray();
            Assert.Contains(errors, static error => error.Contains("NSP_CONTENT_NOT_FOUND", StringComparison.Ordinal));
        }

        h.Temp.CreateFile("work/build/prepare/game/Content/data.bin", "x");
        var noHashes = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--keys", nsp.Keys, "--icon", nsp.Icon));
        Assert.Equal(1, noHashes.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        using (var document = ReadManifest(h))
        {
            var errors = document.RootElement.GetProperty("Errors").EnumerateArray().Select(static error => error.GetString()!).ToArray();
            Assert.Contains(errors, static error => error.Contains("NSP_CONTENT_INVALID", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Build_Nsp_PreflightMissingIcon_Exits1()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--no-content", "--keys", nsp.Keys, "--icon", h.Temp.PathOf("nsp/missing-icon.jpg")));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        using var document = ReadManifest(h);
        var errors = document.RootElement.GetProperty("Errors").EnumerateArray().Select(static error => error.GetString()!).ToArray();
        Assert.Contains(errors, static error => error.Contains("NSP_ICON_NOT_FOUND", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_Nsp_PreflightMissingScript_Exits3()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        File.Delete(Path.Combine(h.Scripts.Directory, "stage_nsp.sh"));

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--no-content", "--keys", nsp.Keys, "--icon", nsp.Icon));

        Assert.Equal(3, result.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        using var document = ReadManifest(h);
        var errors = document.RootElement.GetProperty("Errors").EnumerateArray().Select(static error => error.GetString()!).ToArray();
        Assert.Contains(errors, static error => error.Contains("STAGE_SCRIPT_NOT_FOUND", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_DryRun_WithNspDocker_PlansContainerMountsAndTranslatedArgs()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h);

        var args = new List<string>(BuildArgsCore(h, noContentReaders: true).Where(static argument => argument != "--no-docker"))
        {
            "--dry-run",
            "--docker",
            "--nsp",
            "--keys",
            nsp.Keys,
            "--icon",
            nsp.Icon,
            "--content-dir",
            nsp.ContentDir,
            "--version",
            "1.2.3-test",
            "--json",
            "-",
        };
        var result = await CliRunner.RunAsync([.. args]);

        Assert.True(result.ExitCode == 0, result.Output);
        using var document = result.ParseJson();
        var stages = document.RootElement.GetProperty("Manifest").GetProperty("Stages").EnumerateArray().ToArray();
        var nspStage = stages.Single(static stage => stage.GetProperty("Name").GetString() == "nsp");
        Assert.True(nspStage.GetProperty("Docker").GetBoolean());
        var command = nspStage.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
        Assert.Equal("docker", command[0]);
        Assert.Contains("/bin/bash", command);
        Assert.Contains("/repo/scripts/stage_nsp.sh", command);
        Assert.Contains("-e", command);
        Assert.Contains("STARDEWMAPI_NX_WORKDIR=/workdir", command);
        Assert.Contains($"{nsp.Keys}:/keys/prod.keys:ro", command);
        Assert.Contains($"{nsp.Icon}:/nsp-input/icon.jpg:ro", command);
        Assert.Contains($"{nsp.ContentDir}:/nsp-input/content:ro", command);
        Assert.Contains($"{h.OutputDir}:/nsp-out", command);
        Assert.Contains("/workdir", command);
        Assert.Contains("/keys/prod.keys", command);
        Assert.Contains("/nsp-input/icon.jpg", command);
        Assert.Contains("/nsp-input/content", command);
        Assert.Contains("/nsp-out", command);
        Assert.Contains("1.2.3-test", command);
        Assert.DoesNotContain(nsp.Keys, command);
        Assert.DoesNotContain(nsp.Icon, command);
        Assert.DoesNotContain(nsp.ContentDir, command);
        Assert.DoesNotContain(h.OutputDir, command);
    }

    [Fact]
    public async Task Build_WithNsp_PassesDefaultContentRootToPatchAndRecordsManifest()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        h.Scripts.WriteStage("patch", body: FakeStageScripts.PatchBody());

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--keys", nsp.Keys, "--icon", nsp.Icon));

        Assert.True(result.ExitCode == 0, result.Output);
        var patch = h.Scripts.Find("patch")!;
        Assert.Equal("romfs:/Content", ArgAfter(patch.Arguments, "--content-root"));

        using var document = ReadManifest(h);
        var manifest = document.RootElement;
        Assert.Equal("romfs:/Content", manifest.GetProperty("ContentRoot").GetString());
        var nspInfo = manifest.GetProperty("Nsp");
        Assert.True(nspInfo.GetProperty("Requested").GetBoolean());
        Assert.Equal("romfs:/Content", nspInfo.GetProperty("ContentRoot").GetString());
        Assert.Equal("romfs", nspInfo.GetProperty("PatchContentRootMode").GetString());
        var warnings = manifest.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!).ToArray();
        Assert.DoesNotContain(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_WithNspAndCustomContentRoot_PassesRootToPatch()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        h.Scripts.WriteStage("patch", body: FakeStageScripts.PatchBody());

        var romfs = await CliRunner.RunAsync(BuildArgs(
            h,
            "--nsp",
            "--keys",
            nsp.Keys,
            "--icon",
            nsp.Icon,
            "--content-root",
            "romfs:/AltContent"));
        Assert.True(romfs.ExitCode == 0, romfs.Output);
        Assert.Equal("romfs:/AltContent", ArgAfter(h.Scripts.Find("patch")!.Arguments, "--content-root"));
        using (var document = ReadManifest(h))
        {
            var manifest = document.RootElement;
            Assert.Equal("romfs:/AltContent", manifest.GetProperty("ContentRoot").GetString());
            Assert.Equal("romfs:/AltContent", manifest.GetProperty("Nsp").GetProperty("ContentRoot").GetString());
            Assert.Equal("romfs", manifest.GetProperty("Nsp").GetProperty("PatchContentRootMode").GetString());
            Assert.DoesNotContain(
                manifest.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!),
                static warning => warning.Contains("NSP_CONTENT_ROOT_", StringComparison.Ordinal));
        }

        h.Scripts.ResetLog();
        var custom = await CliRunner.RunAsync(BuildArgs(
            h,
            "--nsp",
            "--keys",
            nsp.Keys,
            "--icon",
            nsp.Icon,
            "--content-root",
            "/custom/Content"));
        Assert.True(custom.ExitCode == 0, custom.Output);
        Assert.Equal("/custom/Content", ArgAfter(h.Scripts.Find("patch")!.Arguments, "--content-root"));
        using (var document = ReadManifest(h))
        {
            var manifest = document.RootElement;
            Assert.Equal("/custom/Content", manifest.GetProperty("ContentRoot").GetString());
            Assert.Equal("custom", manifest.GetProperty("Nsp").GetProperty("PatchContentRootMode").GetString());
            var warnings = manifest.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!).ToArray();
            Assert.Contains(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_CUSTOM", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Build_WithNspAndNoContentRoot_DisablesPass()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        h.Scripts.WriteStage("patch", body: FakeStageScripts.PatchBody());

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--no-content-root", "--keys", nsp.Keys, "--icon", nsp.Icon));

        Assert.True(result.ExitCode == 0, result.Output);
        var patch = h.Scripts.Find("patch")!;
        Assert.DoesNotContain("--content-root", patch.Arguments);
        using var document = ReadManifest(h);
        var manifest = document.RootElement;
        Assert.Equal(JsonValueKind.Null, manifest.GetProperty("ContentRoot").ValueKind);
        var nspInfo = manifest.GetProperty("Nsp");
        Assert.Equal(JsonValueKind.Null, nspInfo.GetProperty("ContentRoot").ValueKind);
        Assert.Equal("skipped", nspInfo.GetProperty("PatchContentRootMode").GetString());
        var warnings = manifest.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!).ToArray();
        Assert.Contains(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_DISABLED", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_NOT_ROMFS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_Plain_OmitsContentRoot_AndExplicitContentRootEnablesPass()
    {
        using (var h = CreateHarness(withMods: false))
        {
            var plain = await CliRunner.RunAsync(BuildArgs(h));
            Assert.True(plain.ExitCode == 0, plain.Output);
            Assert.DoesNotContain("--content-root", h.Scripts.Find("patch")!.Arguments);
            using var document = ReadManifest(h);
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("ContentRoot").ValueKind);
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("Nsp").ValueKind);
        }

        using (var h = CreateHarness(withMods: false))
        {
            h.Scripts.WriteStage("patch", body: FakeStageScripts.PatchBody());
            var explicitRoot = await CliRunner.RunAsync(BuildArgs(h, "--content-root", "romfs:/CustomContent"));
            Assert.True(explicitRoot.ExitCode == 0, explicitRoot.Output);
            Assert.Equal("romfs:/CustomContent", ArgAfter(h.Scripts.Find("patch")!.Arguments, "--content-root"));
            Assert.Equal(["prepare", "patch", "aot", "link", "package"], h.Scripts.RunOrder.ToArray());
            using var document = ReadManifest(h);
            Assert.Equal("romfs:/CustomContent", document.RootElement.GetProperty("ContentRoot").GetString());
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("Nsp").ValueKind);
        }
    }

    [Fact]
    public async Task Build_DryRun_WithNsp_PlansContentRootInPatchCommand()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h);

        var result = await CliRunner.RunAsync(BuildArgs(
            h,
            "--nsp",
            "--no-content",
            "--keys",
            nsp.Keys,
            "--icon",
            nsp.Icon,
            "--dry-run",
            "--json",
            "-"));

        Assert.Equal(0, result.ExitCode);
        Assert.False(Directory.Exists(h.OutputDir));
        Assert.False(Directory.Exists(h.Workdir));
        using var document = result.ParseJson();
        var manifest = document.RootElement.GetProperty("Manifest");
        Assert.Equal("romfs:/Content", manifest.GetProperty("ContentRoot").GetString());
        var patch = manifest.GetProperty("Stages").EnumerateArray().Single(static stage => stage.GetProperty("Name").GetString() == "patch");
        var patchArguments = patch.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
        Assert.Equal("romfs:/Content", ArgAfter(patchArguments, "--content-root"));
        Assert.Contains("--content-root", patch.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()));
        Assert.Contains("romfs:/Content", patch.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()));
        var nspInfo = manifest.GetProperty("Nsp");
        Assert.Equal("romfs:/Content", nspInfo.GetProperty("ContentRoot").GetString());
        Assert.Equal(JsonValueKind.Null, nspInfo.GetProperty("PatchContentRootMode").ValueKind);
    }

    [Fact]
    public async Task Build_WithNsp_ReportsPatchContentRootModeAndWarnsWhenNotRomfs()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);
        var patchDir = FakeStageScripts.ToBashPath(Path.Combine(h.Workdir, "build", "patch"));
        h.Scripts.WriteStage("patch", body: $"mkdir -p '{patchDir}'\nprintf '{{\"contentRoot\":{{\"mode\":\"skipped\",\"root\":null}}}}' > '{patchDir}/patch.json'");

        var notRomfs = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--keys", nsp.Keys, "--icon", nsp.Icon));
        Assert.True(notRomfs.ExitCode == 0, notRomfs.Output);
        Assert.Equal(["prepare", "patch", "aot", "link", "package", "nsp"], h.Scripts.RunOrder.ToArray());
        using (var document = ReadManifest(h))
        {
            var manifest = document.RootElement;
            Assert.Equal("romfs:/Content", manifest.GetProperty("ContentRoot").GetString());
            Assert.Equal("skipped", manifest.GetProperty("Nsp").GetProperty("PatchContentRootMode").GetString());
            var warnings = manifest.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!).ToArray();
            Assert.Contains(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_NOT_ROMFS", StringComparison.Ordinal));
        }

        h.Scripts.ResetLog();
        h.Scripts.WriteStage("patch", body: FakeStageScripts.PatchBody());
        var romfs = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--keys", nsp.Keys, "--icon", nsp.Icon));
        Assert.True(romfs.ExitCode == 0, romfs.Output);
        using (var document = ReadManifest(h))
        {
            var manifest = document.RootElement;
            Assert.Equal("romfs", manifest.GetProperty("Nsp").GetProperty("PatchContentRootMode").GetString());
            var warnings = manifest.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!).ToArray();
            Assert.DoesNotContain(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Build_WithNsp_MissingPatchManifest_WarnsNotRecorded()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--keys", nsp.Keys, "--icon", nsp.Icon));

        Assert.True(result.ExitCode == 0, result.Output);
        using var document = ReadManifest(h);
        var manifest = document.RootElement;
        Assert.Equal(JsonValueKind.Null, manifest.GetProperty("Nsp").GetProperty("PatchContentRootMode").ValueKind);
        var warnings = manifest.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!).ToArray();
        Assert.Contains(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_NOT_RECORDED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_Nsp_PreflightInvalidContentRoot_Exits1()
    {
        using var h = CreateHarness(withMods: false);
        var nsp = CreateNspInputs(h, withContent: false);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--nsp", "--no-content", "--keys", nsp.Keys, "--icon", nsp.Icon, "--content-root", "bad root"));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        using var document = ReadManifest(h);
        var errors = document.RootElement.GetProperty("Errors").EnumerateArray().Select(static error => error.GetString()!).ToArray();
        Assert.Contains(errors, static error => error.Contains("CONTENT_ROOT_INVALID", StringComparison.Ordinal));
    }

    private static (string Keys, string Icon, string ContentDir) CreateNspInputs(Harness h, bool withContent = true)
    {
        var keys = h.Temp.CreateFile("nsp/keys/prod.keys", "header_key = 00\nkey_area_key_application_00 = 00\n");
        var icon = h.Temp.CreateFile("nsp/icon/icon-256.jpg", "fake-icon");
        var contentDir = h.Temp.CreateDirectory("nsp/content");
        if (withContent)
        {
            h.Temp.CreateFile("nsp/content/ContentHashes.json", "{}");
            h.Temp.CreateFile("nsp/content/data.bin", "x");
        }

        return (keys, icon, contentDir);
    }

    private static string[] BuildArgs(Harness h, params string[] extra) => BuildArgsCore(h, noContentReaders: true, extra);

    private static string[] BuildArgsWithContentReaders(Harness h, params string[] extra) => BuildArgsCore(h, noContentReaders: false, extra);

    private static string[] BuildArgsCore(Harness h, bool noContentReaders, params string[] extra)
    {
        var args = new List<string>
        {
            "build",
            "--game-dir",
            h.Game,
            "--workdir",
            h.Workdir,
            "--output",
            h.OutputDir,
            "--scripts-dir",
            h.Scripts.Directory,
            "--no-docker",
            "--monogame-dll",
            h.MonogameDll,
            "--gamepatcher-dll",
            h.GamePatcherDll,
            "--patcher-dll",
            h.PatcherDll,
            "--nativestubs-dll",
            h.NativeStubsDll,
            "--baking-dll",
            h.BakingDll,
            "--smapi-dir",
            h.SmapiDir,
        };
        if (h.HasMods)
        {
            args.AddRange(["--mods", h.ModsRoot]);
        }

        if (noContentReaders)
        {
            args.Add("--no-content-readers");
        }

        args.AddRange(extra);
        return [.. args];
    }

    [Fact]
    public async Task Build_TranspilerFlags_ForwardedToPatchAndBake()
    {
        using (var h = CreateHarness(withMods: true))
        {
            var result = await CliRunner.RunAsync(BuildArgs(h, "--transpilers"));
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("--transpilers", h.Scripts.Find("patch")!.Arguments);
            Assert.Contains("--transpilers", h.Scripts.Find("bake")!.Arguments);
            Assert.DoesNotContain("--no-transpilers", h.Scripts.Find("bake")!.Arguments);
        }

        using (var h = CreateHarness(withMods: true))
        {
            var result = await CliRunner.RunAsync(BuildArgs(h, "--no-transpilers"));
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("--no-transpilers", h.Scripts.Find("patch")!.Arguments);
            Assert.Contains("--no-transpilers", h.Scripts.Find("bake")!.Arguments);
            Assert.DoesNotContain("--transpilers", h.Scripts.Find("patch")!.Arguments);
        }

        using (var h = CreateHarness(withMods: true))
        {
            var result = await CliRunner.RunAsync(BuildArgs(h));
            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("--transpilers", h.Scripts.Find("patch")!.Arguments);
            Assert.DoesNotContain("--no-transpilers", h.Scripts.Find("patch")!.Arguments);
            Assert.DoesNotContain("--transpilers", h.Scripts.Find("bake")!.Arguments);
            Assert.DoesNotContain("--no-transpilers", h.Scripts.Find("bake")!.Arguments);
        }
    }

    private static JsonDocument ReadManifest(Harness h) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(h.OutputDir, "build-manifest.json")));

    private static string? ArgAfter(IReadOnlyList<string> arguments, string name)
    {
        var index = -1;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], name, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        return index >= 0 && index + 1 < arguments.Count ? arguments[index + 1] : null;
    }

    private static IReadOnlyList<string> ParseAngleArguments(string line)
    {
        var start = line.IndexOf("cr.args=", StringComparison.Ordinal);
        var raw = start >= 0 ? line[(start + "cr.args=".Length)..] : line;
        var arguments = new List<string>();
        var position = 0;
        while (position < raw.Length)
        {
            var open = raw.IndexOf('<', position);
            if (open < 0)
            {
                break;
            }

            var close = raw.IndexOf('>', open + 1);
            if (close < 0)
            {
                break;
            }

            arguments.Add(raw[(open + 1)..close]);
            position = close + 1;
        }

        return arguments;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
