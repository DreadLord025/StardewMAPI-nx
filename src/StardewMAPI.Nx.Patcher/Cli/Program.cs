using System.Globalization;
using StardewMAPI.Nx.Patcher;

namespace StardewMAPI.Nx.Patcher.Cli;

/// <summary>
/// Command line front-end for the offline Harmony patch scanner/applier prototype.
/// <code>
/// scan &lt;mod.dll...&gt; [--json &lt;out.json&gt;]
/// plan &lt;mod.dll...&gt; [--json &lt;out.json&gt;] [--full-json &lt;out.json&gt;] [--mods-dir &lt;dir&gt;]
/// apply --mod &lt;dll...&gt; --target-dir &lt;dir&gt; --output-dir &lt;dir&gt; [--report &lt;out.json&gt;]
///       [--mods-dir &lt;dir&gt;] [--plan-out &lt;out.json&gt;] [--full-plan-out &lt;out.json&gt;]
/// </code>
/// </summary>
public static class Program
{
    private const int ExitSuccess = 0;
    private const int ExitError = 1;
    private const int ExitUsage = 2;

    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage(Console.Error);
            return ExitUsage;
        }

        if (args[0] is "-h" or "--help" or "help")
        {
            PrintUsage(Console.Out);
            return ExitSuccess;
        }

        try
        {
            return args[0] switch
            {
                "scan" => RunScan(args[1..]),
                "plan" => RunPlan(args[1..]),
                "apply" => RunApply(args[1..]),
                _ => UsageError($"Unknown command '{args[0]}'."),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return ExitError;
        }
    }

    private static int RunScan(string[] args)
    {
        var modPaths = new List<string>();
        string? jsonPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--json" or "-o")
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith('-'))
                {
                    return UsageError($"{arg} requires an output path.");
                }

                jsonPath = args[++i];
            }
            else if (arg.StartsWith("--json=", StringComparison.Ordinal))
            {
                jsonPath = arg["--json=".Length..];
            }
            else if (arg.StartsWith('-'))
            {
                return UsageError($"Unknown option '{arg}' for scan.");
            }
            else
            {
                modPaths.Add(arg);
            }
        }

        if (modPaths.Count == 0)
        {
            return UsageError("scan requires at least one mod assembly path.");
        }

        if (jsonPath is not null && string.IsNullOrWhiteSpace(jsonPath))
        {
            return UsageError("--json requires a non-empty path.");
        }

        var scanner = new HarmonyScanner();
        var result = scanner.Scan(modPaths);

        if (jsonPath is null)
        {
            Console.WriteLine(PatcherJson.Serialize(result));
        }
        else
        {
            PatcherJson.WriteFile(jsonPath, result);
            Console.WriteLine($"Scanned {result.Assemblies.Count} assembly(ies): {result.PatchCount} attribute patch(es), {result.DynamicCallCount} dynamic Harmony call(s).");
            Console.WriteLine($"JSON: {Path.GetFullPath(jsonPath)}");
        }

        return ExitSuccess;
    }

    private static int RunPlan(string[] args)
    {
        var modPaths = new List<string>();
        string? jsonPath = null;
        string? fullJsonPath = null;
        string? modsDir = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--json" or "-o")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                jsonPath = value;
            }
            else if (arg.StartsWith("--json=", StringComparison.Ordinal))
            {
                jsonPath = arg["--json=".Length..];
            }
            else if (arg == "--full-json")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                fullJsonPath = value;
            }
            else if (arg.StartsWith("--full-json=", StringComparison.Ordinal))
            {
                fullJsonPath = arg["--full-json=".Length..];
            }
            else if (arg == "--mods-dir")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                modsDir = value;
            }
            else if (arg.StartsWith("--mods-dir=", StringComparison.Ordinal))
            {
                modsDir = arg["--mods-dir=".Length..];
            }
            else if (arg.StartsWith('-'))
            {
                return UsageError($"Unknown option '{arg}' for plan.");
            }
            else
            {
                modPaths.Add(arg);
            }
        }

        if (modPaths.Count == 0)
        {
            return UsageError("plan requires at least one mod assembly path.");
        }

        if (jsonPath is not null && string.IsNullOrWhiteSpace(jsonPath))
        {
            return UsageError("--json requires a non-empty path.");
        }

        if (fullJsonPath is not null && string.IsNullOrWhiteSpace(fullJsonPath))
        {
            return UsageError("--full-json requires a non-empty path.");
        }

        if (modsDir is not null && string.IsNullOrWhiteSpace(modsDir))
        {
            return UsageError("--mods-dir requires a non-empty directory.");
        }

        var resolver = modsDir is null ? null : ModOwnerResolver.FromModsDirectory(modsDir);
        var scanner = new HarmonyScanner();
        var scan = scanner.Scan(modPaths);
        var plan = HarmonyPlanBuilder.FromScan(scan, resolver?.AsModIdResolver());

        if (jsonPath is null)
        {
            Console.WriteLine(HarmonyPlanJson.SerializeRegistry(plan));
        }
        else
        {
            HarmonyPlanJson.WriteRegistryFile(jsonPath, plan);
            Console.WriteLine($"Planned {plan.Entries.Count} attribute patch(es) (applied: {plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Applied)}, skipped: {plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Skipped)}, unsupported: {plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Unsupported)}), {plan.DynamicCalls.Count} dynamic Harmony call(s) (unsupported/not planned).");
            WriteOwnerSummary(resolver);
            Console.WriteLine($"Plan JSON: {Path.GetFullPath(jsonPath)}");
        }

        if (fullJsonPath is not null)
        {
            HarmonyPlanJson.WritePlanFile(fullJsonPath, plan);
            Console.WriteLine($"Full plan JSON: {Path.GetFullPath(fullJsonPath)}");
        }

        return ExitSuccess;
    }

    private static int RunApply(string[] args)
    {
        var modPaths = new List<string>();
        var targetDirectories = new List<string>();
        string? outputDirectory = null;
        string? reportPath = null;
        string? modsDir = null;
        ModOwnerResolver? modOwnerResolver = null;
        string? planOutPath = null;
        string? fullPlanOutPath = null;
        bool transpilers = false;
        string? transpilerHostPath = null;
        int? transpilerTimeoutSeconds = null;
        var transpilerProbeDirectories = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--mod")
            {
                if (ConsumeValues(args, ref i, modPaths) == 0)
                {
                    return UsageError("--mod requires at least one assembly path.");
                }
            }
            else if (arg.StartsWith("--mod=", StringComparison.Ordinal))
            {
                string value = arg["--mod=".Length..];
                if (value.Length == 0)
                {
                    return UsageError("--mod requires a non-empty path.");
                }

                modPaths.Add(value);
            }
            else if (arg == "--target-dir")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                targetDirectories.Add(value!);
            }
            else if (arg.StartsWith("--target-dir=", StringComparison.Ordinal))
            {
                string value = arg["--target-dir=".Length..];
                if (value.Length == 0)
                {
                    return UsageError("--target-dir requires a non-empty directory.");
                }

                targetDirectories.Add(value);
            }
            else if (arg == "--output-dir")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                outputDirectory = value;
            }
            else if (arg.StartsWith("--output-dir=", StringComparison.Ordinal))
            {
                outputDirectory = arg["--output-dir=".Length..];
            }
            else if (arg == "--report")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                reportPath = value;
            }
            else if (arg.StartsWith("--report=", StringComparison.Ordinal))
            {
                reportPath = arg["--report=".Length..];
            }
            else if (arg == "--mods-dir")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                modsDir = value;
            }
            else if (arg.StartsWith("--mods-dir=", StringComparison.Ordinal))
            {
                modsDir = arg["--mods-dir=".Length..];
            }
            else if (arg == "--plan-out")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                planOutPath = value;
            }
            else if (arg.StartsWith("--plan-out=", StringComparison.Ordinal))
            {
                planOutPath = arg["--plan-out=".Length..];
            }
            else if (arg == "--full-plan-out")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                fullPlanOutPath = value;
            }
            else if (arg.StartsWith("--full-plan-out=", StringComparison.Ordinal))
            {
                fullPlanOutPath = arg["--full-plan-out=".Length..];
            }
            else if (arg == "--transpilers")
            {
                transpilers = true;
            }
            else if (arg == "--no-transpilers")
            {
                transpilers = false;
            }
            else if (arg == "--transpiler-host")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                transpilerHostPath = value;
            }
            else if (arg.StartsWith("--transpiler-host=", StringComparison.Ordinal))
            {
                transpilerHostPath = arg["--transpiler-host=".Length..];
            }
            else if (arg == "--probe-dir")
            {
                if (!TryReadOptionValue(args, ref i, arg, out string? value))
                {
                    return ExitUsage;
                }

                transpilerProbeDirectories.Add(value!);
            }
            else if (arg.StartsWith("--probe-dir=", StringComparison.Ordinal))
            {
                string value = arg["--probe-dir=".Length..];
                if (value.Length == 0)
                {
                    return UsageError("--probe-dir requires a non-empty directory.");
                }

                transpilerProbeDirectories.Add(value);
            }
            else if (arg == "--transpiler-timeout")
            {                if (!TryReadOptionValue(args, ref i, arg, out string? value) ||
                    !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedTimeout) ||
                    parsedTimeout <= 0)
                {
                    return UsageError("--transpiler-timeout requires a positive number of seconds.");
                }

                transpilerTimeoutSeconds = parsedTimeout;
            }
            else if (arg.StartsWith("--transpiler-timeout=", StringComparison.Ordinal))
            {
                if (!int.TryParse(arg["--transpiler-timeout=".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int parsedTimeout) ||
                    parsedTimeout <= 0)
                {
                    return UsageError("--transpiler-timeout requires a positive number of seconds.");
                }

                transpilerTimeoutSeconds = parsedTimeout;
            }
            else
            {
                return UsageError($"Unknown option or unexpected argument '{arg}' for apply.");
            }
        }

        if (modPaths.Count == 0)
        {
            return UsageError("apply requires at least one --mod assembly.");
        }

        if (targetDirectories.Count == 0)
        {
            return UsageError("apply requires --target-dir.");
        }

        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return UsageError("apply requires --output-dir.");
        }

        if (modsDir is not null && string.IsNullOrWhiteSpace(modsDir))
        {
            return UsageError("--mods-dir requires a non-empty directory.");
        }

        if (planOutPath is not null && string.IsNullOrWhiteSpace(planOutPath))
        {
            return UsageError("--plan-out requires a non-empty path.");
        }

        if (fullPlanOutPath is not null && string.IsNullOrWhiteSpace(fullPlanOutPath))
        {
            return UsageError("--full-plan-out requires a non-empty path.");
        }

        if (transpilerHostPath is not null && string.IsNullOrWhiteSpace(transpilerHostPath))
        {
            return UsageError("--transpiler-host requires a non-empty path.");
        }

        modOwnerResolver = modsDir is null ? null : ModOwnerResolver.FromModsDirectory(modsDir);
        var applier = new PatchApplier();
        var report = applier.Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = modPaths,
            TargetDirectories = targetDirectories,
            OutputDirectory = outputDirectory,
            EnableTranspilers = transpilers,
            TranspilerHostPath = transpilerHostPath,
            TranspilerTimeoutSeconds = transpilerTimeoutSeconds ?? 30,
            TranspilerProbeDirectories = transpilerProbeDirectories,
            ModsDirectory = modsDir,
        });

        string reportTarget = reportPath ?? Path.Combine(Path.GetFullPath(outputDirectory), "patch-application-report.json");
        PatcherJson.WriteFile(reportTarget, report);

        Console.WriteLine($"Applied: {report.AppliedCount}, Skipped: {report.SkippedCount}, Unsupported: {report.UnsupportedCount}, Dynamic calls: {report.DynamicCalls.Count}");
        Console.WriteLine($"Transpilers: {(report.TranspilersEnabled ? "enabled" : "disabled")} (applied: {report.TranspilerAppliedCount}, skipped: {report.TranspilerSkippedCount}, unsupported: {report.TranspilerUnsupportedCount})");
        Console.WriteLine($"Target assemblies written: {report.TargetAssembliesWritten.Count}");
        Console.WriteLine($"Report: {Path.GetFullPath(reportTarget)}");

        if (planOutPath is not null || fullPlanOutPath is not null)
        {
            var resolver = modOwnerResolver;
            var plan = HarmonyPlanBuilder.FromReport(report, resolver?.AsModIdResolver());
            WriteOwnerSummary(resolver);
            if (planOutPath is not null)
            {
                HarmonyPlanJson.WriteRegistryFile(planOutPath, plan);
                Console.WriteLine($"Apply-derived plan: {plan.Entries.Count} entr{(plan.Entries.Count == 1 ? "y" : "ies")} (applied: {plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Applied)}, skipped: {plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Skipped)}, unsupported: {plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Unsupported)}), {plan.DynamicCalls.Count} dynamic Harmony call(s)");
                Console.WriteLine($"Plan JSON: {Path.GetFullPath(planOutPath)}");
            }

            if (fullPlanOutPath is not null)
            {
                HarmonyPlanJson.WritePlanFile(fullPlanOutPath, plan);
                Console.WriteLine($"Full plan JSON: {Path.GetFullPath(fullPlanOutPath)}");
            }
        }

        foreach (var warning in report.Warnings)
        {
            Console.Error.WriteLine($"warning: {warning}");
        }

        if (report.Errors.Count > 0)
        {
            foreach (var error in report.Errors)
            {
                Console.Error.WriteLine($"error: {error}");
            }

            return ExitError;
        }

        return ExitSuccess;
    }

    private static void WriteOwnerSummary(ModOwnerResolver? resolver)
    {
        if (resolver is null || resolver.OwnersByAssembly.Count == 0)
        {
            return;
        }

        Console.WriteLine($"Mod owners: {string.Join(", ", resolver.OwnersByAssembly.Select(pair => $"{pair.Key} -> {pair.Value}"))}");
    }

    private static int ConsumeValues(string[] args, ref int index, List<string> target)
    {
        int consumed = 0;
        while (index + 1 < args.Length && !args[index + 1].StartsWith('-'))
        {
            index++;
            target.Add(args[index]);
            consumed++;
        }

        return consumed;
    }

    private static bool TryReadOptionValue(string[] args, ref int index, string option, out string? value)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith('-'))
        {
            value = null;
            UsageError($"{option} requires a value.");
            return false;
        }

        index++;
        value = args[index];
        return true;
    }

    private static int UsageError(string message)
    {
        Console.Error.WriteLine($"error: {message}");
        PrintUsage(Console.Error);
        return ExitUsage;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("StardewMAPI.Nx.Patcher.Cli - offline Harmony scanner/patcher prototype");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("  StardewMAPI.Nx.Patcher.Cli scan <mod.dll...> [--json <out.json>]");
        writer.WriteLine("      Scan mod assemblies for Harmony attribute patches and dynamic Harmony calls.");
        writer.WriteLine();
        writer.WriteLine("  StardewMAPI.Nx.Patcher.Cli plan <mod.dll...> [--json <out.json>] [--full-json <out.json>] [--mods-dir <dir>]");
        writer.WriteLine("      Export the scan result as a HarmonyPlanRegistry-compatible patch-plan JSON array");
        writer.WriteLine("      (written to --json, or stdout when omitted). --full-json also writes the full plan");
        writer.WriteLine("      object including the unsupported dynamic Harmony call list. Scan-only plans mark");
        writer.WriteLine("      supported patches skipped; --mods-dir maps mod assemblies to manifest UniqueIDs");
        writer.WriteLine("      (Harmony owner IDs).");
        writer.WriteLine();
        writer.WriteLine("  StardewMAPI.Nx.Patcher.Cli apply --mod <dll...> --target-dir <dir> --output-dir <dir> [--report <out.json>]");
        writer.WriteLine("      [--mods-dir <dir>] [--plan-out <out.json>] [--full-plan-out <out.json>]");
        writer.WriteLine("      [--transpilers] [--transpiler-host <dll>] [--transpiler-timeout <seconds>] [--probe-dir <dir>]...");
        writer.WriteLine("      Apply supported static prefix/postfix/finalizer patches to target assemblies and write patched copies");
        writer.WriteLine("      plus a JSON report (defaults to <output-dir>/patch-application-report.json). --plan-out /");
        writer.WriteLine("      --full-plan-out write the apply-derived plan (applied/skipped/unsupported statuses, resolved");
        writer.WriteLine("      targets, owner IDs from --mods-dir) for baking. --mods-dir also maps manifest UniqueIDs");
        writer.WriteLine("      as Harmony owner IDs for [HarmonyBefore]/[HarmonyAfter] ordering (otherwise manifests next to");
        writer.WriteLine("      the mod assemblies are used, falling back to the assembly simple name). --transpilers opts in to executing");
        writer.WriteLine("      [HarmonyTranspiler] methods at build time in the out-of-process StardewMAPI.Nx.TranspilerHost");
        writer.WriteLine("      worker (real Lib.Harmony 2.3.3, requires the .NET 8 runtime; default off). --transpiler-host");
        writer.WriteLine("      overrides the worker DLL path (default: next to the Patcher or STARDEWMAPI_NX_TRANSPILER_HOST).");
        writer.WriteLine("      --probe-dir adds a directory the host probes for mod dependencies (e.g. the SMAPI build");
        writer.WriteLine();
        writer.WriteLine("Exit codes: 0 success, 1 errors/IO failure, 2 usage error.");
    }
}
