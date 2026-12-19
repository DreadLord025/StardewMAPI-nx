using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Plugins.SwitchSmapi;

/// <summary>How a Switch-SMAPI source path or output is consumed by the embedded build.</summary>
public enum SwitchSmapiComponentUsage
{
    CompatApi,
    RuntimeDependency,
    UpstreamSource,
    ModLoadingSemantics,
    OfflinePatchShimAsset,
    AtmosphereInactive,
}

public sealed record SwitchSmapiComponent
{
    public required string Path { get; init; }

    public required string Name { get; init; }

    public required SwitchSmapiComponentUsage Usage { get; init; }

    public bool Active { get; init; } = true;

    public required string Description { get; init; }

    public string? HostReplacement { get; init; }
}

public sealed record HostReplacement
{
    public required string AtmosphereComponent { get; init; }

    public required string HostReplacementComponent { get; init; }

    public required string Reason { get; init; }
}

/// <summary>Notes describing the embedded plugin mode, serialized as "EmbeddedPluginMode".</summary>
public sealed record EmbeddedPluginModeNotes
{
    public string Mode { get; init; } = "embedded";

    public bool Enabled { get; init; } = true;

    public string Summary { get; init; } = string.Empty;

    public IReadOnlyList<string> Notes { get; init; } = [];

    public IReadOnlyList<string> ActiveCapabilities { get; init; } = [];

    public IReadOnlyList<string> DisabledAtmosphereFeatures { get; init; } = [];
}

/// <summary>
/// Describes how external/Switch-Smapi is consumed as an embedded plugin:
/// compat API shims and offline patch/shim assets are active, while every
/// Atmosphere exefs/subsdk9/NPDM/IPS feature is inactive.
/// </summary>
public sealed record SwitchSmapiEmbeddedConfig
{
    public string SchemaVersion { get; init; } = "1.0";

    public string PluginId { get; init; } = SwitchSmapiPlugin.PluginId;

    public string Mode { get; init; } = "embedded";

    public string SubmodulePath { get; init; } = SwitchSmapiPaths.DefaultSubmodulePath;

    public bool RequiresAtmosphereExefs { get; init; }

    public bool RequiresSubsdk9 { get; init; }

    public bool RequiresMainNpdm { get; init; }

    public bool RequiresAtmosphere { get; init; }

    public EmbeddedPluginModeNotes EmbeddedPluginMode { get; init; } = new();

    public IReadOnlyList<SwitchSmapiComponent> Components { get; init; } = [];

    public IReadOnlyList<string> ConsumedSourcePaths { get; init; } = [];

    public IReadOnlyList<string> ExcludedAtmospherePaths { get; init; } = [];

    public IReadOnlyList<string> OfflinePatchAndShimAssets { get; init; } = [];

    public IReadOnlyList<HostReplacement> HostReplacements { get; init; } = [];

    public IReadOnlyList<string> MigrationNotes { get; init; } = [];

    public IReadOnlyList<string> RequiredManagedAssemblies { get; init; } = [];

    public string ManagedAssemblyTargetDirectory { get; init; } = "switch-smapi";

    public IReadOnlyList<string> EnvironmentVariables { get; init; } = [];

    public static SwitchSmapiEmbeddedConfig CreateDefault() =>
        new()
        {
            RequiresAtmosphereExefs = false,
            RequiresSubsdk9 = false,
            RequiresMainNpdm = false,
            RequiresAtmosphere = false,
            EmbeddedPluginMode = new EmbeddedPluginModeNotes
            {
                Mode = "embedded",
                Enabled = true,
                Summary = "Switch-SMAPI is consumed as an embedded plugin inside the StardewMAPI-nx AOT NRO; Atmosphere exefs/subsdk9 injection is not required and stays disabled.",
                Notes =
                [
                    "No Atmosphere CFW installation is required: StardewMAPI-nx builds a self-contained homebrew NRO.",
                    "No exefs/subsdk9 module, main.npdm, or IPS patch is generated or deployed by this plugin.",
                    "The Switch-SMAPI compat API (StardewModdingAPI.dll + SMAPI.Toolkit.CoreInterfaces.dll) and its runtime dependencies are staged for Mono AOT embedding.",
                    "Upstream SMAPI 4.5.2 source and Harmony are consumed as offline patch/shim assets in the host patch stage.",
                    "Manifest parsing and semantic-version rules follow the embedded Switch-SMAPI / SMAPI 4.5.2 semantics.",
                    "Switch-SMAPI's own README notes that official Switch Stardew 1.6.15.13 is BRUTE-compiled without Mono; embedded mode avoids injecting the official title entirely.",
                ],
                ActiveCapabilities =
                [
                    "SMAPI 4.5.2 public API compat shim (StardewModdingAPI.dll)",
                    "Upstream core interfaces identity (SMAPI.Toolkit.CoreInterfaces.dll)",
                    "Switch-SMAPI mod loading and manifest semantics (SwitchSMAPI.dll)",
                    "Harmony + JSON runtime dependencies for embedded mods",
                    "Offline patch/shim asset references for the host patch stage",
                ],
                DisabledAtmosphereFeatures =
                [
                    "atmosphere/contents/<title-id>/exefs/subsdk9 injection",
                    "atmosphere/contents/<title-id>/exefs/main.npdm generation",
                    "ARM64 native bootstrap (src/native, smapi_bootstrap_init)",
                    "IPS patch generation (tools/generate_patch.py)",
                    "Atmosphere SD-card packager/installer (tools/package_mod.py, tools/install.py)",
                ],
            },
            Components =
            [
                new SwitchSmapiComponent
                {
                    Path = "src/compat/StardewModdingAPI",
                    Name = "StardewModdingAPI compat shim",
                    Usage = SwitchSmapiComponentUsage.CompatApi,
                    Active = true,
                    Description = "SMAPI 4.5.2 public API surface compiled as StardewModdingAPI.dll for embedded mods.",
                },
                new SwitchSmapiComponent
                {
                    Path = "src/compat/SMAPI.Toolkit.CoreInterfaces",
                    Name = "SMAPI core interfaces",
                    Usage = SwitchSmapiComponentUsage.CompatApi,
                    Active = true,
                    Description = "Upstream SMAPI.Toolkit.CoreInterfaces compiled verbatim for IManifest/ISemanticVersion type identity.",
                },
                new SwitchSmapiComponent
                {
                    Path = "src/managed/SwitchSMAPI",
                    Name = "SwitchSMAPI managed engine",
                    Usage = SwitchSmapiComponentUsage.ModLoadingSemantics,
                    Active = true,
                    Description = "Mod discovery, manifest and dependency-ordering semantics retained as SwitchSMAPI.dll; native hooking is replaced by the host loader.",
                },
                new SwitchSmapiComponent
                {
                    Path = "upstream/SMAPI",
                    Name = "Upstream SMAPI 4.5.2 snapshot",
                    Usage = SwitchSmapiComponentUsage.UpstreamSource,
                    Active = true,
                    Description = "Pristine upstream source snapshot used as the API contract and reference for offline patch behavior.",
                },
                new SwitchSmapiComponent
                {
                    Path = "upstream/SMAPI/build/0Harmony.dll",
                    Name = "Harmony runtime binary",
                    Usage = SwitchSmapiComponentUsage.OfflinePatchShimAsset,
                    Active = true,
                    Description = "Harmony runtime binary consumed for offline/embedded patching; no runtime JIT detours are required on Switch.",
                },
                new SwitchSmapiComponent
                {
                    Path = "src/native",
                    Name = "ARM64 native bootstrap (subsdk9)",
                    Usage = SwitchSmapiComponentUsage.AtmosphereInactive,
                    Active = false,
                    Description = "Atmosphere process-injection bootstrap; not used in embedded plugin mode.",
                    HostReplacement = "StardewMAPI-nx libnx NRO launcher and Mono AOT runtime.",
                },
                new SwitchSmapiComponent
                {
                    Path = "atmosphere/contents/<title-id>/exefs/subsdk9",
                    Name = "Atmosphere exefs/subsdk9 module",
                    Usage = SwitchSmapiComponentUsage.AtmosphereInactive,
                    Active = false,
                    Description = "Atmosphere sibling module deployment; never produced by the embedded pipeline.",
                    HostReplacement = "Self-contained NRO (no exefs injection, no Atmosphere requirement).",
                },
                new SwitchSmapiComponent
                {
                    Path = "atmosphere/contents/<title-id>/exefs/main.npdm",
                    Name = "Patched main.npdm",
                    Usage = SwitchSmapiComponentUsage.AtmosphereInactive,
                    Active = false,
                    Description = "Atmosphere filesystem permission NPDM; not needed for homebrew NRO builds.",
                    HostReplacement = "None; the generated NRO runs directly under homebrew launchers/emulators.",
                },
                new SwitchSmapiComponent
                {
                    Path = "tools/generate_npdm.py",
                    Name = "NPDM generator",
                    Usage = SwitchSmapiComponentUsage.AtmosphereInactive,
                    Active = false,
                    Description = "Atmosphere NPDM patching utility; excluded from embedded mode.",
                    HostReplacement = "Not required.",
                },
                new SwitchSmapiComponent
                {
                    Path = "tools/generate_patch.py",
                    Name = "Atmosphere IPS patch generator",
                    Usage = SwitchSmapiComponentUsage.AtmosphereInactive,
                    Active = false,
                    Description = "Heuristic Atmosphere IPS patch generator; excluded from embedded mode.",
                    HostReplacement = "Offline Harmony IL patch stage (pre-AOT, Mono.Cecil).",
                },
                new SwitchSmapiComponent
                {
                    Path = "tools/package_mod.py",
                    Name = "Atmosphere SD-card packager",
                    Usage = SwitchSmapiComponentUsage.AtmosphereInactive,
                    Active = false,
                    Description = "Packages atmosphere/ exefs modules and SMAPI/ for Atmosphere; not used by StardewMAPI-nx.",
                    HostReplacement = "StardewMAPI-nx package stage writing the SD payload (switch/*.nro).",
                },
                new SwitchSmapiComponent
                {
                    Path = "tools/install.py",
                    Name = "Atmosphere installer",
                    Usage = SwitchSmapiComponentUsage.AtmosphereInactive,
                    Active = false,
                    Description = "Copies Atmosphere payloads to an SD card; not used in embedded mode.",
                    HostReplacement = "StardewMAPI-nx package output copied by the user.",
                },
            ],
            ConsumedSourcePaths =
            [
                "src/compat/StardewModdingAPI",
                "src/compat/SMAPI.Toolkit.CoreInterfaces",
                "src/managed/SwitchSMAPI",
                "src/managed/SwitchSMAPI.sln",
                "upstream/README.md",
                "upstream/SMAPI",
                "upstream/SMAPI/build/0Harmony.dll",
            ],
            ExcludedAtmospherePaths =
            [
                "atmosphere/",
                "atmosphere/contents/*/exefs/subsdk9",
                "atmosphere/contents/*/exefs/main.npdm",
                "src/native/",
                "tools/generate_npdm.py",
                "tools/generate_patch.py",
                "tools/package_mod.py",
                "tools/install.py",
            ],
            OfflinePatchAndShimAssets =
            [
                "src/compat/StardewModdingAPI (StardewModdingAPI.dll API shim)",
                "src/compat/SMAPI.Toolkit.CoreInterfaces (SMAPI.Toolkit.CoreInterfaces.dll)",
                "upstream/SMAPI (SMAPI 4.5.2 patch/API reference sources)",
                "upstream/SMAPI/build/0Harmony.dll (Harmony runtime binary)",
            ],
            HostReplacements =
            [
                new HostReplacement
                {
                    AtmosphereComponent = "exefs/subsdk9 ARM64 native bootstrap",
                    HostReplacementComponent = "StardewMAPI-nx libnx launcher + Mono AOT runtime",
                    Reason = "StardewMAPI-nx embeds the desktop game and SMAPI in its own homebrew NRO; it never injects into the official title.",
                },
                new HostReplacement
                {
                    AtmosphereComponent = "main.npdm filesystem permissions patch",
                    HostReplacementComponent = "Homebrew NRO filesystem APIs (libnx) and host log redirection",
                    Reason = "No NPDM or Atmosphere launch step is needed for a self-contained NRO.",
                },
                new HostReplacement
                {
                    AtmosphereComponent = "tools/generate_patch.py Atmosphere IPS patch",
                    HostReplacementComponent = "Offline Harmony IL patch stage (pre-AOT)",
                    Reason = "Harmony patches are baked statically before Mono AOT instead of patching NSO bytes.",
                },
                new HostReplacement
                {
                    AtmosphereComponent = "SMAPI SD-card package (tools/package_mod.py, tools/install.py)",
                    HostReplacementComponent = "StardewMAPI-nx package stage",
                    Reason = "The output is an SD-card payload containing switch/*.nro and metadata rather than Atmosphere exefs content.",
                },
            ],
            MigrationNotes =
            [
                "external/Switch-Smapi stays unmodified as a git submodule; all embedded behavior is expressed by this adapter and its generated config.",
                "Atmosphere exefs/subsdk9 injection is disabled: RequiresAtmosphereExefs, RequiresSubsdk9 and RequiresMainNpdm are all false.",
                "Copy the six managed assemblies into the output 'switch-smapi/' staging folder (or supply --switch-smapi-bin) before running the AOT/link stages.",
                "Feed patch/offline-patch-shim-plan.json to the host patch stage; do not call tools/generate_patch.py or tools/generate_npdm.py.",
                "Official Stardew Valley 1.6.15.13 on Switch is BRUTE-compiled without Mono; StardewMAPI-nx builds the user's desktop game + SMAPI under Mono AOT instead of injecting the official title.",
            ],
            RequiredManagedAssemblies = [.. SwitchSmapiArtifacts.RequiredManagedAssemblies],
            ManagedAssemblyTargetDirectory = "switch-smapi",
            EnvironmentVariables =
            [
                "STARDEWMAPI_SWITCH_SMAPI_MODE=embedded",
                "STARDEWMAPI_SWITCH_SMAPI_EMBEDDED=1",
                "STARDEWMAPI_SWITCH_SMAPI_DISABLE_ATMOSPHERE=1",
                "STARDEWMAPI_SWITCH_SMAPI_ROOT=<external/Switch-Smapi>",
                "STARDEWMAPI_SWITCH_SMAPI_COMPAT_API_DIR=<external/Switch-Smapi>/src/compat",
                "STARDEWMAPI_SWITCH_SMAPI_UPSTREAM_DIR=<external/Switch-Smapi>/upstream/SMAPI",
                "SwitchSMAPISDK=<output>/switch-smapi",
            ],
        };
}

/// <summary>Generated patch-stage input describing the offline patch/shim contribution.</summary>
public sealed record OfflinePatchShimPlan
{
    public string SchemaVersion { get; init; } = "1.0";

    public string Mode { get; init; } = "embedded";

    public string? SwitchSmapiVersion { get; init; }

    public string? UpstreamSmapiVersion { get; init; }

    public string? UpstreamCommit { get; init; }

    public IReadOnlyList<string> ApiShimAssemblies { get; init; } = [];

    public IReadOnlyList<string> OfflinePatchAssets { get; init; } = [];

    public IReadOnlyList<string> AtmosphereFeaturesDisabled { get; init; } = [];

    public IReadOnlyList<string> Notes { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(SwitchSmapiEmbeddedConfig))]
[JsonSerializable(typeof(OfflinePatchShimPlan))]
internal sealed partial class SwitchSmapiJsonContext : JsonSerializerContext;
