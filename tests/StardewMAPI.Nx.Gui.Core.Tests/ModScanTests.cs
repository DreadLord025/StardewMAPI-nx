using System.Text;
using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class ModScanTests
{
    private static void WriteMod(string modsDir, string folder, string? manifestJson, string? dll = null, string? contentJson = null)
    {
        var dir = Path.Combine(modsDir, folder);
        Directory.CreateDirectory(dir);
        if (manifestJson is not null)
        {
            File.WriteAllText(Path.Combine(dir, "manifest.json"), manifestJson, Encoding.UTF8);
        }

        if (dll is not null)
        {
            File.WriteAllText(Path.Combine(dir, dll), "not really a dll", Encoding.UTF8);
        }

        if (contentJson is not null)
        {
            File.WriteAllText(Path.Combine(dir, "content.json"), contentJson, Encoding.UTF8);
        }
    }

    [Fact]
    public void Scan_NoFolderOrMissingFolder_ReportsError()
    {
        using var temp = new TemporaryDirectory();
        var probe = new FakeProbe();

        var empty = ModScanner.Scan("  ", probe);
        Assert.NotNull(empty.Error);
        Assert.Empty(empty.Mods);
        Assert.Contains("no mods folder", empty.SummaryLine());

        var missing = ModScanner.Scan(temp.Combine("nope"), probe);
        Assert.NotNull(missing.Error);
        Assert.Contains("folder not found", missing.SummaryLine());
        Assert.Single(missing.FormatLogLines());
    }

    [Fact]
    public void Scan_RealModsFolder_ReportsCountsAndPerModVerdicts()
    {
        using var temp = new TemporaryDirectory();
        var mods = temp.Combine("Mods");
        Directory.CreateDirectory(mods);

        WriteMod(mods, "GoodCode",
            """{ "Name": "Good Code", "Author": "Alice", "Version": "1.0.0", "UniqueID": "Alice.GoodCode", "EntryDll": "GoodCode.dll" }""",
            dll: "GoodCode.dll");
        WriteMod(mods, "Pack",
            """{ "Name": "Pack", "Author": "Bob", "Version": "0.2", "UniqueID": "Bob.Pack", "ContentPackFor": { "UniqueID": "Pathoschild.ContentPatcher" } }""",
            contentJson: "{}");
        WriteMod(mods, Path.Combine("Group", "Nested"),
            """{ "Name": "Nested", "Author": "Cara", "Version": "2.0", "UniqueID": "Cara.Nested", "EntryDll": "Nested.dll" }""",
            dll: "Nested.dll");
        WriteMod(mods, "MissingDll",
            """{ "Name": "Missing Dll", "Author": "Dan", "Version": "1.0", "UniqueID": "Dan.MissingDll", "EntryDll": "Gone.dll" }""");
        WriteMod(mods, "MissingField",
            """{ "Name": "No Author", "Version": "1.0", "UniqueID": "Eve.NoAuthor", "EntryDll": "Eve.dll" }""",
            dll: "Eve.dll");
        WriteMod(mods, "BadJson", "{ \"Name\": ");
        WriteMod(mods, "PackNoContent",
            """{ "Name": "Pack No Content", "Author": "Fay", "Version": "1.0", "UniqueID": "Fay.Pack", "ContentPackFor": { "UniqueID": "pathoschild.ContentPatcher" } }""");
        WriteMod(mods, Path.Combine(".hidden", "Ignored"),
            """{ "Name": "Hidden", "Author": "Zed", "Version": "1.0", "UniqueID": "Zed.Hidden", "EntryDll": "H.dll" }""",
            dll: "H.dll");

        var result = ModScanner.Scan(mods, new SystemProbe());

        Assert.Null(result.Error);
        Assert.Equal(7, result.Mods.Count);
        Assert.Equal(3, result.PassCount);
        Assert.Equal(1, result.WarnCount);
        Assert.Equal(3, result.FailCount);

        var byName = result.Mods.ToDictionary(mod => mod.Name);
        Assert.Equal(ModVerdict.Pass, byName["Good Code"].Verdict);
        Assert.Equal("1.0.0", byName["Good Code"].Version);
        Assert.Equal("Alice", byName["Good Code"].Author);
        Assert.Equal(ModVerdict.Pass, byName["Pack"].Verdict);
        Assert.Equal(ModVerdict.Pass, byName["Nested"].Verdict);
        Assert.Equal(ModVerdict.Fail, byName["Missing Dll"].Verdict);
        Assert.Contains("Gone.dll", byName["Missing Dll"].Reason);
        Assert.Equal(ModVerdict.Fail, byName["No Author"].Verdict);
        Assert.Contains("Author", byName["No Author"].Reason);
        Assert.Equal(ModVerdict.Fail, byName["BadJson"].Verdict);
        Assert.Equal(ModVerdict.Warn, byName["Pack No Content"].Verdict);
        Assert.Contains("content.json", byName["Pack No Content"].Reason);
        Assert.DoesNotContain(result.Mods, mod => mod.Name == "Hidden");

        var text = string.Join("\n", result.FormatLogLines());
        Assert.Contains("found 7 mod(s)", text);
        Assert.Contains("3 ok, 1 warn, 3 unsupported", text);
        Assert.Contains("Pass  Good Code 1.0.0 by Alice", text);
        Assert.Contains("Fail  Missing Dll 1.0 by Dan", text);
        Assert.Contains("Warn  Pack No Content 1.0 by Fay", text);
    }

    [Fact]
    public void Scan_SingleModFolderWithRootManifest_ReportsOneMod()
    {
        using var temp = new TemporaryDirectory();
        var single = temp.Combine("NPCMapLocations");
        Directory.CreateDirectory(single);
        File.WriteAllText(
            Path.Combine(single, "manifest.json"),
            """{ "Name": "NPC Map Locations", "Author": "Bouhm", "Version": "3.5.2", "UniqueID": "Bouhm.NPCMapLocations", "EntryDll": "NPCMapLocations.dll" }""",
            Encoding.UTF8);
        File.WriteAllText(Path.Combine(single, "NPCMapLocations.dll"), "dll", Encoding.UTF8);

        var result = ModScanner.Scan(single, new SystemProbe());

        Assert.Null(result.Error);
        var mod = Assert.Single(result.Mods);
        Assert.Equal("NPC Map Locations", mod.Name);
        Assert.Equal(ModVerdict.Pass, mod.Verdict);
    }

    [Fact]
    public void Scan_EmptyFolder_ReportsNoMods()
    {
        using var temp = new TemporaryDirectory();
        var mods = temp.Combine("Mods");
        Directory.CreateDirectory(mods);

        var result = ModScanner.Scan(mods, new SystemProbe());

        Assert.Null(result.Error);
        Assert.Empty(result.Mods);
        Assert.Contains("no mods found", result.SummaryLine());
    }

    [Fact]
    public void Scan_ManifestEdgeCases_AreValidated()
    {
        using var temp = new TemporaryDirectory();
        var mods = temp.Combine("Mods");
        Directory.CreateDirectory(mods);
        WriteMod(mods, "EmptyManifest", "");
        WriteMod(mods, "ArrayManifest", "[]");
        WriteMod(mods, "Both", """{ "Name": "Both", "Author": "A", "Version": "1.0", "UniqueID": "A.Both", "EntryDll": "A.dll", "ContentPackFor": { "UniqueID": "x" } }""", dll: "A.dll");
        WriteMod(mods, "Neither", """{ "Name": "Neither", "Author": "A", "Version": "1.0", "UniqueID": "A.Neither" }""");
        WriteMod(mods, "CaseInsensitive", """{ "name": "Lower", "author": "A", "version": "1.0", "uniqueid": "A.Lower", "entrydll": "Lower.dll" }""", dll: "Lower.dll");

        var result = ModScanner.Scan(mods, new SystemProbe());

        var byName = result.Mods.ToDictionary(mod => mod.Name);
        Assert.Equal(ModVerdict.Fail, byName["EmptyManifest"].Verdict);
        Assert.Contains("empty", byName["EmptyManifest"].Reason);
        Assert.Equal(ModVerdict.Fail, byName["ArrayManifest"].Verdict);
        Assert.Contains("JSON object", byName["ArrayManifest"].Reason);
        Assert.Equal(ModVerdict.Fail, byName["Both"].Verdict);
        Assert.Contains("EntryDll", byName["Both"].Reason);
        Assert.Equal(ModVerdict.Fail, byName["Neither"].Verdict);
        Assert.Contains("ContentPackFor", byName["Neither"].Reason);
        Assert.Equal(ModVerdict.Pass, byName["Lower"].Verdict);
    }

    [Fact]
    public void ScanWithCli_ParsesVerdicts_EnrichesManifestFields_AndFormatsSummary()
    {
        using var temp = new TemporaryDirectory();
        var mods = temp.Combine("Mods");
        var probe = new FakeProbe();
        probe.AddDirectory(mods);
        var greenDir = Path.Combine(mods, "GreenMod");
        var amberDir = Path.Combine(mods, "AmberMod");
        var redDir = Path.Combine(mods, "RedMod");
        var packDir = Path.Combine(mods, "Pack");
        var brokenDir = Path.Combine(mods, "BrokenMod");
        foreach (var dir in new[] { greenDir, amberDir, redDir, packDir, brokenDir })
        {
            probe.AddDirectory(dir);
        }

        probe.AddFile(Path.Combine(greenDir, "manifest.json"), """{ "Name": "Green Mod", "Author": "Alice", "Version": "1.0.0", "UniqueID": "Alice.Green", "EntryDll": "Green.dll" }""");
        probe.AddFile(Path.Combine(greenDir, "Green.dll"), "dll");
        probe.AddFile(Path.Combine(amberDir, "manifest.json"), """{ "Name": "Amber Mod", "Author": "Bob", "Version": "2.0.0", "UniqueID": "Bob.Amber", "EntryDll": "Amber.dll" }""");
        probe.AddFile(Path.Combine(amberDir, "Amber.dll"), "dll");
        probe.AddFile(Path.Combine(redDir, "manifest.json"), """{ "Name": "Red Mod", "Author": "Cara", "Version": "3.0.0", "UniqueID": "Cara.Red", "EntryDll": "Red.dll" }""");
        probe.AddFile(Path.Combine(redDir, "Red.dll"), "dll");
        probe.AddFile(Path.Combine(packDir, "manifest.json"), """{ "Name": "Pack", "Author": "Dan", "Version": "0.2.0", "UniqueID": "Dan.Pack", "ContentPackFor": { "UniqueID": "Pathoschild.ContentPatcher" } }""");
        probe.AddFile(Path.Combine(packDir, "content.json"), "{}");
        probe.AddFile(Path.Combine(brokenDir, "manifest.json"), """{ "Name": "Broken Mod", "Author": "Eve", "Version": "1.0.0", "UniqueID": "Eve.Broken", "EntryDll": "Gone.dll" }""");

        var cliDll = temp.Combine("cli", "stardewmapi-nx.dll");
        probe.AddFile(cliDll);

        static string J(string value) => System.Text.Json.JsonSerializer.Serialize(value).Trim('"');
        var json = $$"""
            {
              "Success": false,
              "Mods": {
                "LoadedMods": [
                  { "Name": "Green Mod", "Author": "Alice", "Version": "1.0.0", "Kind": "source-mod", "Directory": "{{J(greenDir)}}", "DllPath": "{{J(Path.Combine(greenDir, "Green.dll"))}}" },
                  { "Name": "Amber Mod", "Author": "Bob", "Version": "2.0.0", "Kind": "source-mod", "Directory": "{{J(amberDir)}}", "DllPath": "{{J(Path.Combine(amberDir, "Amber.dll"))}}" },
                  { "Name": "Red Mod", "Author": "Cara", "Version": "3.0.0", "Kind": "source-mod", "Directory": "{{J(redDir)}}", "DllPath": "{{J(Path.Combine(redDir, "Red.dll"))}}" }
                ],
                "ContentPacks": [
                  { "Name": "Pack", "Author": "Dan", "Version": "0.2.0", "Kind": "content-pack", "Directory": "{{J(packDir)}}", "DllPath": null }
                ],
                "SkippedMods": [
                  { "Directory": "{{J(brokenDir)}}", "Name": null, "Version": null, "Kind": "unknown", "Reason": "Invalid mod: manifest.json missing required field" }
                ]
              },
              "Analysis": {
                "Mods": [
                  { "Name": "Green Mod", "AssemblyPath": "{{J(Path.Combine(greenDir, "Green.dll"))}}", "CompatibilityLevel": "Green", "HarmonyPatches": 2, "ErrorIssues": 0, "WarningIssues": 0 },
                  { "Name": "Amber Mod", "AssemblyPath": "{{J(Path.Combine(amberDir, "Amber.dll"))}}", "CompatibilityLevel": "Amber", "WarningIssues": 1, "DynamicHarmonyCalls": 2, "ErrorIssues": 0 },
                  { "Name": "Red Mod", "AssemblyPath": "{{J(Path.Combine(redDir, "Red.dll"))}}", "CompatibilityLevel": "Red", "ErrorIssues": 1, "UnsupportedApis": 2, "WarningIssues": 0 }
                ]
              }
            }
            """;
        probe.SetRun("dotnet", [cliDll, "mods", "validate", "--mods", mods, "--json", "-"], new ProcessProbeResult(true, 1, json, ""));

        var result = ModScanner.ScanWithCli(mods, cliDll, probe);

        Assert.True(result.FromCliAnalysis);
        Assert.Null(result.Error);
        Assert.Equal(5, result.Mods.Count);
        Assert.Equal(2, result.PassCount);
        Assert.Equal(1, result.WarnCount);
        Assert.Equal(2, result.FailCount);

        var byName = result.Mods.ToDictionary(mod => mod.Name);
        Assert.Equal(ModVerdict.Pass, byName["Green Mod"].Verdict);
        Assert.Equal("Alice", byName["Green Mod"].Author);
        Assert.Equal("1.0.0", byName["Green Mod"].Version);
        Assert.Contains("compatible", byName["Green Mod"].Reason);
        Assert.Contains("2 Harmony patches", byName["Green Mod"].Reason);
        Assert.Equal(ModVerdict.Warn, byName["Amber Mod"].Verdict);
        Assert.Contains("caution", byName["Amber Mod"].Reason);
        Assert.Contains("2 dynamic Harmony", byName["Amber Mod"].Reason);
        Assert.Equal(ModVerdict.Fail, byName["Red Mod"].Verdict);
        Assert.Contains("will not work", byName["Red Mod"].Reason);
        Assert.Contains("2 unsupported API", byName["Red Mod"].Reason);
        Assert.Equal(ModVerdict.Pass, byName["Pack"].Verdict);
        Assert.Contains("content pack", byName["Pack"].Reason);
        Assert.Contains("Pathoschild.ContentPatcher", byName["Pack"].Reason);
        Assert.Contains("data-only", byName["Pack"].Reason);
        Assert.Equal(ModVerdict.Fail, byName["Broken Mod"].Verdict);
        Assert.Equal("Eve", byName["Broken Mod"].Author);
        Assert.Equal("1.0.0", byName["Broken Mod"].Version);
        Assert.Contains("Invalid mod", byName["Broken Mod"].Reason);
        Assert.DoesNotContain(result.Mods, mod => mod.Name.Length == 0);

        var summary = result.SummaryLine();
        Assert.Contains("CLI analysis", summary);
        Assert.Contains("found 5 mod(s)", summary);
        Assert.Contains("2 ok, 1 warn, 2 unsupported", summary);
        var text = string.Join("\n", result.FormatLogLines());
        Assert.Contains("Pass  Green Mod 1.0.0 by Alice — compatible (2 Harmony patches)", text);
        Assert.Contains("Fail  Red Mod 3.0.0 by Cara — will not work: 1 error issue(s), 2 unsupported API(s)", text);
        Assert.Contains("Pass  Pack 0.2.0 by Dan — content pack for Pathoschild.ContentPatcher (data-only; loaded by its framework mod)", text);
    }

    [Fact]
    public void ScanWithCli_FallsBackToManifestCheck_WhenCliMissingFailsOrReturnsGarbage()
    {
        using var temp = new TemporaryDirectory();
        var mods = temp.Combine("Mods");
        var probe = new FakeProbe();
        probe.AddDirectory(mods);
        var modDir = Path.Combine(mods, "GoodMod");
        probe.AddDirectory(modDir);
        probe.AddFile(Path.Combine(modDir, "manifest.json"), """{ "Name": "Good Mod", "Author": "Alice", "Version": "1.0.0", "UniqueID": "Alice.Good", "EntryDll": "Good.dll" }""");
        probe.AddFile(Path.Combine(modDir, "Good.dll"), "dll");

        var noCli = ModScanner.ScanWithCli(mods, null, probe);
        Assert.False(noCli.FromCliAnalysis);
        Assert.Equal(1, noCli.PassCount);
        Assert.Contains("manifest check", noCli.SummaryLine());

        var cliDll = temp.Combine("cli", "stardewmapi-nx.dll");
        probe.AddFile(cliDll);
        var missingRun = ModScanner.ScanWithCli(mods, cliDll, probe);
        Assert.False(missingRun.FromCliAnalysis);
        Assert.Equal(1, missingRun.PassCount);

        probe.SetRun("dotnet", [cliDll, "mods", "validate", "--mods", mods, "--json", "-"], new ProcessProbeResult(true, 0, "{ not json", ""));
        var garbage = ModScanner.ScanWithCli(mods, cliDll, probe);
        Assert.False(garbage.FromCliAnalysis);
        Assert.Equal(1, garbage.PassCount);

        probe.SetRun("dotnet", [cliDll, "mods", "validate", "--mods", mods, "--json", "-"], new ProcessProbeResult(true, 0, "{\"Success\":true}", ""));
        var noMods = ModScanner.ScanWithCli(mods, cliDll, probe);
        Assert.False(noMods.FromCliAnalysis);
        Assert.Equal(1, noMods.PassCount);
    }

    [Fact]
    public void ScanWithCli_EmptyOrMissingFolder_ReportsErrorWithoutRunningCli()
    {
        using var temp = new TemporaryDirectory();
        var probe = new FakeProbe();
        var cliDll = temp.Combine("cli", "stardewmapi-nx.dll");
        probe.AddFile(cliDll);

        var empty = ModScanner.ScanWithCli("  ", cliDll, probe);
        Assert.NotNull(empty.Error);
        Assert.False(empty.FromCliAnalysis);

        var missing = ModScanner.ScanWithCli(temp.Combine("nope"), cliDll, probe);
        Assert.NotNull(missing.Error);
        Assert.Contains("folder not found", missing.SummaryLine());
        Assert.Single(missing.FormatLogLines());
    }

    [Fact]
    public void ScanWithCli_PreCancelledToken_ThrowsOperationCanceled()
    {
        using var temp = new TemporaryDirectory();
        var mods = temp.Combine("Mods");
        var probe = new FakeProbe();
        probe.AddDirectory(mods);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => ModScanner.ScanWithCli(mods, null, probe, cancellationToken: cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => ModScanner.Scan(mods, probe, cts.Token));
    }

    [Fact]
    public void HasAnyMod_DetectsRootDirectAndNestedManifests_AndIgnoresEmptyFolders()
    {
        using var temp = new TemporaryDirectory();
        var probe = new FakeProbe();

        Assert.False(ModScanner.HasAnyMod(temp.Combine("missing"), probe));

        var mods = temp.Combine("Mods");
        probe.AddDirectory(mods);
        probe.AddDirectory(Path.Combine(mods, "Disabled"));
        Assert.False(ModScanner.HasAnyMod(mods, probe));

        probe.AddDirectory(Path.Combine(mods, "Group"));
        probe.AddDirectory(Path.Combine(mods, "Group", "Nested"));
        probe.AddFile(Path.Combine(mods, "Group", "Nested", "manifest.json"), "{}");
        Assert.True(ModScanner.HasAnyMod(mods, probe));

        var rootManifest = temp.Combine("SingleMod");
        probe.AddDirectory(rootManifest);
        probe.AddFile(Path.Combine(rootManifest, "manifest.json"), "{}");
        Assert.True(ModScanner.HasAnyMod(rootManifest, probe));
    }

    [Fact]
    public void Scan_SymlinkOrJunctionLoop_IsSkippedAndTerminates()
    {
        using var temp = new TemporaryDirectory();
        var mods = temp.Combine("Mods");
        Directory.CreateDirectory(mods);
        WriteMod(mods, "RealMod",
            """{ "Name": "Real Mod", "Author": "Alice", "Version": "1.0.0", "UniqueID": "Alice.Real", "EntryDll": "Real.dll" }""",
            dll: "Real.dll");
        var loop = Path.Combine(mods, "Loop");
        var created = false;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                startInfo.ArgumentList.Add("/d");
                startInfo.ArgumentList.Add("/c");
                startInfo.ArgumentList.Add($"mklink /J \"{loop}\" \"{mods}\"");
                using var process = System.Diagnostics.Process.Start(startInfo);
                if (process is not null)
                {
                    process.WaitForExit(5000);
                    created = process.HasExited && process.ExitCode == 0 && Directory.Exists(loop);
                }
            }
            else
            {
                Directory.CreateSymbolicLink(loop, mods);
                created = Directory.Exists(loop);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            created = false;
        }

        if (!created)
        {
            return; // environment cannot create links/junctions (no privilege); nothing to verify here
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = ModScanner.Scan(mods, new SystemProbe(), cts.Token);

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"scan took {stopwatch.Elapsed}");
        var mod = Assert.Single(result.Mods);
        Assert.Equal("Real Mod", mod.Name);
        Assert.DoesNotContain(result.Mods, entry => entry.Name == "Loop");
    }
}
