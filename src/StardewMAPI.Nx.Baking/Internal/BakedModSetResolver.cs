using StardewMAPI.Nx.Core;

namespace StardewMAPI.Nx.Baking.Internal;

/// <summary>Resolved spec list plus whether resolution failed globally (invalid/missing mod root, no mod source).</summary>
internal sealed record BakedModSetResolution(IReadOnlyList<BakedModSpec> Specs, bool Fatal);

/// <summary>Resolves the spec list to bake from either explicit mods or mod roots.</summary>
internal static class BakedModSetResolver
{
    public static BakedModSetResolution Resolve(BakingOptions options, List<BakingDiagnostic> diagnostics, bool lenient = false)
    {
        if (options.Mods.Count > 0)
        {
            if (options.ModRoots.Count > 0)
            {
                diagnostics.Add(Warning(
                    "MOD_ROOTS_IGNORED",
                    "Both Mods and ModRoots were specified; ModRoots are ignored and the explicit Mods list is used."));
            }

            return new BakedModSetResolution(options.Mods.ToArray(), Fatal: false);
        }

        if (options.ModRoots.Count == 0)
        {
            diagnostics.Add(Error("NO_MODS", "At least one mod root (ModRoots) or explicit mod (Mods) is required."));
            return new BakedModSetResolution([], Fatal: true);
        }

        ModDiscoveryResult discovery = ModDiscovery.Discover(options.ModRoots);
        foreach (string error in discovery.Errors)
            diagnostics.Add(Error("MOD_DISCOVERY", error));
        foreach (string warning in discovery.Warnings)
            diagnostics.Add(Warning("MOD_DISCOVERY", warning));
        if (discovery.Errors.Count > 0)
            return new BakedModSetResolution([], Fatal: true);

        // Match the runtime: a resolved dependency whose installed version is below MinimumVersion fails the mod
        // even when the dependency entry is optional (SMAPI's ProcessDependencies checks every resolved dependency).
        DependencyResolutionResult resolution = DependencyResolver.Resolve(discovery.Candidates, failOnUnsatisfiedOptionalVersion: true);
        foreach (string error in resolution.Errors)
            diagnostics.Add(Error("MOD_RESOLUTION", error));
        foreach (string warning in resolution.Warnings)
            diagnostics.Add(Warning("MOD_RESOLUTION", warning));
        if (resolution.Errors.Count > 0 && !lenient)
            return new BakedModSetResolution([], Fatal: false);

        if (resolution.LoadOrder.Count == 0)
        {
            diagnostics.Add(Warning("NO_MODS_FOUND", "No valid mods were found under the given mod roots."));
            return new BakedModSetResolution([], Fatal: false);
        }

        return new BakedModSetResolution(
            resolution.LoadOrder
                .Select(candidate => BakedModSpec.FromCandidate(candidate))
                .ToArray(),
            Fatal: false);
    }

    private static BakingDiagnostic Warning(string code, string message) => new()
    {
        Severity = BakingSeverity.Warning,
        Code = code,
        Message = message,
    };

    private static BakingDiagnostic Error(string code, string message) => new()
    {
        Severity = BakingSeverity.Error,
        Code = code,
        Message = message,
    };
}
