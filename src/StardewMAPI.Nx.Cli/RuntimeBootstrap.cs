using System.Reflection;

namespace StardewMAPI.Nx.Cli;

/// <summary>
/// Startup bootstrap for the single-file Linux/macOS release exe: extracts the embedded repo-like
/// runtime payload (when this build carries one) into the portable per-user data directory and
/// points <c>STARDEWMAPI_NX_ROOT</c> at it. Development builds and the Windows GUI bundle (which
/// embeds the payload in the GUI exe, not in the CLI) are no-ops.
/// </summary>
internal static class RuntimeBootstrap
{
    public const string ExtractRuntimeArgument = "--extract-runtime";

    private static readonly string[] HelpFlags = ["-h", "--help", "-?", "/?", "/h"];
    private static readonly string[] VersionFlags = ["--version", "-V"];

    /// <summary>Cache directory for extracted payloads: <c>&lt;per-user data dir&gt;/runtime</c>.</summary>
    public static string RuntimeCacheRoot => UserDataPaths.ResolveRuntimeCacheRoot();

    /// <summary>
    /// True for invocations that should not pay for payload extraction (help, version, no args).
    /// </summary>
    public static bool ShouldBootstrap(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0)
        {
            return false;
        }

        var first = args[0];
        if (first.Equals("help", StringComparison.OrdinalIgnoreCase) ||
            first.Equals("version", StringComparison.OrdinalIgnoreCase) ||
            HelpFlags.Contains(first, StringComparer.OrdinalIgnoreCase) ||
            VersionFlags.Contains(first, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return !args.Any(static argument => HelpFlags.Contains(argument, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Hidden headless verification switch: <c>--extract-runtime &lt;dir&gt;</c> extracts the
    /// embedded payload under <c>&lt;dir&gt;/&lt;hash12&gt;</c>, prints the extracted root on stdout
    /// and exits (<c>0</c> ok, <c>1</c> extraction error, <c>2</c> missing directory argument or no
    /// embedded payload).
    /// </summary>
    public static bool TryHandleExtractRuntime(string[] args, Assembly assembly, TextWriter stdout, TextWriter stderr, out int exitCode)
    {
        exitCode = 0;
        var index = Array.FindIndex(args, static arg => string.Equals(arg, ExtractRuntimeArgument, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }

        var targetRoot = index + 1 < args.Length ? args[index + 1] : string.Empty;
        if (string.IsNullOrWhiteSpace(targetRoot))
        {
            stderr.WriteLine($"error: {ExtractRuntimeArgument} requires a target directory.");
            exitCode = 2;
            return true;
        }

        if (!EmbeddedRuntime.HasPayload(assembly))
        {
            stderr.WriteLine("error: this build has no embedded runtime payload (StardewMAPI.Nx.release-payload.zip).");
            exitCode = 2;
            return true;
        }

        try
        {
            using var payload = EmbeddedRuntime.OpenPayload(assembly);
            var extracted = EmbeddedRuntime.EnsureExtracted(payload, Path.GetFullPath(targetRoot), line => stderr.WriteLine(line));
            stdout.WriteLine(extracted);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            stderr.WriteLine($"error: embedded runtime extraction failed: {ex.Message}");
            exitCode = 1;
            return true;
        }
    }

    /// <summary>
    /// Extracts the embedded payload (if any) into the per-user runtime cache and sets
    /// <c>STARDEWMAPI_NX_ROOT</c> to the extracted root. An explicit <c>STARDEWMAPI_NX_ROOT</c> in
    /// the environment always wins. Returns false (with <paramref name="error"/> set) when
    /// extraction fails.
    /// </summary>
    public static bool EnsureEmbeddedRuntime(Assembly assembly, TextWriter stderr, out string error)
    {
        error = string.Empty;
        if (!EmbeddedRuntime.HasPayload(assembly))
        {
            return true;
        }

        var overrideRoot = Environment.GetEnvironmentVariable(RepoLocator.RepoRootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            stderr.WriteLine($"runtime: {RepoLocator.RepoRootEnvironmentVariable} is set in the environment; using '{overrideRoot}' instead of the embedded runtime.");
            return true;
        }

        try
        {
            var cacheRoot = RuntimeCacheRoot;
            using var payload = EmbeddedRuntime.OpenPayload(assembly);
            var extracted = EmbeddedRuntime.EnsureExtracted(payload, cacheRoot, line => stderr.WriteLine(line));
            Environment.SetEnvironmentVariable(RepoLocator.RepoRootEnvironmentVariable, extracted);
            stderr.WriteLine($"runtime: using {extracted} as {RepoLocator.RepoRootEnvironmentVariable} (cache root: {cacheRoot}; delete it to undo)");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            error = $"embedded runtime extraction failed: {ex.Message} (cache root: {RuntimeCacheRoot}; check free disk space and write permissions, or set {RepoLocator.RepoRootEnvironmentVariable} to a runtime directory)";
            return false;
        }
    }
}
