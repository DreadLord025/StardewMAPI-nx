using System.IO.Compression;
using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class ProvisioningGuiTests
{
    [Fact]
    public void PlanManualPreflight_UsesCliProvisionArguments_WhenCliExists()
    {
        var plan = ProvisioningPolicy.PlanManualPreflight("/repo/bin/stardewmapi-nx", cliExists: true, _ => null);

        Assert.True(plan.ShouldRun);
        Assert.Null(plan.SkipReason);
        Assert.Equal("/repo/bin/stardewmapi-nx", plan.CliPath);
        Assert.Equal(new[] { "provision", "--no-color" }, plan.Arguments);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("YES")]
    public void PlanManualPreflight_SkipsWhenProvisioningDisabled(string value)
    {
        var plan = ProvisioningPolicy.PlanManualPreflight(
            "/repo/bin/stardewmapi-nx",
            cliExists: true,
            name => name == ProvisioningPolicy.SkipEnvironmentVariable ? value : null);

        Assert.False(plan.ShouldRun);
        Assert.Contains("STARDEWMAPI_NX_NO_PROVISION", plan.SkipReason);
        Assert.Empty(plan.Arguments);
    }

    [Fact]
    public void PlanManualPreflight_SkipsWhenCliMissing()
    {
        var plan = ProvisioningPolicy.PlanManualPreflight(null, cliExists: false, _ => null);

        Assert.False(plan.ShouldRun);
        Assert.Contains("CLI", plan.SkipReason);
    }

    [Fact]
    public void ApplyAutoProvisionEnvironment_ForcesCliHookUnlessUserSetIt()
    {
        var environment = new Dictionary<string, string>();
        ProvisioningPolicy.ApplyAutoProvisionEnvironment(environment, "1", _ => null);
        Assert.Equal("1", environment[ProvisioningPolicy.ForceEnvironmentVariable]);

        var userSet = new Dictionary<string, string>();
        ProvisioningPolicy.ApplyAutoProvisionEnvironment(userSet, "1", name => name == ProvisioningPolicy.ForceEnvironmentVariable ? "0" : null);
        Assert.False(userSet.ContainsKey(ProvisioningPolicy.ForceEnvironmentVariable));

        var nullable = new Dictionary<string, string?>();
        ProvisioningPolicy.ApplyAutoProvisionEnvironment(nullable, "1", _ => null);
        Assert.Equal("1", nullable[ProvisioningPolicy.ForceEnvironmentVariable]);
    }

    [Fact]
    public void ProvisionedTools_Discover_ExposesUnixLayouts()
    {
        using var temp = new TemporaryDirectory();
        var tools = temp.Combine("tools");
        var dotnetDir = Path.Combine(tools, "dotnet", "11.0.101");
        var pythonDir = Path.Combine(tools, "python", "3.12.16", "python");
        var shimDir = Path.Combine(tools, "engine", "bin");
        var podmanDir = Path.Combine(tools, "podman", "6.2.1", "podman-linux-amd64", "usr", "local", "bin");
        var existing = new[]
        {
            Path.Combine(dotnetDir, "dotnet"),
            Path.Combine(pythonDir, "bin", "python3"),
            Path.Combine(shimDir, "docker"),
            Path.Combine(podmanDir, "podman"),
        };

        var discovered = ProvisionedTools.Discover(
            tools,
            isWindows: false,
            fileExists: path => existing.Contains(path),
            getDirectories: path => path switch
            {
                _ when path == Path.Combine(tools, "dotnet") => [dotnetDir],
                _ when path == Path.Combine(tools, "python") => [Path.Combine(tools, "python", "3.12.16")],
                _ when path == Path.Combine(tools, "podman") => [Path.Combine(tools, "podman", "6.2.1")],
                _ when path == Path.Combine(tools, "podman", "6.2.1") => [Path.Combine(tools, "podman", "6.2.1", "podman-linux-amd64")],
                _ => [],
            });

        Assert.Equal(dotnetDir, discovered.Variables["DOTNET_ROOT"]);
        Assert.Equal(Path.Combine(dotnetDir, "dotnet"), discovered.Variables["DOTNET"]);
        Assert.Equal(Path.Combine(dotnetDir, "dotnet"), discovered.Variables["STARDEWMAPI_NX_DOTNET"]);
        Assert.Equal(Path.Combine(pythonDir, "bin", "python3"), discovered.Variables["STARDEWMAPI_NX_PYTHON"]);
        Assert.Equal(Path.Combine(shimDir, "docker"), discovered.Variables["DOCKER"]);
        Assert.Contains(dotnetDir, discovered.PathDirectories);
        Assert.Contains(Path.Combine(pythonDir, "bin"), discovered.PathDirectories);
        Assert.Contains(shimDir, discovered.PathDirectories);
        Assert.Contains(podmanDir, discovered.PathDirectories);
    }

    [Fact]
    public void ProvisionedTools_Discover_ExposesWindowsLayouts()
    {
        using var temp = new TemporaryDirectory();
        var tools = temp.Combine("tools");
        var dotnetDir = Path.Combine(tools, "dotnet", "11.0.101");
        var pythonDir = Path.Combine(tools, "python", "3.12.16", "python");
        var existing = new[]
        {
            Path.Combine(dotnetDir, "dotnet.exe"),
            Path.Combine(pythonDir, "python.exe"),
        };

        var discovered = ProvisionedTools.Discover(
            tools,
            isWindows: true,
            fileExists: path => existing.Contains(path),
            getDirectories: path => path switch
            {
                _ when path == Path.Combine(tools, "dotnet") => [dotnetDir],
                _ when path == Path.Combine(tools, "python") => [Path.Combine(tools, "python", "3.12.16")],
                _ => [],
            });

        Assert.Equal(Path.Combine(dotnetDir, "dotnet.exe"), discovered.Variables["STARDEWMAPI_NX_DOTNET"]);
        Assert.Equal(Path.Combine(pythonDir, "python.exe"), discovered.Variables["STARDEWMAPI_NX_PYTHON"]);
        Assert.Contains(dotnetDir, discovered.PathDirectories);
        Assert.Contains(pythonDir, discovered.PathDirectories);
        Assert.False(discovered.Variables.ContainsKey("DOCKER"));
    }

    [Fact]
    public void ProvisionedTools_Discover_PicksHighestSemanticVersion()
    {
        using var temp = new TemporaryDirectory();
        var tools = temp.Combine("tools");
        var dotnetOld = Path.Combine(tools, "dotnet", "9.0.100");
        var dotnetNew = Path.Combine(tools, "dotnet", "11.0.101");
        var pythonOld = Path.Combine(tools, "python", "3.9.8", "python");
        var pythonNew = Path.Combine(tools, "python", "3.12.16", "python");
        var existing = new HashSet<string>
        {
            Path.Combine(dotnetOld, "dotnet.exe"),
            Path.Combine(dotnetNew, "dotnet.exe"),
            Path.Combine(pythonOld, "python.exe"),
            Path.Combine(pythonNew, "python.exe"),
        };

        var discovered = ProvisionedTools.Discover(
            tools,
            isWindows: true,
            fileExists: path => existing.Contains(path),
            getDirectories: path => path switch
            {
                _ when path == Path.Combine(tools, "dotnet") => [dotnetOld, dotnetNew],
                _ when path == Path.Combine(tools, "python") => [Path.Combine(tools, "python", "3.9.8"), Path.Combine(tools, "python", "3.12.16")],
                _ => [],
            });

        Assert.Equal(dotnetNew, discovered.Variables["DOTNET_ROOT"]);
        Assert.Equal(Path.Combine(dotnetNew, "dotnet.exe"), discovered.Variables["STARDEWMAPI_NX_DOTNET"]);
        Assert.Equal(Path.Combine(pythonNew, "python.exe"), discovered.Variables["STARDEWMAPI_NX_PYTHON"]);
    }

    [Fact]
    public void ProvisionedTools_ApplyToProcess_PreservesUserVariables_AndAppendsMissingPathEntries()
    {
        using var temp = new TemporaryDirectory();
        var tools = temp.Combine("tools");
        var dotnetDir = Path.Combine(tools, "dotnet", "11.0.101");
        var pythonDir = Path.Combine(tools, "python", "3.12.16", "python");
        Directory.CreateDirectory(dotnetDir);
        Directory.CreateDirectory(pythonDir);
        File.WriteAllText(Path.Combine(dotnetDir, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), "fake");
        File.WriteAllText(Path.Combine(pythonDir, OperatingSystem.IsWindows() ? "python.exe" : "bin"), "fake");
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Path.Combine(pythonDir, "bin"));
            File.WriteAllText(Path.Combine(pythonDir, "bin", "python3"), "fake");
        }

        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DOTNET"] = "/custom/dotnet",
            ["PATH"] = "/usr/bin" + Path.PathSeparator + "/bin",
        };
        string? Get(string name) => env.TryGetValue(name, out var value) ? value : null;
        void Set(string name, string? value)
        {
            if (value is null) env.Remove(name); else env[name] = value;
        }

        ProvisionedTools.ApplyToProcess(tools, OperatingSystem.IsWindows(), Get, Set);

        Assert.Equal("/custom/dotnet", env["DOTNET"]); // user override wins: no conflicting STARDEWMAPI_NX_DOTNET alias is injected
        Assert.False(env.ContainsKey("STARDEWMAPI_NX_DOTNET"));
        Assert.False(env.ContainsKey("DOTNET_ROOT"));
        var pathEntries = env["PATH"].Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["/usr/bin", "/bin"], pathEntries.Take(2));
        Assert.DoesNotContain(dotnetDir, pathEntries);
        Assert.Contains(pythonDir, pathEntries);
    }

    [Fact]
    public void ProvisionedTools_ApplyToProcess_InjectsDotnetWhenUserHasNotConfiguredIt()
    {
        using var temp = new TemporaryDirectory();
        var tools = temp.Combine("tools");
        var dotnetDir = Path.Combine(tools, "dotnet", "11.0.101");
        var pythonDir = Path.Combine(tools, "python", "3.12.16", "python");
        Directory.CreateDirectory(dotnetDir);
        Directory.CreateDirectory(Path.Combine(pythonDir, "bin"));
        var dotnetExe = Path.Combine(dotnetDir, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        var pythonExe = OperatingSystem.IsWindows() ? Path.Combine(pythonDir, "python.exe") : Path.Combine(pythonDir, "bin", "python3");
        File.WriteAllText(dotnetExe, "fake");
        File.WriteAllText(pythonExe, "fake");

        var env = new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = "/usr/bin" };
        string? Get(string name) => env.TryGetValue(name, out var value) ? value : null;
        void Set(string name, string? value)
        {
            if (value is null) env.Remove(name); else env[name] = value;
        }

        ProvisionedTools.ApplyToProcess(tools, OperatingSystem.IsWindows(), Get, Set);

        Assert.Equal(dotnetExe, env["DOTNET"]);
        Assert.Equal(dotnetExe, env["STARDEWMAPI_NX_DOTNET"]);
        Assert.Equal(dotnetDir, env["DOTNET_ROOT"]);
        Assert.Contains(dotnetDir, env["PATH"].Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(Path.GetDirectoryName(pythonExe)!, env["PATH"].Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void ProvisionedTools_Discover_ExposesUnversionedMacOsLayouts()
    {
        using var temp = new TemporaryDirectory();
        var tools = temp.Combine("tools");
        var dotnetDir = Path.Combine(tools, "dotnet");
        var pythonRoot = Path.Combine(tools, "python");
        var existing = new[]
        {
            Path.Combine(dotnetDir, "dotnet"),
            Path.Combine(pythonRoot, "bin", "python3"),
        };

        var discovered = ProvisionedTools.Discover(
            tools,
            isWindows: false,
            fileExists: path => existing.Contains(path),
            getDirectories: _ => []);

        Assert.Equal(dotnetDir, discovered.Variables["DOTNET_ROOT"]);
        Assert.Equal(Path.Combine(dotnetDir, "dotnet"), discovered.Variables["STARDEWMAPI_NX_DOTNET"]);
        Assert.Equal(Path.Combine(pythonRoot, "bin", "python3"), discovered.Variables["STARDEWMAPI_NX_PYTHON"]);
        Assert.Contains(dotnetDir, discovered.PathDirectories);
        Assert.Contains(Path.Combine(pythonRoot, "bin"), discovered.PathDirectories);
    }

    [Fact]
    public void OperationGate_AllowsOnlyOneConcurrentOperation()
    {
        var gate = new OperationGate();
        Assert.False(gate.IsActive);
        Assert.True(gate.TryEnter());
        Assert.True(gate.IsActive);
        Assert.False(gate.TryEnter());

        var contenders = 0;
        Parallel.For(0, 8, _ =>
        {
            if (gate.TryEnter())
            {
                Interlocked.Increment(ref contenders);
            }
        });
        Assert.Equal(0, contenders);

        gate.Exit();
        Assert.False(gate.IsActive);
        Assert.True(gate.TryEnter());
        gate.Exit();
    }

    [Fact]
    public void ProvisionedTools_Discover_EmptyWhenNothingInstalled()
    {
        using var temp = new TemporaryDirectory();
        var discovered = ProvisionedTools.Discover(temp.Combine("tools"), isWindows: false, _ => false, _ => []);
        Assert.Empty(discovered.Variables);
        Assert.Empty(discovered.PathDirectories);
    }

    [Fact]
    public void UserDataPaths_ResolvePortableRootsPerPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(
                Path.Combine(@"C:\Users\alice\AppData\Local", "StardewMAPI-nx"),
                UserDataPaths.ResolveDataRoot(null, @"C:\Users\alice", isWindows: true, isMacOS: false, @"C:\Users\alice\AppData\Local", null, null));
        }
        else
        {
            Assert.Equal("/xdg/StardewMAPI-nx", UserDataPaths.ResolveDataRoot("/xdg", "/home/alice", isWindows: false, isMacOS: false, null, "/home/alice", null));
            Assert.Equal("/home/alice/.local/share/StardewMAPI-nx", UserDataPaths.ResolveDataRoot("relative/xdg", "/home/alice", isWindows: false, isMacOS: false, null, "/home/alice", null));
            Assert.Equal("/Users/alice/Library/Application Support/StardewMAPI-nx", UserDataPaths.ResolveDataRoot(null, "/Users/alice", isWindows: false, isMacOS: true, null, "/Users/alice", null));
        }
    }

    [Fact]
    public void CliDispatch_ClassifiesArgs()
    {
        Assert.Equal(GuiStartMode.Gui, CliDispatch.Classify([]).Mode);
        Assert.Equal(GuiStartMode.Cli, CliDispatch.Classify(["build", "--game-dir", "x"]).Mode);
        Assert.Equal(GuiStartMode.Cli, CliDispatch.Classify(["build", "--help"]).Mode);
        Assert.Equal(GuiStartMode.Cli, CliDispatch.Classify(["doctor"]).Mode);
        Assert.Equal(GuiStartMode.Cli, CliDispatch.Classify(["provision"]).Mode);
        Assert.Equal(GuiStartMode.ExtractRuntime, CliDispatch.Classify(["--extract-runtime", "dir"]).Mode);
        Assert.Equal(GuiStartMode.Help, CliDispatch.Classify(["--help"]).Mode);
        Assert.Equal(GuiStartMode.Help, CliDispatch.Classify(["help"]).Mode);
        Assert.Equal(GuiStartMode.Version, CliDispatch.Classify(["version"]).Mode);
        Assert.Equal(GuiStartMode.Version, CliDispatch.Classify(["--version"]).Mode);
        Assert.Equal(GuiStartMode.Version, CliDispatch.Classify(["-V"]).Mode);
        Assert.Equal(GuiStartMode.Cli, CliDispatch.Classify(["version", "--json"]).Mode);
        Assert.Equal(GuiStartMode.Cli, CliDispatch.Classify(["help", "build"]).Mode);
    }

    [Fact]
    public void CliDispatch_FindsBundledCliPerPlatform()
    {
        var unix = CliDispatch.FindBundledCli("/runtime", path => path == Path.Combine("/runtime", "bin", "stardewmapi-nx"), isWindows: false);
        Assert.Equal(Path.Combine("/runtime", "bin", "stardewmapi-nx"), unix);

        var windows = CliDispatch.FindBundledCli(@"C:\runtime", path => path == Path.Combine(@"C:\runtime", "bin", "stardewmapi-nx.exe"), isWindows: true);
        Assert.Equal(Path.Combine(@"C:\runtime", "bin", "stardewmapi-nx.exe"), windows);

        Assert.Null(CliDispatch.FindBundledCli("/runtime", _ => false, isWindows: false));
        Assert.Null(CliDispatch.FindBundledCli(null, _ => true, isWindows: false));
    }

    [Fact]
    public void CliLocator_ResolveInvocation_TreatsOnlyDllAsDotnet()
    {
        var dll = CliLocator.ResolveInvocation("/repo/stardewmapi-nx.dll");
        Assert.Equal("dotnet", dll.FileName);
        Assert.Equal(new[] { "/repo/stardewmapi-nx.dll" }, dll.PrefixArguments);

        var exe = CliLocator.ResolveInvocation(@"C:\repo\stardewmapi-nx.exe");
        Assert.Equal(@"C:\repo\stardewmapi-nx.exe", exe.FileName);
        Assert.Empty(exe.PrefixArguments);

        var unix = CliLocator.ResolveInvocation("/runtime/bin/stardewmapi-nx");
        Assert.Equal("/runtime/bin/stardewmapi-nx", unix.FileName);
        Assert.Empty(unix.PrefixArguments);
    }

    [Fact]
    public void CliLocator_FindCliDll_FallsBackToUnixBundledBinary()
    {
        using var temp = new TemporaryDirectory();
        var root = temp.Combine("repo");
        Directory.CreateDirectory(Path.Combine(root, "scripts"));
        Directory.CreateDirectory(Path.Combine(root, "external", "Switch-Smapi"));
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        File.WriteAllText(Path.Combine(root, "scripts", "stage_prepare.sh"), "#!/bin/sh\n");
        var bundled = Path.Combine(root, "bin", "stardewmapi-nx");
        File.WriteAllText(bundled, "binary");

        var before = new SystemProbe();
        if (before.IsWindows)
        {
            return; // the extensionless binary is only considered on Linux/macOS
        }

        var location = CliLocator.FindCliDll(before, root);
        Assert.Equal(bundled, location.Path);
        Assert.Equal("repo bin exe", location.Source);
    }

    [Fact]
    public void AvaloniaProject_TargetsPlainNet11WithoutWpf_AndIsInTheSolution()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StardewMAPI-nx.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var csproj = File.ReadAllText(Path.Combine(dir!.FullName, "src", "StardewMAPI.Nx.Gui.Avalonia", "StardewMAPI.Nx.Gui.Avalonia.csproj"));
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", csproj);
        Assert.Contains("Avalonia.Desktop", csproj);
        Assert.Contains("Avalonia.Themes.Fluent", csproj);
        Assert.Contains("StardewMAPI.Nx.Gui.Core.csproj", csproj);
        Assert.DoesNotContain("UseWPF", csproj);
        Assert.DoesNotContain("net11.0-windows", csproj);
        Assert.DoesNotContain("WindowsDesktop", csproj);
        Assert.Contains("StardewMAPI.Nx.release-payload.zip", csproj);
        // The version comes from src/Directory.Build.props (no stale 0.1.0 override).
        Assert.DoesNotContain("<Version>", csproj);

        var solution = File.ReadAllText(Path.Combine(dir.FullName, "StardewMAPI-nx.sln"));
        Assert.Contains("StardewMAPI.Nx.Gui.Avalonia\\StardewMAPI.Nx.Gui.Avalonia.csproj", solution);
    }

    [Fact]
    public void EmbeddedRuntime_MarksBundledCliExecutableOnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TemporaryDirectory();
        byte[] payload;
        using (var buffer = new MemoryStream())
        {
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("bin/stardewmapi-nx");
                using var stream = entry.Open();
                stream.Write("binary"u8);
            }

            payload = buffer.ToArray();
        }

        var extracted = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), temp.Combine("runtime"), null);
        var cli = Path.Combine(extracted, "bin", "stardewmapi-nx");
        var mode = File.GetUnixFileMode(cli);
        Assert.NotEqual(UnixFileMode.None, mode & UnixFileMode.UserExecute);
    }
}
