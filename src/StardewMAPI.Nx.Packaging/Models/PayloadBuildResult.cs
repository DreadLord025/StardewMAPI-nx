using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Packaging;

/// <summary>Result of <see cref="SdPayloadBuilder.BuildAsync"/>.</summary>
public sealed record PayloadBuildResult
{
    /// <summary>True when validation and (unless dry-run) writing completed without errors.</summary>
    [JsonIgnore]
    public bool Success => Errors.Count == 0;

    /// <summary>True when the build was planned without writing files.</summary>
    public bool DryRun { get; init; }

    /// <summary>Resolved output directory.</summary>
    public string OutputDir { get; init; } = "";

    /// <summary>Deterministic hash of the build plan critical fields.</summary>
    public string PlanHash { get; init; } = "";

    /// <summary>Files written, or planned files in dry-run mode, sorted by relative path.</summary>
    public IReadOnlyList<PayloadFile> Files { get; init; } = [];

    /// <summary>Sum of <see cref="PayloadFile.SizeBytes"/> for all entries in <see cref="Files"/>.</summary>
    public long TotalBytes { get; init; }

    /// <summary>Non-fatal diagnostics.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Fatal diagnostics. Non-empty means nothing was written.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>The build plan that produced this result (including failed plans).</summary>
    public BuildPlan Plan { get; init; } = new();
}

/// <summary>A file written to (or planned for) the SD payload.</summary>
public sealed record PayloadFile
{
    /// <summary>Payload-relative path using forward slashes.</summary>
    public string RelativePath { get; init; } = "";

    /// <summary>Absolute target path on the host.</summary>
    public string FullPath { get; init; } = "";

    /// <summary>File size in bytes.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Source file for copied payload files, or null for generated files.</summary>
    public string? SourcePath { get; init; }

    /// <summary>False for planned files in dry-run mode.</summary>
    public bool Written { get; init; }
}
