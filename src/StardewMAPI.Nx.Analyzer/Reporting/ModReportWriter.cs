using System.Globalization;
using System.Text;
using System.Text.Json;
using StardewMAPI.Nx.Analyzer.Internal;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Reporting;

/// <summary>Renders a <see cref="ModSetReport"/> as Markdown, plain text, or JSON (deterministic output, LF line endings).</summary>
public static class ModReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    /// <summary>Render a report in the requested format.</summary>
    public static string Render(ModSetReport report, ReportFormat format)
    {
        ArgumentNullException.ThrowIfNull(report);
        return format switch
        {
            ReportFormat.Markdown => RenderMarkdown(report),
            ReportFormat.Text => RenderText(report),
            ReportFormat.Json => RenderJson(report),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown report format."),
        };
    }

    /// <summary>Render a set of per-mod reports in the requested format.</summary>
    public static string Render(IReadOnlyList<ModAnalysisReport> reports, ReportFormat format) =>
        Render(ModReportBuilder.Build(reports), format);

    /// <summary>Render the report as indented JSON.</summary>
    public static string RenderJson(ModSetReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var json = JsonSerializer.Serialize(report, JsonOptions).Replace("\r\n", "\n", StringComparison.Ordinal);
        return json.EndsWith('\n') ? json : json + "\n";
    }

    /// <summary>Parse a CLI/report format name (<c>markdown</c>/<c>md</c>, <c>text</c>/<c>txt</c>, <c>json</c>).</summary>
    public static bool TryParseFormat(string? value, out ReportFormat format)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "markdown":
            case "md":
                format = ReportFormat.Markdown;
                return true;
            case "text":
            case "txt":
                format = ReportFormat.Text;
                return true;
            case "json":
                format = ReportFormat.Json;
                return true;
            default:
                format = ReportFormat.Markdown;
                return false;
        }
    }

    /// <summary>Infer a report format from a file extension; defaults to Markdown.</summary>
    public static ReportFormat InferFormat(string path)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            return ReportFormat.Json;
        }

        if (extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) || extension.Equals(".log", StringComparison.OrdinalIgnoreCase))
        {
            return ReportFormat.Text;
        }

        return ReportFormat.Markdown;
    }

    private static string RenderMarkdown(ModSetReport report)
    {
        var builder = new StringBuilder();
        builder.Append("# StardewMAPI-nx mod compatibility report\n\n");
        builder.Append("- **Schema:** `").Append(report.Schema).Append("`\n");
        builder.Append("- **Overall verdict:** **").Append(VerdictUpper(report.OverallVerdict)).Append("**\n");
        builder.Append("- **Mods scanned:** ").Append(report.Counts.Total.ToString(CultureInfo.InvariantCulture))
            .Append(" (pass ").Append(report.Counts.Pass.ToString(CultureInfo.InvariantCulture))
            .Append(", warn ").Append(report.Counts.Warn.ToString(CultureInfo.InvariantCulture))
            .Append(", fail ").Append(report.Counts.Fail.ToString(CultureInfo.InvariantCulture))
            .Append(", unknown ").Append(report.Counts.Unknown.ToString(CultureInfo.InvariantCulture))
            .Append(")\n\n");

        builder.Append("## Summary\n\n");
        if (report.Mods.Count == 0)
        {
            builder.Append("_No mods were analyzed._\n\n");
        }
        else
        {
            builder.Append("| Mod | Kind | Verdict | Bake decision | Target framework | Harmony attr/dyn | API proxies | Findings E/W/I |\n");
            builder.Append("| --- | --- | --- | --- | --- | --- | --- | --- |\n");
            foreach (var mod in report.Mods)
            {
                builder.Append("| ").Append(EscapeCell(ModReportBuilder.GetDisplayName(mod)))
                    .Append(" | ").Append(mod.Kind)
                    .Append(" | ").Append(mod.Verdict)
                    .Append(" | ").Append(mod.BakeDecision)
                    .Append(" | ").Append(EscapeCell(mod.TargetFrameworkAttribute ?? "-"))
                    .Append(" | ").Append(mod.HarmonyPatches.Count.ToString(CultureInfo.InvariantCulture))
                    .Append('/').Append(mod.DynamicHarmonyCalls.Count.ToString(CultureInfo.InvariantCulture))
                    .Append(" | ").Append(mod.ApiProxyRequests.Count.ToString(CultureInfo.InvariantCulture))
                    .Append(" | ").Append(FormatFindingCounts(mod))
                    .Append(" |\n");
            }

            builder.Append('\n');
        }

        builder.Append("## Mods scanned\n\n");
        if (report.Mods.Count == 0)
        {
            builder.Append("_No mods were analyzed._\n\n");
        }
        else
        {
            foreach (var mod in report.Mods)
            {
                AppendMarkdownMod(builder, mod);
            }
        }

        builder.Append("## Bake decisions\n\n");
        AppendMarkdownList(builder, "Bakeable", report.BakeableMods);
        AppendMarkdownList(builder, "Bakeable with warnings", report.BakeableWithWarningsMods);
        AppendMarkdownList(builder, "Blocked", report.BlockedMods);
        AppendMarkdownList(builder, "No code (content packs / asset-only)", report.NoCodeMods);
        AppendMarkdownList(builder, "Not SMAPI mods", report.NotModAssemblies);
        builder.Append('\n');

        builder.Append("## Next steps\n\n");
        if (report.NextSteps.Count == 0)
        {
            builder.Append("1. No next steps were generated.\n");
        }
        else
        {
            for (var index = 0; index < report.NextSteps.Count; index++)
            {
                builder.Append(index + 1).Append(". ").Append(report.NextSteps[index]).Append('\n');
            }
        }

        return builder.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static void AppendMarkdownMod(StringBuilder builder, ModAnalysisReport mod)
    {
        builder.Append("### ").Append(ModReportBuilder.GetDisplayName(mod)).Append(" - ").Append(VerdictUpper(mod.Verdict)).Append("\n\n");
        builder.Append("- **Assembly:** `").Append(mod.AssemblyName ?? "(unknown)").Append("` (`").Append(mod.AssemblyPath).Append("`)\n");
        builder.Append("- **Kind:** ").Append(mod.Kind).Append('\n');
        builder.Append("- **Verdict:** ").Append(mod.Verdict).Append(" (`CompatibilityLevel`: ").Append(mod.CompatibilityLevel).Append(")\n");
        builder.Append("- **Bake decision:** ").Append(mod.BakeDecision).Append('\n');
        builder.Append("- **Target framework:** ").Append(mod.TargetFrameworkAttribute is null ? "(none)" : $"`{mod.TargetFrameworkAttribute}`").Append('\n');
        builder.Append("- **Entry:** ").Append(FormatEntry(mod)).Append('\n');
        builder.Append("- **Manifest:** ").Append(FormatManifest(mod.Manifest, mod.ManifestEntryDllMatches)).Append('\n');
        builder.Append("- **Folder:** ").Append(FormatFolder(mod.Folder)).Append('\n');
        builder.Append("- **Gates:** ").Append(FormatGates(mod)).Append('\n');

        builder.Append("- **Harmony patches:** ").Append(FormatHarmonyCounts(mod)).Append('\n');
        foreach (var patch in mod.HarmonyPatches)
        {
            builder.Append("  - ").Append(patch.Kind).Append(": `").Append(patch.PatchType).Append('.').Append(patch.PatchMethod)
                .Append("` -> `").Append(patch.TargetType ?? "?").Append('.').Append(patch.TargetMethod ?? "?")
                .Append("` (").Append(patch.IsStatic ? "static" : "instance").Append(", returns `").Append(patch.ReturnType ?? "?").Append('`')
                .Append(patch.HasRoleAttribute ? ")" : ", convention-only)").Append('\n');
        }

        if (mod.DynamicHarmonyCalls.Count == 0)
        {
            if (mod.HarmonyPatches.Count == 0)
            {
                builder.Append("  _No Harmony attributes or Harmony.Patch* calls detected._\n");
            }
        }
        else
        {
            builder.Append("  - Dynamic calls:\n");
            foreach (var call in mod.DynamicHarmonyCalls)
            {
                builder.Append("    - `").Append(call.DeclaringType).Append('.').Append(call.MethodName)
                    .Append("` in `").Append(call.CallerType).Append('.').Append(call.CallerMethod)
                    .Append("` at IL_").Append(call.IlOffset.ToString("X4", CultureInfo.InvariantCulture))
                    .Append(call.Resolved ? (call.Supported ? " [resolved]" : " [resolved, partially unsupported]") : " [unresolved]");
                if (!string.IsNullOrEmpty(call.Resolution))
                {
                    builder.Append(" - ").Append(call.Resolution);
                }

                builder.Append('\n');
            }
        }

        if (mod.ApiProxyRequests.Count == 0)
        {
            builder.Append("- **API proxy requests:** none\n");
        }
        else
        {
            builder.Append("- **API proxy requests (").Append(mod.ApiProxyRequests.Count.ToString(CultureInfo.InvariantCulture)).Append("):**\n\n");
            builder.Append("  | Requested interface | Target mod | Caller | Declaring assembly | Status |\n");
            builder.Append("  | --- | --- | --- | --- | --- |\n");
            foreach (var request in mod.ApiProxyRequests)
            {
                builder.Append("  | `").Append(EscapeCell(request.Interface))
                    .Append("` | `").Append(EscapeCell(request.TargetUniqueId ?? "(dynamic)"))
                    .Append("` | `").Append(EscapeCell(request.CallerType ?? "?"))
                    .Append('.').Append(EscapeCell(request.CallerMethod ?? "?"))
                    .Append(" @ IL_").Append(request.IlOffset.ToString("X4", CultureInfo.InvariantCulture))
                    .Append("` | `").Append(EscapeCell(request.InterfaceAssembly ?? "?"))
                    .Append("` | ").Append(FormatProxyStatus(request)).Append(" |\n");
            }

            builder.Append('\n');
        }

        if (mod.Issues.Count == 0)
        {
            builder.Append("- **Findings:** none\n\n");
        }
        else
        {
            builder.Append("- **Findings (").Append(mod.Issues.Count.ToString(CultureInfo.InvariantCulture)).Append("):**\n");
            foreach (var issue in mod.Issues)
            {
                builder.Append("  - **[").Append(issue.Severity.ToString().ToLowerInvariant()).Append("] `").Append(issue.Code).Append("`**");
                if (!string.IsNullOrWhiteSpace(issue.Gate))
                {
                    builder.Append(" (gate `").Append(issue.Gate).Append("`)");
                }

                builder.Append(": ").Append(issue.Message).Append('\n');
                if (!string.IsNullOrWhiteSpace(issue.Recommendation))
                {
                    builder.Append("    - Recommendation: ").Append(issue.Recommendation).Append('\n');
                }
            }

            builder.Append('\n');
        }
    }

    private static string RenderText(ModSetReport report)
    {
        var builder = new StringBuilder();
        builder.Append("StardewMAPI-nx mod compatibility report\n");
        builder.Append("Schema: ").Append(report.Schema).Append('\n');
        builder.Append("Overall verdict: ").Append(VerdictUpper(report.OverallVerdict)).Append('\n');
        builder.Append("Mods scanned: ").Append(report.Counts.Total.ToString(CultureInfo.InvariantCulture))
            .Append(" (pass ").Append(report.Counts.Pass.ToString(CultureInfo.InvariantCulture))
            .Append(", warn ").Append(report.Counts.Warn.ToString(CultureInfo.InvariantCulture))
            .Append(", fail ").Append(report.Counts.Fail.ToString(CultureInfo.InvariantCulture))
            .Append(", unknown ").Append(report.Counts.Unknown.ToString(CultureInfo.InvariantCulture))
            .Append(")\n\n");

        builder.Append("MODS\n----\n");
        if (report.Mods.Count == 0)
        {
            builder.Append("No mods were analyzed.\n");
        }
        else
        {
            foreach (var mod in report.Mods)
            {
                builder.Append(ModReportBuilder.GetDisplayName(mod)).Append('\n');
                builder.Append("  Verdict: ").Append(mod.Verdict).Append(" | Bake: ").Append(mod.BakeDecision)
                    .Append(" | Kind: ").Append(mod.Kind).Append('\n');
                builder.Append("  Assembly: ").Append(mod.AssemblyName ?? "(unknown)").Append(" (").Append(mod.AssemblyPath).Append(")\n");
                builder.Append("  Target framework: ").Append(mod.TargetFrameworkAttribute ?? "(none)").Append('\n');
                builder.Append("  Entry: ").Append(FormatEntry(mod)).Append('\n');
                builder.Append("  Manifest: ").Append(FormatManifest(mod.Manifest, mod.ManifestEntryDllMatches)).Append('\n');
                builder.Append("  Folder: ").Append(FormatFolder(mod.Folder)).Append('\n');
                builder.Append("  Gates: ").Append(FormatGates(mod)).Append('\n');
                builder.Append("  Harmony: ").Append(FormatHarmonyCounts(mod)).Append('\n');
                foreach (var patch in mod.HarmonyPatches)
                {
                    builder.Append("    ").Append(patch.Kind).Append(": ").Append(patch.PatchType).Append('.').Append(patch.PatchMethod)
                        .Append(" -> ").Append(patch.TargetType ?? "?").Append('.').Append(patch.TargetMethod ?? "?")
                        .Append(patch.IsStatic ? " [static]" : " [instance]")
                        .Append(patch.HasRoleAttribute ? string.Empty : " [convention-only]").Append('\n');
                }

                foreach (var call in mod.DynamicHarmonyCalls)
                {
                    builder.Append("    dynamic ").Append(call.DeclaringType).Append('.').Append(call.MethodName)
                        .Append(" in ").Append(call.CallerType).Append('.').Append(call.CallerMethod)
                        .Append(" at IL_").Append(call.IlOffset.ToString("X4", CultureInfo.InvariantCulture))
                        .Append(call.Resolved ? (call.Supported ? " [resolved]" : " [resolved, partially unsupported]") : " [unresolved]");
                    if (!string.IsNullOrEmpty(call.Resolution))
                    {
                        builder.Append(" - ").Append(call.Resolution);
                    }

                    builder.Append('\n');
                }

                if (mod.ApiProxyRequests.Count == 0)
                {
                    builder.Append("  API proxy requests: none\n");
                }
                else
                {
                    builder.Append("  API proxy requests (").Append(mod.ApiProxyRequests.Count.ToString(CultureInfo.InvariantCulture)).Append("):\n");
                    foreach (var request in mod.ApiProxyRequests)
                    {
                        builder.Append("    ").Append(request.Interface).Append(" -> ").Append(request.TargetUniqueId ?? "(dynamic)")
                            .Append(" | ").Append(request.CallerType ?? "?").Append('.').Append(request.CallerMethod ?? "?")
                            .Append(" @ IL_").Append(request.IlOffset.ToString("X4", CultureInfo.InvariantCulture))
                            .Append(" | assembly ").Append(request.InterfaceAssembly ?? "?")
                            .Append(" | ").Append(FormatProxyStatus(request)).Append('\n');
                    }
                }

                if (mod.Issues.Count == 0)
                {
                    builder.Append("  Findings: none\n");
                }
                else
                {
                    builder.Append("  Findings (").Append(mod.Issues.Count.ToString(CultureInfo.InvariantCulture)).Append("):\n");
                    foreach (var issue in mod.Issues)
                    {
                        builder.Append("    [").Append(issue.Severity.ToString().ToLowerInvariant()).Append("] ").Append(issue.Code);
                        if (!string.IsNullOrWhiteSpace(issue.Gate))
                        {
                            builder.Append(" (gate ").Append(issue.Gate).Append(')');
                        }

                        builder.Append(": ").Append(issue.Message).Append('\n');
                        if (!string.IsNullOrWhiteSpace(issue.Recommendation))
                        {
                            builder.Append("      Recommendation: ").Append(issue.Recommendation).Append('\n');
                        }
                    }
                }

                builder.Append('\n');
            }
        }

        builder.Append("\nBAKE DECISIONS\n--------------\n");
        AppendTextList(builder, "Bakeable", report.BakeableMods);
        AppendTextList(builder, "Bakeable with warnings", report.BakeableWithWarningsMods);
        AppendTextList(builder, "Blocked", report.BlockedMods);
        AppendTextList(builder, "No code (content packs / asset-only)", report.NoCodeMods);
        AppendTextList(builder, "Not SMAPI mods", report.NotModAssemblies);

        builder.Append("\nNEXT STEPS\n----------\n");
        if (report.NextSteps.Count == 0)
        {
            builder.Append("1. No next steps were generated.\n");
        }
        else
        {
            for (var index = 0; index < report.NextSteps.Count; index++)
            {
                builder.Append(index + 1).Append(". ").Append(report.NextSteps[index]).Append('\n');
            }
        }

        return builder.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static void AppendMarkdownList(StringBuilder builder, string label, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            builder.Append("- **").Append(label).Append(":** none\n");
        }
        else
        {
            builder.Append("- **").Append(label).Append(":** ");
            for (var index = 0; index < items.Count; index++)
            {
                if (index > 0)
                {
                    builder.Append("; ");
                }

                builder.Append(items[index]);
            }

            builder.Append('\n');
        }
    }

    private static void AppendTextList(StringBuilder builder, string label, IReadOnlyList<string> items)
    {
        builder.Append(label).Append(": ");
        builder.Append(items.Count == 0 ? "none" : string.Join("; ", items));
        builder.Append('\n');
    }

    private static string FormatEntry(ModAnalysisReport mod)
    {
        if (mod.EntryType is null)
        {
            return "no Mod subclass";
        }

        return mod.HasEntryMethod
            ? $"`{mod.EntryType}` - Entry(IModHelper) found"
            : $"`{mod.EntryType}` - no Entry(IModHelper) method";
    }

    private static string FormatManifest(ModManifestInfo? manifest, bool? entryDllMatches)
    {
        if (manifest is null)
        {
            return "none";
        }

        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(manifest.Name))
        {
            builder.Append(manifest.Name);
            if (!string.IsNullOrWhiteSpace(manifest.Version))
            {
                builder.Append(' ').Append(manifest.Version);
            }

            if (!string.IsNullOrWhiteSpace(manifest.Author))
            {
                builder.Append(" by ").Append(manifest.Author);
            }
        }
        else
        {
            builder.Append("(unnamed)");
        }

        if (!string.IsNullOrWhiteSpace(manifest.UniqueId))
        {
            builder.Append("; UniqueID `").Append(manifest.UniqueId).Append('`');
        }

        builder.Append("; EntryDll `").Append(manifest.EntryDll ?? "(none)").Append('`');
        if (entryDllMatches.HasValue)
        {
            builder.Append(entryDllMatches.Value ? " (matches)" : " (MISMATCH)");
        }

        if (!string.IsNullOrWhiteSpace(manifest.MinimumApiVersion))
        {
            builder.Append("; MinimumApiVersion `").Append(manifest.MinimumApiVersion).Append('`');
        }

        if (!string.IsNullOrWhiteSpace(manifest.ContentPackFor))
        {
            builder.Append("; ContentPackFor `").Append(manifest.ContentPackFor).Append('`');
            if (!string.IsNullOrWhiteSpace(manifest.ContentPackForMinimumVersion))
            {
                builder.Append(" (>= ").Append(manifest.ContentPackForMinimumVersion).Append(')');
            }
        }

        builder.Append("; dependencies: ");
        builder.Append(manifest.Dependencies.Count == 0 ? "none" : string.Join(", ", manifest.Dependencies));
        return builder.ToString();
    }

    private static string FormatFolder(ModFolderInfo? folder)
    {
        if (folder is null)
        {
            return "not scanned";
        }

        var builder = new StringBuilder();
        builder.Append(folder.FileCount.ToString(CultureInfo.InvariantCulture)).Append(" file(s), ")
            .Append(FolderContentScanner.FormatBytes(folder.TotalBytes));
        if (folder.LargestFile is not null)
        {
            builder.Append("; largest `").Append(folder.LargestFile).Append("` (")
                .Append(FolderContentScanner.FormatBytes(folder.LargestFileBytes)).Append(')');
        }

        if (folder.HasContentJson)
        {
            builder.Append("; contains `content.json`");
        }

        return builder.ToString();
    }

    private static string FormatGates(ModAnalysisReport mod)
    {
        if (mod.Gates.Count == 0)
        {
            return "none";
        }

        return string.Join("; ", mod.Gates.Select(gate =>
            gate.Codes.Count == 0
                ? $"{gate.Gate}: {gate.Verdict.ToString().ToLowerInvariant()}"
                : $"{gate.Gate}: {gate.Verdict.ToString().ToLowerInvariant()} ({string.Join(", ", gate.Codes)})"));
    }

    private static string FormatHarmonyCounts(ModAnalysisReport mod)
    {
        var patches = mod.HarmonyPatches;
        var counts = $"{patches.Count} patch(es) (prefix {mod.CountHarmonyPatches(HarmonyPatchKind.Prefix)}, postfix {mod.CountHarmonyPatches(HarmonyPatchKind.Postfix)}, finalizer {mod.CountHarmonyPatches(HarmonyPatchKind.Finalizer)}, transpiler {mod.CountHarmonyPatches(HarmonyPatchKind.Transpiler)}, reverse {mod.CountHarmonyPatches(HarmonyPatchKind.ReversePatch)}); {mod.DynamicHarmonyCalls.Count} dynamic call(s)";
        return counts;
    }

    private static string FormatProxyStatus(ApiProxyRequest request)
    {
        if (!request.Resolved)
        {
            return "unresolved (proxy generation fails)";
        }

        if (!request.IsInterface)
        {
            return "not an interface (proxy generation fails)";
        }

        return request.IsPublic
            ? "resolved public interface (proxy supported)"
            : "non-public interface (proxy generation fails)";
    }

    private static string FormatFindingCounts(ModAnalysisReport mod)
    {
        var errors = mod.Issues.Count(issue => issue.Severity == IssueSeverity.Error);
        var warnings = mod.Issues.Count(issue => issue.Severity == IssueSeverity.Warning);
        var infos = mod.Issues.Count(issue => issue.Severity == IssueSeverity.Info);
        return string.Create(CultureInfo.InvariantCulture, $"{errors}/{warnings}/{infos}");
    }

    private static string VerdictUpper(GateVerdict verdict) => verdict.ToString().ToUpperInvariant();

    private static string EscapeCell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal);
}
