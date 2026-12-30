using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Bcl;

/// <summary>
/// Performance edits for the .NET 9 <c>System.Private.Xml.dll</c> reflection XML serializer (applied by
/// <see cref="SystemPrivateXmlBclPatch"/> after the correctness fixes).
/// </summary>
/// <remarks>
/// <para>
/// Under mono-nx full AOT (<c>RuntimeFeature.IsDynamicCodeSupported == false</c>) the reflection serializer does the
/// same metadata lookups on every element / member of every object it reads or writes (call counts measured on the
/// real hardware saves, see <c>docs/research/save-load-performance.md</c>):
/// </para>
/// <list type="bullet">
/// <item><description>writer <c>WriteStructMethod</c> → <c>GetMemberValue(object, string)</c> → <c>Type.GetMember(name)</c> for every member of every serialized object (~142k calls for a 3 MB save);</description></item>
/// <item><description>writer <c>ShouldSerialize{Name}</c> lookup (<c>Type.GetMethod(name, 60)</c> + <c>Invoke</c>) per item when <c>CheckShouldPersist</c> is set;</description></item>
/// <item><description>reader <c>WriteLiteralStructMethod</c> → <c>GetDefaultConstructor</c> → <c>Type.GetConstructor(54, …)</c> for every created object (structs and collections, ~107k calls);</description></item>
/// <item><description>reader post-loop → <c>Type.GetMember(name)</c> per array-like member (~88k calls);</description></item>
/// <item><description>reader <c>AddObjectsIntoTargetCollection</c> → <c>ResolveAddMethod</c> → <c>Type.GetMethods(20)</c> per collection value (~89k calls);</description></item>
/// <item><description><c>GetExistingCollection</c> → <c>Type.GetConstructor(54, …)</c> per collection member (~88k calls);</description></item>
/// <item><description><c>TypeScope.GetSettableMembers</c> / <c>GetAllMembers</c> rebuild a <c>List&lt;MemberMapping&gt;</c> + array on every struct object (~17k calls each).</description></item>
/// </list>
/// <para>
/// Every one of those lookups is a pure function of (Type[, member name]) and the BCL already caches the setter
/// delegates with a static <c>Hashtable</c>; this patch adds the same kind of static <c>Hashtable</c> caches (reads
/// unlocked, writes under a <c>Monitor</c>, duplicate computation on a first-use race is harmless) so the hot loops do
/// one or two hash lookups instead of a metadata search. No observable behavior changes: the same member infos,
/// constructors, add methods and member arrays are returned.
/// </para>
/// </remarks>
public static partial class SystemPrivateXmlBclPatch
{
    private const string TypeScopeTypeName = "System.Xml.Serialization.TypeScope";
    private const string ReflectionHelperTypeName = "System.Xml.Serialization.ReflectionXmlSerializationHelper";

    private const string PerfCtorCacheField = "s_perfDefaultCtorCache";
    private const string PerfAddCacheField = "s_perfAddMethodCache";
    private const string PerfMemberCacheField = "s_perfMemberInfoCache";
    private const string PerfGetInfoCacheField = "s_perfGetInfoCache";
    private const string PerfShouldSerializeCacheField = "s_perfShouldSerializeCache";
    private const string PerfSettableCacheField = "s_perfSettableMembersCache";
    private const string PerfAllMembersCacheField = "s_perfAllMembersCache";

    private const string GetEffectiveGetInfoCachedName = "GetEffectiveGetInfoCached";
    private const string GetShouldSerializeMethodCachedName = "GetShouldSerializeMethodCached";
    private const string GetMemberInfoCachedName = "GetMemberInfoCached";
    private const string GetSingleParamAddMethodsCachedName = "GetSingleParamAddMethodsCached";

    private static bool TryPatchPerf(ModuleDefinition module, out IReadOnlyList<BclPatchChange> changes, out string? error)
    {
        changes = [];
        error = null;

        // The synthetic test fixture (FixtureSystemPrivateXml) mirrors only the correctness-relevant methods and has
        // no TypeScope; the real SDK/desktop System.Private.Xml.dll always has it and every edit below is mandatory.
        TypeDefinition? typeScope = module.GetType(TypeScopeTypeName);
        if (typeScope is null)
        {
            return true;
        }

        TypeDefinition? writer = module.GetType(WriterTypeName);
        TypeDefinition? reader = module.GetType(ReaderTypeName);
        MethodDefinition? addObjects = reader?.Methods.FirstOrDefault(static method => method.Name == AddObjectsMethodName && method.Parameters.Count == 3 && method.HasBody);
        if (writer is null || reader is null || addObjects is null)
        {
            error = $"Performance patch prerequisites missing: '{WriterTypeName}'/'{ReaderTypeName}.{AddObjectsMethodName}' were not found.";
            return false;
        }

        try
        {
            var context = new PerfContext(module, ResolveReferences(module, addObjects), writer, reader, typeScope);
            var applied = new List<BclPatchChange>();
            var edits = new (string Name, Func<PerfContext, BclPatchChange?> Edit)[]
            {
                ("writer GetMemberValue cache", PatchWriterGetMemberValue),
                ("writer ShouldSerialize cache", PatchWriterShouldSerializeLookup),
                ("reader GetDefaultConstructor cache", PatchReaderGetDefaultConstructor),
                ("reader GetExistingCollection ctor cache", PatchReaderGetExistingCollection),
                ("reader ResolveAddMethod cache", PatchReaderResolveAddMethod),
                ("reader WriteLiteralStructMethod member lookup cache", PatchReaderWriteLiteralMemberLookup),
                ("TypeScope member list caches", PatchTypeScopeCaches),
            };

            foreach ((string name, Func<PerfContext, BclPatchChange?> edit) in edits)
            {
                BclPatchChange? change = edit(context);
                if (change is not null)
                {
                    applied.Add(change);
                }
            }

            changes = applied;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            error = $"BCL performance patch failed: {ex.Message}";
            return false;
        }
    }

    private static void VerifyPerf(ModuleDefinition module, List<string> errors)
    {
        if (module.GetType(TypeScopeTypeName) is null)
        {
            return;
        }

        TypeDefinition? writer = module.GetType(WriterTypeName);
        TypeDefinition? reader = module.GetType(ReaderTypeName);
        TypeDefinition? typeScope = module.GetType(TypeScopeTypeName);
        if (writer is null || reader is null || typeScope is null)
        {
            errors.Add("Output verification failed: performance patch targets were not found.");
            return;
        }

        MethodDefinition? writerGetMemberValue = writer.Methods.FirstOrDefault(static method => method.Name == "GetMemberValue" && method.Parameters.Count == 2 && method.Parameters[1].ParameterType.FullName == "System.String" && method.HasBody);
        if (writerGetMemberValue is null || !CallsHelper(writerGetMemberValue, GetEffectiveGetInfoCachedName, parameterCount: 2) || FindHelper(writer, GetEffectiveGetInfoCachedName, parameterCount: 2) is null)
        {
            errors.Add($"Output verification failed: '{WriterTypeName}.GetMemberValue(object, string)' does not use {GetEffectiveGetInfoCachedName}(Type, string).");
        }

        MethodDefinition? writeStruct = writer.Methods.FirstOrDefault(static method => method.Name == WriteStructMethodName && method.HasBody);
        if (writeStruct is not null
            && (!CallsHelper(writeStruct, GetShouldSerializeMethodCachedName, parameterCount: 2) || CountCalls(writeStruct, GetShouldSerializeMethodCachedName, parameterCount: 2) != 2 || FindHelper(writer, GetShouldSerializeMethodCachedName, parameterCount: 2) is null))
        {
            errors.Add($"Output verification failed: '{WriterTypeName}.{WriteStructMethodName}' does not cache both ShouldSerialize{{Name}} lookups through {GetShouldSerializeMethodCachedName}(Type, string).");
        }

        MethodDefinition? getDefaultConstructor = reader.Methods.FirstOrDefault(static method => method.Name == "GetDefaultConstructor" && method.Parameters.Count == 1 && method.HasBody);
        if (getDefaultConstructor is null || !UsesField(getDefaultConstructor, PerfCtorCacheField) || FindField(reader, PerfCtorCacheField) is null)
        {
            errors.Add($"Output verification failed: '{ReaderTypeName}.GetDefaultConstructor' does not use the cached default-constructor lookup.");
        }

        MethodDefinition? getExistingCollection = FindHelper(reader, GetExistingCollectionName, parameterCount: 3);
        if (getExistingCollection is null || !CallsHelper(getExistingCollection, "GetDefaultConstructor", parameterCount: 1) || CallsTypeMethod(getExistingCollection, "GetConstructor"))
        {
            errors.Add($"Output verification failed: '{ReaderTypeName}.{GetExistingCollectionName}' does not use the cached GetDefaultConstructor.");
        }

        MethodDefinition? resolveAdd = FindHelper(reader, ResolveAddMethodName, parameterCount: 2);
        if (resolveAdd is null || !CallsHelper(resolveAdd, GetSingleParamAddMethodsCachedName, parameterCount: 1) || FindHelper(reader, GetSingleParamAddMethodsCachedName, parameterCount: 1) is null || CallsTypeMethod(resolveAdd, "GetMethods"))
        {
            errors.Add($"Output verification failed: '{ReaderTypeName}.{ResolveAddMethodName}(Type, List<object>)' does not use {GetSingleParamAddMethodsCachedName}(Type).");
        }

        MethodDefinition? writeLiteral = FindHelper(reader, WriteLiteralStructMethodName, parameterCount: 4);
        if (writeLiteral is null || !CallsHelper(writeLiteral, GetMemberInfoCachedName, parameterCount: 2) || FindHelper(reader, GetMemberInfoCachedName, parameterCount: 2) is null || CallsTypeMethod(writeLiteral, "GetMember"))
        {
            errors.Add($"Output verification failed: '{ReaderTypeName}.{WriteLiteralStructMethodName}' does not use {GetMemberInfoCachedName}(Type, string) for the collection member lookup.");
        }

        MethodDefinition? settable = typeScope.Methods.FirstOrDefault(static method => method.Name == "GetSettableMembers" && method.Parameters.Count == 1 && method.HasBody);
        MethodDefinition? allMembers = typeScope.Methods.FirstOrDefault(static method => method.Name == "GetAllMembers" && method.Parameters.Count == 1 && method.HasBody);
        if (settable is null || allMembers is null || !UsesField(settable, PerfSettableCacheField) || !UsesField(allMembers, PerfAllMembersCacheField) || FindField(typeScope, PerfSettableCacheField) is null || FindField(typeScope, PerfAllMembersCacheField) is null)
        {
            errors.Add($"Output verification failed: '{TypeScopeTypeName}.GetSettableMembers/GetAllMembers' do not use the member-list caches.");
        }
    }

    private static FieldDefinition? FindField(TypeDefinition type, string name) =>
        type.Fields.FirstOrDefault(field => field.Name == name && field.IsStatic);

    private static FieldDefinition EnsureStaticField(TypeDefinition type, string name, TypeReference fieldType)
    {
        FieldDefinition? existing = FindField(type, name);
        if (existing is not null)
        {
            return existing;
        }

        var field = new FieldDefinition(name, FieldAttributes.Private | FieldAttributes.Static, fieldType);
        type.Fields.Add(field);
        return field;
    }

    private static bool UsesField(MethodDefinition method, string fieldName) =>
        method.HasBody && method.Body.Instructions.Any(instruction => instruction.Operand is FieldReference field && field.Name == fieldName);

    private static int CountCalls(MethodDefinition method, string name, int parameterCount) =>
        method.Body.Instructions.Count(instruction => instruction.Operand is MethodReference called && called.Name == name && called.Parameters.Count == parameterCount);

    private static bool CallsTypeMethod(MethodDefinition method, string name) =>
        method.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference called
            && called.Name == name
            && called.DeclaringType.FullName == "System.Type");

    private static void ClearBody(MethodDefinition method)
    {
        method.Body.Instructions.Clear();
        method.Body.ExceptionHandlers.Clear();
        method.Body.Variables.Clear();
        method.Body.InitLocals = true;
    }

    /// <summary>Minimal IL emitter over <see cref="MethodDefinition"/> bodies.</summary>
    private sealed class IL
    {
        public readonly MethodDefinition Method;
        public readonly ILProcessor Processor;

        public IL(MethodDefinition method)
        {
            Method = method;
            Processor = method.Body.GetILProcessor();
        }

        public VariableDefinition Local(TypeReference type)
        {
            var variable = new VariableDefinition(type);
            Method.Body.Variables.Add(variable);
            return variable;
        }

        public Instruction Create(OpCode opcode, object? operand = null) => operand switch
        {
            null => Instruction.Create(opcode),
            MethodReference method => Instruction.Create(opcode, method),
            FieldReference field => Instruction.Create(opcode, field),
            TypeReference type => Instruction.Create(opcode, type),
            string text => Instruction.Create(opcode, text),
            sbyte sb => Instruction.Create(opcode, sb),
            byte b => Instruction.Create(opcode, b),
            int i => Instruction.Create(opcode, i),
            Instruction target => Instruction.Create(opcode, target),
            VariableDefinition variable => Instruction.Create(opcode, variable),
            _ => throw new NotSupportedException($"Unsupported IL operand {operand.GetType().Name}."),
        };

        public Instruction Emit(OpCode opcode, object? operand = null)
        {
            Instruction instruction = Create(opcode, operand);
            Processor.Append(instruction);
            return instruction;
        }

        public void Mark(Instruction instruction) => Processor.Append(instruction);

        public Instruction Nop() => Emit(OpCodes.Nop);

        /// <summary>Emits <c>lock (lockTable) { body() }</c> using the context Monitor references.</summary>
        public void EmitLock(VariableDefinition lockTable, PerfContext context, Action body)
        {
            Emit(OpCodes.Ldloc, lockTable);
            Emit(OpCodes.Call, context.MonitorEnter);
            Instruction tryStart = Nop();
            body();
            Instruction done = Instruction.Create(OpCodes.Nop);
            Emit(OpCodes.Leave, done);
            Instruction handlerStart = Emit(OpCodes.Ldloc, lockTable);
            Emit(OpCodes.Call, context.MonitorExit);
            Emit(OpCodes.Endfinally);
            Method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
            {
                TryStart = tryStart,
                TryEnd = handlerStart,
                HandlerStart = handlerStart,
                HandlerEnd = done,
            });
            Mark(done);
        }

        /// <summary>Emits <c>table[key] = value ?? ""</c> (the empty string is the cached-null sentinel).</summary>
        public void EmitStoreWithSentinel(PerfContext context, VariableDefinition table, Action emitKey, Action emitValue)
        {
            Emit(OpCodes.Ldloc, table);
            emitKey();
            emitValue();
            Emit(OpCodes.Dup);
            Instruction store = Create(OpCodes.Callvirt, context.HashtableSetItem);
            Emit(OpCodes.Brtrue, store);
            Emit(OpCodes.Pop);
            Emit(OpCodes.Ldstr, string.Empty);
            Mark(store);
        }
    }

    private sealed class PerfContext
    {
        public readonly ModuleDefinition Module;
        public readonly MethodReferences References;
        public readonly TypeDefinition Writer;
        public readonly TypeDefinition Reader;
        public readonly TypeDefinition TypeScope;

        public readonly TypeReference HashtableType;
        public readonly TypeReference MemberInfoType;
        public readonly TypeReference MethodInfoType;
        public readonly TypeReference ConstructorInfoType;
        public readonly TypeReference MemberMappingType;
        public readonly TypeReference StructMappingType;
        public readonly TypeReference TypeRef;
        public readonly TypeReference ObjectRef;
        public readonly TypeReference StringRef;
        public readonly TypeReference Int32Ref;

        public readonly MethodReference HashtableCtor;
        public readonly MethodReference HashtableGetItem;
        public readonly MethodReference HashtableSetItem;
        public readonly MethodReference MonitorEnter;
        public readonly MethodReference MonitorExit;
        public readonly MethodReference TypeGetMember;
        public readonly MethodReference TypeGetMethodWithFlags;
        public readonly FieldReference TypeEmptyTypes;
        public readonly MethodReference GetEffectiveGetInfo;
        public readonly MethodReference WriterGetMemberValueByInfo;

        private readonly Dictionary<string, MethodReference> _methods = new(StringComparer.Ordinal);

        public PerfContext(ModuleDefinition module, MethodReferences references, TypeDefinition writer, TypeDefinition reader, TypeDefinition typeScope)
        {
            Module = module;
            References = references;
            Writer = writer;
            Reader = reader;
            TypeScope = typeScope;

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
                            _methods.TryAdd(MethodKey(called), called);
                        }
                    }
                }
            }

            TypeRef = references.Type;
            ObjectRef = references.Object;
            StringRef = module.TypeSystem.String;
            Int32Ref = references.Int32;
            MemberInfoType = references.MemberInfo;
            MethodInfoType = references.MethodInfo;
            ConstructorInfoType = module.GetTypeReferences().FirstOrDefault(type => type.FullName == "System.Reflection.ConstructorInfo")
                ?? references.TypeGetConstructor.ReturnType;
            MemberMappingType = module.GetType("System.Xml.Serialization.MemberMapping")
                ?? throw new InvalidOperationException("Type 'System.Xml.Serialization.MemberMapping' was not found in this System.Private.Xml build.");
            StructMappingType = module.GetType("System.Xml.Serialization.StructMapping")
                ?? throw new InvalidOperationException("Type 'System.Xml.Serialization.StructMapping' was not found in this System.Private.Xml build.");
            HashtableType = FindType(module, "System.Collections.Hashtable");

            HashtableCtor = Require("System.Collections.Hashtable::.ctor()");
            HashtableGetItem = Require("System.Collections.Hashtable::get_Item(System.Object)");
            HashtableSetItem = Require("System.Collections.Hashtable::set_Item(System.Object,System.Object)");
            MonitorEnter = Require("System.Threading.Monitor::Enter(System.Object)");
            MonitorExit = Require("System.Threading.Monitor::Exit(System.Object)");
            TypeGetMember = Require("System.Type::GetMember(System.String)");
            TypeGetMethodWithFlags = Require("System.Type::GetMethod(System.String,System.Reflection.BindingFlags)");
            GetEffectiveGetInfo = Require($"{ReflectionHelperTypeName}::GetEffectiveGetInfo(System.Type,System.String)");
            WriterGetMemberValueByInfo = Require($"{WriterTypeName}::GetMemberValue(System.Object,System.Reflection.MemberInfo)");
            TypeEmptyTypes = FindFieldReference(module, "System.Type::EmptyTypes")
                ?? throw new InvalidOperationException("Field reference 'System.Type::EmptyTypes' was not found in this System.Private.Xml build.");
        }

        private static FieldReference? FindFieldReference(ModuleDefinition module, string key)
        {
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
                        if (instruction.Operand is FieldReference field && $"{field.DeclaringType.FullName}::{field.Name}" == key)
                        {
                            return field;
                        }
                    }
                }
            }

            return null;
        }

        public MethodReference Require(string key) =>
            _methods.TryGetValue(key, out MethodReference? method)
                ? method
                : throw new InvalidOperationException($"Required method reference '{key}' was not found in this System.Private.Xml build.");

        public FieldDefinition AddField(TypeDefinition type, string name, TypeReference fieldType) => EnsureStaticField(type, name, fieldType);

        public MethodDefinition AddHelper(TypeDefinition owner, string name, TypeReference returnType, params (string Name, TypeReference Type)[] parameters)
        {
            MethodDefinition? existing = FindHelper(owner, name, parameters.Length);
            if (existing is not null)
            {
                return existing;
            }

            var helper = new MethodDefinition(name, MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, returnType);
            foreach ((string parameterName, TypeReference parameterType) in parameters)
            {
                helper.Parameters.Add(new ParameterDefinition(parameterName, ParameterAttributes.None, parameterType));
            }

            helper.Body = new MethodBody(helper) { InitLocals = true, MaxStackSize = 8 };
            owner.Methods.Add(helper);
            return helper;
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Writer: cache GetEffectiveGetInfo(Type, name) and ShouldSerialize{Name} method lookups.
    // ------------------------------------------------------------------------------------------------------------

    private static BclPatchChange? PatchWriterGetMemberValue(PerfContext context)
    {
        MethodDefinition getMemberValue = context.Writer.Methods.FirstOrDefault(static method =>
            method.Name == "GetMemberValue" && method.Parameters.Count == 2 && method.Parameters[0].ParameterType.FullName == "System.Object" && method.Parameters[1].ParameterType.FullName == "System.String" && method.HasBody)
            ?? throw new InvalidOperationException($"Method '{WriterTypeName}.GetMemberValue(object, string)' was not found in this assembly.");

        MethodDefinition? cachedHelper = FindHelper(context.Writer, GetEffectiveGetInfoCachedName, parameterCount: 2);
        if (cachedHelper is null)
        {
            context.AddField(context.Writer, PerfGetInfoCacheField, context.HashtableType);
            cachedHelper = BuildTwoLevelCacheHelper(context, context.Writer, GetEffectiveGetInfoCachedName, PerfGetInfoCacheField, context.MemberInfoType, (il, result) =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, context.GetEffectiveGetInfo);
                il.Emit(OpCodes.Stloc, result);
            });
        }

        if (CallsHelper(getMemberValue, GetEffectiveGetInfoCachedName, parameterCount: 2))
        {
            return null;
        }

        // Replace the body: GetEffectiveGetInfo(o.GetType(), memberName) -> GetEffectiveGetInfoCached(o.GetType(), memberName).
        ClearBody(getMemberValue);
        getMemberValue.Body.MaxStackSize = 4;
        var il = new IL(getMemberValue);
        VariableDefinition info = il.Local(context.MemberInfoType);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, context.References.ObjectGetType);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, cachedHelper);
        il.Emit(OpCodes.Stloc, info);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, info);
        il.Emit(OpCodes.Call, context.WriterGetMemberValueByInfo);
        il.Emit(OpCodes.Ret);

        return new BclPatchChange(
            $"{WriterTypeName}::GetMemberValue",
            $"Cache the Type.GetMember(name)-based effective member lookup in a static Hashtable ({GetEffectiveGetInfoCachedName}) instead of resolving it for every member of every written object.",
            $"body has {getMemberValue.Body.Instructions.Count} instructions; helper has {cachedHelper.Body.Instructions.Count} instructions");
    }

    private static BclPatchChange? PatchWriterShouldSerializeLookup(PerfContext context)
    {
        MethodDefinition writeStruct = context.Writer.Methods.FirstOrDefault(static method => method.Name == WriteStructMethodName && method.HasBody)
            ?? throw new InvalidOperationException($"Method '{WriterTypeName}.{WriteStructMethodName}' was not found in this assembly.");

        MethodDefinition? cachedHelper = FindHelper(context.Writer, GetShouldSerializeMethodCachedName, parameterCount: 2);
        if (cachedHelper is null)
        {
            context.AddField(context.Writer, PerfShouldSerializeCacheField, context.HashtableType);
            cachedHelper = BuildTwoLevelCacheHelper(context, context.Writer, GetShouldSerializeMethodCachedName, PerfShouldSerializeCacheField, context.MethodInfoType, (il, result) =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4_S, ShouldPersistFlagsWithoutDeclaredOnly);
                il.Emit(OpCodes.Callvirt, context.TypeGetMethodWithFlags);
                il.Emit(OpCodes.Stloc, result);
            });
        }

        Mono.Collections.Generic.Collection<Instruction> instructions = writeStruct.Body.Instructions;
        var sites = new List<(Instruction Flags, Instruction Call)>();
        for (int i = 0; i < instructions.Count; i++)
        {
            Instruction instruction = instructions[i];
            if (instruction.OpCode.Code is Code.Call or Code.Callvirt
                && instruction.Operand is MethodReference called
                && called.Name == "GetMethod"
                && called.DeclaringType.FullName == "System.Type"
                && called.Parameters.Count == 2
                && called.Parameters[1].ParameterType.FullName == "System.Reflection.BindingFlags")
            {
                int flagIndex = PreviousNonNop(instructions, i - 1);
                if (flagIndex < 0 || !TryReadFlags(instructions[flagIndex], out sbyte flags))
                {
                    throw new InvalidOperationException($"Could not read the BindingFlags argument of Type.GetMethod at IL_{instruction.Offset:x4} in '{WriterTypeName}.{WriteStructMethodName}'.");
                }

                // The helper bakes ShouldPersistFlagsWithoutDeclaredOnly (60) into its miss path and its cache
                // key is only (Type, string): any other flags would silently change the lookup semantics.
                if (flags != ShouldPersistFlagsWithoutDeclaredOnly)
                {
                    throw new InvalidOperationException(
                        $"Unexpected BindingFlags {flags} (expected {ShouldPersistFlagsWithoutDeclaredOnly}) for Type.GetMethod at IL_{instruction.Offset:x4} in '{WriterTypeName}.{WriteStructMethodName}'; refusing to replace the call with the cached helper.");
                }

                if (!HasShouldSerializeLiteralNearby(instructions, flagIndex))
                {
                    throw new InvalidOperationException(
                        $"Type.GetMethod at IL_{instruction.Offset:x4} in '{WriterTypeName}.{WriteStructMethodName}' is not a ShouldSerialize{{Name}} lookup; refusing to replace the call with the cached helper.");
                }

                if (IsControlFlowTarget(writeStruct, instructions[flagIndex]) || IsControlFlowTarget(writeStruct, instruction))
                {
                    throw new InvalidOperationException($"A branch or exception handler targets the ShouldSerialize lookup instructions in '{WriterTypeName}.{WriteStructMethodName}'; refusing to patch in place.");
                }

                sites.Add((instructions[flagIndex], instruction));
            }
        }

        if (sites.Count == 0)
        {
            return CallsHelper(writeStruct, GetShouldSerializeMethodCachedName, parameterCount: 2)
                ? null
                : throw new InvalidOperationException($"No Type.GetMethod(string, BindingFlags) site was found in '{WriterTypeName}.{WriteStructMethodName}'.");
        }

        foreach ((Instruction flagsInstruction, Instruction callInstruction) in sites)
        {
            flagsInstruction.OpCode = OpCodes.Nop;
            flagsInstruction.Operand = null;
            callInstruction.OpCode = OpCodes.Call;
            callInstruction.Operand = cachedHelper;
        }

        return new BclPatchChange(
            $"{WriterTypeName}::{WriteStructMethodName}",
            $"Replace the ShouldSerialize{{Name}} Type.GetMethod(name, BindingFlags) lookups with {GetShouldSerializeMethodCachedName}(Type, string) backed by a static Hashtable.",
            $"{sites.Count} site(s); helper has {cachedHelper.Body.Instructions.Count} instructions");
    }

    private static bool HasShouldSerializeLiteralNearby(Mono.Collections.Generic.Collection<Instruction> instructions, int index)
    {
        for (int i = index - 1; i >= 0 && i >= index - 24; i--)
        {
            if (instructions[i].OpCode.Code == Code.Ldstr
                && instructions[i].Operand is string literal
                && literal.StartsWith("ShouldSerialize", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Builds <c>private static TReturn Name(Type type, string name)</c> backed by a two-level
    /// <c>Hashtable</c> (Type -> Hashtable name -> value; empty string is the cached null sentinel).
    /// </summary>
    private static MethodDefinition BuildTwoLevelCacheHelper(PerfContext context, TypeDefinition owner, string methodName, string cacheField, TypeReference returnType, Action<IL, VariableDefinition> emitMissLookup)
    {
        MethodDefinition helper = context.AddHelper(owner, methodName, returnType, ("type", context.TypeRef), ("name", context.StringRef));
        FieldDefinition cache = FindField(owner, cacheField) ?? throw new InvalidOperationException($"Cache field '{cacheField}' was not found on '{owner.FullName}'.");
        ClearBody(helper);
        helper.Body.MaxStackSize = 8;
        var il = new IL(helper);
        VariableDefinition outer = il.Local(context.HashtableType);
        VariableDefinition inner = il.Local(context.HashtableType);
        VariableDefinition cached = il.Local(context.ObjectRef);
        VariableDefinition result = il.Local(returnType);

        // Hashtable outer = cacheField; if (outer == null) { outer = new Hashtable(); cacheField = outer; }
        il.Emit(OpCodes.Ldsfld, cache);
        il.Emit(OpCodes.Stloc, outer);
        il.Emit(OpCodes.Ldloc, outer);
        Instruction haveOuter = il.Nop();
        il.Emit(OpCodes.Brtrue, haveOuter);
        il.Emit(OpCodes.Newobj, context.HashtableCtor);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Stsfld, cache);
        il.Emit(OpCodes.Stloc, outer);
        il.Mark(haveOuter);

        // Hashtable inner = (Hashtable)outer[type];
        il.Emit(OpCodes.Ldloc, outer);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, context.HashtableGetItem);
        il.Emit(OpCodes.Castclass, context.HashtableType);
        il.Emit(OpCodes.Stloc, inner);
        il.Emit(OpCodes.Ldloc, inner);
        Instruction haveInner = il.Nop();
        il.Emit(OpCodes.Brtrue, haveInner);
        il.EmitLock(outer, context, () =>
        {
            il.Emit(OpCodes.Ldloc, outer);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, context.HashtableGetItem);
            il.Emit(OpCodes.Castclass, context.HashtableType);
            il.Emit(OpCodes.Stloc, inner);
            il.Emit(OpCodes.Ldloc, inner);
            Instruction haveInnerLocked = il.Nop();
            il.Emit(OpCodes.Brtrue, haveInnerLocked);
            il.Emit(OpCodes.Newobj, context.HashtableCtor);
            il.Emit(OpCodes.Stloc, inner);
            il.Emit(OpCodes.Ldloc, outer);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, inner);
            il.Emit(OpCodes.Callvirt, context.HashtableSetItem);
            il.Mark(haveInnerLocked);
        });
        il.Mark(haveInner);

        // object cached = inner[name];
        il.Emit(OpCodes.Ldloc, inner);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, context.HashtableGetItem);
        il.Emit(OpCodes.Stloc, cached);
        il.Emit(OpCodes.Ldloc, cached);
        Instruction miss = il.Nop();
        il.Emit(OpCodes.Brfalse, miss);
        il.Emit(OpCodes.Ldloc, cached);
        il.Emit(OpCodes.Isinst, context.StringRef);
        Instruction returnCached = il.Nop();
        il.Emit(OpCodes.Brfalse, returnCached);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
        il.Mark(returnCached);
        il.Emit(OpCodes.Ldloc, cached);
        il.Emit(OpCodes.Castclass, returnType);
        il.Emit(OpCodes.Ret);
        il.Mark(miss);

        emitMissLookup(il, result);

        il.EmitLock(inner, context, () =>
        {
            il.EmitStoreWithSentinel(
                context,
                inner,
                () => il.Emit(OpCodes.Ldarg_1),
                () => il.Emit(OpCodes.Ldloc, result));
        });
        il.Emit(OpCodes.Ldloc, result);
        il.Emit(OpCodes.Ret);
        return helper;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Reader: cache default constructor, collection member info, add-method candidates.
    // ------------------------------------------------------------------------------------------------------------

    private static BclPatchChange? PatchReaderGetDefaultConstructor(PerfContext context)
    {
        MethodDefinition method = context.Reader.Methods.FirstOrDefault(static candidate => candidate.Name == "GetDefaultConstructor" && candidate.Parameters.Count == 1 && candidate.HasBody)
            ?? throw new InvalidOperationException($"Method '{ReaderTypeName}.GetDefaultConstructor' was not found in this assembly.");

        FieldDefinition cache = context.AddField(context.Reader, PerfCtorCacheField, context.HashtableType);
        if (UsesField(method, PerfCtorCacheField))
        {
            return null;
        }

        ClearBody(method);
        method.Body.MaxStackSize = 6;
        var il = new IL(method);
        VariableDefinition table = il.Local(context.HashtableType);
        VariableDefinition cached = il.Local(context.ObjectRef);
        VariableDefinition ctor = il.Local(context.ConstructorInfoType);

        // if (type.IsValueType) return null;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, context.References.TypeIsValueType);
        Instruction notValueType = il.Nop();
        il.Emit(OpCodes.Brfalse, notValueType);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
        il.Mark(notValueType);

        // Hashtable table = cache; if (table == null) { table = new Hashtable(); cache = table; }
        il.Emit(OpCodes.Ldsfld, cache);
        il.Emit(OpCodes.Stloc, table);
        il.Emit(OpCodes.Ldloc, table);
        Instruction haveTable = il.Nop();
        il.Emit(OpCodes.Brtrue, haveTable);
        il.Emit(OpCodes.Newobj, context.HashtableCtor);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Stsfld, cache);
        il.Emit(OpCodes.Stloc, table);
        il.Mark(haveTable);

        // object cached = table[type];
        il.Emit(OpCodes.Ldloc, table);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, context.HashtableGetItem);
        il.Emit(OpCodes.Stloc, cached);
        il.Emit(OpCodes.Ldloc, cached);
        Instruction miss = il.Nop();
        il.Emit(OpCodes.Brfalse, miss);
        il.Emit(OpCodes.Ldloc, cached);
        il.Emit(OpCodes.Isinst, context.StringRef);
        Instruction returnCached = il.Nop();
        il.Emit(OpCodes.Brfalse, returnCached);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
        il.Mark(returnCached);
        il.Emit(OpCodes.Ldloc, cached);
        il.Emit(OpCodes.Castclass, context.ConstructorInfoType);
        il.Emit(OpCodes.Ret);
        il.Mark(miss);

        // ctor = type.GetConstructor(54, null, Type.EmptyTypes, null);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_S, DefaultConstructorFlags);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ldsfld, context.TypeEmptyTypes);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Callvirt, context.References.TypeGetConstructor);
        il.Emit(OpCodes.Stloc, ctor);

        il.EmitLock(table, context, () =>
        {
            il.EmitStoreWithSentinel(
                context,
                table,
                () => il.Emit(OpCodes.Ldarg_0),
                () => il.Emit(OpCodes.Ldloc, ctor));
        });
        il.Emit(OpCodes.Ldloc, ctor);
        il.Emit(OpCodes.Ret);

        return new BclPatchChange(
            $"{ReaderTypeName}::GetDefaultConstructor",
            $"Cache the parameterless ConstructorInfo per Type in a static Hashtable ({PerfCtorCacheField}) instead of calling Type.GetConstructor(54, ...) for every created object/collection.",
            $"body has {method.Body.Instructions.Count} instructions");
    }

    private static BclPatchChange? PatchReaderGetExistingCollection(PerfContext context)
    {
        MethodDefinition method = FindHelper(context.Reader, GetExistingCollectionName, parameterCount: 3)
            ?? throw new InvalidOperationException($"Helper '{ReaderTypeName}.{GetExistingCollectionName}' was not found in this assembly.");
        MethodDefinition getDefaultConstructor = context.Reader.Methods.FirstOrDefault(static candidate => candidate.Name == "GetDefaultConstructor" && candidate.Parameters.Count == 1 && candidate.HasBody)
            ?? throw new InvalidOperationException($"Method '{ReaderTypeName}.GetDefaultConstructor' was not found in this assembly.");

        bool alreadyPatched = CallsHelper(method, "GetDefaultConstructor", parameterCount: 1);
        Mono.Collections.Generic.Collection<Instruction> instructions = method.Body.Instructions;
        for (int i = 0; i < instructions.Count; i++)
        {
            Instruction instruction = instructions[i];
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)
                || instruction.Operand is not MethodReference called
                || called.Name != "GetConstructor"
                || called.DeclaringType.FullName != "System.Type")
            {
                continue;
            }

            // Expected (7 consecutive non-nop instructions):
            //   ldarg.2; ldc.i4.s 54; ldnull; ldc.i4.0; newarr System.Type; ldnull; callvirt GetConstructor(...)
            var preceding = new Instruction[6];
            int cursor = i;
            bool shapeMatches = true;
            for (int k = 5; k >= 0; k--)
            {
                cursor = PreviousNonNop(instructions, cursor - 1);
                if (cursor < 0)
                {
                    shapeMatches = false;
                    break;
                }

                preceding[k] = instructions[cursor];
            }

            if (!shapeMatches
                || preceding[0].OpCode.Code != Code.Ldarg_2
                || !TryReadFlags(preceding[1], out sbyte flags)
                || flags != DefaultConstructorFlags
                || preceding[2].OpCode.Code != Code.Ldnull
                || preceding[3].OpCode.Code != Code.Ldc_I4_0
                || preceding[4].OpCode.Code != Code.Newarr
                || (preceding[4].Operand is not TypeReference arrayType || arrayType.FullName != "System.Type")
                || preceding[5].OpCode.Code != Code.Ldnull)
            {
                continue;
            }

            int flagsIndex = cursor + 1;
            var range = new List<Instruction>();
            for (int k = cursor + 1; k <= i; k++)
            {
                range.Add(instructions[k]);
            }

            if (range.Any(candidate => IsControlFlowTarget(method, candidate)))
            {
                throw new InvalidOperationException($"A branch or exception handler targets the GetConstructor sequence in '{ReaderTypeName}.{GetExistingCollectionName}'; refusing to patch in place.");
            }

            if (alreadyPatched)
            {
                return null;
            }

            instructions[flagsIndex].OpCode = OpCodes.Call;
            instructions[flagsIndex].Operand = getDefaultConstructor;
            foreach (Instruction nop in range.Where(candidate => !ReferenceEquals(candidate, instructions[flagsIndex])))
            {
                nop.OpCode = OpCodes.Nop;
                nop.Operand = null;
            }

            return new BclPatchChange(
                $"{ReaderTypeName}::{GetExistingCollectionName}",
                "Replace collectionType.GetConstructor(54, null, Type.EmptyTypes, null) with the cached GetDefaultConstructor(collectionType).",
                $"patched IL_{instructions[flagsIndex].Offset:x4}");
        }

        return alreadyPatched
            ? null
            : throw new InvalidOperationException($"The Type.GetConstructor(54, ...) lookup pattern was not found in '{ReaderTypeName}.{GetExistingCollectionName}'.");
    }

    private static BclPatchChange? PatchReaderResolveAddMethod(PerfContext context)
    {
        MethodDefinition method = FindHelper(context.Reader, ResolveAddMethodName, parameterCount: 2)
            ?? throw new InvalidOperationException($"Helper '{ReaderTypeName}.{ResolveAddMethodName}(Type, List<object>)' was not found in this assembly.");

        MethodDefinition? candidatesHelper = FindHelper(context.Reader, GetSingleParamAddMethodsCachedName, parameterCount: 1);
        if (candidatesHelper is null)
        {
            context.AddField(context.Reader, PerfAddCacheField, context.HashtableType);
            candidatesHelper = BuildAddCandidatesHelper(context);
        }

        if (CallsHelper(method, GetSingleParamAddMethodsCachedName, parameterCount: 1))
        {
            return null;
        }

        ClearBody(method);
        method.Body.MaxStackSize = 8;
        var il = new IL(method);
        VariableDefinition candidates = il.Local(new ArrayType(context.MethodInfoType));
        VariableDefinition itemType = il.Local(context.TypeRef);
        VariableDefinition first = il.Local(context.ObjectRef);
        VariableDefinition fallback = il.Local(context.MethodInfoType);
        VariableDefinition index = il.Local(context.Int32Ref);
        VariableDefinition candidate = il.Local(context.MethodInfoType);
        VariableDefinition parameters = il.Local(new ArrayType(context.References.ParameterInfo));

        // MethodInfo[] candidates = GetSingleParamAddMethodsCached(targetCollectionType);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, candidatesHelper);
        il.Emit(OpCodes.Stloc, candidates);
        // if (candidates.Length == 1) return candidates[0];
        il.Emit(OpCodes.Ldloc, candidates);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Ldc_I4_1);
        Instruction notSingle = il.Nop();
        il.Emit(OpCodes.Bne_Un, notSingle);
        il.Emit(OpCodes.Ldloc, candidates);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Ret);
        il.Mark(notSingle);

        // Type itemType = null; if (sourceCollection != null && sourceCollection.Count > 0) { object first = sourceCollection[0]; if (first != null) itemType = first.GetType(); }
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stloc, itemType);
        Instruction afterItem = il.Nop();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brfalse, afterItem);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, context.References.ListGetCount);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble, afterItem);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Callvirt, context.References.ListGetItem);
        il.Emit(OpCodes.Stloc, first);
        il.Emit(OpCodes.Ldloc, first);
        il.Emit(OpCodes.Brfalse, afterItem);
        il.Emit(OpCodes.Ldloc, first);
        il.Emit(OpCodes.Callvirt, context.References.ObjectGetType);
        il.Emit(OpCodes.Stloc, itemType);
        il.Mark(afterItem);

        // MethodInfo fallback = null; for (int i = 0; i < candidates.Length; i++) { ... }
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stloc, fallback);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, index);
        Instruction loopCheck = il.Create(OpCodes.Nop);
        il.Emit(OpCodes.Br, loopCheck);
        Instruction loopBody = il.Nop();
        il.Emit(OpCodes.Ldloc, candidates);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stloc, candidate);
        il.Emit(OpCodes.Ldloc, itemType);
        Instruction fallbackCheck = il.Nop();
        il.Emit(OpCodes.Brfalse, fallbackCheck);
        il.Emit(OpCodes.Ldloc, candidate);
        il.Emit(OpCodes.Callvirt, context.References.GetParameters);
        il.Emit(OpCodes.Stloc, parameters);
        il.Emit(OpCodes.Ldloc, parameters);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Callvirt, context.References.GetParameterType);
        il.Emit(OpCodes.Ldloc, itemType);
        il.Emit(OpCodes.Callvirt, context.References.IsAssignableFrom);
        il.Emit(OpCodes.Brfalse, fallbackCheck);
        il.Emit(OpCodes.Ldloc, candidate);
        il.Emit(OpCodes.Ret);
        il.Mark(fallbackCheck);
        Instruction loopContinue = il.Nop();
        il.Emit(OpCodes.Ldloc, fallback);
        il.Emit(OpCodes.Brtrue, loopContinue);
        il.Emit(OpCodes.Ldloc, candidate);
        il.Emit(OpCodes.Stloc, fallback);
        il.Mark(loopContinue);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, index);
        il.Mark(loopCheck);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldloc, candidates);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Blt, loopBody);

        // if (fallback != null) return fallback; return targetCollectionType.GetMethod("Add");
        Instruction lastResort = il.Nop();
        il.Emit(OpCodes.Ldloc, fallback);
        il.Emit(OpCodes.Brfalse, lastResort);
        il.Emit(OpCodes.Ldloc, fallback);
        il.Emit(OpCodes.Ret);
        il.Mark(lastResort);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldstr, AddMethodName);
        il.Emit(OpCodes.Callvirt, context.References.TypeGetMethod);
        il.Emit(OpCodes.Ret);

        return new BclPatchChange(
            $"{ReaderTypeName}::{ResolveAddMethodName}",
            $"Cache the single-parameter public Add methods per collection Type ({GetSingleParamAddMethodsCachedName}) so ResolveAddMethod no longer calls Type.GetMethods(20) for every materialized collection value; return the cached method directly when there is only one candidate.",
            $"body has {method.Body.Instructions.Count} instructions; helper has {candidatesHelper.Body.Instructions.Count} instructions");
    }

    private static MethodDefinition BuildAddCandidatesHelper(PerfContext context)
    {
        MethodDefinition helper = context.AddHelper(context.Reader, GetSingleParamAddMethodsCachedName, new ArrayType(context.MethodInfoType), ("targetCollectionType", context.TypeRef));
        FieldDefinition cache = FindField(context.Reader, PerfAddCacheField) ?? throw new InvalidOperationException($"Cache field '{PerfAddCacheField}' was not found on '{ReaderTypeName}'.");
        ClearBody(helper);
        helper.Body.MaxStackSize = 8;
        var il = new IL(helper);
        VariableDefinition table = il.Local(context.HashtableType);
        VariableDefinition cached = il.Local(context.ObjectRef);
        VariableDefinition all = il.Local(new ArrayType(context.MethodInfoType));
        VariableDefinition count = il.Local(context.Int32Ref);
        VariableDefinition index = il.Local(context.Int32Ref);
        VariableDefinition result = il.Local(new ArrayType(context.MethodInfoType));
        VariableDefinition filled = il.Local(context.Int32Ref);
        VariableDefinition candidate = il.Local(context.MethodInfoType);

        // Hashtable table = cache; if (table == null) { table = new Hashtable(); cache = table; }
        il.Emit(OpCodes.Ldsfld, cache);
        il.Emit(OpCodes.Stloc, table);
        il.Emit(OpCodes.Ldloc, table);
        Instruction haveTable = il.Nop();
        il.Emit(OpCodes.Brtrue, haveTable);
        il.Emit(OpCodes.Newobj, context.HashtableCtor);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Stsfld, cache);
        il.Emit(OpCodes.Stloc, table);
        il.Mark(haveTable);

        il.Emit(OpCodes.Ldloc, table);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, context.HashtableGetItem);
        il.Emit(OpCodes.Stloc, cached);
        il.Emit(OpCodes.Ldloc, cached);
        Instruction miss = il.Nop();
        il.Emit(OpCodes.Brfalse, miss);
        il.Emit(OpCodes.Ldloc, cached);
        il.Emit(OpCodes.Castclass, new ArrayType(context.MethodInfoType));
        il.Emit(OpCodes.Ret);
        il.Mark(miss);

        // MethodInfo[] all = targetCollectionType.GetMethods(BindingFlags.Public | BindingFlags.Instance);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_S, PublicInstanceFlags);
        il.Emit(OpCodes.Callvirt, context.References.TypeGetMethods);
        il.Emit(OpCodes.Stloc, all);

        // Pass 1: count public instance "Add" methods with exactly one parameter.
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, count);
        EmitMatchingAddLoop(context, il, all, index, candidate, () =>
        {
            il.Emit(OpCodes.Ldloc, count);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, count);
        });

        // MethodInfo[] result = new MethodInfo[count]; Pass 2: fill in metadata order.
        il.Emit(OpCodes.Ldloc, count);
        il.Emit(OpCodes.Newarr, context.MethodInfoType);
        il.Emit(OpCodes.Stloc, result);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, filled);
        EmitMatchingAddLoop(context, il, all, index, candidate, () =>
        {
            il.Emit(OpCodes.Ldloc, result);
            il.Emit(OpCodes.Ldloc, filled);
            il.Emit(OpCodes.Ldloc, candidate);
            il.Emit(OpCodes.Stelem_Ref);
            il.Emit(OpCodes.Ldloc, filled);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, filled);
        });

        il.EmitLock(table, context, () =>
        {
            il.Emit(OpCodes.Ldloc, table);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, result);
            il.Emit(OpCodes.Callvirt, context.HashtableSetItem);
        });
        il.Emit(OpCodes.Ldloc, result);
        il.Emit(OpCodes.Ret);
        return helper;
    }

    /// <summary>
    /// Emits <c>for (index = 0; index &lt; all.Length; index++) { candidate = all[index]; if (candidate.Name != "Add" || candidate.GetParameters().Length != 1) continue; body(); }</c>.
    /// </summary>
    private static void EmitMatchingAddLoop(PerfContext context, IL il, VariableDefinition all, VariableDefinition index, VariableDefinition candidate, Action body)
    {
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, index);
        Instruction loopCheck = il.Create(OpCodes.Nop);
        Instruction loopEnd = il.Create(OpCodes.Nop);
        il.Emit(OpCodes.Br, loopCheck);
        Instruction loopBody = il.Nop();
        il.Emit(OpCodes.Ldloc, all);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stloc, candidate);
        il.Emit(OpCodes.Ldloc, candidate);
        il.Emit(OpCodes.Callvirt, context.References.MemberGetName);
        il.Emit(OpCodes.Ldstr, AddMethodName);
        il.Emit(OpCodes.Call, context.References.StringOpInequality);
        Instruction next = il.Nop();
        il.Emit(OpCodes.Brtrue, next);
        il.Emit(OpCodes.Ldloc, candidate);
        il.Emit(OpCodes.Callvirt, context.References.GetParameters);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Bne_Un, next);
        body();
        il.Mark(next);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, index);
        il.Mark(loopCheck);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldloc, all);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Blt, loopBody);
        il.Mark(loopEnd);
    }

    private static BclPatchChange? PatchReaderWriteLiteralMemberLookup(PerfContext context)
    {
        MethodDefinition writeLiteral = FindHelper(context.Reader, WriteLiteralStructMethodName, parameterCount: 4)
            ?? throw new InvalidOperationException($"Method '{ReaderTypeName}.{WriteLiteralStructMethodName}' was not found in this assembly.");

        MethodDefinition? cachedHelper = FindHelper(context.Reader, GetMemberInfoCachedName, parameterCount: 2);
        if (cachedHelper is null)
        {
            context.AddField(context.Reader, PerfMemberCacheField, context.HashtableType);
            cachedHelper = BuildTwoLevelCacheHelper(context, context.Reader, GetMemberInfoCachedName, PerfMemberCacheField, context.MemberInfoType, (il, result) =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Callvirt, context.TypeGetMember);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Stloc, result);
            });
        }

        Mono.Collections.Generic.Collection<Instruction> instructions = writeLiteral.Body.Instructions;
        int callIndex = -1;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].OpCode.Code is Code.Call or Code.Callvirt
                && instructions[i].Operand is MethodReference called
                && called.Name == "GetMember"
                && called.DeclaringType.FullName == "System.Type"
                && called.Parameters.Count == 1)
            {
                if (callIndex >= 0)
                {
                    throw new InvalidOperationException($"More than one Type.GetMember(string) site was found in '{ReaderTypeName}.{WriteLiteralStructMethodName}'; refusing to patch.");
                }

                callIndex = i;
            }
        }

        if (callIndex < 0)
        {
            return CallsHelper(writeLiteral, GetMemberInfoCachedName, parameterCount: 2)
                ? null
                : throw new InvalidOperationException($"The Type.GetMember(string) lookup pattern was not found in '{ReaderTypeName}.{WriteLiteralStructMethodName}'.");
        }

        // Two shapes are accepted after callvirt Type.GetMember(string):
        //   .NET 10 desktop: [callvirt GetMember] ldc.i4.0; ldelem.ref
        //   .NET 9  libnx:   [callvirt GetMember] stloc arr; ldloc arr; ldc.i4.0; ldelem.ref
        // In both cases the helper returns the element (MemberInfo); the remaining element-load instructions are nop'ed.
        int indexLoad = NextNonNop(instructions, callIndex + 1);
        if (indexLoad < 0 || indexLoad >= instructions.Count)
        {
            throw new InvalidOperationException($"The Type.GetMember(string) site in '{ReaderTypeName}.{WriteLiteralStructMethodName}' has no following instruction; refusing to patch.");
        }

        var nopSlots = new List<Instruction>();
        if (TryGetLocal(instructions[indexLoad], out int storedLocal, out bool storedIsAddress, out bool storedIsStore) && storedIsStore && !storedIsAddress)
        {
            int loadLocal = NextNonNop(instructions, indexLoad + 1);
            if (loadLocal < 0
                || !TryGetLocal(instructions[loadLocal], out int loadedLocal, out bool loadedIsAddress, out bool loadedIsStore)
                || loadedIsAddress
                || loadedIsStore
                || loadedLocal != storedLocal)
            {
                throw new InvalidOperationException($"The Type.GetMember(string) site in '{ReaderTypeName}.{WriteLiteralStructMethodName}' stores to a local that is not reloaded next; refusing to patch.");
            }

            nopSlots.Add(instructions[indexLoad]);
            nopSlots.Add(instructions[loadLocal]);
            indexLoad = NextNonNop(instructions, loadLocal + 1);
        }

        if (indexLoad < 0 || indexLoad >= instructions.Count || instructions[indexLoad].OpCode.Code != Code.Ldc_I4_0)
        {
            throw new InvalidOperationException($"The Type.GetMember(string) site in '{ReaderTypeName}.{WriteLiteralStructMethodName}' is not followed by ldc.i4.0; refusing to patch.");
        }

        int elementLoad = NextNonNop(instructions, indexLoad + 1);
        if (elementLoad < 0 || elementLoad >= instructions.Count || instructions[elementLoad].OpCode.Code != Code.Ldelem_Ref)
        {
            throw new InvalidOperationException($"The Type.GetMember(string) site in '{ReaderTypeName}.{WriteLiteralStructMethodName}' is not followed by ldelem.ref; refusing to patch.");
        }

        nopSlots.Add(instructions[indexLoad]);
        nopSlots.Add(instructions[elementLoad]);

        foreach (Instruction candidate in new[] { instructions[callIndex] }.Concat(nopSlots))
        {
            if (IsControlFlowTarget(writeLiteral, candidate))
            {
                throw new InvalidOperationException($"A branch or exception handler targets the Type.GetMember(string) site in '{ReaderTypeName}.{WriteLiteralStructMethodName}'; refusing to patch in place.");
            }
        }

        instructions[callIndex].OpCode = OpCodes.Call;
        instructions[callIndex].Operand = cachedHelper;
        foreach (Instruction nop in nopSlots)
        {
            nop.OpCode = OpCodes.Nop;
            nop.Operand = null;
        }

        return new BclPatchChange(
            $"{ReaderTypeName}::{WriteLiteralStructMethodName}",
            $"Replace the post-read collection member lookup o.GetType().GetMember(name)[0] with {GetMemberInfoCachedName}(Type, string) backed by a static Hashtable.",
            $"patched IL_{instructions[callIndex].Offset:x4}; helper has {cachedHelper.Body.Instructions.Count} instructions");
    }

    // ------------------------------------------------------------------------------------------------------------
    // TypeScope: cache GetSettableMembers / GetAllMembers per StructMapping.
    // ------------------------------------------------------------------------------------------------------------

    private static BclPatchChange? PatchTypeScopeCaches(PerfContext context)
    {
        MethodDefinition settable = context.TypeScope.Methods.FirstOrDefault(static method => method.Name == "GetSettableMembers" && method.Parameters.Count == 1 && method.HasBody)
            ?? throw new InvalidOperationException($"Method '{TypeScopeTypeName}.GetSettableMembers(StructMapping)' was not found in this assembly.");
        MethodDefinition allMembers = context.TypeScope.Methods.FirstOrDefault(static method => method.Name == "GetAllMembers" && method.Parameters.Count == 1 && method.HasBody)
            ?? throw new InvalidOperationException($"Method '{TypeScopeTypeName}.GetAllMembers(StructMapping)' was not found in this assembly.");

        bool settableAlreadyCached = FindField(context.TypeScope, PerfSettableCacheField) is not null && UsesField(settable, PerfSettableCacheField);
        bool allAlreadyCached = FindField(context.TypeScope, PerfAllMembersCacheField) is not null && UsesField(allMembers, PerfAllMembersCacheField);
        if (settableAlreadyCached && allAlreadyCached)
        {
            return null;
        }

        FieldDefinition settableCache = context.AddField(context.TypeScope, PerfSettableCacheField, context.HashtableType);
        FieldDefinition allCache = context.AddField(context.TypeScope, PerfAllMembersCacheField, context.HashtableType);

        // Harvest the member-list construction references from the original bodies before rewriting them.
        static (MethodReference ListCtor, MethodReference ToArray, MethodReference TwoParamCall) Harvest(MethodDefinition method, string twoParamName)
        {
            MethodReference? listCtor = null, toArray = null, twoParam = null;
            foreach (Instruction instruction in method.Body.Instructions)
            {
                if (instruction.Operand is not MethodReference called)
                {
                    continue;
                }

                if (instruction.OpCode.Code == Code.Newobj && called.Name == ".ctor" && called.DeclaringType.FullName.StartsWith("System.Collections.Generic.List`1<", StringComparison.Ordinal))
                {
                    listCtor ??= called;
                }
                else if (called.Name == "ToArray" && called.DeclaringType.FullName.StartsWith("System.Collections.Generic.List`1<", StringComparison.Ordinal))
                {
                    toArray ??= called;
                }
                else if (called.Name == twoParamName && called.DeclaringType.FullName == TypeScopeTypeName && called.Parameters.Count == 2)
                {
                    twoParam ??= called;
                }
            }

            return (listCtor ?? throw new InvalidOperationException($"List<T> constructor reference not found in '{TypeScopeTypeName}.{method.Name}'."),
                toArray ?? throw new InvalidOperationException($"List<T>.ToArray reference not found in '{TypeScopeTypeName}.{method.Name}'."),
                twoParam ?? throw new InvalidOperationException($"'{twoParamName}(StructMapping, List<MemberMapping>)' reference not found in '{TypeScopeTypeName}.{method.Name}'."));
        }

        (MethodReference ListCtor, MethodReference ToArray, MethodReference TwoParamCall) settableRefs = Harvest(settable, "GetSettableMembers");
        (MethodReference ListCtor, MethodReference ToArray, MethodReference TwoParamCall) allRefs = Harvest(allMembers, "GetAllMembers");
        TypeReference memberMappingArray = new ArrayType(context.MemberMappingType);
        TypeReference listType = settableRefs.ListCtor.DeclaringType;
        MethodReference baseMapping = context.Require("System.Xml.Serialization.StructMapping::get_BaseMapping()");
        MethodReference members = context.Require("System.Xml.Serialization.StructMapping::get_Members()");

        void EmitCacheBody(MethodDefinition method, FieldDefinition cacheField, MethodReference listCtor, MethodReference twoParam, MethodReference toArray, bool nullBaseFastPath)
        {
            ClearBody(method);
            method.Body.MaxStackSize = 8;
            var localIl = new IL(method);
            VariableDefinition table = localIl.Local(context.HashtableType);
            VariableDefinition cached = localIl.Local(context.ObjectRef);
            VariableDefinition list = localIl.Local(listType);
            VariableDefinition result = localIl.Local(memberMappingArray);

            if (nullBaseFastPath)
            {
                // if (mapping.BaseMapping == null) return mapping.Members;
                localIl.Emit(OpCodes.Ldarg_0);
                localIl.Emit(OpCodes.Callvirt, baseMapping);
                Instruction withBase = localIl.Nop();
                localIl.Emit(OpCodes.Brtrue, withBase);
                localIl.Emit(OpCodes.Ldarg_0);
                localIl.Emit(OpCodes.Callvirt, members);
                localIl.Emit(OpCodes.Ret);
                localIl.Mark(withBase);
            }

            localIl.Emit(OpCodes.Ldsfld, cacheField);
            localIl.Emit(OpCodes.Stloc, table);
            localIl.Emit(OpCodes.Ldloc, table);
            Instruction haveTable = localIl.Nop();
            localIl.Emit(OpCodes.Brtrue, haveTable);
            localIl.Emit(OpCodes.Newobj, context.HashtableCtor);
            localIl.Emit(OpCodes.Dup);
            localIl.Emit(OpCodes.Stsfld, cacheField);
            localIl.Emit(OpCodes.Stloc, table);
            localIl.Mark(haveTable);

            localIl.Emit(OpCodes.Ldloc, table);
            localIl.Emit(OpCodes.Ldarg_0);
            localIl.Emit(OpCodes.Callvirt, context.HashtableGetItem);
            localIl.Emit(OpCodes.Stloc, cached);
            localIl.Emit(OpCodes.Ldloc, cached);
            Instruction miss = localIl.Nop();
            localIl.Emit(OpCodes.Brfalse, miss);
            localIl.Emit(OpCodes.Ldloc, cached);
            localIl.Emit(OpCodes.Castclass, memberMappingArray);
            localIl.Emit(OpCodes.Ret);
            localIl.Mark(miss);

            localIl.Emit(OpCodes.Newobj, listCtor);
            localIl.Emit(OpCodes.Stloc, list);
            localIl.Emit(OpCodes.Ldarg_0);
            localIl.Emit(OpCodes.Ldloc, list);
            localIl.Emit(OpCodes.Call, twoParam);
            localIl.Emit(OpCodes.Ldloc, list);
            localIl.Emit(OpCodes.Callvirt, toArray);
            localIl.Emit(OpCodes.Stloc, result);
            localIl.EmitLock(table, context, () =>
            {
                localIl.Emit(OpCodes.Ldloc, table);
                localIl.Emit(OpCodes.Ldarg_0);
                localIl.Emit(OpCodes.Ldloc, result);
                localIl.Emit(OpCodes.Callvirt, context.HashtableSetItem);
            });
            localIl.Emit(OpCodes.Ldloc, result);
            localIl.Emit(OpCodes.Ret);
        }

        EmitCacheBody(settable, settableCache, settableRefs.ListCtor, settableRefs.TwoParamCall, settableRefs.ToArray, nullBaseFastPath: false);
        EmitCacheBody(allMembers, allCache, allRefs.ListCtor, allRefs.TwoParamCall, allRefs.ToArray, nullBaseFastPath: true);

        return new BclPatchChange(
            $"{TypeScopeTypeName}::GetSettableMembers/GetAllMembers",
            $"Cache the MemberMapping[] arrays per StructMapping in static Hashtables ({PerfSettableCacheField}, {PerfAllMembersCacheField}) instead of rebuilding a List<MemberMapping> and array on every struct object.",
            $"GetSettableMembers {settable.Body.Instructions.Count} instructions, GetAllMembers {allMembers.Body.Instructions.Count} instructions");
    }
}
