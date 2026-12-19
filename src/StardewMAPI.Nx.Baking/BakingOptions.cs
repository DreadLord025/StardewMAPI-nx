using StardewMAPI.Nx.Core;

namespace StardewMAPI.Nx.Baking;

/// <summary>Options controlling baked mod catalog generation, project emission and optional compilation.</summary>
public sealed record BakingOptions
{
    /// <summary>Mod root directories scanned with <see cref="ModDiscovery"/> and ordered with <see cref="DependencyResolver"/> when <see cref="Mods"/> is empty.</summary>
    public IReadOnlyList<string> ModRoots { get; init; } = [];

    /// <summary>An explicit, already-resolved mod list (load order is preserved). Takes precedence over <see cref="ModRoots"/>.</summary>
    public IReadOnlyList<BakedModSpec> Mods { get; init; } = [];

    /// <summary>Directory where the generated source, project, manifest and patch plan are written.</summary>
    public string OutputDirectory { get; init; } = string.Empty;

    /// <summary>The namespace of the generated catalog class.</summary>
    public string Namespace { get; init; } = "StardewMAPI.Nx.Baked";

    /// <summary>The name of the generated catalog class.</summary>
    public string CatalogClassName { get; init; } = "GeneratedBakedModCatalog";

    /// <summary>The assembly and project name for the emitted project (also the project file base name).</summary>
    public string ProjectName { get; init; } = "BakedMods";

    /// <summary>The target framework of the emitted project.</summary>
    public string TargetFramework { get; init; } = "net8.0";

    /// <summary>Path of the no-JIT <c>StardewModdingAPI.dll</c> referenced by the emitted project.</summary>
    public string? SmapiAssemblyPath { get; init; }

    /// <summary>Additional assembly references for the emitted project (for example <c>MonoGame.Framework.dll</c>).</summary>
    public IReadOnlyList<string> AdditionalReferences { get; init; } = [];

    /// <summary>Path of a Patcher v2 <c>patch-plan.json</c> file to validate, copy and embed.</summary>
    public string? PatchPlanPath { get; init; }

    /// <summary>Whether the generated catalog implements <c>IBakedProxyProvider</c>.</summary>
    public bool EnableProxyProvider { get; init; } = true;

    /// <summary>Whether the generated catalog implements <c>IBakedHarmonyPlanProvider</c>.</summary>
    public bool EnableHarmonyPlanProvider { get; init; } = true;

    /// <summary>Optional proxy factories emitted into <c>RegisterInterfaceProxies()</c>.</summary>
    public IReadOnlyList<BakedProxyRegistration> ProxyRegistrations { get; init; } = [];

    /// <summary>The host (SD card) mods root used to derive each mod's <c>DirectoryPath</c> (for example <c>sdmc:/stardew/Mods</c>).</summary>
    public string HostModsPath { get; init; } = "sdmc:/stardew/Mods";

    /// <summary>Whether <see cref="BakedCatalogBuilder.BuildAsync"/> invokes <c>dotnet build</c> on the emitted project.</summary>
    public bool Compile { get; init; }

    /// <summary>The build configuration passed to <c>dotnet build</c> when <see cref="Compile"/> is set.</summary>
    public string Configuration { get; init; } = "Release";
}
