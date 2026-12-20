using System.Reflection;
using System.Runtime.Loader;
using FixtureConsumerMod;
using FixtureContracts;
using StardewModdingAPI;
using StardewModdingAPI.Hosting;
using Xunit;

namespace StardewMAPI.Nx.Proxies.Tests;

public sealed class RuntimeForwardingTests : IDisposable
{
    private static readonly Lazy<Task<LoadedProxyAssembly>> CompiledProxies = new(CompileAsync, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly List<string> _messages = [];
    private readonly LoadedProxyAssembly _assembly;
    private readonly IBakedProxyProvider _provider;

    public RuntimeForwardingTests()
    {
        this._assembly = CompiledProxies.Value.GetAwaiter().GetResult();
        BakedApiProxyRegistry.Clear();
        DiagnosticsSinkProperty(this._assembly).SetValue(null, new Action<string>(this._messages.Add));
        this._provider = (IBakedProxyProvider)Activator.CreateInstance(this._assembly.RegistryType)!;
        this._provider.RegisterInterfaceProxies();
    }

    public void Dispose()
    {
        DiagnosticsSinkProperty(this._assembly).SetValue(null, null);
        BakedApiProxyRegistry.Clear();
    }

    [Fact]
    public void RegisterInterfaceProxies_RegistersEveryRequestedInterface()
    {
        Assert.Equal(5, BakedApiProxyRegistry.Count);

        Assert.True(BakedApiProxyRegistry.TryCreate<IGenericModConfigMenuApi>(new FakeGmcmApi(), "consumer.mod", "spacechase0.GenericModConfigMenu", out IGenericModConfigMenuApi? gmcm));
        Assert.NotNull(gmcm);
        Assert.True(BakedApiProxyRegistry.TryCreate<IComplexApi>(new FakeComplexApi(), "fixture.consumer", "fixture.complex", out IComplexApi? complex));
        Assert.NotNull(complex);
        Assert.True(BakedApiProxyRegistry.TryCreate<IGenericApi<string>>(new FakeStringGenericApi(), "fixture.consumer", "fixture.generic", out IGenericApi<string>? generic));
        Assert.NotNull(generic);
        Assert.True(BakedApiProxyRegistry.TryCreate<IDefaultMemberApi>(new FakeDefaultMemberApi(), "fixture.consumer", "fixture.defaults", out IDefaultMemberApi? defaults));
        Assert.NotNull(defaults);
        Assert.True(BakedApiProxyRegistry.TryCreate<ISharedContractApi>(new FakeSharedContractApi(), "fixture.consumer", "fixture.shared", out ISharedContractApi? shared));
        Assert.NotNull(shared);

        Assert.False(BakedApiProxyRegistry.TryCreate<IDisposable>(new FakeGmcmApi(), "consumer.mod", "spacechase0.GenericModConfigMenu", out IDisposable? _));
    }

    [Fact]
    public void GmcmProxy_ForwardsMethodsAndOptionalParameterDefaults()
    {
        var fake = new FakeGmcmApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<IGenericModConfigMenuApi>(fake, "fixture.consumer", "spacechase0.GenericModConfigMenu", out IGenericModConfigMenuApi? api));
        var manifest = new FakeManifest("fixture.test", "Test Mod");

        bool resetCalled = false;
        bool saveCalled = false;
        Action reset = () => resetCalled = true;
        Action save = () => saveCalled = true;

        api!.Register(manifest, reset, save);
        var first = Assert.Single(fake.Registered);
        Assert.Same(manifest, first.Mod);
        Assert.Same(reset, first.Reset);
        Assert.Same(save, first.Save);
        Assert.False(first.TitleScreenOnly);
        first.Reset();
        first.Save();
        Assert.True(resetCalled);
        Assert.True(saveCalled);

        api.Register(manifest, reset, save, titleScreenOnly: true);
        Assert.True(fake.Registered[1].TitleScreenOnly);

        Func<bool> getValue = () => true;
        Action<bool> setValue = _ => { };
        Func<string> name = () => "Enable feature";
        api.AddBoolOption(manifest, getValue, setValue, name);
        var option = Assert.Single(fake.BoolOptions);
        Assert.Same(manifest, option.Mod);
        Assert.Same(getValue, option.GetValue);
        Assert.Same(setValue, option.SetValue);
        Assert.Same(name, option.Name);
        Assert.Null(option.Tooltip);
        Assert.Null(option.FieldId);

        Func<string> tooltip = () => "Tooltip text";
        api.AddBoolOption(manifest, getValue, setValue, name, tooltip, "enable-feature");
        var second = fake.BoolOptions[1];
        Assert.Same(tooltip, second.Tooltip);
        Assert.Equal("enable-feature", second.FieldId);

        Assert.Empty(this._messages);
    }

    [Fact]
    public void ComplexProxy_ForwardsMethodsArgumentsAndReturnValues()
    {
        var fake = new FakeComplexApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<IComplexApi>(fake, "fixture.consumer", "fixture.complex", out IComplexApi? api));

        Assert.Equal(3, api!.Add(1, 2));
        Assert.Equal("left!<null>", api.Concat("left"));
        Assert.Equal("left?<null>", api.Concat("left", "?"));
        Assert.Equal("left?#", api.Concat("left", "?", "#"));
        Assert.Equal("abc", api.Echo("abc"));
        Assert.Equal(42, api.Echo(42));
        Assert.Equal("hi-hi", api.Map("hi", text => text + "-" + text));

        Assert.Equal(["Add:1,2", "Concat", "Concat", "Concat", "Echo", "Echo", "Map"], fake.Calls);
        Assert.Empty(this._messages);
    }

    [Fact]
    public void ComplexProxy_ForwardsOutRefAndInParameters()
    {
        var fake = new FakeComplexApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<IComplexApi>(fake, "fixture.consumer", "fixture.complex", out IComplexApi? api));

        Assert.True(api!.TryParse("42", out int value));
        Assert.Equal(42, value);
        Assert.False(api.TryParse("abc", out int invalid));
        Assert.Equal(0, invalid);

        int counter = 10;
        api.Increment(ref counter, 5);
        Assert.Equal(15, counter);

        bool flag = true;
        api.Reshape(7, out string label, ref flag, 100);
        Assert.Equal("7:100", label);
        Assert.False(flag);

        Assert.Equal(["TryParse", "TryParse", "Increment", "Reshape"], fake.Calls);
        Assert.Empty(this._messages);
    }

    [Fact]
    public void ComplexProxy_ForwardsPropertiesIndexerAndInheritedMembers()
    {
        var fake = new FakeComplexApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<IComplexApi>(fake, "fixture.consumer", "fixture.complex", out IComplexApi? api));

        Assert.Equal("base-name", api!.BaseName);
        api.BaseCall();
        Assert.Contains("BaseCall", fake.Calls);

        Assert.Equal("complex-name", api.Name);
        Assert.Equal(5, api.Count);
        api.Count = 9;
        Assert.Equal(9, fake.Count);

        Assert.Equal("missing", api[3]);
        api[3] = "three";
        Assert.Equal("three", fake.Items[3]);
        Assert.Equal("three", api[3]);

        Assert.Empty(this._messages);
    }

    [Fact]
    public void ComplexProxy_ForwardsEvents()
    {
        var fake = new FakeComplexApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<IComplexApi>(fake, "fixture.consumer", "fixture.complex", out IComplexApi? api));

        var received = new List<string>();
        EventHandler<string> handler = (_, message) => received.Add(message);

        api!.Changed += handler;
        fake.RaiseChanged("first");
        api.Changed -= handler;
        fake.RaiseChanged("second");

        Assert.Equal(["first"], received);
        Assert.Empty(this._messages);
    }

    [Fact]
    public void GenericInterfaceProxy_ForwardsClosedGenericMembers()
    {
        var fake = new FakeStringGenericApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<IGenericApi<string>>(fake, "fixture.consumer", "fixture.generic", out IGenericApi<string>? api));

        Assert.Equal("hello", api!.Echo("hello"));
        Assert.Equal("unset", api.Value);
        api.Value = "set";
        Assert.Equal("set", fake.Stored);
        Assert.Equal(4, api.Convert<int>("abcd"));
        Assert.Empty(this._messages);
    }

    [Fact]
    public void DefaultInterfaceMember_IsInheritedAndPlainMethodsForward()
    {
        var fake = new FakeDefaultMemberApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<IDefaultMemberApi>(fake, "fixture.consumer", "fixture.defaults", out IDefaultMemberApi? api));

        Assert.Equal("default", api!.Describe());
        api.Ping();
        api.Ping();
        Assert.Equal(2, fake.PingCount);
        Assert.Empty(this._messages);
    }

    [Fact]
    public void SharedContractProxy_ForwardsMembers()
    {
        var fake = new FakeSharedContractApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<ISharedContractApi>(fake, "fixture.consumer", "fixture.shared", out ISharedContractApi? api));

        Assert.Equal("v5", api!.Describe(5));
        Assert.Equal(1, api.Value);
        api.Value = 12;
        Assert.Equal(12, fake.Value);
        Assert.Empty(this._messages);
    }

    [Fact]
    public void ProviderImplementingTheInterface_StillGetsWrappedByTheRegistryFactory()
    {
        var direct = new FakeSharedContractApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<ISharedContractApi>(direct, "fixture.consumer", "fixture.shared", out ISharedContractApi? proxy));
        Assert.NotNull(proxy);
        Assert.NotSame(direct, proxy);
        Assert.Equal("v7", proxy!.Describe(7));
    }

    [Fact]
    public void NullProvider_ReturnsDefaultsAndLogsDiagnostics()
    {
        Type proxyType = this._assembly.Assembly.GetType("StardewMAPI.Nx.Baked." + ProxyTestData.ComplexProxyClassName, throwOnError: true)!;
        ConstructorInfo constructor = proxyType.GetConstructor([typeof(object), typeof(string), typeof(string)])!;
        var api = (IComplexApi)constructor.Invoke([null, "fixture.consumer", "fixture.complex"]);

        Assert.Equal(0, api.Add(1, 2));
        Assert.Null(api.Concat("left"));
        Assert.False(api.TryParse("42", out int value));
        Assert.Equal(0, value);

        int counter = 10;
        api.Increment(ref counter, 5);
        Assert.Equal(10, counter);

        bool flag = true;
        api.Reshape(7, out string label, ref flag, 100);
        Assert.Null(label);
        Assert.True(flag);

        Assert.Null(api.Name);
        Assert.Null(api.BaseName);
        Assert.Equal(0, api.Count);
        api.Count = 3;
        Assert.Null(api[0]);
        api[0] = "x";
        api.Changed += (_, _) => { };
        api.Changed -= (_, _) => { };
        api.BaseCall();
        Assert.Null(api.Echo("x"));
        Assert.Equal(0, api.Echo(0));
        Assert.Null(api.Map("x", text => text + "!"));

        Assert.NotEmpty(this._messages);
        Assert.All(this._messages, message => Assert.Contains("no provider instance was supplied", message, StringComparison.Ordinal));
        Assert.Contains(this._messages, message => message.Contains("'Add'", StringComparison.Ordinal) && message.Contains("FixtureConsumerMod.IComplexApi", StringComparison.Ordinal));
        Assert.Contains(this._messages, message => message.Contains("'get_Name'", StringComparison.Ordinal));
        Assert.Contains(this._messages, message => message.Contains("'add_Changed'", StringComparison.Ordinal));
        Assert.Contains(this._messages, message => message.Contains("'Echo'", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingProviderMembers_ReturnDefaultsAndLogDiagnostics()
    {
        Assert.True(BakedApiProxyRegistry.TryCreate<IComplexApi>(new object(), "fixture.consumer", "fixture.complex", out IComplexApi? api));

        Assert.Equal(0, api!.Add(1, 2));
        Assert.Null(api.Name);
        Assert.Null(api.Concat("x"));
        Assert.False(api.TryParse("1", out int value));
        Assert.Equal(0, value);
        Assert.Equal(0, api.Echo(5));
        api.Changed += (_, _) => { };

        Assert.Contains(this._messages, message => message.Contains("System.Object", StringComparison.Ordinal) && message.Contains("'Add'", StringComparison.Ordinal) && message.Contains("no public instance member", StringComparison.Ordinal));
        Assert.Contains(this._messages, message => message.Contains("'get_Name'", StringComparison.Ordinal));
        Assert.Contains(this._messages, message => message.Contains("'add_Changed'", StringComparison.Ordinal));
    }

    [Fact]
    public void PartialProvider_ForwardsPresentMembersAndDefaultsMissingOnes()
    {
        var fake = new PartialComplexApi();
        Assert.True(BakedApiProxyRegistry.TryCreate<IComplexApi>(fake, "fixture.consumer", "fixture.complex", out IComplexApi? api));

        Assert.Equal(7, api!.Add(1, 2));
        Assert.Null(api.Name);
        Assert.Equal(0, api.Count);

        Assert.Contains(this._messages, message => message.Contains("'get_Name'", StringComparison.Ordinal));
        Assert.DoesNotContain(this._messages, message => message.Contains("'Add'", StringComparison.Ordinal));
    }

    [Fact]
    public void ProviderException_IsUnwrappedFromTargetInvocationException()
    {
        Assert.True(BakedApiProxyRegistry.TryCreate<IComplexApi>(new ThrowingApi(), "fixture.consumer", "fixture.complex", out IComplexApi? api));

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => api!.Add(1, 2));
        Assert.Equal("boom", exception.Message);
    }

    private static PropertyInfo DiagnosticsSinkProperty(LoadedProxyAssembly assembly)
        => assembly.DiagnosticsType.GetProperty("Sink", BindingFlags.Public | BindingFlags.Static)!;

    private static async Task<LoadedProxyAssembly> CompileAsync()
    {
        ApiProxyGenerationResult generated = ProxyTestData.GenerateConsumer();
        if (!generated.Success || generated.Source is null)
            throw new InvalidOperationException("Proxy generation failed: " + string.Join("; ", generated.Diagnostics));

        var temp = new TempDirectory("runtime");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => temp.Dispose();
        CompileOutcome outcome = await DotnetCompileHelper.CompileAsync(
            temp.PathOf("compile"),
            "RuntimeProxyAssembly",
            generated.Source,
            ProxyTestData.ConsumerCompileReferences());
        if (!outcome.Success || outcome.AssemblyPath is null)
            throw new InvalidOperationException("Generated proxies failed to compile:\n" + outcome.Output);

        Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(outcome.AssemblyPath);
        Type registryType = assembly.GetType("StardewMAPI.Nx.Baked.GeneratedApiProxyRegistry", throwOnError: true)!;
        Type diagnosticsType = assembly.GetType("StardewMAPI.Nx.Baked.GeneratedApiProxyDiagnostics", throwOnError: true)!;
        return new LoadedProxyAssembly(assembly, registryType, diagnosticsType, outcome.AssemblyPath);
    }

    private sealed record LoadedProxyAssembly(Assembly Assembly, Type RegistryType, Type DiagnosticsType, string AssemblyPath);

    public sealed class FakeManifest(string uniqueId, string name) : IManifest
    {
        public string UniqueID { get; } = uniqueId;

        public string Name { get; } = name;
    }

    public sealed class FakeGmcmApi
    {
        public List<(IManifest Mod, Action Reset, Action Save, bool TitleScreenOnly)> Registered { get; } = [];

        public List<(IManifest Mod, Func<bool> GetValue, Action<bool> SetValue, Func<string> Name, Func<string>? Tooltip, string? FieldId)> BoolOptions { get; } = [];

        public void Register(IManifest mod, Action reset, Action save, bool titleScreenOnly)
            => this.Registered.Add((mod, reset, save, titleScreenOnly));

        public void AddBoolOption(IManifest mod, Func<bool> getValue, Action<bool> setValue, Func<string> name, Func<string> tooltip, string fieldId)
            => this.BoolOptions.Add((mod, getValue, setValue, name, tooltip, fieldId));
    }

    public sealed class FakeComplexApi
    {
        public List<string> Calls { get; } = [];

        public string? BaseNameValue { get; set; } = "base-name";

        public string? NameValue { get; set; } = "complex-name";

        public int Count { get; set; } = 5;

        public Dictionary<int, string?> Items { get; } = [];

        public event EventHandler<string>? Changed;

        public int Add(int a, int b)
        {
            this.Calls.Add($"Add:{a},{b}");
            return a + b;
        }

        public string Concat(string left, string right, string suffix)
        {
            this.Calls.Add("Concat");
            return left + right + (suffix ?? "<null>");
        }

        public bool TryParse(string text, out int value)
        {
            this.Calls.Add("TryParse");
            return int.TryParse(text, out value);
        }

        public void Increment(ref int value, int delta)
        {
            this.Calls.Add("Increment");
            value += delta;
        }

        public void Reshape(int input, out string label, ref bool flag, in int seed)
        {
            this.Calls.Add("Reshape");
            label = input + ":" + seed;
            flag = !flag;
        }

        public string BaseName => this.BaseNameValue!;

        public void BaseCall() => this.Calls.Add("BaseCall");

        public string Name => this.NameValue!;

        public string this[int index]
        {
            get => this.Items.TryGetValue(index, out string? value) ? value! : "missing";
            set => this.Items[index] = value;
        }

        public T Echo<T>(T value)
        {
            this.Calls.Add("Echo");
            return value;
        }

        public TResult Map<TInput, TResult>(TInput input, Func<TInput, TResult> mapper)
        {
            this.Calls.Add("Map");
            return mapper(input);
        }

        public void RaiseChanged(string message) => this.Changed?.Invoke(this, message);
    }

    public sealed class FakeStringGenericApi
    {
        public string? Stored { get; set; }

        public string Echo(string value) => value;

        public string Value
        {
            get => this.Stored ?? "unset";
            set => this.Stored = value;
        }

        public TOut Convert<TOut>(string value) => (TOut)(object)value.Length;
    }

    public sealed class FakeDefaultMemberApi
    {
        public int PingCount { get; private set; }

        public void Ping() => this.PingCount++;
    }

    public sealed class FakeSharedContractApi
    {
        public int Value { get; set; } = 1;

        public string Describe(int value) => "v" + value;
    }

    public sealed class PartialComplexApi
    {
        public int Add(int a, int b) => 7;
    }

    public sealed class ThrowingApi
    {
        public int Add(int a, int b) => throw new InvalidOperationException("boom");
    }
}
