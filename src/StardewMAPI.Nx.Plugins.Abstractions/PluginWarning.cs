namespace StardewMAPI.Nx.Plugins.Abstractions;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>A structured plugin diagnostic.</summary>
public sealed record PluginWarning
{
    public required string Code { get; init; }

    public required string Message { get; init; }

    public DiagnosticSeverity Severity { get; init; } = DiagnosticSeverity.Warning;

    public string? Path { get; init; }

    public static PluginWarning Info(string code, string message, string? path = null) =>
        new() { Code = code, Message = message, Severity = DiagnosticSeverity.Info, Path = path };

    public static PluginWarning Warn(string code, string message, string? path = null) =>
        new() { Code = code, Message = message, Severity = DiagnosticSeverity.Warning, Path = path };

    public static PluginWarning Error(string code, string message, string? path = null) =>
        new() { Code = code, Message = message, Severity = DiagnosticSeverity.Error, Path = path };
}
