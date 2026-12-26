using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// Unit tests for the transpiler result importer (<see cref="TranspilerIlImporter"/>) and the Cecil-side
/// operand resolver (<see cref="CecilTypeResolver"/>): opcode/operand mapping, labels and branch
/// widening, new locals, ExceptionBlock -> ExceptionHandler rebuilding, validation and rollback.
/// </summary>
[TestFixture]
public sealed class TranspilerImporterTests
{
    [Test]
    public void Import_LinearReplacement_Executes()
    {
        using var target = LoadTarget("Scale");
        var result = Result(
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Ldc_I4, Int32(10)),
            Op(OpCodes.Mul),
            Op(OpCodes.Ret));

        TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);
        Assert.That(import.Success, Is.True, import.Error);
        Assert.That(import.Instructions, Is.EqualTo(4));
        Assert.That(target.Method.Body.Instructions.Select(i => i.OpCode.Code), Is.EqualTo(new[] { Code.Ldarg_1, Code.Ldc_I4, Code.Mul, Code.Ret }));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(target.Method), Is.Empty);

        Assert.That(Execute<int>(target.Assembly, "Scale", 3), Is.EqualTo(30));
    }

    [Test]
    public void Import_RoundTripsOwnBodyWithTryFinally()
    {
        using var target = LoadTarget("WithTryFinally");
        int originalHandlerCount = target.Method.Body.ExceptionHandlers.Count;
        Assert.That(originalHandlerCount, Is.EqualTo(1));

        TranspilerResult result = CecilBodyToResult(target.Method);
        TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);

        Assert.That(import.Success, Is.True, import.Error);
        Assert.That(import.ExceptionHandlers, Is.EqualTo(1));
        var handler = target.Method.Body.ExceptionHandlers.Single();
        Assert.That(handler.HandlerType, Is.EqualTo(ExceptionHandlerType.Finally));
        Assert.That(target.Method.Body.Instructions.IndexOf(handler.TryStart), Is.EqualTo(2));
        Assert.That(target.Method.Body.Instructions.IndexOf(handler.TryEnd!), Is.EqualTo(17));
        Assert.That(target.Method.Body.Instructions.IndexOf(handler.HandlerStart), Is.EqualTo(17));
        Assert.That(target.Method.Body.Instructions.IndexOf(handler.HandlerEnd!), Is.EqualTo(24));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(target.Method), Is.Empty);

        Assert.That(Execute<int>(target.Assembly, "WithTryFinally", 4), Is.EqualTo(7));
    }

    [Test]
    public void Import_RebuildsMultipleCatchesAndFinallyClauses()
    {
        using var target = LoadTarget("AddBonus");

        // try { return x; } catch (InvalidOperationException) { return -1; } catch (Exception) { return 42; } finally { }
        // followed by `return x + 10` (the shared leave target).
        TranspilerBlock beginTry = new() { Type = "BeginExceptionBlock" };
        TranspilerBlock beginCatch1 = new() { Type = "BeginCatchBlock", CatchType = "System.InvalidOperationException", CatchAssembly = "System.Private.CoreLib" };
        TranspilerBlock beginCatch2 = new() { Type = "BeginCatchBlock", CatchType = "System.Exception", CatchAssembly = "System.Private.CoreLib" };
        TranspilerBlock beginFinally = new() { Type = "BeginFinallyBlock" };
        TranspilerBlock endBlock = new() { Type = "EndExceptionBlock" };

        var result = Result(
            Op(OpCodes.Nop, blocks: [beginTry]),                    // 0
            Op(OpCodes.Ldarg_1),                                     // 1
            Op(OpCodes.Leave, Label(1)),                             // 2
            Op(OpCodes.Nop, blocks: [beginCatch1]),                  // 3
            Op(OpCodes.Pop),                                         // 4
            Op(OpCodes.Leave, Label(1)),                             // 5
            Op(OpCodes.Nop, blocks: [beginCatch2]),                  // 6
            Op(OpCodes.Pop),                                         // 7
            Op(OpCodes.Leave, Label(1)),                             // 8
            Op(OpCodes.Nop, blocks: [beginFinally]),                 // 9
            Op(OpCodes.Endfinally, blocks: [endBlock]),              // 10
            Op(OpCodes.Ldarg_1, labels: [1]),                        // 11
            Op(OpCodes.Ldc_I4_S, Int32(10)),                         // 12
            Op(OpCodes.Add),                                         // 13
            Op(OpCodes.Ret));                                        // 14

        TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);
        Assert.That(import.Success, Is.True, import.Error);
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(target.Method), Is.Empty);

        var handlers = target.Method.Body.ExceptionHandlers;
        Assert.That(handlers, Has.Count.EqualTo(3));
        Assert.That(handlers[0].HandlerType, Is.EqualTo(ExceptionHandlerType.Catch));
        Assert.That(handlers[0].CatchType?.FullName, Is.EqualTo("System.InvalidOperationException"));
        Assert.That(handlers[1].HandlerType, Is.EqualTo(ExceptionHandlerType.Catch));
        Assert.That(handlers[1].CatchType?.FullName, Is.EqualTo("System.Exception"));
        Assert.That(handlers[2].HandlerType, Is.EqualTo(ExceptionHandlerType.Finally));

        var index = IndexOf(target.Method);
        foreach (var catchHandler in handlers.Take(2))
        {
            // Both catch clauses share the try region [0..3): TryEnd is the first handler start.
            Assert.That(index[catchHandler.TryStart], Is.EqualTo(0));
            Assert.That(index[catchHandler.TryEnd!], Is.EqualTo(3));
        }

        Assert.That(index[handlers[0].HandlerStart], Is.EqualTo(3));
        Assert.That(index[handlers[0].HandlerEnd!], Is.EqualTo(6));
        Assert.That(index[handlers[1].HandlerStart], Is.EqualTo(6));
        Assert.That(index[handlers[1].HandlerEnd!], Is.EqualTo(9));

        // The finally clause protects the try and both catch handlers, so its TryEnd is its own handler start.
        Assert.That(index[handlers[2].TryStart], Is.EqualTo(0));
        Assert.That(index[handlers[2].TryEnd!], Is.EqualTo(9));
        Assert.That(index[handlers[2].HandlerStart], Is.EqualTo(9));
        Assert.That(index[handlers[2].HandlerEnd!], Is.EqualTo(11));

        // The leave at #2 was widened to the long form and targets the labelled instruction (#11).
        var leave = target.Method.Body.Instructions[2];
        Assert.That(leave.OpCode.Code, Is.EqualTo(Code.Leave));
        Assert.That(leave.Operand, Is.SameAs(target.Method.Body.Instructions[11]));

        Assert.That(Execute<int>(target.Assembly, "AddBonus", 3), Is.EqualTo(13));
    }

    [Test]
    public void Import_MapsArgumentsLocalsAndWidensShortBranches()
    {
        using var target = LoadTarget("AddWithBranch");
        Assert.That(target.Method.Body.Variables, Is.Empty);

        // if (b > 0) return b; return -1;  (arg slot 2 = parameter b, new local V_0)
        var result = Result(
            Op(OpCodes.Ldarg_S, Arg(2)),                            // 0 -> Parameters[1]
            Op(OpCodes.Stloc, Local(0, "System.Int32", "System.Private.CoreLib")),
            Op(OpCodes.Ldloc, Local(0, "System.Int32", "System.Private.CoreLib")),
            Op(OpCodes.Ldc_I4_0),
            Op(OpCodes.Ble_S, Label(7)),                            // widened to Ble (long form)
            Op(OpCodes.Ldloc, Local(0, "System.Int32", "System.Private.CoreLib")),
            Op(OpCodes.Ret),
            Op(OpCodes.Ldc_I4_M1, labels: [7]),
            Op(OpCodes.Ret));

        TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);
        Assert.That(import.Success, Is.True, import.Error);
        Assert.That(import.NewLocals, Is.EqualTo(1));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(target.Method), Is.Empty);

        Assert.That(target.Method.Body.Variables, Has.Count.EqualTo(1));
        Assert.That(target.Method.Body.Variables[0].VariableType.FullName, Is.EqualTo("System.Int32"));
        Assert.That(target.Method.Body.Instructions[0].Operand, Is.SameAs(target.Method.Parameters[1]));

        var branch = target.Method.Body.Instructions[4];
        Assert.That(branch.OpCode.Code, Is.EqualTo(Code.Ble));
        Assert.That(branch.Operand, Is.SameAs(target.Method.Body.Instructions[7]));

        Assert.That(Execute<int>(target.Assembly, "AddWithBranch", 1, 5), Is.EqualTo(5));
        Assert.That(Execute<int>(target.Assembly, "AddWithBranch", 1, 0), Is.EqualTo(-1));
        Assert.That(Execute<int>(target.Assembly, "AddWithBranch", 0, 7), Is.EqualTo(7));
    }

    [Test]
    public void Import_MapsThisArgument()
    {
        using var target = LoadTarget("AddBonus");

        // ldarg this; pop; ldarg.1; ldc.i4.1; add; ret
        var result = Result(
            Op(OpCodes.Ldarg_S, Arg(0)),
            Op(OpCodes.Pop),
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Ldc_I4_1),
            Op(OpCodes.Add),
            Op(OpCodes.Ret));

        TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);
        Assert.That(import.Success, Is.True, import.Error);
        Assert.That(target.Method.Body.Instructions[0].Operand, Is.SameAs(target.Method.Body.ThisParameter));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(target.Method), Is.Empty);
        Assert.That(Execute<int>(target.Assembly, "AddBonus", 3), Is.EqualTo(4));
    }

    [Test]
    public void Import_IntTimesFloat_InsertsConversionAndExecutes()
    {
        using var target = LoadTarget("IntTimesFloat");
        var result = Result(
            Op(OpCodes.Ldarg_1),   // int32 value
            Op(OpCodes.Ldarg_2),   // float32 scale
            Op(OpCodes.Mul),
            Op(OpCodes.Ret));

        TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);

        Assert.That(import.Success, Is.True, import.Error);
        Assert.That(import.RepairedConversions, Is.EqualTo(1));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(target.Method), Is.Empty);
        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(target.Method), Is.Empty);
        Assert.That(target.Method.Body.Instructions.Select(i => i.OpCode.Code), Does.Contain(Code.Conv_R4));
        Assert.That(Execute<float>(target.Assembly, "IntTimesFloat", 3, 2.5f), Is.EqualTo(7.5f));
    }

    [Test]
    public void Import_FloatTimesInt_InsertsConversionAndExecutes()
    {
        using var target = LoadTarget("FloatTimesInt");
        var result = Result(
            Op(OpCodes.Ldarg_1),   // float32 scale
            Op(OpCodes.Ldarg_2),   // int32 value
            Op(OpCodes.Mul),
            Op(OpCodes.Ret));

        TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);

        Assert.That(import.Success, Is.True, import.Error);
        Assert.That(import.RepairedConversions, Is.EqualTo(1));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(target.Method), Is.Empty);
        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(target.Method), Is.Empty);
        Assert.That(Execute<float>(target.Assembly, "FloatTimesInt", 2.5f, 3), Is.EqualTo(7.5f));
    }

    [Test]
    public void Import_CallArgumentsWithFloats_InsertsConversionsAndExecutes()
    {
        using var target = LoadTarget("CallWithFloats");
        var sum4 = new TranspilerOperand
        {
            Kind = "method",
            Type = "FixtureTargetTranspiler.TranspilerHelpers",
            Assembly = "FixtureTargetTranspiler",
            Name = "Sum4",
            ReturnType = "System.Int32",
            Parameters = ["System.Int32", "System.Int32", "System.Int32", "System.Int32"],
        };
        var result = Result(
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Ldarg_2),
            Op(OpCodes.Ldarg_3),
            Op(OpCodes.Ldarg, new TranspilerOperand { Kind = "arg", Int = 4 }),
            Op(OpCodes.Call, sum4),
            Op(OpCodes.Ret));

        TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);

        Assert.That(import.Success, Is.True, import.Error);
        Assert.That(import.RepairedConversions, Is.EqualTo(4));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(target.Method), Is.Empty);
        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(target.Method), Is.Empty);
        Assert.That(Execute<int>(target.Assembly, "CallWithFloats", 1.9f, 2.1f, 3.7f, 4.5f), Is.EqualTo(10));
    }

    [Test]
    public void Import_IncompatibleThisCall_IsRejectedAndRestored()
    {
        using var target = LoadTarget("Scale");
        var originalOpcodes = target.Method.Body.Instructions.Select(i => i.OpCode.Code).ToArray();
        var toString = new TranspilerOperand
        {
            Kind = "method",
            Type = "System.Object",
            Assembly = "System.Private.CoreLib",
            Name = "ToString",
            ReturnType = "System.String",
            Parameters = [],
        };
        // ldarg.1 (int32) used as 'this' of object.ToString(); stack depth is consistent but the type is invalid.
        var result = Result(
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Callvirt, toString),
            Op(OpCodes.Ret));

        TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);

        Assert.That(import.Success, Is.False);
        Assert.That(import.Error, Does.Contain("failed type verification").IgnoreCase);
        Assert.That(import.Error, Does.Contain("this"));
        Assert.That(target.Method.Body.Instructions.Select(i => i.OpCode.Code), Is.EqualTo(originalOpcodes));
        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(target.Method), Is.Empty);
    }

    [Test]
    public void Import_Failures_RejectAndRestoreSnapshot()
    {
        foreach (var (name, result, expectedError) in InvalidResults())
        {
            using var target = LoadTarget("AddBonus");
            var originalOpcodes = target.Method.Body.Instructions.Select(i => i.OpCode.Code).ToArray();
            var originalVariables = target.Method.Body.Variables.Count;
            int originalHandlers = target.Method.Body.ExceptionHandlers.Count;

            TranspilerImportResult import = TranspilerIlImporter.Import(target.Method, target.Module, result, target.Resolver);

            Assert.That(import.Success, Is.False, $"{name} should be rejected");
            Assert.That(import.Error, Does.Contain(expectedError).IgnoreCase, name);
            Assert.That(target.Method.Body.Instructions.Select(i => i.OpCode.Code), Is.EqualTo(originalOpcodes), $"{name} must restore instructions");
            Assert.That(target.Method.Body.Variables, Has.Count.EqualTo(originalVariables), $"{name} must restore variables");
            Assert.That(target.Method.Body.ExceptionHandlers, Has.Count.EqualTo(originalHandlers), $"{name} must restore handlers");
        }
    }

    private static IEnumerable<(string Name, TranspilerResult Result, string ExpectedError)> InvalidResults()
    {
        // Branch to a label that is not attached to any instruction.
        yield return ("undefined-label", Result(
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Br, Label(5)),
            Op(OpCodes.Ret)), "not attached to any instruction");

        // Switch with a missing target label.
        yield return ("undefined-switch-label", Result(
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Switch, Labels(1, 2)),
            Op(OpCodes.Ldc_I4_0, labels: [1]),
            Op(OpCodes.Ret)), "switch target label 2 is not attached");

        // Handler block without an open try block.
        yield return ("malformed-blocks", Result(
            Op(OpCodes.Nop, blocks: [new TranspilerBlock { Type = "BeginCatchBlock", CatchType = "System.Exception" }]),
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Ret)), "BeginCatchBlock without an open try block");

        // Unterminated exception block.
        yield return ("unterminated-block", Result(
            Op(OpCodes.Nop, blocks: [new TranspilerBlock { Type = "BeginExceptionBlock" }]),
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Ret)), "exception block stack is not empty");

        // Missing operand for an opcode that requires one.
        yield return ("missing-operand", Result(
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Call),
            Op(OpCodes.Ret)), "requires an operand");

        // Operand kind that does not match the opcode.
        yield return ("wrong-operand-kind", Result(
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Call, Int32(3)),
            Op(OpCodes.Ret)), "does not take an integer operand");

        // Unresolvable type operand.
        yield return ("unresolved-type", Result(
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Box, TypeOperand("No.Such.Type", "NoSuchAssembly")),
            Op(OpCodes.Ret)), "No.Such.Type");

        // Unresolvable catch type.
        yield return ("unresolved-catch-type", Result(
            Op(OpCodes.Nop, blocks: [new TranspilerBlock { Type = "BeginExceptionBlock" }]),
            Op(OpCodes.Nop, blocks: [new TranspilerBlock { Type = "BeginCatchBlock", CatchType = "No.Such.ExceptionType" }]),
            Op(OpCodes.Pop),
            Op(OpCodes.Endfinally, blocks: [new TranspilerBlock { Type = "EndExceptionBlock" }]),
            Op(OpCodes.Ldarg_1),
            Op(OpCodes.Ret)), "catch type 'No.Such.ExceptionType' could not be resolved");

        // Locals out of range (no type descriptor, so no new local is allocated for index 3).
        yield return ("local-out-of-range", Result(
            Op(OpCodes.Ldloc, Local(3)),
            Op(OpCodes.Ret)), "local V_3");

        // Arguments out of range.
        yield return ("arg-out-of-range", Result(
            Op(OpCodes.Ldarg, Arg(5)),
            Op(OpCodes.Ret)), "argument 5");

        // Result fails IL verification (ret without a return value on a non-void method).
        yield return ("stack-underflow", Result(
            Op(OpCodes.Ret)), "failed verification");

        // Empty result.
        yield return ("empty", Result(), "empty instruction list");
    }

    [Test]
    public void Resolver_ResolvesCompilerGeneratedNestedTypeWithAngleBrackets()
    {
        using var target = LoadTarget("AddBonus");
        var resolver = target.Resolver;

        // Roslyn closure/lambda cache types are named 'Outer/<>c' or 'Outer/<>c__DisplayClassN_M'; the
        // angle brackets are part of the name, not generic arguments.
        Assert.That(resolver.TryResolveType("FixtureModTranspiler.ChainFirstPatch/<>c", "FixtureModTranspiler", out TypeReference? closureType, out string error), Is.True, error);
        Assert.That(closureType!.FullName, Is.EqualTo("FixtureModTranspiler.ChainFirstPatch/<>c"));

        var newObj = new TranspilerOperand
        {
            Kind = "method",
            Type = "FixtureModTranspiler.ChainFirstPatch/<>c",
            Assembly = "FixtureModTranspiler",
            Name = ".ctor",
            ReturnType = "System.Void",
            Parameters = [],
            Module = "FixtureModTranspiler",
        };
        Assert.That(resolver.TryResolveMethod(newObj, out MethodReference? constructor, out error), Is.True, error);
        Assert.That(constructor!.Name, Is.EqualTo(".ctor"));
        Assert.That(constructor.DeclaringType.FullName, Is.EqualTo("FixtureModTranspiler.ChainFirstPatch/<>c"));
    }

    [Test]
    public void Resolver_ResolvesTypesMethodsFieldsAndGenerics()
    {
        using var target = LoadTarget("AddBonus");
        var resolver = target.Resolver;

        Assert.That(resolver.TryResolveType("System.Collections.Generic.List`1<System.Int32>", "System.Private.CoreLib", out TypeReference? listType, out string error), Is.True, error);
        Assert.That(listType, Is.InstanceOf<GenericInstanceType>());
        Assert.That(listType!.FullName, Is.EqualTo("System.Collections.Generic.List`1<System.Int32>"));
        Assert.That(((GenericInstanceType)listType).GenericArguments[0].FullName, Is.EqualTo("System.Int32"));

        Assert.That(resolver.TryResolveType("System.Int32[]", null, out TypeReference? arrayType, out error), Is.True, error);
        Assert.That(arrayType, Is.InstanceOf<ArrayType>());
        Assert.That(resolver.TryResolveType("System.Int32&", null, out TypeReference? byRefType, out error), Is.True, error);
        Assert.That(byRefType, Is.InstanceOf<ByReferenceType>());
        Assert.That(resolver.TryResolveType("No.Such.Type", null, out _, out error), Is.False);
        Assert.That(error, Does.Contain("No.Such.Type"));

        // Generic instance method operand: List<int>.get_Count and List<int>.Add(int).
        var getCount = new TranspilerOperand
        {
            Kind = "method",
            Type = "System.Collections.Generic.List`1<System.Int32>",
            Assembly = "System.Private.CoreLib",
            Name = "get_Count",
            ReturnType = "System.Int32",
            Parameters = [],
            Module = "System.Private.CoreLib",
        };
        Assert.That(resolver.TryResolveMethod(getCount, out MethodReference? getCountRef, out error), Is.True, error);
        Assert.That(getCountRef!.DeclaringType.FullName, Is.EqualTo("System.Collections.Generic.List`1<System.Int32>"));
        Assert.That(getCountRef.Name, Is.EqualTo("get_Count"));
        Assert.That(getCountRef.ReturnType.FullName, Is.EqualTo("System.Int32"));

        var add = new TranspilerOperand
        {
            Kind = "method",
            Type = "System.Collections.Generic.List`1<System.Int32>",
            Assembly = "System.Private.CoreLib",
            Name = "Add",
            ReturnType = "System.Void",
            Parameters = ["System.Int32"],
            Module = "System.Private.CoreLib",
        };
        Assert.That(resolver.TryResolveMethod(add, out MethodReference? addRef, out error), Is.True, error);
        Assert.That(addRef!.Parameters, Has.Count.EqualTo(1));
        // A MemberRef whose parent is a generic instance (List<int>) keeps the definition's
        // generic signature (!0) so the runtime binds it to List<T>.Add(T); substituting the
        // concrete argument here produces an invalid reference that Mono AOT cannot resolve.
        Assert.That(addRef.Parameters[0].ParameterType, Is.InstanceOf<GenericParameter>());
        Assert.That(((GenericParameter)addRef.Parameters[0].ParameterType).Name, Is.EqualTo("T"));
        Assert.That(((GenericParameter)addRef.Parameters[0].ParameterType).Position, Is.EqualTo(0));

        // Mod helper method and target method operands.
        var twice = new TranspilerOperand
        {
            Kind = "method",
            Type = "FixtureTargetTranspiler.TranspilerHelpers",
            Assembly = "FixtureTargetTranspiler",
            Name = "Twice",
            ReturnType = "System.Int32",
            Parameters = ["System.Int32"],
        };
        Assert.That(resolver.TryResolveMethod(twice, out MethodReference? twiceRef, out error), Is.True, error);
        Assert.That(twiceRef!.FullName, Is.EqualTo("System.Int32 FixtureTargetTranspiler.TranspilerHelpers::Twice(System.Int32)"));

        // Generic method instance: Enumerable.Empty<int>() (System.Linq lives in System.Linq.dll, not CoreLib).
        var empty = new TranspilerOperand
        {
            Kind = "method",
            Type = "System.Linq.Enumerable",
            Assembly = "System.Linq",
            Name = "Empty",
            ReturnType = "System.Collections.Generic.IEnumerable`1<System.Int32>",
            Parameters = [],
            GenericArguments = ["System.Int32"],
        };
        Assert.That(resolver.TryResolveMethod(empty, out MethodReference? emptyRef, out error), Is.True, error);
        Assert.That(emptyRef, Is.InstanceOf<GenericInstanceMethod>());
        Assert.That(((GenericInstanceMethod)emptyRef!).GenericArguments[0].FullName, Is.EqualTo("System.Int32"));

        // Field operands: static helper field and a private instance field, plus a generic instance field (List<int>._items).
        var bonus = new TranspilerOperand
        {
            Kind = "field",
            Type = "FixtureTargetTranspiler.TranspilerHelpers",
            Assembly = "FixtureTargetTranspiler",
            Name = "Bonus",
            FieldType = "System.Int32",
        };
        Assert.That(resolver.TryResolveField(bonus, out FieldReference? bonusRef, out error), Is.True, error);
        Assert.That(bonusRef!.FullName, Is.EqualTo("System.Int32 FixtureTargetTranspiler.TranspilerHelpers::Bonus"));

        var bias = new TranspilerOperand
        {
            Kind = "field",
            Type = "FixtureTargetTranspiler.TranspilerTargets",
            Assembly = "FixtureTargetTranspiler",
            Name = "bias",
            FieldType = "System.Int32",
        };
        Assert.That(resolver.TryResolveField(bias, out FieldReference? biasRef, out error), Is.True, error);
        Assert.That(biasRef!.Name, Is.EqualTo("bias"));

        var items = new TranspilerOperand
        {
            Kind = "field",
            Type = "System.Collections.Generic.List`1<System.Int32>",
            Assembly = "System.Private.CoreLib",
            Name = "_items",
            FieldType = "System.Int32[]",
        };
        if (resolver.TryResolveField(items, out FieldReference? itemsRef, out error))
        {
            // Same rule for fields: the signature stays T[] with the declaring type as the
            // generic instance, matching the metadata the C# compiler emits for List<T>._items.
            Assert.That(itemsRef!.FieldType, Is.InstanceOf<ArrayType>());
            Assert.That(((ArrayType)itemsRef.FieldType).ElementType, Is.InstanceOf<GenericParameter>());
            Assert.That(itemsRef.DeclaringType.FullName, Is.EqualTo("System.Collections.Generic.List`1<System.Int32>"));
        }

        // Unknown member diagnostics.
        var missing = new TranspilerOperand { Kind = "method", Type = "FixtureTargetTranspiler.TranspilerHelpers", Name = "DoesNotExist", Parameters = [] };
        Assert.That(resolver.TryResolveMethod(missing, out _, out error), Is.False);
        Assert.That(error, Does.Contain("DoesNotExist"));
    }

    // ---- helpers -------------------------------------------------------------------------------------

    private sealed class TargetFixture : IDisposable
    {
        public required AssemblyDefinition Assembly { get; init; }

        public required ModuleDefinition Module { get; init; }

        public required MethodDefinition Method { get; init; }

        public required CecilTypeResolver Resolver { get; init; }

        public void Dispose() => Assembly.Dispose();
    }

    private static TargetFixture LoadTarget(string methodName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "FixtureTargetTranspiler.dll");
        var assemblyResolver = new HarmonyAwareAssemblyResolver();
        string runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        assemblyResolver.AddSearchDirectory(runtimeDirectory);
        assemblyResolver.AddSearchDirectory(AppContext.BaseDirectory);
        AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { InMemory = true, AssemblyResolver = assemblyResolver });
        ModuleDefinition module = assembly.MainModule;
        var type = module.GetType("FixtureTargetTranspiler.TranspilerTargets")!;
        MethodDefinition method = type.Methods.Single(m => m.Name == methodName);

        var typeResolver = new CecilTypeResolver(module, assemblyResolver, () => [module]);

        return new TargetFixture
        {
            Assembly = assembly,
            Module = module,
            Method = method,
            Resolver = typeResolver,
        };
    }

    private static T Execute<T>(AssemblyDefinition assembly, string methodName, params object[] args)
    {
        string directory = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.Patcher.Tests", "importer-out-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string dllPath = Path.Combine(directory, "FixtureTargetTranspiler.dll");
            assembly.Write(dllPath);
            var loadContext = new TestLoadContext();
            var loaded = loadContext.LoadAssembly(dllPath);
            var type = loaded.GetType("FixtureTargetTranspiler.TranspilerTargets", throwOnError: true)!;
            var method = type.GetMethod(methodName, args.Select(a => a.GetType()).ToArray())
                ?? throw new AssertionException($"Method 'TranspilerTargets.{methodName}' was not found.");
            object? targetInstance = method.IsStatic ? null : Activator.CreateInstance(type);
            return (T)method.Invoke(targetInstance, args)!;
        }
        finally
        {
            TestPaths.TryDeleteDirectory(directory);
        }
    }

    private static TranspilerResult Result(params TranspilerInstruction[] instructions) => new()
    {
        Success = true,
        Instructions = [.. instructions],
    };

    private static TranspilerInstruction Op(OpCode opcode, TranspilerOperand? operand = null, int[]? labels = null, TranspilerBlock[]? blocks = null) => new()
    {
        Opcode = unchecked((ushort)opcode.Value),
        OpcodeName = opcode.Name,
        Operand = operand,
        Labels = labels is null ? null : [.. labels],
        Blocks = blocks is null ? null : [.. blocks],
    };

    private static TranspilerOperand Int32(long value) => new() { Kind = "int32", Int = value };

    private static TranspilerOperand Arg(long index) => new() { Kind = "arg", Int = index };

    private static TranspilerOperand Local(long index, string? type = null, string? assembly = null) => new() { Kind = "local", Int = index, Type = type, Assembly = assembly };

    private static TranspilerOperand Label(int id) => new() { Kind = "label", Labels = [id] };

    private static TranspilerOperand Labels(params int[] ids) => new() { Kind = "labels", Labels = [.. ids] };

    private static TranspilerOperand TypeOperand(string type, string? assembly = null) => new() { Kind = "type", Type = type, Assembly = assembly };

    private static Dictionary<Instruction, int> IndexOf(MethodDefinition method)
    {
        var index = new Dictionary<Instruction, int>();
        for (int i = 0; i < method.Body.Instructions.Count; i++)
        {
            index[method.Body.Instructions[i]] = i;
        }

        return index;
    }

    /// <summary>Test-only converter: builds a worker-shaped result from a Cecil body (no Harmony involved).</summary>
    private static TranspilerResult CecilBodyToResult(MethodDefinition method)
    {
        MethodBody body = method.Body;
        var labelIds = new Dictionary<Instruction, int>();
        var indexOf = IndexOf(method);
        int LabelId(Instruction target)
        {
            if (!labelIds.TryGetValue(target, out int id))
            {
                id = labelIds.Count;
                labelIds[target] = id;
            }

            return id;
        }

        var dtos = new List<TranspilerInstruction>(body.Instructions.Count);
        foreach (Instruction instruction in body.Instructions)
        {
            TranspilerOperand? operand = instruction.Operand switch
            {
                null => null,
                Instruction target => new TranspilerOperand { Kind = "label", Labels = [LabelId(target)] },
                Instruction[] targets => new TranspilerOperand { Kind = "labels", Labels = targets.Select(LabelId).ToList() },
                string text => new TranspilerOperand { Kind = "string", String = text },
                sbyte value => new TranspilerOperand { Kind = "int32", Int = value },
                byte value => new TranspilerOperand { Kind = "int32", Int = value },
                int value => new TranspilerOperand { Kind = "int32", Int = value },
                long value => new TranspilerOperand { Kind = "int64", Int = value },
                float value => new TranspilerOperand { Kind = "single", Float = value },
                double value => new TranspilerOperand { Kind = "double", Float = value },
                VariableDefinition variable => new TranspilerOperand { Kind = "local", Int = variable.Index, Type = variable.VariableType.FullName },
                ParameterDefinition parameter => new TranspilerOperand { Kind = "arg", Int = parameter == body.ThisParameter ? 0 : parameter.Index + (method.HasThis ? 1 : 0) },
                MethodReference called => new TranspilerOperand
                {
                    Kind = "method",
                    Type = called.DeclaringType.FullName,
                    Name = called.Name,
                    ReturnType = called.ReturnType.FullName,
                    Parameters = called.Parameters.Select(p => p.ParameterType.FullName).ToList(),
                },
                FieldReference field => new TranspilerOperand
                {
                    Kind = "field",
                    Type = field.DeclaringType.FullName,
                    Name = field.Name,
                    FieldType = field.FieldType.FullName,
                },
                TypeReference type => new TranspilerOperand { Kind = "type", Type = type.FullName },
                _ => throw new NotSupportedException($"Unsupported operand {instruction.Operand.GetType().Name}"),
            };
            dtos.Add(new TranspilerInstruction { Opcode = unchecked((ushort)instruction.OpCode.Value), OpcodeName = instruction.OpCode.Name, Operand = operand });
        }

        foreach (var (target, id) in labelIds)
        {
            var dto = dtos[indexOf[target]];
            dto.Labels ??= [];
            dto.Labels.Add(id);
        }

        foreach (ExceptionHandler handler in body.ExceptionHandlers)
        {
            AddBlock(dtos, indexOf, handler.TryStart, "BeginExceptionBlock");
            if (handler.HandlerType == ExceptionHandlerType.Filter && handler.FilterStart is not null)
            {
                AddBlock(dtos, indexOf, handler.FilterStart, "BeginExceptFilterBlock");
            }

            string beginType = handler.HandlerType switch
            {
                ExceptionHandlerType.Catch => "BeginCatchBlock",
                ExceptionHandlerType.Filter => "BeginCatchBlock",
                ExceptionHandlerType.Finally => "BeginFinallyBlock",
                ExceptionHandlerType.Fault => "BeginFaultBlock",
                _ => throw new NotSupportedException(),
            };
            TranspilerBlock begin = new() { Type = beginType, CatchType = handler.CatchType?.FullName };
            dtos[indexOf[handler.HandlerStart]].Blocks ??= [];
            dtos[indexOf[handler.HandlerStart]].Blocks!.Add(begin);

            int lastHandlerIndex = indexOf[handler.HandlerEnd!] - 1;
            dtos[lastHandlerIndex].Blocks ??= [];
            dtos[lastHandlerIndex].Blocks!.Add(new TranspilerBlock { Type = "EndExceptionBlock" });
        }

        return new TranspilerResult { Success = true, Instructions = dtos };
    }

    private static void AddBlock(List<TranspilerInstruction> dtos, Dictionary<Instruction, int> indexOf, Instruction at, string type)
    {
        int index = indexOf[at];
        dtos[index].Blocks ??= [];
        dtos[index].Blocks!.Add(new TranspilerBlock { Type = type });
    }
}
