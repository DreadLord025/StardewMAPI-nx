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
/// Real .NET 9/10 BCL bugs are fixed (all reproduce on desktop .NET 10.0.12 with the reflection-only switch):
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
/// <item>
/// <description>
/// <c>ReflectionXmlSerializationReader.WriteLiteralStructMethod</c> has the same bug for a read-only collection
/// property: while building the member map it calls <c>mapping.TypeDesc.Type.GetMethod("Add")</c> for every
/// writable-by-add array-like property. <c>Farm.Animals</c> (read-only, type
/// <c>NetLongDictionary&lt;FarmAnimal, NetRef&lt;FarmAnimal&gt;&gt;</c>, serialized as
/// <c>&lt;animals&gt;</c> from the backing field) makes that call throw <see cref="System.Reflection.AmbiguousMatchException"/>
/// as soon as the reader starts the first <c>&lt;GameLocation xsi:type="Farm"&gt;</c> element, so every
/// <c>SaveGame</c> load fails silently. This patch replaces the lookup with a new private helper
/// <c>ResolveAddMethod(Type)</c> that returns the single-parameter public <c>Add</c> (for <c>NetDictionary</c> that
/// is <c>Add(TSerialDict)</c>, the same method the <c>AddObjectsIntoTargetCollection</c> fix selects for its
/// single-item-per-dictionary XML items) and only falls back to <c>Type.GetMethod("Add")</c> when no
/// single-parameter <c>Add</c> exists.
/// </description>
/// </item>
/// </list>
/// <para>
/// Only IL-only assemblies are accepted; the mono-nx SDK's <c>net9.0-libnx-Debug-arm64/System.Private.Xml.dll</c> is
/// IL-only. The patched assembly must be placed in the SDK copy used by <c>scripts/stage_aot.sh</c> (the script's
/// default <c>patch-bcl</c> step does this automatically and restores the SDK on exit) so ILLink trims and
/// mono-aot-cross compiles the patched IL.
/// </para>
/// </remarks>
public static partial class SystemPrivateXmlBclPatch
{
    /// <summary>Simple assembly name expected for the patched BCL assembly.</summary>
    public const string AssemblyName = "System.Private.Xml";

    private const string WriterTypeName = "System.Xml.Serialization.ReflectionXmlSerializationWriter";
    private const string ReaderTypeName = "System.Xml.Serialization.ReflectionXmlSerializationReader";
    private const string WriteStructMethodName = "WriteStructMethod";
    private const string AddObjectsMethodName = "AddObjectsIntoTargetCollection";
    private const string WriteLiteralStructMethodName = "WriteLiteralStructMethod";
    private const string ResolveAddMethodName = "ResolveAddMethod";
    private const string GetExistingCollectionName = "GetExistingCollection";
    private const string IsReadOnlyPropertyMemberName = "IsReadOnlyPropertyMember";
    private const string AddMethodName = "Add";

    // BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly (same lookup as
    // ReflectionXmlSerializationReader.GetDefaultConstructor).
    private const sbyte DefaultConstructorFlags = 54;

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


            if (!TryPatchWriter(module, out BclPatchChange? writerChange, out bool _, out string? writerError))
            {
                return Failed(inputPath, writerError!);
            }

            if (!TryPatchReader(module, out IReadOnlyList<BclPatchChange> readerChanges, out string? readerError))
            {
                return Failed(inputPath, readerError!);
            }

            var changes = new List<BclPatchChange>();
            if (writerChange is not null)
            {
                changes.Add(writerChange);
            }

            changes.AddRange(readerChanges);

            if (!TryPatchPerf(module, out IReadOnlyList<BclPatchChange> perfChanges, out string? perfError))
            {
                return Failed(inputPath, perfError!);
            }

            changes.AddRange(perfChanges);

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
            if (CallsHelper(writeStruct, GetShouldSerializeMethodCachedName, parameterCount: 2))
            {
                // The performance patch already replaced both ShouldSerialize lookups with the cached helper.
                patched = true;
                return true;
            }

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

    private static bool TryPatchReader(ModuleDefinition module, out IReadOnlyList<BclPatchChange> changes, out string? error)
    {
        changes = [];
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

        MethodDefinition? writeLiteral = readerType.Methods.FirstOrDefault(static method => method.Name == WriteLiteralStructMethodName && method.HasBody);
        if (writeLiteral is null)
        {
            error = $"Method '{ReaderTypeName}.{WriteLiteralStructMethodName}' was not found in this assembly.";
            return false;
        }

        // ResolveAddMethod has two overloads: (Type, List<object>) for AddObjectsIntoTargetCollection and (Type) for
        // WriteLiteralStructMethod. Every edit is checked separately so an assembly patched by an older patch version
        // (which only has the original two edits) receives the newer edits instead of reporting AlreadyPatched.
        MethodDefinition? addObjectsHelper = FindHelper(readerType, ResolveAddMethodName, parameterCount: 2);
        MethodDefinition? singleHelper = FindHelper(readerType, ResolveAddMethodName, parameterCount: 1);
        MethodDefinition? existingHelper = FindHelper(readerType, GetExistingCollectionName, parameterCount: 3);
        MethodDefinition? readOnlyHelper = FindHelper(readerType, IsReadOnlyPropertyMemberName, parameterCount: 1);

        bool addObjectsPatched = CallsHelper(addObjects, ResolveAddMethodName, parameterCount: 2);
        bool writeLiteralPatched = CallsHelper(writeLiteral, ResolveAddMethodName, parameterCount: 1);
        bool getExistingCalled = CallsHelper(writeLiteral, GetExistingCollectionName, parameterCount: 3);
        bool readOnlyCalled = CallsHelper(writeLiteral, IsReadOnlyPropertyMemberName, parameterCount: 1);
        bool reusePatched = getExistingCalled && readOnlyCalled;
        if (getExistingCalled != readOnlyCalled)
        {
            error = $"'{ReaderTypeName}.{WriteLiteralStructMethodName}' carries only one of GetExistingCollection / IsReadOnlyPropertyMember; refusing to patch a partially patched assembly.";
            return false;
        }
        if (addObjectsPatched && addObjectsHelper is null)
        {
            error = $"'{ReaderTypeName}.{AddObjectsMethodName}' already calls ResolveAddMethod but the ResolveAddMethod(Type, List<object>) helper is missing; refusing to patch an inconsistent assembly.";
            return false;
        }

        if (writeLiteralPatched && singleHelper is null)
        {
            error = $"'{ReaderTypeName}.{WriteLiteralStructMethodName}' already calls ResolveAddMethod but the ResolveAddMethod(Type) helper is missing; refusing to patch an inconsistent assembly.";
            return false;
        }

        if (reusePatched && existingHelper is null)
        {
            error = $"'{ReaderTypeName}.{WriteLiteralStructMethodName}' already calls GetExistingCollection but the GetExistingCollection(object, MemberInfo, Type) helper is missing; refusing to patch an inconsistent assembly.";
            return false;
        }

        if (reusePatched && readOnlyHelper is null)
        {
            error = $"'{ReaderTypeName}.{WriteLiteralStructMethodName}' already calls IsReadOnlyPropertyMember but the IsReadOnlyPropertyMember(MemberInfo) helper is missing; refusing to patch an inconsistent assembly.";
            return false;
        }

        (Instruction NameLoad, Instruction GetMethodCall)? addObjectsSite = null;
        (Instruction NameLoad, Instruction GetMethodCall)? writeLiteralSite = null;
        if (!addObjectsPatched)
        {
            addObjectsSite = FindAddMethodLookup(addObjects);
            if (addObjectsSite is null)
            {
                error = $"The Type.GetMethod(\"Add\") lookup pattern was not found in '{ReaderTypeName}.{AddObjectsMethodName}'.";
                return false;
            }

            if (IsControlFlowTarget(addObjects, addObjectsSite.Value.NameLoad) || IsControlFlowTarget(addObjects, addObjectsSite.Value.GetMethodCall))
            {
                error = $"A branch or exception handler targets the Add lookup instructions in '{ReaderTypeName}.{AddObjectsMethodName}'; refusing to patch in place.";
                return false;
            }
        }

        if (!writeLiteralPatched)
        {
            writeLiteralSite = FindAddMethodLookup(writeLiteral);
            if (writeLiteralSite is null)
            {
                error = $"The Type.GetMethod(\"Add\") lookup pattern was not found in '{ReaderTypeName}.{WriteLiteralStructMethodName}'.";
                return false;
            }

            if (IsControlFlowTarget(writeLiteral, writeLiteralSite.Value.NameLoad) || IsControlFlowTarget(writeLiteral, writeLiteralSite.Value.GetMethodCall))
            {
                error = $"A branch or exception handler targets the Add lookup instructions in '{ReaderTypeName}.{WriteLiteralStructMethodName}'; refusing to patch in place.";
                return false;
            }
        }

        CollectionMaterializationSite? materializationSite = null;
        if (!reusePatched)
        {
            materializationSite = FindCollectionMaterializationSite(writeLiteral);
            if (materializationSite is null)
            {
                error = $"The collection materialization site (SetCollectionObjectWithCollectionMember with a null collection temporary) was not found or is ambiguous in '{ReaderTypeName}.{WriteLiteralStructMethodName}'.";
                return false;
            }
        }

        if (addObjectsPatched && writeLiteralPatched && reusePatched)
        {
            return true;
        }

        MethodReferences references = ResolveReferences(module, addObjects);
        var applied = new List<BclPatchChange>();

        // targetCollectionType.GetMethod("Add")  ->  ResolveAddMethod(targetCollectionType, sourceCollection)
        if (addObjectsSite is { } firstSite)
        {
            addObjectsHelper ??= CreateResolveAddMethod(module, references);
            if (!readerType.Methods.Contains(addObjectsHelper))
            {
                readerType.Methods.Add(addObjectsHelper);
            }

            firstSite.NameLoad.OpCode = OpCodes.Ldarg_1;
            firstSite.NameLoad.Operand = null;
            firstSite.GetMethodCall.OpCode = OpCodes.Call;
            firstSite.GetMethodCall.Operand = addObjectsHelper;
            applied.Add(new BclPatchChange(
                $"{ReaderTypeName}::{AddObjectsMethodName}",
                "Replace targetCollectionType.GetMethod(\"Add\") with ResolveAddMethod(targetCollectionType, sourceCollection) and add the private static ResolveAddMethod(Type, List<object>) helper.",
                $"patched IL_{firstSite.GetMethodCall.Offset:x4}; helper has {addObjectsHelper.Body.Instructions.Count} instructions"));
        }

        // mapping.TypeDesc.Type.GetMethod("Add")  ->  ResolveAddMethod(mapping.TypeDesc.Type)
        if (writeLiteralSite is { } secondSite)
        {
            singleHelper ??= CreateResolveSingleAddMethod(module, references);
            if (!readerType.Methods.Contains(singleHelper))
            {
                readerType.Methods.Add(singleHelper);
            }

            secondSite.NameLoad.OpCode = OpCodes.Nop;
            secondSite.NameLoad.Operand = null;
            secondSite.GetMethodCall.OpCode = OpCodes.Call;
            secondSite.GetMethodCall.Operand = singleHelper;
            applied.Add(new BclPatchChange(
                $"{ReaderTypeName}::{WriteLiteralStructMethodName}",
                "Replace mapping.TypeDesc.Type.GetMethod(\"Add\") with ResolveAddMethod(mapping.TypeDesc.Type) and add the private static ResolveAddMethod(Type) helper so read-only array-like properties of types with overloaded Add (Stardew NetDictionary) do not throw AmbiguousMatchException while building the member map.",
                $"patched IL_{secondSite.GetMethodCall.Offset:x4}; helper has {singleHelper.Body.Instructions.Count} instructions"));
        }

        // object collection = null; SetCollectionObjectWithCollectionMember(ref collection, ...)
        //   ->  object collection = GetExistingCollection(o, memberInfo, mapping.TypeDesc.Type);
        if (materializationSite is { } thirdSite)
        {
            existingHelper ??= CreateGetExistingCollectionHelper(module, references);
            if (!readerType.Methods.Contains(existingHelper))
            {
                readerType.Methods.Add(existingHelper);
            }

            readOnlyHelper ??= CreateIsReadOnlyPropertyMemberHelper(module, references);
            if (!readerType.Methods.Contains(readOnlyHelper))
            {
                readerType.Methods.Add(readOnlyHelper);
            }

            ILProcessor il = writeLiteral.Body.GetILProcessor();
            // object value = GetExistingCollection(o, memberInfo, member.Mapping.TypeDesc.Type);
            foreach (Instruction template in thirdSite.ObjectSource)
            {
                il.InsertBefore(thirdSite.NullLoad, CloneInstruction(template));
            }

            il.InsertBefore(thirdSite.NullLoad, CloneInstruction(thirdSite.MemberInfoLoad));
            foreach (Instruction template in thirdSite.CollectionTypeSource)
            {
                il.InsertBefore(thirdSite.NullLoad, CloneInstruction(template));
            }

            il.InsertBefore(thirdSite.NullLoad, il.Create(OpCodes.Call, existingHelper));
            il.Remove(thirdSite.NullLoad);
            // if (IsReadOnlyPropertyMember(memberInfo)) skip the setter call: items were added into the existing instance.
            il.InsertBefore(thirdSite.AfterCall, il.Create(OpCodes.Ldloc, thirdSite.MemberInfoVariable));
            il.InsertBefore(thirdSite.AfterCall, il.Create(OpCodes.Call, readOnlyHelper));
            il.InsertBefore(thirdSite.AfterCall, il.Create(OpCodes.Brtrue, thirdSite.SkipTarget));
            // The inserted sequences grow the method body; Cecil keeps short branch opcodes as read, so a short branch
            // whose target just moved past +-127 bytes would overflow. Widen every short branch in this method.
            WidenShortBranches(writeLiteral);
            applied.Add(new BclPatchChange(
                $"{ReaderTypeName}::{WriteLiteralStructMethodName}",
                "Before materializing an array-like member, seed the collection temporary with GetExistingCollection(o, memberInfo, memberInfoType) and skip the setter call for get-only property members (IsReadOnlyPropertyMember); add the private static GetExistingCollection(object, MemberInfo, Type) and IsReadOnlyPropertyMember(MemberInfo) helpers. Members whose collection type has no parameterless constructor (Stardew OverlaidDictionary on GameLocation.objects) or whose collection property is get-only (Stardew LibraryMuseum.museumPieces) then add into the instance created by the owner's constructor instead of failing in ReflectionCreateObject / PropertyInfo.SetValue.",
                $"patched IL_{thirdSite.StoreLocal.Offset:x4}; helpers have {existingHelper.Body.Instructions.Count} and {readOnlyHelper.Body.Instructions.Count} instructions"));
        }

        changes = applied;
        return true;
    }

    private static MethodDefinition? FindHelper(TypeDefinition readerType, string name, int parameterCount) =>
        readerType.Methods.FirstOrDefault(method => method.Name == name && method.Parameters.Count == parameterCount && method.HasBody);

    private static bool CallsHelper(MethodDefinition method, string name, int parameterCount) =>
        method.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference called
            && called.Name == name
            && called.Parameters.Count == parameterCount);

    private static (Instruction NameLoad, Instruction GetMethodCall)? FindAddMethodLookup(MethodDefinition method)
    {
        Mono.Collections.Generic.Collection<Instruction> instructions = method.Body.Instructions;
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
                && instructions[next].OpCode.Code is Code.Call or Code.Callvirt
                && instructions[next].Operand is MethodReference called
                && called.Name == "GetMethod"
                && called.DeclaringType.FullName == "System.Type"
                && called.Parameters.Count == 1)
            {
                return (instruction, instructions[next]);
            }
        }

        return null;
    }

    private sealed record CollectionMaterializationSite(
        Instruction NullLoad,
        Instruction StoreLocal,
        Instruction LoadLocalAddress,
        IReadOnlyList<Instruction> ObjectSource,
        Instruction MemberInfoLoad,
        IReadOnlyList<Instruction> CollectionTypeSource,
        Instruction AfterCall,
        VariableDefinition MemberInfoVariable,
        Instruction SkipTarget);

    /// <summary>
    /// Finds the collection materialization in <c>WriteLiteralStructMethod</c>:
    /// <c>object value = null; ... SetCollectionObjectWithCollectionMember(ref value, member.Collection, member.Mapping.TypeDesc.Type);</c>.
    /// </summary>
    private static CollectionMaterializationSite? FindCollectionMaterializationSite(MethodDefinition method)
    {
        Mono.Collections.Generic.Collection<Instruction> instructions = method.Body.Instructions;
        int callIndex = -1;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].Operand is MethodReference called
                && called.Name == "SetCollectionObjectWithCollectionMember"
                && called.DeclaringType.FullName == ReaderTypeName)
            {
                if (callIndex >= 0)
                {
                    return null;
                }

                callIndex = i;
            }
        }

        if (callIndex < 0)
        {
            return null;
        }

        // First argument: ldloca valueLocal, preceded by stloc valueLocal and ldnull.
        int addressIndex = PreviousNonNop(instructions, callIndex - 1);
        while (addressIndex >= 0 && !(TryGetLocal(instructions[addressIndex], out _, out bool addressCandidate, out bool storeCandidate) && addressCandidate && !storeCandidate))
        {
            addressIndex = PreviousNonNop(instructions, addressIndex - 1);
        }

        if (addressIndex < 0 || !TryGetLocal(instructions[addressIndex], out int collectionLocal, out bool isAddress, out bool isStore) || !isAddress || isStore)
        {
            return null;
        }

        int storeIndex = PreviousNonNop(instructions, addressIndex - 1);
        if (storeIndex < 0 || !TryGetLocal(instructions[storeIndex], out int storedLocal, out _, out bool isStore2) || !isStore2 || storedLocal != collectionLocal)
        {
            return null;
        }

        int nullIndex = PreviousNonNop(instructions, storeIndex - 1);
        if (nullIndex < 0 || instructions[nullIndex].OpCode.Code != Code.Ldnull)
        {
            return null;
        }

        // Second argument: ldloc memberLocal; ldfld Member::Collection.
        int arg2Start = NextNonNop(instructions, addressIndex + 1);
        if (arg2Start < 0 || arg2Start + 1 >= callIndex)
        {
            return null;
        }

        if (!TryGetLocal(instructions[arg2Start], out int memberLocal, out _, out bool memberIsStore) || memberIsStore)
        {
            return null;
        }

        if (instructions[arg2Start + 1].Operand is not FieldReference collectionField || collectionField.Name != "Collection")
        {
            return null;
        }

        // Third argument: ldloc memberLocal; ldfld Member::Mapping; callvirt get_TypeDesc; callvirt get_Type (kept as a template).
        int arg3Start = arg2Start + 2;
        while (arg3Start < callIndex && instructions[arg3Start].OpCode.Code == Code.Nop)
        {
            arg3Start++;
        }

        if (arg3Start >= callIndex)
        {
            return null;
        }

        var collectionTypeSource = new List<Instruction>();
        for (int i = arg3Start; i < callIndex; i++)
        {
            collectionTypeSource.Add(instructions[i]);
        }

        if (!TryGetLocal(collectionTypeSource[0], out int memberLocal2, out _, out _) || memberLocal2 != memberLocal)
        {
            return null;
        }

        if (!collectionTypeSource.Any(static instruction => instruction.Operand is FieldReference field && field.Name == "Mapping"))
        {
            return null;
        }

        if (collectionTypeSource[^1].Operand is not MethodReference typeGetter
            || typeGetter.Name != "get_Type"
            || typeGetter.Parameters.Count != 0
            || typeGetter.ReturnType.FullName != "System.Type")
        {
            return null;
        }

        // MemberInfo local: <call Type.GetMember(string)> stloc a; ldloc a; ldc.i4.0; ldelem.ref; stloc b.
        int memberInfoLocal = -1;
        for (int i = callIndex - 1; i >= 0 && memberInfoLocal < 0; i--)
        {
            if (instructions[i].Operand is MethodReference getMember
                && getMember.Name == "GetMember"
                && getMember.DeclaringType.FullName == "System.Type"
                && getMember.Parameters.Count == 1)
            {
                int j = NextNonNop(instructions, i + 1);
                if (j < 0 || j + 2 >= callIndex)
                {
                    continue;
                }

                // Release builds index the array inline (<call GetMember>; ldc.i4.0; ldelem.ref; stloc b); Debug builds
                // spill it first (<call GetMember>; stloc a; ldloc a; ldc.i4.0; ldelem.ref; stloc b).
                if (TryGetLocal(instructions[j], out int got, out _, out bool gotStore) && gotStore
                    && TryGetLocal(instructions[j + 1], out int loaded, out _, out _) && loaded == got)
                {
                    j += 2;
                }

                if (j + 2 >= callIndex
                    || instructions[j].OpCode.Code != Code.Ldc_I4_0
                    || instructions[j + 1].OpCode.Code != Code.Ldelem_Ref)
                {
                    continue;
                }

                if (TryGetLocal(instructions[j + 2], out int memberInfo, out _, out bool memberInfoStore) && memberInfoStore)
                {
                    memberInfoLocal = memberInfo;
                }
            }
        }

        if (memberInfoLocal < 0)
        {
            return null;
        }

        // Object source: the instructions between the call and the next load of the MemberInfo local
        // (ldloc displayClass; ldfld displayClass.o in the BCL, ldarg.0 for a plain parameter in fixtures).
        int memberInfoLoadIndex = -1;
        for (int i = callIndex + 1; i < instructions.Count; i++)
        {
            if (TryGetLocal(instructions[i], out int local, out _, out _) && local == memberInfoLocal)
            {
                memberInfoLoadIndex = i;
                break;
            }

            if (instructions[i].OpCode.Code is Code.Br or Code.Br_S or Code.Ret or Code.Throw or Code.Leave or Code.Leave_S)
            {
                break;
            }
        }

        if (memberInfoLoadIndex < 0)
        {
            return null;
        }

        var objectSource = new List<Instruction>();
        for (int i = callIndex + 1; i < memberInfoLoadIndex; i++)
        {
            if (instructions[i].OpCode.Code != Code.Nop)
            {
                objectSource.Add(instructions[i]);
            }
        }

        if (objectSource.Count == 0)
        {
            return null;
        }

        foreach (Instruction candidate in new[] { instructions[nullIndex], instructions[storeIndex], instructions[addressIndex] })
        {
            if (IsControlFlowTarget(method, candidate))
            {
                return null;
            }
        }

        // Setter invocation right after the call: <o>; ldloc memberInfo; callvirt get_Name; call GetSetMemberValueDelegate;
        // stloc setter; ldloc setter; <o>; ldloc value; callvirt SetMemberValueDelegate::Invoke; skipTarget...
        int invokeIndex = -1;
        for (int i = memberInfoLoadIndex + 1; i < instructions.Count && i <= memberInfoLoadIndex + 12; i++)
        {
            if (instructions[i].OpCode.Code is Code.Call or Code.Callvirt
                && instructions[i].Operand is MethodReference invoke
                && invoke.Name == "Invoke"
                && invoke.DeclaringType.FullName.EndsWith("SetMemberValueDelegate", StringComparison.Ordinal))
            {
                invokeIndex = i;
                break;
            }
        }

        if (invokeIndex < 0)
        {
            return null;
        }

        int skipIndex = NextNonNop(instructions, invokeIndex + 1);
        if (skipIndex < 0 || callIndex + 1 >= instructions.Count)
        {
            return null;
        }

        foreach (Instruction candidate in new[] { instructions[invokeIndex], instructions[callIndex + 1] })
        {
            if (IsControlFlowTarget(method, candidate))
            {
                return null;
            }
        }

        return new CollectionMaterializationSite(
            instructions[nullIndex],
            instructions[storeIndex],
            instructions[addressIndex],
            objectSource,
            instructions[memberInfoLoadIndex],
            collectionTypeSource,
            instructions[callIndex + 1],
            method.Body.Variables[memberInfoLocal],
            instructions[skipIndex]);
    }

    private static int PreviousNonNop(Mono.Collections.Generic.Collection<Instruction> instructions, int index)
    {
        while (index >= 0 && instructions[index].OpCode.Code == Code.Nop)
        {
            index--;
        }

        return index;
    }

    private static int NextNonNop(Mono.Collections.Generic.Collection<Instruction> instructions, int index)
    {
        while (index < instructions.Count && instructions[index].OpCode.Code == Code.Nop)
        {
            index++;
        }

        return index < instructions.Count ? index : -1;
    }

    private static bool TryGetLocal(Instruction instruction, out int index, out bool isAddress, out bool isStore)
    {
        index = -1;
        isAddress = false;
        isStore = false;
        switch (instruction.OpCode.Code)
        {
            case Code.Ldloc_0: index = 0; return true;
            case Code.Ldloc_1: index = 1; return true;
            case Code.Ldloc_2: index = 2; return true;
            case Code.Ldloc_3: index = 3; return true;
            case Code.Ldloc_S:
            case Code.Ldloc:
                index = ((VariableDefinition)instruction.Operand).Index;
                return true;
            case Code.Ldloca_S:
            case Code.Ldloca:
                index = ((VariableDefinition)instruction.Operand).Index;
                isAddress = true;
                return true;
            case Code.Stloc_0: index = 0; isStore = true; return true;
            case Code.Stloc_1: index = 1; isStore = true; return true;
            case Code.Stloc_2: index = 2; isStore = true; return true;
            case Code.Stloc_3: index = 3; isStore = true; return true;
            case Code.Stloc_S:
            case Code.Stloc:
                index = ((VariableDefinition)instruction.Operand).Index;
                isStore = true;
                return true;
            default:
                return false;
        }
    }

    private static void WidenShortBranches(MethodDefinition method)
    {
        foreach (Instruction instruction in method.Body.Instructions)
        {
            OpCode? wide = instruction.OpCode.Code switch
            {
                Code.Br_S => OpCodes.Br,
                Code.Brfalse_S => OpCodes.Brfalse,
                Code.Brtrue_S => OpCodes.Brtrue,
                Code.Beq_S => OpCodes.Beq,
                Code.Bge_S => OpCodes.Bge,
                Code.Bgt_S => OpCodes.Bgt,
                Code.Ble_S => OpCodes.Ble,
                Code.Blt_S => OpCodes.Blt,
                Code.Bne_Un_S => OpCodes.Bne_Un,
                Code.Bge_Un_S => OpCodes.Bge_Un,
                Code.Bgt_Un_S => OpCodes.Bgt_Un,
                Code.Ble_Un_S => OpCodes.Ble_Un,
                Code.Blt_Un_S => OpCodes.Blt_Un,
                Code.Leave_S => OpCodes.Leave,
                _ => null,
            };
            if (wide is { } opCode)
            {
                instruction.OpCode = opCode;
            }
        }
    }

    private static Instruction CloneInstruction(Instruction instruction) => instruction.Operand switch
    {
        null => Instruction.Create(instruction.OpCode),
        VariableDefinition variable => Instruction.Create(instruction.OpCode, variable),
        ParameterDefinition parameter => Instruction.Create(instruction.OpCode, parameter),
        MethodReference method => Instruction.Create(instruction.OpCode, method),
        FieldReference field => Instruction.Create(instruction.OpCode, field),
        TypeReference type => Instruction.Create(instruction.OpCode, type),
        string text => Instruction.Create(instruction.OpCode, text),
        sbyte sb => Instruction.Create(instruction.OpCode, sb),
        byte b => Instruction.Create(instruction.OpCode, b),
        int i => Instruction.Create(instruction.OpCode, i),
        long l => Instruction.Create(instruction.OpCode, l),
        float f => Instruction.Create(instruction.OpCode, f),
        double d => Instruction.Create(instruction.OpCode, d),
        _ => throw new NotSupportedException($"Cannot clone an instruction with a {instruction.Operand.GetType().Name} operand."),
    };

    private static MethodDefinition CreateGetExistingCollectionHelper(ModuleDefinition module, MethodReferences references)
    {
        var helper = new MethodDefinition(
            GetExistingCollectionName,
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
            references.Object);
        helper.Parameters.Add(new ParameterDefinition("o", ParameterAttributes.None, references.Object));
        helper.Parameters.Add(new ParameterDefinition("memberInfo", ParameterAttributes.None, references.MemberInfo));
        helper.Parameters.Add(new ParameterDefinition("collectionType", ParameterAttributes.None, references.Type));
        helper.Body = new MethodBody(helper) { InitLocals = true, MaxStackSize = 4 };

        var constructor = new VariableDefinition(references.TypeGetConstructor.ReturnType);
        var property = new VariableDefinition(references.PropertyInfo);
        helper.Body.Variables.Add(constructor);
        helper.Body.Variables.Add(property);
        ILProcessor il = helper.Body.GetILProcessor();
        Instruction checkReadOnly = il.Create(OpCodes.Ldarg_1);
        Instruction returnNull = il.Create(OpCodes.Ldnull);

        // if (!collectionType.IsValueType && !collectionType.IsArray)
        // {
        //     ConstructorInfo constructor = collectionType.GetConstructor(54, null, new Type[0], null);
        //     if (constructor == null) return GetMemberValue(o, memberInfo);
        // }
        il.Append(il.Create(OpCodes.Ldarg_2));
        il.Append(il.Create(OpCodes.Callvirt, references.TypeIsValueType));
        il.Append(il.Create(OpCodes.Brtrue, checkReadOnly));
        il.Append(il.Create(OpCodes.Ldarg_2));
        il.Append(il.Create(OpCodes.Callvirt, references.TypeIsArray));
        il.Append(il.Create(OpCodes.Brtrue, checkReadOnly));
        il.Append(il.Create(OpCodes.Ldarg_2));
        il.Append(il.Create(OpCodes.Ldc_I4_S, DefaultConstructorFlags));
        il.Append(il.Create(OpCodes.Ldnull));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Newarr, references.Type));
        il.Append(il.Create(OpCodes.Ldnull));
        il.Append(il.Create(OpCodes.Callvirt, references.TypeGetConstructor));
        il.Append(il.Create(OpCodes.Stloc, constructor));
        il.Append(il.Create(OpCodes.Ldloc, constructor));
        il.Append(il.Create(OpCodes.Brtrue, checkReadOnly));
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Ldarg_1));
        il.Append(il.Create(OpCodes.Call, references.GetMemberValue));
        il.Append(il.Create(OpCodes.Ret));
        // PropertyInfo property = memberInfo as PropertyInfo;
        // if (property != null && property.SetMethod == null) return GetMemberValue(o, memberInfo);
        il.Append(checkReadOnly);
        il.Append(il.Create(OpCodes.Isinst, references.PropertyInfo));
        il.Append(il.Create(OpCodes.Stloc, property));
        il.Append(il.Create(OpCodes.Ldloc, property));
        il.Append(il.Create(OpCodes.Brfalse, returnNull));
        il.Append(il.Create(OpCodes.Ldloc, property));
        il.Append(il.Create(OpCodes.Callvirt, references.PropertyInfoGetSetMethod));
        il.Append(il.Create(OpCodes.Brtrue, returnNull));
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Ldarg_1));
        il.Append(il.Create(OpCodes.Call, references.GetMemberValue));
        il.Append(il.Create(OpCodes.Ret));
        il.Append(returnNull);
        il.Append(il.Create(OpCodes.Ret));
        return helper;
    }

    private static MethodDefinition CreateIsReadOnlyPropertyMemberHelper(ModuleDefinition module, MethodReferences references)
    {
        var helper = new MethodDefinition(
            IsReadOnlyPropertyMemberName,
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.TypeSystem.Boolean);
        helper.Parameters.Add(new ParameterDefinition("memberInfo", ParameterAttributes.None, references.MemberInfo));
        helper.Body = new MethodBody(helper) { InitLocals = true, MaxStackSize = 2 };

        var property = new VariableDefinition(references.PropertyInfo);
        helper.Body.Variables.Add(property);
        ILProcessor il = helper.Body.GetILProcessor();
        Instruction returnFalse = il.Create(OpCodes.Ldc_I4_0);

        // PropertyInfo property = memberInfo as PropertyInfo;
        // return property != null && property.SetMethod == null;
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Isinst, references.PropertyInfo));
        il.Append(il.Create(OpCodes.Stloc, property));
        il.Append(il.Create(OpCodes.Ldloc, property));
        il.Append(il.Create(OpCodes.Brfalse, returnFalse));
        il.Append(il.Create(OpCodes.Ldloc, property));
        il.Append(il.Create(OpCodes.Callvirt, references.PropertyInfoGetSetMethod));
        il.Append(il.Create(OpCodes.Brtrue, returnFalse));
        il.Append(il.Create(OpCodes.Ldc_I4_1));
        il.Append(il.Create(OpCodes.Ret));
        il.Append(returnFalse);
        il.Append(il.Create(OpCodes.Ret));
        return helper;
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

    private static MethodDefinition CreateResolveSingleAddMethod(ModuleDefinition module, MethodReferences references)
    {
        var helper = new MethodDefinition(
            ResolveAddMethodName,
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
            references.MethodInfo);
        helper.Parameters.Add(new ParameterDefinition("targetCollectionType", ParameterAttributes.None, references.Type));
        helper.Body = new MethodBody(helper) { InitLocals = true, MaxStackSize = 8 };

        var methods = new VariableDefinition(new ArrayType(references.MethodInfo));
        var index = new VariableDefinition(references.Int32);
        var candidate = new VariableDefinition(references.MethodInfo);
        var parameters = new VariableDefinition(new ArrayType(references.ParameterInfo));
        helper.Body.Variables.Add(methods);
        helper.Body.Variables.Add(index);
        helper.Body.Variables.Add(candidate);
        helper.Body.Variables.Add(parameters);

        var loopBody = Instruction.Create(OpCodes.Nop);
        var loopContinue = Instruction.Create(OpCodes.Nop);
        var loopCheck = Instruction.Create(OpCodes.Nop);
        ILProcessor il = helper.Body.GetILProcessor();

        // MethodInfo[] methods = targetCollectionType.GetMethods(BindingFlags.Public | BindingFlags.Instance);
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Ldc_I4_S, PublicInstanceFlags));
        il.Append(il.Create(OpCodes.Callvirt, references.TypeGetMethods));
        il.Append(il.Create(OpCodes.Stloc, methods));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Stloc, index));
        il.Append(il.Create(OpCodes.Br, loopCheck));
        // for loop body: return the first public instance Add with exactly one parameter.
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
        il.Append(il.Create(OpCodes.Ldloc, candidate));
        il.Append(il.Create(OpCodes.Ret));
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
        // No single-parameter Add: keep the original Type.GetMethod("Add") behaviour.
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
            MemberInfo: memberInfo,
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
            TypeGetMethod: typeGetMethod,
            GetMemberValue: Find("System.Xml.Serialization.ReflectionXmlSerializationReader::GetMemberValue(System.Object,System.Reflection.MemberInfo)")
                ?? throw new InvalidOperationException("Required method reference 'ReflectionXmlSerializationReader.GetMemberValue(object, MemberInfo)' was not found in this System.Private.Xml build."),
            TypeIsValueType: Find("System.Type::get_IsValueType()")
                ?? new MethodReference("get_IsValueType", module.TypeSystem.Boolean, typeRef) { HasThis = true },
            TypeIsArray: Find("System.Type::get_IsArray()")
                ?? new MethodReference("get_IsArray", module.TypeSystem.Boolean, typeRef) { HasThis = true },
            TypeGetConstructor: Find("System.Type::GetConstructor(System.Reflection.BindingFlags,System.Reflection.Binder,System.Type[],System.Reflection.ParameterModifier[])")
                ?? throw new InvalidOperationException("Required method reference 'Type.GetConstructor(BindingFlags, Binder, Type[], ParameterModifier[])' was not found in this System.Private.Xml build."),
            PropertyInfo: FindType(module, "System.Reflection.PropertyInfo"),
            PropertyInfoGetSetMethod: Find("System.Reflection.PropertyInfo::get_SetMethod()")
                ?? new MethodReference("get_SetMethod", methodInfo, FindType(module, "System.Reflection.PropertyInfo")) { HasThis = true });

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

                if (sites == 0 && CountCalls(writeStruct, GetShouldSerializeMethodCachedName, parameterCount: 2) == 0)
                {
                    errors.Add($"Output verification failed: no patched Type.GetMethod(string, BindingFlags) site was found in '{WriterTypeName}.{WriteStructMethodName}'.");
                }
            }

            TypeDefinition? reader = module.GetType(ReaderTypeName);
            MethodDefinition? addObjects = reader?.Methods.FirstOrDefault(static method => method.Name == AddObjectsMethodName && method.Parameters.Count == 3 && method.HasBody);
            MethodDefinition? writeLiteral = reader?.Methods.FirstOrDefault(static method => method.Name == WriteLiteralStructMethodName && method.HasBody);
            if (reader is null || addObjects is null)
            {
                errors.Add($"Output verification failed: '{ReaderTypeName}.{AddObjectsMethodName}' was not found.");
            }
            else if (expectReaderPatched)
            {
                foreach (int parameterCount in new[] { 2, 1 })
                {
                    MethodDefinition? helper = FindHelper(reader, ResolveAddMethodName, parameterCount);
                    if (helper is null)
                    {
                        errors.Add($"Output verification failed: the '{ReaderTypeName}.{ResolveAddMethodName}' helper with {parameterCount} parameter(s) was not found.");
                    }
                }

                if (FindHelper(reader, GetExistingCollectionName, parameterCount: 3) is null)
                {
                    errors.Add($"Output verification failed: the '{ReaderTypeName}.{GetExistingCollectionName}' helper was not found.");
                }

                if (FindHelper(reader, IsReadOnlyPropertyMemberName, parameterCount: 1) is null)
                {
                    errors.Add($"Output verification failed: the '{ReaderTypeName}.{IsReadOnlyPropertyMemberName}' helper was not found.");
                }

                if (!CallsHelper(addObjects, ResolveAddMethodName, parameterCount: 2))
                {
                    errors.Add($"Output verification failed: '{ReaderTypeName}.{AddObjectsMethodName}' does not call {ResolveAddMethodName}(Type, List<object>).");
                }

                if (writeLiteral is null)
                {
                    errors.Add($"Output verification failed: '{ReaderTypeName}.{WriteLiteralStructMethodName}' was not found.");
                }
                else
                {
                    if (!CallsHelper(writeLiteral, ResolveAddMethodName, parameterCount: 1))
                    {
                        errors.Add($"Output verification failed: '{ReaderTypeName}.{WriteLiteralStructMethodName}' does not call {ResolveAddMethodName}(Type).");
                    }

                    if (FindAddMethodLookup(writeLiteral) is not null)
                    {
                        errors.Add($"Output verification failed: '{ReaderTypeName}.{WriteLiteralStructMethodName}' still calls Type.GetMethod(\"Add\").");
                    }

                    if (!CallsHelper(writeLiteral, GetExistingCollectionName, parameterCount: 3))
                    {
                        errors.Add($"Output verification failed: '{ReaderTypeName}.{WriteLiteralStructMethodName}' does not call {GetExistingCollectionName}(object, MemberInfo, Type).");
                    }

                    if (!CallsHelper(writeLiteral, IsReadOnlyPropertyMemberName, parameterCount: 1))
                    {
                        errors.Add($"Output verification failed: '{ReaderTypeName}.{WriteLiteralStructMethodName}' does not call {IsReadOnlyPropertyMemberName}(MemberInfo).");
                    }
                }

                if (expectReaderPatched)
                {
                    VerifyPerf(module, errors);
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
        TypeReference MemberInfo,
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
        MethodReference TypeGetMethod,
        MethodReference GetMemberValue,
        MethodReference TypeIsValueType,
        MethodReference TypeIsArray,
        MethodReference TypeGetConstructor,
        TypeReference PropertyInfo,
        MethodReference PropertyInfoGetSetMethod);
}
