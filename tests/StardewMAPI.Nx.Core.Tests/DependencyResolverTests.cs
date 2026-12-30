using Xunit;

namespace StardewMAPI.Nx.Core.Tests;

public class DependencyResolverTests
{
    private static string[] LoadIds(DependencyResolutionResult result)
        => result.LoadOrder.Select(candidate => candidate.Manifest!.UniqueID).ToArray();

    [Fact]
    public void Resolve_OrdersDependenciesBeforeDependents_AndAlphabeticallyWhenAvailable()
    {
        var candidates = new[]
        {
            TestData.Candidate("Mod.Alpha", dependencies: [("Mod.Beta", null, true)]),
            TestData.Candidate("Mod.Beta", dependencies: [("Mod.Gamma", null, true)]),
            TestData.Candidate("Mod.Gamma"),
            TestData.Candidate("Mod.Delta"),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.True(result.Ok);
        Assert.Empty(result.Errors);
        Assert.Empty(result.SkippedMods);
        Assert.Empty(result.Warnings);
        Assert.Equal(["Mod.Delta", "Mod.Gamma", "Mod.Beta", "Mod.Alpha"], LoadIds(result));
    }

    [Fact]
    public void Resolve_IndependentMods_AreOrderedAlphabetically()
    {
        var candidates = new[]
        {
            TestData.Candidate("Mod.Charlie"),
            TestData.Candidate("Mod.Alpha"),
            TestData.Candidate("Mod.Bravo"),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.Equal(["Mod.Alpha", "Mod.Bravo", "Mod.Charlie"], LoadIds(result));
        Assert.True(result.Ok);
    }

    [Fact]
    public void Resolve_Cycle_SkipsCycleMembersAndDependents()
    {
        var candidates = new[]
        {
            TestData.Candidate("Cycle.A", dependencies: [("Cycle.B", null, true)]),
            TestData.Candidate("Cycle.B", dependencies: [("Cycle.A", null, true)]),
            TestData.Candidate("Cycle.C", dependencies: [("Cycle.A", null, true)]),
            TestData.Candidate("Cycle.D"),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.False(result.Ok);
        Assert.Equal(["Cycle.D"], LoadIds(result));
        Assert.Equal(3, result.SkippedMods.Count);

        var skippedA = result.SkippedMods.Single(skipped => skipped.UniqueID == "Cycle.A");
        var skippedB = result.SkippedMods.Single(skipped => skipped.UniqueID == "Cycle.B");
        var skippedC = result.SkippedMods.Single(skipped => skipped.UniqueID == "Cycle.C");

        Assert.Contains("Dependency cycle detected", skippedA.Reason);
        Assert.Contains("Cycle.A", skippedA.Reason);
        Assert.Contains("Cycle.B", skippedA.Reason);
        Assert.Contains("Dependency cycle detected", skippedB.Reason);
        Assert.Contains("Required dependency 'Cycle.A' was skipped", skippedC.Reason);
        Assert.Contains(result.Errors, error => error.Contains("Dependency cycle detected"));
        Assert.Equal(3, result.Errors.Count);
    }

    [Fact]
    public void Resolve_LongerCycle_IsDetected()
    {
        var candidates = new[]
        {
            TestData.Candidate("Ring.One", dependencies: [("Ring.Two", null, true)]),
            TestData.Candidate("Ring.Two", dependencies: [("Ring.Three", null, true)]),
            TestData.Candidate("Ring.Three", dependencies: [("Ring.One", null, true)]),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.Empty(result.LoadOrder);
        Assert.Equal(3, result.SkippedMods.Count);
        Assert.All(result.SkippedMods, skipped => Assert.Contains("Dependency cycle detected", skipped.Reason));
        Assert.Contains(result.SkippedMods, skipped => skipped.Reason.Contains("Ring.One -> Ring.Two -> Ring.Three -> Ring.One"));
    }

    [Fact]
    public void Resolve_MissingRequiredDependency_SkipsTransitively()
    {
        var candidates = new[]
        {
            TestData.Candidate("Mod.App", dependencies: [("Mod.Missing", "1.0.0", true)]),
            TestData.Candidate("Mod.Top", dependencies: [("Mod.App", null, true)]),
            TestData.Candidate("Mod.Independent"),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.False(result.Ok);
        Assert.Equal(["Mod.Independent"], LoadIds(result));
        Assert.Equal(2, result.SkippedMods.Count);

        var skippedApp = result.SkippedMods.Single(skipped => skipped.UniqueID == "Mod.App");
        Assert.Contains("Missing required dependency 'Mod.Missing'", skippedApp.Reason);
        Assert.Contains("minimum version 1.0.0", skippedApp.Reason);

        var skippedTop = result.SkippedMods.Single(skipped => skipped.UniqueID == "Mod.Top");
        Assert.Contains("Required dependency 'Mod.App' was skipped", skippedTop.Reason);
        Assert.Equal(2, result.Errors.Count);
    }

    [Fact]
    public void Resolve_OptionalDependencyMissing_LoadsWithWarning()
    {
        var candidates = new[]
        {
            TestData.Candidate("Mod.App", dependencies: [("Mod.Optional", "2.0.0", false)]),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.True(result.Ok);
        Assert.Empty(result.Errors);
        Assert.Empty(result.SkippedMods);
        Assert.Equal(["Mod.App"], LoadIds(result));
        Assert.Contains(
            result.Warnings,
            warning => warning.Contains("optional dependency 'Mod.Optional'") && warning.Contains("not installed"));
    }

    [Fact]
    public void Resolve_VersionMismatch_RequiredSkipsAndOptionalWarns()
    {
        var candidates = new[]
        {
            TestData.Candidate("Mod.Lib", version: "1.0.0"),
            TestData.Candidate("Mod.NeedsNew", dependencies: [("Mod.Lib", "2.0.0", true)]),
            TestData.Candidate("Mod.OptionalOld", dependencies: [("Mod.Lib", "2.0.0", false)]),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.False(result.Ok);
        Assert.Equal(["Mod.Lib", "Mod.OptionalOld"], LoadIds(result));

        var skipped = Assert.Single(result.SkippedMods);
        Assert.Equal("Mod.NeedsNew", skipped.UniqueID);
        Assert.Contains("Requires dependency 'Mod.Lib' >= 2.0.0", skipped.Reason);
        Assert.Contains("version 1.0.0 is installed", skipped.Reason);

        Assert.Contains(
            result.Warnings,
            warning => warning.Contains("optional dependency 'Mod.Lib'") && warning.Contains(">= 2.0.0 is required"));
    }

    [Fact]
    public void Resolve_PrereleaseVersion_DoesNotSatisfyStableMinimum()
    {
        var candidates = new[]
        {
            TestData.Candidate("Mod.Lib", version: "1.0.0-beta"),
            TestData.Candidate("Mod.App", dependencies: [("Mod.Lib", "1.0.0", true)]),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.False(result.Ok);
        Assert.Equal(["Mod.Lib"], LoadIds(result));
        var skipped = Assert.Single(result.SkippedMods);
        Assert.Equal("Mod.App", skipped.UniqueID);
        Assert.Contains(">= 1.0.0", skipped.Reason);
    }

    [Fact]
    public void Resolve_DuplicateUniqueId_SkipsLaterCandidateDeterministically()
    {
        var directoryZ = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.Tests", "virtual", "z-mod");
        var directoryA = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.Tests", "virtual", "a-mod");
        var candidates = new[]
        {
            TestData.Candidate("Dup.Mod", version: "2.0.0", directory: directoryZ),
            TestData.Candidate("Dup.Mod", version: "1.0.0", directory: directoryA),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.False(result.Ok);
        var loaded = Assert.Single(result.LoadOrder);
        Assert.Equal(directoryA, loaded.Directory);
        Assert.Equal("1.0.0", loaded.Manifest!.Version);

        var skipped = Assert.Single(result.SkippedMods);
        Assert.Equal("Dup.Mod", skipped.UniqueID);
        Assert.Contains("Duplicate UniqueID 'Dup.Mod'", skipped.Reason);
        Assert.Contains(directoryZ, skipped.Reason);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void Resolve_InvalidCandidate_SkipsAndInvalidDependencyFailsDependent()
    {
        var invalid = TestData.Candidate("Tests.Invalid") with
        {
            Errors = ["EntryDll file 'Mod.dll' was not found in the mod directory."],
        };
        var candidates = new[]
        {
            invalid,
            TestData.Candidate("Tests.Dependent", dependencies: [("Tests.Invalid", null, true)]),
            TestData.Candidate("Tests.Good"),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.False(result.Ok);
        Assert.Equal(["Tests.Good"], LoadIds(result));
        Assert.Equal(2, result.SkippedMods.Count);

        var skippedInvalid = result.SkippedMods.Single(skipped => skipped.UniqueID == "Tests.Invalid");
        Assert.Contains("Invalid mod:", skippedInvalid.Reason);
        Assert.Contains("was not found", skippedInvalid.Reason);

        var skippedDependent = result.SkippedMods.Single(skipped => skipped.UniqueID == "Tests.Dependent");
        Assert.Contains("Required dependency 'Tests.Invalid' is invalid", skippedDependent.Reason);
        Assert.Equal(2, result.Errors.Count);
    }

    [Fact]
    public void Resolve_OptionalCycles_DoNotFailAllMembers()
    {
        var pureOptional = new[]
        {
            TestData.Candidate("Opt.A", dependencies: [("Opt.B", null, false)]),
            TestData.Candidate("Opt.B", dependencies: [("Opt.A", null, false)]),
        };

        var pureResult = DependencyResolver.Resolve(pureOptional);

        Assert.Equal(["Opt.A"], LoadIds(pureResult));
        SkippedMod skippedB = Assert.Single(pureResult.SkippedMods);
        Assert.Equal("Opt.B", skippedB.UniqueID);
        Assert.Contains(pureResult.Warnings, warning => warning.Contains("optional dependency 'Opt.B'") && warning.Contains("skipped"));
        Assert.DoesNotContain(pureResult.SkippedMods, skipped => skipped.UniqueID == "Opt.A");

        var mixed = new[]
        {
            TestData.Candidate("Mix.A", dependencies: [("Mix.B", null, false)]),
            TestData.Candidate("Mix.B", dependencies: [("Mix.A", null, true)]),
        };

        var mixedResult = DependencyResolver.Resolve(mixed);

        Assert.Equal(["Mix.A"], LoadIds(mixedResult));
        SkippedMod skippedMixB = Assert.Single(mixedResult.SkippedMods);
        Assert.Equal("Mix.B", skippedMixB.UniqueID);
        Assert.Contains(mixedResult.Warnings, warning => warning.Contains("optional dependency 'Mix.B'"));
    }

    [Fact]
    public void Resolve_OptionalVersionMismatch_CanFailLikeRuntime()
    {
        var candidates = new[]
        {
            TestData.Candidate("Opt.Lib", version: "1.5.0"),
            TestData.Candidate("Opt.User", dependencies: [("Opt.Lib", "2.0.0", false)]),
        };

        var result = DependencyResolver.Resolve(candidates, failOnUnsatisfiedOptionalVersion: true);

        Assert.False(result.Ok);
        Assert.Equal(["Opt.Lib"], LoadIds(result));
        SkippedMod skipped = Assert.Single(result.SkippedMods);
        Assert.Equal("Opt.User", skipped.UniqueID);
        Assert.Contains("Requires dependency 'Opt.Lib' >= 2.0.0", skipped.Reason);
    }

    [Fact]
    public void Resolve_OptionalPresentDependency_IsOrderedBeforeDependent()
    {
        var candidates = new[]
        {
            TestData.Candidate("A.Addon", dependencies: [("Z.Base", "1.0.0", false)]),
            TestData.Candidate("Z.Base", version: "1.0.0"),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.True(result.Ok);
        Assert.Empty(result.Warnings);
        Assert.Equal(["Z.Base", "A.Addon"], LoadIds(result));
    }

    [Fact]
    public void Resolve_SelfDependency_RequiredFailsAndOptionalWarns()
    {
        var candidates = new[]
        {
            TestData.Candidate("Self.Required", dependencies: [("Self.Required", null, true)]),
            TestData.Candidate("Self.Optional", dependencies: [("Self.Optional", null, false)]),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.False(result.Ok);
        Assert.Equal(["Self.Optional"], LoadIds(result));

        var skipped = Assert.Single(result.SkippedMods);
        Assert.Equal("Self.Required", skipped.UniqueID);
        Assert.Contains("depends on itself", skipped.Reason);
        Assert.Contains(result.Warnings, warning => warning.Contains("optional dependency on itself"));
    }

    [Fact]
    public void Resolve_DependencyIdsAreMatchedCaseInsensitively()
    {
        var candidates = new[]
        {
            TestData.Candidate("Mod.User", dependencies: [("lib.core", null, true)]),
            TestData.Candidate("Lib.Core", version: "1.0.0"),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.True(result.Ok);
        Assert.Equal(["Lib.Core", "Mod.User"], LoadIds(result));
    }

    [Fact]
    public void Resolve_ContentPackFor_IsTreatedAsRequiredDependency()
    {
        var packOnly = new[]
        {
            TestData.Candidate("A.Pack", entryDll: null, contentPackFor: "Z.Framework"),
        };

        var missingResult = DependencyResolver.Resolve(packOnly);

        Assert.False(missingResult.Ok);
        Assert.Empty(missingResult.LoadOrder);
        var skippedPack = Assert.Single(missingResult.SkippedMods);
        Assert.Contains("Missing required dependency 'Z.Framework'", skippedPack.Reason);

        var withFramework = new[]
        {
            TestData.Candidate("A.Pack", entryDll: null, contentPackFor: "Z.Framework"),
            TestData.Candidate("Z.Framework", version: "1.0.0"),
        };

        var orderedResult = DependencyResolver.Resolve(withFramework);

        Assert.True(orderedResult.Ok);
        Assert.Equal(["Z.Framework", "A.Pack"], LoadIds(orderedResult));
    }

    [Fact]
    public void Resolve_ContentPack_IsOrderedAfterItsDependency()
    {
        var candidates = new[]
        {
            TestData.Candidate(
                "Tester.ContentPack",
                version: "1.0.0",
                entryDll: null,
                contentPackFor: "Pathoschild.ContentPatcher",
                dependencies: [("Pathoschild.ContentPatcher", "2.0.0", true)]),
            TestData.Candidate("Pathoschild.ContentPatcher", version: "2.0.0"),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.True(result.Ok);
        Assert.Equal(["Pathoschild.ContentPatcher", "Tester.ContentPack"], LoadIds(result));
        Assert.Equal(ModKind.ContentPack, result.LoadOrder[1].Kind);
        Assert.Equal(ModKind.SourceMod, result.LoadOrder[0].Kind);
    }

    [Fact]
    public void Resolve_NoCandidates_ReturnsEmptyOkResult()
    {
        var result = DependencyResolver.Resolve([]);

        Assert.True(result.Ok);
        Assert.Empty(result.LoadOrder);
        Assert.Empty(result.SkippedMods);
        Assert.Empty(result.Warnings);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Resolve_DuplicateDependencyEntries_UseStrictestRequirement()
    {
        var candidates = new[]
        {
            TestData.Candidate(
                "Mod.App",
                dependencies: [("Mod.Lib", "1.0.0", false), ("Mod.Lib", "2.0.0", true)]),
            TestData.Candidate("Mod.Lib", version: "1.5.0"),
        };

        var result = DependencyResolver.Resolve(candidates);

        Assert.False(result.Ok);
        Assert.Equal(["Mod.Lib"], LoadIds(result));
        var skipped = Assert.Single(result.SkippedMods);
        Assert.Contains("Requires dependency 'Mod.Lib' >= 2.0.0", skipped.Reason);

        var missingCandidates = new[]
        {
            TestData.Candidate(
                "Mod.App",
                dependencies: [("Mod.Lib", null, false), ("Mod.Lib", null, true)]),
        };

        var missingResult = DependencyResolver.Resolve(missingCandidates);

        Assert.False(missingResult.Ok);
        var missingSkipped = Assert.Single(missingResult.SkippedMods);
        Assert.Contains("Missing required dependency 'Mod.Lib'", missingSkipped.Reason);
    }

    [Fact]
    public void Resolve_KeepsSkippedModsReasonsList()
    {
        var candidates = new[]
        {
            TestData.Candidate("Mod.App", dependencies: [("Mod.MissingA", null, true), ("Mod.MissingB", null, true)]),
        };

        var result = DependencyResolver.Resolve(candidates);

        var skipped = Assert.Single(result.SkippedMods);
        Assert.Equal(2, skipped.Reasons.Count);
        Assert.Contains("Mod.MissingA", skipped.Reason);
        Assert.Contains("Mod.MissingB", skipped.Reason);
    }
}
