using Xunit;

namespace StardewMAPI.Nx.Proxies.Tests;

public sealed class DiscoveryTests
{
    [Fact]
    public void Discover_ModsWithManifests_ReturnsEntryDllsAndWarnsOnMissingEntry()
    {
        using var temp = new TempDirectory("discovery");
        temp.CopyFile("mods/A Consumer/ConsumerMod.dll", ProxyTestData.ConsumerModPath);
        temp.CreateFile(
            "mods/A Consumer/manifest.json",
            """
            {
              "UniqueID": "fixture.consumer",
              "EntryDll": "ConsumerMod.dll"
            }
            """);
        temp.CopyFile("mods/B Provider/ProviderMod.dll", ProxyTestData.ProviderModPath);
        temp.CreateFile(
            "mods/B Provider/manifest.json",
            """
            {
              "UniqueID": "fixture.provider",
              "EntryDll": "ProviderMod.dll"
            }
            """);
        temp.CreateFile(
            "mods/C ContentPack/manifest.json",
            """
            {
              "UniqueID": "fixture.pack",
              "ContentPackFor": { "UniqueID": "fixture.consumer" }
            }
            """);
        temp.CreateFile(
            "mods/D Broken/manifest.json",
            """
            {
              "UniqueID": "fixture.broken",
              "EntryDll": "Missing.dll"
            }
            """);

        ModAssemblyDiscoveryResult result = ModAssemblyDiscovery.Discover([temp.PathOf("mods")]);

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(["ConsumerMod.dll", "ProviderMod.dll"], result.AssemblyPaths.Select(path => Path.GetFileName(path)!).ToArray());
        Assert.All(result.AssemblyPaths, path => Assert.True(Path.IsPathFullyQualified(path)));
        ProxyDiagnostic warning = Assert.Single(result.Diagnostics);
        Assert.Equal(ProxySeverity.Warning, warning.Severity);
        Assert.Equal("MOD_ENTRY_DLL_NOT_FOUND", warning.Code);
        Assert.Contains("Missing.dll", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Discover_OversizedManifest_IsRejectedWithDiagnostic()
    {
        using var temp = new TempDirectory("discovery-oversized-manifest");
        temp.CopyFile("mods/Huge/ConsumerMod.dll", ProxyTestData.ConsumerModPath);
        string manifest = temp.PathOf("mods/Huge/manifest.json");
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllBytes(manifest, Enumerable.Repeat((byte)' ', 1024 * 1024 + 1).ToArray());

        ModAssemblyDiscoveryResult result = ModAssemblyDiscovery.Discover([temp.PathOf("mods")]);

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "MANIFEST_INVALID" && diagnostic.Message.Contains("exceeds", StringComparison.Ordinal));
        Assert.Empty(result.AssemblyPaths);
    }

    [Fact]
    public void Discover_SymlinkManifest_IsRejectedWithDiagnostic()
    {
        using var temp = new TempDirectory("discovery-symlink-manifest");
        temp.CopyFile("mods/Linked/ConsumerMod.dll", ProxyTestData.ConsumerModPath);
        string target = temp.CreateFile("real-manifest.json", """{ "UniqueID": "fixture.consumer", "EntryDll": "ConsumerMod.dll" }""");
        string link = temp.PathOf("mods/Linked/manifest.json");
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return;
        }

        ModAssemblyDiscoveryResult result = ModAssemblyDiscovery.Discover([temp.PathOf("mods")]);

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "MANIFEST_INVALID" && diagnostic.Message.Contains("symbolic link", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(result.AssemblyPaths);
    }

    [Fact]
    public void Discover_NoManifests_FallsBackToTopLevelDlls()
    {
        using var temp = new TempDirectory("discovery-fallback");
        temp.CopyFile("mods/ProviderMod.dll", ProxyTestData.ProviderModPath);
        temp.CopyFile("mods/ConsumerMod.dll", ProxyTestData.ConsumerModPath);
        temp.CreateFile("mods/nested/ignored.dll", "not scanned in the top-level fallback");

        ModAssemblyDiscoveryResult result = ModAssemblyDiscovery.Discover([temp.PathOf("mods")]);

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(["ConsumerMod.dll", "ProviderMod.dll"], result.AssemblyPaths.Select(path => Path.GetFileName(path)!).ToArray());
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Discover_ContentPackAndNestedManifests_DoNotProduceAssembliesAndNoLooseFallback()
    {
        using var temp = new TempDirectory("discovery-nested");
        temp.CreateFile(
            "mods/Pack/manifest.json",
            """
            {
              "UniqueID": "fixture.pack",
              "ContentPackFor": { "UniqueID": "fixture.framework" }
            }
            """);
        temp.CreateFile(
            "mods/Pack/ExampleMod/manifest.json",
            """
            {
              "UniqueID": "fixture.nested",
              "EntryDll": "ExampleMod.dll"
            }
            """);
        temp.CopyFile("mods/Pack/ExampleMod/ExampleMod.dll", ProxyTestData.ProviderModPath);
        temp.CopyFile("mods/loose.dll", ProxyTestData.ConsumerModPath);

        ModAssemblyDiscoveryResult result = ModAssemblyDiscovery.Discover([temp.PathOf("mods")]);

        Assert.Empty(result.AssemblyPaths);
        Assert.Contains(result.Diagnostics, item => item.Code == "NO_ASSEMBLIES" && item.Severity == ProxySeverity.Error);
    }

    [Fact]
    public void Discover_ModFolderWithNestedManifest_StopsAtOuterModRoot()
    {
        using var temp = new TempDirectory("discovery-nested-mod");
        temp.CopyFile("mods/Outer/Outer.dll", ProxyTestData.ProviderModPath);
        temp.CreateFile(
            "mods/Outer/manifest.json",
            """
            {
              "UniqueID": "fixture.outer",
              "EntryDll": "Outer.dll"
            }
            """);
        temp.CopyFile("mods/Outer/Nested/Nested.dll", ProxyTestData.ConsumerModPath);
        temp.CreateFile(
            "mods/Outer/Nested/manifest.json",
            """
            {
              "UniqueID": "fixture.inner",
              "EntryDll": "Nested.dll"
            }
            """);

        ModAssemblyDiscoveryResult result = ModAssemblyDiscovery.Discover([temp.PathOf("mods")]);

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(["Outer.dll"], result.AssemblyPaths.Select(path => Path.GetFileName(path)!).ToArray());
    }

    [Fact]
    public void Discover_MissingOrEmptyDirectory_ReturnsErrors()
    {
        using var temp = new TempDirectory("discovery-errors");
        string emptyDirectory = temp.CreateDirectory("empty");

        ModAssemblyDiscoveryResult missing = ModAssemblyDiscovery.Discover([temp.PathOf("does-not-exist")]);
        Assert.False(missing.Success);
        Assert.Empty(missing.AssemblyPaths);
        Assert.Contains(missing.Diagnostics, item => item.Code == "MOD_DIRECTORY_NOT_FOUND" && item.Severity == ProxySeverity.Error);

        ModAssemblyDiscoveryResult empty = ModAssemblyDiscovery.Discover([emptyDirectory]);
        Assert.False(empty.Success);
        Assert.Empty(empty.AssemblyPaths);
        Assert.Contains(empty.Diagnostics, item => item.Code == "NO_ASSEMBLIES" && item.Severity == ProxySeverity.Error);
    }
}
