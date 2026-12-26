using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// Regression tests for <see cref="PatchForwarders"/>: forwarders for instance mod methods must be
/// static methods taking the declaring-type instance as parameter 0 and calling the instance method
/// with a matching <c>this</c>, and call sites rewritten to a forwarder must use <c>call</c> (a static
/// method cannot be called with <c>callvirt</c>).
/// </summary>
[TestFixture]
public sealed class PatchForwarderTests
{
    [TearDown]
    public void TearDown() => PatchForwarders.Reset();

    [Test]
    public void EnsureForwarder_InstanceMethod_GeneratesTypeValidStaticForwarder()
    {
        PatchForwarders.Reset();
        using AssemblyDefinition assembly = CreateModAssembly(out TypeDefinition holder, out MethodDefinition destroyCrop);

        MethodDefinition forwarder = PatchForwarders.EnsureForwarder(destroyCrop);

        Assert.That(forwarder.IsStatic, Is.True);
        Assert.That(forwarder.Parameters, Has.Count.EqualTo(2));
        Assert.That(forwarder.Parameters[0].Name, Is.EqualTo("this"));
        Assert.That(forwarder.Parameters[0].ParameterType.FullName, Is.EqualTo(holder.FullName));
        Assert.That(forwarder.Parameters[1].ParameterType.FullName, Is.EqualTo("System.Boolean"));
        Assert.That(forwarder.Body.Instructions.Select(i => i.OpCode.Code), Is.EqualTo(new[] { Code.Ldarg, Code.Ldarg, Code.Call, Code.Ret }));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(forwarder), Is.Empty);
        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(forwarder), Is.Empty);

        // A second call reuses the valid forwarder.
        Assert.That(PatchForwarders.EnsureForwarder(destroyCrop), Is.SameAs(forwarder));
        Assert.That(forwarder.DeclaringType!.Methods.Count(m => m.Name == forwarder.Name), Is.EqualTo(1));
    }

    [Test]
    public void EnsureForwarder_ReplacesStaleInstanceForwarderWithoutThisParameter()
    {
        PatchForwarders.Reset();
        using AssemblyDefinition assembly = CreateModAssembly(out _, out MethodDefinition destroyCrop);
        MethodDefinition first = PatchForwarders.EnsureForwarder(destroyCrop);
        string name = first.Name;
        TypeDefinition forwarderType = first.DeclaringType!;
        forwarderType.Methods.Remove(first);

        // Simulate a stale forwarder emitted by an older patcher: static, only the bool parameter,
        // body ldarg.0; call instance DestroyCrop(bool); ret (invalid IL).
        var stale = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, assembly.MainModule.TypeSystem.Void);
        stale.Parameters.Add(new ParameterDefinition(assembly.MainModule.TypeSystem.Boolean));
        ILProcessor staleIl = stale.Body.GetILProcessor();
        staleIl.Append(Instruction.Create(OpCodes.Ldarg_0));
        staleIl.Append(Instruction.Create(OpCodes.Call, destroyCrop));
        staleIl.Append(Instruction.Create(OpCodes.Ret));
        forwarderType.Methods.Add(stale);
        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(stale), Is.Not.Empty);

        MethodDefinition replacement = PatchForwarders.EnsureForwarder(destroyCrop);

        Assert.That(replacement, Is.Not.SameAs(stale));
        Assert.That(forwarderType.Methods.Count(m => m.Name == name), Is.EqualTo(1));
        Assert.That(replacement.Parameters, Has.Count.EqualTo(2));
        Assert.That(replacement.Parameters[0].ParameterType.FullName, Is.EqualTo("Fixture.ForwarderTarget"));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(replacement), Is.Empty);
        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(replacement), Is.Empty);
    }

    [Test]
    public void SanitizeForwarders_RemovesStaleForwardersAndKeepsValidOnes()
    {
        PatchForwarders.Reset();
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(
            Path.Combine(AppContext.BaseDirectory, "FixtureModTranspiler.dll"),
            new ReaderParameters { InMemory = true });
        MethodDefinition target = assembly.MainModule.GetType("FixtureModTranspiler.LinearReplacePatch")!.Methods.Single(m => m.Name == "Transpiler");
        MethodDefinition valid = PatchForwarders.EnsureForwarder(target);
        string validName = valid.Name;
        var stale = new MethodDefinition("F_7FFFFFFF", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, assembly.MainModule.TypeSystem.Void);
        stale.Body.GetILProcessor().Append(Instruction.Create(OpCodes.Ret));
        valid.DeclaringType!.Methods.Add(stale);

        PatchForwarders.Reset();
        Assert.That(PatchForwarders.SanitizeForwarders(assembly), Is.True);
        MethodDefinition[] remaining = valid.DeclaringType.Methods.ToArray();
        Assert.That(remaining.Select(m => m.Name), Is.EqualTo(new[] { validName }));
        Assert.That(remaining[0].Parameters.Count, Is.EqualTo(target.Parameters.Count));
    }

    [Test]
    public void RedirectNonPublicModCalls_InstanceCallvirt_BecomesStaticCallWithSameStack()
    {
        PatchForwarders.Reset();
        using AssemblyDefinition modAssembly = CreateModAssembly(out _, out _);
        using AssemblyDefinition targetAssembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("FixtureForwarderTarget", new Version(1, 0, 0, 0)),
            "FixtureForwarderTarget",
            ModuleKind.Dll);
        ModuleDefinition targetModule = targetAssembly.MainModule;
        TypeDefinition holder = modAssembly.MainModule.GetType("Fixture.ForwarderTarget")!;
        MethodDefinition destroyCrop = holder.Methods.Single(m => m.Name == "DestroyCrop");

        var callerType = new TypeDefinition("Fixture", "Caller", TypeAttributes.Public | TypeAttributes.Class, targetModule.TypeSystem.Object);
        targetModule.Types.Add(callerType);
        var caller = new MethodDefinition("Call", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, targetModule.TypeSystem.Void);
        caller.Parameters.Add(new ParameterDefinition(targetModule.ImportReference(holder)));
        ILProcessor il = caller.Body.GetILProcessor();
        il.Append(Instruction.Create(OpCodes.Ldarg_0));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Callvirt, targetModule.ImportReference(destroyCrop)));
        il.Append(Instruction.Create(OpCodes.Ret));
        callerType.Methods.Add(caller);

        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(caller), Is.Empty, "fixture call should be valid before rewriting");
        PatchForwarders.RedirectNonPublicModCalls(targetModule, [modAssembly]);

        Instruction call = caller.Body.Instructions.Single(i => i.OpCode.Code is Code.Call or Code.Callvirt);
        var target = (MethodReference)call.Operand;
        Assert.That(call.OpCode.Code, Is.EqualTo(Code.Call));
        Assert.That(target.Name, Is.EqualTo("F_" + destroyCrop.MetadataToken.ToInt32().ToString("X8", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(target.HasThis, Is.False);
        Assert.That(target.Parameters, Has.Count.EqualTo(2));
        Assert.That(target.Parameters[0].ParameterType.FullName, Is.EqualTo("Fixture.ForwarderTarget"));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(caller), Is.Empty);
        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(caller), Is.Empty);
    }

    private static AssemblyDefinition CreateModAssembly(out TypeDefinition holder, out MethodDefinition destroyCrop)
    {
        var assembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("FixtureForwarderMod", new Version(1, 0, 0, 0)),
            "FixtureForwarderMod",
            ModuleKind.Dll);
        ModuleDefinition module = assembly.MainModule;
        // Cecil creates an assembly without a corelib reference until types are imported; add the
        // standard object reference from the running runtime so metadata is complete enough.
        holder = new TypeDefinition("Fixture", "ForwarderTarget", TypeAttributes.NotPublic | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object);
        module.Types.Add(holder);
        destroyCrop = new MethodDefinition(
            "DestroyCrop",
            MethodAttributes.Assembly | MethodAttributes.HideBySig,
            module.TypeSystem.Void);
        destroyCrop.Parameters.Add(new ParameterDefinition("showAnimation", ParameterAttributes.None, module.TypeSystem.Boolean));
        ILProcessor il = destroyCrop.Body.GetILProcessor();
        il.Append(Instruction.Create(OpCodes.Ret));
        holder.Methods.Add(destroyCrop);
        return assembly;
    }
}
