using System.Text;
using System.Text.Json;
using StardewMAPI.Nx.Analyzer.Cli;
using StardewMAPI.Nx.Analyzer.Models;
using StardewMAPI.Nx.Analyzer.Reporting;
using Xunit;

namespace StardewMAPI.Nx.Analyzer.Tests;

public sealed class ReportTests
{
    private static readonly string CleanManifest = """
        {
          "Name": "Clean Test Mod",
          "Author": "Unit Tester",
          "Version": "1.0.0",
          "UniqueID": "Test.Clean",
          "EntryDll": "CleanModFixture.dll",
          "MinimumApiVersion": "4.0.0"
        }
        """;

    [Fact]
    public void Builder_AggregatesVerdictsBakeDecisionsAndNextSteps()
    {
        var analyzer = new ModAnalyzer();
        var clean = analyzer.Analyze(TestSupport.CleanFixturePath);
        var warn = analyzer.Analyze(TestSupport.WarnFixturePath);
        var fail = analyzer.Analyze(TestSupport.FailFixturePath);

        var report = ModReportBuilder.Build([fail, clean, warn]);

        Assert.Equal("stardewmapi-nx.analyzer-report/1", report.Schema);
        Assert.Equal(GateVerdict.Fail, report.OverallVerdict);
        Assert.Equal(1, report.Counts.Pass);
        Assert.Equal(1, report.Counts.Warn);
        Assert.Equal(1, report.Counts.Fail);
        Assert.Equal(0, report.Counts.Unknown);
        Assert.Equal(3, report.Counts.Total);

        Assert.Equal(new string?[] { "CleanModFixture", "GateFailFixture", "GateWarnFixture" }, report.Mods.Select(mod => mod.AssemblyName));
        Assert.Equal(new[] { "CleanModFixture" }, report.BakeableMods);
        Assert.Equal(new[] { "GateWarnFixture" }, report.BakeableWithWarningsMods);
        Assert.Equal(new[] { "GateFailFixture" }, report.BlockedMods);
        Assert.Empty(report.NoCodeMods);
        Assert.Empty(report.NotModAssemblies);

        Assert.Contains(report.NextSteps, step => step.Contains("Fix or exclude GateFailFixture", StringComparison.Ordinal));
        Assert.Contains(report.NextSteps, step => step.Contains("Review warnings for GateWarnFixture", StringComparison.Ordinal));
        Assert.Contains(report.NextSteps, step => step.Contains("GetApi<T>", StringComparison.Ordinal));
        Assert.Contains(report.NextSteps, step => step.Contains("offline Harmony plan", StringComparison.Ordinal));
        Assert.Contains(report.NextSteps, step => step.Contains("Switch/SMAPI log", StringComparison.Ordinal));

        var reversed = ModReportBuilder.Build([warn, fail, clean]);
        Assert.Equal(report.Mods.Select(mod => mod.AssemblyPath), reversed.Mods.Select(mod => mod.AssemblyPath));
        Assert.Equal(report.NextSteps, reversed.NextSteps);
    }

    [Fact]
    public void Builder_EmptyReports_IsUnknown()
    {
        var report = ModReportBuilder.Build([]);

        Assert.Equal(GateVerdict.Unknown, report.OverallVerdict);
        Assert.Equal(0, report.Counts.Total);
        Assert.Empty(report.Mods);
        Assert.Contains(report.NextSteps, step => step.Contains("No mods were analyzed", StringComparison.Ordinal));
    }

    [Fact]
    public void Builder_OverallVerdict_PrefersFailThenWarnThenPass()
    {
        var analyzer = new ModAnalyzer();
        var clean = analyzer.Analyze(TestSupport.CleanFixturePath);
        var warn = analyzer.Analyze(TestSupport.WarnFixturePath);
        var fail = analyzer.Analyze(TestSupport.FailFixturePath);

        Assert.Equal(GateVerdict.Pass, ModReportBuilder.Build([clean]).OverallVerdict);
        Assert.Equal(GateVerdict.Warn, ModReportBuilder.Build([clean, warn]).OverallVerdict);
        Assert.Equal(GateVerdict.Fail, ModReportBuilder.Build([clean, warn, fail]).OverallVerdict);
        Assert.Contains("All mods passed compatibility gates", ModReportBuilder.Build([clean]).NextSteps[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Writer_MarkdownTextJson_ContainRequiredSectionsAndAreDeterministic()
    {
        var analyzer = new ModAnalyzer();
        var reports = new[]
        {
            analyzer.Analyze(TestSupport.CleanFixturePath),
            analyzer.Analyze(TestSupport.WarnFixturePath),
            analyzer.Analyze(TestSupport.FailFixturePath),
        };
        var report = ModReportBuilder.Build(reports);

        var markdown = ModReportWriter.Render(report, ReportFormat.Markdown);
        var markdownAgain = ModReportWriter.Render(reports, ReportFormat.Markdown);
        Assert.Equal(markdown, markdownAgain);
        Assert.DoesNotContain("\r", markdown, StringComparison.Ordinal);
        Assert.StartsWith("# StardewMAPI-nx mod compatibility report", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Schema:** `stardewmapi-nx.analyzer-report/1`", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Overall verdict:** **FAIL**", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Mods scanned:** 3 (pass 1, warn 1, fail 1, unknown 0)", markdown, StringComparison.Ordinal);
        Assert.Contains("| Mod | Kind | Verdict | Bake decision | Target framework | Harmony attr/dyn | API proxies | Findings E/W/I |", markdown, StringComparison.Ordinal);
        Assert.Contains("## Mods scanned", markdown, StringComparison.Ordinal);
        Assert.Contains("### CleanModFixture - PASS", markdown, StringComparison.Ordinal);
        Assert.Contains("### GateWarnFixture - WARN", markdown, StringComparison.Ordinal);
        Assert.Contains("### GateFailFixture - FAIL", markdown, StringComparison.Ordinal);
        Assert.Contains("**Harmony patches:** 4 attribute patch(es) (prefix 2, postfix 1, finalizer 1, transpiler 0, reverse 0); 0 dynamic call(s)", markdown, StringComparison.Ordinal);
        Assert.Contains("**API proxy requests (1):**", markdown, StringComparison.Ordinal);
        Assert.Contains("`GateWarnFixture.IGateLocalApi`", markdown, StringComparison.Ordinal);
        Assert.Contains("`Some.TargetMod`", markdown, StringComparison.Ordinal);
        Assert.Contains("resolved public interface (proxy supported)", markdown, StringComparison.Ordinal);
        Assert.Contains("**Findings:** none", markdown, StringComparison.Ordinal);
        Assert.Contains("HARMONY_TRANSPILER_UNSUPPORTED", markdown, StringComparison.Ordinal);
        Assert.Contains("API_PROXY_INTERFACE_NOT_PUBLIC", markdown, StringComparison.Ordinal);
        Assert.Contains("UNSUPPORTED_SKIASHARP", markdown, StringComparison.Ordinal);
        Assert.Contains("- Recommendation:", markdown, StringComparison.Ordinal);
        Assert.Contains("## Bake decisions", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Bakeable:** CleanModFixture", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Bakeable with warnings:** GateWarnFixture", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Blocked:** GateFailFixture", markdown, StringComparison.Ordinal);
        Assert.Contains("## Next steps", markdown, StringComparison.Ordinal);
        Assert.Contains("1. Fix or exclude GateFailFixture before baking:", markdown, StringComparison.Ordinal);

        var text = ModReportWriter.Render(report, ReportFormat.Text);
        Assert.Equal(text, ModReportWriter.Render(report, ReportFormat.Text));
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.StartsWith("StardewMAPI-nx mod compatibility report", text, StringComparison.Ordinal);
        Assert.Contains("Overall verdict: FAIL", text, StringComparison.Ordinal);
        Assert.Contains("MODS", text, StringComparison.Ordinal);
        Assert.Contains("API proxy requests (1):", text, StringComparison.Ordinal);
        Assert.Contains("Harmony: 4 attribute patch(es)", text, StringComparison.Ordinal);
        Assert.Contains("Findings (", text, StringComparison.Ordinal);
        Assert.Contains("Recommendation:", text, StringComparison.Ordinal);
        Assert.Contains("BAKE DECISIONS", text, StringComparison.Ordinal);
        Assert.Contains("Blocked: GateFailFixture", text, StringComparison.Ordinal);
        Assert.Contains("NEXT STEPS", text, StringComparison.Ordinal);

        var json = ModReportWriter.Render(report, ReportFormat.Json);
        Assert.Equal(json, ModReportWriter.Render(report, ReportFormat.Json));
        Assert.DoesNotContain("\r", json, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("stardewmapi-nx.analyzer-report/1", root.GetProperty("Schema").GetString());
        Assert.Equal("Fail", root.GetProperty("OverallVerdict").GetString());
        Assert.Equal(1, root.GetProperty("Counts").GetProperty("Pass").GetInt32());
        Assert.Equal(1, root.GetProperty("Counts").GetProperty("Warn").GetInt32());
        Assert.Equal(1, root.GetProperty("Counts").GetProperty("Fail").GetInt32());
        Assert.Equal(3, root.GetProperty("Mods").GetArrayLength());
        Assert.Contains("GateFailFixture", root.GetProperty("BlockedMods").EnumerateArray().Select(element => element.GetString()));
        Assert.Contains("GateWarnFixture", root.GetProperty("BakeableWithWarningsMods").EnumerateArray().Select(element => element.GetString()));
        var warnJson = root.GetProperty("Mods").EnumerateArray().Single(mod => mod.GetProperty("AssemblyName").GetString() == "GateWarnFixture");
        Assert.Equal("Warn", warnJson.GetProperty("Verdict").GetString());
        Assert.Equal("BakeableWithWarnings", warnJson.GetProperty("BakeDecision").GetString());
        Assert.Equal(1, warnJson.GetProperty("ApiProxyRequests").GetArrayLength());
        Assert.Equal(4, warnJson.GetProperty("HarmonyPatches").GetArrayLength());
        Assert.Contains(warnJson.GetProperty("Gates").EnumerateArray(), gate =>
            gate.GetProperty("Gate").GetString() == "dynamic-code"
            && gate.GetProperty("Verdict").GetString() == "Warn");
    }

    [Fact]
    public void Writer_EmptyReport_RendersCleanly()
    {
        var report = ModReportBuilder.Build([]);

        var markdown = ModReportWriter.Render(report, ReportFormat.Markdown);
        Assert.Contains("- **Overall verdict:** **UNKNOWN**", markdown, StringComparison.Ordinal);
        Assert.Contains("_No mods were analyzed._", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Bakeable:** none", markdown, StringComparison.Ordinal);
        Assert.Contains("No mods were analyzed; pass a mod DLL path or a mods directory.", markdown, StringComparison.Ordinal);

        var text = ModReportWriter.Render(report, ReportFormat.Text);
        Assert.Contains("Overall verdict: UNKNOWN", text, StringComparison.Ordinal);
        Assert.Contains("No mods were analyzed.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Writer_ParseAndInferFormat()
    {
        Assert.True(ModReportWriter.TryParseFormat("markdown", out var markdown));
        Assert.Equal(ReportFormat.Markdown, markdown);
        Assert.True(ModReportWriter.TryParseFormat("MD", out var md));
        Assert.Equal(ReportFormat.Markdown, md);
        Assert.True(ModReportWriter.TryParseFormat("text", out var text));
        Assert.Equal(ReportFormat.Text, text);
        Assert.True(ModReportWriter.TryParseFormat("txt", out var txt));
        Assert.Equal(ReportFormat.Text, txt);
        Assert.True(ModReportWriter.TryParseFormat("json", out var json));
        Assert.Equal(ReportFormat.Json, json);
        Assert.False(ModReportWriter.TryParseFormat("yaml", out _));
        Assert.False(ModReportWriter.TryParseFormat(null, out _));

        Assert.Equal(ReportFormat.Json, ModReportWriter.InferFormat("report.json"));
        Assert.Equal(ReportFormat.Json, ModReportWriter.InferFormat("REPORT.JSON"));
        Assert.Equal(ReportFormat.Text, ModReportWriter.InferFormat("report.txt"));
        Assert.Equal(ReportFormat.Text, ModReportWriter.InferFormat("report.log"));
        Assert.Equal(ReportFormat.Markdown, ModReportWriter.InferFormat("report.md"));
        Assert.Equal(ReportFormat.Markdown, ModReportWriter.InferFormat("report.out"));
        Assert.Equal(ReportFormat.Markdown, ModReportWriter.InferFormat("report"));
    }

    [Fact]
    public void Cli_Help_ListsReportOptions()
    {
        var result = RunCli("--help");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Contains("--report <out>", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("--format <fmt>", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("markdown", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("text", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("json", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Analyze_WritesMarkdownTextJsonReportsAndPrintsTable()
    {
        using var temporary = new TemporaryDirectory();
        var modDirectory = Path.Combine(temporary.Path, "CleanMod");
        var dllPath = TestSupport.CopyDllToDirectory(modDirectory, TestSupport.CleanFixturePath);
        TestSupport.WriteManifest(modDirectory, CleanManifest);
        var markdownPath = Path.Combine(temporary.Path, "reports", "clean.md");

        var markdownResult = RunCli("analyze", dllPath, "--report", markdownPath);
        Assert.Equal(0, markdownResult.ExitCode);
        Assert.Empty(markdownResult.StdErr);
        Assert.Contains("Compatibility | Assembly", markdownResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("Report written to", markdownResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("(markdown)", markdownResult.StdOut, StringComparison.Ordinal);
        Assert.True(File.Exists(markdownPath));
        var markdown = File.ReadAllText(markdownPath);
        Assert.StartsWith("# StardewMAPI-nx mod compatibility report", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Overall verdict:** **PASS**", markdown, StringComparison.Ordinal);
        Assert.Contains("### Clean Test Mod 1.0.0 [Test.Clean] - PASS", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Bake decision:** Bakeable", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Kind:** SmapiCodeMod", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Findings:** none", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Bakeable:** Clean Test Mod 1.0.0 [Test.Clean]", markdown, StringComparison.Ordinal);
        Assert.Contains("All mods passed compatibility gates", markdown, StringComparison.Ordinal);

        var secondMarkdownPath = Path.Combine(temporary.Path, "reports", "clean2.md");
        var secondResult = RunCli("analyze", dllPath, "--report", secondMarkdownPath);
        Assert.Equal(0, secondResult.ExitCode);
        Assert.Equal(File.ReadAllBytes(markdownPath), File.ReadAllBytes(secondMarkdownPath));

        var stdoutResult = RunCli("analyze", dllPath, "--report", "-");
        Assert.Equal(0, stdoutResult.ExitCode);
        Assert.StartsWith("# StardewMAPI-nx mod compatibility report", stdoutResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("Compatibility | Assembly", stdoutResult.StdOut, StringComparison.Ordinal);

        var jsonPath = Path.Combine(temporary.Path, "reports", "clean.json");
        var jsonResult = RunCli("analyze", dllPath, "--report", jsonPath);
        Assert.Equal(0, jsonResult.ExitCode);
        Assert.Contains("(json)", jsonResult.StdOut, StringComparison.Ordinal);
        using (var document = JsonDocument.Parse(File.ReadAllText(jsonPath)))
        {
            Assert.Equal("Pass", document.RootElement.GetProperty("OverallVerdict").GetString());
            Assert.Equal(1, document.RootElement.GetProperty("Mods").GetArrayLength());
            Assert.Equal("CleanModFixture", document.RootElement.GetProperty("Mods")[0].GetProperty("AssemblyName").GetString());
        }

        var textPath = Path.Combine(temporary.Path, "reports", "clean.txt");
        var textResult = RunCli("analyze", dllPath, "--report", textPath);
        Assert.Equal(0, textResult.ExitCode);
        Assert.Contains("(text)", textResult.StdOut, StringComparison.Ordinal);
        var text = File.ReadAllText(textPath);
        Assert.StartsWith("StardewMAPI-nx mod compatibility report", text, StringComparison.Ordinal);
        Assert.Contains("Overall verdict: PASS", text, StringComparison.Ordinal);
        Assert.Contains("BAKE DECISIONS", text, StringComparison.Ordinal);

        var explicitFormatPath = Path.Combine(temporary.Path, "reports", "clean.custom");
        var explicitResult = RunCli("analyze", dllPath, "--report", explicitFormatPath, "--format", "json");
        Assert.Equal(0, explicitResult.ExitCode);
        using var explicitDocument = JsonDocument.Parse(File.ReadAllText(explicitFormatPath));
        Assert.Equal("Pass", explicitDocument.RootElement.GetProperty("OverallVerdict").GetString());
    }

    [Fact]
    public void Cli_Analyze_FailingMod_ReportIsFailButExitCodeIsZero()
    {
        using var temporary = new TemporaryDirectory();
        var directory = Path.Combine(temporary.Path, "FailMod");
        var dllPath = TestSupport.CopyDllToDirectory(directory, TestSupport.FailFixturePath);
        var reportPath = Path.Combine(temporary.Path, "fail-report.md");

        var result = RunCli("analyze", dllPath, "--report", reportPath);

        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("# StardewMAPI-nx mod compatibility report", File.ReadAllText(reportPath), StringComparison.Ordinal);
        var report = File.ReadAllText(reportPath);
        Assert.Contains("- **Overall verdict:** **FAIL**", report, StringComparison.Ordinal);
        Assert.Contains("- **Bake decision:** Blocked", report, StringComparison.Ordinal);
        Assert.Contains("- **Blocked:** GateFailFixture", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Scan_MixedMods_ClassifiesContentPacksAndWritesReport()
    {
        using var temporary = new TemporaryDirectory();
        var modsRoot = Path.Combine(temporary.Path, "mods");
        var cleanDirectory = Path.Combine(modsRoot, "CleanMod");
        TestSupport.CopyDllToDirectory(cleanDirectory, TestSupport.CleanFixturePath);
        TestSupport.WriteManifest(cleanDirectory, CleanManifest);
        TestSupport.WriteManifest(
            Path.Combine(modsRoot, "FrameworkPack"),
            """
            {
              "Name": "Framework Pack",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.FrameworkPack",
              "ContentPackFor": { "UniqueID": "Test.Framework" }
            }
            """);
        File.WriteAllText(Path.Combine(modsRoot, "FrameworkPack", "content.json"), "[]");
        TestSupport.WriteManifest(
            Path.Combine(modsRoot, "ContentPatcherPack"),
            """
            {
              "Name": "CP Pack",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.CPPack",
              "ContentPackFor": { "UniqueID": "Pathoschild.ContentPatcher" }
            }
            """);
        TestSupport.WriteManifest(
            Path.Combine(modsRoot, "AssetOnly"),
            """
            {
              "Name": "Asset Only",
              "Author": "Tester",
              "Version": "0.1.0",
              "UniqueID": "Tester.AssetOnly"
            }
            """);
        var reportPath = Path.Combine(temporary.Path, "scan-report.md");

        var result = RunCli("scan", modsRoot, "--report", reportPath);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Contains("Compatibility | Assembly", result.StdOut, StringComparison.Ordinal);
        var report = File.ReadAllText(reportPath);
        Assert.StartsWith("# StardewMAPI-nx mod compatibility report", report, StringComparison.Ordinal);
        Assert.Contains("- **Mods scanned:** 4 (pass 1, warn 2, fail 1, unknown 0)", report, StringComparison.Ordinal);
        Assert.Contains("- **Overall verdict:** **FAIL**", report, StringComparison.Ordinal);
        Assert.Contains("Clean Test Mod 1.0.0 [Test.Clean]", report, StringComparison.Ordinal);
        Assert.Contains("Framework Pack 1.0.0 [Tester.FrameworkPack]", report, StringComparison.Ordinal);
        Assert.Contains("CP Pack 1.0.0 [Tester.CPPack]", report, StringComparison.Ordinal);
        Assert.Contains("| ContentPack | Warn | ContentPack |", report, StringComparison.Ordinal);
        Assert.Contains("| AssetOnly | Warn | NoCode |", report, StringComparison.Ordinal);
        Assert.Contains("| ContentPack | Fail | Blocked |", report, StringComparison.Ordinal);
        Assert.Contains("CONTENT_PACK_REQUIRES_FRAMEWORK", report, StringComparison.Ordinal);
        Assert.Contains("CONTENT_PACK_FRAMEWORK_UNSUPPORTED", report, StringComparison.Ordinal);
        Assert.Contains("ASSET_ONLY_MOD", report, StringComparison.Ordinal);
        Assert.Contains("- **No code (content packs / asset-only):**", report, StringComparison.Ordinal);
        Assert.Contains("Content packs are catalogued without AOT compilation", report, StringComparison.Ordinal);

        var jsonResult = RunCli("scan", modsRoot, "--json", "-");
        Assert.Equal(0, jsonResult.ExitCode);
        using var document = JsonDocument.Parse(jsonResult.StdOut);
        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        Assert.Equal(4, document.RootElement.GetArrayLength());
    }

    [Fact]
    public void Cli_ReportOptions_UsageErrors()
    {
        var missingReport = RunCli("analyze", TestSupport.CleanFixturePath, "--report");
        Assert.Equal(2, missingReport.ExitCode);
        Assert.Contains("--report requires", missingReport.StdErr, StringComparison.Ordinal);

        var formatWithoutReport = RunCli("analyze", TestSupport.CleanFixturePath, "--format", "markdown");
        Assert.Equal(2, formatWithoutReport.ExitCode);
        Assert.Contains("--format requires --report", formatWithoutReport.StdErr, StringComparison.Ordinal);

        var badFormat = RunCli("analyze", TestSupport.CleanFixturePath, "--report", "out.md", "--format", "yaml");
        Assert.Equal(2, badFormat.ExitCode);
        Assert.Contains("Unsupported --format", badFormat.StdErr, StringComparison.Ordinal);

        var badInlineFormat = RunCli("analyze", TestSupport.CleanFixturePath, "--report", "out.md", "--format=yaml");
        Assert.Equal(2, badInlineFormat.ExitCode);
        Assert.Contains("Unsupported --format", badInlineFormat.StdErr, StringComparison.Ordinal);

        var dualStdout = RunCli("analyze", TestSupport.CleanFixturePath, "--report", "-", "--json", "-");
        Assert.Equal(2, dualStdout.ExitCode);
        Assert.Contains("not both", dualStdout.StdErr, StringComparison.Ordinal);

        var unknownOption = RunCli("analyze", TestSupport.CleanFixturePath, "--report", "out.md", "--bogus");
        Assert.Equal(2, unknownOption.ExitCode);
        Assert.Contains("Unknown option", unknownOption.StdErr, StringComparison.Ordinal);
    }

    private static CliResult RunCli(params string[] args)
    {
        var output = new StringWriter(new StringBuilder());
        var error = new StringWriter(new StringBuilder());
        var exitCode = AnalyzerCli.Run(args, output, error);
        return new CliResult(exitCode, output.ToString(), error.ToString());
    }

    private sealed record CliResult(int ExitCode, string StdOut, string StdErr);
}
