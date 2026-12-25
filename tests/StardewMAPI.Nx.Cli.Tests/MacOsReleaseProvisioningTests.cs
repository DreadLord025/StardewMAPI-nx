using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class MacOsReleaseProvisioningTests
{
    private const string MacHome = "/Users/alice";

    private static string Posix(string path) => Path.GetFullPath(path).Replace('\\', '/');

    private static byte[] BuildZip(params (string Name, string Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        return buffer.ToArray();
    }

    private static ProvisionToolPaths MacTools() => ProvisionPaths.ResolveToolPaths(isMacOS: true, isWindows: false, MacHome, null, null);

    private static MacOsProvisionContext MacContext(string? runtimeRoot, Dictionary<string, string?>? env = null, ProvisionToolPaths? paths = null)
    {
        env ??= new Dictionary<string, string?>(StringComparer.Ordinal);
        return new MacOsProvisionContext
        {
            IsMacOS = true,
            IsWindows = false,
            Arch = "arm64",
            Paths = paths ?? MacTools(),
            RuntimeRoot = runtimeRoot,
            HomeDirectory = MacHome,
            GetEnvironmentVariable = name => env.TryGetValue(name, out var value) ? value : null,
            SetEnvironmentVariable = (name, value) => env[name] = value,
        };
    }

    private static string CreateCompleteRuntime(TemporaryDirectory temp)
    {
        var root = temp.CreateDirectory("runtime");
        foreach (var relative in new[]
                 {
                     "scripts/stage_prepare.sh",
                     "scripts/stage_patch.sh",
                     "scripts/stage_aot.sh",
                     "scripts/stage_link.sh",
                     "scripts/stage_package.sh",
                     "scripts/docker/build_release_sdk_image.sh",
                     "native/monogame-compat/out/MonoGame.Framework.dll",
                     "external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll",
                 })
        {
            temp.CreateFile($"runtime/{relative}", "fake");
        }

        temp.CreateDirectory("runtime/inputs/mgruntime");
        return root;
    }

    // --- runtime cache root + payload extraction ------------------------------------------------

    [Fact]
    public void RuntimeCacheRoot_MacOS_UsesLibraryApplicationSupport()
    {
        var root = UserDataPaths.ResolveRuntimeCacheRoot(isMacOS: true, isWindows: false, MacHome, localApplicationData: null, xdgDataHome: null);

        Assert.Equal(Posix("/Users/alice/Library/Application Support/StardewMAPI-nx/runtime"), Posix(root));
    }

    [Fact]
    public void RuntimeCacheRoot_WindowsAndLinux_ArePortablePerUser()
    {
        if (OperatingSystem.IsWindows())
        {
            var windows = UserDataPaths.ResolveRuntimeCacheRoot(isMacOS: false, isWindows: true, @"C:\Users\alice", @"C:\Users\alice\AppData\Local", xdgDataHome: null);
            Assert.Equal(@"C:\Users\alice\AppData\Local\StardewMAPI-nx\runtime", windows);
        }

        var linuxDefault = UserDataPaths.ResolveRuntimeCacheRoot(isMacOS: false, isWindows: false, "/home/alice", null, xdgDataHome: null);
        Assert.Equal(Posix("/home/alice/.local/share/StardewMAPI-nx/runtime"), Posix(linuxDefault));

        var linuxXdg = UserDataPaths.ResolveRuntimeCacheRoot(isMacOS: false, isWindows: false, "/home/alice", null, xdgDataHome: "/xdg/data");
        Assert.Equal(Posix("/xdg/data/StardewMAPI-nx/runtime"), Posix(linuxXdg));
    }

    [Fact]
    public void ToolPaths_MacOS_UseLibraryApplicationSupportToolsAndDownloads()
    {
        var paths = MacTools();

        Assert.Equal(Posix("/Users/alice/Library/Application Support/StardewMAPI-nx"), Posix(paths.SupportRoot));
        Assert.Equal(Posix("/Users/alice/Library/Application Support/StardewMAPI-nx/tools"), Posix(paths.ToolsRoot));
        Assert.Equal(Posix("/Users/alice/Library/Application Support/StardewMAPI-nx/tools/dotnet"), Posix(paths.DotnetRoot));
        Assert.Equal(Posix("/Users/alice/Library/Application Support/StardewMAPI-nx/tools/python"), Posix(paths.PythonRoot));
        Assert.Equal(Posix("/Users/alice/Library/Application Support/StardewMAPI-nx/downloads"), Posix(paths.DownloadsRoot));
    }

    [Fact]
    public void ToolPaths_Linux_UsesXdgDataHomeWithHomeFallback()
    {
        var fallback = ProvisionPaths.ResolveToolPaths(isMacOS: false, isWindows: false, "/home/alice", null, xdgDataHome: null);
        Assert.Equal(Posix("/home/alice/.local/share/StardewMAPI-nx/tools"), Posix(fallback.ToolsRoot));

        var xdg = ProvisionPaths.ResolveSupportRoot(isMacOS: false, isWindows: false, "/home/alice", null, xdgDataHome: "/xdg/data");
        Assert.Equal(Posix("/xdg/data/StardewMAPI-nx"), Posix(xdg));

        if (OperatingSystem.IsWindows())
        {
            var windows = ProvisionPaths.ResolveToolPaths(isMacOS: false, isWindows: true, @"C:\Users\alice", @"C:\Users\alice\AppData\Local", null);
            Assert.Equal(@"C:\Users\alice\AppData\Local\StardewMAPI-nx\tools", windows.ToolsRoot);
        }
    }

    [Fact]
    public void EnsureExtracted_ExtractsReusesMarkerAndHashDirectory()
    {
        using var temp = new TemporaryDirectory();
        var bytes = BuildZip(
            ("scripts/stage_prepare.sh", "#!/usr/bin/env bash\necho prepare\n"),
            ("native/monogame-compat/out/MonoGame.Framework.dll", "dll"),
            ("empty/", string.Empty));
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));

        var lines = new List<string>();
        var cacheRoot = temp.CreateDirectory("runtime");
        var extracted = EmbeddedRuntime.EnsureExtracted(new MemoryStream(bytes), cacheRoot, lines.Add);

        Assert.Equal(Path.Combine(cacheRoot, hash[..12]), extracted);
        Assert.True(File.Exists(Path.Combine(extracted, EmbeddedRuntime.MarkerFileName)));
        Assert.Equal(hash + "\n", File.ReadAllText(Path.Combine(extracted, EmbeddedRuntime.MarkerFileName)));
        Assert.Equal("dll", File.ReadAllText(Path.Combine(extracted, "native", "monogame-compat", "out", "MonoGame.Framework.dll")));
        Assert.True(Directory.Exists(Path.Combine(extracted, "empty")));
        Assert.Contains(lines, line => line.Contains("extracted payload to", StringComparison.Ordinal));

        lines.Clear();
        var reused = EmbeddedRuntime.EnsureExtracted(new MemoryStream(bytes), cacheRoot, lines.Add);

        Assert.Equal(extracted, reused);
        Assert.Contains(lines, line => line.Contains("reusing extracted payload", StringComparison.Ordinal));
        Assert.Single(Directory.GetDirectories(cacheRoot));
        Assert.Empty(Directory.GetFiles(cacheRoot, "*.tmp-*"));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("scripts/../../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("/etc/evil.txt")]
    [InlineData("scripts/..\\..\\evil.txt")]
    public void EnsureExtracted_RejectsPathTraversalAndCleansUp(string entryName)
    {
        using var temp = new TemporaryDirectory();
        var bytes = BuildZip((entryName, "evil"));
        var cacheRoot = temp.CreateDirectory("runtime");

        Assert.Throws<InvalidDataException>(() => EmbeddedRuntime.EnsureExtracted(new MemoryStream(bytes), cacheRoot, null));

        Assert.Empty(Directory.GetFileSystemEntries(cacheRoot));
        Assert.False(File.Exists(Path.Combine(temp.Path, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "evil.txt")));
    }

    [Fact]
    public void EnsureExtracted_ReplacesDirectoryWithoutMarker()
    {
        using var temp = new TemporaryDirectory();
        var bytes = BuildZip(("scripts/a.sh", "a"));
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var cacheRoot = temp.CreateDirectory("runtime");
        var stale = Directory.CreateDirectory(Path.Combine(cacheRoot, hash[..12])).FullName;
        File.WriteAllText(Path.Combine(stale, "stale.txt"), "stale");

        var extracted = EmbeddedRuntime.EnsureExtracted(new MemoryStream(bytes), cacheRoot, null);

        Assert.Equal(stale, extracted);
        Assert.False(File.Exists(Path.Combine(extracted, "stale.txt")));
        Assert.True(File.Exists(Path.Combine(extracted, EmbeddedRuntime.MarkerFileName)));
    }

    [Fact]
    public void EnsureExtracted_EmptyPayload_Throws()
    {
        using var temp = new TemporaryDirectory();

        Assert.Throws<InvalidDataException>(() => EmbeddedRuntime.EnsureExtracted(new MemoryStream(), temp.CreateDirectory("runtime"), null));
    }

    [Fact]
    public void ShouldBootstrap_SkipsHelpAndVersion_AllowsCommands()
    {
        Assert.False(RuntimeBootstrap.ShouldBootstrap([]));
        Assert.False(RuntimeBootstrap.ShouldBootstrap(["help"]));
        Assert.False(RuntimeBootstrap.ShouldBootstrap(["help", "doctor"]));
        Assert.False(RuntimeBootstrap.ShouldBootstrap(["--help"]));
        Assert.False(RuntimeBootstrap.ShouldBootstrap(["version"]));
        Assert.False(RuntimeBootstrap.ShouldBootstrap(["doctor", "--help"]));
        Assert.False(RuntimeBootstrap.ShouldBootstrap(["--version"]));
        Assert.True(RuntimeBootstrap.ShouldBootstrap(["doctor"]));
        Assert.True(RuntimeBootstrap.ShouldBootstrap(["build", "--game-dir", "/game"]));
        Assert.True(RuntimeBootstrap.ShouldBootstrap(["provision"]));
    }

    [Fact]
    public async Task ExtractRuntime_HiddenArgument_ExitCodes()
    {
        var missingArgument = await CliRunner.RunAsync("--extract-runtime");
        Assert.Equal(2, missingArgument.ExitCode);
        Assert.Contains("--extract-runtime requires a target directory", missingArgument.StdErr);

        using var temp = new TemporaryDirectory();
        var noPayload = await CliRunner.RunAsync("--extract-runtime", temp.Path);
        Assert.Equal(2, noPayload.ExitCode);
        Assert.Contains("no embedded runtime payload", noPayload.StdErr);
        Assert.Empty(Directory.GetFileSystemEntries(temp.Path));
    }

    [Fact]
    public void HasEmbeddedPayload_RegularBuild_IsFalse()
    {
        var assembly = typeof(CliApplication).Assembly;
        Assert.False(EmbeddedRuntime.HasPayload(assembly));
        Assert.Null(EmbeddedRuntime.OpenPayload(assembly));
        Assert.True(RuntimeBootstrap.EnsureEmbeddedRuntime(assembly, TextWriter.Null, out var error));
        Assert.Equal(string.Empty, error);
        Assert.False(RuntimeBootstrap.TryHandleExtractRuntime(["doctor"], assembly, TextWriter.Null, TextWriter.Null, out _));
    }

    // --- provisioning planning ----------------------------------------------------------------

    [Fact]
    public void Plan_MacOSMissingEverything_DescribesPortableInstallsAndManualSteps()
    {
        using var temp = new TemporaryDirectory();
        temp.CreateFile("scripts/docker/build_release_sdk_image.sh", "#!/usr/bin/env bash\n");
        var ctx = MacContext(runtimeRoot: temp.Path);
        var plan = MacOsProvisionPlanner.BuildPlan(new MacOsProvisionProbe(), ctx);

        Assert.Equal(["dotnet-sdk", "python", "container-runtime", "toolchain-image", "runtime-files"], plan.Select(static step => step.Id));

        var dotnet = plan[0];
        Assert.Equal(MacOsProvisionStepKind.PortableArchive, dotnet.Kind);
        Assert.Equal("https://builds.dotnet.microsoft.com/dotnet/Sdk/11.0.101/dotnet-sdk-11.0.101-osx-arm64.tar.gz", dotnet.DownloadUrl);
        Assert.Equal(128, dotnet.ExpectedHash!.Length);
        Assert.Equal("SHA-512", dotnet.HashAlgorithm);
        Assert.Equal(Posix("/Users/alice/Library/Application Support/StardewMAPI-nx/tools/dotnet"), Posix(dotnet.TargetDir!));
        Assert.Equal("dotnet", dotnet.ExecutableRelativePath);
        Assert.Contains(dotnet.EnvironmentVariables, pair => pair.Key == "DOTNET" && pair.Value == "{target}/dotnet");
        Assert.Contains(dotnet.EnvironmentVariables, pair => pair.Key == "STARDEWMAPI_NX_DOTNET");
        Assert.Contains("{target}", dotnet.EnvironmentPaths);

        var python = plan[1];
        Assert.Equal(MacOsProvisionStepKind.PortableArchive, python.Kind);
        Assert.Contains("cpython-3.12.16%2B20261215-aarch64-apple-darwin-install_only.tar.gz", python.DownloadUrl);
        Assert.Equal(64, python.ExpectedHash!.Length);
        Assert.Equal("SHA-256", python.HashAlgorithm);
        Assert.Equal("bin/python3", python.ExecutableRelativePath);
        Assert.Equal(Posix("/Users/alice/Library/Application Support/StardewMAPI-nx/tools/python"), Posix(python.TargetDir!));

        var container = plan[2];
        Assert.Equal(MacOsProvisionStepKind.Manual, container.Kind);
        Assert.Contains("Homebrew", container.ManualInstructions);
        Assert.Contains("brew install colima docker", container.ManualInstructions);
        Assert.Contains("https://desktop.docker.com/mac/main/arm64/Docker.dmg", container.ManualInstructions);
        Assert.Contains("https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh", container.ManualInstructions);

        var image = plan[3];
        Assert.Equal(MacOsProvisionStepKind.RunCommands, image.Kind);
        Assert.True(image.DependsOnContainerRuntime);
        var command = Assert.Single(image.Commands);
        Assert.Equal("bash", command.FileName);
        Assert.EndsWith("build_release_sdk_image.sh", command.Arguments[0]);
        Assert.Equal("stardewmapi-nx-toolchain:20260219-rel3-sdk-net10", MacOsProvisionPlanner.ToolchainImage);

        var runtime = plan[4];
        Assert.Equal(MacOsProvisionStepKind.Manual, runtime.Kind);
        Assert.Contains("scripts/stage_prepare.sh", runtime.MissingReason);
        Assert.Contains("inputs/mgruntime", runtime.MissingReason);
    }

    [Fact]
    public void Plan_ArchX64_UsesX64Downloads()
    {
        var ctx = MacContext(runtimeRoot: null) with { Arch = "x64" };
        var plan = MacOsProvisionPlanner.BuildPlan(new MacOsProvisionProbe(), ctx);

        Assert.EndsWith("dotnet-sdk-11.0.101-osx-x64.tar.gz", plan[0].DownloadUrl);
        Assert.EndsWith("cpython-3.12.16%2B20261215-x86_64-apple-darwin-install_only.tar.gz", plan[1].DownloadUrl);
        Assert.Contains("https://desktop.docker.com/mac/main/amd64/Docker.dmg", plan[2].ManualInstructions);
    }

    [Fact]
    public void Plan_MacOSWithBrew_PlansBrewAndColimaStart()
    {
        var probe = new MacOsProvisionProbe
        {
            DotnetPath = "/usr/local/share/dotnet/dotnet",
            DotnetVersion = "11.0.101",
            PythonPath = "/usr/bin/python3",
            PythonVersion = "Python 3.12.3",
            BrewPath = "/opt/homebrew/bin/brew",
            DockerPath = null,
            ColimaPath = null,
        };

        var plan = MacOsProvisionPlanner.BuildPlan(probe, MacContext(runtimeRoot: null));
        var container = plan[2];

        Assert.Equal(MacOsProvisionStepKind.RunCommands, container.Kind);
        Assert.Equal(2, container.Commands.Count);
        Assert.Equal("/opt/homebrew/bin/brew", container.Commands[0].FileName);
        Assert.Equal(["install", "docker", "colima"], container.Commands[0].Arguments);
        Assert.Equal("colima", container.Commands[1].FileName);
        Assert.Equal(["start", "--cpu", "4", "--memory", "8"], container.Commands[1].Arguments);
        Assert.Contains("/opt/homebrew/bin", container.EnvironmentPaths);
        Assert.Contains("/usr/local/bin", container.EnvironmentPaths);
        Assert.Contains("~/.colima", container.StorageNote);
        Assert.Equal(MacOsProvisionStepKind.Ready, plan[0].Kind);
        Assert.Equal(MacOsProvisionStepKind.Ready, plan[1].Kind);
        Assert.DoesNotContain(plan[0].EnvironmentVariables, pair => pair.Key == "DOTNET");
    }

    [Fact]
    public void Plan_MacOSWithColimaButDockerDaemonDown_StartsColimaOnly()
    {
        var probe = new MacOsProvisionProbe
        {
            DotnetPath = "/usr/local/share/dotnet/dotnet",
            DotnetVersion = "11.0.101",
            PythonPath = "/usr/bin/python3",
            BrewPath = "/opt/homebrew/bin/brew",
            DockerPath = "/opt/homebrew/bin/docker",
            DockerReady = false,
            ColimaPath = "/opt/homebrew/bin/colima",
        };

        var container = MacOsProvisionPlanner.BuildPlan(probe, MacContext(runtimeRoot: null))[2];

        Assert.Equal(MacOsProvisionStepKind.RunCommands, container.Kind);
        var command = Assert.Single(container.Commands);
        Assert.Equal("colima", command.FileName);
        Assert.Equal(["start"], command.Arguments);
    }

    [Fact]
    public void Plan_PortableToolsAlreadyInstalled_AreReadyAndExposeEnvironment()
    {
        using var temp = new TemporaryDirectory();
        var paths = ProvisionPaths.ResolveToolPaths(true, false, temp.Path, null, null);
        var runtimeRoot = CreateCompleteRuntime(temp);
        var dotnetExe = Path.Combine(paths.DotnetRoot, "dotnet");
        var pythonExe = Path.Combine(paths.PythonRoot, "bin", "python3");
        Directory.CreateDirectory(Path.GetDirectoryName(dotnetExe)!);
        Directory.CreateDirectory(Path.GetDirectoryName(pythonExe)!);
        File.WriteAllText(dotnetExe, "fake");
        File.WriteAllText(pythonExe, "fake");
        var probe = new MacOsProvisionProbe
        {
            DotnetPath = dotnetExe,
            DotnetVersion = "11.0.101",
            PythonPath = pythonExe,
            PythonVersion = "Python 3.12.16",
            DockerPath = "/usr/local/bin/docker",
            DockerReady = true,
            ToolchainImagePresent = true,
        };

        var plan = MacOsProvisionPlanner.BuildPlan(probe, MacContext(runtimeRoot, paths: paths));

        Assert.All(plan, static step => Assert.Equal(MacOsProvisionStepKind.Ready, step.Kind));
        Assert.Equal(paths.DotnetRoot, plan[0].TargetDir);
        Assert.Contains(plan[0].EnvironmentVariables, pair => pair.Key == "DOTNET" && pair.Value == "{target}/dotnet");
        Assert.Contains(plan[0].EnvironmentVariables, pair => pair.Key == "DOTNET_ROOT" && pair.Value == "{target}");
        Assert.Equal(["{target}"], plan[0].EnvironmentPaths);
        Assert.Contains(plan[1].EnvironmentVariables, pair => pair.Key == "STARDEWMAPI_NX_PYTHON" && pair.Value == "{target}/bin/python3");
        Assert.Contains("/usr/local/bin", plan[2].EnvironmentPaths);
        Assert.Contains("9/9", plan[4].Current);
    }

    [Fact]
    public void Plan_ToolchainImageScriptMissing_FallsBackToManual()
    {
        using var temp = new TemporaryDirectory();
        var probe = new MacOsProvisionProbe
        {
            DotnetVersion = "11.0.101",
            DotnetPath = "/usr/local/share/dotnet/dotnet",
            PythonPath = "/usr/bin/python3",
            DockerPath = "/usr/local/bin/docker",
            DockerReady = true,
            ToolchainImagePresent = false,
        };

        var image = MacOsProvisionPlanner.BuildPlan(probe, MacContext(runtimeRoot: temp.Path))[3];

        Assert.Equal(MacOsProvisionStepKind.Manual, image.Kind);
        Assert.Contains("build_release_sdk_image.sh", image.ManualInstructions);
    }

    // --- provisioning execution with a fake host (no network, no processes) -------------------

    [Fact]
    public async Task Run_AllPresent_AppliesPortableEnvironmentAndLogsPresent()
    {
        using var temp = new TemporaryDirectory();
        var paths = ProvisionPaths.ResolveToolPaths(true, false, temp.Path, null, null);
        var runtimeRoot = CreateCompleteRuntime(temp);
        var dotnetExe = Path.Combine(paths.DotnetRoot, "dotnet");
        var pythonExe = Path.Combine(paths.PythonRoot, "bin", "python3");
        Directory.CreateDirectory(Path.GetDirectoryName(dotnetExe)!);
        Directory.CreateDirectory(Path.GetDirectoryName(pythonExe)!);
        File.WriteAllText(dotnetExe, "fake");
        File.WriteAllText(pythonExe, "fake");
        var env = new Dictionary<string, string?>(StringComparer.Ordinal) { ["PATH"] = "/usr/bin:/bin" };
        var host = new FakeProvisionHost
        {
            Probe = new MacOsProvisionProbe
            {
                DotnetPath = dotnetExe,
                DotnetVersion = "11.0.101",
                PythonPath = pythonExe,
                PythonVersion = "Python 3.12.16",
                DockerPath = "/usr/local/bin/docker",
                DockerReady = true,
                ToolchainImagePresent = true,
            },
        };
        var lines = new List<string>();

        var report = await ToolProvisioner.RunMacOsAsync(MacContext(runtimeRoot, env, paths), host, lines.Add, CancellationToken.None);

        Assert.True(report.Success);
        Assert.Equal(0, host.DownloadCount);
        Assert.Empty(host.Commands);
        Assert.Equal(Path.Combine(paths.DotnetRoot, "dotnet"), env["DOTNET"]);
        Assert.Equal(Path.Combine(paths.DotnetRoot, "dotnet"), env["STARDEWMAPI_NX_DOTNET"]);
        Assert.Equal(paths.DotnetRoot, env["DOTNET_ROOT"]);
        Assert.Equal(Path.Combine(paths.PythonRoot, "bin", "python3"), env["STARDEWMAPI_NX_PYTHON"]);
        var pathParts = env["PATH"]!.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(paths.DotnetRoot, pathParts);
        Assert.Contains(Path.Combine(paths.PythonRoot, "bin"), pathParts);
        Assert.Contains(lines, line => line.StartsWith("[provision] .NET SDK: present", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("all 5 items ready", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_NoHomebrew_LogsExactManualStepsSkipsImageAndContinues()
    {
        using var temp = new TemporaryDirectory();
        var runtimeRoot = CreateCompleteRuntime(temp);
        var host = new FakeProvisionHost
        {
            Probe = new MacOsProvisionProbe
            {
                DotnetPath = "/usr/local/share/dotnet/dotnet",
                DotnetVersion = "11.0.101",
                PythonPath = "/usr/bin/python3",
                PythonVersion = "Python 3.12.3",
            },
        };
        var lines = new List<string>();

        var report = await ToolProvisioner.RunMacOsAsync(MacContext(runtimeRoot), host, lines.Add, CancellationToken.None);

        Assert.False(report.Success);
        Assert.Equal(0, host.DownloadCount);
        Assert.Empty(host.Commands);
        Assert.Equal(["present", "present", "manual", "skipped", "present"], report.Steps.Select(static step => step.Status));
        var containerLog = string.Join("\n", lines);
        Assert.Contains("Container runtime (Docker): MISSING - docker CLI not found", containerLog);
        Assert.Contains("needs a manual/admin install; it will NOT be downloaded automatically", containerLog);
        Assert.Contains("https://desktop.docker.com/mac/main/arm64/Docker.dmg", containerLog);
        Assert.Contains("brew install colima docker", containerLog);
        Assert.Contains("https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh", containerLog);
        Assert.Contains("stardewmapi-nx provision", containerLog);
        Assert.Contains(lines, line => line.Contains("Toolchain image: skipped - the container runtime is not available", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_WithHomebrew_RunsBrewColimaAndImageBuildCommands()
    {
        using var temp = new TemporaryDirectory();
        var runtimeRoot = CreateCompleteRuntime(temp);
        var host = new FakeProvisionHost
        {
            Probe = new MacOsProvisionProbe
            {
                DotnetPath = "/usr/local/share/dotnet/dotnet",
                DotnetVersion = "11.0.101",
                PythonPath = "/usr/bin/python3",
                PythonVersion = "Python 3.12.3",
                BrewPath = "/opt/homebrew/bin/brew",
            },
        };
        var lines = new List<string>();

        var report = await ToolProvisioner.RunMacOsAsync(MacContext(runtimeRoot), host, lines.Add, CancellationToken.None);

        Assert.True(report.Success);
        Assert.Equal(3, host.Commands.Count);
        Assert.Equal("/opt/homebrew/bin/brew install docker colima", host.Commands[0]);
        Assert.Equal("colima start --cpu 4 --memory 8", host.Commands[1]);
        Assert.Equal($"bash {Path.Combine(runtimeRoot, "scripts", "docker", "build_release_sdk_image.sh")}", host.Commands[2]);
        Assert.Contains(lines, line => line.Contains("Plan: /opt/homebrew/bin/brew install docker colima", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Container runtime (Colima + Docker CLI): MISSING - docker CLI not found", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Stored in: Homebrew packages", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Toolchain image: MISSING - image stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 not found", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("all 5 items ready", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_CommandFailure_MarksStepFailedAndSkipsImage()
    {
        using var temp = new TemporaryDirectory();
        var runtimeRoot = CreateCompleteRuntime(temp);
        var host = new FakeProvisionHost
        {
            Probe = new MacOsProvisionProbe
            {
                DotnetPath = "/usr/local/share/dotnet/dotnet",
                DotnetVersion = "11.0.101",
                PythonPath = "/usr/bin/python3",
                BrewPath = "/opt/homebrew/bin/brew",
            },
            RunHandler = (fileName, arguments) => fileName == "colima"
                ? new ProcessResult { Started = true, ExitCode = 1, StandardError = "cannot start VM\nmore" }
                : new ProcessResult { Started = true, ExitCode = 0 },
        };
        var lines = new List<string>();

        var report = await ToolProvisioner.RunMacOsAsync(MacContext(runtimeRoot), host, lines.Add, CancellationToken.None);

        Assert.False(report.Success);
        Assert.Equal("failed", report.Steps.Single(static step => step.Id == "container-runtime").Status);
        Assert.Equal("skipped", report.Steps.Single(static step => step.Id == "toolchain-image").Status);
        Assert.Contains(lines, line => line.Contains("automatic installation FAILED", StringComparison.Ordinal) && line.Contains("cannot start VM", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("remaining checks continue", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_DownloadHashMismatch_FailsAndDeletesArchive()
    {
        using var temp = new TemporaryDirectory();
        var paths = ProvisionPaths.ResolveToolPaths(true, false, temp.Path, null, null);
        var runtimeRoot = CreateCompleteRuntime(temp);
        var host = new FakeProvisionHost
        {
            Probe = new MacOsProvisionProbe
            {
                PythonPath = "/usr/bin/python3",
                DockerPath = "/usr/local/bin/docker",
                DockerReady = true,
                ToolchainImagePresent = true,
            },
            DownloadContent = (_, _) => Encoding.UTF8.GetBytes("corrupt archive"),
        };
        var lines = new List<string>();

        var report = await ToolProvisioner.RunMacOsAsync(MacContext(runtimeRoot, paths: paths), host, lines.Add, CancellationToken.None);

        Assert.False(report.Success);
        var dotnet = report.Steps.Single(static step => step.Id == "dotnet-sdk");
        Assert.Equal("failed", dotnet.Status);
        Assert.Contains("SHA-512 mismatch", dotnet.Message);
        Assert.False(File.Exists(Path.Combine(paths.DownloadsRoot, "dotnet-sdk-11.0.101-osx-arm64.tar.gz")));
        Assert.False(Directory.Exists(paths.DotnetRoot));
        var log = string.Join("\n", lines);
        Assert.Contains(".NET SDK 11.0.101: MISSING - dotnet not found on PATH", log);
        Assert.Contains("It will be downloaded and configured automatically now", log);
        Assert.Contains($"Stored in: {paths.DotnetRoot}", log);
        Assert.Contains("SHA-512 verified", log);
        Assert.Contains("Verifying SHA-512", log);
    }

    [Fact]
    public async Task InstallPortableArchive_VerifiesExtractsReusesCacheAndRedownloadsCorruptCache()
    {
        using var temp = new TemporaryDirectory();
        var support = temp.CreateDirectory("support");
        var paths = new ProvisionToolPaths(support, Path.Combine(support, "tools"), Path.Combine(support, "downloads"));
        var ctx = MacContext(runtimeRoot: null, paths: paths);
        var content = Encoding.UTF8.GetBytes("fake-dotnet-archive-bytes");
        var expectedHash = Convert.ToHexStringLower(SHA512.HashData(content));
        var host = new FakeProvisionHost
        {
            DownloadContent = (_, _) => content,
        };
        var target = Path.Combine(paths.ToolsRoot, "dotnet");
        var step = new MacOsProvisionStep
        {
            Id = "dotnet-sdk",
            Title = ".NET SDK 11.0.101",
            Kind = MacOsProvisionStepKind.PortableArchive,
            MissingReason = "dotnet not found on PATH",
            TargetDir = target,
            StorageNote = $"{target} (delete to undo)",
            DownloadUrl = "https://example.invalid/dotnet-sdk-11.0.101-osx-arm64.tar.gz",
            ExpectedHash = expectedHash,
            HashAlgorithm = "SHA-512",
            DownloadSizeBytes = content.Length,
            ExecutableRelativePath = "dotnet",
            EnvironmentPaths = ["{target}"],
            EnvironmentVariables = [new("DOTNET", "{target}/dotnet"), new("STARDEWMAPI_NX_DOTNET", "{target}/dotnet")],
        };
        var lines = new List<string>();

        var first = await ToolProvisioner.InstallPortableArchiveAsync(step, ctx, host, lines.Add, CancellationToken.None);

        Assert.Equal("provisioned", first.Status);
        Assert.Equal(target, first.Message);
        Assert.Equal(1, host.DownloadCount);
        Assert.True(File.Exists(Path.Combine(target, "dotnet")));
        Assert.True(File.Exists(Path.Combine(target, ".provisioned")));
        Assert.True(File.Exists(Path.Combine(paths.DownloadsRoot, "dotnet-sdk-11.0.101-osx-arm64.tar.gz")));
        Assert.Equal(Path.Combine(target, "dotnet"), ctx.GetEnvironmentVariable("DOTNET"));
        Assert.Equal(target, ctx.GetEnvironmentVariable("PATH"));
        var log = string.Join("\n", lines);
        Assert.Contains(".NET SDK 11.0.101: MISSING - dotnet not found on PATH", log);
        Assert.Contains("It will be downloaded and configured automatically now", log);
        Assert.Contains($"Stored in: {target} (delete to undo)", log);
        Assert.Contains("Download: https://example.invalid/dotnet-sdk-11.0.101-osx-arm64.tar.gz", log);
        Assert.Contains("Verifying SHA-512", log);
        Assert.Contains("Verified SHA-512", log);
        Assert.Contains($"Installed .NET SDK 11.0.101 at {target}", log);

        lines.Clear();
        var second = await ToolProvisioner.InstallPortableArchiveAsync(step, ctx, host, lines.Add, CancellationToken.None);

        Assert.Equal("provisioned", second.Status);
        Assert.Equal(1, host.DownloadCount);
        Assert.Contains(lines, line => line.Contains("Using cached archive", StringComparison.Ordinal));

        var cached = Path.Combine(paths.DownloadsRoot, "dotnet-sdk-11.0.101-osx-arm64.tar.gz");
        File.WriteAllText(cached, "corrupt");
        lines.Clear();
        var third = await ToolProvisioner.InstallPortableArchiveAsync(step, ctx, host, lines.Add, CancellationToken.None);

        Assert.Equal("provisioned", third.Status);
        Assert.Equal(2, host.DownloadCount);
        Assert.Contains(lines, line => line.Contains("Cached archive failed verification", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstallPortableArchive_MissingExecutable_FailsAndLeavesNoTarget()
    {
        using var temp = new TemporaryDirectory();
        var support = temp.CreateDirectory("support");
        var paths = new ProvisionToolPaths(support, Path.Combine(support, "tools"), Path.Combine(support, "downloads"));
        var ctx = MacContext(runtimeRoot: null, paths: paths);
        var content = Encoding.UTF8.GetBytes("empty-archive");
        var host = new FakeProvisionHost
        {
            DownloadContent = (_, _) => content,
            ExtractBehavior = (_, _) => null,
        };
        var target = Path.Combine(paths.ToolsRoot, "python");
        var step = new MacOsProvisionStep
        {
            Id = "python",
            Title = "Python 3.12.16",
            Kind = MacOsProvisionStepKind.PortableArchive,
            MissingReason = "python3 not found on PATH",
            TargetDir = target,
            StorageNote = target,
            DownloadUrl = "https://example.invalid/cpython.tar.gz",
            ExpectedHash = Convert.ToHexStringLower(SHA256.HashData(content)),
            HashAlgorithm = "SHA-256",
            ExecutableRelativePath = "bin/missing-python",
        };

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ToolProvisioner.InstallPortableArchiveAsync(step, ctx, host, _ => { }, CancellationToken.None));

        Assert.False(Directory.Exists(target));
        Assert.Empty(Directory.GetDirectories(paths.ToolsRoot));
    }

    // --- auto-provision gate + CLI surface ----------------------------------------------------

    [Fact]
    public void ShouldAutoProvision_RequiresReleasePayloadOrExplicitForce()
    {
        var assembly = typeof(CliApplication).Assembly;
        Assert.False(ToolProvisioner.ShouldAutoProvision("doctor", dryRun: false, assembly, _ => null));
        Assert.False(ToolProvisioner.ShouldAutoProvision("build", dryRun: false, assembly, _ => null));
        Assert.False(ToolProvisioner.ShouldAutoProvision("version", dryRun: false, assembly, name => name == ToolProvisioner.ForceEnvironmentVariable ? "1" : null));
        Assert.True(ToolProvisioner.ShouldAutoProvision("doctor", dryRun: false, assembly, name => name == ToolProvisioner.ForceEnvironmentVariable ? "1" : null));
        Assert.True(ToolProvisioner.ShouldAutoProvision("build", dryRun: false, assembly, name => name == ToolProvisioner.ForceEnvironmentVariable ? "true" : null));
        Assert.False(ToolProvisioner.ShouldAutoProvision("build", dryRun: true, assembly, name => name == ToolProvisioner.ForceEnvironmentVariable ? "1" : null));
        Assert.False(ToolProvisioner.ShouldAutoProvision("doctor", dryRun: false, assembly, name => name switch
        {
            ToolProvisioner.ForceEnvironmentVariable => "1",
            ToolProvisioner.SkipEnvironmentVariable => "1",
            _ => null,
        }));
        Assert.False(ToolProvisioner.ShouldAutoProvision("plan", dryRun: false, assembly, name => name == ToolProvisioner.ForceEnvironmentVariable ? "1" : null));
    }

    [Fact]
    public async Task Help_ListsProvisionAndSetupAlias()
    {
        var general = await CliRunner.RunAsync("--help");
        Assert.Equal(0, general.ExitCode);
        Assert.Contains("provision", general.StdOut);

        var topic = await CliRunner.RunAsync("provision", "--help");
        Assert.Equal(0, topic.ExitCode);
        Assert.Contains("stardewmapi-nx provision", topic.StdOut);
        Assert.Contains("Library/Application Support/StardewMAPI-nx/tools", topic.StdOut);

        var alias = await CliRunner.RunAsync("setup", "--help");
        Assert.Equal(0, alias.ExitCode);
        Assert.Contains("stardewmapi-nx provision", alias.StdOut);
    }

    [Fact]
    public async Task Provision_UnknownOption_IsUsageError()
    {
        var result = await CliRunner.RunAsync("provision", "--bogus");
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("--bogus", result.Output);
    }

    [Fact]
    public void Catalog_PinnedDownloadsAndArchiveNames()
    {
        Assert.Equal("dotnet-sdk-11.0.101-osx-arm64.tar.gz", ToolProvisioner.ArchiveFileName(ProvisionCatalog.DotnetSdkUrl("arm64"), "x"));
        Assert.Equal("dotnet-sdk-11.0.101-osx-x64.tar.gz", ToolProvisioner.ArchiveFileName(ProvisionCatalog.DotnetSdkUrl("x64"), "x"));
        Assert.Equal("cpython-3.12.16+20261215-aarch64-apple-darwin-install_only.tar.gz", ToolProvisioner.ArchiveFileName(ProvisionCatalog.PythonUrl("arm64"), "x"));
        Assert.Equal("cpython-3.12.16+20261215-x86_64-apple-darwin-install_only.tar.gz", ToolProvisioner.ArchiveFileName(ProvisionCatalog.PythonUrl("x64"), "x"));
        Assert.Equal("/x", ToolProvisioner.Expand("{target}", "/x"));
        Assert.Equal("/tools" + Path.DirectorySeparatorChar + "dotnet", ToolProvisioner.Expand("{target}/dotnet", "/tools"));
        Assert.Equal("plain", ToolProvisioner.Expand("plain", "/tools"));
        Assert.Contains("install.sh", ProvisionCatalog.HomebrewInstallCommand);
    }

    [Fact]
    public void Doctor_DefaultEmulatorPath_IsPortable()
    {
        var check = DoctorCommand.CheckNexiumEmulator(new CommandOptions());
        Assert.Equal("nexium", check.Id);
        Assert.DoesNotContain("C:\\Users\\", check.Details, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(check.Hint);
    }

    private sealed class FakeProvisionHost : IMacOsProvisionHost
    {
        public MacOsProvisionProbe Probe { get; set; } = new();

        public List<string> Commands { get; } = [];

        public int DownloadCount { get; private set; }

        public Func<string, string, byte[]>? DownloadContent { get; set; }

        public Func<string, string, Exception?>? ExtractBehavior { get; set; }

        public Func<string, IReadOnlyList<string>, ProcessResult>? RunHandler { get; set; }

        public Task<MacOsProvisionProbe> ProbeAsync(MacOsProvisionContext ctx, CancellationToken ct) => Task.FromResult(Probe);

        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory, TimeSpan timeout, CancellationToken ct)
        {
            Commands.Add(arguments.Count == 0 ? fileName : $"{fileName} {string.Join(' ', arguments)}");
            return Task.FromResult(RunHandler?.Invoke(fileName, arguments) ?? new ProcessResult { Started = true, ExitCode = 0 });
        }

        public Task DownloadAsync(string url, string destination, Action<string> progress, CancellationToken ct)
        {
            DownloadCount++;
            progress("downloaded 100% (0/0 MB)");
            var bytes = DownloadContent?.Invoke(url, destination) ?? [];
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllBytes(destination, bytes);
            return Task.CompletedTask;
        }

        public Task ExtractArchiveAsync(string archivePath, string destinationDirectory, CancellationToken ct)
        {
            var failure = ExtractBehavior?.Invoke(archivePath, destinationDirectory);
            if (failure is not null)
            {
                throw failure;
            }

            File.WriteAllText(Path.Combine(destinationDirectory, "dotnet"), "#!/bin/sh\n");
            Directory.CreateDirectory(Path.Combine(destinationDirectory, "bin"));
            File.WriteAllText(Path.Combine(destinationDirectory, "bin", "python3"), "#!/bin/sh\n");
            return Task.CompletedTask;
        }
    }
}
