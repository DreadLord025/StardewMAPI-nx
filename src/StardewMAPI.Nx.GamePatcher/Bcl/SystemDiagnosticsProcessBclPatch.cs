using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Bcl;

/// <summary>
/// Replaces the mono-nx SDK <c>System.Diagnostics.Process.dll</c> "NotSupported" placeholder
/// (<c>[assembly: AssemblyMetadata("NotSupported", "True")]</c>, every member throws
/// <see cref="PlatformNotSupportedException"/>) with a harmless in-process shim so mods that query the current process
/// or guard optional desktop features do not crash on Switch:
/// <list type="bullet">
/// <item><description><c>Process.GetCurrentProcess()</c> returns one cached <c>Process</c> instance
/// (<c>s_currentProcess</c>); the public constructor calls the base <c>Component</c> constructor and returns.</description></item>
/// <item><description><c>WorkingSet64</c> and <c>PrivateMemorySize64</c> return <c>GC.GetTotalMemory(false)</c>.</description></item>
/// <item><description><c>Handle</c> / <c>ProcessorAffinity</c> return a zero <c>IntPtr</c>; <c>PriorityClass</c> returns
/// <c>ProcessPriorityClass.Normal</c>; setters and <c>Kill()</c>/<c>WaitForExit()</c>/<c>Close()</c>/event hooks are
/// no-ops.</description></item>
/// <item><description><c>Start()</c> returns <see langword="false"/>, <c>Start(ProcessStartInfo)</c> returns
/// <see langword="null"/>, <c>ProcessStartInfo</c> constructors/properties no longer throw (their setters are no-ops),
/// and every other platform-not-supported stub member returns its default value instead of throwing.</description></item>
/// </list>
/// The edit is IL-body-only and type-identity preserving: assembly name, type names and every public signature stay
/// unchanged (one private static field <c>s_currentProcess</c> is added to <c>System.Diagnostics.Process</c>).
/// </summary>
public static class SystemDiagnosticsProcessBclPatch
{
    /// <summary>Simple assembly name expected for the patched BCL assembly.</summary>
    public const string AssemblyName = "System.Diagnostics.Process";

    private const string ProcessTypeName = "System.Diagnostics.Process";
    private const string StartInfoTypeName = "System.Diagnostics.ProcessStartInfo";
    private const string PriorityClassTypeName = "System.Diagnostics.ProcessPriorityClass";
    private const string CurrentProcessFieldName = "s_currentProcess";
    private const string PlatformNotSupportedExceptionTypeName = "System.PlatformNotSupportedException";

    /// <summary>
    /// Reads <paramref name="inputAssembly"/>, rewrites the platform-not-supported <c>Process</c>/<c>ProcessStartInfo</c>
    /// stubs and writes a new assembly to <paramref name="outputAssembly"/> (which may not be the input path). The input
    /// file is never modified.
    /// </summary>
    /// <param name="inputAssembly">Path to an IL-only <c>System.Diagnostics.Process.dll</c> (mono-nx SDK runtime framework copy).</param>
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
                    $"Assembly '{inputPath}' is not IL-only (Attributes={module.Attributes}); only the mono-nx SDK IL-only System.Diagnostics.Process.dll is supported.");
            }

            TypeDefinition? processType = module.GetType(ProcessTypeName);
            if (processType is null)
            {
                return Failed(inputPath, $"Type '{ProcessTypeName}' was not found in this assembly.");
            }

            MethodDefinition? getCurrentProcess = FindMethod(processType, "GetCurrentProcess", static method => method.IsStatic && method.Parameters.Count == 0 && method.ReturnType.FullName == ProcessTypeName);
            if (getCurrentProcess is null)
            {
                return Failed(inputPath, $"Method '{ProcessTypeName}.GetCurrentProcess()' was not found in this assembly.");
            }

            if (processType.Fields.Any(static field => field.Name == CurrentProcessFieldName && field.IsStatic))
            {
                // Marker field present: an earlier run already rewrote this assembly. Copy and verify.
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                File.WriteAllBytes(outputPath, inputBytes);
                IReadOnlyList<string> alreadyErrors = Verify(outputPath);
                if (alreadyErrors.Count > 0)
                {
                    File.Delete(outputPath);
                    return Failed(inputPath, [.. alreadyErrors]);
                }

                return new BclPatchReport(
                    inputPath,
                    outputPath,
                    BclPatchStatus.AlreadyPatched,
                    Verified: true,
                    ComputeSha256(inputBytes),
                    inputBytes.LongLength,
                    [],
                    []);
            }

            MethodDefinition? processCtor = FindMethod(processType, ".ctor", static method => !method.IsStatic && method.Parameters.Count == 0 && method.HasBody);
            if (processCtor is null)
            {
                return Failed(inputPath, $"Method '{ProcessTypeName}..ctor()' was not found in this assembly.");
            }

            MethodReference? baseCtorCall = processCtor.Body.Instructions
                .Select(static instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt ? instruction.Operand as MethodReference : null)
                .FirstOrDefault(static called => called is not null && called.Name == ".ctor" && called.DeclaringType.FullName != ProcessTypeName);

            var references = new PatchReferences(module);
            var changes = new List<BclPatchChange>();
            int priorityNormalValue = FindEnumConstant(module, PriorityClassTypeName, "Normal") ?? 0x20;

            // Process: constructor (base Component::.ctor, no throw) and cached GetCurrentProcess().
            RewriteBaseConstructor(processCtor, baseCtorCall, out bool ctorChanged);
            if (ctorChanged)
            {
                changes.Add(new BclPatchChange(
                    ProcessTypeName + "::.ctor",
                    "Call the base Component constructor and return instead of throwing PlatformNotSupportedException.",
                    $"base call: {baseCtorCall?.DeclaringType.FullName ?? "none"}"));
            }

            if (IsPlatformNotSupportedStub(getCurrentProcess))
            {
                RewriteGetCurrentProcess(module, processType, getCurrentProcess, references);
                changes.Add(new BclPatchChange(
                    ProcessTypeName + "::GetCurrentProcess",
                    $"Return one cached Process instance stored in the private static field {CurrentProcessFieldName} instead of throwing PlatformNotSupportedException.",
                    "lazy s_currentProcess initializer; Process..ctor is patched"));
            }

            TypeDefinition? startInfoType = module.GetType(StartInfoTypeName);
            foreach (TypeDefinition type in new[] { processType, startInfoType })
            {
                if (type is null)
                {
                    continue;
                }

                foreach (MethodDefinition method in type.Methods.ToArray())
                {
                    if (!method.HasBody || !IsPlatformNotSupportedStub(method))
                    {
                        continue;
                    }

                    if (ReferenceEquals(method, getCurrentProcess))
                    {
                        continue;
                    }

                    if (method.IsConstructor)
                    {
                        continue;
                    }

                    string edit;
                    if (type == processType && method.Name == "get_WorkingSet64")
                    {
                        RewriteWorkingSetGetter(method, references);
                        edit = "Return GC.GetTotalMemory(false) instead of throwing PlatformNotSupportedException.";
                    }
                    else if (type == processType && method.Name == "get_PrivateMemorySize64")
                    {
                        RewriteWorkingSetGetter(method, references);
                        edit = "Return GC.GetTotalMemory(false) instead of throwing PlatformNotSupportedException.";
                    }
                    else if (type == processType && method.Name == "get_PriorityClass" && method.Parameters.Count == 0)
                    {
                        RewriteConstantInt32(method, priorityNormalValue);
                        edit = $"Return ProcessPriorityClass.Normal ({priorityNormalValue}) instead of throwing PlatformNotSupportedException.";
                    }
                    else if (type == processType && method.Name == "ToString" && method.Parameters.Count == 0 && method.ReturnType.FullName == "System.String")
                    {
                        RewriteConstantString(method, ProcessTypeName);
                        edit = "Return the type name instead of throwing PlatformNotSupportedException.";
                    }
                    else
                    {
                        string? stringValue = method.Name == "ToString" && method.Parameters.Count == 0 && method.ReturnType.FullName == "System.String"
                            ? type.FullName
                            : null;
                        RewriteDefaultReturn(method, stringValue);
                        edit = DescribeDefaultReturn(method);
                    }

                    changes.Add(new BclPatchChange(
                        $"{type.FullName}::{method.Name}",
                        edit,
                        $"patched IL_{method.Body.Instructions[0].Offset:x4}; body has {method.Body.Instructions.Count} instruction(s)"));
                }
            }

            // ProcessStartInfo constructors also throw in the unsupported placeholder: make them plain base-calls.
            if (startInfoType is not null)
            {
                foreach (MethodDefinition ctor in startInfoType.Methods.Where(static m => m.Name == ".ctor" && m.HasBody).ToArray())
                {
                    if (!IsPlatformNotSupportedStub(ctor))
                    {
                        continue;
                    }

                    MethodReference? objectCtor = ctor.Body.Instructions
                        .Select(static instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt ? instruction.Operand as MethodReference : null)
                        .FirstOrDefault(static called => called is not null && called.Name == ".ctor" && called.DeclaringType.FullName != StartInfoTypeName);
                    RewriteBaseConstructor(ctor, objectCtor, out bool changed);
                    if (changed)
                    {
                        changes.Add(new BclPatchChange(
                            $"{StartInfoTypeName}::.ctor({string.Join(", ", ctor.Parameters.Select(static p => p.ParameterType.Name))})",
                            "Call the base Object constructor and return instead of throwing PlatformNotSupportedException.",
                            $"base call: {objectCtor?.DeclaringType.FullName ?? "none"}"));
                    }
                }
            }

            if (changes.Count == 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                File.WriteAllBytes(outputPath, inputBytes);
                IReadOnlyList<string> noChangeErrors = Verify(outputPath);
                if (noChangeErrors.Count > 0)
                {
                    File.Delete(outputPath);
                    return Failed(inputPath, [.. noChangeErrors]);
                }

                return new BclPatchReport(
                    inputPath,
                    outputPath,
                    BclPatchStatus.AlreadyPatched,
                    Verified: true,
                    ComputeSha256(inputBytes),
                    inputBytes.LongLength,
                    [],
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

                IReadOnlyList<string> verificationErrors = Verify(tempPath);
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
    /// Verifies that <paramref name="assemblyPath"/> is a patched <c>System.Diagnostics.Process.dll</c>: the
    /// <c>Process</c> type still has its original public identity, carries the cached-process field, and no
    /// <c>Process</c>/<c>ProcessStartInfo</c> method throws <see cref="PlatformNotSupportedException"/>.
    /// </summary>
    /// <param name="assemblyPath">Path to the candidate assembly.</param>
    /// <returns>Verification errors; empty when the assembly carries the patch.</returns>
    public static IReadOnlyList<string> Verify(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        var errors = new List<string>();
        string path = Path.GetFullPath(assemblyPath);
        if (!File.Exists(path))
        {
            errors.Add($"Assembly not found: {path}");
            return errors;
        }

        try
        {
            using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true, ReadSymbols = false });
            ModuleDefinition module = assembly.MainModule;
            TypeDefinition? processType = module.GetType(ProcessTypeName);
            if (processType is null)
            {
                errors.Add($"Type '{ProcessTypeName}' was not found in '{path}'.");
                return errors;
            }

            if (!processType.IsPublic || processType.BaseType?.FullName != "System.ComponentModel.Component")
            {
                errors.Add($"Type identity mismatch for '{ProcessTypeName}': expected public Component-derived type, found attrs={processType.Attributes} base={processType.BaseType?.FullName}.");
            }

            FieldDefinition? cachedField = processType.Fields.FirstOrDefault(static field => field.Name == CurrentProcessFieldName && field.IsStatic && field.FieldType.FullName == ProcessTypeName);
            if (cachedField is null)
            {
                errors.Add($"Patched field '{ProcessTypeName}.{CurrentProcessFieldName}' (static {ProcessTypeName}) was not found.");
            }

            MethodDefinition? getCurrentProcess = FindMethod(processType, "GetCurrentProcess", static method => method.IsStatic && method.Parameters.Count == 0 && method.ReturnType.FullName == ProcessTypeName);
            if (getCurrentProcess is null)
            {
                errors.Add($"Method '{ProcessTypeName}.GetCurrentProcess()' was not found.");
            }
            else if (IsPlatformNotSupportedStub(getCurrentProcess) || !getCurrentProcess.Body.Instructions.Any(static ins => ins.OpCode.Code == Code.Ldsfld && ins.Operand is FieldReference field && field.Name == CurrentProcessFieldName))
            {
                errors.Add($"'{ProcessTypeName}.GetCurrentProcess()' does not return the cached {CurrentProcessFieldName} field.");
            }

            foreach (string getterName in new[] { "get_WorkingSet64", "get_PrivateMemorySize64" })
            {
                MethodDefinition? getter = FindMethod(processType, getterName, static method => !method.IsStatic && method.Parameters.Count == 0);
                if (getter is not null && !CallsGcGetTotalMemory(getter))
                {
                    errors.Add($"'{ProcessTypeName}.{getterName}()' does not call System.GC.GetTotalMemory(bool).");
                }
            }

            foreach (TypeDefinition? type in new[] { processType, module.GetType(StartInfoTypeName) })
            {
                if (type is null)
                {
                    continue;
                }

                foreach (MethodDefinition method in type.Methods)
                {
                    if (method.HasBody && IsPlatformNotSupportedStub(method))
                    {
                        errors.Add($"{type.FullName}::{method.Name} still throws PlatformNotSupportedException.");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException)
        {
            errors.Add($"Failed to verify '{path}': {ex.Message}");
        }

        return errors;
    }

    private static bool IsPlatformNotSupportedStub(MethodDefinition method)
    {
        if (!method.HasBody)
        {
            return false;
        }

        bool throwsPnse = false;
        bool hasThrow = false;
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code == Code.Newobj
                && instruction.Operand is MethodReference ctor
                && ctor.DeclaringType.FullName == PlatformNotSupportedExceptionTypeName)
            {
                throwsPnse = true;
            }
            else if (instruction.OpCode.Code == Code.Throw)
            {
                hasThrow = true;
            }
        }

        return throwsPnse && hasThrow;
    }

    private static bool CallsGcGetTotalMemory(MethodDefinition method) =>
        method.HasBody && method.Body.Instructions.Any(static instruction =>
            instruction.OpCode.Code is Code.Call or Code.Callvirt
            && instruction.Operand is MethodReference called
            && called.Name == "GetTotalMemory"
            && called.DeclaringType.FullName == "System.GC"
            && called.Parameters.Count == 1
            && called.Parameters[0].ParameterType.FullName == "System.Boolean");

    private static MethodDefinition? FindMethod(TypeDefinition type, string name, Func<MethodDefinition, bool> predicate) =>
        type.Methods.FirstOrDefault(method => method.Name == name && predicate(method));

    private static void RewriteGetCurrentProcess(ModuleDefinition module, TypeDefinition processType, MethodDefinition method, PatchReferences references)
    {
        FieldDefinition? field = processType.Fields.FirstOrDefault(static existing => existing.Name == CurrentProcessFieldName && existing.IsStatic);
        if (field is null)
        {
            field = new FieldDefinition(CurrentProcessFieldName, FieldAttributes.Private | FieldAttributes.Static, processType);
            processType.Fields.Add(field);
        }

        MethodDefinition? ctor = FindMethod(processType, ".ctor", static m => !m.IsStatic && m.Parameters.Count == 0 && m.HasBody);
        ClearBody(method, maxStack: 3);
        ILProcessor il = method.Body.GetILProcessor();

        // if (s_currentProcess == null) s_currentProcess = new Process(); return s_currentProcess;
        // (no local: the instance stays on the stack across the branch)
        il.Append(il.Create(OpCodes.Ldsfld, field));
        il.Append(il.Create(OpCodes.Dup));
        Instruction haveProcess = il.Create(OpCodes.Ret);
        il.Append(il.Create(OpCodes.Brtrue, haveProcess));
        il.Append(il.Create(OpCodes.Pop));
        if (ctor is not null)
        {
            il.Append(il.Create(OpCodes.Newobj, ctor));
            il.Append(il.Create(OpCodes.Dup));
            il.Append(il.Create(OpCodes.Stsfld, field));
        }
        else
        {
            il.Append(il.Create(OpCodes.Ldnull));
        }

        il.Append(haveProcess);
    }

    private static void RewriteWorkingSetGetter(MethodDefinition method, PatchReferences references)
    {
        ClearBody(method, maxStack: 2);
        ILProcessor il = method.Body.GetILProcessor();
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Call, references.GcGetTotalMemory));
        il.Append(il.Create(OpCodes.Ret));
    }

    private static void RewriteConstantInt32(MethodDefinition method, int value)
    {
        ClearBody(method, maxStack: 2);
        ILProcessor il = method.Body.GetILProcessor();
        il.Append(il.Create(OpCodes.Ldc_I4, value));
        il.Append(il.Create(OpCodes.Ret));
    }

    private static void RewriteConstantString(MethodDefinition method, string value)
    {
        ClearBody(method, maxStack: 2);
        ILProcessor il = method.Body.GetILProcessor();
        il.Append(il.Create(OpCodes.Ldstr, value));
        il.Append(il.Create(OpCodes.Ret));
    }

    private static string DescribeDefaultReturn(MethodDefinition method)
    {
        TypeReference returnType = method.ReturnType;
        if (returnType.MetadataType == MetadataType.Void)
        {
            return "Make this member a no-op (ret) instead of throwing PlatformNotSupportedException.";
        }

        if (returnType.FullName == "System.Boolean")
        {
            return "Return false instead of throwing PlatformNotSupportedException.";
        }

        if (returnType.FullName == "System.String")
        {
            return "Return a default string instead of throwing PlatformNotSupportedException.";
        }

        return $"Return default({returnType.Name}) instead of throwing PlatformNotSupportedException.";
    }

    private static void RewriteDefaultReturn(MethodDefinition method, string? stringValue)
    {
        TypeReference returnType = method.ReturnType;
        ClearBody(method, maxStack: 2);
        ILProcessor il = method.Body.GetILProcessor();
        if (returnType.MetadataType == MetadataType.Void)
        {
            il.Append(il.Create(OpCodes.Ret));
            return;
        }

        if (returnType.FullName == "System.String")
        {
            if (stringValue is not null)
            {
                il.Append(il.Create(OpCodes.Ldstr, stringValue));
            }
            else
            {
                il.Append(il.Create(OpCodes.Ldnull));
            }

            il.Append(il.Create(OpCodes.Ret));
            return;
        }

        if (returnType is ArrayType arrayType)
        {
            il.Append(il.Create(OpCodes.Ldc_I4_0));
            il.Append(il.Create(OpCodes.Newarr, arrayType.ElementType));
            il.Append(il.Create(OpCodes.Ret));
            return;
        }

        if (IsValueType(returnType))
        {
            var local = new VariableDefinition(returnType);
            method.Body.Variables.Add(local);
            il.Append(il.Create(OpCodes.Ldloca, local));
            il.Append(il.Create(OpCodes.Initobj, returnType));
            il.Append(il.Create(OpCodes.Ldloc, local));
            il.Append(il.Create(OpCodes.Ret));
            return;
        }

        il.Append(il.Create(OpCodes.Ldnull));
        il.Append(il.Create(OpCodes.Ret));
    }

    private static bool IsValueType(TypeReference type)
    {
        if (type.IsValueType || type.MetadataType == MetadataType.ValueType)
        {
            return true;
        }

        return type.MetadataType is MetadataType.Boolean
            or MetadataType.Char
            or MetadataType.SByte
            or MetadataType.Byte
            or MetadataType.Int16
            or MetadataType.UInt16
            or MetadataType.Int32
            or MetadataType.UInt32
            or MetadataType.Int64
            or MetadataType.UInt64
            or MetadataType.Single
            or MetadataType.Double
            or MetadataType.IntPtr
            or MetadataType.UIntPtr;
    }

    private static void RewriteBaseConstructor(MethodDefinition ctor, MethodReference? baseCtorCall, out bool changed)
    {
        changed = false;
        if (!ctor.HasBody || !IsPlatformNotSupportedStub(ctor))
        {
            return;
        }

        ClearBody(ctor, maxStack: 2);
        ILProcessor il = ctor.Body.GetILProcessor();
        il.Append(il.Create(OpCodes.Ldarg_0));
        if (baseCtorCall is not null)
        {
            il.Append(il.Create(OpCodes.Call, baseCtorCall));
        }

        il.Append(il.Create(OpCodes.Ret));
        changed = true;
    }

    private static void ClearBody(MethodDefinition method, int maxStack)
    {
        method.Body.Instructions.Clear();
        method.Body.ExceptionHandlers.Clear();
        method.Body.Variables.Clear();
        method.Body.InitLocals = true;
        method.Body.MaxStackSize = maxStack;
    }

    private static int? FindEnumConstant(ModuleDefinition module, string enumTypeName, string fieldName)
    {
        TypeDefinition? enumType = module.GetType(enumTypeName);
        FieldDefinition? field = enumType?.Fields.FirstOrDefault(candidate => candidate.Name == fieldName);
        return field?.Constant is int value ? value : null;
    }

    private static BclPatchReport Failed(string inputPath, string error) => Failed(inputPath, [error]);

    private static BclPatchReport Failed(string inputPath, IReadOnlyList<string> errors) =>
        new(inputPath, null, BclPatchStatus.Failed, Verified: false, OutputSha256: null, OutputSizeBytes: 0, Changes: [], Errors: errors);

    private static string ComputeSha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class PatchReferences
    {
        public PatchReferences(ModuleDefinition module)
        {
            IMetadataScope coreLibrary = module.TypeSystem.CoreLibrary;
            var gcType = new TypeReference("System", "GC", module, coreLibrary);
            GcGetTotalMemory = new MethodReference("GetTotalMemory", module.TypeSystem.Int64, gcType)
            {
                HasThis = false,
                ExplicitThis = false,
            };
            GcGetTotalMemory.Parameters.Add(new ParameterDefinition(module.TypeSystem.Boolean));
        }

        public MethodReference GcGetTotalMemory { get; }
    }
}
