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
        string methodName = "F_" + patchMethod.MetadataToken.ToInt32().ToString("X8", CultureInfo.InvariantCulture);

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
                return existing;
        }

        var forwarder = new MethodDefinition(
            methodName,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.ImportReference(patchMethod.ReturnType));
        foreach (ParameterDefinition parameter in patchMethod.Parameters)
            forwarder.Parameters.Add(new ParameterDefinition(module.ImportReference(parameter.ParameterType)));

        forwarderType.Methods.Add(forwarder);
        ILProcessor il = forwarder.Body.GetILProcessor();
        for (int i = 0; i < forwarder.Parameters.Count; i++)
            il.Append(Instruction.Create(OpCodes.Ldarg, forwarder.Parameters[i]));
        il.Append(Instruction.Create(OpCodes.Call, patchMethod));
        il.Append(Instruction.Create(OpCodes.Ret));
        forwarder.Body.MaxStackSize = (short)Math.Max(1, forwarder.Parameters.Count);

        AssemblyDefinition assembly = module.Assembly;
        if (!_modifiedAssemblies.Contains(assembly))
            _modifiedAssemblies.Add(assembly);
        return forwarder;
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
