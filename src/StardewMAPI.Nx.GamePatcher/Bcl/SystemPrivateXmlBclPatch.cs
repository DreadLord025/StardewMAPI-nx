using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Bcl;

/// <summary>
/// Patches the .NET 9 <c>System.Private.Xml.dll</c> reflection XML serializer so it works with Stardew Valley's 1.6
/// save graph when <c>XmlSerializer</c> runs in reflection-only mode (mono-nx full AOT, where
/// <c>RuntimeFeature.IsDynamicCodeSupported</c> is <see langword="false"/>).
/// </summary>
/// <remarks>
/// <para>
/// Two real .NET 9 BCL bugs are fixed (both also reproduce on desktop .NET 9.0.1 with the reflection-only switch):
/// </para>
/// <list type="number">
/// <item>
/// <description>
/// <c>ReflectionXmlSerializationWriter.WriteStructMethod</c> looks up <c>ShouldSerialize{Name}</c> with
/// <c>BindingFlags.DeclaredOnly</c> on the runtime type; inherited <c>Item.ShouldSerializeparentSheetIndex</c> is
/// therefore not found and the null result is invoked, throwing <see cref="NullReferenceException"/> on the first
/// saved item. Upstream fixed this in dotnet/runtime PR #126035 by using the cached
/// <c>MemberMapping.CheckShouldPersistMethodInfo</c>. This patch drops the <c>DeclaredOnly</c> flag (62 -&gt; 60) at
/// both lookup sites, so the inherited overridable method is found instead.
/// </description>
/// </item>
/// <item>
/// <description>
/// <c>ReflectionXmlSerializationReader.AddObjectsIntoTargetCollection</c> resolves the collection's add method with
/// <c>targetCollectionType.GetMethod("Add")</c>, which throws <see cref="System.Reflection.AmbiguousMatchException"/>
/// for Stardew's <c>NetDictionary</c>-derived members (for example <c>ModDataDictionary</c> and every
/// <c>Farmer</c> recipe/friendship dictionary) because they expose three public <c>Add</c> overloads. This patch
/// replaces the lookup with a new private helper <c>ResolveAddMethod(Type, List&lt;object&gt;)</c> that selects the
/// single-parameter public <c>Add</c> whose parameter accepts the collection's element type (or the first
/// single-parameter <c>Add</c> for an empty collection, which is never invoked).
/// </description>
/// </item>
/// </list>
/// <para>
/// Only IL-only assemblies are accepted; the mono-nx SDK's <c>net9.0-libnx-Debug-arm64/System.Private.Xml.dll</c> is
/// IL-only. The patched assembly must be placed in the SDK copy used by <c>scripts/stage_aot.sh</c> (for example
/// <c>stage_aot.sh --sdk &lt;patched-sdk-copy&gt;</c>) so ILLink trims and mono-aot-cross compiles the patched IL.
/// </para>
/// </remarks>
public static class SystemPrivateXmlBclPatch
{
    /// <summary>Simple assembly name expected for the patched BCL assembly.</summary>
    public const string AssemblyName = "System.Private.Xml";

    private const string WriterTypeName = "System.Xml.Serialization.ReflectionXmlSerializationWriter";
    private const string ReaderTypeName = "System.Xml.Serialization.ReflectionXmlSerializationReader";
    private const string WriteStructMethodName = "WriteStructMethod";
    private const string AddObjectsMethodName = "AddObjectsIntoTargetCollection";
    private const string ResolveAddMethodName = "ResolveAddMethod";
    private const string AddMethodName = "Add";

    // BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly.
    private const sbyte ShouldPersistFlags = 62;

    // Same flags without BindingFlags.DeclaredOnly.
    private const sbyte ShouldPersistFlagsWithoutDeclaredOnly = 60;

    // BindingFlags.Public | BindingFlags.Instance.
    private const sbyte PublicInstanceFlags = 20;

    /// <summary>
    /// Reads <paramref name="inputAssembly"/>, applies the writer and reader fixes and writes a new assembly to
    /// <paramref name="outputAssembly"/> (which may not be the input path). The input file is never modified.
    /// </summary>
    /// <param name="inputAssembly">Path to an IL-only <c>System.Private.Xml.dll</c> (for example the mono-nx SDK net9.0-libnx copy).</param>
    /// <param name="outputAssembly">Path of the patched assembly to write.</param>
    /// <returns>A report; when <see cref="BclPatchReport.Errors"/> is non-empty no output was written.</returns>
    public static BclPatchReport Apply(string inputAssembly, string outputAssembly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputAssembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputAssembly);
        string inputPath = Path.GetFullPath(inputAssembly);
        string outputPath = Path.GetFullPath(outputAssembly);
        if (string.Equals(inputPath, outputPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return Failed(inputPath, $"Output path must differ from the input path; the input assembly is never modified: '{inputPath}'.");
        }

        if (!File.Exists(inputPath))
        {
            return Failed(inputPath, $"Input assembly not found: {inputPath}");
        }

        byte[] inputBytes;
        try
        {
            inputBytes = File.ReadAllBytes(inputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(inputPath, $"Failed to read '{inputPath}': {ex.Message}");
        }

        try
        {
            using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(
                new MemoryStream(inputBytes, writable: false),
                new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true, ReadSymbols = false });
            ModuleDefinition module = assembly.MainModule;
            if ((module.Attributes & ModuleAttributes.ILOnly) == 0)
            {
                return Failed(
                    inputPath,
                    $"Assembly '{inputPath}' is not IL-only (Attributes={module.Attributes}); only the mono-nx SDK IL-only System.Private.Xml.dll is supported.");
            }


            if (!TryPatchWriter(module, out BclPatchChange? writerChange, out bool writerPatched, out string? writerError))
            {
                return Failed(inputPath, writerError!);
            }

            if (!TryPatchReader(module, out BclPatchChange? readerChange, out bool readerPatched, out string? readerError))
            {
                return Failed(inputPath, readerError!);
            }

            var changes = new List<BclPatchChange>();
            if (writerChange is not null)
            {
                changes.Add(writerChange);
            }

            if (readerChange is not null)
            {
                changes.Add(readerChange);
            }

            if (changes.Count == 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                File.WriteAllBytes(outputPath, inputBytes);
                return new BclPatchReport(
                    inputPath,
                    outputPath,
                    BclPatchStatus.AlreadyPatched,
                    Verified: true,
                    ComputeSha256(inputBytes),
                    inputBytes.LongLength,
                    changes,
                    []);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            string tempPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    assembly.Write(stream, new WriterParameters { WriteSymbols = false });
                }

                IReadOnlyList<string> verificationErrors = VerifyOutput(tempPath, expectWriterPatched: true, expectReaderPatched: true);
                if (verificationErrors.Count > 0)
                {
                    return Failed(inputPath, [.. verificationErrors]);
                }

                byte[] outputBytes = File.ReadAllBytes(tempPath);
                File.Move(tempPath, outputPath, overwrite: true);
                return new BclPatchReport(
                    inputPath,
                    outputPath,
                    BclPatchStatus.Applied,
                    Verified: true,
                    ComputeSha256(outputBytes),
                    outputBytes.LongLength,
                    changes,
                    []);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return Failed(inputPath, $"BCL patch failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Verifies that <paramref name="assemblyPath"/> is a patched <c>System.Private.Xml.dll</c> (writer lookups no
    /// longer use <c>DeclaredOnly</c> and the reader uses <c>ResolveAddMethod</c>).
    /// </summary>
    /// <param name="assemblyPath">Path to the candidate assembly.</param>
    /// <returns>Verification errors; empty when the assembly carries both fixes.</returns>
    public static IReadOnlyList<string> Verify(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        return VerifyOutput(Path.GetFullPath(assemblyPath), expectWriterPatched: true, expectReaderPatched: true);
    }

    private static bool TryPatchWriter(ModuleDefinition module, out BclPatchChange? change, out bool patched, out string? error)
    {
        change = null;
        patched = false;
        error = null;
        TypeDefinition? writerType = module.GetType(WriterTypeName);
        if (writerType is null)
        {
            error = $"Type '{WriterTypeName}' was not found in this assembly.";
            return false;
        }

        MethodDefinition? writeStruct = writerType.Methods.FirstOrDefault(static method => method.Name == WriteStructMethodName && method.HasBody);
        if (writeStruct is null)
        {
            error = $"Method '{WriterTypeName}.{WriteStructMethodName}' was not found in this assembly.";
            return false;
        }

        var sites = new List<(Instruction Flags, sbyte Before, sbyte After)>();
        Mono.Collections.Generic.Collection<Instruction> instructions = writeStruct.Body.Instructions;
        int flagCount = 0;
        for (int i = 0; i < instructions.Count; i++)
        {
            Instruction instruction = instructions[i];
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)
                || instruction.Operand is not MethodReference called
                || called.Name != "GetMethod"
                || called.DeclaringType.FullName != "System.Type"
                || called.Parameters.Count != 2
                || called.Parameters[1].ParameterType.FullName != "System.Reflection.BindingFlags")
            {
                continue;
            }

            int flagIndex = i - 1;
            while (flagIndex >= 0 && instructions[flagIndex].OpCode.Code == Code.Nop)
            {
                flagIndex--;
            }

            if (flagIndex < 0 || !TryReadFlags(instructions[flagIndex], out sbyte flags))
            {
                error = $"Could not read the BindingFlags argument of Type.GetMethod at IL_{instruction.Offset:x4} in '{WriterTypeName}.{WriteStructMethodName}'.";
                return false;
            }

            flagCount++;
            if ((flags & 2) != 0)
            {
                sites.Add((instructions[flagIndex], flags, (sbyte)(flags & ~2)));
            }
        }

        if (flagCount == 0)
        {
            error = $"No Type.GetMethod(string, BindingFlags) site was found in '{WriterTypeName}.{WriteStructMethodName}'.";
            return false;
        }

        if (sites.Count == 0)
        {
            patched = true;
            return true;
        }

        foreach ((Instruction flagsInstruction, _, sbyte after) in sites)
        {
            if (flagsInstruction.OpCode.Code == Code.Ldc_I4_S)
            {
                flagsInstruction.Operand = after;
            }
            else
            {
                flagsInstruction.Operand = (int)after;
            }
        }

        patched = true;
        string siteList = string.Join(", ", sites.Select(site => $"IL_{site.Flags.Offset:x4}: {site.Before} -> {site.After}"));
        change = new BclPatchChange(
            $"{WriterTypeName}::{WriteStructMethodName}",
            $"Clear BindingFlags.DeclaredOnly ({ShouldPersistFlags} -> {ShouldPersistFlagsWithoutDeclaredOnly}) on the ShouldSerialize{{Name}} Type.GetMethod lookups so inherited ShouldSerialize methods are found.",
            siteList);
        return true;
    }

    private static bool TryReadFlags(Instruction instruction, out sbyte flags)
    {
        switch (instruction.OpCode.Code)
        {
            case Code.Ldc_I4_S:
                flags = (sbyte)instruction.Operand;
                return true;
            case Code.Ldc_I4:
                flags = (sbyte)(int)instruction.Operand;
                return true;
            default:
                flags = 0;
                return false;
        }
    }

    private static bool TryPatchReader(ModuleDefinition module, out BclPatchChange? change, out bool patched, out string? error)
    {
        change = null;
        patched = false;
        error = null;
        TypeDefinition? readerType = module.GetType(ReaderTypeName);
        if (readerType is null)
        {
            error = $"Type '{ReaderTypeName}' was not found in this assembly.";
            return false;
        }

        MethodDefinition? addObjects = readerType.Methods.FirstOrDefault(static method => method.Name == AddObjectsMethodName && method.Parameters.Count == 3 && method.HasBody);
        if (addObjects is null)
        {
            error = $"Method '{ReaderTypeName}.{AddObjectsMethodName}(object, List<object>, Type)' was not found in this assembly.";
            return false;
        }

        if (readerType.Methods.Any(static method => method.Name == ResolveAddMethodName))
        {
            patched = true;
            return true;
        }

        Mono.Collections.Generic.Collection<Instruction> instructions = addObjects.Body.Instructions;
        Instruction? nameLoad = null;
        Instruction? getMethodCall = null;
        for (int i = 0; i < instructions.Count; i++)
        {
            Instruction instruction = instructions[i];
            if (instruction.OpCode.Code != Code.Ldstr || (string?)instruction.Operand != AddMethodName)
            {
                continue;
            }

            int next = i + 1;
            while (next < instructions.Count && instructions[next].OpCode.Code == Code.Nop)
            {
                next++;
            }

            if (next < instructions.Count
                && instructions[next].Operand is MethodReference called
                && called.Name == "GetMethod"
                && called.DeclaringType.FullName == "System.Type"
                && called.Parameters.Count == 1)
            {
                nameLoad = instruction;
                getMethodCall = instructions[next];
                break;
            }
        }

        if (nameLoad is null || getMethodCall is null)
        {
            error = $"The Type.GetMethod(\"Add\") lookup pattern was not found in '{ReaderTypeName}.{AddObjectsMethodName}'.";
            return false;
        }

        if (IsControlFlowTarget(addObjects, nameLoad) || IsControlFlowTarget(addObjects, getMethodCall))
        {
            error = $"A branch or exception handler targets the Add lookup instructions in '{ReaderTypeName}.{AddObjectsMethodName}'; refusing to patch in place.";
            return false;
        }

        MethodReferences references = ResolveReferences(module, addObjects);
        MethodDefinition helper = CreateResolveAddMethod(module, references);
        readerType.Methods.Add(helper);

        // targetCollectionType.GetMethod("Add")  ->  ResolveAddMethod(targetCollectionType, sourceCollection)
        nameLoad.OpCode = OpCodes.Ldarg_1;
        nameLoad.Operand = null;
        getMethodCall.OpCode = OpCodes.Call;
        getMethodCall.Operand = helper;

        patched = true;
        change = new BclPatchChange(
            $"{ReaderTypeName}::{AddObjectsMethodName}",
            "Replace targetCollectionType.GetMethod(\"Add\") with ResolveAddMethod(targetCollectionType, sourceCollection) and add the private static ResolveAddMethod(Type, List<object>) helper.",
            $"patched IL_{getMethodCall.Offset:x4}; helper has {helper.Body.Instructions.Count} instructions");
        return true;
    }

    private static bool IsControlFlowTarget(MethodDefinition method, Instruction candidate)
    {
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (ReferenceEquals(instruction.Operand, candidate))
            {
                return true;
            }

            if (instruction.Operand is Instruction[] targets && targets.Any(target => ReferenceEquals(target, candidate)))
            {
                return true;
            }
        }

        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, candidate)
                || ReferenceEquals(handler.TryEnd, candidate)
                || ReferenceEquals(handler.HandlerStart, candidate)
                || ReferenceEquals(handler.HandlerEnd, candidate)
                || ReferenceEquals(handler.FilterStart, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static MethodDefinition CreateResolveAddMethod(ModuleDefinition module, MethodReferences references)
    {
        var helper = new MethodDefinition(
            ResolveAddMethodName,
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
            references.MethodInfo);
        helper.Parameters.Add(new ParameterDefinition("targetCollectionType", ParameterAttributes.None, references.Type));
        helper.Parameters.Add(new ParameterDefinition("sourceCollection", ParameterAttributes.None, references.ListOfObject));
        helper.Body = new MethodBody(helper) { InitLocals = true, MaxStackSize = 8 };

        var itemType = new VariableDefinition(references.Type);
        var first = new VariableDefinition(references.Object);
        var fallback = new VariableDefinition(references.MethodInfo);
        var methods = new VariableDefinition(new ArrayType(references.MethodInfo));
        var index = new VariableDefinition(references.Int32);
        var candidate = new VariableDefinition(references.MethodInfo);
        var parameters = new VariableDefinition(new ArrayType(references.ParameterInfo));
        helper.Body.Variables.Add(itemType);
        helper.Body.Variables.Add(first);
        helper.Body.Variables.Add(fallback);
        helper.Body.Variables.Add(methods);
        helper.Body.Variables.Add(index);
        helper.Body.Variables.Add(candidate);
        helper.Body.Variables.Add(parameters);

        var afterItem = Instruction.Create(OpCodes.Nop);
        var loopBody = Instruction.Create(OpCodes.Nop);
        var fallbackCheck = Instruction.Create(OpCodes.Nop);
        var loopContinue = Instruction.Create(OpCodes.Nop);
        var loopCheck = Instruction.Create(OpCodes.Nop);
        var lastResort = Instruction.Create(OpCodes.Nop);
        ILProcessor il = helper.Body.GetILProcessor();

        // Type itemType = null;
        il.Append(il.Create(OpCodes.Ldnull));
        il.Append(il.Create(OpCodes.Stloc, itemType));
        // if (sourceCollection != null && sourceCollection.Count > 0) { object first = sourceCollection[0]; if (first != null) itemType = first.GetType(); }
        il.Append(il.Create(OpCodes.Ldarg_1));
        il.Append(il.Create(OpCodes.Brfalse, afterItem));
        il.Append(il.Create(OpCodes.Ldarg_1));
        il.Append(il.Create(OpCodes.Callvirt, references.ListGetCount));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Ble, afterItem));
        il.Append(il.Create(OpCodes.Ldarg_1));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Callvirt, references.ListGetItem));
        il.Append(il.Create(OpCodes.Stloc, first));
        il.Append(il.Create(OpCodes.Ldloc, first));
        il.Append(il.Create(OpCodes.Brfalse, afterItem));
        il.Append(il.Create(OpCodes.Ldloc, first));
        il.Append(il.Create(OpCodes.Callvirt, references.ObjectGetType));
        il.Append(il.Create(OpCodes.Stloc, itemType));
        il.Append(afterItem);
        // MethodInfo? fallback = null;
        il.Append(il.Create(OpCodes.Ldnull));
        il.Append(il.Create(OpCodes.Stloc, fallback));
        // MethodInfo[] methods = targetCollectionType.GetMethods(BindingFlags.Public | BindingFlags.Instance);
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Ldc_I4_S, PublicInstanceFlags));
        il.Append(il.Create(OpCodes.Callvirt, references.TypeGetMethods));
        il.Append(il.Create(OpCodes.Stloc, methods));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Stloc, index));
        il.Append(il.Create(OpCodes.Br, loopCheck));
        // for loop body
        il.Append(loopBody);
        il.Append(il.Create(OpCodes.Ldloc, methods));
        il.Append(il.Create(OpCodes.Ldloc, index));
        il.Append(il.Create(OpCodes.Ldelem_Ref));
        il.Append(il.Create(OpCodes.Stloc, candidate));
        il.Append(il.Create(OpCodes.Ldloc, candidate));
        il.Append(il.Create(OpCodes.Callvirt, references.MemberGetName));
        il.Append(il.Create(OpCodes.Ldstr, AddMethodName));
        il.Append(il.Create(OpCodes.Call, references.StringOpInequality));
        il.Append(il.Create(OpCodes.Brtrue, loopContinue));
        il.Append(il.Create(OpCodes.Ldloc, candidate));
        il.Append(il.Create(OpCodes.Callvirt, references.GetParameters));
        il.Append(il.Create(OpCodes.Stloc, parameters));
        il.Append(il.Create(OpCodes.Ldloc, parameters));
        il.Append(il.Create(OpCodes.Ldlen));
        il.Append(il.Create(OpCodes.Conv_I4));
        il.Append(il.Create(OpCodes.Ldc_I4_1));
        il.Append(il.Create(OpCodes.Bne_Un, loopContinue));
        il.Append(il.Create(OpCodes.Ldloc, itemType));
        il.Append(il.Create(OpCodes.Brfalse, fallbackCheck));
        il.Append(il.Create(OpCodes.Ldloc, parameters));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Ldelem_Ref));
        il.Append(il.Create(OpCodes.Callvirt, references.GetParameterType));
        il.Append(il.Create(OpCodes.Ldloc, itemType));
        il.Append(il.Create(OpCodes.Callvirt, references.IsAssignableFrom));
        il.Append(il.Create(OpCodes.Brfalse, fallbackCheck));
        il.Append(il.Create(OpCodes.Ldloc, candidate));
        il.Append(il.Create(OpCodes.Ret));
        il.Append(fallbackCheck);
        il.Append(il.Create(OpCodes.Ldloc, fallback));
        il.Append(il.Create(OpCodes.Brtrue, loopContinue));
        il.Append(il.Create(OpCodes.Ldloc, candidate));
        il.Append(il.Create(OpCodes.Stloc, fallback));
        il.Append(loopContinue);
        il.Append(il.Create(OpCodes.Ldloc, index));
        il.Append(il.Create(OpCodes.Ldc_I4_1));
        il.Append(il.Create(OpCodes.Add));
        il.Append(il.Create(OpCodes.Stloc, index));
        il.Append(loopCheck);
        il.Append(il.Create(OpCodes.Ldloc, index));
        il.Append(il.Create(OpCodes.Ldloc, methods));
        il.Append(il.Create(OpCodes.Ldlen));
        il.Append(il.Create(OpCodes.Conv_I4));
        il.Append(il.Create(OpCodes.Blt, loopBody));
        il.Append(il.Create(OpCodes.Ldloc, fallback));
        il.Append(il.Create(OpCodes.Brfalse, lastResort));
        il.Append(il.Create(OpCodes.Ldloc, fallback));
        il.Append(il.Create(OpCodes.Ret));
        il.Append(lastResort);
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Ldstr, AddMethodName));
        il.Append(il.Create(OpCodes.Callvirt, references.TypeGetMethod));
        il.Append(il.Create(OpCodes.Ret));
        return helper;
    }

    private static MethodReferences ResolveReferences(ModuleDefinition module, MethodDefinition addObjects)
    {
        var byKey = new Dictionary<string, MethodReference>(StringComparer.Ordinal);
        foreach (TypeDefinition type in module.GetTypes())
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (instruction.Operand is MethodReference called)
                    {
                        byKey.TryAdd(MethodKey(called), called);
                    }
                }
            }
        }

        TypeReference typeRef = addObjects.Parameters[2].ParameterType;
        TypeReference listType = addObjects.Parameters[1].ParameterType;
        MethodReference typeGetMethod = Find("System.Type::GetMethod(System.String)")
            ?? throw new InvalidOperationException("Type.GetMethod(string) reference not found in the module.");
        TypeReference methodInfo = typeGetMethod.ReturnType;
        TypeReference objectRef = module.TypeSystem.Object;
        TypeReference int32 = module.TypeSystem.Int32;
        TypeReference stringRef = module.TypeSystem.String;
        TypeReference parameterInfo = FindType(module, "System.Reflection.ParameterInfo");
        TypeReference bindingFlags = FindType(module, "System.Reflection.BindingFlags");
        TypeReference memberInfo = FindType(module, "System.Reflection.MemberInfo");
        TypeReference methodBase = FindType(module, "System.Reflection.MethodBase");

        return new MethodReferences(
            Type: typeRef,
            Object: objectRef,
            Int32: int32,
            MethodInfo: methodInfo,
            ParameterInfo: parameterInfo,
            ListOfObject: listType,
            ListGetCount: Find("System.Collections.Generic.List`1<System.Object>::get_Count()")
                ?? throw new InvalidOperationException("Required method reference 'List<object>.get_Count()' was not found in this System.Private.Xml build."),
            ListGetItem: Find("System.Collections.Generic.List`1<System.Object>::get_Item(System.Int32)")
                ?? throw new InvalidOperationException("Required method reference 'List<object>.get_Item(int)' was not found in this System.Private.Xml build."),
            ObjectGetType: Find("System.Object::GetType()")
                ?? new MethodReference("GetType", typeRef, objectRef) { HasThis = true },
            TypeGetMethods: Find($"System.Type::GetMethods({bindingFlags.FullName})")
                ?? CreateGetMethods(bindingFlags, methodInfo, typeRef),
            MemberGetName: Find("System.Reflection.MemberInfo::get_Name()")
                ?? new MethodReference("get_Name", stringRef, memberInfo) { HasThis = true },
            StringOpInequality: Find("System.String::op_Inequality(System.String,System.String)")
                ?? CreateOpInequality(stringRef, module.TypeSystem.Boolean),
            GetParameters: Find("System.Reflection.MethodBase::GetParameters()")
                ?? new MethodReference("GetParameters", new ArrayType(parameterInfo), methodBase) { HasThis = true },
            GetParameterType: Find("System.Reflection.ParameterInfo::get_ParameterType()")
                ?? new MethodReference("get_ParameterType", typeRef, parameterInfo) { HasThis = true },
            IsAssignableFrom: Find("System.Type::IsAssignableFrom(System.Type)")
                ?? CreateIsAssignableFrom(typeRef, module.TypeSystem.Boolean),
            TypeGetMethod: typeGetMethod);

        MethodReference? Find(string key) => byKey.GetValueOrDefault(key);
    }


    private static MethodReference CreateGetMethods(TypeReference bindingFlags, TypeReference methodInfo, TypeReference typeRef)
    {
        var getMethods = new MethodReference("GetMethods", new ArrayType(methodInfo), typeRef) { HasThis = true };
        getMethods.Parameters.Add(new ParameterDefinition(bindingFlags));
        return getMethods;
    }

    private static MethodReference CreateOpInequality(TypeReference stringRef, TypeReference boolRef)
    {
        var op = new MethodReference("op_Inequality", boolRef, stringRef) { HasThis = false };
        op.Parameters.Add(new ParameterDefinition(stringRef));
        op.Parameters.Add(new ParameterDefinition(stringRef));
        return op;
    }

    private static MethodReference CreateIsAssignableFrom(TypeReference typeRef, TypeReference boolRef)
    {
        var method = new MethodReference("IsAssignableFrom", boolRef, typeRef) { HasThis = true };
        method.Parameters.Add(new ParameterDefinition(typeRef));
        return method;
    }

    private static TypeReference FindType(ModuleDefinition module, string fullName)
    {
        TypeReference? existing = module.GetTypeReferences().FirstOrDefault(candidate => candidate.FullName == fullName);
        if (existing is not null)
        {
            return existing;
        }

        int separator = fullName.LastIndexOf('.');
        return new TypeReference(fullName[..separator], fullName[(separator + 1)..], module, module.TypeSystem.Object.Scope);
    }

    private static string MethodKey(MethodReference method) =>
        $"{method.DeclaringType.FullName}::{method.Name}({string.Join(",", method.Parameters.Select(parameter => parameter.ParameterType.FullName))})";

    private static IReadOnlyList<string> VerifyOutput(string path, bool expectWriterPatched, bool expectReaderPatched)
    {
        var errors = new List<string>();
        try
        {
            using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(
                path,
                new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true, ReadSymbols = false });
            ModuleDefinition module = assembly.MainModule;

            TypeDefinition? writer = module.GetType(WriterTypeName);
            MethodDefinition? writeStruct = writer?.Methods.FirstOrDefault(static method => method.Name == WriteStructMethodName && method.HasBody);
            if (writeStruct is null)
            {
                errors.Add($"Output verification failed: '{WriterTypeName}.{WriteStructMethodName}' was not found.");
            }
            else if (expectWriterPatched)
            {
                int sites = 0;
                Mono.Collections.Generic.Collection<Instruction> instructions = writeStruct.Body.Instructions;
                for (int i = 0; i < instructions.Count; i++)
                {
                    Instruction instruction = instructions[i];
                    if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)
                        || instruction.Operand is not MethodReference called
                        || called.Name != "GetMethod"
                        || called.DeclaringType.FullName != "System.Type"
                        || called.Parameters.Count != 2
                        || called.Parameters[1].ParameterType.FullName != "System.Reflection.BindingFlags")
                    {
                        continue;
                    }

                    int flagIndex = i - 1;
                    while (flagIndex >= 0 && instructions[flagIndex].OpCode.Code == Code.Nop)
                    {
                        flagIndex--;
                    }

                    if (flagIndex < 0 || !TryReadFlags(instructions[flagIndex], out sbyte flags) || (flags & 2) != 0)
                    {
                        errors.Add($"Output verification failed: '{WriterTypeName}.{WriteStructMethodName}' still passes BindingFlags.DeclaredOnly at IL_{instruction.Offset:x4}.");
                    }
                    else
                    {
                        sites++;
                    }
                }

                if (sites == 0)
                {
                    errors.Add($"Output verification failed: no patched Type.GetMethod(string, BindingFlags) site was found in '{WriterTypeName}.{WriteStructMethodName}'.");
                }
            }

            TypeDefinition? reader = module.GetType(ReaderTypeName);
            MethodDefinition? helper = reader?.Methods.FirstOrDefault(static method => method.Name == ResolveAddMethodName);
            MethodDefinition? addObjects = reader?.Methods.FirstOrDefault(static method => method.Name == AddObjectsMethodName && method.Parameters.Count == 3 && method.HasBody);
            if (reader is null || addObjects is null)
            {
                errors.Add($"Output verification failed: '{ReaderTypeName}.{AddObjectsMethodName}' was not found.");
            }
            else if (expectReaderPatched)
            {
                if (helper is null || !helper.HasBody)
                {
                    errors.Add($"Output verification failed: '{ReaderTypeName}.{ResolveAddMethodName}' helper was not found.");
                }

                if (!addObjects.Body.Instructions.Any(static instruction => instruction.Operand is MethodReference called && called.Name == ResolveAddMethodName))
                {
                    errors.Add($"Output verification failed: '{ReaderTypeName}.{AddObjectsMethodName}' does not call {ResolveAddMethodName}.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or NotSupportedException)
        {
            errors.Add($"Output verification failed: the written assembly could not be re-read: {ex.Message}");
        }

        return errors;
    }

    private static BclPatchReport Failed(string inputPath, string error) => Failed(inputPath, [error]);

    private static BclPatchReport Failed(string inputPath, IReadOnlyList<string> errors) =>
        new(inputPath, null, BclPatchStatus.Failed, Verified: false, null, 0, [], errors);

    private static string ComputeSha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed record MethodReferences(
        TypeReference Type,
        TypeReference Object,
        TypeReference Int32,
        TypeReference MethodInfo,
        TypeReference ParameterInfo,
        TypeReference ListOfObject,
        MethodReference ListGetCount,
        MethodReference ListGetItem,
        MethodReference ObjectGetType,
        MethodReference TypeGetMethods,
        MethodReference MemberGetName,
        MethodReference StringOpInequality,
        MethodReference GetParameters,
        MethodReference GetParameterType,
        MethodReference IsAssignableFrom,
        MethodReference TypeGetMethod);
}
