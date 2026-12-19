using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Baking;

/// <summary>Severity of a <see cref="BakingDiagnostic"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BakingSeverity>))]
public enum BakingSeverity
{
    /// <summary>Informational message.</summary>
    Info = 0,

    /// <summary>A non-fatal issue; baking continues.</summary>
    Warning = 1,

    /// <summary>A fatal issue; baking fails and no output is written.</summary>
    Error = 2,
}

/// <summary>One diagnostic message produced while resolving or baking a mod catalog.</summary>
public sealed record BakingDiagnostic
{
    /// <summary>The diagnostic severity.</summary>
    public required BakingSeverity Severity { get; init; }

    /// <summary>A stable machine-readable code (for example <c>ENTRY_TYPE_NOT_FOUND</c>).</summary>
    public required string Code { get; init; }

    /// <summary>A human-readable description of the issue.</summary>
    public required string Message { get; init; }

    /// <summary>The unique ID of the mod the issue relates to, when applicable.</summary>
    public string? ModId { get; init; }

    /// <inheritdoc />
    public override string ToString()
        => this.ModId is null
            ? $"{this.Severity} {this.Code}: {this.Message}"
            : $"{this.Severity} {this.Code} [{this.ModId}]: {this.Message}";
}
