using System.Collections.ObjectModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using StardewMAPI.Nx.Plugins.Abstractions;

namespace StardewMAPI.Nx.Plugins.SwitchSmapi;

/// <summary>
/// Adapter over external/Switch-Smapi. It detects versions and built
/// artifacts, validates them, and produces embedded-mode build contributions.
/// </summary>
public sealed class SwitchSmapiAdapter
{
    public const string ManagedTargetDirectory = "switch-smapi";
    public const string EmbeddedConfigTargetPath = "switch-smapi/switch-smapi-embedded.json";
    public const string OfflinePatchPlanTargetPath = "patch/offline-patch-shim-plan.json";
    public const string UpstreamArtifactName = "upstream SMAPI (source snapshot)";

    private static readonly IReadOnlyList<ManagedArtifactSpec> ManagedArtifactSpecs =
    [
        new(
            SwitchSmapiArtifacts.SwitchSmapiAssembly,
            "Switch-SMAPI managed engine assembly (mod discovery, manifest and dependency-order semantics).",
            ArtifactRole.ManagedAssembly),
        new(
            SwitchSmapiArtifacts.StardewModdingApiAssembly,
            "SMAPI 4.5.2 public API compatibility shim (StardewModdingAPI).",
            ArtifactRole.ManagedAssembly),
        new(
            SwitchSmapiArtifacts.CoreInterfacesAssembly,
            "Upstream SMAPI core interfaces (IManifest, ISemanticVersion, ...).",
            ArtifactRole.ManagedAssembly),
        new(
            SwitchSmapiArtifacts.HarmonyAssembly,
            "Harmony runtime binary used by offline/embedded patches.",
            ArtifactRole.RuntimeDependency),
        new(
            SwitchSmapiArtifacts.NewtonsoftJsonAssembly,
            "Json.NET runtime dependency used by Switch-SMAPI and mods.",
            ArtifactRole.RuntimeDependency),
        new(
            SwitchSmapiArtifacts.MicrosoftCSharpAssembly,
            "Microsoft.CSharp runtime dependency.",
            ArtifactRole.RuntimeDependency),
    ];

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = SwitchSmapiJsonContext.Default,
    };

    public SwitchSmapiAdapter()
        : this(SwitchSmapiEmbeddedConfig.CreateDefault())
    {
    }

    public SwitchSmapiAdapter(SwitchSmapiEmbeddedConfig embeddedConfig)
    {
        ArgumentNullException.ThrowIfNull(embeddedConfig);
        EmbeddedConfig = embeddedConfig;
    }

    public SwitchSmapiEmbeddedConfig EmbeddedConfig { get; }

    public static SwitchSmapiEmbeddedConfig CreateEmbeddedConfig() => SwitchSmapiEmbeddedConfig.CreateDefault();

    public async Task<PluginProbeResult> ProbeAsync(PluginProbeContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var analysis = await AnalyzeAsync(
            ctx.SwitchSmapiRoot,
            ctx.SwitchSmapiBinDir,
            ctx.RepositoryRoot,
            ctx.WorkingDirectory,
            ctx.Logger,
            ct).ConfigureAwait(false);
        LogAnalysis(analysis, ctx.Logger);
        return BuildProbeResult(analysis);
    }

    public async Task<IReadOnlyList<BuildContribution>> ContributeAsync(PluginBuildContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var analysis = await AnalyzeAsync(
            ctx.SwitchSmapiRoot,
            ctx.SwitchSmapiBinDir,
            ctx.RepositoryRoot,
            ctx.WorkingDirectory,
            ctx.Logger,
            ct).ConfigureAwait(false);
        LogAnalysis(analysis, ctx.Logger);

        var sdkPath = string.IsNullOrWhiteSpace(ctx.OutputDir)
            ? ManagedTargetDirectory
            : Path.Combine(ctx.OutputDir.Trim(), ManagedTargetDirectory);

        var artifactByName = new Dictionary<string, RequiredArtifact>(StringComparer.OrdinalIgnoreCase);
        foreach (var artifact in analysis.Artifacts)
        {
            if (artifact.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                artifactByName[artifact.Name] = artifact;
            }
        }

        var files = new List<FileContribution>();
        foreach (var spec in ManagedArtifactSpecs)
        {
            ct.ThrowIfCancellationRequested();

            artifactByName.TryGetValue(spec.Name, out var artifact);
            var sourcePath = artifact is { IsPresent: true, Location: not null } ? artifact.Location : null;
            var available = sourcePath is not null && File.Exists(sourcePath);

            files.Add(new FileContribution
            {
                Id = $"copy.{spec.Name}",
                Kind = FileContributionKind.Copy,
                TargetPath = $"{ManagedTargetDirectory}/{spec.Name}",
                SourcePath = available ? sourcePath : null,
                Available = available,
                Required = true,
                Description = $"Copy {spec.Name}: {spec.Description}",
                Metadata = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["assembly"] = spec.Name,
                    ["role"] = ToRoleName(spec.Role),
                }),
            });
        }

        var configJson = SerializeWithTrailingNewline(EmbeddedConfig);
        files.Add(new FileContribution
        {
            Id = "generate.embedded-config",
            Kind = FileContributionKind.Generate,
            TargetPath = EmbeddedConfigTargetPath,
            Content = configJson,
            Required = true,
            Available = true,
            Description = "Embedded plugin consumption profile and migration notes (EmbeddedPluginMode).",
        });

        var environmentVariables = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["STARDEWMAPI_SWITCH_SMAPI_MODE"] = "embedded",
            ["STARDEWMAPI_SWITCH_SMAPI_EMBEDDED"] = "1",
            ["STARDEWMAPI_SWITCH_SMAPI_DISABLE_ATMOSPHERE"] = "1",
            ["SwitchSMAPISDK"] = sdkPath,
        };
        if (analysis.Root is not null)
        {
            environmentVariables["STARDEWMAPI_SWITCH_SMAPI_ROOT"] = analysis.Root;
            environmentVariables["STARDEWMAPI_SWITCH_SMAPI_COMPAT_API_DIR"] = Path.Combine(analysis.Root, "src", "compat");
            environmentVariables["STARDEWMAPI_SWITCH_SMAPI_UPSTREAM_DIR"] = Path.Combine(analysis.Root, "upstream", "SMAPI");
        }

        var managedMetadata = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["EmbeddedPluginMode"] = "embedded",
            ["RequiresAtmosphereExefs"] = "false",
            ["RequiresSubsdk9"] = "false",
            ["RequiresMainNpdm"] = "false",
            ["ManagedTargetDirectory"] = ManagedTargetDirectory,
            ["EmbeddedConfigTargetPath"] = EmbeddedConfigTargetPath,
            ["ManagedAssembliesPresent"] = $"{analysis.ManagedPresent}/{analysis.ManagedTotal}",
        };
        if (analysis.Root is not null)
        {
            managedMetadata["SwitchSmapiRoot"] = analysis.Root;
        }

        if (analysis.Versions.SwitchSmapiVersion is not null)
        {
            managedMetadata["DetectedSwitchSmapiVersion"] = analysis.Versions.SwitchSmapiVersion;
        }

        if (analysis.Versions.UpstreamSmapiVersion is not null)
        {
            managedMetadata["UpstreamSmapiVersion"] = analysis.Versions.UpstreamSmapiVersion;
        }

        if (analysis.SwitchSmapiBinDir is not null)
        {
            managedMetadata["SwitchSmapiBinDir"] = analysis.SwitchSmapiBinDir;
        }

        var contributions = new List<BuildContribution>
        {
            new()
            {
                Id = "switch-smapi.managed-assemblies",
                PluginId = SwitchSmapiPlugin.PluginId,
                Title = "Stage embedded Switch-SMAPI compat assemblies",
                Description = "Copies the Switch-SMAPI engine, SMAPI 4.5.2 compat shim and runtime dependencies into the embedded staging directory and generates switch-smapi-embedded.json. Atmosphere exefs/subsdk9 files are never copied.",
                Stage = BuildStage.Prepare,
                Files = files,
                EnvironmentVariables = ToReadOnlyMap(environmentVariables),
                Warnings = [.. analysis.Warnings, .. analysis.Errors],
                Metadata = ToReadOnlyMap(managedMetadata),
            },
        };

        var missingCount = analysis.ManagedTotal - analysis.ManagedPresent;
        if (missingCount > 0 && analysis.Root is not null && analysis.RootExists)
        {
            var tools = new List<ToolInvocation>();
            var refsDirectory = Path.Combine(analysis.Root, "src", "managed", "refs");
            if (!Directory.Exists(refsDirectory))
            {
                tools.Add(new ToolInvocation
                {
                    Id = "fetch-reference-assemblies",
                    Executable = "python3",
                    Arguments = [Path.Combine(analysis.Root, "tools", "fetch_reference_assemblies.py")],
                    WorkingDirectory = analysis.Root,
                    Required = false,
                    Description = "Fetch SMAPI reference assemblies into src/managed/refs when StardewSwitchDump is not supplied (use 'py' on Windows if needed).",
                });
            }

            contributions.Add(new BuildContribution
            {
                Id = "switch-smapi.build-managed",
                PluginId = SwitchSmapiPlugin.PluginId,
                Title = "Build missing Switch-SMAPI managed assemblies",
                Description = $"Plans a Release build of src/managed/SwitchSMAPI.sln because {missingCount} required assembly/assemblies are missing. The scaffold CLI records this invocation but does not execute it yet.",
                Stage = BuildStage.Prepare,
                Tools = tools,
                MsBuildInvocations =
                [
                    new MsBuildInvocation
                    {
                        Id = "build.switch-smapi",
                        ProjectPath = Path.Combine(analysis.Root, "src", "managed", "SwitchSMAPI.sln"),
                        Target = "Build",
                        Configuration = "Release",
                        Required = true,
                        Description = "Produces SwitchSMAPI.dll, StardewModdingAPI.dll and SMAPI.Toolkit.CoreInterfaces.dll; requires reference assemblies or StardewSwitchDump.",
                    },
                ],
                Metadata = ToReadOnlyMap(managedMetadata),
            });
        }

        var patchPlan = new OfflinePatchShimPlan
        {
            Mode = "embedded",
            SwitchSmapiVersion = analysis.Versions.SwitchSmapiVersion,
            UpstreamSmapiVersion = analysis.Versions.UpstreamSmapiVersion,
            UpstreamCommit = analysis.Versions.UpstreamCommit,
            ApiShimAssemblies =
            [
                SwitchSmapiArtifacts.StardewModdingApiAssembly,
                SwitchSmapiArtifacts.CoreInterfacesAssembly,
            ],
            OfflinePatchAssets = [.. EmbeddedConfig.OfflinePatchAndShimAssets],
            AtmosphereFeaturesDisabled = [.. EmbeddedConfig.ExcludedAtmospherePaths],
            Notes =
            [
                "Harmony patches are applied offline to IL before Mono AOT; no runtime Harmony detours rely on JIT.",
                "Atmosphere exefs/subsdk9 injection, NPDM generation and IPS patching are disabled in embedded plugin mode.",
                "This file is consumed by the host patch stage (prepare/patch/aot/link/package) and is not executed by the scaffold CLI.",
            ],
        };
        var patchPlanJson = SerializeWithTrailingNewline(patchPlan);

        var patchMetadata = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["EmbeddedPluginMode"] = "embedded",
            ["RequiresAtmosphereExefs"] = "false",
            ["RequiresSubsdk9"] = "false",
            ["OfflinePatchPlanTargetPath"] = OfflinePatchPlanTargetPath,
        };
        if (analysis.Versions.UpstreamSmapiVersion is not null)
        {
            patchMetadata["UpstreamSmapiVersion"] = analysis.Versions.UpstreamSmapiVersion;
        }

        contributions.Add(new BuildContribution
        {
            Id = "switch-smapi.offline-patch-assets",
            PluginId = SwitchSmapiPlugin.PluginId,
            Title = "Declare offline patch and compat-shim assets",
            Description = "Lists the compat API shim assemblies and offline patch assets consumed from Switch-SMAPI, and records that Atmosphere-only patch/bootstrap tooling remains inactive.",
            Stage = BuildStage.Patch,
            Files =
            [
                new FileContribution
                {
                    Id = "generate.offline-patch-shim-plan",
                    Kind = FileContributionKind.Generate,
                    TargetPath = OfflinePatchPlanTargetPath,
                    Content = patchPlanJson,
                    Required = true,
                    Available = true,
                    Description = "Offline patch/shim inputs and disabled Atmosphere features for the patch stage.",
                },
            ],
            Metadata = ToReadOnlyMap(patchMetadata),
        });

        return contributions;
    }

    private static async Task<SwitchSmapiProbeAnalysis> AnalyzeAsync(
        string? explicitRoot,
        string? explicitBinDir,
        string? repositoryRoot,
        string? workingDirectory,
        ILogger logger,
        CancellationToken ct)
    {
        var root = SwitchSmapiPaths.ResolveRoot(explicitRoot, repositoryRoot, workingDirectory);
        var rootExists = root is not null && Directory.Exists(root);
        var warnings = new List<PluginWarning>();
        var errors = new List<PluginWarning>();

        var versions = rootExists
            ? await SwitchSmapiVersions.DetectAsync(root!, ct).ConfigureAwait(false)
            : new SwitchSmapiVersionInfo();

        if (root is null)
        {
            errors.Add(PluginWarning.Error(
                "SWITCH_SMAPI_ROOT_NOT_FOUND",
                "Switch-SMAPI root was not found. Initialize the git submodule (external/Switch-Smapi) or pass --switch-smapi-root <dir>."));
        }
        else if (!rootExists)
        {
            errors.Add(PluginWarning.Error(
                "SWITCH_SMAPI_ROOT_NOT_FOUND",
                $"Switch-SMAPI root '{root}' does not exist. Initialize the git submodule (external/Switch-Smapi) or pass --switch-smapi-root <dir>.",
                root));
        }

        if (rootExists && versions.SwitchSmapiVersion is null)
        {
            warnings.Add(PluginWarning.Warn(
                "SWITCH_SMAPI_VERSION_NOT_DETECTED",
                $"Could not detect the Switch-SMAPI version from '{Path.Combine(root!, "src", "managed", "SwitchSMAPI", "SwitchSMAPI.csproj")}' or README.md.",
                root));
        }

        string? explicitBinFull = null;
        if (!string.IsNullOrWhiteSpace(explicitBinDir))
        {
            explicitBinFull = SwitchSmapiPaths.NormalizeDirectory(explicitBinDir);
            if (!Directory.Exists(explicitBinFull))
            {
                warnings.Add(PluginWarning.Warn(
                    "SWITCH_SMAPI_BIN_DIR_NOT_FOUND",
                    $"--switch-smapi-bin directory '{explicitBinFull}' does not exist; falling back to external/Switch-Smapi build outputs.",
                    explicitBinFull));
            }
        }

        var searchDirectories = BuildSearchDirectories(root, rootExists, explicitBinFull);
        var artifacts = new List<RequiredArtifact>(ManagedArtifactSpecs.Count + 1);
        var presentManaged = 0;
        foreach (var spec in ManagedArtifactSpecs)
        {
            ct.ThrowIfCancellationRequested();

            var location = FindAssembly(searchDirectories, spec.Name);
            var isPresent = location is not null;
            if (isPresent)
            {
                presentManaged++;
            }

            artifacts.Add(new RequiredArtifact
            {
                Name = spec.Name,
                Description = spec.Description,
                Role = spec.Role,
                Required = true,
                IsPresent = isPresent,
                Location = location,
                SizeBytes = location is not null ? TryGetFileSize(location) : null,
                Note = isPresent ? null : "Not found in --switch-smapi-bin or external/Switch-Smapi build outputs.",
            });

            if (!isPresent)
            {
                warnings.Add(PluginWarning.Warn(
                    "SWITCH_SMAPI_ARTIFACT_MISSING",
                    $"Required artifact '{spec.Name}' was not found. Build Switch-SMAPI (dotnet build src/managed/SwitchSMAPI.sln -c Release) or pass --switch-smapi-bin <dir>.",
                    root));
            }
        }

        var upstreamDirectory = root is not null ? Path.Combine(root, "upstream", "SMAPI") : null;
        var upstreamExpectedReadme = root is not null ? Path.Combine(root, "upstream", "README.md") : null;
        var upstreamDirectoryExists = upstreamDirectory is not null && Directory.Exists(upstreamDirectory);
        var upstreamPresent = upstreamDirectoryExists && versions.UpstreamSmapiVersion is not null;

        if (!upstreamPresent)
        {
            if (rootExists)
            {
                errors.Add(PluginWarning.Error(
                    "SWITCH_SMAPI_UPSTREAM_MISSING",
                    "Upstream SMAPI source snapshot (upstream/README.md and upstream/SMAPI) was not found or did not declare a version.",
                    upstreamExpectedReadme));
            }
            else
            {
                warnings.Add(PluginWarning.Warn(
                    "SWITCH_SMAPI_UPSTREAM_MISSING",
                    "Upstream SMAPI source snapshot could not be checked because the Switch-SMAPI root is unavailable.",
                    upstreamExpectedReadme));
            }
        }

        artifacts.Add(new RequiredArtifact
        {
            Name = UpstreamArtifactName,
            Description = "Vendored upstream SMAPI source snapshot used as the API contract and offline patch reference.",
            Role = ArtifactRole.UpstreamSource,
            Required = true,
            IsPresent = upstreamPresent,
            Location = upstreamDirectoryExists ? upstreamDirectory : null,
            Version = versions.UpstreamSmapiVersion,
            Note = versions.UpstreamCommit is not null ? $"commit {versions.UpstreamCommit}" : null,
        });

        var status = !rootExists || errors.Count > 0
            ? ProbeStatus.Unavailable
            : warnings.Count > 0 || presentManaged < ManagedArtifactSpecs.Count
                ? ProbeStatus.Degraded
                : ProbeStatus.Ready;

        var metadata = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["EmbeddedPluginMode"] = "embedded",
            ["RequiresAtmosphereExefs"] = "false",
            ["RequiresMainNpdm"] = "false",
            ["RequiresSubsdk9"] = "false",
            ["ManagedAssembliesPresent"] = $"{presentManaged}/{ManagedArtifactSpecs.Count}",
            ["RequiredManagedAssemblies"] = string.Join(",", SwitchSmapiArtifacts.RequiredManagedAssemblies),
        };
        if (root is not null)
        {
            metadata["SwitchSmapiRoot"] = root;
        }

        if (versions.SwitchSmapiVersion is not null)
        {
            metadata["SwitchSmapiVersion"] = versions.SwitchSmapiVersion;
        }

        if (versions.SwitchSmapiVersionSource is not null)
        {
            metadata["SwitchSmapiVersionSource"] = versions.SwitchSmapiVersionSource;
        }

        if (versions.UpstreamSmapiVersion is not null)
        {
            metadata["UpstreamSmapiVersion"] = versions.UpstreamSmapiVersion;
        }

        if (versions.UpstreamVersionSource is not null)
        {
            metadata["UpstreamVersionSource"] = versions.UpstreamVersionSource;
        }

        if (versions.UpstreamCommit is not null)
        {
            metadata["UpstreamCommit"] = versions.UpstreamCommit;
        }

        if (explicitBinFull is not null)
        {
            metadata["SwitchSmapiBinDir"] = explicitBinFull;
        }

        return new SwitchSmapiProbeAnalysis
        {
            Root = root,
            RootExists = rootExists,
            Versions = versions,
            Artifacts = artifacts,
            Warnings = warnings,
            Errors = errors,
            Status = status,
            SwitchSmapiBinDir = explicitBinFull,
            ManagedPresent = presentManaged,
            ManagedTotal = ManagedArtifactSpecs.Count,
            Metadata = new ReadOnlyDictionary<string, string>(metadata),
        };
    }

    private static PluginProbeResult BuildProbeResult(SwitchSmapiProbeAnalysis analysis) =>
        new()
        {
            PluginId = SwitchSmapiPlugin.PluginId,
            DisplayName = SwitchSmapiPlugin.PluginDisplayName,
            PluginVersion = SwitchSmapiPlugin.PluginVersion,
            Status = analysis.Status,
            SwitchSmapiRoot = analysis.Root,
            DetectedSwitchSmapiVersion = analysis.Versions.SwitchSmapiVersion,
            UpstreamSmapiVersion = analysis.Versions.UpstreamSmapiVersion,
            UpstreamCommit = analysis.Versions.UpstreamCommit,
            RequiredArtifacts = analysis.Artifacts,
            Warnings = analysis.Warnings,
            Errors = analysis.Errors,
            Metadata = analysis.Metadata,
        };

    private static void LogAnalysis(SwitchSmapiProbeAnalysis analysis, ILogger logger)
    {
        logger.LogInformation($"Switch-Smapi root: {analysis.Root ?? "<not found>"} (exists: {analysis.RootExists})");
        logger.LogInformation($"Switch-Smapi version: {analysis.Versions.SwitchSmapiVersion ?? "<unknown>"}; upstream SMAPI: {analysis.Versions.UpstreamSmapiVersion ?? "<unknown>"}");
        logger.LogInformation($"Required managed assemblies present: {analysis.ManagedPresent}/{analysis.ManagedTotal}");

        foreach (var warning in analysis.Warnings)
        {
            logger.LogWarning($"[{warning.Code}] {warning.Message}");
        }

        foreach (var error in analysis.Errors)
        {
            logger.LogError($"[{error.Code}] {error.Message}");
        }
    }

    private static IReadOnlyList<string> BuildSearchDirectories(string? root, bool rootExists, string? explicitBinDir)
    {
        var directories = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(directory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
            {
                return;
            }

            if (seen.Add(fullPath))
            {
                directories.Add(fullPath);
            }
        }

        if (explicitBinDir is not null)
        {
            Add(explicitBinDir);
            Add(Path.Combine(explicitBinDir, "netstandard2.0"));
            Add(Path.Combine(explicitBinDir, "sdk"));
            Add(Path.Combine(explicitBinDir, "SMAPI"));
            Add(Path.Combine(explicitBinDir, "Release", "netstandard2.0"));
            Add(Path.Combine(explicitBinDir, "Debug", "netstandard2.0"));
        }

        if (rootExists && root is not null)
        {
            Add(Path.Combine(root, "src", "compat", "StardewModdingAPI", "bin", "Release", "netstandard2.0"));
            Add(Path.Combine(root, "src", "managed", "SwitchSMAPI", "bin", "Release", "netstandard2.0"));
            Add(Path.Combine(root, "src", "compat", "StardewModdingAPI", "bin", "Debug", "netstandard2.0"));
            Add(Path.Combine(root, "src", "managed", "SwitchSMAPI", "bin", "Debug", "netstandard2.0"));
            Add(Path.Combine(root, "sdk"));
            Add(Path.Combine(root, "SMAPI"));
            Add(Path.Combine(root, "upstream", "SMAPI", "build"));
        }

        return directories;
    }

    private static string? FindAssembly(IReadOnlyList<string> searchDirectories, string fileName)
    {
        foreach (var directory in searchDirectories)
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private static long? TryGetFileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string SerializeWithTrailingNewline<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, SerializerOptions).ReplaceLineEndings("\n").TrimEnd('\n');
        return json + "\n";
    }

    private static IReadOnlyDictionary<string, string> ToReadOnlyMap(SortedDictionary<string, string> source) =>
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(source, StringComparer.Ordinal));

    private static string ToRoleName(ArtifactRole role) =>
        role switch
        {
            ArtifactRole.ManagedAssembly => "managed-assembly",
            ArtifactRole.RuntimeDependency => "runtime-dependency",
            ArtifactRole.UpstreamSource => "upstream-source",
            ArtifactRole.NativeModule => "native-module",
            ArtifactRole.Tool => "tool",
            ArtifactRole.Configuration => "configuration",
            _ => "other",
        };

    private sealed record ManagedArtifactSpec(string Name, string Description, ArtifactRole Role);

    private sealed record SwitchSmapiProbeAnalysis
    {
        public required string? Root { get; init; }

        public required bool RootExists { get; init; }

        public required SwitchSmapiVersionInfo Versions { get; init; }

        public required IReadOnlyList<RequiredArtifact> Artifacts { get; init; }

        public required IReadOnlyList<PluginWarning> Warnings { get; init; }

        public required IReadOnlyList<PluginWarning> Errors { get; init; }

        public required ProbeStatus Status { get; init; }

        public required string? SwitchSmapiBinDir { get; init; }

        public required int ManagedPresent { get; init; }

        public required int ManagedTotal { get; init; }

        public required IReadOnlyDictionary<string, string> Metadata { get; init; }
    }
}
