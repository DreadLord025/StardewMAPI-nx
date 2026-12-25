using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class WindowsReleaseProvisioningTests
{
    private static ProvisionProbe WindowsProbe(string toolsRoot, string downloadsRoot) => new()
    {
        Platform = "win-x64",
        ToolsRoot = toolsRoot,
        DownloadsRoot = downloadsRoot,
        BashAvailable = true,
        DotNetExecutable = null,
        DotNetVersion = null,
        PythonExecutable = null,
        PythonVersion = null,
        EngineKind = null,
        EngineExecutable = null,
        EngineDaemonReady = false,
        ImagePresent = false,
        NeedContainer = true,
        AllowPortableEngine = false,
    };

    private static string[] Lines(ProvisionPlan plan) => plan.LogLines.SelectMany(line => line.Split('\n')).ToArray();

    [Fact]
    public void WindowsPlanner_MissingTools_PlansZipDotNet_PortablePython_AndDockerDesktopInstaller()
    {
        using var temp = new TemporaryDirectory();
        var toolsRoot = Path.Combine(temp.Path, "data", "tools");
        var downloadsRoot = Path.Combine(temp.Path, "data", "downloads");

        var plan = ProvisionPlanner.CreatePlan(WindowsProbe(toolsRoot, downloadsRoot), BuildOrchestrator.DefaultDockerImage);
        var lines = string.Join("\n", Lines(plan));

        Assert.True(plan.HasWork);
        Assert.False(plan.RequiresManualAction);

        var dotnet = plan.Steps.Single(step => step.ToolId == "dotnet");
        Assert.Equal(ProvisionStepKind.Download, dotnet.Kind);
        Assert.StartsWith(toolsRoot, dotnet.InstallDir);
        Assert.EndsWith(ProvisionCatalog.DotNetSdkVersion, dotnet.InstallDir);
        Assert.Equal(ProvisionArchiveFormat.Zip, dotnet.Archive!.Format);
        Assert.Equal("dotnet.exe", dotnet.Archive.ExecutableRelativePath);
        Assert.EndsWith("dotnet-sdk-11.0.101-win-x64.zip", dotnet.Archive.Url);
        Assert.Equal("sha512", dotnet.Archive.ChecksumAlgorithm);
        Assert.Equal("990af75124d50732a6a9455cef83ed6bdccb47e46a0aec558cddebcc7767efb7e2d84e1464dbf14f9343d00fbbee24ab43d3a82be0752e0736103a6be73d788f", dotnet.Archive.Checksum);
        Assert.Contains("no administrator rights needed", lines);
        Assert.Contains("will now be downloaded and configured automatically", lines);
        Assert.Contains($"install dir: {dotnet.InstallDir}", lines);
        Assert.Contains($"source: {dotnet.Archive.Url} (sha512 {dotnet.Archive.Checksum})", lines);

        var python = plan.Steps.Single(step => step.ToolId == "python");
        Assert.Equal(ProvisionStepKind.Download, python.Kind);
        Assert.StartsWith(toolsRoot, python.InstallDir);
        Assert.EndsWith(ProvisionCatalog.PythonVersion, python.InstallDir);
        Assert.Equal(ProvisionArchiveFormat.TarGz, python.Archive!.Format);
        Assert.Equal("python", python.Archive.StripRoot);
        Assert.Equal("python.exe", python.Archive.ExecutableRelativePath);
        Assert.Contains("cpython-3.12.16%2B20261215-x86_64-pc-windows-msvc-install_only.tar.gz", python.Archive.Url);
        Assert.Equal("sha256", python.Archive.ChecksumAlgorithm);
        Assert.Equal("b5bd28026facbca690b9bd546d98e638a1fa9351298de0896f0d31073c4e7a81", python.Archive.Checksum);

        var docker = plan.Steps.Single(step => step.ToolId == "container-engine");
        Assert.Equal(ProvisionStepKind.InstallDockerDesktop, docker.Kind);
        Assert.Equal(downloadsRoot, docker.InstallDir);
        Assert.Contains("Docker Desktop will now be downloaded and installed automatically", lines);
        Assert.Contains("silent install needs administrator approval", lines);
        Assert.Contains(Path.Combine(downloadsRoot, "Docker Desktop Installer.exe"), lines);
        Assert.Contains("https://desktop.docker.com/win/main/amd64/Docker%20Desktop%20Installer.exe", lines);
        Assert.Contains("missing: Docker Desktop", lines);

        var image = plan.Steps.Single(step => step.ToolId == "toolchain-image");
        Assert.Equal(ProvisionStepKind.BuildImage, image.Kind);
        Assert.Equal("docker", image.EngineKind);
        Assert.Contains("after Docker Desktop is running", lines);
        Assert.Contains("build_release_sdk_image.sh", lines);
        Assert.Contains(BuildOrchestrator.DefaultDockerImage, lines);
    }

    [Fact]
    public void WindowsPlanner_MissingBash_IsManualWithGitBashHint()
    {
        using var temp = new TemporaryDirectory();
        var probe = WindowsProbe(Path.Combine(temp.Path, "tools"), Path.Combine(temp.Path, "downloads")) with { BashAvailable = false };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);

        var bash = plan.Steps.Single(step => step.ToolId == "bash");
        Assert.Equal(ProvisionStepKind.Manual, bash.Kind);
        Assert.Contains("Git Bash", string.Join("\n", bash.LogLines));
        Assert.DoesNotContain("sudo apt install", string.Join("\n", bash.LogLines));
        Assert.True(plan.RequiresManualAction);
    }

    [Fact]
    public void WindowsPlanner_DockerCliWithoutDaemon_IsManualStartDockerDesktop()
    {
        using var temp = new TemporaryDirectory();
        var probe = WindowsProbe(Path.Combine(temp.Path, "tools"), Path.Combine(temp.Path, "downloads")) with
        {
            BashAvailable = true,
            DotNetExecutable = @"C:\Program Files\dotnet\dotnet.exe",
            DotNetVersion = "11.0.101",
            PythonExecutable = @"C:\tools\python.exe",
            PythonVersion = "3.12.16",
            EngineKind = "docker",
            EngineExecutable = @"C:\Program Files\Docker\Docker\resources\bin\docker.exe",
            EngineDaemonReady = false,
            EngineProblem = "pipe not found",
        };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);
        var engine = plan.Steps.Single(step => step.ToolId == "container-engine");
        var text = string.Join("\n", engine.LogLines);

        Assert.Equal(ProvisionStepKind.Manual, engine.Kind);
        Assert.Contains("start Docker Desktop", text);
        Assert.Contains("pipe not found", text);
        Assert.Contains("--no-docker", text);
        Assert.True(plan.RequiresManualAction);
        Assert.DoesNotContain(plan.Steps, step => step.Kind == ProvisionStepKind.InstallDockerDesktop);
    }

    [Fact]
    public void WindowsPlanner_DockerReadyImageMissing_PlansImageBuildOnly()
    {
        using var temp = new TemporaryDirectory();
        var probe = WindowsProbe(Path.Combine(temp.Path, "tools"), Path.Combine(temp.Path, "downloads")) with
        {
            DotNetExecutable = @"C:\Program Files\dotnet\dotnet.exe",
            DotNetVersion = "11.0.101",
            PythonExecutable = @"C:\tools\python.exe",
            PythonVersion = "3.12.16",
            EngineKind = "docker",
            EngineExecutable = @"C:\Program Files\Docker\Docker\resources\bin\docker.exe",
            EngineVersion = "Docker version 29.10.1",
            EngineDaemonReady = true,
            ImagePresent = false,
        };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);

        Assert.DoesNotContain(plan.Steps, step => step.Kind == ProvisionStepKind.InstallDockerDesktop);
        var image = plan.Steps.Single(step => step.ToolId == "toolchain-image");
        Assert.Equal(ProvisionStepKind.BuildImage, image.Kind);
        Assert.Equal("docker", image.EngineKind);
        Assert.True(plan.HasWork);
        Assert.False(plan.RequiresManualAction);
    }

    [Fact]
    public void WindowsPlanner_AllToolsPresent_ReportsOkAndNoWork()
    {
        using var temp = new TemporaryDirectory();
        var probe = WindowsProbe(Path.Combine(temp.Path, "tools"), Path.Combine(temp.Path, "downloads")) with
        {
            DotNetExecutable = @"C:\Program Files\dotnet\dotnet.exe",
            DotNetVersion = "11.0.101",
            PythonExecutable = @"C:\tools\python.exe",
            PythonVersion = "3.12.16",
            EngineKind = "docker",
            EngineExecutable = @"C:\Program Files\Docker\Docker\resources\bin\docker.exe",
            EngineVersion = "Docker version 29.10.1",
            EngineDaemonReady = true,
            ImagePresent = true,
        };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);
        var lines = string.Join("\n", plan.LogLines);

        Assert.False(plan.HasWork);
        Assert.False(plan.RequiresManualAction);
        Assert.Contains("ok: .NET SDK 11.0.101", lines);
        Assert.Contains("ok: Python 3.12.16", lines);
        Assert.Contains("ok: container engine docker", lines);
        Assert.Contains("is present", lines);
    }

    [Fact]
    public void WindowsPlanner_UnknownWindowsArch_ManualToolsAndDockerInstaller()
    {
        using var temp = new TemporaryDirectory();
        var probe = WindowsProbe(Path.Combine(temp.Path, "tools"), Path.Combine(temp.Path, "downloads")) with { Platform = "win-arm64" };
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);

        Assert.Equal(ProvisionStepKind.Manual, plan.Steps.Single(step => step.ToolId == "dotnet").Kind);
        Assert.Equal(ProvisionStepKind.Manual, plan.Steps.Single(step => step.ToolId == "python").Kind);
        Assert.Equal(ProvisionStepKind.InstallDockerDesktop, plan.Steps.Single(step => step.ToolId == "container-engine").Kind);
    }

    [Fact]
    public void DockerDesktopInstallArguments_AreSilentAndAcceptLicense()
    {
        Assert.Equal(new[] { "install", "--quiet", "--accept-license" }, ToolProvisioner.DockerDesktopInstallArguments);
    }

    private sealed class FakeDownloader : IProvisionDownloader
    {
        private readonly byte[] _bytes;

        public FakeDownloader(byte[] bytes) => _bytes = bytes;

        public int Calls { get; private set; }

        public Uri? LastUrl { get; private set; }

        public Task DownloadAsync(Uri url, string destinationPath, Action<long, long?> progress, CancellationToken ct)
        {
            Calls++;
            LastUrl = url;
            File.WriteAllBytes(destinationPath, _bytes);
            progress(_bytes.Length, _bytes.Length);
            return Task.CompletedTask;
        }
    }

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

    [Fact]
    public async Task InstallArchive_Zip_ExtractsWindowsLayout_AndReusesInstall()
    {
        using var temp = new TemporaryDirectory();
        var toolsRoot = Path.Combine(temp.Path, "tools");
        var payload = Zip(("dotnet.exe", "MZ"), ("sdk/11.0.101/dotnet.dll", "dll"));
        var archive = new ProvisionToolArchive(
            "dotnet",
            "test sdk",
            ProvisionCatalog.DotNetSdkVersion,
            "win-x64",
            "https://example.invalid/dotnet-sdk.zip",
            "sha256",
            Convert.ToHexStringLower(SHA256.HashData(payload)),
            $"dotnet/{ProvisionCatalog.DotNetSdkVersion}",
            StripRoot: null,
            ExecutableRelativePath: "dotnet.exe",
            Format: ProvisionArchiveFormat.Zip);
        var step = new ProvisionStep
        {
            ToolId = "dotnet",
            Title = archive.Title,
            Kind = ProvisionStepKind.Download,
            InstallDir = Path.Combine(toolsRoot, archive.InstallDirectoryName),
            Archive = archive,
        };
        var downloader = new FakeDownloader(payload);
        using var logWriter = new StringWriter();

        var first = await ToolProvisioner.InstallArchiveAsync(step, toolsRoot, downloader, logWriter, CancellationToken.None);

        Assert.Equal(step.InstallDir, first);
        Assert.True(File.Exists(Path.Combine(first!, "dotnet.exe")));
        Assert.True(File.Exists(Path.Combine(first!, "sdk", "11.0.101", "dotnet.dll")));
        Assert.True(File.Exists(Path.Combine(first!, ".provisioned")));
        Assert.Contains("verifying sha256", logWriter.ToString());
        Assert.Contains($"installed: {archive.Title}", logWriter.ToString());
        Assert.Equal(1, downloader.Calls);
        Assert.False(File.Exists(Path.Combine(toolsRoot, "downloads", "dotnet-sdk.zip")));

        logWriter.GetStringBuilder().Clear();
        var second = await ToolProvisioner.InstallArchiveAsync(step, toolsRoot, downloader, logWriter, CancellationToken.None);

        Assert.Equal(first, second);
        Assert.Equal(1, downloader.Calls);
        Assert.Contains("already installed", logWriter.ToString());
    }

    [Fact]
    public async Task InstallArchive_Zip_ChecksumMismatch_DiscardsDownload()
    {
        using var temp = new TemporaryDirectory();
        var toolsRoot = Path.Combine(temp.Path, "tools");
        var payload = Zip(("dotnet.exe", "MZ"));
        var archive = new ProvisionToolArchive(
            "dotnet",
            "test sdk",
            ProvisionCatalog.DotNetSdkVersion,
            "win-x64",
            "https://example.invalid/dotnet-sdk.zip",
            "sha256",
            new string('0', 64),
            $"dotnet/{ProvisionCatalog.DotNetSdkVersion}",
            StripRoot: null,
            ExecutableRelativePath: "dotnet.exe",
            Format: ProvisionArchiveFormat.Zip);
        var step = new ProvisionStep
        {
            ToolId = "dotnet",
            Title = archive.Title,
            Kind = ProvisionStepKind.Download,
            InstallDir = Path.Combine(toolsRoot, "dotnet", ProvisionCatalog.DotNetSdkVersion),
            Archive = archive,
        };
        using var logWriter = new StringWriter();

        var result = await ToolProvisioner.InstallArchiveAsync(step, toolsRoot, new FakeDownloader(payload), logWriter, CancellationToken.None);

        Assert.Null(result);
        Assert.False(Directory.Exists(step.InstallDir));
        Assert.Contains("mismatch", logWriter.ToString());
    }

    [Fact]
    public async Task DownloadDockerDesktopInstaller_UsesDownloadsDir_AndLogsSha256()
    {
        using var temp = new TemporaryDirectory();
        var downloads = Path.Combine(temp.Path, "downloads");
        var payload = Encoding.UTF8.GetBytes("fake docker desktop installer");
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));
        var step = new ProvisionStep
        {
            ToolId = "container-engine",
            Title = "Docker Desktop",
            Kind = ProvisionStepKind.InstallDockerDesktop,
            InstallDir = downloads,
        };
        var downloader = new FakeDownloader(payload);
        using var logWriter = new StringWriter();

        var path = await ToolProvisioner.DownloadDockerDesktopInstallerAsync(step, downloader, logWriter, CancellationToken.None);

        var expectedPath = Path.Combine(downloads, "Docker Desktop Installer.exe");
        Assert.Equal(expectedPath, path);
        Assert.Equal(payload, File.ReadAllBytes(expectedPath));
        Assert.Equal("https://desktop.docker.com/win/main/amd64/Docker%20Desktop%20Installer.exe", downloader.LastUrl!.AbsoluteUri);
        var log = logWriter.ToString();
        Assert.Contains("downloading Docker Desktop:", log);
        Assert.Contains($"sha256 {expectedHash}", log);
        Assert.Contains("save to:", log);
        Assert.Equal(1, downloader.Calls);

        logWriter.GetStringBuilder().Clear();
        var again = await ToolProvisioner.DownloadDockerDesktopInstallerAsync(step, downloader, logWriter, CancellationToken.None);
        Assert.Equal(expectedPath, again);
        Assert.Equal(1, downloader.Calls);
        Assert.Contains("using existing installer", logWriter.ToString());
    }

    [Fact]
    public async Task ExecuteWindowsPlanAsync_LogsReadyOrManualAction()
    {
        using var temp = new TemporaryDirectory();
        var toolsRoot = Path.Combine(temp.Path, "tools");
        var probe = WindowsProbe(toolsRoot, Path.Combine(temp.Path, "downloads"));
        var readyPlan = new ProvisionPlan
        {
            Steps =
            [
                new ProvisionStep
                {
                    ToolId = "dotnet",
                    Title = ".NET SDK 11.0.101",
                    Kind = ProvisionStepKind.Present,
                    LogLines = ["provision: ok: .NET SDK 11.0.101"],
                },
            ],
        };
        using var readyLog = new StringWriter();
        var ready = await ToolProvisioner.ExecuteWindowsPlanAsync(readyPlan, probe, null, toolsRoot, readyLog, CancellationToken.None);
        Assert.Equal(0, ready.ExitCode);
        Assert.Contains("all required tools are ready", readyLog.ToString());

        var manualPlan = new ProvisionPlan
        {
            Steps =
            [
                new ProvisionStep
                {
                    ToolId = "bash",
                    Title = "bash",
                    Kind = ProvisionStepKind.Manual,
                    LogLines = ["provision: missing: bash"],
                },
            ],
        };
        using var manualLog = new StringWriter();
        var manual = await ToolProvisioner.ExecuteWindowsPlanAsync(manualPlan, probe, null, toolsRoot, manualLog, CancellationToken.None);
        Assert.Equal(3, manual.ExitCode);
        Assert.Contains("manual action required (exit code 3)", manualLog.ToString());
    }

    [Fact]
    public async Task ExecuteWindowsPlanAsync_SkipsImageBuildWhenEngineNotReady()
    {
        using var temp = new TemporaryDirectory();
        var toolsRoot = Path.Combine(temp.Path, "tools");
        var probe = WindowsProbe(toolsRoot, Path.Combine(temp.Path, "downloads"));
        var plan = new ProvisionPlan
        {
            Steps =
            [
                new ProvisionStep
                {
                    ToolId = "toolchain-image",
                    Title = "Toolchain image",
                    Kind = ProvisionStepKind.BuildImage,
                    EngineKind = "docker",
                    LogLines = ["provision: missing: Toolchain image"],
                },
            ],
        };
        using var log = new StringWriter();

        var outcome = await ToolProvisioner.ExecuteWindowsPlanAsync(plan, probe, temp.Path, toolsRoot, log, CancellationToken.None);

        Assert.Equal(3, outcome.ExitCode);
        Assert.Contains("skipped: building the toolchain image needs a working container engine", log.ToString());
    }
}
