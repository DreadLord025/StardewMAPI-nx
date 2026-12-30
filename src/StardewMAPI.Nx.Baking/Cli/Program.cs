using System.Text;

namespace StardewMAPI.Nx.Baking.Cli;

/// <summary>
/// Command line front-end for the baked mod catalog generator.
/// <code>
/// generate --mods &lt;dir&gt; [--mods &lt;dir&gt;...] --output &lt;dir&gt; [--smapi-dll &lt;path&gt;] [--patch-plan &lt;json&gt;] [--compile] [--json &lt;out&gt;]
/// </code>
/// </summary>
public static class Program
{
    private const int ExitSuccess = 0;
    private const int ExitError = 1;
    private const int ExitUsage = 2;

    /// <summary>Process entry point.</summary>
    /// <param name="args">The command line arguments.</param>
    /// <returns>The process exit code: 0 success, 1 baking/compilation error, 2 usage error.</returns>
    public static int Main(string[] args)
        => RunAsync(args, Console.Out, Console.Error).GetAwaiter().GetResult();

    /// <summary>Run the CLI with explicit output writers (used by tests).</summary>
    /// <param name="args">The command line arguments.</param>
    /// <param name="output">The writer for the human-readable summary.</param>
    /// <param name="error">The writer for errors, warnings and usage errors.</param>
    /// <param name="cancellationToken">A token to cancel generation and compilation.</param>
    /// <returns>The exit code: 0 success, 1 baking/compilation error, 2 usage error.</returns>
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

        if (args[0] != "generate")
            return UsageError(error, $"Unknown command '{args[0]}'.");

        var modRoots = new List<string>();
        var additionalReferences = new List<string>();
        var proxySearchDirectories = new List<string>();
        string? outputDirectory = null;
        string? smapiDll = null;
        string? patchPlan = null;
        string? namespaceName = null;
        string? catalogClass = null;
        string? projectName = null;
        string? targetFramework = null;
        string? hostModsPath = null;
        string? configuration = null;
        string? gameDirectory = null;
        string? monoGameDll = null;
        string? jsonPath = null;
        string? bootstrapClass = null;
        string? apiVersion = null;
        string? gameVersion = null;
        bool compile = false;
        bool enableApiProxies = true;
        bool enableBootstrap = true;
        bool publicizeEntryTypes = false;
        bool strict = false;

        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "-h" or "--help")
            {
                PrintUsage(output);
                return ExitSuccess;
            }

            if (arg == "--compile")
            {
                compile = true;
                continue;
            }

            if (arg == "--api-proxies")
            {
                enableApiProxies = true;
                continue;
            }

            if (arg == "--no-api-proxies")
            {
                enableApiProxies = false;
                continue;
            }

            if (arg == "--publicize-entry-types")
            {
                publicizeEntryTypes = true;
                continue;
            }

            if (arg == "--bootstrap")
            {
                enableBootstrap = true;
                continue;
            }

            if (arg == "--no-bootstrap")
            {
                enableBootstrap = false;
                continue;
            }

            if (arg == "--strict")
            {
                strict = true;
                continue;
            }

            if (!TrySplitOption(arg, out string option, out string? inlineValue))
                return UsageError(error, $"Unknown option or unexpected argument '{arg}' for generate.");

            switch (option)
            {
                case "--mods":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? modsValue))
                        return ExitUsage;
                    modRoots.Add(modsValue!);
                    break;

                case "--output":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? outputValue))
                        return ExitUsage;
                    outputDirectory = outputValue;
                    break;

                case "--smapi-dll":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? smapiValue))
                        return ExitUsage;
                    smapiDll = smapiValue;
                    break;

                case "--patch-plan":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? patchPlanValue))
                        return ExitUsage;
                    patchPlan = patchPlanValue;
                    break;

                case "--json":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? jsonValue))
                        return ExitUsage;
                    jsonPath = jsonValue;
                    break;

                case "--reference":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? referenceValue))
                        return ExitUsage;
                    additionalReferences.Add(referenceValue!);
                    break;

                case "--namespace":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? namespaceValue))
                        return ExitUsage;
                    namespaceName = namespaceValue;
                    break;

                case "--catalog-class":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? classValue))
                        return ExitUsage;
                    catalogClass = classValue;
                    break;

                case "--bootstrap-class":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? bootstrapClassValue))
                        return ExitUsage;
                    bootstrapClass = bootstrapClassValue;
                    break;

                case "--project-name":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? projectValue))
                        return ExitUsage;
                    projectName = projectValue;
                    break;

                case "--tfm":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? tfmValue))
                        return ExitUsage;
                    targetFramework = tfmValue;
                    break;

                case "--host-mods-path":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? hostValue))
                        return ExitUsage;
                    hostModsPath = hostValue;
                    break;

                case "--configuration":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? configurationValue))
                        return ExitUsage;
                    configuration = configurationValue;
                    break;

                case "--game-dir":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? gameDirValue))
                        return ExitUsage;
                    gameDirectory = gameDirValue;
                    break;

                case "--monogame-dll":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? monoGameValue))
                        return ExitUsage;
                    monoGameDll = monoGameValue;
                    break;

                case "--search-dir":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? searchDirValue))
                        return ExitUsage;
                    proxySearchDirectories.Add(searchDirValue!);
                    break;

                case "--api-version":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? apiVersionValue))
                        return ExitUsage;
                    apiVersion = apiVersionValue;
                    break;

                case "--game-version":
                    if (!TryReadValue(args, ref i, inlineValue, option, error, out string? gameVersionValue))
                        return ExitUsage;
                    gameVersion = gameVersionValue;
                    break;

                default:
                    return UsageError(error, $"Unknown option '{option}' for generate.");
            }
        }

        if (string.IsNullOrWhiteSpace(outputDirectory))
            return UsageError(error, "generate requires --output <dir>.");
        if (modRoots.Count == 0)
            return UsageError(error, "generate requires at least one --mods <dir>.");

        var options = new BakingOptions
        {
            ModRoots = modRoots,
            OutputDirectory = outputDirectory,
            SmapiAssemblyPath = smapiDll,
            PatchPlanPath = patchPlan,
            AdditionalReferences = additionalReferences,
            Namespace = namespaceName ?? "StardewMAPI.Nx.Baked",
            CatalogClassName = catalogClass ?? "GeneratedBakedModCatalog",
            BootstrapClassName = bootstrapClass ?? "BakedModBootstrap",
            ProjectName = projectName ?? "BakedMods",
            TargetFramework = targetFramework ?? "net8.0",
            HostModsPath = hostModsPath ?? "/switch/StardewMAPI-nx/Mods",
            Configuration = configuration ?? "Release",
            Compile = compile,
            EnableApiProxies = enableApiProxies,
            EnableBootstrap = enableBootstrap,
            PublicizeEntryTypes = publicizeEntryTypes,
            GameDirectory = gameDirectory,
            MonoGameAssemblyPath = monoGameDll,
            ProxySearchDirectories = proxySearchDirectories,
            SkipInvalidMods = !strict,
            HostApiVersion = apiVersion ?? "4.5.2",
            HostGameVersion = gameVersion ?? "1.6.15",
        };

        BakingResult result;
        try
        {
            result = await BakedCatalogBuilder.BuildAsync(options, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("error: operation cancelled.");
            return ExitError;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            error.WriteLine($"error: {ex.Message}");
            return ExitError;
        }

        if (!string.IsNullOrWhiteSpace(jsonPath))
        {
            try
            {
                string fullJsonPath = Path.GetFullPath(jsonPath);
                string? directory = Path.GetDirectoryName(fullJsonPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                await File.WriteAllTextAsync(
                    fullJsonPath,
                    BakingJson.SerializeResult(result) + "\n",
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                error.WriteLine($"error: could not write JSON report '{jsonPath}': {ex.Message}");
                return ExitError;
            }
        }

        WriteSummary(result, output, error);
        return result.Success ? ExitSuccess : ExitError;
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

    private static void WriteSummary(BakingResult result, TextWriter output, TextWriter error)
    {
        output.WriteLine($"Baked catalog: {(result.Success ? "succeeded" : "failed")}");
        if (!string.IsNullOrEmpty(result.OutputDirectory))
            output.WriteLine($"Output: {result.OutputDirectory}");

        if (result.Manifest is { } manifest)
        {
            int assemblyMods = manifest.Mods.Count(mod => !mod.IsContentPack);
            int contentPacks = manifest.Mods.Count - assemblyMods;
            output.WriteLine($"Mods: {manifest.Mods.Count} ({assemblyMods} assembly mod{(assemblyMods == 1 ? string.Empty : "s")}, {contentPacks} content pack{(contentPacks == 1 ? string.Empty : "s")})");
            output.WriteLine("Entry types resolved:");
            if (manifest.Mods.Count == 0)
                output.WriteLine("  (none)");

            foreach (BakedCatalogModRecord mod in manifest.Mods)
            {
                if (mod.EntryType is not null)
                    output.WriteLine($"  {mod.UniqueID} -> {mod.EntryType} ({mod.AssemblyName})");
                else
                    output.WriteLine($"  {mod.UniqueID} -> (content pack for {mod.ContentPackFor})");
            }

            if (manifest.PatchPlanPath is not null)
            {
                output.WriteLine(
                    $"Patch plan: {manifest.PatchPlanEntryCount} entr{(manifest.PatchPlanEntryCount == 1 ? "y" : "ies")} -> {manifest.PatchPlanPath}");
            }

            if (manifest.ApiProxies is { } proxies)
            {
                int interfaceCount = proxies.Interfaces.Count;
                int requestCount = proxies.RequestCount;
                output.WriteLine(
                    $"API proxies: {interfaceCount} interface{(interfaceCount == 1 ? string.Empty : "s")}, {requestCount} request{(requestCount == 1 ? string.Empty : "s")} -> {proxies.SourceFile}");
                foreach (BakedCatalogApiProxyRecord proxy in proxies.Interfaces)
                {
                    output.WriteLine(
                        $"  {proxy.Interface} -> {proxy.ProxyType} ({proxy.MemberCount} member{(proxy.MemberCount == 1 ? string.Empty : "s")})");
                }
            }

            if (manifest.Bootstrap is { } bootstrap)
            {
                output.WriteLine(
                    $"Bootstrap: {bootstrap.EntryType}::{bootstrap.EntryPoint} -> {bootstrap.EntrySourceFile} (default_assembly = {bootstrap.DefaultAssembly})");
            }
        }

        output.WriteLine("Files written:");
        if (result.FilesWritten.Count == 0)
            output.WriteLine("  (none)");

        foreach (string file in result.FilesWritten)
            output.WriteLine($"  {file}");

        if (result.Compile is { } compile)
        {
            if (compile.Success && compile.AssemblyPath is not null)
                output.WriteLine($"Compile: succeeded -> {compile.AssemblyPath}");
            else
                output.WriteLine($"Compile: failed (exit code {compile.ExitCode})");

            if (!string.IsNullOrWhiteSpace(compile.Output))
            {
                output.WriteLine("Compile output:");
                foreach (string line in compile.Output.Split('\n'))
                    output.WriteLine($"  {line}");
            }
        }
        else
        {
            output.WriteLine("Compile: not requested");
        }

        foreach (BakingDiagnostic diagnostic in result.Diagnostics)
        {
            string text = $"{diagnostic.Severity.ToString().ToLowerInvariant()}: {diagnostic.Code}: {diagnostic.Message}";
            if (diagnostic.Severity == BakingSeverity.Info)
                output.WriteLine(text);
            else
                error.WriteLine(text);
        }
    }

    private static int UsageError(TextWriter error, string message)
    {
        error.WriteLine($"error: {message}");
        PrintUsage(error);
        return ExitUsage;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("stardewmapi-nx-baking - baked mod catalog generator for SMAPI no-JIT hosts");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("  stardewmapi-nx-baking generate --mods <dir> [--mods <dir>...] --output <dir> [options]");
        writer.WriteLine();
        writer.WriteLine("Options:");
        writer.WriteLine("  --mods <dir>             Mod root directory to scan (repeatable, required).");
        writer.WriteLine("  --output <dir>           Output directory for generated catalog files (required).");
        writer.WriteLine("  --smapi-dll <path>       Path of the no-JIT StardewModdingAPI.dll referenced by the emitted project.");
        writer.WriteLine("  --patch-plan <json>      Patcher v2 patch-plan.json to validate, copy and embed.");
        writer.WriteLine("  --compile                Run `dotnet build` on the emitted project.");
        writer.WriteLine("  --json <out>             Write the full baking result as JSON to <out>.");
        writer.WriteLine("  --reference <path>       Additional assembly reference for the emitted project (repeatable).");
        writer.WriteLine("  --namespace <name>       Namespace of the generated catalog (default: StardewMAPI.Nx.Baked).");
        writer.WriteLine("  --catalog-class <name>   Class name of the generated catalog (default: GeneratedBakedModCatalog).");
        writer.WriteLine("  --project-name <name>    Assembly/project name of the emitted project (default: BakedMods).");
        writer.WriteLine("  --tfm <tfm>              Target framework of the emitted project (default: net8.0).");
        writer.WriteLine("  --host-mods-path <path>  Host mods root for DirectoryPath values (default: /switch/StardewMAPI-nx/Mods).");
        writer.WriteLine("  --configuration <name>   Build configuration for --compile (default: Release).");
        writer.WriteLine("  --api-proxies            Scan mods and SMAPI for GetApi<T> calls and generate interface proxies (default).");
        writer.WriteLine("  --no-api-proxies         Disable GetApi<T> interface proxy generation.");
        writer.WriteLine("  --publicize-entry-types  Make internal mod entry types public in place before emitting the catalog (needed for mods like ContentPatcher/SpaceCore that declare an internal Mod subclass).");
        writer.WriteLine("  --bootstrap              Emit the executable bootstrap entry point (BakedModBootstrap.g.cs + embedded StardewMAPI.Nx.Host sources) and build the project as Exe (default).");
        writer.WriteLine("  --no-bootstrap           Emit the catalog-only Library project without the bootstrap entry point.");
        writer.WriteLine("  --bootstrap-class <name> Class name of the generated bootstrap entry point (default: BakedModBootstrap).");
        writer.WriteLine("  --game-dir <dir>         Stardew Valley game directory providing assembly references for generated proxies.");
        writer.WriteLine("  --monogame-dll <path>    Explicit MonoGame.Framework.dll path overriding the copy in --game-dir.");
        writer.WriteLine("  --search-dir <dir>       Additional directory searched for shared contract assemblies during proxy scanning (repeatable).");
        writer.WriteLine("  --strict                 Fail the whole bake on any invalid mod or proxy error instead of skipping the offending mod (default: skip invalid mods, bake the rest).");
        writer.WriteLine("  --api-version <ver>      SMAPI host version checked against MinimumApiVersion (default: 4.5.2).");
        writer.WriteLine("  --game-version <ver>     Game version checked against MinimumGameVersion (default: 1.6.15).");
        writer.WriteLine();
        writer.WriteLine("Exit codes: 0 success, 1 baking/compilation error, 2 usage error.");
    }
}
