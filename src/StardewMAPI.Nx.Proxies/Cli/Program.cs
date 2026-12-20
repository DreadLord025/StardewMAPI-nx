using System.Text;

namespace StardewMAPI.Nx.Proxies.Cli;

/// <summary>
/// Command line front-end for the GetApi proxy scanner and generator.
/// <code>
/// scan &lt;mod.dll...&gt; [--mods-dir &lt;dir&gt;]... [--search-dir &lt;dir&gt;]... [--json &lt;out&gt;]
/// generate &lt;mod.dll...&gt; [--mods-dir &lt;dir&gt;]... --output &lt;dir&gt; [--search-dir &lt;dir&gt;]... [--json &lt;out&gt;] [--namespace &lt;name&gt;] [--registry-class &lt;name&gt;]
/// </code>
/// </summary>
public static class Program
{
    private const int ExitSuccess = 0;
    private const int ExitError = 1;
    private const int ExitUsage = 2;

    /// <summary>Process entry point.</summary>
    /// <param name="args">The command line arguments.</param>
    /// <returns>The process exit code: 0 success, 1 scan/generation/IO error, 2 usage error.</returns>
    public static int Main(string[] args)
        => RunAsync(args, Console.Out, Console.Error).GetAwaiter().GetResult();

    /// <summary>Run the CLI with explicit output writers (used by tests).</summary>
    /// <param name="args">The command line arguments.</param>
    /// <param name="output">The writer for the human-readable summary.</param>
    /// <param name="error">The writer for errors, warnings and usage errors.</param>
    /// <param name="cancellationToken">A token to cancel scanning, generation and file writes.</param>
    /// <returns>The exit code: 0 success, 1 scan/generation/IO error, 2 usage error.</returns>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (args.Length == 0)
            return UsageError(error, "No command was specified.");

        if (args[0] is "-h" or "--help" or "help")
        {
            PrintUsage(output);
            return ExitSuccess;
        }

        string command = args[0];
        if (command is not ("scan" or "generate"))
            return UsageError(error, $"Unknown command '{command}'.");

        var directPaths = new List<string>();
        var modDirectories = new List<string>();
        var searchDirectories = new List<string>();
        string? outputDirectory = null;
        string? jsonPath = null;
        string? namespaceName = null;
        string? registryClass = null;

        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "-h" or "--help")
            {
                PrintUsage(output);
                return ExitSuccess;
            }

            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (arg.StartsWith("-", StringComparison.Ordinal))
                    return UsageError(error, $"Unknown option '{arg}' for {command}.");
                directPaths.Add(arg);
                continue;
            }

            if (!TrySplitOption(arg, out string option, out string? inlineValue))
                return UsageError(error, $"Unknown option or unexpected argument '{arg}' for {command}.");

            switch (option)
            {
                case "--mods-dir":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? modsValue))
                        return ExitUsage;
                    modDirectories.Add(modsValue!);
                    break;

                case "--search-dir":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? searchValue))
                        return ExitUsage;
                    searchDirectories.Add(searchValue!);
                    break;

                case "--json":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? jsonValue))
                        return ExitUsage;
                    jsonPath = jsonValue;
                    break;

                case "--output" when command == "generate":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? outputValue))
                        return ExitUsage;
                    outputDirectory = outputValue;
                    break;

                case "--namespace" when command == "generate":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? namespaceValue))
                        return ExitUsage;
                    namespaceName = namespaceValue;
                    break;

                case "--registry-class" when command == "generate":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? registryValue))
                        return ExitUsage;
                    registryClass = registryValue;
                    break;

                default:
                    return UsageError(error, $"Unknown option '{option}' for {command}.");
            }
        }

        if (command == "generate" && string.IsNullOrWhiteSpace(outputDirectory))
            return UsageError(error, "generate requires --output <dir>.");
        if (directPaths.Count == 0 && modDirectories.Count == 0)
            return UsageError(error, $"{command} requires at least one <mod.dll> path or --mods-dir <dir>.");

        var diagnostics = new List<ProxyDiagnostic>();
        var assemblyPaths = new List<string>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in directPaths)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                diagnostics.Add(new ProxyDiagnostic { Severity = ProxySeverity.Error, Code = "INPUT_PATH_INVALID", Message = $"Input assembly path '{path}' is invalid: {ex.Message}" });
                continue;
            }

            if (seenPaths.Add(fullPath))
                assemblyPaths.Add(fullPath);
        }

        if (modDirectories.Count > 0)
        {
            ModAssemblyDiscoveryResult discovery = ModAssemblyDiscovery.Discover(modDirectories, cancellationToken);
            diagnostics.AddRange(discovery.Diagnostics);
            foreach (string path in discovery.AssemblyPaths)
            {
                if (seenPaths.Add(path))
                    assemblyPaths.Add(path);
            }
        }

        try
        {
            if (command == "scan")
                return await RunScanAsync(assemblyPaths, searchDirectories, namespaceName, registryClass, jsonPath, diagnostics, output, error, cancellationToken).ConfigureAwait(false);

            return await RunGenerateAsync(assemblyPaths, searchDirectories, namespaceName, registryClass, outputDirectory!, jsonPath, diagnostics, output, error, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("error: operation cancelled.");
            return ExitError;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            error.WriteLine($"error: {ex.Message}");
            return ExitError;
        }
    }

    private static async Task<int> RunScanAsync(
        List<string> assemblyPaths,
        List<string> searchDirectories,
        string? namespaceName,
        string? registryClass,
        string? jsonPath,
        List<ProxyDiagnostic> discoveryDiagnostics,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var options = new ApiScanOptions
        {
            SearchDirectories = searchDirectories,
            Namespace = namespaceName ?? "StardewMAPI.Nx.Baked",
            RegistryClassName = registryClass ?? "GeneratedApiProxyRegistry",
        };

        ApiScanResult result = ApiProxyScanner.Scan(assemblyPaths, options, cancellationToken);
        var diagnostics = new List<ProxyDiagnostic>(discoveryDiagnostics);
        diagnostics.AddRange(result.Report.Diagnostics);

        int jsonExit = await WriteJsonAsync(jsonPath, () => ProxiesJson.SerializeScanReport(result.Report), error, cancellationToken).ConfigureAwait(false);
        if (jsonExit != ExitSuccess)
            return jsonExit;

        output.WriteLine($"Scanned {result.Report.Assemblies.Count} assembly(ies): {result.Report.Requests.Count} GetApi request(s), {result.Report.Providers.Count} API provider(s), {result.Plan.Interfaces.Count} proxied interface(s).");
        foreach (ApiScannedAssembly assembly in result.Report.Assemblies)
            output.WriteLine($"  {assembly.AssemblyName}: {assembly.RequestCount} request(s), {assembly.ProviderCount} provider(s){(assembly.ModUniqueId is not null ? $" [mod {assembly.ModUniqueId}]" : string.Empty)}");
        foreach (ApiRequestInfo request in result.Report.Requests)
        {
            string resolved = request.InterfaceResolved ? "resolved" : "UNRESOLVED";
            output.WriteLine($"  request {request.ConsumerAssembly} -> {request.InterfaceFullName} ('{request.RequestedUniqueId ?? "?"}', {resolved})");
        }

        foreach (ApiProviderInfo provider in result.Report.Providers)
        {
            string interfaces = provider.ApiInterfaces.Count == 0 ? "(no API interface detected)" : string.Join(", ", provider.ApiInterfaces);
            output.WriteLine($"  provider {provider.ProviderAssembly}: {provider.EntryType}.{provider.GetApiMethod} -> {interfaces}");
        }

        foreach (ApiProxyPlanEntry entry in result.Plan.Interfaces)
            output.WriteLine($"  proxy {entry.InterfaceFullName} -> {entry.ProxyFullName} ({entry.Members.Count} member(s))");

        WriteDiagnostics(diagnostics, output, error);
        return result.Report.Success && !discoveryDiagnostics.Any(diagnostic => diagnostic.Severity == ProxySeverity.Error) ? ExitSuccess : ExitError;
    }

    private static async Task<int> RunGenerateAsync(
        List<string> assemblyPaths,
        List<string> searchDirectories,
        string? namespaceName,
        string? registryClass,
        string outputDirectory,
        string? jsonPath,
        List<ProxyDiagnostic> discoveryDiagnostics,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var options = new ApiProxyGenerationOptions
        {
            AssemblyPaths = assemblyPaths,
            OutputDirectory = outputDirectory,
            SearchDirectories = searchDirectories,
            Namespace = namespaceName ?? "StardewMAPI.Nx.Baked",
            RegistryClassName = registryClass ?? "GeneratedApiProxyRegistry",
        };

        ApiProxyGenerationResult result = await ApiProxyBuilder.GenerateAsync(options, cancellationToken).ConfigureAwait(false);
        var diagnostics = new List<ProxyDiagnostic>(discoveryDiagnostics);
        diagnostics.AddRange(result.Diagnostics);
        bool success = result.Success && !discoveryDiagnostics.Any(diagnostic => diagnostic.Severity == ProxySeverity.Error);

        int jsonExit = await WriteJsonAsync(jsonPath, () => ProxiesJson.SerializeGenerationResult(result), error, cancellationToken).ConfigureAwait(false);
        if (jsonExit != ExitSuccess)
            return jsonExit;

        output.WriteLine($"API proxies: {(success ? "succeeded" : "failed")}");
        output.WriteLine($"Interfaces: {result.Plan.Interfaces.Count}");
        foreach (ApiProxyPlanEntry entry in result.Plan.Interfaces)
            output.WriteLine($"  {entry.InterfaceFullName} -> {entry.ProxyFullName} ({entry.Members.Count} member(s))");
        output.WriteLine("Files written:");
        if (result.FilesWritten.Count == 0)
            output.WriteLine("  (none)");
        foreach (string file in result.FilesWritten)
            output.WriteLine($"  {file}");

        WriteDiagnostics(diagnostics, output, error);
        return success ? ExitSuccess : ExitError;
    }

    private static async Task<int> WriteJsonAsync(string? jsonPath, Func<string> serialize, TextWriter error, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(jsonPath))
            return ExitSuccess;

        try
        {
            string fullJsonPath = Path.GetFullPath(jsonPath);
            string? directory = Path.GetDirectoryName(fullJsonPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            await File.WriteAllTextAsync(
                fullJsonPath,
                serialize() + "\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken).ConfigureAwait(false);
            return ExitSuccess;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error.WriteLine($"error: could not write JSON report '{jsonPath}': {ex.Message}");
            return ExitError;
        }
    }

    private static void WriteDiagnostics(IReadOnlyList<ProxyDiagnostic> diagnostics, TextWriter output, TextWriter error)
    {
        foreach (ProxyDiagnostic diagnostic in diagnostics)
        {
            string text = $"{diagnostic.Severity.ToString().ToLowerInvariant()}: {diagnostic.Code}: {diagnostic.Message}";
            if (diagnostic.Severity == ProxySeverity.Info)
                output.WriteLine(text);
            else
                error.WriteLine(text);
        }
    }

    private static bool TrySplitOption(string arg, out string option, out string? inlineValue)
    {
        option = arg;
        inlineValue = null;
        if (!arg.StartsWith("--", StringComparison.Ordinal))
            return false;

        int equalsIndex = arg.IndexOf('=');
        if (equalsIndex >= 0)
        {
            option = arg[..equalsIndex];
            inlineValue = arg[(equalsIndex + 1)..];
        }

        return true;
    }

    private static bool TryReadValue(
        string[] args,
        ref int index,
        string? inlineValue,
        string option,
        TextWriter error,
        out string? value)
    {
        if (inlineValue is not null)
        {
            if (inlineValue.Length == 0)
            {
                error.WriteLine($"error: {option} requires a non-empty value.");
                value = null;
                return false;
            }

            value = inlineValue;
            return true;
        }

        if (index + 1 >= args.Length)
        {
            error.WriteLine($"error: {option} requires a value.");
            value = null;
            return false;
        }

        string next = args[++index];
        if (next.Length == 0)
        {
            error.WriteLine($"error: {option} requires a non-empty value.");
            value = null;
            return false;
        }

        value = next;
        return true;
    }

    private static int UsageError(TextWriter error, string message)
    {
        error.WriteLine($"error: {message}");
        PrintUsage(error);
        return ExitUsage;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("stardewmapi-nx-proxies - GetApi<T> interface proxy scanner and generator for SMAPI no-JIT hosts");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("  stardewmapi-nx-proxies scan <mod.dll...> [--mods-dir <dir>]... [--search-dir <dir>]... [--json <out>]");
        writer.WriteLine("  stardewmapi-nx-proxies generate <mod.dll...> [--mods-dir <dir>]... --output <dir> [options]");
        writer.WriteLine();
        writer.WriteLine("Options:");
        writer.WriteLine("  --mods-dir <dir>         Discover mod entry DLLs via manifest.json under <dir> (repeatable).");
        writer.WriteLine("  --search-dir <dir>       Additional directory for resolving referenced assemblies (repeatable).");
        writer.WriteLine("  --output <dir>           Output directory for GeneratedApiProxies.g.cs and api-proxies.json (generate only).");
        writer.WriteLine("  --json <out>             Write the scan report / generation result JSON to <out>.");
        writer.WriteLine("  --namespace <name>       Namespace of the generated code (default: StardewMAPI.Nx.Baked).");
        writer.WriteLine("  --registry-class <name>  Name of the generated IBakedProxyProvider class (default: GeneratedApiProxyRegistry).");
        writer.WriteLine();
        writer.WriteLine("Exit codes: 0 success, 1 scan/generation/IO error, 2 usage error.");
    }
}
