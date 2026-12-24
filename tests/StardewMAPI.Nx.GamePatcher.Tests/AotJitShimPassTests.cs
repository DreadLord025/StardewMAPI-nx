using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using Mono.Cecil;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.JitShim;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class AotJitShimPassTests
{
    private static readonly GamePatcherApplyOptions s_shimOptions = new() { PassIds = ["aot-jit-shim"] };

    private static string FixtureJitEmitPath => Path.Combine(AppContext.BaseDirectory, "FixtureJitEmit.dll");

    [Fact]
    public void ScanAndApply_FixtureJitEmit_RewritesDynamicMethodAndExpressionCompileToShim()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyJitEmitFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport scan = GamePatcher.Scan(input, s_shimOptions);
        Assert.Empty(scan.Errors);
        GamePatchResult scanPass = Assert.Single(scan.Passes);
        Assert.Equal("aot-jit-shim", scanPass.Id);
        Assert.Equal(GamePatchStatus.Available, scanPass.Status);

        GamePatchReport apply = GamePatcher.Apply(input, workspace.PathOf("out"), s_shimOptions);
        Assert.Empty(apply.Errors);
        Assert.Empty(apply.Warnings);
        GamePatchResult pass = Assert.Single(apply.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.NotEmpty(pass.Changes);
        Assert.NotNull(apply.Output);
        Assert.True(apply.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(apply.Output.AssemblyPath);
        string[] assemblyRefs = assembly.MainModule.AssemblyReferences.Select(reference => reference.Name).ToArray();
        Assert.Contains("StardewMAPI.Nx.JitShim", assemblyRefs);
        Assert.DoesNotContain(assembly.MainModule.GetTypeReferences(), type => type.FullName == "System.Reflection.Emit.DynamicMethod");
        Assert.DoesNotContain(assembly.MainModule.GetTypeReferences(), type => type.FullName == "System.Reflection.Emit.ILGenerator");
    }

    [Fact]
    public void Apply_FixtureJitEmit_Twice_SecondRunSkipsAlreadyPatched()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyJitEmitFixtureToGameDirectory();
        GamePatchReport first = GamePatcher.Apply(input, workspace.PathOf("out1"), s_shimOptions);
        Assert.Empty(first.Errors);

        GamePatchReport second = GamePatcher.Apply(first.Output!.AssemblyPath, workspace.PathOf("out2"), s_shimOptions);

        Assert.Empty(second.Errors);
        GamePatchResult pass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("already", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(first.Output.Sha256, second.Output!.Sha256);
    }

    [Fact]
    public void Rewritten_FixtureJitEmit_RunsThroughInterpreterShim()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyJitEmitFixtureToGameDirectory();
        GamePatchReport apply = GamePatcher.Apply(input, workspace.PathOf("out"), s_shimOptions);
        Assert.Empty(apply.Errors);
        string outputPath = apply.Output!.AssemblyPath;

        var context = new ShimTestLoadContext();
        try
        {
            Assembly assembly = context.LoadFromAssemblyPath(outputPath);
            Type holderType = assembly.GetType("FixtureJitEmit.Holder", throwOnError: true)!;
            Type counterType = assembly.GetType("FixtureJitEmit.Counter", throwOnError: true)!;
            Type factoryType = assembly.GetType("FixtureJitEmit.EmitFactory", throwOnError: true)!;
            const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            FieldInfo privateInt = holderType.GetField("_privateInt", AnyInstance)!;
            FieldInfo staticInt = holderType.GetField("s_staticInt", AnyStatic)!;
            FieldInfo staticText = holderType.GetField("s_staticText", AnyStatic)!;

            // Instance field getter/setter through DynamicMethod + CreateDelegate(typeof(Func<,>)).
            var createGetter = factoryType.GetMethod("CreateGetter", AnyStatic)!;
            MethodInfo intGetterMethod = createGetter.MakeGenericMethod(holderType, typeof(int));
            var getter = (Delegate)intGetterMethod.Invoke(null, [privateInt])!;
            object holder = Activator.CreateInstance(holderType)!;
            Assert.Equal(7, getter.DynamicInvoke(holder));

            var createSetter = factoryType.GetMethod("CreateSetter", AnyStatic)!;
            MethodInfo intSetterMethod = createSetter.MakeGenericMethod(holderType, typeof(int));
            var setter = (Delegate)intSetterMethod.Invoke(null, [privateInt])!;
            setter.DynamicInvoke(holder, 99);
            Assert.Equal(99, getter.DynamicInvoke(holder));

            // Static field getter/setter through CreateDelegate<T>().
            var createStaticGetter = factoryType.GetMethod("CreateStaticGetter", AnyStatic)!;
            var staticIntGetter = (Delegate)createStaticGetter.MakeGenericMethod(typeof(int)).Invoke(null, [staticInt])!;
            Assert.Equal(41, staticIntGetter.DynamicInvoke());
            var createStaticSetter = factoryType.GetMethod("CreateStaticSetter", AnyStatic)!;
            var staticIntSetter = (Delegate)createStaticSetter.MakeGenericMethod(typeof(int)).Invoke(null, [staticInt])!;
            staticIntSetter.DynamicInvoke(123);
            Assert.Equal(123, staticIntGetter.DynamicInvoke());

            var staticTextGetter = (Delegate)createStaticGetter.MakeGenericMethod(typeof(string)).Invoke(null, [staticText])!;
            Assert.Equal("seed", staticTextGetter.DynamicInvoke());
            var staticTextSetter = (Delegate)createStaticSetter.MakeGenericMethod(typeof(string)).Invoke(null, [staticText])!;
            staticTextSetter.DynamicInvoke("updated");
            Assert.Equal("updated", staticTextGetter.DynamicInvoke());

            // Locals + branches + labels.
            var createMax = factoryType.GetMethod("CreateMax", AnyStatic)!.Invoke(null, null)!;
            Assert.Equal(9, ((Delegate)createMax).DynamicInvoke(3, 9));
            Assert.Equal(10, ((Delegate)createMax).DynamicInvoke(10, 2));

            // Method call delegate with runtime delegate type (Expression.GetFuncType) and ref owner.
            var createFunc = factoryType.GetMethod("CreateFunc", AnyStatic)!;
            MethodInfo addMethod = holderType.GetMethod("Add", AnyInstance)!;
            var add = (Delegate)createFunc.Invoke(null, [addMethod, holderType, typeof(int), new Type[] { typeof(int), typeof(int) }])!;
            object freshHolder = Activator.CreateInstance(holderType)!;
            Assert.Equal(12, add.DynamicInvoke(freshHolder, 2, 3));

            // Value-type owner (ldarga.s 0) + value-type arguments/return.
            MethodInfo bumpMethod = counterType.GetMethod("Bump", AnyInstance)!;
            var bump = (Delegate)createFunc.Invoke(null, [bumpMethod, counterType, typeof(int), new Type[] { typeof(int) }])!;
            object counter = Activator.CreateInstance(counterType)!;
            Assert.Equal(5, bump.DynamicInvoke(counter, 5));

            // Expression.Compile rewrites: field getter/setter, struct-owner call, arithmetic.
            var expressionGetter = factoryType.GetMethod("ExpressionGetter", AnyStatic)!;
            var exprGetter = (Delegate)expressionGetter.MakeGenericMethod(holderType, typeof(int)).Invoke(null, [privateInt])!;
            object expressionHolder = Activator.CreateInstance(holderType)!;
            Assert.Equal(7, exprGetter.DynamicInvoke(expressionHolder));
            var expressionSetter = factoryType.GetMethod("ExpressionSetter", AnyStatic)!;
            var exprSetter = (Delegate)expressionSetter.MakeGenericMethod(holderType, typeof(int)).Invoke(null, [privateInt])!;
            exprSetter.DynamicInvoke(expressionHolder, 55);
            Assert.Equal(55, exprGetter.DynamicInvoke(expressionHolder));

            var structCall = (Delegate)factoryType.GetMethod("ExpressionStructCall", AnyStatic)!.Invoke(null, null)!;
            Assert.Equal(10, structCall.DynamicInvoke(counter, 10));

            var expressionAdd = factoryType.GetMethod("ExpressionAdd", AnyStatic)!;
            var addFour = (Delegate)expressionAdd.Invoke(null, [4])!;
            Assert.Equal(14, addFour.DynamicInvoke(10));

            // Ref parameter writeback through MethodInfo.Invoke override.
            var addCap = factoryType.GetMethod("AddCap", AnyStatic)!;
            var refArgs = new object[] { 5, 3 };
            Assert.Equal(8, addCap.Invoke(null, refArgs));
            Assert.Equal(8, refArgs[0]);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void ShimDynamicMethod_InterpretsByRefArgumentAndValueTypeOwner()
    {
        var addCap = new ShimDynamicMethod("AddCap", typeof(int), [typeof(int).MakeByRefType(), typeof(int)]);
        ShimILGenerator il = addCap.GetILGenerator();
        MethodInfo addCapTarget = typeof(FixtureJitEmit.EmitFactory).GetMethod(nameof(FixtureJitEmit.EmitFactory.AddCap))!;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, addCapTarget);
        il.Emit(OpCodes.Ret);
        var args = new object[] { 40, 2 };
        Assert.Equal(42, addCap.Invoke(null, BindingFlags.InvokeMethod, null, args, null));
        Assert.Equal(42, args[0]);

        var bump = new ShimDynamicMethod("Bump", typeof(int), [typeof(FixtureJitEmit.Counter), typeof(int)]);
        ShimILGenerator bumpIl = bump.GetILGenerator();
        MethodInfo bumpTarget = typeof(FixtureJitEmit.Counter).GetMethod(nameof(FixtureJitEmit.Counter.Bump))!;
        bumpIl.Emit(OpCodes.Ldarga_S, (byte)0);
        bumpIl.Emit(OpCodes.Ldarg_1);
        bumpIl.Emit(OpCodes.Call, bumpTarget);
        bumpIl.Emit(OpCodes.Ret);
        Func<FixtureJitEmit.Counter, int, int> bumpDelegate = Bindings.BindFunc<FixtureJitEmit.Counter, int, int>(bump);
        Assert.Equal(5, bumpDelegate(default, 5));
    }

    [Fact]
    public void Apply_NoSinkAssembly_IsSkipped()
    {
        using var workspace = new TestWorkspace();
        string directory = workspace.PathOf("game");
        Directory.CreateDirectory(directory);
        string input = Path.Combine(directory, "StardewMAPI.Nx.ModContent.dll");
        File.Copy(TestWorkspace.ModContentImagesFixtureAssemblyPath, input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), s_shimOptions);

        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report, "aot-jit-shim");
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Equal(TestWorkspace.Sha256OfFile(input), report.Output!.Sha256);
    }

    private sealed class ShimTestLoadContext : AssemblyLoadContext
    {
        public ShimTestLoadContext()
            : base("JitShimFixtureTest", isCollectible: true)
        {
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name == "StardewMAPI.Nx.JitShim")
            {
                string path = Path.Combine(AppContext.BaseDirectory, "StardewMAPI.Nx.JitShim.dll");
                return LoadFromAssemblyPath(path);
            }

            return null;
        }
    }
}
