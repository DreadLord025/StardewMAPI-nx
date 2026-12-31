using Xunit;

namespace StardewMAPI.Nx.Core.Tests;

public class ModDiscoveryTests
{
    [Fact]
    public void Discover_FindsNestedModsContentPacksAndIgnoresDotFolders()
    {
        using var temp = new TempDirectory();
        temp.CreateDirectory("Mods");
        temp.CreateFile("Mods/Alpha/manifest.json", TestData.SourceManifest("Tests.Alpha"));
        temp.CreateFile("Mods/Alpha/Mod.dll");
        temp.CreateFile("Mods/Group/Beta/manifest.json", TestData.SourceManifest("Tests.Beta"));
        temp.CreateFile("Mods/Group/Beta/Mod.dll");
        temp.CreateFile("Mods/Group/Pack/manifest.json", TestData.ContentPackManifest("Tests.Pack"));
        temp.CreateFile("Mods/.hidden/manifest.json", TestData.SourceManifest("Tests.Hidden"));
        temp.CreateFile("Mods/.hidden/Mod.dll");
        temp.CreateDirectory("Mods/Empty");
        temp.CreateFile("Mods/StrayMod/Stray.dll");
        temp.CreateFile("Mods/ContentOnly/content.json", "{}");

        var result = ModDiscovery.Discover(temp.PathOf("Mods"));

        Assert.Empty(result.Errors);
        Assert.Equal(
            ["Tests.Alpha", "Tests.Beta", "Tests.Pack"],
            result.Candidates.Select(candidate => candidate.UniqueID ?? string.Empty).ToArray());

        var alpha = result.Candidates[0];
        Assert.Equal(ModKind.SourceMod, alpha.Kind);
        Assert.True(alpha.IsValid);
        Assert.Empty(alpha.Errors);
        Assert.Equal(temp.PathOf("Mods/Alpha/manifest.json"), alpha.ManifestPath);
        Assert.Equal(temp.PathOf("Mods/Alpha/Mod.dll"), alpha.DllPath);
        Assert.True(File.Exists(alpha.ManifestPath));
        Assert.True(File.Exists(alpha.DllPath));

        var pack = result.Candidates[2];
        Assert.Equal(ModKind.ContentPack, pack.Kind);
        Assert.Null(pack.DllPath);
        Assert.Equal("Pathoschild.ContentPatcher", pack.Manifest!.ContentPackFor!.UniqueID);

        Assert.DoesNotContain(result.Candidates, candidate => candidate.UniqueID == "Tests.Hidden");
        Assert.Equal(2, result.Warnings.Count);
        Assert.Contains(result.Warnings, warning => warning.Contains("StrayMod") && warning.Contains("no manifest.json"));
        Assert.Contains(result.Warnings, warning => warning.Contains("ContentOnly") && warning.Contains("looks like a mod"));
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains("Empty"));
    }

    [Fact]
    public void Discover_RootFolderWithManifest_IsTreatedAsMod()
    {        using var temp = new TempDirectory();
        temp.CreateFile("SingleMod/manifest.json", TestData.SourceManifest("Tests.Single"));
        temp.CreateFile("SingleMod/Mod.dll");
        temp.CreateFile("SingleMod/Nested/manifest.json", TestData.SourceManifest("Tests.Nested"));
        temp.CreateFile("SingleMod/Nested/Mod.dll");

        var result = ModDiscovery.Discover(temp.PathOf("SingleMod"));

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("Tests.Single", candidate.UniqueID);
        Assert.Equal(temp.PathOf("SingleMod"), candidate.Directory);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Discover_NestedModInsideModFolder_IsNotDiscovered()
    {
        using var temp = new TempDirectory();
        temp.CreateFile("Mods/Pack/manifest.json", TestData.ContentPackManifest("Tests.Pack"));
        temp.CreateFile("Mods/Pack/content.json", "{}");
        temp.CreateFile("Mods/Pack/NestedStray/manifest.json", TestData.SourceManifest("Tests.NestedStray"));
        temp.CreateFile("Mods/Pack/NestedStray/Stray.dll");
        temp.CreateFile("Mods/DocsOnly/readme.md", "docs");
        temp.CreateFile("Mods/DocsOnly/RealMod/manifest.json", TestData.SourceManifest("Tests.RealMod"));
        temp.CreateFile("Mods/DocsOnly/RealMod/Mod.dll");

        var result = ModDiscovery.Discover(temp.PathOf("Mods"));

        Assert.Empty(result.Errors);
        Assert.Equal(
            ["Tests.Pack", "Tests.RealMod"],
            result.Candidates.Select(candidate => candidate.UniqueID ?? string.Empty).OrderBy(id => id).ToArray());
    }

    [Fact]
    public void Discover_DuplicateUniqueId_KeepsFirstInDeterministicScanOrder()
    {
        using var temp = new TempDirectory();
        temp.CreateFile("Mods/Zeta/manifest.json", TestData.SourceManifest("Tests.Same", version: "2.0.0"));
        temp.CreateFile("Mods/Zeta/Mod.dll");
        temp.CreateFile("Mods/Alpha/manifest.json", TestData.SourceManifest("Tests.Same", version: "1.0.0"));
        temp.CreateFile("Mods/Alpha/Mod.dll");

        var result = ModDiscovery.Discover(temp.PathOf("Mods"));

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("Tests.Same", candidate.UniqueID);
        Assert.Equal("1.0.0", candidate.Manifest!.Version);
        Assert.Equal(temp.PathOf("Mods/Alpha"), candidate.Directory);
        Assert.Contains(
            result.Warnings,
            warning => warning.Contains("Duplicate mod UniqueID 'Tests.Same'") && warning.Contains("Zeta"));
    }

    [Fact]
    public void Discover_EntryDllEscapingModDirectory_AddsErrorAndClearsDllPath()
    {
        using var temp = new TempDirectory();
        temp.CreateFile("Mods/Outside.dll");
        temp.CreateFile(
            "Mods/Evil/manifest.json",
            TestData.SourceManifest("Tests.Evil", entryDll: "../Outside.dll"));

        var result = ModDiscovery.Discover(temp.PathOf("Mods"));

        var candidate = Assert.Single(result.Candidates);
        Assert.Single(result.Candidates);
        Assert.Null(candidate.DllPath);
        Assert.False(candidate.IsValid);
        Assert.Null(candidate.Manifest);
        Assert.Contains(candidate.Errors, error => error.Contains("EntryDll") && error.Contains("file name"));
    }

    [Fact]
    public void Discover_RootedEntryDll_AddsError()
    {
        using var temp = new TempDirectory();
        var outside = temp.CreateFile("Outside.dll");
        temp.CreateFile(
            "Mods/Rooted/manifest.json",
            TestData.SourceManifest("Tests.Rooted", entryDll: outside));

        var result = ModDiscovery.Discover(temp.PathOf("Mods"));

        var candidate = Assert.Single(result.Candidates);
        Assert.Null(candidate.DllPath);
        Assert.False(candidate.IsValid);
        Assert.Contains(
            candidate.Errors,
            error => error.Contains("EntryDll") && error.Contains("file name"));
    }

    [Fact]
    public void Discover_CaseInsensitiveManifestAndEntryDll_ResolvesLikeSwitchHost()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(
            "Mods/CaseMod/Manifest.json",
            TestData.SourceManifest("Tests.Case", entryDll: "modentry.dll"));
        temp.CreateFile("Mods/CaseMod/ModEntry.dll");

        var result = ModDiscovery.Discover(temp.PathOf("Mods"));

        Assert.Empty(result.Errors);
        var candidate = Assert.Single(result.Candidates);
        Assert.True(candidate.IsValid, string.Join("; ", candidate.Errors));
        Assert.Equal("Tests.Case", candidate.UniqueID);
        Assert.NotNull(candidate.DllPath);
        Assert.True(File.Exists(candidate.DllPath));
    }

    [Fact]
    public void Discover_MissingEntryDllFile_AddsError()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(
            "Mods/MissingDll/manifest.json",
            TestData.SourceManifest("Tests.MissingDll", entryDll: "Missing.dll"));

        var result = ModDiscovery.Discover(temp.PathOf("Mods"));

        var candidate = Assert.Single(result.Candidates);
        Assert.False(candidate.IsValid);
        Assert.NotNull(candidate.DllPath);
        Assert.EndsWith("Missing.dll", candidate.DllPath);
        Assert.Contains(candidate.Errors, error => error.Contains("was not found"));
    }

    [Fact]
    public void Discover_InvalidManifest_ReturnsCandidateWithErrors()
    {
        using var temp = new TempDirectory();
        temp.CreateFile("Mods/Bad/manifest.json", "{ this is not json");

        var result = ModDiscovery.Discover(temp.PathOf("Mods"));

        var candidate = Assert.Single(result.Candidates);
        Assert.Null(candidate.Manifest);
        Assert.Equal(ModKind.Unknown, candidate.Kind);
        Assert.Null(candidate.UniqueID);
        Assert.False(candidate.IsValid);
        Assert.NotEmpty(candidate.Errors);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Discover_ManifestOverSizeLimit_ReturnsCandidateWithDiagnostic()
    {
        using var temp = new TempDirectory();
        var path = temp.PathOf("Mods/Huge/manifest.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Repeat((byte)' ', ModManifestParser.MaxManifestBytes + 1).ToArray());
        temp.CreateFile("Mods/Huge/Mod.dll");

        var result = ModDiscovery.Discover(temp.PathOf("Mods"));

        var candidate = Assert.Single(result.Candidates);
        Assert.False(candidate.IsValid);
        Assert.Null(candidate.Manifest);
        Assert.Contains(candidate.Errors, error => error.Contains("exceeds", StringComparison.Ordinal));
    }

    [Fact]
    public void Discover_MultipleRoots_ScansAllRoots()
    {
        using var temp = new TempDirectory();
        temp.CreateFile("RootA/ModAlpha/manifest.json", TestData.SourceManifest("Tests.Alpha"));
        temp.CreateFile("RootA/ModAlpha/Mod.dll");
        temp.CreateFile("RootB/ModBeta/manifest.json", TestData.SourceManifest("Tests.Beta"));
        temp.CreateFile("RootB/ModBeta/Mod.dll");

        var result = ModDiscovery.Discover([temp.PathOf("RootA"), temp.PathOf("RootB")]);

        Assert.Empty(result.Errors);
        Assert.Equal(
            ["Tests.Alpha", "Tests.Beta"],
            result.Candidates.Select(candidate => candidate.UniqueID ?? string.Empty).OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Discover_MissingRoot_AddsError()
    {
        using var temp = new TempDirectory();

        var result = ModDiscovery.Discover(temp.PathOf("NoSuchRoot"));

        Assert.Empty(result.Candidates);
        Assert.Contains(result.Errors, error => error.Contains("was not found"));
    }

    [Fact]
    public void Discover_EmptyOrNullRoot_AddsError()
    {
        var emptyResult = ModDiscovery.Discover("   ");

        Assert.Empty(emptyResult.Candidates);
        Assert.Contains(emptyResult.Errors, error => error.Contains("invalid"));
    }

    [Fact]
    public void Discover_FileAsRoot_AddsError()
    {
        using var temp = new TempDirectory();
        var file = temp.CreateFile("not-a-directory.txt", "x");

        var result = ModDiscovery.Discover(file);

        Assert.Empty(result.Candidates);
        Assert.Contains(result.Errors, error => error.Contains("not a directory"));
    }

    [Fact]
    public async Task DiscoverAsync_HonorsCancellation()
    {
        using var temp = new TempDirectory();
        temp.CreateDirectory("Mods");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ModDiscovery.DiscoverAsync(temp.PathOf("Mods"), new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task DiscoverAsync_FindsMods()
    {
        using var temp = new TempDirectory();
        temp.CreateFile("Mods/Alpha/manifest.json", TestData.SourceManifest("Tests.Alpha"));
        temp.CreateFile("Mods/Alpha/Mod.dll");

        var result = await ModDiscovery.DiscoverAsync(temp.PathOf("Mods"));

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("Tests.Alpha", candidate.UniqueID);
    }
}
