using System.Reflection;
using Mono.Cecil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class SmapiLazyTilesheetProbePassTests
{
    private const string PassId = GamePatchCatalog.SmapiLazyTilesheetProbeId;
    private const string ManagerType = "StardewModdingAPI.Framework.ContentManagers.ModContentManager";
    private const string FakeContentManagerType = "StardewModdingAPI.Framework.ContentManagers.FakeGameContentManager";
    private const string HelperType = GamePatchCatalog.TilesheetLookupTypeName;
    private const string HelperMethod = GamePatchCatalog.TilesheetLookupMethodName;
    private const string EnvVar = "STARDEWMAPI_SMAPI_LAZY_TILESHEETS";

    [Fact]
    public void Definition_IsOptInLowRiskPass_OnSmapiAssembly()
    {
        GamePatchDefinition definition = GamePatcher.Passes.Single(pass => pass.Id == PassId);

        Assert.Equal("StardewModdingAPI", definition.TargetAssembly);
        Assert.Equal(GamePatchRisk.Low, definition.Risk);
        Assert.Contains("TryGetTilesheetAssetName", definition.Target, StringComparison.Ordinal);
        Assert.Contains("DoesAssetExist", definition.Description, StringComparison.Ordinal);
        Assert.Contains("STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0", definition.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Scan_DefaultPassSet_ExcludesLazyTilesheetProbe()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();

        GamePatchReport without = GamePatcher.Scan(input);
        Assert.DoesNotContain(without.Passes, pass => pass.Id == PassId);

        GamePatchReport with = GamePatcher.Scan(input, new GamePatcherApplyOptions { PassIds = [PassId] });
        GamePatchResult pass = Assert.Single(with.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Available, pass.Status);
    }

    [Fact]
    public void Apply_Fixture_InsertsDoesAssetExistFastPathBeforeLoadLocalized_AndIsIdempotent()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string outputDirectory = workspace.PathOf("out");

        GamePatchReport report = GamePatcher.Apply(input, outputDirectory, new GamePatcherApplyOptions
        {
            PassIds = [PassId],
            ReferenceDirectories = [AppContext.BaseDirectory],
        });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        GamePatchChange change = Assert.Single(pass.Changes);
        Assert.Equal($"{ManagerType}::TryGetTilesheetAssetName(System.String, System.String, StardewModdingAPI.IAssetName&, System.String&)", change.Method);
        Assert.Equal(change.InstructionsBefore + 13, change.InstructionsAfter);
        Assert.Contains(pass.Details, detail => detail.Contains($"{HelperType}.{HelperMethod}", StringComparison.Ordinal));
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        string outputPath = report.Output.AssemblyPath;
        IReadOnlyList<string> body = TestAssert.ReadMethodBody(outputPath, ManagerType, "TryGetTilesheetAssetName", 4);
        int helperCall = body.ToList().FindIndex(line => line.Contains($"{HelperType}::{HelperMethod}", StringComparison.Ordinal));
        int doesAssetExistCall = body.ToList().FindIndex(line => line.Contains("IContentManager::DoesAssetExist<", StringComparison.Ordinal));
        int loadLocalizedCall = body.ToList().FindIndex(line => line.Contains("IContentManager::LoadLocalized<", StringComparison.Ordinal));
        Assert.True(helperCall >= 0, "expected a TilesheetLookup.LazyExistsEnabled call");
        Assert.True(doesAssetExistCall > helperCall, "expected DoesAssetExist after the kill-switch call");
        Assert.True(loadLocalizedCall > doesAssetExistCall, "original LoadLocalized probe must remain after the fast path");
        Assert.Contains(body, line => line.Contains("IContentManager::DoesAssetExist<Microsoft.Xna.Framework.Graphics.Texture2D>", StringComparison.Ordinal));

        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(outputPath))
        {
            AssemblyNameReference reference = Assert.Single(assembly.MainModule.AssemblyReferences, candidate => candidate.Name == "StardewMAPI.Nx.ModContent");
            Assert.Equal(new Version(0, 1, 0, 0), reference.Version);
        }

        // Second apply on the patched assembly is a no-op skip.
        GamePatchReport second = GamePatcher.Apply(outputPath, workspace.PathOf("out2"), new GamePatcherApplyOptions
        {
            PassIds = [PassId],
            ReferenceDirectories = [AppContext.BaseDirectory],
        });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("Already patched", secondPass.Reason, StringComparison.Ordinal);
        Assert.Equal(body, TestAssert.ReadMethodBody(second.Output!.AssemblyPath, ManagerType, "TryGetTilesheetAssetName", 4));
    }

    [Fact]
    public void PatchedFixture_WithExistingAsset_ReturnsWithoutLoadingTexture()
    {
        using var workspace = new TestWorkspace();
        string outputPath = ApplyToFixture(workspace);
        using PatchedAssembly patched = PatchedAssembly.Load(outputPath);
        object fake = patched.CreateInstance(FakeContentManagerType);
        object manager = patched.CreateInstance(ManagerType, fake);

        using (new EnvScope(EnvVar, null))
        {
            (bool ok, string? name, string? error) = InvokeTryGet(patched, manager, "spring_z_extras.png");

            Assert.True(ok);
            Assert.Equal("Maps/spring_z_extras", name);
            Assert.Null(error);
            Assert.Equal(1, ReadInt(fake, "DoesAssetExistCalls"));
            Assert.Equal(0, ReadInt(fake, "LoadLocalizedCalls"));
        }
    }

    [Fact]
    public void PatchedFixture_WhenDoesAssetExistIsFalse_FallsBackToLoadLocalized()
    {
        using var workspace = new TestWorkspace();
        string outputPath = ApplyToFixture(workspace);
        using PatchedAssembly patched = PatchedAssembly.Load(outputPath);
        object fake = patched.CreateInstance(FakeContentManagerType);
        fake.GetType().GetProperty("DoesAssetExistResult")!.SetValue(fake, false);
        object manager = patched.CreateInstance(ManagerType, fake);

        using (new EnvScope(EnvVar, null))
        {
            (bool ok, string? name, string? error) = InvokeTryGet(patched, manager, "Maps/Custom_Farm");

            Assert.True(ok);
            Assert.Equal("Maps/Custom_Farm", name);
            Assert.Null(error);
            Assert.Equal(1, ReadInt(fake, "DoesAssetExistCalls"));
            Assert.Equal(1, ReadInt(fake, "LoadLocalizedCalls"));
        }
    }

    [Fact]
    public void PatchedFixture_WhenDoesAssetExistThrows_IsCaughtInsideOriginalTryBlock()
    {
        using var workspace = new TestWorkspace();
        string outputPath = ApplyToFixture(workspace);
        using PatchedAssembly patched = PatchedAssembly.Load(outputPath);
        object fake = patched.CreateInstance(FakeContentManagerType);
        fake.GetType().GetProperty("DoesAssetExistThrows")!.SetValue(fake, true);
        fake.GetType().GetProperty("LoadLocalizedThrows")!.SetValue(fake, true);
        object manager = patched.CreateInstance(ManagerType, fake);

        using (new EnvScope(EnvVar, null))
        {
            // Exception from DoesAssetExist is caught by the original catch and ends in the original
            // "tilesheet not found" result (LoadLocalized is not called from the catch path), not an unhandled exception.
            (bool ok, string? name, string? error) = InvokeTryGet(patched, manager, "Maps/missing_sheet");

            Assert.False(ok);
            Assert.Null(name);
            Assert.NotNull(error);
            Assert.Equal(1, ReadInt(fake, "DoesAssetExistCalls"));
            Assert.Equal(0, ReadInt(fake, "LoadLocalizedCalls"));
        }
    }

    [Fact]
    public void PatchedFixture_ThrowingLoadLocalizedWithVanillaFile_RethrowsLikeOriginal()
    {
        using var workspace = new TestWorkspace();
        string outputPath = ApplyToFixture(workspace);
        using PatchedAssembly patched = PatchedAssembly.Load(outputPath);
        object fake = patched.CreateInstance(FakeContentManagerType);
        object manager = patched.CreateInstance(ManagerType, fake);
        patched.Invoke(manager, "AddContentFolderFile", "Maps/broken_sheet");

        using (new EnvScope(EnvVar, null))
        {
            fake.GetType().GetProperty("DoesAssetExistResult")!.SetValue(fake, false);
            fake.GetType().GetProperty("LoadLocalizedThrows")!.SetValue(fake, true);

            TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() => InvokeTryGet(patched, manager, "broken_sheet"));
            Assert.IsType<InvalidOperationException>(ex.InnerException);
        }
    }

    [Fact]
    public void PatchedFixture_KillSwitch_RestoresEagerLoadLocalizedProbe()
    {
        using var workspace = new TestWorkspace();
        string outputPath = ApplyToFixture(workspace);
        using PatchedAssembly patched = PatchedAssembly.Load(outputPath);
        object fake = patched.CreateInstance(FakeContentManagerType);
        object manager = patched.CreateInstance(ManagerType, fake);

        using (new EnvScope(EnvVar, "0"))
        {
            (bool ok, string? name, string? error) = InvokeTryGet(patched, manager, "Maps/Custom_Farm");

            Assert.True(ok);
            Assert.Equal("Maps/Custom_Farm", name);
            Assert.Null(error);
            Assert.Equal(0, ReadInt(fake, "DoesAssetExistCalls"));
            Assert.Equal(1, ReadInt(fake, "LoadLocalizedCalls"));
        }

        foreach (string value in new[] { "false", "OFF" })
        {
            using var scope = new EnvScope(EnvVar, value);
            object fake2 = patched.CreateInstance(FakeContentManagerType);
            object manager2 = patched.CreateInstance(ManagerType, fake2);
            (bool ok, _, _) = InvokeTryGet(patched, manager2, "Maps/Custom_Farm");
            Assert.True(ok);
            Assert.Equal(0, ReadInt(fake2, "DoesAssetExistCalls"));
            Assert.Equal(1, ReadInt(fake2, "LoadLocalizedCalls"));
        }
    }

    [Fact]
    public void Apply_RealNoJitSmapiAssembly_AppliesPassAndKeepsFallback()
    {
        string? realSmapi = FindRealSmapiAssembly(out string? smapiDirectory);
        string? gameDirectory = FindDesktopGameDirectory();
        if (realSmapi is null || smapiDirectory is null || gameDirectory is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = workspace.PathOf("game/StardewModdingAPI.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
        File.Copy(realSmapi, input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions
        {
            PassIds = [PassId],
            ReferenceDirectories = [gameDirectory, smapiDirectory],
        });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        string outputPath = report.Output.AssemblyPath;

        IReadOnlyList<string> body = TestAssert.ReadMethodBody(outputPath, ManagerType, "TryGetTilesheetAssetName", 4);
        Assert.Contains(body, line => line.Contains($"{HelperType}::{HelperMethod}", StringComparison.Ordinal));
        Assert.Contains(body, line => line.Contains("IContentManager::DoesAssetExist<Microsoft.Xna.Framework.Graphics.Texture2D>", StringComparison.Ordinal));
        Assert.Contains(body, line => line.Contains("IContentManager::LoadLocalized<Microsoft.Xna.Framework.Graphics.Texture2D>", StringComparison.Ordinal));

        GamePatchReport second = GamePatcher.Apply(outputPath, workspace.PathOf("out2"), new GamePatcherApplyOptions
        {
            PassIds = [PassId],
            ReferenceDirectories = [gameDirectory, smapiDirectory],
        });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("Already patched", secondPass.Reason, StringComparison.Ordinal);
    }

    private static string ApplyToFixture(TestWorkspace workspace)
    {
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions
        {
            PassIds = [PassId],
            ReferenceDirectories = [AppContext.BaseDirectory],
        });
        Assert.Empty(report.Errors);
        Assert.Equal(GamePatchStatus.Applied, Assert.Single(report.Passes).Status);
        Assert.True(report.Output!.Verified);
        return report.Output.AssemblyPath;
    }

    private static (bool Ok, string? Name, string? Error) InvokeTryGet(PatchedAssembly patched, object manager, string relativePath)
    {
        object?[] args = [relativePath, null, null];
        bool ok = (bool)patched.Invoke(manager, "TryGetTilesheetAssetNameForTest", args)!;
        string? name = args[1]?.GetType().GetProperty("Name")!.GetValue(args[1]) as string;
        return (ok, name, args[2] as string);
    }

    private static int ReadInt(object target, string propertyName) =>
        Convert.ToInt32(target.GetType().GetProperty(propertyName)!.GetValue(target), System.Globalization.CultureInfo.InvariantCulture);

    private static string? FindRealSmapiAssembly(out string? directory)
    {
        directory = null;
        string? overrideDir = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_SMAPI_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir) && File.Exists(Path.Combine(overrideDir, "StardewModdingAPI.dll")))
        {
            directory = overrideDir;
            return Path.Combine(overrideDir, "StardewModdingAPI.dll");
        }

        string? root = FindRepoRoot();
        if (root is null)
        {
            return null;
        }

        string candidate = Path.Combine(root, "external", "Switch-Smapi", "upstream", "SMAPI", "src", "SMAPI", "bin", "Release", "StardewModdingAPI.dll");
        if (!File.Exists(candidate))
        {
            return null;
        }

        directory = Path.GetDirectoryName(candidate);
        return candidate;
    }

    private static string? FindDesktopGameDirectory()
    {
        const string steam = @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley";
        return File.Exists(Path.Combine(steam, "Stardew Valley.dll")) ? steam : null;
    }

    private static string? FindRepoRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "StardewMAPI-nx.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return null;
    }

    private sealed class EnvScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;

        public EnvScope(string name, string? value)
        {
            _name = name;
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }
}
