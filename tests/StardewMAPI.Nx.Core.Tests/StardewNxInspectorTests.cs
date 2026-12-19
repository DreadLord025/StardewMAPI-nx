using System.Text.Json;
using Xunit;

namespace StardewMAPI.Nx.Core.Tests;

public class StardewNxInspectorTests
{
    private static StardewNxInspector CreateInspector(
        TempDirectory temp,
        out string gameDir,
        out string modsRoot,
        bool includeBrokenMod = false)
    {
        gameDir = TestData.CreateGameInstall(temp, "Game", depsJson: TestData.GameDepsJson);
        modsRoot = temp.CreateDirectory("Mods");
        temp.CreateFile(
            "Mods/ContentPatcher/manifest.json",
            TestData.SourceManifest("Pathoschild.ContentPatcher", version: "2.0.0"));
        temp.CreateFile("Mods/ContentPatcher/Mod.dll");
        temp.CreateFile(
            "Mods/Pack/manifest.json",
            TestData.ContentPackManifest("Tester.Pack", "1.0.0", "Pathoschild.ContentPatcher", "2.0.0"));

        if (includeBrokenMod)
        {
            temp.CreateFile(
                "Mods/Broken/manifest.json",
                TestData.SourceManifest(
                    "Tester.Broken",
                    dependenciesJson: """[{ "UniqueID": "Tester.Missing" }]"""));
            temp.CreateFile("Mods/Broken/Mod.dll");
        }

        return StardewNxInspector.Create()
            .WithGamePath(gameDir)
            .WithModRoots(modsRoot);
    }

    [Fact]
    public void Inspect_ValidGameAndMods_ReturnsOkCombinedReport()
    {
        using var temp = new TempDirectory();
        var inspector = CreateInspector(temp, out var gameDir, out _);

        var report = inspector.Inspect();

        Assert.True(report.Ok);
        Assert.True(report.Game.Ok);
        Assert.True(report.Mods.Ok);
        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        Assert.Equal(gameDir, report.Game.Game!.GamePath);
        Assert.Equal("1.6.15", report.Game.Game.Version);

        Assert.Equal(
            ["Pathoschild.ContentPatcher", "Tester.Pack"],
            report.Mods.LoadOrder.Select(mod => mod.UniqueID).ToArray());

        var loadedMod = Assert.Single(report.Mods.LoadedMods);
        Assert.Equal("Pathoschild.ContentPatcher", loadedMod.UniqueID);
        Assert.Equal(ModKind.SourceMod, loadedMod.Kind);
        Assert.NotNull(loadedMod.DllPath);
        Assert.EndsWith("Mod.dll", loadedMod.DllPath);

        var contentPack = Assert.Single(report.Mods.ContentPacks);
        Assert.Equal("Tester.Pack", contentPack.UniqueID);
        Assert.Equal(ModKind.ContentPack, contentPack.Kind);
        Assert.Null(contentPack.DllPath);
        Assert.Equal(["Pathoschild.ContentPatcher"], contentPack.Dependencies);

        Assert.Equal(1, report.Mods.Counts.LoadedMods);
        Assert.Equal(1, report.Mods.Counts.ContentPacks);
        Assert.Equal(0, report.Mods.Counts.SkippedMods);
        Assert.Equal(0, report.Mods.Counts.Warnings);
        Assert.Equal(0, report.Mods.Counts.Errors);
        Assert.Equal(2, report.Mods.Counts.TotalLoaded);
    }

    [Fact]
    public void Inspect_BrokenMod_ReportsSkippedModAndError()
    {
        using var temp = new TempDirectory();
        var inspector = CreateInspector(temp, out _, out _, includeBrokenMod: true);

        var report = inspector.Inspect();

        Assert.False(report.Ok);
        Assert.True(report.Game.Ok);
        Assert.False(report.Mods.Ok);
        Assert.Equal(
            ["Pathoschild.ContentPatcher", "Tester.Pack"],
            report.Mods.LoadOrder.Select(mod => mod.UniqueID).ToArray());

        var skipped = Assert.Single(report.Mods.SkippedMods);
        Assert.Equal("Tester.Broken", skipped.UniqueID);
        Assert.Equal("Tester.Broken", skipped.Name);
        Assert.Contains("Missing required dependency 'Tester.Missing'", skipped.Reason);
        Assert.NotEmpty(skipped.Reasons);

        Assert.Equal(1, report.Mods.Counts.LoadedMods);
        Assert.Equal(1, report.Mods.Counts.ContentPacks);
        Assert.Equal(1, report.Mods.Counts.SkippedMods);
        Assert.Equal(1, report.Mods.Counts.Errors);
        Assert.Contains(report.Errors, error => error.Contains("Tester.Broken"));
        Assert.Single(report.Mods.Errors);
    }

    [Fact]
    public void Inspect_WithInvalidGamePath_ReportsGameErrorsAndMissingMods()
    {
        using var temp = new TempDirectory();
        var inspector = StardewNxInspector.Create().WithGamePath(temp.PathOf("MissingGame"));

        var report = inspector.Inspect();

        Assert.False(report.Ok);
        Assert.False(report.Game.Ok);
        Assert.Null(report.Game.Game);
        Assert.Empty(report.Mods.LoadOrder);
        Assert.NotEmpty(report.Errors);
        Assert.Contains(report.Game.Errors, error => error.Contains("was not found"));
    }

    [Fact]
    public void InspectionReport_SerializesAndDeserializesAsJson()
    {
        using var temp = new TempDirectory();
        var inspector = CreateInspector(temp, out var gameDir, out _, includeBrokenMod: true);
        var report = inspector.Inspect();

        var json = JsonSerializer.Serialize(report);
        using (var document = JsonDocument.Parse(json))
        {
            Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
            Assert.True(document.RootElement.TryGetProperty("Game", out _));
            Assert.True(document.RootElement.TryGetProperty("Mods", out _));
        }

        Assert.Contains("\"LoadedMods\"", json);
        Assert.Contains("\"ContentPacks\"", json);
        Assert.Contains("\"SkippedMods\"", json);
        Assert.Contains("\"Counts\"", json);
        Assert.Contains("\"SourceMod\"", json);
        Assert.Contains("\"ContentPack\"", json);

        var roundTripped = JsonSerializer.Deserialize<InspectionReport>(json);

        Assert.NotNull(roundTripped);
        Assert.True(roundTripped.Game.Ok);
        Assert.Equal(gameDir, roundTripped.Game.Game!.GamePath);
        Assert.Equal("1.6.15", roundTripped.Game.Game.Version);
        Assert.Equal(GameLauncherHint.Unknown, roundTripped.Game.Game.LauncherHint);
        Assert.Equal(
            ["Pathoschild.ContentPatcher", "Tester.Pack"],
            roundTripped.Mods.LoadOrder.Select(mod => mod.UniqueID).ToArray());
        Assert.Single(roundTripped.Mods.LoadedMods);
        Assert.Single(roundTripped.Mods.ContentPacks);

        var skipped = Assert.Single(roundTripped.Mods.SkippedMods);
        Assert.Equal("Tester.Broken", skipped.UniqueID);
        Assert.Equal(ModKind.SourceMod, skipped.Kind);
        Assert.Contains("Missing required dependency", skipped.Reason);

        Assert.Equal(1, roundTripped.Mods.Counts.LoadedMods);
        Assert.Equal(1, roundTripped.Mods.Counts.ContentPacks);
        Assert.Equal(1, roundTripped.Mods.Counts.SkippedMods);
        Assert.Equal(1, roundTripped.Mods.Counts.Errors);
        Assert.False(roundTripped.Ok);
    }

    [Fact]
    public void FluentApi_ReturnsNewImmutableInstances()
    {
        using var temp = new TempDirectory();
        var gameDir = TestData.CreateGameInstall(temp);
        var modsRoot = temp.PathOf("Mods");

        var original = StardewNxInspector.Create();
        var configured = original
            .WithGamePath(gameDir)
            .WithModRoot(modsRoot)
            .WithRenderer(Renderer.OpenGl)
            .WithOutputDirectory(temp.PathOf("out"))
            .WithSwitchDumpPath(temp.PathOf("dump"))
            .WithDryRun();

        Assert.Null(original.Options.GamePath);
        Assert.Empty(original.Options.ModRoots);
        Assert.Equal(Renderer.Vulkan, original.Options.Renderer);
        Assert.False(original.Options.DryRun);

        Assert.Equal(gameDir, configured.Options.GamePath);
        Assert.Equal([modsRoot], configured.Options.ModRoots);
        Assert.Equal(Renderer.OpenGl, configured.Options.Renderer);
        Assert.True(configured.Options.DryRun);

        var appended = configured.AddModRoot("SecondRoot");
        Assert.Equal([modsRoot, "SecondRoot"], appended.Options.ModRoots);
        Assert.Equal([modsRoot], configured.Options.ModRoots);

        var replaced = StardewNxInspector.Create(gameDir).WithModRoots("A", "B");
        Assert.Equal(["A", "B"], replaced.Options.ModRoots);

        var changed = configured.Configure(options => options with { DryRun = false });
        Assert.False(changed.Options.DryRun);
        Assert.True(configured.Options.DryRun);
    }

    [Fact]
    public void CreateBuildPlan_IncludesResolvedOptionsAndModOrder()
    {
        using var temp = new TempDirectory();
        var outputDir = temp.PathOf("out");
        var dumpPath = temp.PathOf("switch-dump");
        var inspector = CreateInspector(temp, out var gameDir, out _)
            .WithOutputDirectory(outputDir)
            .WithRenderer(Renderer.OpenGl)
            .WithSwitchDumpPath(dumpPath)
            .WithDryRun();

        var plan = inspector.CreateBuildPlan();

        Assert.True(plan.IsValid);
        Assert.Empty(plan.Errors);
        Assert.Empty(plan.Warnings);
        Assert.Equal(gameDir, plan.GamePath);
        Assert.Equal(gameDir, plan.Game!.GamePath);
        Assert.Equal(outputDir, plan.OutputDir);
        Assert.Equal(Renderer.OpenGl, plan.Renderer);
        Assert.Equal(dumpPath, plan.SwitchDumpPath);
        Assert.True(plan.DryRun);

        Assert.Equal(
            ["Pathoschild.ContentPatcher", "Tester.Pack"],
            plan.ModLoadOrder.Select(mod => mod.UniqueID).ToArray());
        Assert.Equal([0, 1], plan.ModLoadOrder.Select(mod => mod.LoadIndex).ToArray());
        Assert.Equal(ModKind.SourceMod, plan.ModLoadOrder[0].Kind);
        Assert.Equal(ModKind.ContentPack, plan.ModLoadOrder[1].Kind);
        Assert.NotNull(plan.ModLoadOrder[0].DllPath);
        Assert.Null(plan.ModLoadOrder[1].DllPath);
    }

    [Fact]
    public void CreateBuildPlan_WithoutOutputDirectory_IsInvalid()
    {
        using var temp = new TempDirectory();
        var inspector = CreateInspector(temp, out _, out _);

        var plan = inspector.CreateBuildPlan();

        Assert.False(plan.IsValid);
        Assert.Contains(plan.Errors, error => error.Contains("Output directory is required"));
    }

    [Fact]
    public async Task AsyncMethods_ReturnSameResultsAsSync()
    {
        using var temp = new TempDirectory();
        var inspector = CreateInspector(temp, out _, out _, includeBrokenMod: true)
            .WithOutputDirectory(temp.PathOf("out"));

        var syncReport = inspector.Inspect();
        var asyncReport = await inspector.InspectAsync();

        Assert.Equal(syncReport.Ok, asyncReport.Ok);
        Assert.Equal(
            syncReport.Mods.LoadOrder.Select(mod => mod.UniqueID),
            asyncReport.Mods.LoadOrder.Select(mod => mod.UniqueID));
        Assert.Equal(syncReport.Mods.SkippedMods.Count, asyncReport.Mods.SkippedMods.Count);

        var game = await inspector.ValidateGameAsync();
        Assert.True(game.Ok);

        var discovery = await inspector.DiscoverModsAsync();
        Assert.Equal(3, discovery.Candidates.Count);

        var resolution = await inspector.ResolveModsAsync();
        Assert.Equal(2, resolution.LoadOrder.Count);
        Assert.Single(resolution.SkippedMods);

        var plan = await inspector.CreateBuildPlanAsync();
        Assert.False(plan.IsValid);
        Assert.Contains(plan.Errors, error => error.Contains("Tester.Broken"));
        Assert.Equal(2, plan.ModLoadOrder.Count);
    }

    [Fact]
    public async Task AsyncMethods_HonorCancellation()
    {
        using var temp = new TempDirectory();
        var inspector = CreateInspector(temp, out _, out _);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inspector.InspectAsync(cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inspector.ValidateGameAsync(cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inspector.DiscoverModsAsync(cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inspector.ResolveModsAsync(cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inspector.CreateBuildPlanAsync(cancellation.Token));
    }
}
