using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class CliDiscoveryTests
{
    [Fact]
    public void ParseBuildHelp_BaselineHelp_DoesNotAdvertiseNewFlags()
    {
        var caps = CliCapabilities.ParseBuildHelp(FakeRepo.BaselineHelp);

        Assert.False(caps.SupportsNsp);
        Assert.False(caps.SupportsKeys);
        Assert.False(caps.SupportsTitleId);
        Assert.False(caps.SupportsTitle);
        Assert.False(caps.SupportsTitleName);
        Assert.False(caps.SupportsIcon);
        Assert.False(caps.SupportsContentRoot);
        Assert.True(caps.SupportsFullModAot);
        Assert.True(caps.SupportsMinimalModAot);
        Assert.False(caps.SupportsJsonSaves);
        Assert.False(caps.SupportsAotMode);
        Assert.False(caps.SupportsLz4Xnb);
    }

    [Fact]
    public void ParseBuildHelp_NspHelp_AdvertisesAllNspFlags()
    {
        var caps = CliCapabilities.ParseBuildHelp(FakeRepo.NspHelp);

        Assert.True(caps.SupportsNsp);
        Assert.True(caps.SupportsKeys);
        Assert.True(caps.SupportsTitleId);
        Assert.True(caps.SupportsTitle);
        Assert.True(caps.SupportsIcon);
        Assert.True(caps.SupportsContentRoot);
        Assert.True(caps.SupportsFullModAot);
        Assert.True(caps.SupportsMinimalModAot);
        Assert.True(caps.SupportsJsonSaves);
        Assert.True(caps.SupportsAotMode);
        Assert.True(caps.SupportsLz4Xnb);
        Assert.False(caps.SupportsTitleName);
    }

    [Fact]
    public void ParseBuildHelp_DetectsModAotFlags_AsWholeTokens()
    {
        var caps = CliCapabilities.ParseBuildHelp("--full-aot-inputs --minimal-aot-inputs");
        Assert.True(caps.SupportsFullModAot);
        Assert.True(caps.SupportsMinimalModAot);

        var lookalike = CliCapabilities.ParseBuildHelp("--full-aot-inputs-extra --minimal-aot-inputs-extra --my-full-aot-inputs");
        Assert.False(lookalike.SupportsFullModAot);
        Assert.False(lookalike.SupportsMinimalModAot);
    }

    [Fact]
    public void ParseBuildHelp_DetectsAotModeFlag()
    {
        var withAotMode = CliCapabilities.ParseBuildHelp("--aot-mode <fast|optimized>   AOT profile");
        Assert.True(withAotMode.SupportsAotMode);
        Assert.False(withAotMode.SupportsNsp);

        var lookalike = CliCapabilities.ParseBuildHelp("--aot-mode-extra --my-aot-mode --aot-modes");
        Assert.False(lookalike.SupportsAotMode);
    }

    [Fact]
    public void ParseBuildHelp_FlagsMatchWholeTokensOnly()
    {
        var caps = CliCapabilities.ParseBuildHelp("--nsp-extra --my-nsp --keys-dir --title-name <name> --titles");

        Assert.False(caps.SupportsNsp);
        Assert.False(caps.SupportsKeys);
        Assert.False(caps.SupportsTitle);
        Assert.True(caps.SupportsTitleName);
    }

    [Fact]
    public void ParseBuildHelp_StripsAnsiAndHandlesNull()
    {
        var caps = CliCapabilities.ParseBuildHelp("\u001b[36m--nsp\u001b[0m build NSP\n  \u001b[33m--full-aot-inputs\u001b[0m\n  \u001b[33m--minimal-aot-inputs\u001b[0m");

        Assert.True(caps.SupportsNsp);
        Assert.True(caps.SupportsFullModAot);
        Assert.True(caps.SupportsMinimalModAot);
        Assert.Equal(CliCapabilities.None, CliCapabilities.ParseBuildHelp(null));
        Assert.Equal(CliCapabilities.None, CliCapabilities.ParseBuildHelp("   "));
    }

    [Fact]
    public void RepoLocator_WalksUpFromStartDirectory()
    {
        using var temp = new TemporaryDirectory();
        var repo = temp.Combine("repo");
        var nested = Path.Combine(repo, "a", "b", "c");
        var probe = new FakeProbe();
        probe.AddFile(Path.Combine(repo, "StardewMAPI-nx.sln"));
        probe.AddFile(Path.Combine(repo, "scripts", "stage_prepare.sh"));
        probe.AddDirectory(Path.Combine(repo, "scripts"));
        probe.AddDirectory(repo);
        probe.AddDirectory(Path.Combine(repo, "a"));
        probe.AddDirectory(Path.Combine(repo, "a", "b"));
        probe.AddDirectory(nested);

        var found = RepoLocator.FindRepoRoot(probe, configuredRoot: null, environmentRoot: null, startDirectories: [nested]);

        Assert.Equal(Path.GetFullPath(repo), found);
    }

    [Fact]
    public void RepoLocator_PrefersConfiguredThenEnvironment_AndIgnoresIncompleteCheckouts()
    {
        using var temp = new TemporaryDirectory();
        var configured = temp.Combine("configured");
        var environment = temp.Combine("environment");
        var probe = new FakeProbe();
        foreach (var root in new[] { configured, environment })
        {
            probe.AddFile(Path.Combine(root, "StardewMAPI-nx.sln"));
            probe.AddFile(Path.Combine(root, "scripts", "stage_prepare.sh"));
            probe.AddDirectory(Path.Combine(root, "scripts"));
        }

        Assert.Equal(Path.GetFullPath(configured), RepoLocator.FindRepoRoot(probe, configured, environment, []));
        Assert.Equal(Path.GetFullPath(environment), RepoLocator.FindRepoRoot(probe, temp.Combine("missing"), environment, []));

        probe.RemoveFile(Path.Combine(environment, "scripts", "stage_prepare.sh"));
        Assert.Null(RepoLocator.FindRepoRoot(probe, temp.Combine("missing"), environment, [temp.Combine("empty")]));
    }

    [Fact]
    public void CliLocator_FindsRepoReleaseThenDebugThenConfigured()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp);
        var probe = repo.Probe;

        var release = CliLocator.FindCliDll(probe, repo.Root);
        Assert.Equal(repo.CliDll, release.Path);
        Assert.Equal("repo Release", release.Source);

        var debugDll = Path.Combine(repo.Root, "src", "StardewMAPI.Nx.Cli", "bin", "Debug", "net11.0", "stardewmapi-nx.dll");
        probe.RemoveFile(repo.CliDll);
        probe.AddFile(debugDll);
        var debug = CliLocator.FindCliDll(probe, repo.Root);
        Assert.Equal(Path.GetFullPath(debugDll), debug.Path);
        Assert.Equal("repo Debug", debug.Source);

        var relativeCustom = Path.Combine("tools", "cli", "stardewmapi-nx.dll");
        var customDll = Path.Combine(repo.Root, relativeCustom);
        probe.AddFile(customDll);
        var configured = CliLocator.FindCliDll(probe, repo.Root, relativeCustom);
        Assert.Equal(Path.GetFullPath(customDll), configured.Path);
        Assert.Equal("configured", configured.Source);

        var missing = CliLocator.FindCliDll(probe, repo.Root, "nope.dll");
        Assert.Null(missing.Path);
        Assert.True(missing.ConfiguredMissing);
    }

    [Fact]
    public void CliLocator_NoRepoAndNoOverride_ReturnsNull()
    {
        var probe = new FakeProbe();
        var location = CliLocator.FindCliDll(probe, null);
        Assert.Null(location.Path);
        Assert.False(location.ConfiguredMissing);
    }

    [Fact]
    public void CliLocator_ConfiguredRelativePathWithBackslashes_ResolvesUnderRepoOnEveryPlatform()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp);
        var customDll = Path.Combine(repo.Root, "tools", "cli", "stardewmapi-nx.dll");
        repo.Probe.AddFile(customDll);

        var location = CliLocator.FindCliDll(repo.Probe, repo.Root, @"tools\cli\stardewmapi-nx.dll");

        Assert.Equal(Path.GetFullPath(customDll), location.Path);
        Assert.Equal("configured", location.Source);
    }

    [Fact]
    public void ProbeCapabilities_RunsCliBuildHelp_AndReportsFailures()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);

        var caps = CliLocator.ProbeCapabilities(repo.Probe, repo.CliDll, out var error);
        Assert.Null(error);
        Assert.True(caps.SupportsNsp);
        Assert.True(caps.SupportsKeys);

        repo.Probe.SetRun("dotnet", [repo.CliDll, "build", "--help"], new ProcessProbeResult(true, 2, FakeRepo.BaselineHelp, "warning"));
        var fallback = CliLocator.ProbeCapabilities(repo.Probe, repo.CliDll, out var exitError);
        Assert.NotNull(exitError);
        Assert.Contains("code 2", exitError);
        Assert.False(fallback.SupportsNsp);

        repo.Probe.SetRun("dotnet", [repo.CliDll, "build", "--help"], ProcessProbeResult.NotFound);
        var missing = CliLocator.ProbeCapabilities(repo.Probe, repo.CliDll, out var missingError);
        Assert.NotNull(missingError);
        Assert.Equal(CliCapabilities.None, missing);
    }


    [Fact]
    public void ParseBuildHelp_DetectsJsonSavesFlag()
    {
        var baseline = CliCapabilities.ParseBuildHelp(FakeRepo.BaselineHelp);
        Assert.False(baseline.SupportsJsonSaves);

        var withJson = CliCapabilities.ParseBuildHelp("--json-saves   Generate SaveSerialization.dll and enable the json-saves pass");
        Assert.True(withJson.SupportsJsonSaves);
        Assert.False(withJson.SupportsNsp);
    }

    [Fact]
    public void ParseBuildHelp_DetectsLz4XnbFlag_AsWholeToken()
    {
        var withLz4 = CliCapabilities.ParseBuildHelp("""
              --lz4-xnb                    Opt-in: transcode XNB payloads LZX -> raw LZ4 at package/NSP time
              --lz4-xnb-categories <list>  With --lz4-xnb: comma-separated top-level Content folders (default: all)
            """);
        Assert.True(withLz4.SupportsLz4Xnb);
        Assert.False(withLz4.SupportsNsp);

        var categoriesOnly = CliCapabilities.ParseBuildHelp("--lz4-xnb-categories <list>  Content folders for the transcode");
        Assert.False(categoriesOnly.SupportsLz4Xnb);
    }

    [Fact]
    public void ParseBuildHelp_DetectsPerfLoggingFlags()
    {
        var withBoth = CliCapabilities.ParseBuildHelp("""
              --perf-logging    Force stage_patch performance diagnostics
              --no-perf-logging Disable stage_patch performance diagnostics
            """);
        Assert.True(withBoth.SupportsPerfLogging);

        var onlyOn = CliCapabilities.ParseBuildHelp("--perf-logging    Force stage_patch performance diagnostics");
        Assert.False(onlyOn.SupportsPerfLogging);
    }

    [Fact]
    public void ToolResolver_PrefersStarDewDotnetThenDotnetThenPath()
    {
        Assert.Equal("/opt/dotnet11/dotnet", ToolResolver.ResolveDotNetExecutable(name => name switch
        {
            "STARDEWMAPI_NX_DOTNET" => "/opt/dotnet11/dotnet",
            "DOTNET" => "/usr/bin/dotnet",
            _ => null,
        }));
        Assert.Equal(@"C:\dotnet\dotnet.exe", ToolResolver.ResolveDotNetExecutable(name => name switch
        {
            "DOTNET" => "\"C:\\dotnet\\dotnet.exe\"",
            _ => null,
        }));
        Assert.Equal("dotnet", ToolResolver.ResolveDotNetExecutable(_ => null));
        Assert.Equal("dotnet", ToolResolver.ResolveDotNetExecutable(_ => "  "));
    }

    [Fact]
    public void CliInvocation_ForDotnetDll_UsesResolvedHost()
    {
        var explicitHost = CliInvocation.ForDotnetDll("/repo/stardewmapi-nx.dll", "/opt/dotnet/dotnet");
        Assert.Equal("/opt/dotnet/dotnet", explicitHost.FileName);
        Assert.Equal(["/repo/stardewmapi-nx.dll"], explicitHost.PrefixArguments);

        var fallback = CliInvocation.ForDotnetDll("/repo/stardewmapi-nx.dll", " ");
        Assert.Equal("dotnet", fallback.FileName);
    }

    [Fact]
    public void RuntimeRootValidation_RejectsStaleRoots_AndAcceptsRepoOrBundledCli()
    {
        using var temp = new TemporaryDirectory();
        var probe = new FakeProbe();

        var stale = temp.Combine("stale-root");
        probe.AddDirectory(stale);
        Assert.False(RuntimeRootValidation.IsUsable(probe, stale));
        Assert.False(RuntimeRootValidation.IsUsable(probe, temp.Combine("missing-root")));
        Assert.False(RuntimeRootValidation.IsUsable(probe, null));

        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        Assert.True(RuntimeRootValidation.IsUsable(repo.Probe, repo.Root));

        var extracted = temp.Combine("extracted");
        probe.AddDirectory(extracted);
        probe.AddFile(Path.Combine(extracted, "bin", "stardewmapi-nx.exe"));
        Assert.True(RuntimeRootValidation.IsUsable(probe, extracted));
    }
}
