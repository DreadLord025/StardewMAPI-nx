using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class ReleaseBundleTests
{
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

    private static string ExpectedCacheDir(string cacheRoot, byte[] payload) =>
        Path.Combine(Path.GetFullPath(cacheRoot), Convert.ToHexStringLower(SHA256.HashData(payload))[..12]);

    private static PreflightCheck Find(PreflightReport report, string id) => report.Checks.Single(check => check.Id == id);

    [Fact]
    public void EnsureExtracted_ExtractsPayload_AndReusesCompleteCacheOnSecondRun()
    {
        using var temp = new TemporaryDirectory();
        var cache = temp.Combine("runtime");
        var payload = Zip(("scripts/stage_prepare.sh", "#!/bin/sh\n"), ("bin/stardewmapi-nx.exe", "MZ"), ("empty/", ""));

        var first = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, null);

        Assert.Equal(ExpectedCacheDir(cache, payload), first);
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

    [Fact]
    public void EnsureExtracted_ReplacesIncompleteCacheDirectory()
    {
        using var temp = new TemporaryDirectory();
        var cache = temp.Combine("runtime");
        var payload = Zip(("a.txt", "hello"));
        var target = ExpectedCacheDir(cache, payload);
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
    public void EnsureExtracted_RejectsEntriesThatEscapeTargetDirectory(string entryName)
    {
        using var temp = new TemporaryDirectory();
        var cache = temp.Combine("runtime");
        var payload = Zip(("ok.txt", "ok"), (entryName, "evil"));

        Assert.Throws<InvalidDataException>(() => EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, null));

        Assert.False(File.Exists(Path.Combine(temp.Path, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(cache, "evil.txt")));
        Assert.True(!Directory.Exists(cache) || Directory.GetFileSystemEntries(cache).Length == 0);
    }

    [Fact]
    public void EnsureExtracted_RejectsMissingOrEmptyPayload()
    {
        using var temp = new TemporaryDirectory();
        Assert.Throws<ArgumentNullException>(() => EmbeddedRuntime.EnsureExtracted(null, temp.Combine("runtime"), null));
        Assert.Throws<InvalidDataException>(() => EmbeddedRuntime.EnsureExtracted(new MemoryStream(), temp.Combine("runtime"), null));
    }

    [Fact]
    public void EmbeddedPayloadHelpers_ReturnMissing_WhenResourceIsAbsent()
    {
        var assembly = typeof(ReleaseBundleTests).Assembly;
        Assert.False(EmbeddedRuntime.HasPayload(assembly));
        Assert.Null(EmbeddedRuntime.FindPayloadResourceName(assembly));
        Assert.Null(EmbeddedRuntime.OpenPayload(assembly));
    }

    [Fact]
    public void ResolveInvocation_RunsExeDirectly_AndDllThroughDotnet()
    {
        var exe = CliLocator.ResolveInvocation(@"C:\bundle\bin\stardewmapi-nx.exe");
        Assert.Equal(@"C:\bundle\bin\stardewmapi-nx.exe", exe.FileName);
        Assert.Empty(exe.PrefixArguments);
        Assert.Equal(["build", "--help"], exe.WithArguments(["build", "--help"]));

        var dll = CliLocator.ResolveInvocation(@"C:\repo\stardewmapi-nx.dll");
        Assert.Equal("dotnet", dll.FileName);
        Assert.Equal([@"C:\repo\stardewmapi-nx.dll"], dll.PrefixArguments);
        Assert.Equal([@"C:\repo\stardewmapi-nx.dll", "build"], dll.WithArguments(["build"]));
    }

    [Fact]
    public void EnsureExtracted_ReExtracts_WhenCacheIsDamagedOrMarkerTampered()
    {
        using var temp = new TemporaryDirectory();
        var cache = temp.Combine("runtime");
        var payload = Zip(("scripts/stage_prepare.sh", "#!/bin/sh\n"), ("bin/stardewmapi-nx.exe", "MZ"));

        var extracted = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, null);
        var script = Path.Combine(extracted, "scripts", "stage_prepare.sh");
        var marker = Path.Combine(extracted, EmbeddedRuntime.MarkerFileName);

        // Same-size content tampering must be detected via the per-file hash in the marker manifest.
        File.WriteAllText(script, "#!/bin/evi\n");
        var logs = new List<string>();
        var repaired = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, logs.Add);
        Assert.Equal(extracted, repaired);
        Assert.Equal("#!/bin/sh\n", File.ReadAllText(script));
        Assert.Contains(logs, line => line.Contains("damaged", StringComparison.OrdinalIgnoreCase));

        // Deleted file with marker still present must trigger a repair too.
        File.Delete(Path.Combine(extracted, "bin", "stardewmapi-nx.exe"));
        var logs2 = new List<string>();
        EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, logs2.Add);
        Assert.True(File.Exists(Path.Combine(extracted, "bin", "stardewmapi-nx.exe")));
        Assert.Contains(logs2, line => line.Contains("damaged", StringComparison.OrdinalIgnoreCase));

        // Wrong marker payload hash must not be trusted.
        File.WriteAllText(marker, "deadbeef\n");
        var logs3 = new List<string>();
        EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, logs3.Add);
        Assert.Contains(logs3, line => line.Contains("damaged", StringComparison.OrdinalIgnoreCase));

        var logs4 = new List<string>();
        EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, logs4.Add);
        Assert.Contains(logs4, line => line.Contains("reusing", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EnsureExtracted_ConcurrentCalls_AreSerialized_AndReplaceStaleTargetOnce()
    {
        using var temp = new TemporaryDirectory();
        var cache = temp.Combine("runtime");
        var payload = Zip(("bin/stardewmapi-nx.exe", "MZ"), ("scripts/stage_prepare.sh", "#!/bin/sh\n"));
        var target = ExpectedCacheDir(cache, payload);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "stale.txt"), "stale");

        var results = new System.Collections.Concurrent.ConcurrentBag<string>();
        var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        Parallel.For(0, 4, _ =>
        {
            try
            {
                results.Add(EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, null));
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        });

        Assert.Empty(errors);
        Assert.Equal(4, results.Count);
        Assert.All(results, result => Assert.Equal(target, result));
        Assert.Equal("MZ", File.ReadAllText(Path.Combine(target, "bin", "stardewmapi-nx.exe")));
        Assert.Equal("#!/bin/sh\n", File.ReadAllText(Path.Combine(target, "scripts", "stage_prepare.sh")));
        Assert.True(File.Exists(Path.Combine(target, EmbeddedRuntime.MarkerFileName)));
        Assert.False(File.Exists(Path.Combine(target, "stale.txt")));
        Assert.Single(Directory.GetDirectories(cache));
    }

    [Fact]
    public void EnsureExtracted_CleansAbandonedTempDirectories_EvenFreshOnes()
    {
        using var temp = new TemporaryDirectory();
        var cache = temp.Combine("runtime");
        var payload = Zip(("a.txt", "hello"));
        var target = ExpectedCacheDir(cache, payload);
        var staleTemp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileName(target) + ".tmp-stale");
        var freshTemp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileName(target) + ".tmp-fresh");
        var freshStale = Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileName(target) + ".stale-fresh");
        Directory.CreateDirectory(staleTemp);
        Directory.CreateDirectory(freshTemp);
        Directory.CreateDirectory(freshStale);
        Directory.SetLastWriteTimeUtc(staleTemp, DateTime.UtcNow.AddHours(-2));

        var logs = new List<string>();
        EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, logs.Add);

        Assert.False(Directory.Exists(staleTemp));
        Assert.False(Directory.Exists(freshTemp));
        Assert.False(Directory.Exists(freshStale));
        Assert.Single(Directory.GetDirectories(cache));
        Assert.Contains(logs, line => line.Contains("stale", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EnsureExtracted_PrunesAbandonedTemps_WhenReusingValidCache()
    {
        using var temp = new TemporaryDirectory();
        var cache = temp.Combine("runtime");
        var payload = Zip(("a.txt", "hello"));
        var extracted = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, null);
        var abandoned = extracted + ".tmp-crashed";
        Directory.CreateDirectory(abandoned);
        File.WriteAllText(Path.Combine(abandoned, "partial.bin"), "partial");

        var logs = new List<string>();
        var reused = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, logs.Add);

        Assert.Equal(extracted, reused);
        Assert.False(Directory.Exists(abandoned));
        Assert.Contains(logs, line => line.Contains("removed stale", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EnsureExtracted_LegacyMarkerWithoutFileManifest_IsReExtracted()
    {
        using var temp = new TemporaryDirectory();
        var cache = temp.Combine("runtime");
        var payload = Zip(("a.txt", "hello"));
        var target = ExpectedCacheDir(cache, payload);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, EmbeddedRuntime.MarkerFileName),
            Convert.ToHexStringLower(SHA256.HashData(payload)) + "\n");

        var logs = new List<string>();
        var extracted = EmbeddedRuntime.EnsureExtracted(new MemoryStream(payload), cache, logs.Add);

        Assert.Equal(target, extracted);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.DoesNotContain(logs, line => line.Contains("reusing", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BundledCliExe_IsFoundProbedAndUsedByPreflightAndModScan()
    {
        using var temp = new TemporaryDirectory();
        var repo = FakeRepo.Create(temp, FakeRepo.NspHelp);
        var exe = Path.Combine(repo.Root, "bin", "stardewmapi-nx.exe");
        repo.Probe.RemoveFile(repo.CliDll);
        repo.Probe.AddFile(exe);
        repo.Probe.SetRun(exe, ["build", "--help"], new ProcessProbeResult(true, 0, FakeRepo.NspHelp, ""));

        var location = CliLocator.FindCliDll(repo.Probe, repo.Root);
        Assert.Equal(exe, location.Path);
        Assert.Equal("repo bin exe", location.Source);

        var report = PreflightChecker.Check(repo.Request(), repo.Probe);
        Assert.Equal(CheckStatus.Ok, Find(report, "cli").Status);
        Assert.Equal(exe, report.CliDll);
        Assert.True(report.Capabilities.SupportsNsp);

        var mods = repo.ModsDir;
        var modDir = Path.Combine(mods, "MyMod");
        var json = $$"""
            {
              "Success": true,
              "Mods": {
                "LoadedMods": [
                  { "Name": "My Mod", "Author": "Alice", "Version": "1.0.0", "Directory": {{JsonSerializer.Serialize(modDir)}}, "DllPath": null }
                ],
                "ContentPacks": [],
                "SkippedMods": []
              },
              "Analysis": { "Mods": [] }
            }
            """;
        repo.Probe.SetRun(exe, ["mods", "validate", "--mods", mods, "--json", "-"], new ProcessProbeResult(true, 0, json, ""));

        var scan = ModScanner.ScanWithCli(mods, exe, repo.Probe);
        Assert.True(scan.FromCliAnalysis);
        var scanned = Assert.Single(scan.Mods);
        Assert.Equal("My Mod", scanned.Name);
        Assert.NotEqual(ModVerdict.Fail, scanned.Verdict);
    }
}
