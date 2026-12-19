namespace StardewMAPI.Nx.Plugins.Abstractions;

/// <summary>Ordered build pipeline stages.</summary>
public enum BuildStage
{
    Prepare = 0,
    Patch = 1,
    Aot = 2,
    Link = 3,
    Package = 4,
}

public enum FileContributionKind
{
    Copy = 0,
    Generate = 1,
}

/// <summary>A file to copy or generate, relative to the output directory.</summary>
public sealed record FileContribution
{
    public required string Id { get; init; }

    public required FileContributionKind Kind { get; init; }

    public required string TargetPath { get; init; }

    public string? SourcePath { get; init; }

    public string? Content { get; init; }

    public bool Required { get; init; } = true;

    public bool Available { get; init; } = true;

    public bool Overwrite { get; init; } = true;

    public string? Description { get; init; }

    public IReadOnlyDictionary<string, string> Metadata { get; init; } = PluginDefaults.EmptyMap;
}

/// <summary>A generic external tool invocation planned for a build stage.</summary>
public sealed record ToolInvocation
{
    public required string Id { get; init; }

    public required string Executable { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public string? WorkingDirectory { get; init; }

    public IReadOnlyDictionary<string, string> Environment { get; init; } = PluginDefaults.EmptyMap;

    public bool Required { get; init; } = true;

    public string? Description { get; init; }
}

/// <summary>A generic MSBuild invocation planned for a build stage.</summary>
public sealed record MsBuildInvocation
{
    public required string Id { get; init; }

    public required string ProjectPath { get; init; }

    public string Target { get; init; } = "Build";

    public string Configuration { get; init; } = "Release";

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public IReadOnlyDictionary<string, string> Properties { get; init; } = PluginDefaults.EmptyMap;

    public bool Required { get; init; } = true;

    public string? Description { get; init; }
}

/// <summary>
/// Everything a plugin contributes to a build stage: files, tool/MSBuild
/// invocations, environment variables, warnings and opaque metadata.
/// </summary>
public sealed record BuildContribution
{
    public required string Id { get; init; }

    public required string PluginId { get; init; }

    public required string Title { get; init; }

    public string Description { get; init; } = string.Empty;

    public BuildStage Stage { get; init; } = BuildStage.Prepare;

    public IReadOnlyList<FileContribution> Files { get; init; } = [];

    public IReadOnlyList<ToolInvocation> Tools { get; init; } = [];

    public IReadOnlyList<MsBuildInvocation> MsBuildInvocations { get; init; } = [];

    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } = PluginDefaults.EmptyMap;

    public IReadOnlyList<PluginWarning> Warnings { get; init; } = [];

    public IReadOnlyDictionary<string, string> Metadata { get; init; } = PluginDefaults.EmptyMap;
}
