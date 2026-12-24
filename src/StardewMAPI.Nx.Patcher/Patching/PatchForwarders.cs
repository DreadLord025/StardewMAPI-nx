using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Emits public static forwarder methods into a mod assembly for injected patch calls that would
/// otherwise cross an assembly boundary to a non-public patch method or non-public declaring type.
/// The original patch method keeps its visibility (mods resolve their own patch methods by
/// reflection with <c>BindingFlags.NonPublic</c>; changing them to public breaks that lookup),
/// while the patched target assembly calls the public forwarder in the mod assembly. This is the
/// AOT-safe equivalent of Harmony's skipVisibility dynamic wrappers.
/// </summary>
internal static class PatchForwarders
{
    public const string ForwarderNamespace = "StardewMAPI.Nx";
    public const string ForwarderTypeName = "PatchForwarders";

    private static readonly List<AssemblyDefinition> _modifiedAssemblies = [];

    public static IReadOnlyList<AssemblyDefinition> ModifiedAssemblies => _modifiedAssemblies;

    public static void Reset()
    {
        _modifiedAssemblies.Clear();
    }

    /// <summary>Return the method to call from the patched target module: the patch method itself when
    /// it is already publicly accessible, otherwise a public forwarder in the same mod assembly.</summary>
    public static MethodReference GetCallTarget(ModuleDefinition targetModule, ScannedPatch patch)
    {
        MethodDefinition patchMethod = patch.Method;
        if (patchMethod.IsPublic && IsEffectivelyPublic(patchMethod.DeclaringType))
        {
            return targetModule.ImportReference(patchMethod);
        }

        MethodDefinition forwarder = EnsureForwarder(patchMethod);
        return targetModule.ImportReference(forwarder);
    }

    /// <summary>Create (or return an existing) public static forwarder for <paramref name="patchMethod"/>
    /// in its own module. The forwarder name is derived from the patch method's metadata token, which is
    /// stable while the method exists, so repeated apply runs reuse the same forwarder.</summary>
    public static MethodDefinition EnsureForwarder(MethodDefinition patchMethod)
    {
        if (patchMethod.IsGenericInstance || patchMethod.HasGenericParameters)
            throw new InvalidOperationException($"Generic patch method '{patchMethod.FullName}' cannot be forwarded.");

        ModuleDefinition module = patchMethod.Module;
        AssemblyDefinition assembly = module.Assembly;
        string methodName = "F_" + patchMethod.MetadataToken.ToInt32().ToString("X8", CultureInfo.InvariantCulture);

        // A public forwarder lives in a different type than the patch method. A private patch method
        // (or one on a private nested type) is not accessible from another type even in the same
        // assembly (MethodAccessException on Mono AOT); widen it to internal/assembly visibility,
        // which keeps BindingFlags.NonPublic reflection working (unlike making it public).
        bool visibilityChanged = false;
        if ((patchMethod.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public)
        {
            patchMethod.Attributes = (patchMethod.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Assembly;
            visibilityChanged = true;
        }

        for (TypeDefinition? declaring = patchMethod.DeclaringType; declaring is not null; declaring = declaring.DeclaringType)
        {
            if (declaring.DeclaringType is null)
                continue;
            TypeAttributes visibility = declaring.Attributes & TypeAttributes.VisibilityMask;
            if (visibility is not (TypeAttributes.NestedPublic or TypeAttributes.NestedAssembly or TypeAttributes.NestedFamORAssem))
            {
                declaring.Attributes = (declaring.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.NestedAssembly;
                visibilityChanged = true;
            }
        }

        TypeDefinition? forwarderType = module.Types.FirstOrDefault(t => t.Namespace == ForwarderNamespace && t.Name == ForwarderTypeName);
        if (forwarderType is null)
        {
            forwarderType = new TypeDefinition(
                ForwarderNamespace,
                ForwarderTypeName,
                TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                module.TypeSystem.Object);
            module.Types.Add(forwarderType);
        }
        else
        {
            MethodDefinition? existing = forwarderType.Methods.FirstOrDefault(m => m.Name == methodName && m.Parameters.Count == patchMethod.Parameters.Count);
            if (existing is not null)
            {
                // A reused/modified mod assembly can carry a stale forwarder with the same token-derived
                // name that forwards to a different patch method (tokens shift after a rewrite). Only
                // reuse the forwarder when it still targets this patch method with the same signature.
                if (IsForwarderFor(existing, patchMethod))
                {
                    if (visibilityChanged && !_modifiedAssemblies.Contains(assembly))
                        _modifiedAssemblies.Add(assembly);
                    return existing;
                }

                forwarderType.Methods.Remove(existing);
            }
        }

        var forwarder = new MethodDefinition(
            methodName,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.ImportReference(patchMethod.ReturnType));
        PromoteSignatureType(module, patchMethod.ReturnType);
        foreach (ParameterDefinition parameter in patchMethod.Parameters)
        {
            PromoteSignatureType(module, parameter.ParameterType);
            forwarder.Parameters.Add(new ParameterDefinition(module.ImportReference(parameter.ParameterType)));
        }

        forwarderType.Methods.Add(forwarder);
        ILProcessor il = forwarder.Body.GetILProcessor();
        for (int i = 0; i < forwarder.Parameters.Count; i++)
            il.Append(Instruction.Create(OpCodes.Ldarg, forwarder.Parameters[i]));
        il.Append(Instruction.Create(OpCodes.Call, patchMethod));
        il.Append(Instruction.Create(OpCodes.Ret));
        forwarder.Body.MaxStackSize = (short)Math.Max(1, forwarder.Parameters.Count);
        if (!_modifiedAssemblies.Contains(assembly))
            _modifiedAssemblies.Add(assembly);
        return forwarder;
    }

    /// <summary>Redirect direct IL calls in a patched target assembly to non-public members of mod
    /// assemblies through public forwarders. Patch-method calls are already routed by
    /// <see cref="GetCallTarget"/>; this also covers calls emitted by previous transpilers (which may
    /// reference private/internal helper methods of the mod assembly) and any other cross-assembly
    /// references introduced by injection.</summary>
    public static void RedirectNonPublicModCalls(ModuleDefinition targetModule, IReadOnlyList<AssemblyDefinition> modAssemblies)
    {
        if (modAssemblies.Count == 0)
            return;

        var byName = new Dictionary<string, AssemblyDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (AssemblyDefinition assembly in modAssemblies)
        {
            string name = assembly.Name.Name;
            if (!byName.ContainsKey(name))
                byName[name] = assembly;
        }

        foreach (TypeDefinition type in EnumerateTypes(targetModule.Types))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                    continue;

                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Ldftn))
                        continue;

                    MethodReference? reference = instruction.Operand as MethodReference;
                    if (reference is null)
                        continue;

                    string? assemblyName = GetScopeAssemblyName(reference.DeclaringType);
                    if (assemblyName is null || !byName.TryGetValue(assemblyName, out AssemblyDefinition? modAssembly))
                        continue;

                    MethodDefinition? definition = FindMethodDefinition(modAssembly, reference);
                    if (definition is null || definition.IsConstructor || definition.HasGenericParameters)
                        continue;
                    if (definition.IsPublic && IsEffectivelyPublic(definition.DeclaringType))
                        continue;

                    MethodDefinition forwarder = EnsureForwarder(definition);
                    instruction.Operand = targetModule.ImportReference(forwarder);
                }
            }
        }
    }

    private static string? GetScopeAssemblyName(TypeReference? type)
    {
        while (type is not null)
        {
            if (type.Scope is AssemblyNameReference assemblyName)
                return assemblyName.Name;
            if (type.Scope is ModuleDefinition module)
                return module.Assembly?.Name.Name;
            if (type is not TypeSpecification specification)
                break;
            type = specification.ElementType;
        }

        return null;
    }

    private static MethodDefinition? FindMethodDefinition(AssemblyDefinition assembly, MethodReference reference)
    {
        string declaringFullName = reference.DeclaringType.FullName.Replace('+', '/');
        TypeDefinition? type = EnumerateTypes(assembly.MainModule.Types)
            .FirstOrDefault(t => string.Equals(t.FullName.Replace('+', '/'), declaringFullName, StringComparison.Ordinal));
        if (type is null)
            return null;

        foreach (MethodDefinition candidate in type.Methods)
        {
            if (!string.Equals(candidate.Name, reference.Name, StringComparison.Ordinal))
                continue;
            if (candidate.Parameters.Count != reference.Parameters.Count)
                continue;
            bool match = true;
            for (int i = 0; i < candidate.Parameters.Count; i++)
            {
                if (!string.Equals(candidate.Parameters[i].ParameterType.FullName, reference.Parameters[i].ParameterType.FullName, StringComparison.Ordinal))
                {
                    match = false;
                    break;
                }
            }

            if (match)
                return candidate;
        }

        return null;
    }

    private static IEnumerable<TypeDefinition> EnumerateTypes(IEnumerable<TypeDefinition> types)
    {
        foreach (TypeDefinition type in types)
        {
            yield return type;
            foreach (TypeDefinition nested in EnumerateTypes(type.NestedTypes))
                yield return nested;
        }
    }

    private static bool IsForwarderFor(MethodDefinition forwarder, MethodDefinition patchMethod)
    {
        if (!forwarder.HasBody ||
            forwarder.ReturnType.FullName != patchMethod.ReturnType.FullName ||
            forwarder.Parameters.Count != patchMethod.Parameters.Count)
        {
            return false;
        }

        for (int i = 0; i < forwarder.Parameters.Count; i++)
        {
            if (forwarder.Parameters[i].ParameterType.FullName != patchMethod.Parameters[i].ParameterType.FullName)
                return false;
        }

        foreach (Instruction instruction in forwarder.Body.Instructions)
        {
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
                continue;
            if (instruction.Operand is not MethodReference target)
                continue;
            return target.Name == patchMethod.Name &&
                   target.DeclaringType.FullName == patchMethod.DeclaringType.FullName;
        }

        return false;
    }

    /// <summary>A public forwarder cannot expose non-public parameter/return types of the mod assembly
    /// (e.g. private __state types), so widen the visibility of those types in the same module.</summary>
    private static void PromoteSignatureType(ModuleDefinition module, TypeReference type)
    {
        while (type is TypeSpecification specification)
            type = specification.ElementType;
        if (type is not TypeDefinition definition || definition.Module != module)
        {
            try
            {
                TypeDefinition? resolved = type.Resolve();
                if (resolved is null || resolved.Module != module)
                    return;
                definition = resolved;
            }
            catch (Exception)
            {
                return;
            }
        }

        for (TypeDefinition? current = definition; current is not null; current = current.DeclaringType)
        {
            if (current.DeclaringType is null)
            {
                if ((current.Attributes & TypeAttributes.VisibilityMask) != TypeAttributes.Public)
                    current.Attributes = (current.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.Public;
            }
            else if (!current.IsNestedPublic)
            {
                current.Attributes = (current.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.NestedPublic;
            }
        }
    }

    private static bool IsEffectivelyPublic(TypeDefinition type)
    {
        TypeDefinition? current = type;
        while (current is not null)
        {
            if (current.IsNested)
            {
                if (!current.IsNestedPublic)
                    return false;
            }
            else if (!current.IsPublic)
            {
                return false;
            }

            current = current.DeclaringType;
        }

        return true;
    }
}
