using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class ReleaseLinuxTests
{
    private const string ToolsRoot = "/home/alice/.local/share/StardewMAPI-nx/tools";

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var stream = entry.Open();
                stream.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return buffer.ToArray();
    }

    private static string ExpectedRuntimeDir(string cacheRoot, byte[] payload) =>
        Path.Combine(Path.GetFullPath(cacheRoot), Convert.ToHexStringLower(SHA256.HashData(payload))[..12]);

    private static ProvisionProbe AllPresentProbe(string toolsRoot = ToolsRoot) => new()
    {
        Platform = "linux-x64",
        ToolsRoot = toolsRoot,
        BashAvailable = true,
        DotNetExecutable = "/usr/bin/dotnet",
        DotNetVersion = "11.0.101",
        PythonExecutable = "/usr/bin/python3",
        PythonVersion = "3.12.16",
        EngineKind = "docker",
        EngineExecutable = "/usr/bin/docker",
        EngineVersion = "Docker version 29.10.1",
        EngineDaemonReady = true,
        ImagePresent = true,
    };

    // ---- Embedded runtime payload extraction (CLI) ----

    [Fact]
    public void EmbeddedRuntime_ExtractsPayload_AndReusesCompleteCacheOnSecondRun()
    {
        using var temp = new TemporaryDirectory();
        var cache = Path.Combine(temp.Path, "runtime");
        var payload = Zip(("scripts/stage_prepare.sh", "#!/bin/sh\n"), ("native/monogame-compat/out/MonoGame.Framework.dll", "MZ"), ("empty/", ""));

        var first = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, null);

        Assert.Equal(Hash12Result(cache, payload), first);
        Assert.Equal("#!/bin/sh\n", File.ReadAllText(Path.Combine(first, "scripts", "stage_prepare.sh")));
        Assert.True(File.Exists(Path.Combine(first, EmbeddedRuntime.MarkerFileName)));
        Assert.True(Directory.Exists(Path.Combine(first, "empty")));
        Assert.Single(Directory.GetDirectories(cache));

        File.WriteAllText(Path.Combine(first, "kept.txt"), "kept");
        var logs = new List<string>();
        var second = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, logs.Add);

        Assert.Equal(first, second);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(first, "kept.txt")));
        Assert.Contains(logs, line => line.Contains("reusing", StringComparison.Ordinal));
        Assert.Single(Directory.GetDirectories(cache));
    }

    private static string Hash12Result(string cacheRoot, byte[] payload) => ExpectedRuntimeDir(cacheRoot, payload);

    [Fact]
    public void EmbeddedRuntime_ReplacesIncompleteCacheDirectory()
    {
        using var temp = new TemporaryDirectory();
        var cache = Path.Combine(temp.Path, "runtime");
        var payload = Zip(("a.txt", "hello"));
        var target = ExpectedRuntimeDir(cache, payload);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "stale.txt"), "stale");

        var extracted = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, null);

        Assert.Equal(target, extracted);
        Assert.False(File.Exists(Path.Combine(target, "stale.txt")));
        Assert.Equal("hello", File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.True(File.Exists(Path.Combine(target, EmbeddedRuntime.MarkerFileName)));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("nested/../../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("/absolute.txt")]
    public void EmbeddedRuntime_RejectsEntriesThatEscapeTargetDirectory(string entryName)
    {
        using var temp = new TemporaryDirectory();
        var cache = Path.Combine(temp.Path, "runtime");
        var payload = Zip(("ok.txt", "ok"), (entryName, "evil"));

        Assert.Throws<InvalidDataException>(() => EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, null));

        Assert.False(File.Exists(Path.Combine(temp.Path, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(cache, "evil.txt")));
        Assert.True(!Directory.Exists(cache) || Directory.GetFileSystemEntries(cache).Length == 0);
    }

    [Fact]
    public void EmbeddedRuntime_RejectsMissingOrEmptyPayload()
    {
        using var temp = new TemporaryDirectory();
        Assert.Throws<ArgumentNullException>(() => EmbeddedRuntime.EnsureExtracted(null, Path.Combine(temp.Path, "runtime"), null));
        Assert.Throws<InvalidDataException>(() => EmbeddedRuntime.EnsureExtracted(new MemoryStream(), Path.Combine(temp.Path, "runtime"), null));
    }

    [Fact]
    public void EmbeddedRuntime_DevBuildHasNoEmbeddedPayloadResource()
    {
        var assembly = typeof(ReleaseLinuxTests).Assembly;
        Assert.False(EmbeddedRuntime.HasPayload(assembly));
        Assert.Null(EmbeddedRuntime.FindPayloadResourceName(assembly));
        Assert.Null(EmbeddedRuntime.OpenPayload(assembly));
    }

    [Fact]
    public void ExtractRuntimeSwitch_HandlesArgumentsAndMissingPayload()
    {
        var assembly = typeof(ReleaseLinuxTests).Assembly;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.False(RuntimeBootstrap.TryHandleExtractRuntime(["doctor"], assembly, stdout, stderr, out _));

        var handled = RuntimeBootstrap.TryHandleExtractRuntime(["--extract-runtime"], assembly, stdout, stderr, out var missingDirExit);
        Assert.True(handled);
        Assert.Equal(2, missingDirExit);
        Assert.Contains("requires a target directory", stderr.ToString());
        Assert.Equal(string.Empty, stdout.ToString());

        stderr.GetStringBuilder().Clear();
        handled = RuntimeBootstrap.TryHandleExtractRuntime(["--extract-runtime", "some-dir"], assembly, stdout, stderr, out var noPayloadExit);
        Assert.True(handled);
        Assert.Equal(2, noPayloadExit);
        Assert.Contains("no embedded runtime payload", stderr.ToString());
    }

    // ---- Portable per-user data paths ----

    [Fact]
    public void UserDataPaths_UsesXdgDataHomeWhenAbsolute()
    {
        using var temp = new TemporaryDirectory();
        var xdg = Path.Combine(temp.Path, "xdg-data");
        var root = UserDataPaths.ResolveDataRoot(xdg, null, isWindows: false, null, "/home/alice", "/fallback");
        Assert.Equal(Path.GetFullPath(Path.Combine(xdg, "StardewMAPI-nx")), root);
    }

    [Fact]
    public void UserDataPaths_FallsBackToHomeLocalShare_WhenXdgIsMissingOrRelative()
    {
        using var temp = new TemporaryDirectory();
        var home = Path.Combine(temp.Path, "home");
        var expected = Path.GetFullPath(Path.Combine(home, ".local", "share", "StardewMAPI-nx"));

        Assert.Equal(expected, UserDataPaths.ResolveDataRoot(null, null, isWindows: false, null, home, "/fallback"));
        Assert.Equal(expected, UserDataPaths.ResolveDataRoot("   ", null, isWindows: false, null, home, "/fallback"));
        Assert.Equal(expected, UserDataPaths.ResolveDataRoot("relative/xdg", null, isWindows: false, null, home, "/fallback"));
        Assert.Equal(expected, UserDataPaths.ResolveDataRoot("~/xdg", null, isWindows: false, null, home, "/fallback"));
    }

    [Fact]
    public void UserDataPaths_UsesLocalAppDataOnWindows()
    {
        using var temp = new TemporaryDirectory();
        var localAppData = Path.Combine(temp.Path, "LocalAppData");
        var root = UserDataPaths.ResolveDataRoot("/ignored/xdg", "C:/Users/alice", isWindows: true, localAppData, "C:/Users/alice", "C:/fallback");
        Assert.Equal(Path.GetFullPath(Path.Combine(localAppData, "StardewMAPI-nx")), root);
    }

    [Fact]
    public void UserDataPaths_UsesLibraryApplicationSupportOnMacOS()
    {
        using var temp = new TemporaryDirectory();
        var home = Path.Combine(temp.Path, "home");
        var root = UserDataPaths.ResolveDataRoot(null, null, isWindows: false, isMacOS: true, null, home, "/fallback");
        Assert.Equal(Path.GetFullPath(Path.Combine(home, "Library", "Application Support", "StardewMAPI-nx")), root);
        Assert.Equal(Path.Combine(root, "runtime"), UserDataPaths.ResolveRuntimeCacheRoot(isMacOS: true, isWindows: false, home, null, xdgDataHome: null));
    }

    [Fact]
    public void ProvisionCatalog_OsxPlatforms_SelectMacArchives()
    {
        foreach (var platform in new[] { "osx-arm64", "osx-x64" })
        {
            var dotnet = ProvisionCatalog.Find(ProvisionToolKind.DotNet, platform);
            Assert.NotNull(dotnet);
            Assert.Equal(128, dotnet!.Checksum.Length);
            Assert.Contains($"dotnet-sdk-{ProvisionCatalog.DotNetSdkVersion}-{platform}.tar.gz", dotnet.Url);

            var python = ProvisionCatalog.Find(ProvisionToolKind.Python, platform);
            Assert.NotNull(python);
            Assert.Equal(64, python!.Checksum.Length);
            Assert.Contains("apple-darwin-install_only.tar.gz", python.Url);
            Assert.Equal("python", python.StripRoot);
            Assert.Null(ProvisionCatalog.Find(ProvisionToolKind.Podman, platform));
        }
    }

    [Fact]
    public void ProvisionPlanner_OsxWithoutEngine_IsManualWithDockerDesktop()
    {
        var probe = new ProvisionProbe
        {
            Platform = "osx-arm64",
            ToolsRoot = "/Users/alice/Library/Application Support/StardewMAPI-nx/tools",
            BashAvailable = true,
            EngineKind = null,
        };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);
        var engine = plan.Steps.Single(step => step.ToolId == "container-engine");
        Assert.Equal(ProvisionStepKind.Manual, engine.Kind);
        Assert.Contains("https://desktop.docker.com/mac/main/arm64/Docker.dmg", string.Join("\n", engine.LogLines));
    }

    // ---- Provisioner planning (pure; no downloads) ----

    [Fact]
    public void ProvisionPlanner_MissingTools_PlansPortableDownloadsIntoUserToolsDir()
    {
        using var temp = new TemporaryDirectory();
        var toolsRoot = Path.Combine(temp.Path, "data", "tools");
        var probe = new ProvisionProbe
        {
            Platform = "linux-x64",
            ToolsRoot = toolsRoot,
            BashAvailable = true,
            DotNetExecutable = null,
            PythonExecutable = null,
            EngineKind = null,
            EngineDaemonReady = false,
            ImagePresent = false,
            NeedContainer = true,
            AllowPortableEngine = true,
        };

        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);
        var lines = string.Join("\n", plan.LogLines);

        static string Norm(string path) => Path.GetFullPath(path).Replace('\\', '/');

        var normalizedLines = lines.Replace('\\', '/');
        var dotnet = plan.Steps.Single(step => step.ToolId == "dotnet");
        Assert.Equal(ProvisionStepKind.Download, dotnet.Kind);
        var dotnetDir = Path.Combine(toolsRoot, "dotnet", ProvisionCatalog.DotNetSdkVersion);
        Assert.Equal(Norm(dotnetDir), Norm(dotnet.InstallDir!));
        Assert.NotNull(dotnet.Archive);
        Assert.Equal("sha512", dotnet.Archive!.ChecksumAlgorithm);
        Assert.Contains($"dotnet-sdk-{ProvisionCatalog.DotNetSdkVersion}-linux-x64.tar.gz", dotnet.Archive.Url);
        Assert.Contains($"missing: .NET SDK {ProvisionCatalog.DotNetSdkVersion}", lines);
        Assert.Contains("will now be downloaded and configured automatically", lines);
        Assert.Contains($"install dir: {Norm(dotnetDir)} (portable per-user dir; delete it to undo)", normalizedLines);

        var python = plan.Steps.Single(step => step.ToolId == "python");
        Assert.Equal(ProvisionStepKind.Download, python.Kind);
        var pythonDir = Path.Combine(toolsRoot, "python", ProvisionCatalog.PythonVersion);
        Assert.Equal(Norm(pythonDir), Norm(python.InstallDir!));
        Assert.Equal("python", python.Archive!.StripRoot);
        Assert.Equal("sha256", python.Archive.ChecksumAlgorithm);
        Assert.Contains($"install dir: {Norm(pythonDir)}", normalizedLines);
        Assert.Contains("missing: Python 3", lines);

        var engine = plan.Steps.Single(step => step.ToolId == "container-engine");
        Assert.Equal(ProvisionStepKind.Download, engine.Kind);
        var podmanDir = Path.Combine(toolsRoot, "podman", ProvisionCatalog.PodmanVersion);
        Assert.Equal(Norm(podmanDir), Norm(engine.InstallDir!));
        Assert.Equal("podman-linux-amd64", engine.Archive!.StripRoot);
        Assert.Contains($"install dir: {Norm(podmanDir)}", normalizedLines);
        Assert.Contains("portable per-user dir", lines);
        Assert.Contains("missing: container engine", lines);
        Assert.NotEmpty(engine.FallbackLogLines);
        Assert.Contains(engine.FallbackLogLines, line => line.Contains("sudo apt install", StringComparison.Ordinal));

        var image = plan.Steps.Single(step => step.ToolId == "toolchain-image");
        Assert.Equal(ProvisionStepKind.BuildImage, image.Kind);
        Assert.Contains("build_release_sdk_image.sh", lines);
        Assert.Contains(BuildOrchestrator.DefaultDockerImage, lines);

        Assert.True(plan.HasWork);
        Assert.False(plan.RequiresManualAction);
    }

    [Fact]
    public void ProvisionPlanner_AllToolsPresent_ReportsOkAndNoWork()
    {
        var plan = ProvisionPlanner.CreatePlan(AllPresentProbe(), BuildOrchestrator.DefaultDockerImage);
        var lines = string.Join("\n", plan.LogLines);

        Assert.False(plan.HasWork);
        Assert.False(plan.RequiresManualAction);
        Assert.All(plan.Steps, step => Assert.Equal(ProvisionStepKind.Present, step.Kind));
        Assert.Contains("ok: .NET SDK 11.0.101", lines);
        Assert.Contains("ok: Python 3", lines);
        Assert.Contains("ok: container engine docker", lines);
        Assert.Contains($"ok: Toolchain image {BuildOrchestrator.DefaultDockerImage} is present", lines);
    }

    [Fact]
    public void ProvisionPlanner_OutdatedDotNet_ReportsFoundVersionAndPlansDownload()
    {
        var probe = AllPresentProbe() with { DotNetVersion = "10.0.100", DotNetExecutable = "/usr/bin/dotnet" };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);
        var lines = string.Join("\n", plan.LogLines);

        var dotnet = plan.Steps.Single(step => step.ToolId == "dotnet");
        Assert.Equal(ProvisionStepKind.Download, dotnet.Kind);
        Assert.Contains("found dotnet 10.0.100 at /usr/bin/dotnet, need 11.x", lines);
    }

    [Fact]
    public void ProvisionPlanner_ImageMissingWithReadyEngine_PlansImageBuild()
    {
        var probe = AllPresentProbe() with { ImagePresent = false };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);

        Assert.False(plan.RequiresManualAction);
        var image = Assert.Single(plan.Steps, step => step.ToolId == "toolchain-image");
        Assert.Equal(ProvisionStepKind.BuildImage, image.Kind);
        Assert.Equal("docker", image.EngineKind);
        var lines = string.Join("\n", plan.LogLines);
        Assert.Contains("missing: Toolchain image", lines);
        Assert.Contains("scripts/docker/build_release_sdk_image.sh using docker", lines);
    }

    [Fact]
    public void ProvisionPlanner_EngineCliWithoutReachableDaemon_RequiresManualAction()
    {
        var probe = AllPresentProbe() with
        {
            EngineKind = "docker",
            EngineExecutable = "/usr/bin/docker",
            EngineDaemonReady = false,
            EngineProblem = "Cannot connect to the Docker daemon",
            ImagePresent = false,
        };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);
        var lines = string.Join("\n", plan.LogLines);

        Assert.True(plan.RequiresManualAction);
        Assert.Contains(plan.Steps, step => step.ToolId == "container-engine" && step.Kind == ProvisionStepKind.Manual);
        Assert.DoesNotContain(plan.Steps, step => step.Kind == ProvisionStepKind.BuildImage);
        Assert.Contains("daemon is not reachable", lines);
        Assert.Contains("Cannot connect to the Docker daemon", lines);
        Assert.Contains("sudo systemctl enable --now docker", lines);
        Assert.Contains("--no-docker", lines);
    }

    [Fact]
    public void ProvisionPlanner_NoEngineWithPortableDisabled_IsManual()
    {
        var probe = new ProvisionProbe
        {
            Platform = "linux-x64",
            ToolsRoot = ToolsRoot,
            DotNetExecutable = "/usr/bin/dotnet",
            DotNetVersion = "11.0.101",
            PythonExecutable = "/usr/bin/python3",
            PythonVersion = "3.12.16",
            EngineKind = null,
            NeedContainer = true,
            AllowPortableEngine = false,
        };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);
        var lines = string.Join("\n", plan.LogLines);

        Assert.True(plan.RequiresManualAction);
        Assert.DoesNotContain(plan.Steps, step => step.Kind == ProvisionStepKind.Download);
        Assert.Contains("sudo apt install docker.io", lines);
        Assert.Contains("STARDEWMAPI_NX_NO_PORTABLE_ENGINE=1", lines);
    }

    [Fact]
    public void ProvisionPlanner_ContainerNotNeeded_SkipsEngineAndImageSteps()
    {
        var probe = AllPresentProbe() with { NeedContainer = false, EngineKind = null, EngineDaemonReady = false, ImagePresent = false };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);

        Assert.False(plan.HasWork);
        Assert.DoesNotContain(plan.Steps, step => step.ToolId is "container-engine" or "toolchain-image");
    }

    [Fact]
    public void ProvisionPlanner_Arm64_SelectsArm64ArchivesAndChecksums()
    {
        var probe = AllPresentProbe() with { Platform = "linux-arm64", DotNetExecutable = null, DotNetVersion = null, PythonExecutable = null, PythonVersion = null, EngineKind = null, ImagePresent = false };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);

        var dotnet = plan.Steps.Single(step => step.ToolId == "dotnet").Archive!;
        Assert.Contains("dotnet-sdk-11.0.101-linux-arm64.tar.gz", dotnet.Url);
        Assert.Equal("cb8d2352cd729ecfdbf77df0f4fcd35304913bf4a6ad446c07a83b88190a51ec95a643372deca51e5d5ae24a7e539f347daefb7f8b3a20daf7c84d7d6847de7e", dotnet.Checksum);

        var python = plan.Steps.Single(step => step.ToolId == "python").Archive!;
        Assert.Contains("aarch64-unknown-linux-gnu-install_only.tar.gz", python.Url);
        Assert.Equal("71bdb4f0109369e12e46517eaf12b0b665164afa7742845e7bca9344ae66e7ae", python.Checksum);

        var podman = plan.Steps.Single(step => step.ToolId == "container-engine").Archive!;
        Assert.Equal("podman-linux-arm64.tar.gz", podman.Url[(podman.Url.LastIndexOf('/') + 1)..]);
        Assert.Equal("podman-linux-arm64", podman.StripRoot);
        Assert.Equal("8379c337701ec827bc86916478ba8953aca9992d0a08bc6b85a9de72e352f857", podman.Checksum);
    }

    [Fact]
    public void ProvisionPlanner_UnknownPlatform_ManualForTools()
    {
        var probe = new ProvisionProbe { Platform = "linux-riscv64", ToolsRoot = ToolsRoot, BashAvailable = true, DotNetExecutable = null, PythonExecutable = null, EngineKind = null };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);

        Assert.True(plan.RequiresManualAction);
        Assert.False(plan.HasWork);
        Assert.Contains(plan.Steps, step => step.ToolId == "dotnet" && step.Kind == ProvisionStepKind.Manual);
        Assert.Contains(plan.Steps, step => step.ToolId == "python" && step.Kind == ProvisionStepKind.Manual);
        Assert.Contains(plan.Steps, step => step.ToolId == "container-engine" && step.Kind == ProvisionStepKind.Manual);
    }

    // ---- Portable archive extraction + install (fake downloader; no network) ----

    private static byte[] TarGz(params (TarEntryType Type, string Name, string? Content, string? Link)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false))
        {
            foreach (var (type, name, content, link) in entries)
            {
                var entry = new PaxTarEntry(type, name);
                if (content is not null)
                {
                    entry.DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content));
                }

                if (link is not null)
                {
                    entry.LinkName = link;
                }

                if (type == TarEntryType.RegularFile)
                {
                    entry.Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                 UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                 UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
                }

                writer.WriteEntry(entry);
            }
        }

        return buffer.ToArray();
    }

    [Fact]
    public void SafeTarExtractor_ExtractsRegularFiles()
    {
        using var temp = new TemporaryDirectory();
        var archivePath = Path.Combine(temp.Path, "tool.tar.gz");
        File.WriteAllBytes(archivePath, TarGz(
            (TarEntryType.Directory, "python/", null, null),
            (TarEntryType.Directory, "python/bin/", null, null),
            (TarEntryType.RegularFile, "python/bin/python3", "#!/bin/sh\necho hi\n", null)));
        var destination = Path.Combine(temp.Path, "out");

        SafeTarExtractor.ExtractTarGz(archivePath, destination);

        Assert.Equal("#!/bin/sh\necho hi\n", File.ReadAllText(Path.Combine(destination, "python", "bin", "python3")));
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(Path.Combine(destination, "python", "bin", "python3"));
            Assert.True((mode & UnixFileMode.UserExecute) != 0);
        }
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("nested/../../evil.txt")]
    [InlineData("/absolute.txt")]
    public void SafeTarExtractor_RejectsPathTraversal(string entryName)
    {
        using var temp = new TemporaryDirectory();
        var archivePath = Path.Combine(temp.Path, "evil.tar.gz");
        File.WriteAllBytes(archivePath, TarGz((TarEntryType.RegularFile, entryName, "evil", null)));
        var destination = Path.Combine(temp.Path, "out");

        Assert.Throws<InvalidDataException>(() => SafeTarExtractor.ExtractTarGz(archivePath, destination));
        Assert.False(File.Exists(Path.Combine(temp.Path, "evil.txt")));
    }

    [Fact]
    public void SafeTarExtractor_RejectsSymlinkThatEscapesDestination()
    {
        using var temp = new TemporaryDirectory();
        var archivePath = Path.Combine(temp.Path, "evil-link.tar.gz");
        File.WriteAllBytes(archivePath, TarGz((TarEntryType.SymbolicLink, "link", null, "../../outside")));
        var destination = Path.Combine(temp.Path, "out");

        Assert.Throws<InvalidDataException>(() => SafeTarExtractor.ExtractTarGz(archivePath, destination));
    }

    [Fact]
    public void SafeTarExtractor_AllowsSymlinkInsideDestination()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TemporaryDirectory();
        var archivePath = Path.Combine(temp.Path, "tool.tar.gz");
        File.WriteAllBytes(archivePath, TarGz(
            (TarEntryType.RegularFile, "bin/real", "data", null),
            (TarEntryType.SymbolicLink, "bin/link", null, "real")));
        var destination = Path.Combine(temp.Path, "out");

        SafeTarExtractor.ExtractTarGz(archivePath, destination);

        var link = new FileInfo(Path.Combine(destination, "bin", "link"));
        Assert.True(link.Exists);
        Assert.Equal("data", File.ReadAllText(link.FullName));
        Assert.NotNull(link.LinkTarget);
    }

    private sealed class FakeDownloader : IProvisionDownloader
    {
        private readonly byte[] _bytes;

        public FakeDownloader(byte[] bytes) => _bytes = bytes;

        public int Calls { get; private set; }

        public Task DownloadAsync(Uri url, string destinationPath, Action<long, long?> progress, CancellationToken ct)
        {
            Calls++;
            File.WriteAllBytes(destinationPath, _bytes);
            progress(_bytes.Length, _bytes.Length);
            return Task.CompletedTask;
        }
    }

    private static ProvisionStep PythonStep(string toolsRoot, byte[] payload, string? checksumOverride = null)
    {
        var archive = new ProvisionToolArchive(
            "python",
            "Python 3.12.16",
            ProvisionCatalog.PythonVersion,
            "linux-x64",
            "https://example.invalid/python-build-standalone/python.tar.gz",
            "sha256",
            checksumOverride ?? Convert.ToHexStringLower(SHA256.HashData(payload)),
            "python/3.12.16",
            StripRoot: "python",
            ExecutableRelativePath: "bin/python3");
        return new ProvisionStep
        {
            ToolId = "python",
            Title = archive.Title,
            Kind = ProvisionStepKind.Download,
            InstallDir = Path.Combine(toolsRoot, "python", ProvisionCatalog.PythonVersion),
            Archive = archive,
        };
    }

    [Fact]
    public async Task InstallArchive_VerifiesChecksumExtractsIntoPortableToolsDir_AndCaches()
    {
        using var temp = new TemporaryDirectory();
        var toolsRoot = Path.Combine(temp.Path, "data", "tools");
        var payload = TarGz(
            (TarEntryType.Directory, "python/", null, null),
            (TarEntryType.Directory, "python/bin/", null, null),
            (TarEntryType.RegularFile, "python/bin/python3", "#!/bin/sh\necho Python 3.12.16\n", null));
        var downloader = new FakeDownloader(payload);
        var log = new StringWriter();

        var root = await ToolProvisioner.InstallArchiveAsync(PythonStep(toolsRoot, payload), toolsRoot, downloader, log, CancellationToken.None);

        var expectedRoot = Path.Combine(toolsRoot, "python", "3.12.16", "python");
        Assert.Equal(expectedRoot, root);
        Assert.Equal(1, downloader.Calls);
        Assert.True(File.Exists(Path.Combine(expectedRoot, "bin", "python3")));
        Assert.True(File.Exists(Path.Combine(toolsRoot, "python", "3.12.16", ".provisioned")));
        Assert.False(File.Exists(Path.Combine(toolsRoot, "downloads", "python.tar.gz")));
        Assert.False(Directory.Exists(Path.Combine(toolsRoot, ".staging")));
        var text = log.ToString();
        Assert.Contains("downloading:", text);
        Assert.Contains("verifying sha256", text);
        Assert.Contains($"installed: Python 3.12.16 -> {Path.Combine(toolsRoot, "python", "3.12.16")}", text);

        // Second run is idempotent and does not download again.
        var secondLog = new StringWriter();
        var secondRoot = await ToolProvisioner.InstallArchiveAsync(PythonStep(toolsRoot, payload), toolsRoot, downloader, secondLog, CancellationToken.None);
        Assert.Equal(expectedRoot, secondRoot);
        Assert.Equal(1, downloader.Calls);
        Assert.Contains("already installed", secondLog.ToString());
    }

    [Fact]
    public async Task InstallArchive_ChecksumMismatch_DiscardsDownloadAndFails()
    {
        using var temp = new TemporaryDirectory();
        var toolsRoot = Path.Combine(temp.Path, "data", "tools");
        var payload = TarGz((TarEntryType.RegularFile, "python/bin/python3", "x", null));
        var downloader = new FakeDownloader(payload);
        var log = new StringWriter();

        var root = await ToolProvisioner.InstallArchiveAsync(
            PythonStep(toolsRoot, payload, checksumOverride: new string('0', 64)),
            toolsRoot,
            downloader,
            log,
            CancellationToken.None);

        Assert.Null(root);
        Assert.Contains("sha256 mismatch", log.ToString());
        Assert.False(Directory.Exists(Path.Combine(toolsRoot, "python", "3.12.16")));
        Assert.False(Directory.Exists(Path.Combine(toolsRoot, ".staging")));
        Assert.Empty(Directory.GetFiles(Path.Combine(toolsRoot, "downloads")));
    }

    // ---- CLI wiring ----

    [Fact]
    public void ArgumentParser_ProvisionCommand_IsParsed()
    {
        var result = ArgumentParser.Parse(["provision", "--dry-run"]);
        Assert.True(result.IsSuccess, result.Error);
        var options = result.GetValueOrThrow();
        Assert.Equal("provision", options.Command);
        Assert.True(options.DryRun);

        var setup = ArgumentParser.Parse(["setup"]);
        Assert.True(setup.IsSuccess, setup.Error);
        Assert.Equal("provision", setup.GetValueOrThrow().Command);
    }

    [Fact]
    public void ArgumentParser_NoProvisionFlag_IsParsedForDoctorAndBuild()
    {
        var doctor = ArgumentParser.Parse(["doctor", "--no-provision"]);
        Assert.True(doctor.IsSuccess, doctor.Error);
        Assert.True(doctor.GetValueOrThrow().NoProvision);

        var build = ArgumentParser.Parse(["build", "--no-provision", "--dry-run"]);
        Assert.True(build.IsSuccess, build.Error);
        Assert.True(build.GetValueOrThrow().NoProvision);
        Assert.True(build.GetValueOrThrow().DryRun);

        var other = ArgumentParser.Parse(["doctor", "--json"]);
        Assert.False(other.GetValueOrThrow().NoProvision);
    }

    [Fact]
    public void Doctor_EmulatorDefaultLookup_HasNoPersonalPaths()
    {
        var previous = Environment.GetEnvironmentVariable(DoctorCommand.EmulatorEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(DoctorCommand.EmulatorEnvironmentVariable, null);
            var check = DoctorCommand.CheckNexiumEmulator(new CommandOptions());
            Assert.Equal("nexium", check.Id);
            Assert.DoesNotContain("DreadLord", check.Details, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"C:\Users", check.Details, StringComparison.OrdinalIgnoreCase);
            if (check.Hint is not null)
            {
                Assert.DoesNotContain("DreadLord", check.Hint, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(DoctorCommand.EmulatorEnvironmentVariable, previous);
        }
    }

    [Fact]
    public async Task ProvisionCommand_DryRun_OnWindows_PrintsProvisionPlan()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var result = await CliRunner.RunAsync("provision", "--dry-run");
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("provision: ", result.StdErr);
        Assert.Contains("dry-run:", result.StdErr);
        Assert.DoesNotContain("Linux and macOS only", result.StdErr);
    }
}
