using StardewMAPI.Nx.Plugins.Abstractions;
using StardewMAPI.Nx.Plugins.SwitchSmapi;

namespace StardewMAPI.Nx.Cli;

internal static class DtoMapper
{
    public static PluginInfoDto ToDto(PluginDescriptor descriptor) =>
        new()
        {
            Id = descriptor.Id,
            DisplayName = descriptor.DisplayName,
            Version = descriptor.Version,
            Description = descriptor.Description,
        };

    public static PluginInfoDto ToDto(IGameBuildPlugin plugin) =>
        new()
        {
            Id = plugin.Id,
            DisplayName = plugin.DisplayName,
            Version = plugin.Version,
            Description = plugin.Description,
        };

    public static WarningDto ToDto(PluginWarning warning) =>
        new()
        {
            Code = warning.Code,
            Message = warning.Message,
            Severity = ToSeverityName(warning.Severity),
            Path = warning.Path,
        };

    public static string ToSeverityName(DiagnosticSeverity severity) =>
        severity switch
        {
            DiagnosticSeverity.Info => "info",
            DiagnosticSeverity.Error => "error",
            _ => "warning",
        };

    public static ArtifactDto ToDto(RequiredArtifact artifact) =>
        new()
        {
            Name = artifact.Name,
            Description = artifact.Description,
            Role = ToRoleName(artifact.Role),
            Required = artifact.Required,
            Present = artifact.IsPresent,
            Location = artifact.Location,
            SizeBytes = artifact.SizeBytes,
            Version = artifact.Version,
            Note = artifact.Note,
        };

    public static string ToRoleName(ArtifactRole role) =>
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

    public static EmbeddedPluginModeDto ToEmbeddedPluginModeDto(SwitchSmapiEmbeddedConfig config) =>
        new()
        {
            Mode = config.EmbeddedPluginMode.Mode,
            Enabled = config.EmbeddedPluginMode.Enabled,
            RequiresAtmosphereExefs = config.RequiresAtmosphereExefs,
            RequiresSubsdk9 = config.RequiresSubsdk9,
            RequiresMainNpdm = config.RequiresMainNpdm,
            RequiresAtmosphere = config.RequiresAtmosphere,
            Summary = config.EmbeddedPluginMode.Summary,
            Notes = [.. config.EmbeddedPluginMode.Notes],
            ActiveCapabilities = [.. config.EmbeddedPluginMode.ActiveCapabilities],
            DisabledAtmosphereFeatures = [.. config.EmbeddedPluginMode.DisabledAtmosphereFeatures],
        };

    public static EmbeddedPluginModeDto ToEmbeddedPluginModeDto(SwitchSmapiPlugin plugin) =>
        ToEmbeddedPluginModeDto(plugin.EmbeddedConfig);

    public static ProbeDto ToDto(PluginProbeResult result, IGameBuildPlugin? plugin = null) =>
        new()
        {
            Id = result.PluginId,
            DisplayName = result.DisplayName,
            Version = result.PluginVersion,
            Description = plugin?.Description ?? string.Empty,
            Status = ToProbeStatusName(result.Status),
            IsReady = result.IsReady,
            ArtifactsComplete = result.ArtifactsComplete,
            SwitchSmapiRoot = result.SwitchSmapiRoot,
            DetectedSwitchSmapiVersion = result.DetectedSwitchSmapiVersion,
            UpstreamSmapiVersion = result.UpstreamSmapiVersion,
            UpstreamCommit = result.UpstreamCommit,
            RequiredArtifacts = [.. result.RequiredArtifacts.Select(ToDto)],
            Warnings = [.. result.Warnings.Select(ToDto)],
            Errors = [.. result.Errors.Select(ToDto)],
            Metadata = ToSortedDictionary(result.Metadata),
            EmbeddedPluginMode = plugin is SwitchSmapiPlugin switchSmapiPlugin
                ? ToEmbeddedPluginModeDto(switchSmapiPlugin)
                : null,
        };

    public static string ToProbeStatusName(ProbeStatus status) =>
        status switch
        {
            ProbeStatus.Ready => "ready",
            ProbeStatus.Degraded => "degraded",
            ProbeStatus.Unavailable => "unavailable",
            _ => "unknown",
        };

    public static LogDto ToDto(LogEntry entry) =>
        new()
        {
            Level = entry.Level switch
            {
                LogLevel.Debug => "debug",
                LogLevel.Warning => "warning",
                LogLevel.Error => "error",
                _ => "info",
            },
            Message = entry.Message,
            Timestamp = entry.Timestamp.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };

    public static GameInspectionDto ToDto(GameInspection inspection) =>
        new()
        {
            RequestedPath = inspection.RequestedPath,
            ResolvedPath = inspection.ResolvedPath,
            Exists = inspection.Exists,
            IsValid = inspection.IsValid,
            DetectedVersion = inspection.DetectedVersion,
            VersionSource = inspection.VersionSource,
            Checks = [.. inspection.Checks.Select(ToDto)],
            Warnings = [.. inspection.Warnings],
            Errors = [.. inspection.Errors],
        };

    public static GameCheckDto ToDto(GameCheck check) =>
        new()
        {
            Name = check.Name,
            Kind = check.Kind,
            Required = check.Required,
            Present = check.Present,
            Path = check.Path,
            SizeBytes = check.SizeBytes,
            Detail = check.Detail,
        };

    public static ModsScanDto ToDto(ModsScanResult result) =>
        new()
        {
            Roots = [.. result.Roots],
            Mods = [.. result.Mods.Select(ToDto)],
            TotalEntries = result.TotalEntries,
            ManifestCount = result.ManifestCount,
            MissingManifestCount = result.MissingManifestCount,
            InvalidManifestCount = result.InvalidManifestCount,
            ContentPackCount = result.ContentPackCount,
            EntryDllMissingCount = result.EntryDllMissingCount,
            Warnings = [.. result.Warnings],
            Errors = [.. result.Errors],
        };

    public static ModEntryDto ToDto(ModEntry entry) =>
        new()
        {
            Root = entry.Root,
            Directory = entry.Directory,
            DirectoryName = entry.DirectoryName,
            ManifestPath = entry.ManifestPath,
            HasManifest = entry.HasManifest,
            ManifestValid = entry.ManifestValid,
            ParseError = entry.ParseError,
            Name = entry.Name,
            Author = entry.Author,
            Version = entry.Version,
            UniqueId = entry.UniqueId,
            EntryDll = entry.EntryDll,
            EntryDllPresent = entry.EntryDllPresent,
            MinimumApiVersion = entry.MinimumApiVersion,
            ContentPackFor = entry.ContentPackFor,
            Dependencies = [.. entry.Dependencies.Select(ToDto)],
        };

    public static ModDependencyDto ToDto(ModDependency dependency) =>
        new()
        {
            UniqueId = dependency.UniqueId,
            MinimumVersion = dependency.MinimumVersion,
            IsRequired = dependency.IsRequired,
        };

    public static BuildContributionDto ToDto(BuildContribution contribution) =>
        new()
        {
            Id = contribution.Id,
            PluginId = contribution.PluginId,
            Title = contribution.Title,
            Description = contribution.Description,
            Stage = ToStageName(contribution.Stage),
            Files = [.. contribution.Files.Select(ToDto)],
            Tools = [.. contribution.Tools.Select(ToDto)],
            MsBuildInvocations = [.. contribution.MsBuildInvocations.Select(ToDto)],
            EnvironmentVariables = ToSortedDictionary(contribution.EnvironmentVariables),
            Warnings = [.. contribution.Warnings.Select(ToDto)],
            Metadata = ToSortedDictionary(contribution.Metadata),
        };

    public static FileContributionDto ToDto(FileContribution file) =>
        new()
        {
            Id = file.Id,
            Kind = file.Kind switch
            {
                FileContributionKind.Generate => "generate",
                _ => "copy",
            },
            TargetPath = file.TargetPath,
            SourcePath = file.SourcePath,
            Content = file.Content,
            Required = file.Required,
            Available = file.Available,
            Overwrite = file.Overwrite,
            Description = file.Description,
            Metadata = ToSortedDictionary(file.Metadata),
        };

    public static ToolInvocationDto ToDto(ToolInvocation tool) =>
        new()
        {
            Id = tool.Id,
            Executable = tool.Executable,
            Arguments = [.. tool.Arguments],
            WorkingDirectory = tool.WorkingDirectory,
            Environment = ToSortedDictionary(tool.Environment),
            Required = tool.Required,
            Description = tool.Description,
        };

    public static MsBuildInvocationDto ToDto(MsBuildInvocation invocation) =>
        new()
        {
            Id = invocation.Id,
            ProjectPath = invocation.ProjectPath,
            Target = invocation.Target,
            Configuration = invocation.Configuration,
            Arguments = [.. invocation.Arguments],
            Properties = ToSortedDictionary(invocation.Properties),
            Required = invocation.Required,
            Description = invocation.Description,
        };

    public static string ToStageName(BuildStage stage) =>
        stage switch
        {
            BuildStage.Prepare => "prepare",
            BuildStage.Patch => "patch",
            BuildStage.Aot => "aot",
            BuildStage.Link => "link",
            BuildStage.Package => "package",
            _ => stage.ToString().ToLowerInvariant(),
        };

    public static Dictionary<string, string> ToSortedDictionary(IReadOnlyDictionary<string, string> source)
    {
        var result = new Dictionary<string, string>(source.Count, StringComparer.Ordinal);
        foreach (var pair in source.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            result[pair.Key] = pair.Value;
        }

        return result;
    }
}
