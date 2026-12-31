using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class PreflightTests
{
    private static PreflightCheck Find(PreflightReport report, string id) => report.Checks.Single(check => check.Id == id);

    [Fact]
    public void Nsp_AllGood_HasNoFailuresOrWarnings_AndParsesCapabilities()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        var report = PreflightChecker.Check(repo.Request(OutputKind.Nsp), repo.Probe);

        var failing = report.Checks.Where(check => check.Status is CheckStatus.Fail or CheckStatus.Warn).ToArray();
        Assert.True(failing.Length == 0, string.Join("; ", failing.Select(check => $"{check.Id}: {check.Status}: {check.Detail}")));
        Assert.False(report.HasFailures);
        Assert.Equal(Path.GetFullPath(repo.Root), report.RepoRoot);
        Assert.Equal(Path.GetFullPath(repo.CliDll), report.CliDll);
        Assert.True(report.Capabilities.SupportsNsp);
        Assert.True(report.Capabilities.SupportsKeys);
        Assert.True(report.Capabilities.SupportsTitleId);
        Assert.True(report.Capabilities.SupportsTitle);
        Assert.True(report.Capabilities.SupportsIcon);
        Assert.True(report.Capabilities.SupportsContentRoot);
        Assert.Equal(CheckStatus.Ok, Find(report, "repo").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "dotnet").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "cli").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "nsp-support").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "nsp-title").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "content-root").Status);
        Assert.Equal(CheckStatus.Skipped, Find(report, "json-saves").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "aot-mode").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "mod-aot").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "docker").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "perf-logging").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "tools").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "monogame-compat").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "smapi").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "game").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "mods").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "keys").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "icon").Status);
        Assert.Equal(CheckStatus.Skipped, Find(report, "inputs-dir").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "output").Status);
        Assert.DoesNotContain(report.Checks, check => check.Id == "zip");
    }

    [Fact]
    public void Nsp_BaselineCli_FailsNspSupportWithConcreteFix()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp);

        var report = PreflightChecker.Check(repo.Request(OutputKind.Nsp), repo.Probe);

        Assert.True(report.HasFailures);
        var nsp = Find(report, "nsp-support");
        Assert.Equal(CheckStatus.Fail, nsp.Status);
        Assert.Contains("--nsp", nsp.Detail);
        Assert.NotNull(nsp.Fix);
        Assert.Contains("SD package", nsp.Fix);
        Assert.False(report.Capabilities.SupportsNsp);
        Assert.Equal(CheckStatus.Ok, Find(report, "cli").Status);
        Assert.Equal(CheckStatus.Skipped, Find(report, "content-root").Status);
    }

    [Fact]
    public void SdPackage_BaselineCli_IgnoresNspInputs()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp);

        var request = repo.Request(OutputKind.SdPackage) with
        {
            KeysFile = string.Empty,
            IconPath = "missing-icon.jpg",
        };
        var report = PreflightChecker.Check(request, repo.Probe);

        Assert.False(report.HasFailures);
        Assert.Equal(CheckStatus.Skipped, Find(report, "nsp-support").Status);
        Assert.Equal(CheckStatus.Skipped, Find(report, "keys").Status);
        Assert.Equal(CheckStatus.Skipped, Find(report, "icon").Status);
    }

    [Fact]
    public void Keys_MissingRequiredName_FailsWithoutLeakingValues()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.AddFile(repo.KeysFile, "key_area_key_application_00 = superSecretValue12345\nother_key = alsoSecret\n");

        var report = PreflightChecker.Check(repo.Request(), repo.Probe);

        var keys = Find(report, "keys");
        Assert.Equal(CheckStatus.Fail, keys.Status);
        Assert.Contains("header_key", keys.Detail);
        Assert.DoesNotContain("superSecretValue12345", keys.Detail);
        Assert.DoesNotContain("alsoSecret", keys.Detail);
        Assert.DoesNotContain("superSecretValue12345", keys.Fix ?? string.Empty);
    }

    [Fact]
    public void Keys_MissingFileOrInsideRepo_Fails()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        var missing = PreflightChecker.Check(repo.Request() with { KeysFile = temp.Combine("nope.keys") }, repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(missing, "keys").Status);

        var insideRepo = Path.Combine(repo.Root, "prod.keys");
        repo.Probe.AddFile(insideRepo, "header_key = 00\nkey_area_key_application_00 = 00\n");
        var inside = PreflightChecker.Check(repo.Request() with { KeysFile = insideRepo }, repo.Probe);
        var keys = Find(inside, "keys");
        Assert.Equal(CheckStatus.Fail, keys.Status);
        Assert.Contains("inside the repository", keys.Detail);
        Assert.Contains("outside the repository", keys.Fix);
    }

    [Fact]
    public void Game_MissingContentOrDll_Fails_AndMissingExeWarns()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveDirectory(Path.Combine(repo.GameDir, "Content"));

        var missingContent = PreflightChecker.Check(repo.Request(), repo.Probe);
        var game = Find(missingContent, "game");
        Assert.Equal(CheckStatus.Fail, game.Status);
        Assert.Contains("Content/", game.Detail);

        repo.Probe.AddDirectory(Path.Combine(repo.GameDir, "Content"));
        repo.Probe.RemoveFile(Path.Combine(repo.GameDir, "Stardew Valley.exe"));
        var noExe = PreflightChecker.Check(repo.Request(), repo.Probe);
        Assert.Equal(CheckStatus.Warn, Find(noExe, "game").Status);
        Assert.False(noExe.HasFailures);
    }

    [Fact]
    public void Game_EmptyFolder_Fails()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        var report = PreflightChecker.Check(repo.Request() with { GameDir = string.Empty }, repo.Probe);

        Assert.Equal(CheckStatus.Fail, Find(report, "game").Status);
        Assert.Contains("No game folder selected", Find(report, "game").Detail);
    }

    [Fact]
    public void Mods_SingleModFolderAtRoot_IsOk()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var singleMod = temp.Combine("NPCMapLocations");
        repo.Probe.AddDirectory(singleMod);
        repo.Probe.AddFile(Path.Combine(singleMod, "manifest.json"), "{}");

        var report = PreflightChecker.Check(repo.Request() with { ModsDir = singleMod }, repo.Probe);

        var mods = Find(report, "mods");
        Assert.Equal(CheckStatus.Ok, mods.Status);
        Assert.Contains("Single mod folder", mods.Detail);
    }

    [Fact]
    public void Mods_EmptyDirectoryWarns_MissingDirectoryFails()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveFile(Path.Combine(repo.ModsDir, "MyMod", "manifest.json"));

        var empty = PreflightChecker.Check(repo.Request(), repo.Probe);
        Assert.Equal(CheckStatus.Warn, Find(empty, "mods").Status);
        Assert.Equal(CheckStatus.Ok, Find(empty, "smapi").Status);
        var missing = PreflightChecker.Check(repo.Request() with { ModsDir = temp.Combine("no-mods") }, repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(missing, "mods").Status);
    }

    [Fact]
    public void Smapi_ModsSelectedWithoutSmapiBuild_Fails_AndVanillaWarnsOrSkips()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveFile(PreflightChecker.SmapiPath(repo.Root));

        var withMods = PreflightChecker.Check(repo.Request(), repo.Probe);
        var smapi = Find(withMods, "smapi");
        Assert.Equal(CheckStatus.Fail, smapi.Status);
        Assert.Contains("submodule", smapi.Fix);

        var vanilla = PreflightChecker.Check(repo.Request() with { ModsDir = string.Empty }, repo.Probe);
        Assert.Equal(CheckStatus.Warn, Find(vanilla, "smapi").Status);
        Assert.Contains("only needed when a mods folder", Find(vanilla, "smapi").Detail);
    }

    [Fact]
    public void Docker_ImageMissingOrDockerMissing_Fails_AndDisabledIsSkipped()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.SetRun("docker", ["image", "inspect", GuiSettings.DefaultDockerImage, "--format", "{{.Id}}"],
            new ProcessProbeResult(true, 1, string.Empty, "Error response from daemon: No such image"));

        var noImage = PreflightChecker.Check(repo.Request(), repo.Probe);
        var docker = Find(noImage, "docker");
        Assert.Equal(CheckStatus.Fail, docker.Status);
        Assert.Contains("build_release_sdk_image.sh", docker.Fix);
        Assert.Contains("Containerfile.toolchain", docker.Fix);
        Assert.Contains("not present", docker.Detail);

        repo.Probe.SetRun("docker", ["image", "inspect", "custom-image:1", "--format", "{{.Id}}"],
            new ProcessProbeResult(true, 1, string.Empty, "Error response from daemon: No such image"));
        var customImage = Find(PreflightChecker.Check(repo.Request() with { DockerImage = "custom-image:1" }, repo.Probe), "docker");
        Assert.Equal(CheckStatus.Fail, customImage.Status);
        Assert.Contains("custom-image:1", customImage.Fix);
        repo.Probe.SetRun("docker", ["image", "inspect", GuiSettings.DefaultDockerImage, "--format", "{{.Id}}"],
            new ProcessProbeResult(true, 0, "sha256:135d763f3dc01635374bded9c7ab8fb71670b0ae992ba54c48f33053c04ec021\n", ""));

        repo.Probe.SetRun("docker", ["--version"], ProcessProbeResult.NotFound);
        var noDocker = PreflightChecker.Check(repo.Request(), repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(noDocker, "docker").Status);

        repo.Probe.SetRun("docker", ["--version"], new ProcessProbeResult(true, 0, "Docker version 29.10.1, build c48360f\n", ""));
        var disabled = PreflightChecker.Check(repo.Request() with { Docker = DockerMode.Disable }, repo.Probe);
        Assert.Equal(CheckStatus.Skipped, Find(disabled, "docker").Status);
    }

    [Fact]
    public void Docker_ModeAndPlatformSemantics_AndDaemonFailureIsDistinguished()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.SetRun("docker", ["--version"], ProcessProbeResult.NotFound);
        static string? NoEnv(string name) => null;

        Assert.Equal(CheckStatus.Fail, Find(PreflightChecker.Check(repo.Request(), repo.Probe, getEnvironmentVariable: NoEnv), "docker").Status);

        repo.Probe.IsWindows = false; // Linux host: Auto uses Docker unless BOTH native toolchains are present
        var linuxAuto = Find(PreflightChecker.Check(repo.Request(), repo.Probe, getEnvironmentVariable: NoEnv), "docker");
        Assert.Equal(CheckStatus.Fail, linuxAuto.Status);

        string? OnlyDevkit(string name) => name == "DEVKITPRO" ? "/opt/devkitpro" : null;
        Assert.Equal(CheckStatus.Fail, Find(PreflightChecker.Check(repo.Request(), repo.Probe, getEnvironmentVariable: OnlyDevkit), "docker").Status);
        Assert.True(PreflightChecker.AutoUsesDocker(repo.Probe, OnlyDevkit));

        string? BothToolchains(string name) => name switch
        {
            "DEVKITPRO" => "/opt/devkitpro",
            "MONO_NX_SDK" => "/opt/mono-nx-sdk",
            _ => null,
        };
        var linuxNative = Find(PreflightChecker.Check(repo.Request(), repo.Probe, getEnvironmentVariable: BothToolchains), "docker");
        Assert.Equal(CheckStatus.Skipped, linuxNative.Status);
        Assert.Contains("host toolchain", linuxNative.Detail);
        Assert.False(PreflightChecker.AutoUsesDocker(repo.Probe, BothToolchains));

        var linuxForce = Find(PreflightChecker.Check(repo.Request() with { Docker = DockerMode.Force }, repo.Probe, getEnvironmentVariable: NoEnv), "docker");
        Assert.Equal(CheckStatus.Fail, linuxForce.Status);

        repo.Probe.IsMacOS = true; // macOS Auto wraps stages in Docker, so a missing CLI fails
        Assert.Equal(CheckStatus.Fail, Find(PreflightChecker.Check(repo.Request(), repo.Probe, getEnvironmentVariable: NoEnv), "docker").Status);

        repo.Probe.IsWindows = true;
        repo.Probe.IsMacOS = false;
        repo.Probe.SetRun("docker", ["--version"], new ProcessProbeResult(true, 0, "Docker version 29.10.1, build c48360f\n", ""));
        repo.Probe.SetRun("docker", ["image", "inspect", GuiSettings.DefaultDockerImage, "--format", "{{.Id}}"],
            new ProcessProbeResult(true, 1, string.Empty, "Cannot connect to the Docker daemon at npipe:////./pipe/dockerDesktopLinuxEngine. Is the docker daemon running?"));
        var daemon = Find(PreflightChecker.Check(repo.Request(), repo.Probe, getEnvironmentVariable: NoEnv), "docker");
        Assert.Equal(CheckStatus.Fail, daemon.Status);
        Assert.Contains("daemon", daemon.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not present", daemon.Detail);
    }

    [Fact]
    public void Docker_ResolvesConfiguredEngine_FromDockerAndEngineEnvironmentVariables()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.SetRun("podman", ["--version"], new ProcessProbeResult(true, 0, "podman version 5.2.0\n", ""));
        repo.Probe.SetRun("podman", ["image", "inspect", GuiSettings.DefaultDockerImage, "--format", "{{.Id}}"],
            new ProcessProbeResult(true, 0, "sha256:abcdef0123456789\n", ""));
        string? Get(string name) => name == "DOCKER" ? "podman" : null;

        var report = PreflightChecker.Check(repo.Request(), repo.Probe, getEnvironmentVariable: Get);

        var docker = Find(report, "docker");
        Assert.Equal(CheckStatus.Ok, docker.Status);
        Assert.Contains("podman", docker.Detail);
        Assert.Equal("podman", PreflightChecker.ResolveContainerEngine(Get));
        Assert.Equal("/usr/bin/podman", PreflightChecker.ResolveContainerEngine(name => name == "STARDEWMAPI_NX_ENGINE" ? "/usr/bin/podman" : null));
        Assert.Equal("docker", PreflightChecker.ResolveContainerEngine(_ => null));
    }

    [Fact]
    public void Output_InsideRepo_FailsForBothOutputKindsAndWorkDir_AndPreflightNeverCreatesDirectories()
    {
        using var temp = new TemporaryDirectory();
        var probe = new SystemProbe();
        var missing = temp.Combine("not-yet-typed", "sub");
        Assert.True(probe.IsWritableDirectory(missing));
        Assert.False(Directory.Exists(temp.Combine("not-yet-typed")));

        var fileAsParent = temp.Combine("afile");
        File.WriteAllText(fileAsParent, "x");
        Assert.False(probe.IsWritableDirectory(Path.Combine(fileAsParent, "sub")));
    }

    [Fact]
    public void JsonSaves_Requested_FailsWithoutCliSupport_AndPassesWithIt()
    {
        using var temp = new TemporaryDirectory();
        var baseline = FakeRepo.Create(temp, FakeRepo.BaselineHelp);

        var unsupported = PreflightChecker.Check(baseline.Request(OutputKind.SdPackage) with { JsonSaves = true }, baseline.Probe);
        var failed = Find(unsupported, "json-saves");
        Assert.Equal(CheckStatus.Fail, failed.Status);
        Assert.Contains("--json-saves", failed.Detail);
        Assert.Contains("Fast JSON saves", failed.Fix);

        var supported = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var ok = PreflightChecker.Check(supported.Request(OutputKind.SdPackage) with { JsonSaves = true }, supported.Probe);
        var jsonSaves = Find(ok, "json-saves");
        Assert.Equal(CheckStatus.Ok, jsonSaves.Status);
        Assert.Contains("SaveSerialization.dll", jsonSaves.Detail);
        Assert.True(ok.Capabilities.SupportsJsonSaves);

        var off = PreflightChecker.Check(supported.Request(OutputKind.SdPackage), supported.Probe);
        Assert.Equal(CheckStatus.Skipped, Find(off, "json-saves").Status);
    }

    [Fact]
    public void Lz4Xnb_Requested_FailsWithoutCliSupport_AndPassesWithIt()
    {
        using var temp = new TemporaryDirectory();
        var baseline = FakeRepo.Create(temp, FakeRepo.BaselineHelp);

        var unsupported = PreflightChecker.Check(baseline.Request(OutputKind.SdPackage) with { Lz4Xnb = true }, baseline.Probe);
        var failed = Find(unsupported, "lz4-xnb");
        Assert.Equal(CheckStatus.Fail, failed.Status);
        Assert.Contains("--lz4-xnb", failed.Detail);
        Assert.Contains("Transcode XNB", failed.Fix);

        var supported = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var ok = PreflightChecker.Check(supported.Request(OutputKind.SdPackage) with { Lz4Xnb = true }, supported.Probe);
        var lz4 = Find(ok, "lz4-xnb");
        Assert.Equal(CheckStatus.Ok, lz4.Status);
        Assert.Contains("stage_package.sh", lz4.Detail);
        Assert.True(ok.Capabilities.SupportsLz4Xnb);

        var off = PreflightChecker.Check(supported.Request(OutputKind.SdPackage), supported.Probe);
        Assert.Equal(CheckStatus.Skipped, Find(off, "lz4-xnb").Status);
        Assert.True(off.Capabilities.SupportsLz4Xnb);
    }

    [Fact]
    public void AotMode_Optimized_FailsWithoutCliSupport_AndPassesWithIt()
    {
        using var temp = new TemporaryDirectory();
        var baseline = FakeRepo.Create(temp, FakeRepo.BaselineHelp);

        var unsupported = PreflightChecker.Check(baseline.Request(OutputKind.SdPackage) with { AotMode = AotMode.Optimized }, baseline.Probe);
        var failed = Find(unsupported, "aot-mode");
        Assert.Equal(CheckStatus.Fail, failed.Status);
        Assert.Contains("--aot-mode", failed.Detail);
        Assert.Contains("Fast", failed.Fix);

        var fast = PreflightChecker.Check(baseline.Request(OutputKind.SdPackage), baseline.Probe);
        Assert.Equal(CheckStatus.Ok, Find(fast, "aot-mode").Status);
        Assert.Contains("standard Mono AOT", Find(fast, "aot-mode").Detail);

        var supported = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var optimized = PreflightChecker.Check(supported.Request(OutputKind.SdPackage) with { AotMode = AotMode.Optimized }, supported.Probe);
        var ok = Find(optimized, "aot-mode");
        Assert.Equal(CheckStatus.Ok, ok.Status);
        Assert.Contains("--llvm --aot-dedup", ok.Detail);
        Assert.Contains("LLVM 19", ok.Detail);
        Assert.True(optimized.Capabilities.SupportsAotMode);

        var hostToolchain = PreflightChecker.Check(supported.Request(OutputKind.SdPackage) with { AotMode = AotMode.Optimized, Docker = DockerMode.Disable }, supported.Probe);
        var host = Find(hostToolchain, "aot-mode");
        Assert.Equal(CheckStatus.Ok, host.Status);
        Assert.Contains("fetch_llvm_aot.sh", host.Detail);

        var customImage = PreflightChecker.Check(supported.Request(OutputKind.SdPackage) with { AotMode = AotMode.Optimized, DockerImage = "custom-image:1" }, supported.Probe);
        Assert.Contains("fetch_llvm_aot.sh", Find(customImage, "aot-mode").Detail);

        supported.Probe.RemoveFile(supported.CliDll);
        var missingCli = PreflightChecker.Check(supported.Request(OutputKind.SdPackage) with { AotMode = AotMode.Optimized }, supported.Probe);
        Assert.Equal(CheckStatus.Skipped, Find(missingCli, "aot-mode").Status);
        Assert.Equal(CheckStatus.Skipped, Find(missingCli, "json-saves").Status);
    }

    [Fact]
    public void NspTitle_InvalidOrEmpty_FailsOnlyForNspOutput()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        var invalid = PreflightChecker.Check(repo.Request(OutputKind.Nsp) with { TitleId = "0100XYZ" }, repo.Probe);
        var check = Find(invalid, "nsp-title");
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("0100XYZ", check.Detail);
        Assert.Contains("0100000000000000-01ffffffffffffff", check.Fix);

        var empty = PreflightChecker.Check(repo.Request(OutputKind.Nsp) with { TitleId = " " }, repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(empty, "nsp-title").Status);
        Assert.Contains("<empty>", Find(empty, "nsp-title").Detail);

        var sd = PreflightChecker.Check(repo.Request(OutputKind.SdPackage) with { TitleId = "0100XYZ" }, repo.Probe);
        Assert.Equal(CheckStatus.Skipped, Find(sd, "nsp-title").Status);
        Assert.False(sd.HasFailures);

        var valid = PreflightChecker.Check(repo.Request(OutputKind.Nsp) with { TitleId = "0x0100AABBCCDD0000" }, repo.Probe);
        Assert.Equal(CheckStatus.Ok, Find(valid, "nsp-title").Status);
        Assert.Contains("0100aabbccdd0000", Find(valid, "nsp-title").Detail);
    }

    [Fact]
    public void ModAot_Full_AndMinimal_AreOk_AndNeverFailForFull()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        var full = Find(PreflightChecker.Check(repo.Request(OutputKind.SdPackage), repo.Probe), "mod-aot");
        Assert.Equal(CheckStatus.Ok, full.Status);
        Assert.Contains("--full-aot-inputs", full.Detail);
        Assert.Null(full.Fix);

        var minimal = Find(PreflightChecker.Check(repo.Request(OutputKind.SdPackage) with { ModAot = ModAotMode.Minimal }, repo.Probe), "mod-aot");
        Assert.Equal(CheckStatus.Ok, minimal.Status);
        Assert.Contains("--minimal-aot-inputs", minimal.Detail);

        var noMods = PreflightChecker.Check(repo.Request(OutputKind.SdPackage) with { ModAot = ModAotMode.Full, ModsDir = string.Empty }, repo.Probe);
        Assert.Equal(CheckStatus.Ok, Find(noMods, "mod-aot").Status);

        // Full is never gated on CLI help text: even a CLI that advertises neither flag stays Ok.
        var bareCli = FakeRepo.Create(temp, "stardewmapi-nx build --no-color");
        var bareFull = PreflightChecker.Check(bareCli.Request(OutputKind.SdPackage) with { ModAot = ModAotMode.Full }, bareCli.Probe);
        var bareCheck = Find(bareFull, "mod-aot");
        Assert.Equal(CheckStatus.Ok, bareCheck.Status);
        Assert.Contains("--full-aot-inputs", bareCheck.Detail);
        Assert.False(bareFull.Capabilities.SupportsFullModAot);
        Assert.False(bareFull.Capabilities.SupportsMinimalModAot);

        repo.Probe.RemoveFile(repo.CliDll);
        Assert.Equal(CheckStatus.Ok, Find(PreflightChecker.Check(repo.Request(OutputKind.SdPackage) with { ModAot = ModAotMode.Full }, repo.Probe), "mod-aot").Status);
    }

    [Fact]
    public void InputsDir_IsCheckedWhenSet()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        var request = repo.Request(OutputKind.SdPackage);
        Assert.Equal(CheckStatus.Skipped, Find(PreflightChecker.Check(request with { InputsDir = "  " }, repo.Probe), "inputs-dir").Status);

        var missing = Find(PreflightChecker.Check(request with { InputsDir = temp.Combine("no-inputs") }, repo.Probe), "inputs-dir");
        Assert.Equal(CheckStatus.Fail, missing.Status);
        Assert.Contains("no-inputs", missing.Detail);
        Assert.Contains("mgruntime", missing.Fix);

        var dir = temp.Combine("link-inputs");
        repo.Probe.AddDirectory(dir);
        var found = Find(PreflightChecker.Check(request with { InputsDir = dir }, repo.Probe), "inputs-dir");
        Assert.Equal(CheckStatus.Ok, found.Status);
        Assert.Contains(dir, found.Detail);
    }

    [Fact]
    public void RequiredFolders_FlipFromFailToOk_WhenSelected_AndBack()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var settings = new GuiSettings
        {
            RepoRoot = repo.Root,
            GameDir = string.Empty,
            ModsDir = string.Empty,
            KeysFile = repo.KeysFile,
            OutputDir = string.Empty,
            WorkDir = repo.WorkDir,
            IconPath = string.Empty,
            OutputKind = OutputKind.Nsp,
            Docker = DockerMode.Auto,
            DockerImage = GuiSettings.DefaultDockerImage,
            GenerateContentReaders = true,
            ModAot = ModAotMode.Minimal,
            AotMode = AotMode.Fast,
            TitleId = GuiSettings.DefaultTitleId,
        };

        var empty = PreflightChecker.Check(PreflightRequest.FromSettings(settings), repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(empty, "game").Status);
        Assert.Equal(CheckStatus.Fail, Find(empty, "output").Status);
        Assert.True(empty.HasFailures);

        settings.GameDir = repo.GameDir;
        settings.OutputDir = repo.OutputDir;
        var selected = PreflightChecker.Check(PreflightRequest.FromSettings(settings), repo.Probe);
        Assert.Equal(CheckStatus.Ok, Find(selected, "game").Status);
        Assert.Equal(CheckStatus.Ok, Find(selected, "output").Status);
        Assert.False(selected.HasFailures);

        settings.GameDir = string.Empty;
        settings.OutputDir = string.Empty;
        var cleared = PreflightChecker.Check(PreflightRequest.FromSettings(settings), repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(cleared, "game").Status);
        Assert.Equal(CheckStatus.Fail, Find(cleared, "output").Status);
    }

    [Fact]
    public void Icon_WrongSizeOrNotJpeg_Fails()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var smallIcon = temp.Combine("small.jpg");
        repo.Probe.AddBytes(smallIcon, TestIcons.Jpeg(128, 128));

        var wrongSize = PreflightChecker.Check(repo.Request() with { IconPath = smallIcon }, repo.Probe);
        var icon = Find(wrongSize, "icon");
        Assert.Equal(CheckStatus.Fail, icon.Status);
        Assert.Contains("128x128", icon.Detail);

        var fakeIcon = temp.Combine("not.jpg");
        repo.Probe.AddBytes(fakeIcon, "not a jpeg"u8.ToArray());
        var notJpeg = PreflightChecker.Check(repo.Request() with { IconPath = fakeIcon }, repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(notJpeg, "icon").Status);
        Assert.Contains("not a valid JPEG", Find(notJpeg, "icon").Detail);

        var missingIcon = PreflightChecker.Check(repo.Request() with { IconPath = temp.Combine("missing.jpg") }, repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(missingIcon, "icon").Status);
    }

    [Fact]
    public void Output_UnwritableOrMissingOrInsideRepo()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        var empty = PreflightChecker.Check(repo.Request() with { OutputDir = string.Empty }, repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(empty, "output").Status);

        repo.Probe.MarkUnwritable(repo.OutputDir);
        var unwritable = PreflightChecker.Check(repo.Request(), repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(unwritable, "output").Status);
        Assert.Contains("Not writable", Find(unwritable, "output").Detail);

        var second = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var insideRepo = temp.Combine("repo", "dist-out");
        var nspInside = PreflightChecker.Check(second.Request(OutputKind.Nsp) with { OutputDir = insideRepo }, second.Probe);
        var nspOutput = Find(nspInside, "output");
        Assert.Equal(CheckStatus.Fail, nspOutput.Status);
        Assert.Contains("inside the repository", nspOutput.Detail);
        Assert.Contains("outside the repository", nspOutput.Fix);

        var sdInside = PreflightChecker.Check(second.Request(OutputKind.SdPackage) with { OutputDir = insideRepo }, second.Probe);
        Assert.Equal(CheckStatus.Fail, Find(sdInside, "output").Status);
        Assert.Contains("inside the repository", Find(sdInside, "output").Detail);

        var workInside = temp.Combine("repo", "work-inside");
        var workIn = PreflightChecker.Check(second.Request(OutputKind.SdPackage) with { WorkDir = workInside }, second.Probe);
        Assert.Equal(CheckStatus.Fail, Find(workIn, "output").Status);
        Assert.Contains("inside the repository", Find(workIn, "output").Detail);
        Assert.Contains("work", Find(workIn, "output").Detail);
        Assert.True(workIn.HasFailures);
    }

    [Fact]
    public void DotNet_MissingOrNo11Runtime_Fails()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        repo.Probe.SetRun("dotnet", ["--list-runtimes"], new ProcessProbeResult(true, 0, "Microsoft.NETCore.App 10.0.12 [x]\n", ""));
        Assert.Equal(CheckStatus.Fail, Find(PreflightChecker.Check(repo.Request(), repo.Probe), "dotnet").Status);

        repo.Probe.SetRun("dotnet", ["--list-runtimes"], ProcessProbeResult.NotFound);
        var missing = Find(PreflightChecker.Check(repo.Request(), repo.Probe), "dotnet");
        Assert.Equal(CheckStatus.Fail, missing.Status);
        Assert.Contains(".NET 11 SDK", missing.Fix);
    }

    [Fact]
    public void Cli_MissingOrConfiguredMissing_Fails_AndNspSupportIsSkipped()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveFile(repo.CliDll);

        var missing = PreflightChecker.Check(repo.Request(), repo.Probe);
        var cli = Find(missing, "cli");
        Assert.Equal(CheckStatus.Fail, cli.Status);
        Assert.Contains("StardewMAPI.Nx.Cli.csproj", cli.Fix);
        Assert.Equal(CheckStatus.Skipped, Find(missing, "nsp-support").Status);
        Assert.Equal(CheckStatus.Skipped, Find(missing, "content-root").Status);
        Assert.Null(missing.CliDll);

        var configured = PreflightChecker.Check(repo.Request() with { CliDll = "custom\\missing.dll" }, repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(configured, "cli").Status);
        Assert.Contains("Configured CLI DLL was not found", Find(configured, "cli").Detail);
    }

    [Fact]
    public void Cli_HelpProbeFailure_IsWarnWithCapabilitiesUnavailable()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.SetRun("dotnet", [repo.CliDll, "build", "--help"], ProcessProbeResult.NotFound);

        var report = PreflightChecker.Check(repo.Request(OutputKind.SdPackage), repo.Probe);

        Assert.Equal(CheckStatus.Warn, Find(report, "cli").Status);
        Assert.Equal(CliCapabilities.None, report.Capabilities);
        Assert.Equal(CheckStatus.Skipped, Find(report, "content-root").Status);
    }

    [Fact]
    public void Cli_NspWithoutOptionalFlags_WarnsAboutMissingFlags()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, "stardewmapi-nx build --nsp --keys <path> --no-color");
        repo.Probe.SetRun("dotnet", [repo.CliDll, "build", "--help"], new ProcessProbeResult(true, 0, "stardewmapi-nx build --nsp --keys <path> --no-color", ""));

        var report = PreflightChecker.Check(repo.Request(), repo.Probe);

        var nsp = Find(report, "nsp-support");
        Assert.Equal(CheckStatus.Warn, nsp.Status);
        Assert.Contains("--title-id", nsp.Detail);
        Assert.Contains("--icon", nsp.Detail);
        Assert.DoesNotContain("--keys", nsp.Detail);
        Assert.DoesNotContain("--author", nsp.Detail);
        Assert.False(report.HasFailures);
    }

    [Fact]
    public void ContentRoot_ValueReportedWhenCliSupportsIt()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        var report = PreflightChecker.Check(repo.Request() with { ContentRoot = "romfs:/Content" }, repo.Probe);

        var contentRoot = Find(report, "content-root");
        Assert.Equal(CheckStatus.Ok, contentRoot.Status);
        Assert.Contains("romfs:/Content", contentRoot.Detail);
    }

    [Fact]
    public void Repo_NotFound_Fails_AndMissingScriptsFail()
    {
        using var temp = new TemporaryDirectory();
        var probe = new FakeProbe();
        var request = new PreflightRequest
        {
            RepoRoot = temp.Combine("not-a-repo"),
            OutputDir = temp.Combine("out"),
        };

        var report = PreflightChecker.Check(request, probe, environmentRepoRoot: null);
        var repo = Find(report, "repo");
        Assert.Equal(CheckStatus.Fail, repo.Status);
        Assert.Contains("not a StardewMAPI-nx checkout", repo.Detail);
        Assert.Null(report.RepoRoot);

        var fake = FakeRepo.Create(temp, FakeRepo.NspHelp);
        fake.Probe.RemoveFile(Path.Combine(fake.Root, "scripts", "stage_link.sh"));
        var missingScript = Find(PreflightChecker.Check(fake.Request(), fake.Probe), "repo");
        Assert.Equal(CheckStatus.Fail, missingScript.Status);
        Assert.Contains("stage_link.sh", missingScript.Detail);
    }

    [Fact]
    public void Repo_BadOverrideWithAutoDetectedRepo_WarnsAndUsesTheDetectedRepo()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var badOverride = temp.Combine("not-a-repo");

        var report = PreflightChecker.Check(repo.Request(OutputKind.SdPackage) with { RepoRoot = badOverride }, repo.Probe, environmentRepoRoot: repo.Root);

        var check = Find(report, "repo");
        Assert.Equal(CheckStatus.Warn, check.Status);
        Assert.Contains("not a StardewMAPI-nx checkout", check.Detail);
        Assert.Contains("auto-detected repo", check.Detail);
        Assert.Equal(Path.GetFullPath(repo.Root), report.RepoRoot);
        Assert.NotNull(report.CliDll);

        var trailingSeparator = repo.Request(OutputKind.SdPackage) with { RepoRoot = repo.Root + Path.DirectorySeparatorChar };
        var ok = PreflightChecker.Check(trailingSeparator, repo.Probe, environmentRepoRoot: repo.Root);
        Assert.Equal(CheckStatus.Ok, Find(ok, "repo").Status);
    }

    [Fact]
    public void BuildTools_MissingToolFails_AndOptionalToolsFollowToggles()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveFile(Path.Combine(repo.Root, "src", "StardewMAPI.Nx.Baking", "Cli", "bin", "Release", "net11.0", "stardewmapi-nx-baking.dll"));

        var withMods = PreflightChecker.Check(repo.Request(), repo.Probe);
        var tools = Find(withMods, "tools");
        Assert.Equal(CheckStatus.Fail, tools.Status);
        Assert.Contains("Baking", tools.Detail);

        var contentReadersOff = PreflightChecker.Check(repo.Request() with { GenerateContentReaders = false }, repo.Probe);
        Assert.DoesNotContain("ContentReaders", Find(contentReadersOff, "tools").Detail);

        // SaveJson (stardewmapi-nx-save-json) is only required when the JSON save option is enabled.
        var jsonSavesOff = PreflightChecker.Check(repo.Request() with { JsonSaves = false }, repo.Probe);
        Assert.DoesNotContain("SaveJson", Find(jsonSavesOff, "tools").Detail);

        repo.Probe.RemoveFile(Path.Combine(repo.Root, "src", "StardewMAPI.Nx.SaveSerialization", "Cli", "bin", "Release", "net11.0", "stardewmapi-nx-save-json.dll"));
        var jsonSavesOn = PreflightChecker.Check(repo.Request() with { JsonSaves = true }, repo.Probe);
        Assert.Equal(CheckStatus.Fail, Find(jsonSavesOn, "tools").Status);
        Assert.Contains("SaveJson", Find(jsonSavesOn, "tools").Detail);
    }

    [Fact]
    public void CompatMonogameMissing_Warns()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveFile(Path.Combine(repo.Root, "native", "monogame-compat", "out", "MonoGame.Framework.dll"));

        var report = PreflightChecker.Check(repo.Request(), repo.Probe);

        Assert.Equal(CheckStatus.Warn, Find(report, "monogame-compat").Status);
        Assert.False(report.HasFailures);
    }

    [Fact]
    public void FromSettings_MapsFields()
    {
        var settings = GuiSettings.CreateDefault();
        settings.GameDir = " C:\\game ";
        settings.OutputKind = OutputKind.SdPackage;
        settings.JsonSaves = true;
        settings.Lz4Xnb = true;
        settings.AotMode = AotMode.Optimized;
        settings.ModAot = ModAotMode.Minimal;
        settings.TitleId = " 0100535444570000 ";
        settings.InputsDir = " C:\\inputs ";
        settings.DockerImage = " ";

        var request = PreflightRequest.FromSettings(settings, "C:\\repo");
        Assert.Equal("C:\\repo", request.RepoRoot);
        Assert.Equal("C:\\game", request.GameDir);
        Assert.Equal(OutputKind.SdPackage, request.OutputKind);
        Assert.True(request.JsonSaves);
        Assert.True(request.Lz4Xnb);
        Assert.Equal(AotMode.Optimized, request.AotMode);
        Assert.Equal(ModAotMode.Minimal, request.ModAot);
        Assert.Equal("0100535444570000", request.TitleId);
        Assert.Equal("C:\\inputs", request.InputsDir);
        Assert.Equal(GuiSettings.DefaultDockerImage, request.DockerImage);
        Assert.Equal(GuiSettings.DefaultWorkDir(), request.WorkDir);
    }

    [Fact]
    public void RepoRelativePaths_UseCurrentPlatformSeparators()
    {
        var repo = Path.Combine(Path.GetTempPath(), "StardewMAPI-nx-repo-test");

        Assert.Equal(
            Path.Combine(repo, "external", "Switch-Smapi", "upstream", "SMAPI", "src", "SMAPI", "bin", "Release", "StardewModdingAPI.dll"),
            PreflightChecker.SmapiPath(repo));
        Assert.Equal(
            Path.Combine(repo, "native", "monogame-compat", "out", "MonoGame.Framework.dll"),
            PreflightChecker.CompatMonogamePath(repo));
        Assert.Equal(
            Path.Combine(repo, "scripts", "nsp", "npdm.json"),
            PreflightChecker.NpdmPath(repo));
        Assert.Equal(Path.Combine("scripts", "nsp", "icon-256.jpg"), PreflightChecker.DefaultIconRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal("scripts/nsp/icon-256.jpg", PreflightChecker.DefaultIconRelativePath);
    }

    [Fact]
    public void Repo_MissingModeRequiredStageScript_Fails()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveFile(Path.Combine(repo.Root, "scripts", "stage_nsp.sh"));

        var nsp = PreflightChecker.Check(repo.Request(OutputKind.Nsp), repo.Probe);
        var nspRepo = Find(nsp, "repo");
        Assert.Equal(CheckStatus.Fail, nspRepo.Status);
        Assert.Contains("stage_nsp.sh", nspRepo.Detail);
        Assert.True(nsp.HasFailures);

        var sd = PreflightChecker.Check(repo.Request(OutputKind.SdPackage), repo.Probe);
        Assert.Equal(CheckStatus.Warn, Find(sd, "repo").Status);

        repo.Probe.RemoveFile(Path.Combine(repo.Root, "scripts", "stage_bake.sh"));
        var sdWithMods = PreflightChecker.Check(repo.Request(OutputKind.SdPackage), repo.Probe);
        var bake = Find(sdWithMods, "repo");
        Assert.Equal(CheckStatus.Fail, bake.Status);
        Assert.Contains("stage_bake.sh", bake.Detail);

        var sdNoMods = PreflightChecker.Check(repo.Request(OutputKind.SdPackage) with { ModsDir = string.Empty }, repo.Probe);
        Assert.Equal(CheckStatus.Warn, Find(sdNoMods, "repo").Status);
        Assert.Contains("optional", Find(sdNoMods, "repo").Detail);
    }

    [Fact]
    public void DotNet_RuntimeWithoutSdk_WarnsMentioningSdk()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.SetRun("dotnet", ["--list-sdks"], new ProcessProbeResult(true, 0, string.Empty, ""));

        var dotnet = Find(PreflightChecker.Check(repo.Request(), repo.Probe), "dotnet");
        Assert.Equal(CheckStatus.Warn, dotnet.Status);
        Assert.Contains("SDK", dotnet.Detail);
    }

    [Fact]
    public void Cli_ProbeFailure_DoesNotCascadeIntoFalseUnsupportedFlagFailures()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.SetRun("dotnet", [repo.CliDll, "build", "--help"], ProcessProbeResult.NotFound);

        var request = repo.Request(OutputKind.Nsp) with { JsonSaves = true, Lz4Xnb = true, AotMode = AotMode.Optimized };
        var report = PreflightChecker.Check(request, repo.Probe);

        Assert.Equal(CheckStatus.Warn, Find(report, "cli").Status);
        Assert.Equal(CheckStatus.Skipped, Find(report, "nsp-support").Status);
        Assert.DoesNotContain("does not list --nsp", Find(report, "nsp-support").Detail);
        Assert.Equal(CheckStatus.Skipped, Find(report, "json-saves").Status);
        Assert.DoesNotContain("does not list --json-saves", Find(report, "json-saves").Detail);
        Assert.Equal(CheckStatus.Skipped, Find(report, "lz4-xnb").Status);
        Assert.Equal(CheckStatus.Skipped, Find(report, "aot-mode").Status);
        Assert.Equal(CheckStatus.Skipped, Find(report, "perf-logging").Status);
        Assert.False(report.HasFailures);
    }

    [Fact]
    public void PerfLogging_LegacyCliWithoutFlag_WarnsAndSupportedCliIsOk()
    {
        using var temp = new TemporaryDirectory();
        var legacy = FakeRepo.Create(temp, "stardewmapi-nx build --no-color");
        var warn = Find(PreflightChecker.Check(legacy.Request(OutputKind.SdPackage), legacy.Probe), "perf-logging");
        Assert.Equal(CheckStatus.Warn, warn.Status);
        Assert.Contains("--no-perf-logging", warn.Detail);

        var supported = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var ok = Find(PreflightChecker.Check(supported.Request(OutputKind.SdPackage), supported.Probe), "perf-logging");
        Assert.Equal(CheckStatus.Ok, ok.Status);
        Assert.Contains("--no-perf-logging", ok.Detail);
    }

    [Fact]
    public void Preflight_NormalizesQuotedAndRelativePaths()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var relativeMods = Path.Combine(repo.Root, "mods");
        repo.Probe.AddDirectory(relativeMods);
        repo.Probe.AddDirectory(Path.Combine(relativeMods, "MyMod"));
        repo.Probe.AddFile(Path.Combine(relativeMods, "MyMod", "manifest.json"), "{}");

        var request = repo.Request(OutputKind.Nsp) with
        {
            GameDir = "\"" + repo.GameDir + "\"",
            ModsDir = "mods",
            KeysFile = "\"" + repo.KeysFile + "\"",
        };
        var report = PreflightChecker.Check(request, repo.Probe);
        Assert.Equal(CheckStatus.Ok, Find(report, "game").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "mods").Status);
        Assert.Equal(CheckStatus.Ok, Find(report, "keys").Status);
    }

    [Fact]
    public void Smapi_EmptyModsFolder_DoesNotRequireSmapi()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveFile(Path.Combine(repo.ModsDir, "MyMod", "manifest.json"));
        repo.Probe.RemoveFile(PreflightChecker.SmapiPath(repo.Root));

        var report = PreflightChecker.Check(repo.Request(), repo.Probe);
        Assert.NotEqual(CheckStatus.Fail, Find(report, "smapi").Status);
        Assert.Contains("only needed when a mods folder", Find(report, "smapi").Detail);
        Assert.False(report.HasFailures);
    }

    [Fact]
    public void MissingCli_FixHintsUsePlatformIndependentSlashes()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveFile(repo.CliDll);

        var report = PreflightChecker.Check(repo.Request(), repo.Probe);
        var cli = Find(report, "cli");
        Assert.Equal(CheckStatus.Fail, cli.Status);
        Assert.DoesNotContain("\\", cli.Fix ?? string.Empty);
        Assert.DoesNotContain("\\", cli.Detail);
        Assert.DoesNotContain("\\", CliLocator.BuildCliHint);
    }

    [Fact]
    public void ValidateBuildInputs_ReportsMissingInvalidAndInsideRepoInputs()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        BuildRequest Make() => new()
        {
            RepoRoot = repo.Root,
            GameDir = repo.GameDir,
            ModsDir = repo.ModsDir,
            KeysFile = repo.KeysFile,
            OutputDir = repo.OutputDir,
            WorkDir = repo.WorkDir,
            IconPath = string.Empty,
            OutputKind = OutputKind.Nsp,
        };

        Assert.Empty(PreflightChecker.ValidateBuildInputs(Make(), repo.Root, repo.Probe));

        var missingGame = PreflightChecker.ValidateBuildInputs(Make() with { GameDir = temp.Combine("no-game") }, repo.Root, repo.Probe);
        Assert.Contains(missingGame, error => error.Contains("Game folder", StringComparison.Ordinal));

        var missingMods = PreflightChecker.ValidateBuildInputs(Make() with { ModsDir = temp.Combine("no-mods") }, repo.Root, repo.Probe);
        Assert.Contains(missingMods, error => error.Contains("Mods folder", StringComparison.Ordinal));

        var missingKeys = PreflightChecker.ValidateBuildInputs(Make() with { KeysFile = temp.Combine("missing.keys") }, repo.Root, repo.Probe);
        Assert.Contains(missingKeys, error => error.Contains("prod.keys", StringComparison.Ordinal));

        var badIcon = PreflightChecker.ValidateBuildInputs(Make() with { IconPath = temp.Combine("missing.jpg") }, repo.Root, repo.Probe);
        Assert.Contains(badIcon, error => error.Contains("icon", StringComparison.OrdinalIgnoreCase));

        var insideRepo = PreflightChecker.ValidateBuildInputs(Make() with { OutputDir = Path.Combine(repo.Root, "dist") }, repo.Root, repo.Probe);
        Assert.Contains(insideRepo, error => error.Contains("inside the repository", StringComparison.Ordinal));

        repo.Probe.MarkUnwritable(repo.OutputDir);
        var unwritable = PreflightChecker.ValidateBuildInputs(Make(), repo.Root, repo.Probe);
        Assert.Contains(unwritable, error => error.Contains("Not writable", StringComparison.Ordinal));

        // Repo/stage-script, link inputs and content-root checks are part of the GUI build gate too.
        var missingInputs = PreflightChecker.ValidateBuildInputs(Make() with { InputsDir = temp.Combine("no-inputs") }, repo.Root, repo.Probe);
        Assert.Contains(missingInputs, error => error.Contains("Link inputs folder", StringComparison.Ordinal));

        var badContentRoot = PreflightChecker.ValidateBuildInputs(Make() with { ContentRoot = "romfs:/bad root" }, repo.Root, repo.Probe);
        Assert.Contains(badContentRoot, error => error.Contains("content-root", StringComparison.OrdinalIgnoreCase));

        var noRepo = PreflightChecker.ValidateBuildInputs(Make() with { OutputKind = OutputKind.SdPackage }, resolvedRepoRoot: null, repo.Probe);
        Assert.Contains(noRepo, error => error.Contains("Repository", StringComparison.OrdinalIgnoreCase));

        repo.Probe.RemoveFile(Path.Combine(repo.Root, "scripts", "stage_nsp.sh"));
        var missingStageScript = PreflightChecker.ValidateBuildInputs(Make(), repo.Root, repo.Probe);
        Assert.Contains(missingStageScript, error => error.Contains("stage_nsp.sh", StringComparison.Ordinal));

        repo.Probe.AddFile(Path.Combine(repo.Root, "scripts", "stage_nsp.sh"));
        repo.Probe.RemoveFile(Path.Combine(repo.Root, "scripts", "stage_bake.sh"));
        Assert.Contains(PreflightChecker.ValidateBuildInputs(Make(), repo.Root, repo.Probe), error => error.Contains("stage_bake.sh", StringComparison.Ordinal));
    }

    [Fact]
    public void Mods_NestedManifestCountsAsModsPresent_AndEmptyFolderDoesNot()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        repo.Probe.RemoveFile(Path.Combine(repo.ModsDir, "MyMod", "manifest.json"));
        repo.Probe.AddDirectory(Path.Combine(repo.ModsDir, "Group"));
        repo.Probe.AddDirectory(Path.Combine(repo.ModsDir, "Group", "GroupedMod"));
        repo.Probe.AddFile(Path.Combine(repo.ModsDir, "Group", "GroupedMod", "manifest.json"), "{}");

        var grouped = PreflightChecker.Check(repo.Request(), repo.Probe);
        Assert.Equal(CheckStatus.Ok, Find(grouped, "smapi").Status);
        Assert.Contains("Full mod AOT inputs", Find(grouped, "mod-aot").Detail);
        Assert.True(ModScanner.HasAnyMod(repo.ModsDir, repo.Probe));

        repo.Probe.RemoveFile(Path.Combine(repo.ModsDir, "Group", "GroupedMod", "manifest.json"));
        repo.Probe.RemoveFile(Path.Combine(repo.ModsDir, "MyMod"));
        repo.Probe.RemoveFile(PreflightChecker.SmapiPath(repo.Root));
        var empty = PreflightChecker.Check(repo.Request(), repo.Probe);
        Assert.Equal(CheckStatus.Warn, Find(empty, "smapi").Status);
        Assert.Contains("No mods found", Find(empty, "mod-aot").Detail);
        Assert.False(ModScanner.HasAnyMod(repo.ModsDir, repo.Probe));
    }
}
