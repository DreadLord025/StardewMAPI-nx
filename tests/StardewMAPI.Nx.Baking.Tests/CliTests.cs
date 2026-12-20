using System.Text.Json;
using StardewMAPI.Nx.Baking.Cli;
using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

public sealed class CliTests
{
    [Fact]
    public async Task Cli_Generate_ProducesSummaryFilesAndJsonReport()
    {
        using var temp = new TempDirectory("cli");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile("input/plan.json", BakingTestData.PascalCaseArrayPlanJson);
        string output = temp.PathOf("out");
        string jsonPath = temp.PathOf("reports/result.json");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exitCode = await Program.RunAsync(
            [
                "generate",
                "--mods", fixture.ModsRoot,
                "--output", output,
                "--smapi-dll", BakingTestData.StubSmapiPath,
                "--patch-plan", planPath,
                "--json", jsonPath,
            ],
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());

        string summary = stdout.ToString();
        Assert.Contains("Baked catalog: succeeded", summary);
        Assert.Contains("Mods: 3 (2 assembly mods, 1 content pack)", summary);
        Assert.Contains("a.alpha -> FixtureModAlpha.ModEntry (FixtureModAlpha)", summary);
        Assert.Contains("z.core -> FixtureModZulu.ModEntry (FixtureModZulu)", summary);
        Assert.Contains("b.pack -> (content pack for z.core)", summary);
        Assert.Contains("Patch plan: 2 entries -> patch-plan.json", summary);
        Assert.Contains("Compile: not requested", summary);
        Assert.Contains("Files written:", summary);
        Assert.Contains("BakedModCatalog.g.cs", summary);
        Assert.Contains("BakedMods.csproj", summary);
        Assert.Contains("baked-catalog.json", summary);

        Assert.True(File.Exists(Path.Combine(output, "BakedModCatalog.g.cs")));
        Assert.True(File.Exists(Path.Combine(output, "BakedMods.csproj")));
        Assert.True(File.Exists(Path.Combine(output, "patch-plan.json")));
        Assert.True(File.Exists(Path.Combine(output, "baked-catalog.json")));
        Assert.True(File.Exists(jsonPath));

        using JsonDocument report = JsonDocument.Parse(File.ReadAllText(jsonPath));
        JsonElement root = report.RootElement;
        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.Equal(8, root.GetProperty("filesWritten").GetArrayLength());
        JsonElement manifest = root.GetProperty("manifest");
        Assert.Equal("stardewmapi-nx.baked-catalog/1", manifest.GetProperty("schema").GetString());
        Assert.Equal(3, manifest.GetProperty("mods").GetArrayLength());
        Assert.Equal("patch-plan.json", manifest.GetProperty("patchPlanPath").GetString());
        Assert.Equal(2, manifest.GetProperty("patchPlanEntryCount").GetInt32());
    }

    [Fact]
    public async Task Cli_GenerateWithCompile_Succeeds()
    {
        using var temp = new TempDirectory("cli-compile");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string output = temp.PathOf("out");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exitCode = await Program.RunAsync(
            [
                "generate",
                $"--mods={fixture.ModsRoot}",
                $"--output={output}",
                $"--smapi-dll={BakingTestData.StubSmapiPath}",
                "--project-name", "BakedModsCliTest",
                "--compile",
            ],
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());

        string summary = stdout.ToString();
        Assert.Contains("Baked catalog: succeeded", summary);
        Assert.Contains("Compile: succeeded ->", summary);
        Assert.Contains("BakedModsCliTest.dll", summary);
        Assert.True(File.Exists(Path.Combine(output, "bin", "Release", "net8.0", "BakedModsCliTest.dll")));
    }

    [Fact]
    public async Task Cli_MissingModRoot_ReturnsErrorExitCodeAndWritesFailureReport()
    {
        using var temp = new TempDirectory("cli-missing-root");
        string jsonPath = temp.PathOf("result.json");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exitCode = await Program.RunAsync(
            [
                "generate",
                "--mods", temp.PathOf("does-not-exist"),
                "--output", temp.PathOf("out"),
                "--json", jsonPath,
            ],
            stdout,
            stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("Baked catalog: failed", stdout.ToString());
        string errorText = stderr.ToString();
        Assert.Contains("error: MOD_DISCOVERY:", errorText);
        Assert.Contains("Mod root directory was not found", errorText);
        Assert.True(File.Exists(jsonPath));

        using JsonDocument report = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.False(report.RootElement.GetProperty("success").GetBoolean());
        JsonElement discoveryDiagnostic = report.RootElement
            .GetProperty("diagnostics")
            .EnumerateArray()
            .Single(diagnostic => diagnostic.GetProperty("code").GetString() == "MOD_DISCOVERY");
        Assert.Equal("Error", discoveryDiagnostic.GetProperty("severity").GetString());
    }

    [Fact]
    public async Task Cli_UsageErrors_ReturnExitCode2()
    {
        (string[] Args, int Expected)[] cases =
        [
            ([], 2),
            (["unknown-command"], 2),
            (["generate"], 2),
            (["generate", "--mods", "mods"], 2),
            (["generate", "--output", "out"], 2),
            (["generate", "--mods", "mods", "--output", "out", "--bogus"], 2),
            (["generate", "--mods", "mods", "--output", "out", "--smapi-dll"], 2),
            (["generate", "--mods", "mods", "--output", "out", "--game-dir"], 2),
            (["generate", "--mods", "mods", "--output", "out", "--monogame-dll"], 2),
            (["generate", "--mods", "mods", "--output", "out", "--search-dir"], 2),
            (["help"], 0),
            (["--help"], 0),
            (["generate", "--help"], 0),
        ];

        foreach ((string[] args, int expected) in cases)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(args, stdout, stderr);
            Assert.True(expected == exitCode, $"args=[{string.Join(" ", args)}] expected {expected}, got {exitCode}. stderr: {stderr}");
        }

        var usageErrorWriter = new StringWriter();
        int errorCode = await Program.RunAsync(["generate", "--mods", "mods"], new StringWriter(), usageErrorWriter);
        Assert.Equal(2, errorCode);
        Assert.Contains("error: generate requires --output <dir>.", usageErrorWriter.ToString());
    }

    [Fact]
    public async Task Cli_Generate_NoApiProxies_SkipsProxyFiles()
    {
        using var temp = new TempDirectory("cli-no-proxies");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.consumer", "FixtureModConsumer.dll");
        string output = temp.PathOf("out");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exitCode = await Program.RunAsync(
            [
                "generate",
                "--mods", modsRoot,
                "--output", output,
                "--smapi-dll", BakingTestData.StubSmapiPath,
                "--no-api-proxies",
            ],
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.False(File.Exists(Path.Combine(output, "GeneratedApiProxies.g.cs")));
        Assert.False(File.Exists(Path.Combine(output, "api-proxies.json")));
        Assert.DoesNotContain("API proxies:", stdout.ToString());
    }

    [Fact]
    public async Task Cli_Generate_ApiProxiesWithSearchDirectory_GeneratesProxyFilesAndSummary()
    {
        using var temp = new TempDirectory("cli-proxies");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.shared", "FixtureModSharedConsumer.dll");
        string smapiDirectory = temp.CreateDirectory("smapi");
        string smapiPath = Path.Combine(smapiDirectory, "StardewModdingAPI.dll");
        File.Copy(BakingTestData.StubSmapiPath, smapiPath, overwrite: true);
        string output = temp.PathOf("out");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exitCode = await Program.RunAsync(
            [
                "generate",
                "--mods", modsRoot,
                "--output", output,
                "--smapi-dll", smapiPath,
                "--api-proxies",
                "--search-dir", AppContext.BaseDirectory,
            ],
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        string summary = stdout.ToString();
        Assert.Contains("API proxies: 1 interface, 1 request -> GeneratedApiProxies.g.cs", summary);
        Assert.Contains("FixtureContracts.ISharedContractApi -> StardewMAPI.Nx.Baked.GeneratedApiProxy_FixtureContracts_ISharedContractApi (2 members)", summary);
        Assert.True(File.Exists(Path.Combine(output, "GeneratedApiProxies.g.cs")));
        Assert.True(File.Exists(Path.Combine(output, "api-proxies.json")));
        string projectXml = File.ReadAllText(Path.Combine(output, "BakedMods.csproj"));
        Assert.Contains("<Compile Include=\"GeneratedApiProxies.g.cs\" />", projectXml);
        Assert.Contains("<Reference Include=\"FixtureContracts\">", projectXml);
    }
}
