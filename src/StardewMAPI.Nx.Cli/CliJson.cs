using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Cli;

internal sealed record WarningDto
{
    public string Code { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public string Severity { get; init; } = "warning";

    public string? Path { get; init; }
}

internal sealed record ArtifactDto
{
    public string Name { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string Role { get; init; } = "other";

    public bool Required { get; init; }

    public bool Present { get; init; }

    public string? Location { get; init; }

    public long? SizeBytes { get; init; }

    public string? Version { get; init; }

    public string? Note { get; init; }
}

internal sealed record EmbeddedPluginModeDto
{
    public string Mode { get; init; } = "embedded";

    public bool Enabled { get; init; }

    public bool RequiresAtmosphereExefs { get; init; }

    public bool RequiresSubsdk9 { get; init; }

    public bool RequiresMainNpdm { get; init; }

    public bool RequiresAtmosphere { get; init; }

    public string Summary { get; init; } = string.Empty;

    public string[] Notes { get; init; } = [];

    public string[] ActiveCapabilities { get; init; } = [];

    public string[] DisabledAtmosphereFeatures { get; init; } = [];
}

internal sealed record PluginInfoDto
{
    public string Id { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;
}

internal sealed record PluginListDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public PluginInfoDto[] Plugins { get; init; } = [];
}

internal sealed record LogDto
{
    public string Level { get; init; } = "info";

    public string Message { get; init; } = string.Empty;

    public string Timestamp { get; init; } = string.Empty;
}

internal sealed record ProbeDto
{
    public string Id { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string Status { get; init; } = "unavailable";

    public bool IsReady { get; init; }

    public bool ArtifactsComplete { get; init; }

    public string? SwitchSmapiRoot { get; init; }

    public string? DetectedSwitchSmapiVersion { get; init; }

    public string? UpstreamSmapiVersion { get; init; }

    public string? UpstreamCommit { get; init; }

    public ArtifactDto[] RequiredArtifacts { get; init; } = [];

    public WarningDto[] Warnings { get; init; } = [];

    public WarningDto[] Errors { get; init; } = [];

    public Dictionary<string, string> Metadata { get; init; } = [];

    public EmbeddedPluginModeDto? EmbeddedPluginMode { get; init; }
}

internal sealed record PluginProbeDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public ProbeDto[] Probes { get; init; } = [];

    public LogDto[] Logs { get; init; } = [];
}

internal sealed record GameCheckDto
{
    public string Name { get; init; } = string.Empty;

    public string Kind { get; init; } = "file";

    public bool Required { get; init; }

    public bool Present { get; init; }

    public string? Path { get; init; }

    public long? SizeBytes { get; init; }

    public string? Detail { get; init; }
}

internal sealed record GameInspectionDto
{
    public string? RequestedPath { get; init; }

    public string? ResolvedPath { get; init; }

    public bool Exists { get; init; }

    public bool IsValid { get; init; }

    public string? DetectedVersion { get; init; }

    public string? VersionSource { get; init; }

    public GameCheckDto[] Checks { get; init; } = [];

    public string[] Warnings { get; init; } = [];

    public string[] Errors { get; init; } = [];
}

internal sealed record ModDependencyDto
{
    public string UniqueId { get; init; } = string.Empty;

    public string? MinimumVersion { get; init; }

    public bool IsRequired { get; init; } = true;
}

internal sealed record ModEntryDto
{
    public string Root { get; init; } = string.Empty;

    public string Directory { get; init; } = string.Empty;

    public string DirectoryName { get; init; } = string.Empty;

    public string? ManifestPath { get; init; }

    public bool HasManifest { get; init; }

    public bool ManifestValid { get; init; }

    public string? ParseError { get; init; }

    public string? Name { get; init; }

    public string? Author { get; init; }

    public string? Version { get; init; }

    public string? UniqueId { get; init; }

    public string? EntryDll { get; init; }

    public bool? EntryDllPresent { get; init; }

    public string? MinimumApiVersion { get; init; }

    public string? ContentPackFor { get; init; }

    public ModDependencyDto[] Dependencies { get; init; } = [];
}

internal sealed record ModsScanDto
{
    public string[] Roots { get; init; } = [];

    public ModEntryDto[] Mods { get; init; } = [];

    public int TotalEntries { get; init; }

    public int ManifestCount { get; init; }

    public int MissingManifestCount { get; init; }

    public int InvalidManifestCount { get; init; }

    public int ContentPackCount { get; init; }

    public int EntryDllMissingCount { get; init; }

    public string[] Warnings { get; init; } = [];

    public string[] Errors { get; init; } = [];
}

internal sealed record GameInspectDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public bool Success { get; init; }

    public GameInspectionDto Game { get; init; } = new();

    public ModsScanDto? Mods { get; init; }

    public string[] Errors { get; init; } = [];
}

internal sealed record ModsInspectDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public bool Success { get; init; }

    public ModsScanDto Mods { get; init; } = new();

    public string[] Errors { get; init; } = [];
}

internal sealed record DoctorCheckDto
{
    public string Id { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Status { get; init; } = "skipped";

    public string Details { get; init; } = string.Empty;

    public string? Hint { get; init; }
}

internal sealed record DoctorSummaryDto
{
    public int Ok { get; init; }

    public int Warn { get; init; }

    public int Fail { get; init; }

    public int Skipped { get; init; }

    public bool Success { get; init; }
}

internal sealed record DoctorDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public string Runtime { get; init; } = string.Empty;

    public string OS { get; init; } = string.Empty;

    public DoctorCheckDto[] Checks { get; init; } = [];

    public DoctorSummaryDto Summary { get; init; } = new();
}

internal sealed record VersionDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public string Description { get; init; } = CliInfo.Description;

    public string Runtime { get; init; } = string.Empty;

    public string Framework { get; init; } = "net11.0";

    public string OS { get; init; } = string.Empty;

    public string Architecture { get; init; } = string.Empty;

    public PluginInfoDto[] Plugins { get; init; } = [];
}

internal sealed record FileContributionDto
{
    public string Id { get; init; } = string.Empty;

    public string Kind { get; init; } = "copy";

    public string TargetPath { get; init; } = string.Empty;

    public string? SourcePath { get; init; }

    public string? Content { get; init; }

    public bool Required { get; init; }

    public bool Available { get; init; }

    public bool Overwrite { get; init; }

    public string? Description { get; init; }

    public Dictionary<string, string> Metadata { get; init; } = [];
}

internal sealed record ToolInvocationDto
{
    public string Id { get; init; } = string.Empty;

    public string Executable { get; init; } = string.Empty;

    public string[] Arguments { get; init; } = [];

    public string? WorkingDirectory { get; init; }

    public Dictionary<string, string> Environment { get; init; } = [];

    public bool Required { get; init; }

    public string? Description { get; init; }
}

internal sealed record MsBuildInvocationDto
{
    public string Id { get; init; } = string.Empty;

    public string ProjectPath { get; init; } = string.Empty;

    public string Target { get; init; } = "Build";

    public string Configuration { get; init; } = "Release";

    public string[] Arguments { get; init; } = [];

    public Dictionary<string, string> Properties { get; init; } = [];

    public bool Required { get; init; }

    public string? Description { get; init; }
}

internal sealed record BuildContributionDto
{
    public string Id { get; init; } = string.Empty;

    public string PluginId { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string Stage { get; init; } = "prepare";

    public FileContributionDto[] Files { get; init; } = [];

    public ToolInvocationDto[] Tools { get; init; } = [];

    public MsBuildInvocationDto[] MsBuildInvocations { get; init; } = [];

    public Dictionary<string, string> EnvironmentVariables { get; init; } = [];

    public WarningDto[] Warnings { get; init; } = [];

    public Dictionary<string, string> Metadata { get; init; } = [];
}

internal sealed record BuildStageDto
{
    public string Name { get; init; } = string.Empty;

    public string ScriptPath { get; init; } = string.Empty;

    public bool Placeholder { get; init; } = true;

    public string[] ContributionIds { get; init; } = [];

    public string[] PlannedActions { get; init; } = [];
}

internal sealed record BuildPlanDto
{
    public string SchemaVersion { get; init; } = CliInfo.SchemaVersion;

    public string Generator { get; init; } = CliInfo.Name;

    public string GeneratorVersion { get; init; } = CliInfo.Version;

    public string Command { get; init; } = "plan";

    public bool DryRun { get; init; }

    public string OutputDir { get; init; } = string.Empty;

    public string Renderer { get; init; } = "vulkan";

    public string? GamePath { get; init; }

    public string[] ModsRoots { get; init; } = [];

    public string? SwitchSmapiRoot { get; init; }

    public string? SwitchSmapiBinDir { get; init; }

    public bool Success { get; init; }

    public GameInspectionDto Game { get; init; } = new();

    public ModsScanDto Mods { get; init; } = new();

    public ProbeDto[] Plugins { get; init; } = [];

    public EmbeddedPluginModeDto EmbeddedPluginMode { get; init; } = new();

    public BuildContributionDto[] Contributions { get; init; } = [];

    public BuildStageDto[] Stages { get; init; } = [];

    public WarningDto[] Warnings { get; init; } = [];

    public WarningDto[] Errors { get; init; } = [];
}

internal sealed record SkippedFileDto
{
    public string TargetPath { get; init; } = string.Empty;

    public string? SourcePath { get; init; }

    public string Reason { get; init; } = string.Empty;
}

internal sealed record BuildWriteReportDto
{
    public bool DryRun { get; init; }

    public bool Success { get; init; }

    public string OutputDir { get; init; } = string.Empty;

    public string? PlanPath { get; init; }

    public string[] StageScripts { get; init; } = [];

    public string[] PlannedFiles { get; init; } = [];

    public string[] WrittenFiles { get; init; } = [];

    public string[] CopiedFiles { get; init; } = [];

    public string[] GeneratedFiles { get; init; } = [];

    public SkippedFileDto[] SkippedFiles { get; init; } = [];

    public string[] Warnings { get; init; } = [];

    public string[] Errors { get; init; } = [];
}

internal sealed record BuildResultDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public bool Success { get; init; }

    public bool DryRun { get; init; }

    public BuildWriteReportDto Writes { get; init; } = new();

    public BuildPlanDto Plan { get; init; } = new();
}

internal sealed record ErrorDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public bool Success { get; init; }

    public WarningDto[] Errors { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(PluginListDocument))]
[JsonSerializable(typeof(PluginProbeDocument))]
[JsonSerializable(typeof(GameInspectDocument))]
[JsonSerializable(typeof(ModsInspectDocument))]
[JsonSerializable(typeof(DoctorDocument))]
[JsonSerializable(typeof(VersionDocument))]
[JsonSerializable(typeof(BuildPlanDto))]
[JsonSerializable(typeof(BuildResultDocument))]
[JsonSerializable(typeof(ErrorDocument))]
internal sealed partial class CliJsonContext : JsonSerializerContext;

internal static class CliJson
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = CliJsonContext.Default,
    };

    public static string Serialize(PluginListDocument value) => SerializeCore(value);

    public static string Serialize(PluginProbeDocument value) => SerializeCore(value);

    public static string Serialize(GameInspectDocument value) => SerializeCore(value);

    public static string Serialize(ModsInspectDocument value) => SerializeCore(value);

    public static string Serialize(DoctorDocument value) => SerializeCore(value);

    public static string Serialize(VersionDocument value) => SerializeCore(value);

    public static string Serialize(BuildPlanDto value) => SerializeCore(value);

    public static string Serialize(BuildResultDocument value) => SerializeCore(value);

    public static string Serialize(ErrorDocument value) => SerializeCore(value);

    private static string SerializeCore<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, SerializerOptions).ReplaceLineEndings("\n");
        return json;
    }
}
