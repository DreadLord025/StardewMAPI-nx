using StardewMAPI.Nx.Patcher;

namespace StardewMAPI.Nx.Patcher.Cli;

/// <summary>
/// Command line front-end for the offline Harmony patch scanner/applier prototype.
/// <code>
/// scan &lt;mod.dll...&gt; [--json &lt;out.json&gt;]
/// plan &lt;mod.dll...&gt; [--json &lt;out.json&gt;] [--full-json &lt;out.json&gt;]
/// apply --mod &lt;dll...&gt; --target-dir &lt;dir&gt; --output-dir &lt;dir&gt; [--report &lt;out.json&gt;]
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
                if (i + 1 >= args.Length)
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

        var scanner = new HarmonyScanner();
        var scan = scanner.Scan(modPaths);
        var plan = HarmonyPlanBuilder.FromScan(scan);

        if (jsonPath is null)
        {
            Console.WriteLine(HarmonyPlanJson.SerializeRegistry(plan));
        }
        else
        {
            HarmonyPlanJson.WriteRegistryFile(jsonPath, plan);
            Console.WriteLine($"Planned {plan.Entries.Count} attribute patch(es) (applied: {plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Applied)}, skipped: {plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Skipped)}, unsupported: {plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Unsupported)}), {plan.DynamicCalls.Count} dynamic Harmony call(s) (unsupported/not planned).");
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

        var applier = new PatchApplier();
        var report = applier.Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = modPaths,
            TargetDirectories = targetDirectories,
            OutputDirectory = outputDirectory,
        });

        string reportTarget = reportPath ?? Path.Combine(Path.GetFullPath(outputDirectory), "patch-application-report.json");
        PatcherJson.WriteFile(reportTarget, report);

        Console.WriteLine($"Applied: {report.AppliedCount}, Skipped: {report.SkippedCount}, Unsupported: {report.UnsupportedCount}, Dynamic calls: {report.DynamicCalls.Count}");
        Console.WriteLine($"Target assemblies written: {report.TargetAssembliesWritten.Count}");
        Console.WriteLine($"Report: {Path.GetFullPath(reportTarget)}");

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
        writer.WriteLine("  StardewMAPI.Nx.Patcher.Cli plan <mod.dll...> [--json <out.json>] [--full-json <out.json>]");
        writer.WriteLine("      Export the scan result as a HarmonyPlanRegistry-compatible patch-plan JSON array");
        writer.WriteLine("      (written to --json, or stdout when omitted). --full-json also writes the full plan");
        writer.WriteLine("      object including the unsupported dynamic Harmony call list.");
        writer.WriteLine();
        writer.WriteLine("  StardewMAPI.Nx.Patcher.Cli apply --mod <dll...> --target-dir <dir> --output-dir <dir> [--report <out.json>]");
        writer.WriteLine("      Apply supported static prefix/postfix/finalizer patches to target assemblies and write patched copies");
        writer.WriteLine("      plus a JSON report (defaults to <output-dir>/patch-application-report.json).");
        writer.WriteLine();
        writer.WriteLine("Exit codes: 0 success, 1 errors/IO failure, 2 usage error.");
    }
}
