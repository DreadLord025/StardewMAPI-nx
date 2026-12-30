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

    /// <summary>
    /// Whether <c>GetApi&lt;T&gt;</c> interface proxies are scanned from the mod entry DLLs (plus the no-JIT
    /// <c>StardewModdingAPI.dll</c>) and generated into <c>GeneratedApiProxies.g.cs</c>. Defaults to <c>true</c>;
    /// set to <c>false</c> to emit the catalog-only output even when mods call <c>GetApi&lt;T&gt;</c>.
    /// </summary>
    public bool EnableApiProxies { get; init; } = true;

    /// <summary>
    /// Directory containing the Stardew Valley game assemblies referenced by proxied interface signatures
    /// (<c>Stardew Valley.dll</c>, <c>StardewValley.GameData.dll</c>, <c>MonoGame.Framework.dll</c>,
    /// <c>xTile.dll</c>, <c>BmFont.dll</c>).
    /// </summary>
    public string? GameDirectory { get; init; }

    /// <summary>Explicit path of <c>MonoGame.Framework.dll</c>; overrides the copy found in <see cref="GameDirectory"/>.</summary>
    public string? MonoGameAssemblyPath { get; init; }

    /// <summary>
    /// Additional directories searched for contract assemblies shared between mods during proxy scanning.
    /// When such an assembly declares a proxied interface it is also referenced by the emitted project.
    /// </summary>
    public IReadOnlyList<string> ProxySearchDirectories { get; init; } = [];

    /// <summary>The host mods root used to derive each mod's <c>DirectoryPath</c> (POSIX-rooted SD path, for example <c>/switch/StardewMAPI-nx/Mods</c>).</summary>
    public string HostModsPath { get; init; } = "/switch/StardewMAPI-nx/Mods";

    /// <summary>
    /// Whether to emit the executable bootstrap entry point (<c>BakedModBootstrap.g.cs</c> plus the embedded
    /// <c>StardewMAPI.Nx.Host</c> sources) and build the generated project as an <c>Exe</c> entry assembly for
    /// <c>mono_jit_exec</c> (<c>default_assembly = /&lt;ProjectName&gt;.dll</c>). Defaults to <c>true</c>; set to
    /// <c>false</c> for the catalog-only <c>Library</c> output.
    /// </summary>
    public bool EnableBootstrap { get; init; } = true;

    /// <summary>The class name of the generated bootstrap entry point (emitted in <see cref="Namespace"/>).</summary>
    public string BootstrapClassName { get; init; } = "BakedModBootstrap";

    /// <summary>Whether <see cref="BakedCatalogBuilder.BuildAsync"/> invokes <c>dotnet build</c> on the emitted project.</summary>
    public bool Compile { get; init; }

    /// <summary>
    /// Rewrite mod entry DLLs whose entry type is internal (for example <c>internal class ModEntry : Mod</c>,
    /// the shape used by ContentPatcher, SpaceCore, GenericModConfigMenu, ...) to make the entry type public
    /// before the catalog is emitted. The generated catalog names the entry type directly
    /// (<c>typeof(global::Ns.ModEntry)</c>), which C# cannot compile for a non-public type (CS0122); the runtime
    /// <c>Activator.CreateInstance(Type)</c> itself only needs a public parameterless constructor. The DLL is
    /// rewritten in place (IL unchanged; visibility widened; strong-name signature, if any, is not re-signed).
    /// Defaults to <c>false</c> (non-public entry types are reported as <c>ENTRY_TYPE_NOT_PUBLIC</c>).
    /// </summary>
    public bool PublicizeEntryTypes { get; init; }

    /// <summary>The build configuration passed to <c>dotnet build</c> when <see cref="Compile"/> is set.</summary>
    public string Configuration { get; init; } = "Release";

    /// <summary>
    /// When <c>true</c>, an invalid or unresolvable mod is skipped with error diagnostics instead of aborting the
    /// whole bake, so the remaining mods still produce a bootable catalog (per-mod fallback). Per-mod failures
    /// (manifest validation, entry-type resolution, dependency resolution, duplicate IDs/assembly names) are
    /// reported against the skipped mod; proxy failures are downgraded to warnings and only affect the broken
    /// interface. Global errors (invalid options, missing mod root, invalid patch plan, bootstrap failures) are
    /// still fatal. Defaults to <c>false</c> (strict all-or-nothing behavior); the Baking CLI enables it unless
    /// <c>--strict</c> is passed.
    /// </summary>
    public bool SkipInvalidMods { get; init; }

    /// <summary>
    /// The no-JIT SMAPI host version that <c>MinimumApiVersion</c> is checked against at bake time (mirrors the
    /// runtime <c>ModResolver.ValidateManifests</c> check). Defaults to the Switch host version <c>4.5.2</c>;
    /// set to <c>null</c> to disable the check.
    /// </summary>
    public string? HostApiVersion { get; init; } = "4.5.2";

    /// <summary>
    /// The game version that <c>MinimumGameVersion</c> is checked against at bake time (mirrors the runtime
    /// <c>ModResolver.ValidateManifests</c> check). Defaults to the Switch host game version <c>1.6.15</c>;
    /// set to <c>null</c> to disable the check.
    /// </summary>
    public string? HostGameVersion { get; init; } = "1.6.15";
}
