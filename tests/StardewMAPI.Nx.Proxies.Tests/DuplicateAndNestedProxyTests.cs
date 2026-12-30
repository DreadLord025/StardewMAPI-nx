using System.Reflection;
using System.Runtime.Loader;
using FixtureNested;
using StardewMAPI.Nx.Proxies;
using StardewModdingAPI.Hosting;
using Xunit;

namespace StardewMAPI.Nx.Proxies.Tests;

public sealed class DuplicateAndNestedProxyTests : IDisposable
{
    private readonly List<string> _messages = [];

    public void Dispose()
    {
        BakedApiProxyRegistry.Clear();
    }

    [Fact]
    public void DuplicateInterfaceNames_GenerateAliasedProxyPerDeclaringAssembly()
    {
        ApiScanResult scan = ProxyTestData.ScanDuplicateConsumers();
        ApiProxyGenerationResult generated = ApiProxyGenerator.Generate(scan);

        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        Assert.Empty(scan.Report.Diagnostics);
        Assert.Equal(
            [("DuplicateConsumerA", "modasm_DuplicateConsumerA"), ("DuplicateConsumerB", "modasm_DuplicateConsumerB")],
            scan.Plan.AssemblyAliases.Select(alias => (alias.Assembly, alias.Alias)).ToArray());
        Assert.Equal(2, scan.Plan.Interfaces.Count);

        ApiProxyPlanEntry entryA = Assert.Single(scan.Plan.Interfaces, entry => entry.DeclaringAssembly == "DuplicateConsumerA");
        ApiProxyPlanEntry entryB = Assert.Single(scan.Plan.Interfaces, entry => entry.DeclaringAssembly == "DuplicateConsumerB");
        Assert.Equal("Duplicate.IApi", entryA.InterfaceFullName);
        Assert.Equal("Duplicate.IApi", entryB.InterfaceFullName);
        Assert.Equal("modasm_DuplicateConsumerA", entryA.DeclaringAssemblyAlias);
        Assert.Equal("modasm_DuplicateConsumerB", entryB.DeclaringAssemblyAlias);
        Assert.Equal("modasm_DuplicateConsumerA::Duplicate.IApi", entryA.InterfaceType);
        Assert.Equal("modasm_DuplicateConsumerB::Duplicate.IApi", entryB.InterfaceType);
        Assert.NotEqual(entryA.ProxyFullName, entryB.ProxyFullName);
        Assert.Contains(entryA.Members, member => member.Name == "Name" && member.DeclaringInterface == "modasm_DuplicateConsumerA::Duplicate.IBase");
        Assert.Contains(entryB.Members, member => member.Name == "Name" && member.DeclaringInterface == "modasm_DuplicateConsumerB::Duplicate.IBase");
        Assert.Contains(entryB.Members, member => member.Name == "Extra");
        Assert.DoesNotContain(entryA.Members, member => member.Name == "Extra");

        string source = generated.Source!;
        Assert.Contains("extern alias modasm_DuplicateConsumerA;", source, StringComparison.Ordinal);
        Assert.Contains("extern alias modasm_DuplicateConsumerB;", source, StringComparison.Ordinal);
        Assert.Contains("typeof(modasm_DuplicateConsumerA::Duplicate.IApi)", source, StringComparison.Ordinal);
        Assert.Contains("typeof(modasm_DuplicateConsumerB::Duplicate.IApi)", source, StringComparison.Ordinal);
        Assert.Contains("public sealed class " + entryA.ProxyClassName + " : modasm_DuplicateConsumerA::Duplicate.IApi", source, StringComparison.Ordinal);
        Assert.Contains("public sealed class " + entryB.ProxyClassName + " : modasm_DuplicateConsumerB::Duplicate.IApi", source, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(source, "BakedApiProxyRegistry.Register("));
    }

    [Fact]
    public async Task DuplicateInterfaceNames_RuntimeForwardsBothProviderCopies()
    {
        ApiScanResult scan = ProxyTestData.ScanDuplicateConsumers();
        ApiProxyGenerationResult generated = ApiProxyGenerator.Generate(scan);
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));

        var aliases = scan.Plan.AssemblyAliases.ToDictionary(alias => alias.Assembly, alias => alias.Alias, StringComparer.Ordinal);
        _ = await CompileAndRegisterAsync(
            generated.Source!,
            "DuplicateProxyAssembly",
            [ProxyTestData.StubSmapiPath, ProxyTestData.DuplicateConsumerAPath, ProxyTestData.DuplicateConsumerBPath],
            aliases);
        try
        {
            Assert.Equal(2, BakedApiProxyRegistry.Count);

            Type typeA = Assembly.Load("DuplicateConsumerA").GetType("Duplicate.IApi", throwOnError: true)!;
            Type typeB = Assembly.Load("DuplicateConsumerB").GetType("Duplicate.IApi", throwOnError: true)!;
            Assert.NotEqual(typeA, typeB);

            var fake = new FakeDuplicateProvider();
            object? proxyA = CreateProxy(typeA, fake);
            object? proxyB = CreateProxy(typeB, fake);
            Assert.NotNull(proxyA);
            Assert.NotNull(proxyB);
            Assert.NotEqual(proxyA!.GetType(), proxyB!.GetType());
            Assert.True(typeA.IsInstanceOfType(proxyA));
            Assert.False(typeB.IsInstanceOfType(proxyA));
            Assert.True(typeB.IsInstanceOfType(proxyB));
            Assert.False(typeA.IsInstanceOfType(proxyB));

            Assert.Equal(5, typeA.GetMethod("Add")!.Invoke(proxyA, [2, 3]));
            Assert.Equal("dup-base", GetPropertyValue(typeA, "Name", proxyA));
            Assert.Equal(5, typeB.GetMethod("Add")!.Invoke(proxyB, [2, 3]));
            Assert.Equal("v!", typeB.GetMethod("Extra")!.Invoke(proxyB, ["v"]));
            Assert.Equal("dup-base", GetPropertyValue(typeB, "Name", proxyB));
            Assert.Empty(this._messages);
        }
        finally
        {
            BakedApiProxyRegistry.Clear();
        }
    }

    [Fact]
    public void NestedInterfaceReturnsAndOuts_GenerateAdaptersAndConversions()
    {
        ApiScanResult scan = ProxyTestData.ScanNestedConsumer();
        ApiProxyGenerationResult generated = ApiProxyGenerator.Generate(scan);

        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        Assert.Empty(scan.Report.Diagnostics);
        Assert.Equal(2, scan.Plan.Interfaces.Count);

        ApiProxyPlanEntry api = Assert.Single(scan.Plan.Interfaces, entry => entry.InterfaceFullName == "FixtureNested.INestedApi");
        Assert.False(api.IsAdapter);
        ApiProxyPlanEntry adapter = Assert.Single(scan.Plan.Interfaces, entry => entry.InterfaceFullName == "FixtureNested.INestedResult");
        Assert.True(adapter.IsAdapter);
        Assert.Equal("NestedConsumer", adapter.DeclaringAssembly);
        Assert.Equal("global::FixtureNested.INestedResult", adapter.InterfaceType);
        Assert.Equal(["Compute", "Value"], adapter.Members.Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());

        ApiMemberPlan getResult = Assert.Single(api.Members, member => member.Name == "GetResult");
        Assert.Equal(ApiValueConversion.Interface, getResult.Conversion);
        Assert.Equal("global::FixtureNested.INestedResult", getResult.AdapterType);

        ApiMemberPlan tryGetResult = Assert.Single(api.Members, member => member.Name == "TryGetResult");
        Assert.Equal(ApiValueConversion.Interface, tryGetResult.Parameters[1].Conversion);
        Assert.Equal("global::FixtureNested.INestedResult", tryGetResult.Parameters[1].AdapterType);

        ApiMemberPlan current = Assert.Single(api.Members, member => member.Name == "Current");
        Assert.Equal(ApiValueConversion.Interface, current.Conversion);
        Assert.Equal("global::FixtureNested.INestedResult", current.AdapterType);

        ApiMemberPlan list = Assert.Single(api.Members, member => member.Name == "GetResultList");
        Assert.Equal(ApiValueConversion.List, list.Conversion);
        Assert.Equal("global::FixtureNested.INestedResult", list.AdapterType);

        ApiMemberPlan array = Assert.Single(api.Members, member => member.Name == "GetResultArray");
        Assert.Equal(ApiValueConversion.Array, array.Conversion);
        Assert.Equal("global::FixtureNested.INestedResult", array.AdapterType);

        string source = generated.Source!;
        Assert.Contains("ConvertInterface<global::FixtureNested.INestedResult>", source, StringComparison.Ordinal);
        Assert.Contains("ConvertList<global::FixtureNested.INestedResult>", source, StringComparison.Ordinal);
        Assert.Contains("ConvertArray<global::FixtureNested.INestedResult>", source, StringComparison.Ordinal);
        Assert.Contains("public sealed class " + adapter.ProxyClassName + " : global::FixtureNested.INestedResult", source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NestedInterfaceCollections_PreserveNullElementsAndLength()
    {
        ApiScanResult scan = ProxyTestData.ScanNestedConsumer();
        ApiProxyGenerationResult generated = ApiProxyGenerator.Generate(scan);
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));

        _ = await CompileAndRegisterAsync(
            generated.Source!,
            "NestedNullProxyAssembly",
            [ProxyTestData.StubSmapiPath, ProxyTestData.NestedConsumerPath],
            assemblyAliases: null);
        try
        {
            var fake = new NullElementNestedProvider();
            Assert.True(BakedApiProxyRegistry.TryCreate<INestedApi>(fake, "fixture.nested.consumer", "fixture.nested", out INestedApi? api));
            Assert.NotNull(api);

            IList<INestedResult> list = api!.GetResultList();
            Assert.Equal(3, list.Count);
            Assert.Null(list[0]);
            Assert.Equal("b", list[1]!.Value);
            Assert.Null(list[2]);

            INestedResult[] array = api.GetResultArray();
            Assert.Equal(3, array.Length);
            Assert.Null(array[0]);
            Assert.Equal("arr", array[1]!.Value);
            Assert.Null(array[2]);
        }
        finally
        {
            BakedApiProxyRegistry.Clear();
        }
    }

    [Fact]
    public async Task NestedInterfaceReturnsAndOuts_RuntimeAdaptsProviderValues()
    {
        ApiScanResult scan = ProxyTestData.ScanNestedConsumer();
        ApiProxyGenerationResult generated = ApiProxyGenerator.Generate(scan);
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));

        _ = await CompileAndRegisterAsync(
            generated.Source!,
            "NestedProxyAssembly",
            [ProxyTestData.StubSmapiPath, ProxyTestData.NestedConsumerPath],
            assemblyAliases: null);
        try
        {
            Assert.Equal(2, BakedApiProxyRegistry.Count);
            var fake = new FakeNestedProvider();
            Assert.True(BakedApiProxyRegistry.TryCreate<INestedApi>(fake, "fixture.nested.consumer", "fixture.nested", out INestedApi? api));
            Assert.NotNull(api);

            INestedResult result = api!.GetResult("x");
            Assert.Equal("x", result.Value);
            Assert.Equal(8, result.Compute(4));
            Assert.Equal("current", api.Current.Value);
            Assert.Equal(2, api.Current.Compute(1));

            Assert.True(api.TryGetResult("y", out INestedResult outResult));
            Assert.Equal("y!", outResult.Value);
            Assert.Equal(6, outResult.Compute(3));

            IList<INestedResult> list = api.GetResultList();
            Assert.Equal(["a", "b"], list.Select(item => item.Value).ToArray());
            Assert.Equal([2, 2], list.Select(item => item.Compute(1)).ToArray());

            INestedResult[] array = api.GetResultArray();
            INestedResult single = Assert.Single(array);
            Assert.Equal("arr", single.Value);
            Assert.Empty(this._messages);
        }
        finally
        {
            BakedApiProxyRegistry.Clear();
        }
    }

    private static object? GetPropertyValue(Type interfaceType, string propertyName, object target)
    {
        PropertyInfo property = interfaceType.GetInterfaces().Prepend(interfaceType)
            .SelectMany(type => type.GetProperties())
            .First(item => item.Name == propertyName);
        return property.GetValue(target);
    }

    private static object? CreateProxy(Type interfaceType, object provider)
    {
        MethodInfo tryCreate = typeof(BakedApiProxyRegistry).GetMethod(nameof(BakedApiProxyRegistry.TryCreate), BindingFlags.Public | BindingFlags.Static)!;
        object?[] arguments = [provider, "fixture.duplicate.consumer", "fixture.duplicate", null];
        bool created = (bool)tryCreate.MakeGenericMethod(interfaceType).Invoke(null, arguments)!;
        Assert.True(created);
        return arguments[3];
    }

    private async Task<CompiledProxies> CompileAndRegisterAsync(
        string source,
        string assemblyName,
        IReadOnlyList<string> references,
        IReadOnlyDictionary<string, string>? assemblyAliases)
    {
        var temp = new TempDirectory("proxies-extra");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => temp.Dispose();
        CompileOutcome outcome = await DotnetCompileHelper.CompileAsync(
            temp.PathOf("compile"),
            assemblyName,
            source,
            references,
            assemblyAliases: assemblyAliases);
        if (!outcome.Success || outcome.AssemblyPath is null)
            throw new InvalidOperationException("Generated proxies failed to compile:\n" + outcome.Output);

        Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(outcome.AssemblyPath);
        Type registryType = assembly.GetType("StardewMAPI.Nx.Baked.GeneratedApiProxyRegistry", throwOnError: true)!;
        Type diagnosticsType = assembly.GetType("StardewMAPI.Nx.Baked.GeneratedApiProxyDiagnostics", throwOnError: true)!;
        BakedApiProxyRegistry.Clear();
        diagnosticsType.GetProperty("Sink", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, new Action<string>(this._messages.Add));
        var provider = (IBakedProxyProvider)Activator.CreateInstance(registryType)!;
        provider.RegisterInterfaceProxies();
        return new CompiledProxies(assembly, provider, diagnosticsType);
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private sealed record CompiledProxies(Assembly Assembly, IBakedProxyProvider Provider, Type DiagnosticsType);

    public sealed class FakeDuplicateProvider
    {
        public string Name => "dup-base";

        public int Add(int a, int b) => a + b;

        public string Extra(string value) => value + "!";
    }

    public sealed class FakeNestedProvider
    {
        public ProviderResult GetResult(string name) => new(name);

        public ProviderResult Current => new("current");

        public bool TryGetResult(string name, out ProviderResult result)
        {
            result = new ProviderResult(name + "!");
            return true;
        }

        public List<ProviderResult> GetResultList() => [new("a"), new("b")];

        public ProviderResult[] GetResultArray() => [new("arr")];
    }

    public sealed class NullElementNestedProvider
    {
        public ProviderResult? GetResult(string name) => name.Length == 0 ? null : new(name);

        public ProviderResult? Current => null;

        public bool TryGetResult(string name, out ProviderResult? result)
        {
            result = null;
            return false;
        }

        public List<ProviderResult?> GetResultList() => [null, new("b"), null];

        public ProviderResult?[] GetResultArray() => [null, new("arr"), null];
    }

    public sealed class ProviderResult
    {
        public ProviderResult(string value)
        {
            this.Value = value;
        }

        public string Value { get; }

        public int Compute(int x) => x * 2;
    }
}
