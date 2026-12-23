using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class NspTests
{
    private sealed class NspHarness : IDisposable
    {
        public required TemporaryDirectory Temp { get; init; }

        public required FakeStageScripts Scripts { get; init; }

        public required string Workdir { get; init; }

        public required string OutputDir { get; init; }

        public required string Keys { get; init; }

        public required string Icon { get; init; }

        public required string ContentDir { get; init; }

        public void Dispose() => Temp.Dispose();
    }

    private static NspHarness CreateHarness()
    {
        var temp = new TemporaryDirectory();
        var scripts = new FakeStageScripts(temp);
        scripts.WriteStage("nsp", body: FakeStageScripts.NspBody());
        var keys = temp.CreateFile("keys/prod.keys", "header_key = 00\nkey_area_key_application_00 = 00\n");
        var icon = temp.CreateFile("icon/icon-256.jpg", "fake-icon");
        var contentDir = temp.CreateDirectory("content");
        temp.CreateFile("content/ContentHashes.json", "{}");
        temp.CreateFile("content/data.bin", "x");
        return new NspHarness
        {
            Temp = temp,
            Scripts = scripts,
            Workdir = Path.GetFullPath(temp.PathOf("work")),
            OutputDir = Path.GetFullPath(temp.PathOf("out")),
            Keys = keys,
            Icon = icon,
            ContentDir = contentDir,
        };
    }

    private static string[] BaseArgs(NspHarness h, params string[] extra)
    {
        var args = new List<string>
        {
            "nsp",
            "--workdir",
            h.Workdir,
            "--output",
            h.OutputDir,
            "--scripts-dir",
            h.Scripts.Directory,
            "--no-docker",
        };
        args.AddRange(extra);
        return [.. args];
    }

    [Fact]
    public async Task Nsp_Command_RunsFakeScriptWithArgsAndJsonReport()
    {
        using var h = CreateHarness();
        var linkDir = h.Temp.CreateDirectory("link");
        var userContent = h.Temp.CreateDirectory("user-content");
        h.Temp.CreateFile("user-content/extra.txt", "x");
        var hacbrewpack = h.Temp.CreateFile("tools/hacbrewpack", "bin");
        var hactool = h.Temp.CreateFile("tools/hactool", "bin");

        var result = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Icon,
            "--content-dir",
            h.ContentDir,
            "--user-content",
            userContent,
            "--link-dir",
            linkDir,
            "--title-id",
            "0100ABCDEF120000",
            "--title",
            "CLI NSP",
            "--version",
            "3.4.5-test",
            "--key-generation",
            "3",
            "--hacbrewpack",
            hacbrewpack,
            "--hactool",
            hactool,
            "--json",
            "-"));

        Assert.True(result.ExitCode == 0, result.Output);
        var invocation = h.Scripts.Find("nsp")!;
        Assert.Equal(h.Workdir, ArgAfter(invocation.Arguments, "--workdir"));
        Assert.Equal(h.OutputDir, ArgAfter(invocation.Arguments, "--out-dir"));
        Assert.Equal("3.4.5-test", ArgAfter(invocation.Arguments, "--version"));
        Assert.Equal(h.Keys, ArgAfter(invocation.Arguments, "--keys"));
        Assert.Equal(h.Icon, ArgAfter(invocation.Arguments, "--icon"));
        Assert.Equal(h.ContentDir, ArgAfter(invocation.Arguments, "--content-dir"));
        Assert.Equal(userContent, ArgAfter(invocation.Arguments, "--user-content"));
        Assert.Equal(linkDir, ArgAfter(invocation.Arguments, "--link-dir"));
        Assert.Equal("0100abcdef120000", ArgAfter(invocation.Arguments, "--title-id"));
        Assert.Equal("CLI NSP", ArgAfter(invocation.Arguments, "--title"));
        Assert.Equal("DreadLord025", ArgAfter(invocation.Arguments, "--author"));
        Assert.Equal("3", ArgAfter(invocation.Arguments, "--key-generation"));
        Assert.Equal(hacbrewpack, ArgAfter(invocation.Arguments, "--hacbrewpack"));
        Assert.Equal(hactool, ArgAfter(invocation.Arguments, "--hactool"));

        var logPath = Path.Combine(h.Workdir, "logs", "nsp.log");
        Assert.True(File.Exists(logPath));
        var nspPath = Path.Combine(h.OutputDir, "StardewMAPI-nx-3.4.5-test.nsp");
        var nspBytes = File.ReadAllBytes(nspPath);

        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        Assert.False(root.GetProperty("DryRun").GetBoolean());
        Assert.Equal(0, root.GetProperty("ExitCode").GetInt32());
        Assert.Equal(h.Workdir, root.GetProperty("Workdir").GetString());
        Assert.Equal(h.OutputDir, root.GetProperty("OutputDir").GetString());
        Assert.Equal("3.4.5-test", root.GetProperty("PackageVersion").GetString());
        Assert.Equal("0100abcdef120000", root.GetProperty("TitleId").GetString());
        Assert.False(root.GetProperty("NoContent").GetBoolean());
        Assert.False(root.GetProperty("Docker").GetBoolean());
        Assert.Equal(logPath, root.GetProperty("Log").GetString());
        var artifacts = root.GetProperty("Artifacts").EnumerateArray().ToArray();
        var nspArtifact = artifacts.Single(static artifact => artifact.GetProperty("Name").GetString() == "nsp");
        Assert.Equal(Path.GetFullPath(nspPath), nspArtifact.GetProperty("Path").GetString());
        Assert.Equal(nspBytes.Length, nspArtifact.GetProperty("Bytes").GetInt64());
        Assert.Equal(Sha256Hex(nspBytes), nspArtifact.GetProperty("Sha256").GetString());
        Assert.Contains(artifacts, static artifact => artifact.GetProperty("Name").GetString() == "nsp-manifest");
    }

    [Fact]
    public async Task Nsp_Command_Lz4Xnb_DefaultOffAndOptInForwarding()
    {
        using var h = CreateHarness();

        var off = await CliRunner.RunAsync(BaseArgs(h, "--keys", h.Keys, "--icon", h.Icon, "--no-content"));
        Assert.True(off.ExitCode == 0, off.Output);
        var offArgs = h.Scripts.Find("nsp")!.Arguments;
        Assert.DoesNotContain("--lz4-xnb", offArgs);
        Assert.DoesNotContain("--lz4-xnb-categories", offArgs);

        h.Scripts.ResetLog();
        var on = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Icon,
            "--no-content",
            "--lz4-xnb",
            "--lz4-xnb-categories",
            "Data,Maps"));
        Assert.True(on.ExitCode == 0, on.Output);
        var onArgs = h.Scripts.Find("nsp")!.Arguments;
        Assert.Contains("--lz4-xnb", onArgs);
        Assert.Equal("Data,Maps", ArgAfter(onArgs, "--lz4-xnb-categories"));

        h.Scripts.ResetLog();
        var bare = await CliRunner.RunAsync(BaseArgs(h, "--keys", h.Keys, "--icon", h.Icon, "--no-content", "--lz4-xnb"));
        Assert.True(bare.ExitCode == 0, bare.Output);
        var bareArgs = h.Scripts.Find("nsp")!.Arguments;
        Assert.Contains("--lz4-xnb", bareArgs);
        Assert.DoesNotContain("--lz4-xnb-categories", bareArgs);
    }

    [Fact]
    public async Task Nsp_Command_HumanOutput_PrintsSummary()
    {
        using var h = CreateHarness();

        var result = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Icon,
            "--no-content",
            "--version",
            "0.9.0-test"));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("NSP built", result.StdOut);
        Assert.Contains("StardewMAPI-nx-0.9.0-test.nsp", result.StdOut);
        Assert.Contains("Artifacts", result.StdOut);
        Assert.Contains(h.OutputDir, result.StdOut);
    }

    [Fact]
    public async Task Nsp_Command_FailurePropagatesExitCodeAndTail()
    {
        using var h = CreateHarness();
        h.Scripts.WriteStage("nsp", exitCode: 4, body: "printf 'nsp boom line\\n' >&2");

        var result = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Icon,
            "--no-content",
            "--json",
            "-"));

        Assert.Equal(4, result.ExitCode);
        var logPath = Path.Combine(h.Workdir, "logs", "nsp.log");
        Assert.True(File.Exists(logPath));
        Assert.Contains("nsp boom line", File.ReadAllText(logPath));

        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.False(root.GetProperty("Success").GetBoolean());
        Assert.Equal(4, root.GetProperty("ExitCode").GetInt32());
        Assert.Contains("nsp boom line", root.GetProperty("Tail").EnumerateArray().Select(static line => line.GetString()));
        Assert.Contains("stage 'nsp' failed with exit code 4", result.StdErr);
    }

    [Fact]
    public async Task Nsp_Command_DryRun_WritesNothingAndPlansCommand()
    {
        using var h = CreateHarness();

        var json = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Icon,
            "--no-content",
            "--version",
            "1.2.3-dry",
            "--dry-run",
            "--json",
            "-"));

        Assert.Equal(0, json.ExitCode);
        Assert.False(Directory.Exists(h.Workdir));
        Assert.False(Directory.Exists(h.OutputDir));
        Assert.Empty(h.Scripts.ReadLog());
        using (var document = json.ParseJson())
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("Success").GetBoolean());
            Assert.True(root.GetProperty("DryRun").GetBoolean());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("ExitCode").ValueKind);
            var command = root.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
            Assert.EndsWith("stage_nsp.sh", command[1]);
            Assert.Contains("--no-content", command);
            Assert.Contains("1.2.3-dry", command);
            Assert.Equal("1.2.3-dry", root.GetProperty("PackageVersion").GetString());
            Assert.Empty(root.GetProperty("Artifacts").EnumerateArray().ToArray());
        }

        var human = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Icon,
            "--content-dir",
            h.ContentDir,
            "--dry-run"));
        Assert.Equal(0, human.ExitCode);
        Assert.Contains("Dry run", human.StdOut);
        Assert.Contains("stage_nsp.sh", human.StdOut);
        Assert.Contains("No files were written", human.StdOut);
        Assert.False(Directory.Exists(h.Workdir));
        Assert.False(Directory.Exists(h.OutputDir));
        Assert.Empty(h.Scripts.ReadLog());
    }

    [Fact]
    public async Task Nsp_Command_DefaultsAuthorDreadLord025AndVersion100()
    {
        using var h = CreateHarness();

        var result = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Icon,
            "--no-content",
            "--dry-run",
            "--json",
            "-"));

        Assert.True(result.ExitCode == 0, result.Output);
        using var document = result.ParseJson();
        var root = document.RootElement;
        var command = root.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
        Assert.Equal("1.00", ArgAfter(command, "--version"));
        Assert.Equal("DreadLord025", ArgAfter(command, "--author"));
        Assert.Equal("1.00", root.GetProperty("PackageVersion").GetString());
        Assert.Equal("DreadLord025", root.GetProperty("Author").GetString());
    }

    [Fact]
    public async Task Nsp_Command_DockerDryRun_PlansMountsAndContainerArgs()
    {
        using var h = CreateHarness();

        var result = await CliRunner.RunAsync(
            "nsp",
            "--workdir",
            h.Workdir,
            "--output",
            h.OutputDir,
            "--scripts-dir",
            h.Scripts.Directory,
            "--docker",
            "--keys",
            h.Keys,
            "--icon",
            h.Icon,
            "--content-dir",
            h.ContentDir,
            "--dry-run",
            "--json",
            "-");

        Assert.True(result.ExitCode == 0, result.Output);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        Assert.True(root.GetProperty("DryRun").GetBoolean());
        Assert.True(root.GetProperty("Docker").GetBoolean());
        var command = root.GetProperty("Command").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
        Assert.Equal("docker", command[0]);
        Assert.Contains("/bin/bash", command);
        Assert.Contains("/repo/scripts/stage_nsp.sh", command);
        Assert.Contains($"{h.Keys}:/keys/prod.keys:ro", command);
        Assert.Contains($"{h.OutputDir}:/nsp-out", command);
        Assert.Contains($"{h.Icon}:/nsp-input/icon.jpg:ro", command);
        Assert.Contains($"{h.ContentDir}:/nsp-input/content:ro", command);
        Assert.Contains("-e", command);
        Assert.Contains("STARDEWMAPI_NX_WORKDIR=/workdir", command);
        Assert.Contains("/workdir", command);
        Assert.Contains("/keys/prod.keys", command);
        Assert.Contains("/nsp-out", command);
        Assert.Contains("/nsp-input/icon.jpg", command);
        Assert.Contains("/nsp-input/content", command);
        Assert.DoesNotContain(h.Keys, command);
        Assert.DoesNotContain(h.Icon, command);
        Assert.DoesNotContain(h.ContentDir, command);
        Assert.DoesNotContain(h.OutputDir, command);
        Assert.DoesNotContain(h.Workdir, command);
    }

    [Fact]
    public async Task Nsp_Command_PreflightMissingKeysOrContent_Exit1()
    {
        using var h = CreateHarness();

        var missingKeys = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Temp.PathOf("missing/prod.keys"),
            "--icon",
            h.Icon,
            "--no-content"));
        Assert.Equal(1, missingKeys.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("prod.keys not found", missingKeys.StdErr);

        var missingContent = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Icon));
        Assert.Equal(1, missingContent.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("Content directory not found", missingContent.StdErr);
        Assert.Contains("--no-content", missingContent.StdErr);

        var missingIcon = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Temp.PathOf("missing/icon.jpg"),
            "--no-content"));
        Assert.Equal(1, missingIcon.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("icon file not found", missingIcon.StdErr);
    }

    [Fact]
    public async Task Nsp_Command_PreflightMissingScript_Exit3()
    {
        using var h = CreateHarness();
        File.Delete(Path.Combine(h.Scripts.Directory, "stage_nsp.sh"));

        var result = await CliRunner.RunAsync(BaseArgs(
            h,
            "--keys",
            h.Keys,
            "--icon",
            h.Icon,
            "--no-content"));

        Assert.Equal(3, result.ExitCode);
        Assert.Empty(h.Scripts.ReadLog());
        Assert.Contains("Canonical stage script not found", result.StdErr);
        Assert.False(Directory.Exists(h.OutputDir));
    }

    [Fact]
    public async Task Nsp_Command_RejectsRemovedZipAndAuthorOptions()
    {
        using var h = CreateHarness();

        foreach (var removed in new[] { new[] { "--zip" }, new[] { "--author", "Me" } })
        {
            var result = await CliRunner.RunAsync(["nsp", .. BaseArgs(h)[1..], "--keys", h.Keys, "--icon", h.Icon, "--no-content", .. removed]);
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("Unknown option", result.StdErr);
            Assert.Empty(h.Scripts.ReadLog());
        }
    }

    [Fact]
    public void BuildStage_Validation_RejectsKeysOrOutputInsideRepoAndInvalidTitleId()
    {
        using var temp = new TemporaryDirectory();
        var repo = temp.CreateDirectory("repo");
        temp.CreateFile("repo/StardewMAPI-nx.sln", "solution");
        var keysInside = temp.CreateFile("repo/keys/prod.keys", "header_key = 00\n");
        var outputInside = temp.CreateDirectory("repo/out");
        var icon = temp.CreateFile("icon/icon-256.jpg", "icon");
        var errors = new List<BuildError>();
        var warnings = new List<string>();

        var build = NspSupport.BuildStage(
            new CommandOptions { KeysPath = keysInside, IconPath = icon, NoContent = true, TitleId = "not-a-title" },
            Path.Combine(temp.Path, "work"),
            outputInside,
            "1.0.0",
            repo,
            Path.Combine(temp.Path, "work", "build", "prepare", "game", "Content"),
            useDocker: false,
            validate: true,
            (code, message, exitCode) => errors.Add(new BuildError(code, message, exitCode)),
            warnings.Add);

        var codes = errors.Select(static error => error.Code).ToArray();
        Assert.Contains("NSP_KEYS_IN_REPO", codes);
        Assert.Contains("NSP_OUTPUT_IN_REPO", codes);
        Assert.Contains("NSP_TITLE_ID_INVALID", codes);
        Assert.DoesNotContain("NSP_KEYS_NOT_FOUND", codes);
        Assert.Contains("--no-content", build.Arguments);
        Assert.Empty(warnings);

        // Dry-run validation converts problems into warnings instead of errors.
        var dryErrors = new List<BuildError>();
        var dryWarnings = new List<string>();
        NspSupport.BuildStage(
            new CommandOptions { KeysPath = keysInside, IconPath = icon, NoContent = true, TitleId = "not-a-title" },
            Path.Combine(temp.Path, "work"),
            outputInside,
            "1.0.0",
            repo,
            Path.Combine(temp.Path, "work", "build", "prepare", "game", "Content"),
            useDocker: false,
            validate: false,
            (code, message, exitCode) => dryErrors.Add(new BuildError(code, message, exitCode)),
            dryWarnings.Add);
        Assert.Empty(dryErrors);
        Assert.Contains(dryWarnings, static warning => warning.Contains("NSP_KEYS_IN_REPO", StringComparison.Ordinal));
        Assert.Contains(dryWarnings, static warning => warning.Contains("NSP_OUTPUT_IN_REPO", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildStage_DryRunSkipsDefaultContentCheckWhenPrepareWillRun()
    {
        using var temp = new TemporaryDirectory();
        var icon = temp.CreateFile("icon/icon-256.jpg", "icon");
        var errors = new List<BuildError>();
        var warnings = new List<string>();

        var build = NspSupport.BuildStage(
            new CommandOptions { IconPath = icon, KeysPath = temp.PathOf("missing.keys"), NoContent = false },
            Path.Combine(temp.Path, "work"),
            Path.Combine(temp.Path, "out"),
            "1.0.0",
            repositoryRoot: null,
            defaultContentDir: Path.Combine(temp.Path, "work", "build", "prepare", "game", "Content"),
            useDocker: false,
            validate: true,
            (code, message, exitCode) => errors.Add(new BuildError(code, message, exitCode)),
            warnings.Add,
            contentWillBePrepared: true);

        var codes = errors.Select(static error => error.Code).ToArray();
        Assert.DoesNotContain("NSP_CONTENT_NOT_FOUND", codes);
        Assert.Contains("NSP_KEYS_NOT_FOUND", codes);
        Assert.DoesNotContain("--content-dir", build.Arguments);
        Assert.DoesNotContain("--no-content", build.Arguments);
    }

    [Fact]
    public void Doctor_CheckNspFiles_PresentOk_MissingWarn()
    {
        using var temp = new TemporaryDirectory();
        foreach (var relative in new[] { "scripts/stage_nsp.sh", "scripts/nsp/npdm.json", "scripts/nsp/icon-256.jpg", "scripts/build_hacbrewpack.sh" })
        {
            temp.CreateFile(relative, "x");
        }

        var ok = DoctorCommand.CheckNspFiles(temp.Path);
        Assert.Equal("nsp-files", ok.Id);
        Assert.Equal("ok", ok.Status);
        Assert.Contains("4/4", ok.Details);

        File.Delete(temp.PathOf("scripts/nsp/npdm.json"));
        var warn = DoctorCommand.CheckNspFiles(temp.Path);
        Assert.Equal("warn", warn.Status);
        Assert.Contains("scripts/nsp/npdm.json", warn.Details);
        Assert.NotNull(warn.Hint);

        Assert.Equal("warn", DoctorCommand.CheckNspFiles(null).Status);
    }

    [Fact]
    public void Doctor_CheckNspKeys_ChecksNamesOnlyAndNeverLogsValues()
    {
        using var temp = new TemporaryDirectory();
        const string secret = "deadbeefcafebabe0123456789abcdef";
        var keys = temp.CreateFile("keys/prod.keys", $"header_key = {secret}\nkey_area_key_application_00 = {secret}\n");

        var ok = DoctorCommand.CheckNspKeysCore(keys, "--keys", repositoryRoot: null);
        Assert.Equal("nsp-keys", ok.Id);
        Assert.Equal("ok", ok.Status);
        Assert.Contains("header_key", ok.Details);
        Assert.Contains("key_area_key_application_00", ok.Details);
        Assert.DoesNotContain(secret, ok.Details);
        Assert.DoesNotContain(secret, ok.Hint ?? string.Empty);

        var wrongNames = temp.CreateFile("keys/partial.keys", $"header_key = {secret}\n");
        var warn = DoctorCommand.CheckNspKeysCore(wrongNames, "--keys", repositoryRoot: null);
        Assert.Equal("warn", warn.Status);
        Assert.Contains("key_area_key_application_00", warn.Details);
        Assert.DoesNotContain(secret, warn.Details);
        Assert.NotNull(warn.Hint);

        var triple = temp.CreateFile(
            "keys/triple.keys",
            $"header_kek_source = {secret}\nheader_key_source = {secret}\nkey_area_key_application_source = {secret}\naes_kek_generation_source = {secret}\naes_key_generation_source = {secret}\n");
        var derived = DoctorCommand.CheckNspKeysCore(triple, "--keys", repositoryRoot: null);
        Assert.Equal("ok", derived.Status);
        Assert.Contains("header_kek_source", derived.Details);
        Assert.DoesNotContain(secret, derived.Details);

        Assert.Equal("warn", DoctorCommand.CheckNspKeysCore(null, null, repositoryRoot: null).Status);

        var insideRepo = DoctorCommand.CheckNspKeysCore(keys, "--keys", temp.Path);
        Assert.Equal("warn", insideRepo.Status);
        Assert.Contains("inside the repository", insideRepo.Details);

        var missing = DoctorCommand.CheckNspKeysCore(temp.PathOf("missing.keys"), "--keys", repositoryRoot: null);
        Assert.Equal("warn", missing.Status);
        Assert.Contains("not found", missing.Details);
        Assert.NotNull(missing.Hint);
    }

    [Fact]
    public void Doctor_CheckNspHacbrewpack_ExplicitToolchainAndMissing()
    {
        using var temp = new TemporaryDirectory();
        var binary = temp.CreateFile("tools/hacbrewpack", "fake-binary");
        var explicitOk = DoctorCommand.CheckNspHacbrewpackCore(binary, "--hacbrewpack", toolchainDir: null, pathCandidate: null);
        Assert.Equal("ok", explicitOk.Status);
        Assert.Contains(binary, explicitOk.Details);

        var explicitMissing = DoctorCommand.CheckNspHacbrewpackCore(temp.PathOf("missing-hacbrewpack"), "--hacbrewpack", toolchainDir: null, pathCandidate: null);
        Assert.Equal("warn", explicitMissing.Status);
        Assert.Contains("not found", explicitMissing.Details);
        Assert.NotNull(explicitMissing.Hint);

        var toolchainDir = temp.CreateDirectory("work/toolchain");
        var cached = temp.CreateFile("work/toolchain/hacbrewpack", "cached-binary");
        var cachedCheck = DoctorCommand.CheckNspHacbrewpackCore(null, null, toolchainDir, pathCandidate: null);
        Assert.Equal("ok", cachedCheck.Status);
        Assert.Contains(cached, cachedCheck.Details);

        var wrapper = DoctorCommand.CheckNspHacbrewpack(new CommandOptions { HacbrewpackPath = binary }, temp.PathOf("work"));
        Assert.Equal("ok", wrapper.Status);
    }

    [Fact]
    public void Doctor_CheckNspContent_PresentMissingSkippedAndHashes()
    {
        using var temp = new TemporaryDirectory();
        var content = temp.CreateDirectory("content");
        temp.CreateFile("content/ContentHashes.json", "{}");
        temp.CreateFile("content/data.bin", "x");

        var ok = DoctorCommand.CheckNspContentCore(content, explicitPath: true, Path.Combine(temp.Path, "work"), repositoryRoot: null);
        Assert.Equal("nsp-content", ok.Id);
        Assert.Equal("ok", ok.Status);
        Assert.Contains("2 files", ok.Details);
        Assert.Contains("3,561", ok.Details);
        Assert.Contains("ContentHashes.json", ok.Details);

        var noHashes = temp.CreateDirectory("no-hashes");
        temp.CreateFile("no-hashes/file.txt", "x");
        var missingHashes = DoctorCommand.CheckNspContentCore(noHashes, explicitPath: true, Path.Combine(temp.Path, "work"), repositoryRoot: null);
        Assert.Equal("warn", missingHashes.Status);
        Assert.Contains("ContentHashes.json", missingHashes.Details);

        var explicitMissing = DoctorCommand.CheckNspContentCore(temp.PathOf("missing-content"), explicitPath: true, Path.Combine(temp.Path, "work"), repositoryRoot: null);
        Assert.Equal("warn", explicitMissing.Status);
        Assert.Contains("Content directory not found", explicitMissing.Details);

        var skipped = DoctorCommand.CheckNspContentCore(temp.PathOf("work/build/prepare/game/Content"), explicitPath: false, Path.Combine(temp.Path, "work"), repositoryRoot: null);
        Assert.Equal("skipped", skipped.Status);
        Assert.NotNull(skipped.Hint);

        // With a prepare manifest present the missing default Content dir is a warning instead of skipped.
        temp.CreateFile("work/build/prepare/prepare.json", "{}");
        var preparedButMissing = DoctorCommand.CheckNspContentCore(temp.PathOf("work/build/prepare/game/Content"), explicitPath: false, Path.Combine(temp.Path, "work"), repositoryRoot: null);
        Assert.Equal("warn", preparedButMissing.Status);
    }

    [Fact]
    public void Doctor_CheckNspOutput_WritableInsideRepoAndCreatable()
    {
        using var temp = new TemporaryDirectory();
        var writable = temp.CreateDirectory("out");
        var ok = DoctorCommand.CheckNspOutputCore(writable, repositoryRoot: null);
        Assert.Equal("nsp-output", ok.Id);
        Assert.Equal("ok", ok.Status);
        Assert.Contains("writable", ok.Details);

        var creatable = DoctorCommand.CheckNspOutputCore(Path.Combine(temp.Path, "nested", "out"), repositoryRoot: null);
        Assert.Equal("ok", creatable.Status);
        Assert.Contains("creatable", creatable.Details);

        var insideRepo = DoctorCommand.CheckNspOutputCore(Path.Combine(temp.Path, "out"), repositoryRoot: temp.Path);
        Assert.Equal("warn", insideRepo.Status);
        Assert.Contains("inside the repository", insideRepo.Details);
        Assert.NotNull(insideRepo.Hint);
    }

    [Fact]
    public void Doctor_FindHostNspTools_AndToolchainCheckStatuses()
    {
        using var temp = new TemporaryDirectory();
        var bin = temp.CreateDirectory("bin");
        temp.CreateFile("bin/elf2nso", "x");
        temp.CreateFile("bin/npdmtool", "x");
        temp.CreateFile("bin/hactool", "x");

        var tools = DoctorCommand.FindHostNspTools(pathVariable: bin, devkitPro: temp.PathOf("empty-devkit"));
        Assert.NotNull(tools.Elf2Nso);
        Assert.NotNull(tools.Npdmtool);
        Assert.NotNull(tools.Hactool);
        Assert.Null(tools.Nacptool);

        var hostOk = DoctorCommand.BuildNspToolchainCheck(tools, dockerImagePresent: null, dockerAvailable: null);
        Assert.Equal("nsp-toolchain", hostOk.Id);
        Assert.Equal("ok", hostOk.Status);
        Assert.Contains("host PATH", hostOk.Details);

        var missing = new DoctorCommand.HostNspTools(null, null, null, null);
        var dockerOk = DoctorCommand.BuildNspToolchainCheck(missing, dockerImagePresent: true, dockerAvailable: true);
        Assert.Equal("ok", dockerOk.Status);
        Assert.Contains("Docker image", dockerOk.Details);

        var warn = DoctorCommand.BuildNspToolchainCheck(missing, dockerImagePresent: false, dockerAvailable: true);
        Assert.Equal("warn", warn.Status);
        Assert.Contains("elf2nso", warn.Details);
        Assert.Contains("npdmtool", warn.Details);
        Assert.NotNull(warn.Hint);

        var noDocker = DoctorCommand.BuildNspToolchainCheck(missing, dockerImagePresent: false, dockerAvailable: false);
        Assert.Equal("warn", noDocker.Status);
        Assert.Contains("Docker CLI unavailable", noDocker.Details);
    }

    [Fact]
    public void ArgumentParser_NspOptions_AreParsed()
    {
        var result = ArgumentParser.Parse(
        [
            "nsp",
            "--workdir", "work",
            "--output", "out",
            "--keys", "prod.keys",
            "--content-dir", "content",
            "--no-content",
            "--no-mod-data",
            "--title-id", "0100535444570000",
            "--title", "My Title",
            "--icon", "icon.jpg",
            "--key-generation", "2",
            "--link-dir", "link",
            "--user-content", "u1",
            "--user-content", "u2",
            "--version", "1.2.3",
            "--dry-run",
            "--json", "-",
        ]);

        Assert.True(result.IsSuccess, result.Error);
        var options = result.GetValueOrThrow();
        Assert.Equal("nsp", options.Command);
        Assert.Equal("work", options.Workdir);
        Assert.Equal("out", options.OutputDir);
        Assert.Equal("prod.keys", options.KeysPath);
        Assert.Equal("content", options.ContentDir);
        Assert.True(options.NoContent);
        Assert.True(options.NoModData);
        Assert.Equal("0100535444570000", options.TitleId);
        Assert.Equal("My Title", options.Title);
        Assert.Equal("icon.jpg", options.IconPath);
        Assert.Equal("2", options.KeyGeneration);
        Assert.Equal("link", options.LinkDir);
        Assert.Equal(["u1", "u2"], options.UserContentDirs.ToArray());
        Assert.Equal("1.2.3", options.Version);
        Assert.True(options.DryRun);
        Assert.True(options.Json);
        Assert.Null(options.JsonOutputPath);

        var emptyContent = ArgumentParser.Parse(["nsp", "--content-dir", " "]);
        Assert.False(emptyContent.IsSuccess);
        Assert.Contains("--content-dir", emptyContent.Error);
    }

    [Fact]
    public void ArgumentParser_BuildNspOptions_AreParsed()
    {
        var result = ArgumentParser.Parse(
        [
            "build",
            "--nsp",
            "--keys", "prod.keys",
            "--no-content",
            "--full-aot-inputs",
        ]);

        Assert.True(result.IsSuccess, result.Error);
        var options = result.GetValueOrThrow();
        Assert.True(options.Nsp);
        Assert.Equal("prod.keys", options.KeysPath);
        Assert.True(options.NoContent);
        Assert.True(options.FullAotInputs);
    }

    [Fact]
    public async Task Help_NspTopicAndBuildHelp_ListNspOptions()
    {
        var general = await CliRunner.RunAsync("--help");
        Assert.Equal(0, general.ExitCode);
        Assert.Contains("  nsp ", general.StdOut);
        Assert.Contains("--nsp", general.StdOut);
        Assert.Contains("--keys", general.StdOut);

        var nspHelp = await CliRunner.RunAsync("nsp", "--help");
        Assert.Equal(0, nspHelp.ExitCode);
        Assert.Contains("stage_nsp.sh", nspHelp.StdOut);
        Assert.Contains("--content-dir", nspHelp.StdOut);
        Assert.Contains("--no-content", nspHelp.StdOut);
        Assert.Contains("--title-id", nspHelp.StdOut);
        Assert.Contains("DreadLord025", nspHelp.StdOut);
        Assert.DoesNotContain("--zip", nspHelp.StdOut);
        Assert.DoesNotContain("--author", nspHelp.StdOut);
        Assert.Contains("Exit codes", nspHelp.StdOut.Replace("exit codes", "Exit codes", StringComparison.Ordinal));

        var buildHelp = await CliRunner.RunAsync("build", "--help");
        Assert.Equal(0, buildHelp.ExitCode);
        Assert.Contains("stage_nsp.sh", buildHelp.StdOut);
        Assert.Contains("--nsp", buildHelp.StdOut);
        Assert.Contains("--keys", buildHelp.StdOut);
    }

    [Fact]
    public async Task Doctor_Json_IncludesNspChecksWithoutFailing()
    {
        var result = await CliRunner.RunAsync("doctor", "--json");

        using var document = result.ParseJson();
        var root = document.RootElement;
        var checks = root.GetProperty("Checks").EnumerateArray().ToArray();
        foreach (var id in new[] { "nsp-files", "nsp-toolchain", "nsp-hacbrewpack", "nsp-keys", "nsp-content", "nsp-content-root", "nsp-output" })
        {
            var check = checks.Single(candidate => candidate.GetProperty("Id").GetString() == id);
            var status = check.GetProperty("Status").GetString();
            Assert.Contains(status, new[] { "ok", "warn", "skipped" });
            Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("Title").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("Details").GetString()));
        }

        var summary = root.GetProperty("Summary");
        var fail = summary.GetProperty("Fail").GetInt32();
        Assert.Equal(fail == 0 ? 0 : 1, result.ExitCode);
        Assert.Equal(checks.Length, summary.GetProperty("Ok").GetInt32() + summary.GetProperty("Warn").GetInt32() + fail + summary.GetProperty("Skipped").GetInt32());
    }

    [Fact]
    public async Task Nsp_Command_PatchContentRootCheck_WarnsWhenMissingOrNotRomfs()
    {
        using var h = CreateHarness();
        var patchPath = Path.Combine(BuildLayout.Resolve(h.Workdir).PatchDir, "patch.json");

        var missing = await CliRunner.RunAsync(BaseArgs(h, "--keys", h.Keys, "--icon", h.Icon, "--content-dir", h.ContentDir, "--json", "-"));
        Assert.True(missing.ExitCode == 0, missing.Output);
        using (var document = missing.ParseJson())
        {
            var warnings = document.RootElement.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!).ToArray();
            Assert.Contains(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_NOT_RECORDED", StringComparison.Ordinal));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(patchPath)!);
        File.WriteAllText(patchPath, "{\"contentRoot\":{\"mode\":\"skipped\",\"root\":null}}");
        h.Scripts.ResetLog();
        var notRomfs = await CliRunner.RunAsync(BaseArgs(h, "--keys", h.Keys, "--icon", h.Icon, "--content-dir", h.ContentDir, "--json", "-"));
        Assert.True(notRomfs.ExitCode == 0, notRomfs.Output);
        using (var document = notRomfs.ParseJson())
        {
            var warnings = document.RootElement.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!).ToArray();
            Assert.Contains(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_NOT_ROMFS", StringComparison.Ordinal));
        }

        File.WriteAllText(patchPath, "{\"contentRoot\":{\"mode\":\"romfs\",\"root\":\"romfs:/Content\"}}");
        h.Scripts.ResetLog();
        var romfs = await CliRunner.RunAsync(BaseArgs(h, "--keys", h.Keys, "--icon", h.Icon, "--content-dir", h.ContentDir, "--json", "-"));
        Assert.True(romfs.ExitCode == 0, romfs.Output);
        using (var document = romfs.ParseJson())
        {
            var warnings = document.RootElement.GetProperty("Warnings").EnumerateArray().Select(static warning => warning.GetString()!).ToArray();
            Assert.DoesNotContain(warnings, static warning => warning.Contains("NSP_CONTENT_ROOT_", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Doctor_CheckNspContentRoot_MissingSkippedRomfsOkOtherWarn()
    {
        using var temp = new TemporaryDirectory();
        var workdir = Path.Combine(temp.Path, "work");

        var skipped = DoctorCommand.CheckNspContentRoot(workdir);
        Assert.Equal("nsp-content-root", skipped.Id);
        Assert.Equal("skipped", skipped.Status);
        Assert.Contains("patch.json not found", skipped.Details);

        var patchPath = Path.Combine(BuildLayout.Resolve(workdir).PatchDir, "patch.json");
        Directory.CreateDirectory(Path.GetDirectoryName(patchPath)!);
        File.WriteAllText(patchPath, "{\"contentRoot\":{\"mode\":\"romfs\",\"root\":\"romfs:/Content\"}}");
        var ok = DoctorCommand.CheckNspContentRoot(workdir);
        Assert.Equal("ok", ok.Status);
        Assert.Contains("romfs", ok.Details);

        File.WriteAllText(patchPath, "{\"contentRoot\":{\"mode\":\"skipped\",\"root\":null}}");
        var warn = DoctorCommand.CheckNspContentRoot(workdir);
        Assert.Equal("warn", warn.Status);
        Assert.Contains("skipped", warn.Details);
        Assert.NotNull(warn.Hint);

        File.WriteAllText(patchPath, "{\"schema\":\"stardewmapi-nx.patch/1\"}");
        var noBlock = DoctorCommand.CheckNspContentRoot(workdir);
        Assert.Equal("warn", noBlock.Status);
        Assert.Contains("contentRoot", noBlock.Details);

        File.WriteAllText(patchPath, "not json");
        var malformed = DoctorCommand.CheckNspContentRoot(workdir);
        Assert.Equal("warn", malformed.Status);
    }

    [Fact]
    public void ContentRootSupport_ResolvesValidatesAndChecksPatchManifest()
    {
        Assert.Null(NspSupport.ResolveContentRoot(new CommandOptions(), nspRequested: false));
        Assert.Equal("romfs:/Content", NspSupport.ResolveContentRoot(new CommandOptions(), nspRequested: true));
        Assert.Equal("romfs:/Content", NspSupport.ResolveContentRoot(new CommandOptions { ContentRoot = "romfs:/Content" }, nspRequested: false));
        Assert.Equal("/custom/Content", NspSupport.ResolveContentRoot(new CommandOptions { ContentRoot = "/custom/Content" }, nspRequested: false));
        Assert.Null(NspSupport.ResolveContentRoot(new CommandOptions { NoContentRoot = true }, nspRequested: true));
        Assert.Null(NspSupport.ResolveContentRoot(new CommandOptions { ContentRoot = "romfs:/Content", NoContentRoot = true }, nspRequested: true));

        Assert.NotNull(NspSupport.ValidateContentRoot(string.Empty));
        Assert.NotNull(NspSupport.ValidateContentRoot("bad root"));
        Assert.NotNull(NspSupport.ValidateContentRoot("bad\troot"));
        Assert.NotNull(NspSupport.ValidateContentRoot(new string('a', 256)));
        Assert.Null(NspSupport.ValidateContentRoot("romfs:/Content"));
        Assert.Null(NspSupport.ValidateContentRoot("/custom/Content"));
        Assert.Equal("romfs", NspSupport.ContentRootMode("romfs:/Content"));
        Assert.Equal("custom", NspSupport.ContentRootMode("ROMFS:/Content"));
        Assert.Equal("custom", NspSupport.ContentRootMode("/custom/Content"));

        using var temp = new TemporaryDirectory();
        var patchDir = temp.CreateDirectory("work/build/patch");
        var missing = NspSupport.CheckPatchContentRoot(patchDir);
        Assert.Equal("NSP_CONTENT_ROOT_NOT_RECORDED", missing.Code);
        Assert.False(missing.Info.ManifestExists);

        var patchPath = Path.Combine(patchDir, "patch.json");
        File.WriteAllText(patchPath, "{\"contentRoot\":{\"mode\":\"romfs\",\"root\":\"romfs:/Content\"}}");
        var ok = NspSupport.CheckPatchContentRoot(patchDir);
        Assert.Null(ok.Code);
        Assert.Equal("romfs", ok.Info.Mode);
        Assert.Equal("romfs:/Content", ok.Info.Root);

        File.WriteAllText(patchPath, "{\"contentRoot\":{\"mode\":\"custom\",\"root\":\"/custom/Content\"}}");
        var custom = NspSupport.CheckPatchContentRoot(patchDir);
        Assert.Equal("NSP_CONTENT_ROOT_NOT_ROMFS", custom.Code);
        Assert.Contains("custom", custom.Message);

        File.WriteAllText(patchPath, "not json");
        var malformed = NspSupport.CheckPatchContentRoot(patchDir);
        Assert.Equal("NSP_CONTENT_ROOT_NOT_RECORDED", malformed.Code);
    }

    [Fact]
    public async Task ArgumentParser_ContentRootOption_OptionalValueAndConflicts()
    {
        var flagOnly = ArgumentParser.Parse(["build", "--content-root"]);
        Assert.True(flagOnly.IsSuccess, flagOnly.Error);
        Assert.Equal("romfs:/Content", flagOnly.GetValueOrThrow().ContentRoot);
        Assert.False(flagOnly.GetValueOrThrow().NoContentRoot);

        var inline = ArgumentParser.Parse(["build", "--content-root=romfs:/Alt"]);
        Assert.True(inline.IsSuccess, inline.Error);
        Assert.Equal("romfs:/Alt", inline.GetValueOrThrow().ContentRoot);

        var separated = ArgumentParser.Parse(["build", "--content-root", "/custom/Content", "--nsp"]);
        Assert.True(separated.IsSuccess, separated.Error);
        Assert.Equal("/custom/Content", separated.GetValueOrThrow().ContentRoot);
        Assert.True(separated.GetValueOrThrow().Nsp);

        var disabled = ArgumentParser.Parse(["build", "--no-content-root", "--nsp"]);
        Assert.True(disabled.IsSuccess, disabled.Error);
        Assert.Null(disabled.GetValueOrThrow().ContentRoot);
        Assert.True(disabled.GetValueOrThrow().NoContentRoot);

        var conflict = ArgumentParser.Parse(["build", "--content-root", "--no-content-root"]);
        Assert.False(conflict.IsSuccess);
        Assert.Contains("mutually exclusive", conflict.Error);

        var repeatedValues = ArgumentParser.Parse(["build", "--content-root=a", "--content-root=b"]);
        Assert.False(repeatedValues.IsSuccess);
        Assert.Contains("only be specified once", repeatedValues.Error);

        var repeatedMixed = ArgumentParser.Parse(["build", "--content-root=a", "--content-root"]);
        Assert.False(repeatedMixed.IsSuccess);
        Assert.Contains("only be specified once", repeatedMixed.Error);

        var conflictRun = await CliRunner.RunAsync("build", "--content-root", "--no-content-root");
        Assert.Equal(2, conflictRun.ExitCode);
        Assert.Contains("mutually exclusive", conflictRun.StdErr);
    }

    [Fact]
    public async Task Plan_ContentRoot_RecordedInPlanAndPatchStage()
    {
        var plain = await CliRunner.RunAsync("plan", "--json", "-");
        Assert.Equal(0, plain.ExitCode);
        using (var document = plain.ParseJson())
        {
            var root = document.RootElement;
            Assert.Equal(JsonValueKind.Null, root.GetProperty("ContentRoot").ValueKind);
            var patch = root.GetProperty("Stages").EnumerateArray().Single(static stage => stage.GetProperty("Name").GetString() == "patch");
            Assert.DoesNotContain("--content-root", patch.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()));
        }

        var nsp = await CliRunner.RunAsync("plan", "--nsp", "--json", "-");
        Assert.Equal(0, nsp.ExitCode);
        using (var document = nsp.ParseJson())
        {
            var root = document.RootElement;
            Assert.Equal("romfs:/Content", root.GetProperty("ContentRoot").GetString());
            var patch = root.GetProperty("Stages").EnumerateArray().Single(static stage => stage.GetProperty("Name").GetString() == "patch");
            var arguments = patch.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
            Assert.Equal("romfs:/Content", ArgAfter(arguments, "--content-root"));
        }

        var disabled = await CliRunner.RunAsync("plan", "--nsp", "--no-content-root", "--json", "-");
        Assert.Equal(0, disabled.ExitCode);
        using (var document = disabled.ParseJson())
        {
            var root = document.RootElement;
            Assert.Equal(JsonValueKind.Null, root.GetProperty("ContentRoot").ValueKind);
            var patch = root.GetProperty("Stages").EnumerateArray().Single(static stage => stage.GetProperty("Name").GetString() == "patch");
            Assert.DoesNotContain("--content-root", patch.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()));
        }

        var custom = await CliRunner.RunAsync("plan", "--content-root", "/custom/Content", "--json", "-");
        Assert.Equal(0, custom.ExitCode);
        using (var document = custom.ParseJson())
        {
            var root = document.RootElement;
            Assert.Equal("/custom/Content", root.GetProperty("ContentRoot").GetString());
            var patch = root.GetProperty("Stages").EnumerateArray().Single(static stage => stage.GetProperty("Name").GetString() == "patch");
            var arguments = patch.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()!).ToArray();
            Assert.Equal("/custom/Content", ArgAfter(arguments, "--content-root"));
        }
    }

    [Fact]
    public void StageScripts_BuildStages_WithContentRoot_AddsPatchArgument()
    {
        var withRoot = StageScripts.BuildStages(
            new StageScriptInputs(
                RepositoryRoot: @"C:\repo",
                GamePath: @"C:\Game",
                ModsRoots: [],
                Workdir: @"C:\work",
                Version: "1.2.3",
                OverlayDir: null,
                AllowMissingOverlay: false,
                PatcherDll: null,
                ContentRoot: "romfs:/Content"),
            [],
            (_, _, _) => { });
        var patch = withRoot.Single(static stage => stage.Name == "patch");
        Assert.Equal("romfs:/Content", ArgAfter(patch.Arguments, "--content-root"));
        Assert.Contains("--content-root", patch.Command);
        Assert.Contains("romfs:/Content", patch.Command);

        var withoutRoot = StageScripts.BuildStages(
            new StageScriptInputs(
                RepositoryRoot: @"C:\repo",
                GamePath: @"C:\Game",
                ModsRoots: [],
                Workdir: @"C:\work",
                Version: "1.2.3",
                OverlayDir: null,
                AllowMissingOverlay: false,
                PatcherDll: null),
            [],
            (_, _, _) => { });
        var plainPatch = withoutRoot.Single(static stage => stage.Name == "patch");
        Assert.DoesNotContain("--content-root", plainPatch.Arguments);
    }

    [Fact]
    public async Task Help_ContentRootOptions_AreAdvertisedForGuiDetection()
    {
        var buildHelp = await CliRunner.RunAsync("build", "--help");
        Assert.Equal(0, buildHelp.ExitCode);
        Assert.Contains("--content-root", buildHelp.StdOut);
        Assert.Contains("--no-content-root", buildHelp.StdOut);
        // Mirrors StardewMAPI.Nx.Gui.Core CliCapabilities.HasFlag("--content-root").
        Assert.Matches(@"(?<![\w-])--content-root(?![\w-])", buildHelp.StdOut);

        var general = await CliRunner.RunAsync("--help");
        Assert.Equal(0, general.ExitCode);
        Assert.Contains("--content-root", general.StdOut);
        Assert.Contains("--no-content-root", general.StdOut);

        var planHelp = await CliRunner.RunAsync("plan", "--help");
        Assert.Equal(0, planHelp.ExitCode);
        Assert.Contains("--content-root", planHelp.StdOut);
        Assert.Contains("--no-content-root", planHelp.StdOut);

        var nspHelp = await CliRunner.RunAsync("nsp", "--help");
        Assert.Equal(0, nspHelp.ExitCode);
        Assert.Contains("contentRoot.mode", nspHelp.StdOut);
        Assert.Contains("stage_patch.sh --content-root romfs:/Content", nspHelp.StdOut);
    }

    private static string? ArgAfter(IReadOnlyList<string> arguments, string name)
    {
        for (var index = 0; index < arguments.Count; index++)
        {
            if (!string.Equals(arguments[index], name, StringComparison.Ordinal))
            {
                continue;
            }

            return index + 1 < arguments.Count ? arguments[index + 1] : null;
        }

        return null;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
