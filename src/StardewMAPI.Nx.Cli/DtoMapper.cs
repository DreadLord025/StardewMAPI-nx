using StardewMAPI.Nx.Analyzer.Models;
using StardewMAPI.Nx.Plugins.Abstractions;
using StardewMAPI.Nx.Plugins.SwitchSmapi;
using CoreLoadedModInfo = StardewMAPI.Nx.Core.LoadedModInfo;
using CoreModKind = StardewMAPI.Nx.Core.ModKind;
using CoreModSetCounts = StardewMAPI.Nx.Core.ModSetCounts;
using CoreModSetReport = StardewMAPI.Nx.Core.ModSetReport;
using CoreSkippedMod = StardewMAPI.Nx.Core.SkippedMod;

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

    public static string ToModKindName(CoreModKind kind) =>
        kind switch
        {
            CoreModKind.SourceMod => "source-mod",
            CoreModKind.ContentPack => "content-pack",
            _ => "unknown",
        };

    public static ModSetCountsDto ToDto(CoreModSetCounts counts) =>
        new()
        {
            LoadedMods = counts.LoadedMods,
            ContentPacks = counts.ContentPacks,
            SkippedMods = counts.SkippedMods,
            Warnings = counts.Warnings,
            Errors = counts.Errors,
            TotalLoaded = counts.TotalLoaded,
            TotalDiscovered = counts.TotalDiscovered,
        };

    public static LoadedModDto ToDto(CoreLoadedModInfo mod) =>
        new()
        {
            UniqueId = mod.UniqueID,
            Name = mod.Name,
            Author = mod.Author,
            Version = mod.Version,
            Kind = ToModKindName(mod.Kind),
            Directory = mod.Directory,
            ManifestPath = mod.ManifestPath,
            EntryDll = mod.EntryDll,
            DllPath = mod.DllPath,
            Description = mod.Description,
            Dependencies = [.. mod.Dependencies],
        };

    public static SkippedModDto ToDto(CoreSkippedMod mod) =>
        new()
        {
            Directory = mod.Directory,
            UniqueId = mod.UniqueID,
            Name = mod.Name,
            Version = mod.Version,
            Kind = ToModKindName(mod.Kind),
            Reason = mod.Reason,
            Reasons = [.. mod.Reasons],
        };

    public static ModsReportDto ToDto(CoreModSetReport report, IReadOnlyList<string> roots) =>
        new()
        {
            Roots = [.. roots],
            LoadOrder = [.. report.LoadOrder.Select(ToDto)],
            LoadedMods = [.. report.LoadedMods.Select(ToDto)],
            ContentPacks = [.. report.ContentPacks.Select(ToDto)],
            SkippedMods = [.. report.SkippedMods.Select(ToDto)],
            Counts = ToDto(report.Counts),
            Warnings = [.. report.Warnings],
            Errors = [.. report.Errors],
        };

    public static string GetAnalysisDisplayName(ModAnalysisReport report)
    {
        if (!string.IsNullOrWhiteSpace(report.Manifest?.Name))
        {
            return report.Manifest.Name;
        }

        if (!string.IsNullOrWhiteSpace(report.AssemblyName))
        {
            return report.AssemblyName;
        }

        var fileName = Path.GetFileNameWithoutExtension(report.AssemblyPath);
        return string.IsNullOrWhiteSpace(fileName) ? "unknown" : fileName;
    }

    public static AnalysisModSummaryDto ToModSummaryDto(ModAnalysisReport report) =>
        new()
        {
            Name = GetAnalysisDisplayName(report),
            AssemblyName = report.AssemblyName,
            AssemblyPath = report.AssemblyPath,
            CompatibilityLevel = report.CompatibilityLevel.ToString(),
            HarmonyPatches = report.HarmonyPatches.Count,
            DynamicHarmonyCalls = report.DynamicHarmonyCalls.Count,
            UsesReflectionEmit = report.UsesReflectionEmit,
            PInvokeImports = report.PInvokeImports.Count,
            UnsupportedApis = report.UnsupportedApis.Count,
            ErrorIssues = report.Issues.Count(static issue => issue.Severity == IssueSeverity.Error),
            WarningIssues = report.Issues.Count(static issue => issue.Severity == IssueSeverity.Warning),
            InfoIssues = report.Issues.Count(static issue => issue.Severity == IssueSeverity.Info),
        };

    public static AnalysisSummaryDto ToSummaryDto(IReadOnlyList<ModAnalysisReport> reports) =>
        new()
        {
            Total = reports.Count,
            Green = reports.Count(static report => report.CompatibilityLevel == CompatibilityLevel.Green),
            Amber = reports.Count(static report => report.CompatibilityLevel == CompatibilityLevel.Amber),
            Red = reports.Count(static report => report.CompatibilityLevel == CompatibilityLevel.Red),
            Unknown = reports.Count(static report => report.CompatibilityLevel == CompatibilityLevel.Unknown),
            HarmonyPatches = reports.Sum(static report => report.HarmonyPatches.Count),
            DynamicHarmonyCalls = reports.Sum(static report => report.DynamicHarmonyCalls.Count),
            ReflectionEmit = reports.Count(static report =>
                report.UsesReflectionEmit || report.UsesDynamicMethod || report.UsesTypeBuilder || report.UsesAssemblyBuilder),
            PInvokeImports = reports.Sum(static report => report.PInvokeImports.Count),
            UnsupportedApis = reports.Sum(static report => report.UnsupportedApis.Count),
            Errors = reports.Sum(static report => report.Issues.Count(static issue => issue.Severity == IssueSeverity.Error)),
            Warnings = reports.Sum(static report => report.Issues.Count(static issue => issue.Severity == IssueSeverity.Warning)),
            Info = reports.Sum(static report => report.Issues.Count(static issue => issue.Severity == IssueSeverity.Info)),
            RedMods = [.. reports.Where(static report => report.CompatibilityLevel == CompatibilityLevel.Red).Select(GetAnalysisDisplayName)],
            AmberMods = [.. reports.Where(static report => report.CompatibilityLevel == CompatibilityLevel.Amber).Select(GetAnalysisDisplayName)],
            Mods = [.. reports.Select(ToModSummaryDto)],
        };

    public static AnalysisIssueDto ToDto(AnalysisIssue issue) =>
        new()
        {
            Severity = issue.Severity.ToString(),
            Code = issue.Code,
            Message = issue.Message,
        };

    public static AnalysisModTypeDto ToDto(ModTypeInfo type) =>
        new()
        {
            FullName = type.FullName,
            Name = type.Name,
            BaseType = type.BaseType,
            IsPublic = type.IsPublic,
            IsAbstract = type.IsAbstract,
            HasEntryMethod = type.HasEntryMethod,
            HasStaticConstructor = type.HasStaticConstructor,
            EntryMethodSignature = type.EntryMethodSignature,
        };

    public static AnalysisHarmonyPatchDto ToDto(HarmonyPatchInfo patch) =>
        new()
        {
            PatchType = patch.PatchType,
            PatchMethod = patch.PatchMethod,
            TargetType = patch.TargetType,
            TargetMethod = patch.TargetMethod,
            Kind = patch.Kind.ToString(),
            ArgumentTypes = [.. patch.ArgumentTypes],
        };

    public static AnalysisDynamicHarmonyCallDto ToDto(DynamicHarmonyCall call) =>
        new()
        {
            DeclaringType = call.DeclaringType,
            MethodName = call.MethodName,
            Signature = call.Signature,
            CallerType = call.CallerType,
            CallerMethod = call.CallerMethod,
            IlOffset = call.IlOffset,
        };

    public static AnalysisPInvokeImportDto ToDto(PInvokeImport import) =>
        new()
        {
            MethodName = import.MethodName,
            DeclaringType = import.DeclaringType,
            ModuleName = import.ModuleName,
            EntryPoint = import.EntryPoint,
        };

    public static AnalysisUnsupportedApiDto ToDto(UnsupportedApiUsage usage) =>
        new()
        {
            Api = usage.Api,
            Category = usage.Category,
            Member = usage.Member,
            UsedByType = usage.UsedByType,
            UsedByMethod = usage.UsedByMethod,
            Description = usage.Description,
            Severity = usage.Severity.ToString(),
        };

    public static AnalysisManifestDto ToDto(ModManifestInfo manifest) =>
        new()
        {
            ManifestPath = manifest.ManifestPath,
            Name = manifest.Name,
            Author = manifest.Author,
            Version = manifest.Version,
            UniqueId = manifest.UniqueId,
            EntryDll = manifest.EntryDll,
            MinimumApiVersion = manifest.MinimumApiVersion,
            Dependencies = [.. manifest.Dependencies],
        };

    public static AnalysisReportDto ToDto(ModAnalysisReport report) =>
        new()
        {
            AssemblyPath = report.AssemblyPath,
            AssemblyName = report.AssemblyName,
            TargetFrameworkAttribute = report.TargetFrameworkAttribute,
            IsSmapiMod = report.IsSmapiMod,
            ReferencesSmapi = report.ReferencesSmapi,
            ModTypes = [.. report.ModTypes.Select(ToDto)],
            HasEntryMethod = report.HasEntryMethod,
            EntryType = report.EntryType,
            EntryMethod = report.EntryMethod,
            ReferencedAssemblies = [.. report.ReferencedAssemblies],
            HarmonyPatches = [.. report.HarmonyPatches.Select(ToDto)],
            DynamicHarmonyCalls = [.. report.DynamicHarmonyCalls.Select(ToDto)],
            UsesReflectionEmit = report.UsesReflectionEmit,
            UsesDynamicMethod = report.UsesDynamicMethod,
            UsesTypeBuilder = report.UsesTypeBuilder,
            UsesAssemblyBuilder = report.UsesAssemblyBuilder,
            PInvokeImports = [.. report.PInvokeImports.Select(ToDto)],
            UnsupportedApis = [.. report.UnsupportedApis.Select(ToDto)],
            UsesContentPatcher = report.UsesContentPatcher,
            UsesSpaceCore = report.UsesSpaceCore,
            UsesPyTK = report.UsesPyTK,
            UsesAsync = report.UsesAsync,
            UsesThreads = report.UsesThreads,
            UsesFileIo = report.UsesFileIo,
            UsesSocket = report.UsesSocket,
            UsesHttp = report.UsesHttp,
            CompatibilityLevel = report.CompatibilityLevel.ToString(),
            Issues = [.. report.Issues.Select(ToDto)],
            Manifest = report.Manifest is null ? null : ToDto(report.Manifest),
            ManifestEntryDllMatches = report.ManifestEntryDllMatches,
        };
}
