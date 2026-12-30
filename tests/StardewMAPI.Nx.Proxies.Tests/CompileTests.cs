using System.Reflection;
using System.Runtime.Loader;
using Xunit;

namespace StardewMAPI.Nx.Proxies.Tests;

public sealed class CompileTests
{
    [Fact]
    public async Task GeneratedSource_CompilesAgainstStubContract_WithZeroWarnings()
    {
        using var temp = new TempDirectory("compile-stub");
        ApiProxyGenerationResult generated = ProxyTestData.GenerateConsumer();
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        Assert.NotNull(generated.Source);

        CompileOutcome outcome = await DotnetCompileHelper.CompileAsync(
            temp.PathOf("project"),
            "StubProxyCompile",
            generated.Source!,
            ProxyTestData.ConsumerCompileReferences());

        Assert.True(outcome.Success, outcome.Output);
        Assert.Equal(0, outcome.ExitCode);
        Assert.NotNull(outcome.AssemblyPath);
        Assert.True(File.Exists(outcome.AssemblyPath));
        // Locale-independent: the summary line "0 Warning(s)" contains the word
        // "warning", so look for an actual diagnostic code instead (e.g. CS0108).
        Assert.DoesNotMatch(@"\bwarning\s+[A-Za-z]{1,3}\d+", outcome.Output);

        Assembly loaded = AssemblyLoadContext.Default.LoadFromAssemblyPath(outcome.AssemblyPath!);
        Assert.NotNull(loaded.GetType("StardewMAPI.Nx.Baked.GeneratedApiProxyRegistry"));
        Assert.NotNull(loaded.GetType("StardewMAPI.Nx.Baked.GeneratedApiProxyDiagnostics"));
        Assert.NotNull(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.ComplexProxyClassName));
        Assert.NotNull(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.GmcmProxyClassName));
        Assert.NotNull(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.GenericStringProxyClassName));
        Assert.NotNull(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.DefaultMemberProxyClassName));
        Assert.NotNull(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.SharedContractProxyClassName));
    }

    [Fact]
    public async Task GeneratedProxy_ImplementsTheRequestedInterfaceTypes()
    {
        using var temp = new TempDirectory("compile-types");
        ApiProxyGenerationResult generated = ProxyTestData.GenerateConsumer();
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));

        CompileOutcome outcome = await DotnetCompileHelper.CompileAsync(
            temp.PathOf("project"),
            "StubProxyTypeCheck",
            generated.Source!,
            ProxyTestData.ConsumerCompileReferences());
        Assert.True(outcome.Success, outcome.Output);

        Assembly loaded = AssemblyLoadContext.Default.LoadFromAssemblyPath(outcome.AssemblyPath!);
        Assert.True(typeof(FixtureConsumerMod.IComplexApi).IsAssignableFrom(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.ComplexProxyClassName)));
        Assert.True(typeof(FixtureConsumerMod.IGenericModConfigMenuApi).IsAssignableFrom(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.GmcmProxyClassName)));
        Assert.True(typeof(FixtureConsumerMod.IGenericApi<string>).IsAssignableFrom(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.GenericStringProxyClassName)));
        Assert.True(typeof(FixtureConsumerMod.IDefaultMemberApi).IsAssignableFrom(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.DefaultMemberProxyClassName)));
        Assert.True(typeof(FixtureContracts.ISharedContractApi).IsAssignableFrom(loaded.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.SharedContractProxyClassName)));
    }

    [Fact]
    public async Task GeneratedRefReturnProperties_CompileAgainstUnsupportedShapeFixture()
    {
        using var temp = new TempDirectory("compile-ref-props");
        string path = Path.Combine(ProxyTestData.TestBinDirectory, "UnsupportedShapeMod.dll");
        ApiScanResult scan = ApiProxyScanner.Scan(
            [path],
            new ApiScanOptions { SearchDirectories = [ProxyTestData.TestBinDirectory] });
        Assert.False(scan.Report.Success);

        ApiProxyGenerationResult generated = ApiProxyGenerator.Generate(scan, allowPartial: true);
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        Assert.NotNull(generated.Source);
        Assert.Contains("ref int global::FixtureUnsupportedShapeMod.IRefReturnApi.Counter", generated.Source!, StringComparison.Ordinal);
        Assert.Contains("ref int global::FixtureUnsupportedShapeMod.IRefReturnApi.this[int", generated.Source!, StringComparison.Ordinal);

        CompileOutcome outcome = await DotnetCompileHelper.CompileAsync(
            temp.PathOf("project"),
            "RefPropertyProxyCompile",
            generated.Source!,
            [ProxyTestData.StubSmapiPath, path]);
        Assert.True(outcome.Success, outcome.Output);
        Assert.NotNull(outcome.AssemblyPath);
    }

    [Fact]
    public async Task GeneratedSource_CompilesAgainstRealNoJitSmapiDll()
    {
        string? smapiPath = ProxyTestData.TryFindRealNoJitSmapiPath();
        if (smapiPath is null)
            return;

        string smapiDirectory = Path.GetDirectoryName(smapiPath)!;
        ApiScanResult scan = ApiProxyScanner.Scan([smapiPath]);
        Assert.True(scan.Report.Success, string.Join("\n", scan.Report.Diagnostics));

        ApiProxyGenerationResult generated = ApiProxyGenerator.Generate(scan);
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        Assert.NotNull(generated.Source);

        using var temp = new TempDirectory("compile-real-smapi");
        CompileOutcome outcome = await DotnetCompileHelper.CompileAsync(
            temp.PathOf("project"),
            "RealSmapiProxyCompile",
            generated.Source!,
            [
                smapiPath,
                Path.Combine(smapiDirectory, "SMAPI.Toolkit.CoreInterfaces.dll"),
                Path.Combine(smapiDirectory, "SMAPI.Toolkit.dll"),
            ]);

        Assert.True(outcome.Success, outcome.Output);
        Assert.Equal(0, outcome.ExitCode);
        Assert.NotNull(outcome.AssemblyPath);
    }
}
