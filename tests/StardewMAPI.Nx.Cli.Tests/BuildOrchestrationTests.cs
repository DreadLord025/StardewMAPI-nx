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

    private static Harness CreateHarness(bool withMods)
    {
        var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("Mods");
        if (withMods)
        {
            TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.Clean", name: "Clean Mod");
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
        scripts.WriteAllStages(linkBody, packageBody);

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
    public async Task Build_WithMods_RunsCanonicalStagesInOrderAndWritesManifest()
    {
        using var h = CreateHarness(withMods: true);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--version", "1.2.3-test", "--zip"));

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
        Assert.Contains("--zip", package.Arguments);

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
            "--no-content-readers",
            "--skip",
            "patch,aot,link,package");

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
    public async Task Build_FromStageAndSkip_RunsOnlySelectedStages()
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
            "--no-content-readers",
            "--from-stage",
            "link",
            "--skip",
            "package");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["link"], h.Scripts.RunOrder.ToArray());
        using var document = ReadManifest(h);
        var stages = document.RootElement.GetProperty("Stages").EnumerateArray().ToArray();
        foreach (var name in new[] { "prepare", "patch", "bake", "aot" })
        {
            var stage = stages.Single(candidate => candidate.GetProperty("Name").GetString() == name);
            Assert.Equal("skipped", stage.GetProperty("Status").GetString());
            Assert.Contains("--from-stage link", stage.GetProperty("SkipReason").GetString());
        }

        var package = stages.Single(static stage => stage.GetProperty("Name").GetString() == "package");
        Assert.Equal("skipped", package.GetProperty("Status").GetString());
        Assert.Equal("skipped by --skip", package.GetProperty("SkipReason").GetString());
        var link = stages.Single(static stage => stage.GetProperty("Name").GetString() == "link");
        Assert.Equal("completed", link.GetProperty("Status").GetString());
    }

    [Fact]
    public async Task Build_FromStageAotWithMods_IncludesExtrasAndBakedDefaultAssembly()
    {
        using var h = CreateHarness(withMods: true);

        var result = await CliRunner.RunAsync(BuildArgs(h, "--from-stage", "aot"));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["aot", "link", "package"], h.Scripts.RunOrder.ToArray());
        var aot = h.Scripts.Find("aot")!;
        Assert.Equal(Path.Combine(h.Workdir, "build", "patch", "game", "managed"), ArgAfter(aot.Arguments, "--game-dir"));
        Assert.Equal(Path.Combine(h.Workdir, "build", "bake", "aot-inputs"), ArgAfter(aot.Arguments, "--extra-assemblies-dir"));
        Assert.Equal(h.GamePatcherDll, ArgAfter(aot.Arguments, "--gamepatcher-dll"));
        Assert.Contains("--extra-library-trim", aot.Arguments);
        Assert.Equal("/BakedMods.dll", h.Scripts.Find("link")!.DefaultAssembly);
        var package = h.Scripts.Find("package")!.Arguments;
        Assert.Equal(Path.Combine(h.Workdir, "build", "bake"), ArgAfter(package, "--bake-dir"));
        Assert.Equal(Path.Combine(h.Workdir, "build", "prepare", "mods"), ArgAfter(package, "--mods-dir"));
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
    public async Task Build_InvalidFromStageAndDockerFlags_ReturnExit2()
    {
        var invalidFromStage = await CliRunner.RunAsync("build", "--from-stage", "bogus");
        Assert.Equal(2, invalidFromStage.ExitCode);
        Assert.Contains("Invalid --from-stage", invalidFromStage.StdErr);

        var conflictingDocker = await CliRunner.RunAsync("build", "--docker", "--no-docker");
        Assert.Equal(2, conflictingDocker.ExitCode);
        Assert.Contains("mutually exclusive", conflictingDocker.StdErr);

        var invalidSkip = await CliRunner.RunAsync("build", "--skip", "prepare,nope");
        Assert.Equal(2, invalidSkip.ExitCode);
        Assert.Contains("Invalid --skip", invalidSkip.StdErr);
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
        Assert.Equal("sdmc:/stardew/logs/launcher.log", environment.GetProperty("LAUNCHER_LOG").GetString());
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
