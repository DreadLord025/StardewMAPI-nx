using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Proxies;

/// <summary>Severity of a <see cref="ProxyDiagnostic"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProxySeverity>))]
public enum ProxySeverity
{
    /// <summary>Informational message.</summary>
    Info = 0,

    /// <summary>A non-fatal issue; proxy generation continues.</summary>
    Warning = 1,

    /// <summary>A fatal issue; the affected proxy is not generated and no output files are written.</summary>
    Error = 2,
}

/// <summary>One diagnostic message produced while scanning assemblies or generating interface proxies.</summary>
public sealed record ProxyDiagnostic
{
    /// <summary>The diagnostic severity.</summary>
    public required ProxySeverity Severity { get; init; }

    /// <summary>A stable machine-readable code (for example <c>INTERFACE_NOT_RESOLVED</c>).</summary>
    public required string Code { get; init; }

    /// <summary>A human-readable description of the issue.</summary>
    public required string Message { get; init; }

    /// <summary>The simple name of the assembly the issue relates to, when applicable.</summary>
    public string? Assembly { get; init; }

    /// <summary>The display name of the interface the issue relates to, when applicable.</summary>
    public string? Interface { get; init; }

    /// <inheritdoc />
    public override string ToString()
        => this.Interface is not null
            ? $"{this.Severity} {this.Code} [{this.Interface}]: {this.Message}"
            : $"{this.Severity} {this.Code}: {this.Message}";
}
