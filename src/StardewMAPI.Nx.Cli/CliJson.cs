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

internal sealed record ModSetCountsDto
{
    public int LoadedMods { get; init; }

    public int ContentPacks { get; init; }

    public int SkippedMods { get; init; }

    public int Warnings { get; init; }

    public int Errors { get; init; }

    public int TotalLoaded { get; init; }

    public int TotalDiscovered { get; init; }
}

internal sealed record LoadedModDto
{
    public string UniqueId { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Author { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string Kind { get; init; } = "unknown";

    public string Directory { get; init; } = string.Empty;

    public string ManifestPath { get; init; } = string.Empty;

    public string? EntryDll { get; init; }

    public string? DllPath { get; init; }

    public string? Description { get; init; }

    public string[] Dependencies { get; init; } = [];
}

internal sealed record SkippedModDto
{
    public string Directory { get; init; } = string.Empty;

    public string? UniqueId { get; init; }

    public string? Name { get; init; }

    public string? Version { get; init; }

    public string Kind { get; init; } = "unknown";

    public string Reason { get; init; } = string.Empty;

    public string[] Reasons { get; init; } = [];
}

internal sealed record ModsReportDto
{
    public string[] Roots { get; init; } = [];

    public LoadedModDto[] LoadOrder { get; init; } = [];

    public LoadedModDto[] LoadedMods { get; init; } = [];

    public LoadedModDto[] ContentPacks { get; init; } = [];

    public SkippedModDto[] SkippedMods { get; init; } = [];

    public ModSetCountsDto Counts { get; init; } = new();

    public string[] Warnings { get; init; } = [];

    public string[] Errors { get; init; } = [];
}

internal sealed record AnalysisIssueDto
{
    public string Severity { get; init; } = "Info";

    public string Code { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;
}

internal sealed record AnalysisModTypeDto
{
    public string FullName { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string BaseType { get; init; } = string.Empty;

    public bool IsPublic { get; init; }

    public bool IsAbstract { get; init; }

    public bool HasEntryMethod { get; init; }

    public bool HasStaticConstructor { get; init; }

    public string? EntryMethodSignature { get; init; }
}

internal sealed record AnalysisHarmonyPatchDto
{
    public string PatchType { get; init; } = string.Empty;

    public string PatchMethod { get; init; } = string.Empty;

    public string? TargetType { get; init; }

    public string? TargetMethod { get; init; }

    public string Kind { get; init; } = "Unknown";

    public string[] ArgumentTypes { get; init; } = [];
}

internal sealed record AnalysisDynamicHarmonyCallDto
{
    public string DeclaringType { get; init; } = string.Empty;

    public string MethodName { get; init; } = string.Empty;

    public string? Signature { get; init; }

    public string CallerType { get; init; } = string.Empty;

    public string CallerMethod { get; init; } = string.Empty;

    public int IlOffset { get; init; }
}

internal sealed record AnalysisPInvokeImportDto
{
    public string MethodName { get; init; } = string.Empty;

    public string DeclaringType { get; init; } = string.Empty;

    public string ModuleName { get; init; } = string.Empty;

    public string? EntryPoint { get; init; }
}

internal sealed record AnalysisUnsupportedApiDto
{
    public string Api { get; init; } = string.Empty;

    public string Category { get; init; } = string.Empty;

    public string? Member { get; init; }

    public string? UsedByType { get; init; }

    public string? UsedByMethod { get; init; }

    public string? Description { get; init; }

    public string Severity { get; init; } = "Error";
}

internal sealed record AnalysisManifestDto
{
    public string ManifestPath { get; init; } = string.Empty;

    public string? Name { get; init; }

    public string? Author { get; init; }

    public string? Version { get; init; }

    public string? UniqueId { get; init; }

    public string? EntryDll { get; init; }

    public string? MinimumApiVersion { get; init; }

    public string[] Dependencies { get; init; } = [];
}

internal sealed record AnalysisReportDto
{
    public string AssemblyPath { get; init; } = string.Empty;

    public string? AssemblyName { get; init; }

    public string? TargetFrameworkAttribute { get; init; }

    public bool IsSmapiMod { get; init; }

    public bool ReferencesSmapi { get; init; }

    public AnalysisModTypeDto[] ModTypes { get; init; } = [];

    public bool HasEntryMethod { get; init; }

    public string? EntryType { get; init; }

    public string? EntryMethod { get; init; }

    public string[] ReferencedAssemblies { get; init; } = [];

    public AnalysisHarmonyPatchDto[] HarmonyPatches { get; init; } = [];

    public AnalysisDynamicHarmonyCallDto[] DynamicHarmonyCalls { get; init; } = [];

    public bool UsesReflectionEmit { get; init; }

    public bool UsesDynamicMethod { get; init; }

    public bool UsesTypeBuilder { get; init; }

    public bool UsesAssemblyBuilder { get; init; }

    public AnalysisPInvokeImportDto[] PInvokeImports { get; init; } = [];

    public AnalysisUnsupportedApiDto[] UnsupportedApis { get; init; } = [];

    public bool UsesContentPatcher { get; init; }

    public bool UsesSpaceCore { get; init; }

    public bool UsesPyTK { get; init; }

    public bool UsesAsync { get; init; }

    public bool UsesThreads { get; init; }

    public bool UsesFileIo { get; init; }

    public bool UsesSocket { get; init; }

    public bool UsesHttp { get; init; }

    public string CompatibilityLevel { get; init; } = "Unknown";

    public AnalysisIssueDto[] Issues { get; init; } = [];

    public AnalysisManifestDto? Manifest { get; init; }

    public bool? ManifestEntryDllMatches { get; init; }
}

internal sealed record AnalysisModSummaryDto
{
    public string Name { get; init; } = string.Empty;

    public string? AssemblyName { get; init; }

    public string AssemblyPath { get; init; } = string.Empty;

    public string CompatibilityLevel { get; init; } = "Unknown";

    public int HarmonyPatches { get; init; }

    public int DynamicHarmonyCalls { get; init; }

    public bool UsesReflectionEmit { get; init; }

    public int PInvokeImports { get; init; }

    public int UnsupportedApis { get; init; }

    public int ErrorIssues { get; init; }

    public int WarningIssues { get; init; }

    public int InfoIssues { get; init; }
}

internal sealed record AnalysisSummaryDto
{
    public int Total { get; init; }

    public int Green { get; init; }

    public int Amber { get; init; }

    public int Red { get; init; }

    public int Unknown { get; init; }

    public int HarmonyPatches { get; init; }

    public int DynamicHarmonyCalls { get; init; }

    public int ReflectionEmit { get; init; }

    public int PInvokeImports { get; init; }

    public int UnsupportedApis { get; init; }

    public int Errors { get; init; }

    public int Warnings { get; init; }

    public int Info { get; init; }

    public string[] RedMods { get; init; } = [];

    public string[] AmberMods { get; init; } = [];

    public AnalysisModSummaryDto[] Mods { get; init; } = [];
}

internal sealed record AnalyzeDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public string SchemaVersion { get; init; } = CliInfo.SchemaVersion;

    public bool Success { get; init; }

    public bool IncludeInformationalIssues { get; init; }

    public AnalysisSummaryDto Summary { get; init; } = new();

    public AnalysisReportDto[] Reports { get; init; } = [];

    public string[] Warnings { get; init; } = [];

    public string[] Errors { get; init; } = [];
}

internal sealed record BuildAnalysisDto
{
    public AnalysisSummaryDto Summary { get; init; } = new();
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

    public bool? Resolved { get; init; }

    public ModSetCountsDto? Counts { get; init; }

    public string[] DependencyErrors { get; init; } = [];

    public string[] DependencyWarnings { get; init; } = [];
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

internal sealed record ModsValidateDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public string SchemaVersion { get; init; } = CliInfo.SchemaVersion;

    public bool Success { get; init; }

    public bool AnalysisRan { get; init; }

    public GameInspectionDto? Game { get; init; }

    public ModsReportDto Mods { get; init; } = new();

    public AnalysisSummaryDto? Analysis { get; init; }

    public string[] Warnings { get; init; } = [];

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

    public LibraryInfoDto[] Libraries { get; init; } = [];

    public PluginInfoDto[] Plugins { get; init; } = [];
}

internal sealed record LibraryInfoDto
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;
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

    public int Order { get; init; }

    public string ScriptPath { get; init; } = string.Empty;

    public string CanonicalScript { get; init; } = string.Empty;

    public string? CanonicalScriptPath { get; init; }

    public string Command { get; init; } = string.Empty;

    public string[] Arguments { get; init; } = [];

    public bool Placeholder { get; init; }

    public string[] Notes { get; init; } = [];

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

    public string? RepoRoot { get; init; }

    public string Workdir { get; init; } = string.Empty;

    public string Version { get; init; } = CliInfo.Version;

    public string StageScripts { get; init; } = "scripts/stage_*.sh";

    public string? OverlayDir { get; init; }

    public bool AllowMissingOverlay { get; init; }

    public string? PatcherDll { get; init; }

    public string? ContentRoot { get; init; }

    public string AotMode { get; init; } = "fast";

    /// <summary>Opt-in build-time XNB LZX/LZ4 -> raw LZ4 transcode (default false).</summary>
    public bool Lz4Xnb { get; init; }

    /// <summary>Optional comma-separated Content folder list for <see cref="Lz4Xnb"/> (null = all).</summary>
    public string? Lz4XnbCategories { get; init; }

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

    public BuildAnalysisDto Analysis { get; init; } = new();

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

    public BuildManifestDto Manifest { get; init; } = new();
}

/// <summary>Result of an optional preparatory tool step (ContentReaders generation).</summary>
internal sealed record BuildContentReadersDto
{
    public string Mode { get; init; } = "skipped";

    public string? Path { get; init; }

    public string? SkipReason { get; init; }

    public string? Sha256 { get; init; }

    public long? Bytes { get; init; }

    public string[] Command { get; init; } = [];

    public string? Log { get; init; }

    public string? Error { get; init; }
}

/// <summary>Result of the optional generated typed-JSON save serializer step (SaveSerialization.dll, --json-saves).</summary>
internal sealed record BuildSaveSerializationDto
{
    public string Mode { get; init; } = "skipped";

    public string? Path { get; init; }

    public string? SkipReason { get; init; }

    public string? Sha256 { get; init; }

    public long? Bytes { get; init; }

    public string[] Command { get; init; } = [];

    public string? Log { get; init; }

    public string? Error { get; init; }

    public string? GameAssembly { get; init; }

    public string[] ModsDirs { get; init; } = [];
}

/// <summary>Execution record for one pipeline stage in <c>build-manifest.json</c>.</summary>
internal sealed record BuildStageResultDto
{
    public string Name { get; init; } = string.Empty;

    public int Order { get; init; }

    public string Status { get; init; } = "planned";

    public string? SkipReason { get; init; }

    public string Script { get; init; } = string.Empty;

    public string? ScriptPath { get; init; }

    public string[] Arguments { get; init; } = [];

    public string[] Command { get; init; } = [];

    public bool Docker { get; init; }

    public Dictionary<string, string> Environment { get; init; } = [];

    public string? Log { get; init; }

    public long DurationMs { get; init; }

    public int? ExitCode { get; init; }

    public string? StartedAt { get; init; }

    public string? FinishedAt { get; init; }

    public string? Error { get; init; }

    public string[] Tail { get; init; } = [];
}

internal sealed record BuildArtifactDto
{
    public string Name { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public long Bytes { get; init; }

    public string Sha256 { get; init; } = string.Empty;
}

/// <summary>NSP stage summary recorded in <c>build-manifest.json</c> when <c>build --nsp</c> is used.</summary>
internal sealed record BuildNspDto
{
    public bool Requested { get; init; }

    public string? Status { get; init; }

    public string? TitleId { get; init; }

    public bool? NoContent { get; init; }

    public string? ContentRoot { get; init; }

    public string? PatchContentRootMode { get; init; }

    public string? NspPath { get; init; }

    public long? Bytes { get; init; }

    public string? Sha256 { get; init; }

    public string? ManifestPath { get; init; }
}

/// <summary>JSON result of the standalone <c>nsp</c> command.</summary>
internal sealed record NspResultDocument
{
    public string Name { get; init; } = CliInfo.Name;

    public string Version { get; init; } = CliInfo.Version;

    public bool Success { get; init; }

    public bool DryRun { get; init; }

    public string? Workdir { get; init; }

    public string? OutputDir { get; init; }

    public string? PackageVersion { get; init; }

    public string? TitleId { get; init; }

    public string? Title { get; init; }

    public string? Author { get; init; }

    public bool? NoContent { get; init; }

    public string[] Command { get; init; } = [];

    public bool Docker { get; init; }

    public string? Log { get; init; }

    public int? ExitCode { get; init; }

    public string? Error { get; init; }

    public string[] Tail { get; init; } = [];

    public BuildArtifactDto[] Artifacts { get; init; } = [];

    public string[] Warnings { get; init; } = [];

    public string[] Errors { get; init; } = [];

    public string? StartedAt { get; init; }

    public string? FinishedAt { get; init; }

    public long DurationMs { get; init; }
}

/// <summary>Summary written to <c>&lt;output&gt;/build-manifest.json</c> after a <c>build</c> run.</summary>
internal sealed record BuildManifestDto
{
    public string Schema { get; init; } = "stardewmapi-nx.build/1";

    public string Generator { get; init; } = CliInfo.Name;

    public string GeneratorVersion { get; init; } = CliInfo.Version;

    public string Command { get; init; } = "build";

    public bool Success { get; init; }

    public bool DryRun { get; init; }

    public string Version { get; init; } = string.Empty;

    public string Workdir { get; init; } = string.Empty;

    public string OutputDir { get; init; } = string.Empty;

    public string? RepoRoot { get; init; }

    public string? GameDir { get; init; }

    public string[] ModsRoots { get; init; } = [];

    public bool ModsPresent { get; init; }

    public bool Bake { get; init; }

    public string? MonogameDll { get; init; }

    public string? Smapi { get; init; }

    public string? DockerImage { get; init; }

    public string? ContentRoot { get; init; }

    public string AotMode { get; init; } = "fast";

    /// <summary>True when the build transcoded XNB payloads to raw LZ4 (--lz4-xnb).</summary>
    public bool Lz4Xnb { get; init; }

    public string? Lz4XnbCategories { get; init; }

    public string[] Warnings { get; init; } = [];

    public string[] Errors { get; init; } = [];

    public BuildContentReadersDto ContentReaders { get; init; } = new();

    public BuildSaveSerializationDto SaveSerialization { get; init; } = new();

    public BuildNspDto? Nsp { get; init; }

    public BuildStageResultDto[] Stages { get; init; } = [];

    public BuildArtifactDto[] Artifacts { get; init; } = [];

    public string? StartedAt { get; init; }

    public string? FinishedAt { get; init; }

    public long DurationMs { get; init; }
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
[JsonSerializable(typeof(ModsValidateDocument))]
[JsonSerializable(typeof(AnalyzeDocument))]
[JsonSerializable(typeof(DoctorDocument))]
[JsonSerializable(typeof(VersionDocument))]
[JsonSerializable(typeof(BuildPlanDto))]
[JsonSerializable(typeof(BuildResultDocument))]
[JsonSerializable(typeof(BuildManifestDto))]
[JsonSerializable(typeof(NspResultDocument))]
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

    public static string Serialize(ModsValidateDocument value) => SerializeCore(value);

    public static string Serialize(AnalyzeDocument value) => SerializeCore(value);

    public static string Serialize(DoctorDocument value) => SerializeCore(value);

    public static string Serialize(VersionDocument value) => SerializeCore(value);

    public static string Serialize(BuildPlanDto value) => SerializeCore(value);

    public static string Serialize(BuildResultDocument value) => SerializeCore(value);

    public static string Serialize(BuildManifestDto value) => SerializeCore(value);

    public static string Serialize(NspResultDocument value) => SerializeCore(value);

    public static string Serialize(ErrorDocument value) => SerializeCore(value);

    private static string SerializeCore<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, SerializerOptions).ReplaceLineEndings("\n");
        return json;
    }
}

/// <summary>Writes JSON reports to a file when <c>--json &lt;file&gt;</c> is used.</summary>
internal static class JsonReportFile
{
    public static bool TryWrite(string path, string json, ConsoleUi ui, out string fullPath)
    {
        fullPath = path;
        try
        {
            var full = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var text = json.EndsWith('\n') ? json : json + "\n";
            File.WriteAllText(full, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            fullPath = full;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            ui.Error($"Failed to write JSON report '{path}': {ex.Message}");
            return false;
        }
    }
}
