using System.Collections.ObjectModel;

namespace StardewMAPI.Nx.Plugins.Abstractions;

/// <summary>Gravity of a plugin diagnostic.</summary>
public enum LogLevel
{
    Debug,
    Information,
    Warning,
    Error,
}

/// <summary>Minimal logging abstraction shared by plugins, contexts and the CLI.</summary>
public interface ILogger
{
    void Log(LogLevel level, string message);
}

public static class LoggerExtensions
{
    public static void LogDebug(this ILogger logger, string message) => logger.Log(LogLevel.Debug, message);

    public static void LogInformation(this ILogger logger, string message) => logger.Log(LogLevel.Information, message);

    public static void LogWarning(this ILogger logger, string message) => logger.Log(LogLevel.Warning, message);

    public static void LogError(this ILogger logger, string message) => logger.Log(LogLevel.Error, message);
}

/// <summary>A single captured log record.</summary>
public sealed record LogEntry(LogLevel Level, string Message, DateTimeOffset Timestamp);

/// <summary>Thread-safe in-memory log sink that can optionally forward to another sink.</summary>
public sealed class LogCollector : ILogger
{
    private readonly object _gate = new();
    private readonly List<LogEntry> _entries = [];
    private readonly ILogger? _sink;

    public LogCollector(ILogger? sink = null)
    {
        _sink = sink;
    }

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public void Log(LogLevel level, string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var entry = new LogEntry(level, message, DateTimeOffset.UtcNow);
        lock (_gate)
        {
            _entries.Add(entry);
        }

        _sink?.Log(level, message);
    }

    public IReadOnlyList<string> FormatLines()
    {
        var entries = Entries;
        var lines = new string[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            lines[index] = $"{entry.Level.ToString().ToUpperInvariant()}: {entry.Message}";
        }

        return lines;
    }
}

/// <summary>A logger that discards every message.</summary>
public sealed class NullLogger : ILogger
{
    public static NullLogger Instance { get; } = new();

    private NullLogger()
    {
    }

    public void Log(LogLevel level, string message)
    {
    }
}

/// <summary>Shared immutable defaults for plugin records.</summary>
public static class PluginDefaults
{
    public static IReadOnlyDictionary<string, string> EmptyMap { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(0, StringComparer.Ordinal));
}
