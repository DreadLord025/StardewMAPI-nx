using System.Reflection;
using Mono.Cecil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class NewtonsoftPassTests
{
    [Fact]
    public void Scan_NewtonsoftFixture_ReportsOnlyNewtonsoftPassAvailable()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        string hashBefore = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Scan(input);

        Assert.Empty(report.Errors);
        Assert.Equal("Newtonsoft.Json", report.Game!.AssemblyName);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal("disable-newtonsoft-dynamic-delegates", pass.Id);
        Assert.Equal(GamePatchStatus.Available, pass.Status);
        Assert.Equal(5, pass.Changes.Count);
        Assert.Contains(pass.Changes, change => change.Method == "Newtonsoft.Json.Serialization.JsonTypeReflector::get_ReflectionDelegateFactory()");
        Assert.Contains(pass.Changes, change => change.Method == "Newtonsoft.Json.Serialization.JsonTypeReflector::get_DynamicCodeGeneration()");
        Assert.Contains(pass.Changes, change => change.Method.StartsWith("Newtonsoft.Json.Serialization.DefaultContractResolver::CreateMemberValueProvider(", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method == "Newtonsoft.Json.Serialization.ExpressionValueProvider::GetValue(System.Object)");
        Assert.Contains(pass.Changes, change => change.Method == "Newtonsoft.Json.Serialization.ExpressionValueProvider::SetValue(System.Object, System.Object)");
        Assert.Equal(hashBefore, TestWorkspace.Sha256OfFile(input));
    }

    [Fact]
    public void Apply_NewtonsoftFixture_PatchesFactoryProviderAndValueProviders()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"));

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(5, pass.Changes.Count);
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        string outputPath = report.Output.AssemblyPath;
        IReadOnlyList<string> getterBody = TestAssert.ReadMethodBody(outputPath, "Newtonsoft.Json.Serialization.JsonTypeReflector", "get_ReflectionDelegateFactory", 0);
        Assert.Equal(2, getterBody.Count);
        Assert.Contains("LateBoundReflectionDelegateFactory::get_Instance", getterBody[0], StringComparison.Ordinal);
        Assert.Equal("ret", getterBody[1]);
        Assert.Equal(
            ["ldc.i4.0", "ret"],
            TestAssert.ReadMethodBody(outputPath, "Newtonsoft.Json.Serialization.JsonTypeReflector", "get_DynamicCodeGeneration", 0).ToArray());

        IReadOnlyList<string> providerBody = TestAssert.ReadMethodBody(outputPath, "Newtonsoft.Json.Serialization.DefaultContractResolver", "CreateMemberValueProvider", 1);
        Assert.DoesNotContain(providerBody, line => line.Contains("DynamicValueProvider", StringComparison.Ordinal));
        Assert.DoesNotContain(providerBody, line => line.Contains("ExpressionValueProvider", StringComparison.Ordinal));
        Assert.Contains(providerBody, line => line.Contains("ReflectionValueProvider::.ctor", StringComparison.Ordinal));

        foreach (string methodName in new[] { "GetValue", "SetValue" })
        {
            int parameterCount = methodName == "GetValue" ? 1 : 2;
            IReadOnlyList<string> body = TestAssert.ReadMethodBody(outputPath, "Newtonsoft.Json.Serialization.ExpressionValueProvider", methodName, parameterCount);
            Assert.DoesNotContain(body, line => line.Contains("ExpressionReflectionDelegateFactory", StringComparison.Ordinal));
            Assert.Contains(body, line => line.Contains("LateBoundReflectionDelegateFactory::get_Instance", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Apply_NewtonsoftFixture_Twice_SecondRunSkipsAlreadyPatchedAndCopiesBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        GamePatchReport first = GamePatcher.Apply(input, workspace.PathOf("out1"));
        Assert.Empty(first.Errors);

        GamePatchReport second = GamePatcher.Apply(first.Output!.AssemblyPath, workspace.PathOf("out2"));

        Assert.Empty(second.Errors);
        GamePatchResult pass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("already patched", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.NotNull(second.Output);
        Assert.Equal(first.Output.Sha256, second.Output!.Sha256);
        Assert.Equal(TestWorkspace.Sha256OfFile(first.Output.AssemblyPath), TestWorkspace.Sha256OfFile(second.Output.AssemblyPath));
    }

    [Fact]
    public void ScanAndApply_NewtonsoftFixture_NetStandardShape_IsSupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        FixtureMutations.MutateNewtonsoftToNetStandardShape(input);

        GamePatchReport scan = GamePatcher.Scan(input);
        Assert.Empty(scan.Errors);
        GamePatchResult scanPass = Assert.Single(scan.Passes);
        Assert.Equal(GamePatchStatus.Available, scanPass.Status);
        Assert.Equal(5, scanPass.Changes.Count);

        GamePatchReport apply = GamePatcher.Apply(input, workspace.PathOf("out"));
        Assert.Empty(apply.Errors);
        GamePatchResult pass = Assert.Single(apply.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.True(apply.Output!.Verified);

        IReadOnlyList<string> getterBody = TestAssert.ReadMethodBody(apply.Output.AssemblyPath, "Newtonsoft.Json.Serialization.JsonTypeReflector", "get_ReflectionDelegateFactory", 0);
        Assert.Equal(2, getterBody.Count);
        Assert.Contains("LateBoundReflectionDelegateFactory::get_Instance", getterBody[0], StringComparison.Ordinal);
        IReadOnlyList<string> providerBody = TestAssert.ReadMethodBody(apply.Output.AssemblyPath, "Newtonsoft.Json.Serialization.DefaultContractResolver", "CreateMemberValueProvider", 1);
        Assert.DoesNotContain(providerBody, line => line.Contains("ExpressionValueProvider", StringComparison.Ordinal));
        Assert.Contains(providerBody, line => line.Contains("ReflectionValueProvider::.ctor", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_NewtonsoftFixture_RemovedReflector_ReportsSkipped()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        FixtureMutations.RemoveJsonTypeReflector(input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"));

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("not found", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("JsonTypeReflector", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
    }

    [Fact]
    public void Apply_NewtonsoftFixture_UnexpectedGetterShape_ReportsUnsupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        FixtureMutations.InsertNopIntoNewtonsoftGetter(input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"));

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("unexpected shape", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
    }

    [Fact]
    public void OriginalNewtonsoftFixture_UsesDynamicFactoryAndCompilesExpressions()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        using PatchedAssembly fixture = PatchedAssembly.Load(input);

        string factoryType = GetFactoryTypeName(fixture);
        Assert.Equal("Newtonsoft.Json.Utilities.DynamicReflectionDelegateFactory", factoryType);
        Assert.Equal("Newtonsoft.Json.Serialization.DynamicValueProvider", GetValueProviderTypeName(fixture));

        RoundTrip(fixture);

        Assert.True(fixture.GetStaticInt("Newtonsoft.Json.Utilities.ExpressionReflectionDelegateFactory", "CompileCalls") > 0);
        Assert.True(fixture.GetStaticInt("Newtonsoft.Json.Utilities.DynamicReflectionDelegateFactory", "CreateCalls") > 0);
    }

    [Fact]
    public void Patched_Newtonsoft_Net6Shape_RoundTripsWithoutExpressionCompile()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"));
        Assert.Empty(report.Errors);
        using PatchedAssembly patched = PatchedAssembly.Load(report.Output!.AssemblyPath);

        Assert.Equal("Newtonsoft.Json.Utilities.LateBoundReflectionDelegateFactory", GetFactoryTypeName(patched));
        Assert.Equal("Newtonsoft.Json.Serialization.ReflectionValueProvider", GetValueProviderTypeName(patched));

        RoundTrip(patched);

        Assert.Equal(0, patched.GetStaticInt("Newtonsoft.Json.Utilities.ExpressionReflectionDelegateFactory", "CompileCalls"));
        Assert.Equal(0, patched.GetStaticInt("Newtonsoft.Json.Utilities.DynamicReflectionDelegateFactory", "CreateCalls"));
        Assert.Equal(0, patched.GetStaticInt("Newtonsoft.Json.Serialization.ExpressionValueProvider", "CreateCalls"));
        Assert.Equal(0, patched.GetStaticInt("Newtonsoft.Json.Serialization.DynamicValueProvider", "CreateCalls"));
        Assert.True(patched.GetStaticInt("Newtonsoft.Json.Utilities.LateBoundReflectionDelegateFactory", "CreateCalls") > 0);

        // Direct use of ExpressionValueProvider is also redirected to the late-bound factory.
        Type expressionProvider = patched.Type("Newtonsoft.Json.Serialization.ExpressionValueProvider");
        Type configType = patched.Type("Newtonsoft.Json.SampleConfig");
        PropertyInfo nameProperty = configType.GetProperty("Name")!;
        object provider = Activator.CreateInstance(expressionProvider, [nameProperty])!;
        object config = Activator.CreateInstance(configType)!;
        patched.Invoke(provider, "SetValue", config, "direct");
        Assert.Equal("direct", nameProperty.GetValue(config));
        Assert.Equal("direct", patched.Invoke(provider, "GetValue", config));
        Assert.Equal(0, patched.GetStaticInt("Newtonsoft.Json.Utilities.ExpressionReflectionDelegateFactory", "CompileCalls"));
    }

    [Fact]
    public void Patched_Newtonsoft_NetStandardShape_RoundTripsWithoutExpressionCompile()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        FixtureMutations.MutateNewtonsoftToNetStandardShape(input);
        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"));
        Assert.Empty(report.Errors);
        using PatchedAssembly patched = PatchedAssembly.Load(report.Output!.AssemblyPath);

        Assert.Equal("Newtonsoft.Json.Utilities.LateBoundReflectionDelegateFactory", GetFactoryTypeName(patched));
        Assert.Equal("Newtonsoft.Json.Serialization.ReflectionValueProvider", GetValueProviderTypeName(patched));

        RoundTrip(patched);

        Assert.Equal(0, patched.GetStaticInt("Newtonsoft.Json.Utilities.ExpressionReflectionDelegateFactory", "CompileCalls"));
        Assert.Equal(0, patched.GetStaticInt("Newtonsoft.Json.Utilities.DynamicReflectionDelegateFactory", "CreateCalls"));
        Assert.Equal(0, patched.GetStaticInt("Newtonsoft.Json.Serialization.ExpressionValueProvider", "CreateCalls"));
        Assert.True(patched.GetStaticInt("Newtonsoft.Json.Utilities.LateBoundReflectionDelegateFactory", "CreateCalls") > 0);
    }

    private static string GetFactoryTypeName(PatchedAssembly assembly)
    {
        Type reflector = assembly.Type("Newtonsoft.Json.Serialization.JsonTypeReflector");
        PropertyInfo property = reflector.GetProperty("ReflectionDelegateFactory", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
        object? factory = property.GetValue(null);
        Assert.NotNull(factory);
        return factory!.GetType().FullName!;
    }

    private static string GetValueProviderTypeName(PatchedAssembly assembly)
    {
        Type configType = assembly.Type("Newtonsoft.Json.SampleConfig");
        PropertyInfo nameProperty = configType.GetProperty("Name")!;
        object resolver = assembly.CreateInstance("Newtonsoft.Json.Serialization.DefaultContractResolver");
        object? provider = assembly.Invoke(resolver, "GetValueProvider", nameProperty);
        Assert.NotNull(provider);
        return provider!.GetType().FullName!;
    }

    private static void RoundTrip(PatchedAssembly assembly)
    {
        Type configType = assembly.Type("Newtonsoft.Json.SampleConfig");
        object config = assembly.CreateInstance("Newtonsoft.Json.SampleConfig");
        configType.GetProperty("Name")!.SetValue(config, "Farmer \"May\" \\ Jr");
        configType.GetProperty("Count")!.SetValue(config, 42);
        configType.GetProperty("Enabled")!.SetValue(config, true);

        object serializer = assembly.CreateInstance("Newtonsoft.Json.TinySerializer");
        object? json = assembly.Invoke(serializer, "Serialize", config);
        string text = Assert.IsType<string>(json);
        Assert.Equal("{\"Name\":\"Farmer \\\"May\\\" \\\\ Jr\",\"Count\":42,\"Enabled\":true}", text);

        MethodInfo deserialize = serializer.GetType().GetMethod("Deserialize")!;
        MethodInfo closed = deserialize.MakeGenericMethod(configType);
        object roundTripped = closed.Invoke(serializer, [text])!;
        Assert.NotSame(config, roundTripped);
        Assert.Equal("Farmer \"May\" \\ Jr", configType.GetProperty("Name")!.GetValue(roundTripped));
        Assert.Equal(42, configType.GetProperty("Count")!.GetValue(roundTripped));
        Assert.Equal(true, configType.GetProperty("Enabled")!.GetValue(roundTripped));
    }
}
