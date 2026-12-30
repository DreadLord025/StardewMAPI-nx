using Mono.Cecil;
using Mono.Cecil.Cil;


namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Adds a <c>public override bool ShouldSerializeparentSheetIndex()</c> to every concrete type derived from
/// <c>StardewValley.Item</c> that does not already declare it.
/// </summary>
/// <remarks>
/// <para>
/// The .NET 6 / .NET 9 <c>XmlSerializer</c> reflection writer (<c>ReflectionXmlSerializationWriter.WriteStructMethod</c>,
/// used on mono-nx full AOT because <c>RuntimeFeature.IsDynamicCodeSupported</c> is <see langword="false"/>) resolves
/// the <c>ShouldSerialize{Name}</c> method with <c>o.GetType().GetMethod("ShouldSerialize" + name,
/// BindingFlags.DeclaredOnly | ...)</c> and invokes the result without a null check. Stardew Valley declares
/// <c>public virtual bool Item.ShouldSerializeparentSheetIndex()</c> on the abstract base class and no concrete
/// <c>Item</c> type overrides it, so the <c>DeclaredOnly</c> lookup on the runtime type returns <see langword="null"/>
/// and saving any item throws <see cref="NullReferenceException"/> wrapped in
/// <see cref="InvalidOperationException"/> ("There was an error generating the XML document."). Upstream dotnet/runtime
/// fixed the writer to use the cached <c>MemberMapping.CheckShouldPersistMethodInfo</c> (PR #126035, .NET 11).
/// </para>
/// <para>
/// Each added override is three instructions (<c>ldarg.0; call bool StardewValley.Item::ShouldSerializeparentSheetIndex(); ret</c>)
/// and forwards to the base implementation, so the serialized XML is byte-identical to the desktop dynamic serializer.
/// </para>
/// </remarks>
internal sealed class AddItemShouldSerializeOverridesPass : IGamePatchPass
{
    private const string ItemTypeFullName = "StardewValley.Item";
    private const string ShouldSerializeMethodName = "ShouldSerializeparentSheetIndex";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.AddItemShouldSerializeOverridesId,
        "Add ShouldSerializeparentSheetIndex overrides to concrete Item types",
        "Adds a public override bool ShouldSerializeparentSheetIndex() forwarding to StardewValley.Item.ShouldSerializeparentSheetIndex() to every concrete Item-derived type that does not declare it. The .NET 9 XmlSerializer reflection writer (used on mono-nx full AOT where RuntimeFeature.IsDynamicCodeSupported is false) looks up ShouldSerialize{Name} with BindingFlags.DeclaredOnly on the runtime type and invokes the result without a null check, so inherited Item.ShouldSerializeparentSheetIndex makes saving every item throw NullReferenceException; the overrides make that DeclaredOnly lookup succeed with unchanged behavior.",
        "All concrete classes derived from StardewValley.Item that do not declare a ShouldSerializeparentSheetIndex method (1.6.15: 46 types: Object, Chest, ColoredObject, Furniture, Tool subclasses Axe/Pickaxe/Hoe/WateringCan/MeleeWeapon/FishingRod/..., Hat, Clothing, Ring, CombinedRing, Boots, SpecialItem, ...)",
        GamePatchRisk.Low,
        "Each added method is 3 instructions (ldarg.0; call StardewValley.Item::ShouldSerializeparentSheetIndex(); ret) and preserves the exact save XML. Covers every vanilla Item type in SaveGame.Save, Farmer/SaveGameInfo and location saves. Mods that define new Item subclasses still inherit the method without overriding it and would hit the same BCL bug until they override ShouldSerializeparentSheetIndex themselves or the BCL is updated to the .NET 11 fix.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? itemType = module.GetType(ItemTypeFullName);
        if (itemType is null)
        {
            return execution.Skipped($"Target type '{ItemTypeFullName}' was not found in this assembly.");
        }

        MethodDefinition? baseMethod = FindAnyShouldSerializeMethod(itemType);
        if (baseMethod is null)
        {
            return execution.Skipped(
                $"Target method '{ItemTypeFullName}.{ShouldSerializeMethodName}()' was not found in this assembly; nothing to mirror (the reflection-writer crash does not apply).");
        }

        if (baseMethod.IsStatic
            || !baseMethod.HasThis
            || baseMethod.Parameters.Count != 0
            || baseMethod.ReturnType.MetadataType != MetadataType.Boolean
            || !baseMethod.IsPublic
            || !baseMethod.IsVirtual
            || baseMethod.IsFinal)
        {
            return execution.Unsupported(
                $"'{IlFormatting.MethodDisplayName(baseMethod)}' has an unexpected signature; expected an overridable public virtual instance bool method with no parameters. Refusing to patch.");
        }

        var candidates = new List<(TypeDefinition Type, MethodDefinition Target)>();
        var alreadyDeclared = new List<TypeDefinition>();
        foreach (TypeDefinition type in module.GetTypes())
        {
            if (type == itemType || !DerivesFrom(type, itemType))
            {
                continue;
            }

            if (FindShouldSerializeMethod(type) is not null)
            {
                alreadyDeclared.Add(type);
                continue;
            }

            if (type.IsAbstract || type.IsInterface)
            {
                continue;
            }

            MethodDefinition? nearest = FindNearestBaseOverride(type, itemType, baseMethod, out string? chainError);
            if (nearest is null)
            {
                return execution.Unsupported(chainError!);
            }

            candidates.Add((type, nearest));
        }

        if (candidates.Count == 0)
        {
            if (alreadyDeclared.Count == 0)
            {
                return execution.Skipped($"No concrete type derived from '{ItemTypeFullName}' was found in this assembly.");
            }

            return execution.Skipped(
                $"Already patched: all {alreadyDeclared.Count} concrete '{ItemTypeFullName}'-derived type(s) already declare {ShouldSerializeMethodName}().");
        }

        candidates.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Type.FullName, right.Type.FullName));
        string edit =
            $"Add public override bool {ShouldSerializeMethodName}() forwarding to the nearest base override so the reflection XML writer's DeclaredOnly ShouldSerialize lookup finds it on the runtime type with unchanged behavior.";

        foreach ((TypeDefinition type, MethodDefinition nearest) in candidates)
        {
            MethodDefinition method = CreateOverride(module, nearest);
            execution.CommitMethodAddition(type, method, edit.Replace("the nearest base override", $"{nearest.DeclaringType!.FullName}.{ShouldSerializeMethodName}()", StringComparison.Ordinal));
        }

        execution.AddDetail(
            $"Added {ShouldSerializeMethodName}() to {candidates.Count} concrete '{ItemTypeFullName}'-derived type(s) "
            + $"({string.Join(", ", candidates.Select(static candidate => candidate.Type.FullName))})"
            + (alreadyDeclared.Count > 0
                ? $"; {alreadyDeclared.Count} type(s) already declared it and were left unchanged ({string.Join(", ", alreadyDeclared.Select(static type => type.FullName).OrderBy(static name => name, StringComparer.Ordinal))})."
                : "."));
        return execution.Applied(
            $"Added a {ShouldSerializeMethodName}() override forwarding to the nearest base {ShouldSerializeMethodName}() implementation on {candidates.Count} concrete Item-derived type(s); "
            + "every concrete Item type now resolves ShouldSerializeparentSheetIndex via BindingFlags.DeclaredOnly with unchanged serialization behavior.");
    }

    private static MethodDefinition? FindAnyShouldSerializeMethod(TypeDefinition type) =>
        type.Methods.FirstOrDefault(method => string.Equals(method.Name, ShouldSerializeMethodName, StringComparison.Ordinal));

    private static MethodDefinition? FindShouldSerializeMethod(TypeDefinition type)
    {
        foreach (MethodDefinition method in type.Methods)
        {
            if (string.Equals(method.Name, ShouldSerializeMethodName, StringComparison.Ordinal)
                && IsValidOverrideSignature(method))
            {
                return method;
            }
        }

        return null;
    }

    private static bool IsValidOverrideSignature(MethodDefinition method) =>
        !method.IsStatic
        && method.HasThis
        && method.Parameters.Count == 0
        && method.ReturnType.MetadataType == MetadataType.Boolean
        && method.IsPublic
        && method.IsVirtual
        && !method.IsFinal;

    private static MethodDefinition? FindNearestBaseOverride(TypeDefinition type, TypeDefinition itemType, MethodDefinition itemMethod, out string? error)
    {
        error = null;
        TypeReference? current = type.BaseType;
        int guard = 0;
        while (current is not null && guard++ < 128)
        {
            TypeDefinition? resolved;
            try
            {
                resolved = current.Resolve();
            }
            catch (AssemblyResolutionException)
            {
                resolved = null;
            }

            if (resolved is null)
            {
                break;
            }

            if (resolved == itemType || string.Equals(resolved.FullName, itemType.FullName, StringComparison.Ordinal))
            {
                return itemMethod;
            }

            var sameName = resolved.Methods
                .Where(method => string.Equals(method.Name, ShouldSerializeMethodName, StringComparison.Ordinal))
                .ToList();
            if (sameName.Count > 0)
            {
                MethodDefinition? valid = sameName.FirstOrDefault(IsValidOverrideSignature);
                if (valid is not null)
                {
                    return valid;
                }

                error = $"Intermediate base type '{resolved.FullName}' declares '{ShouldSerializeMethodName}' with an unexpected signature; refusing to bypass it with an override that forwards elsewhere.";
                return null;
            }

            current = resolved.BaseType;
        }

        return itemMethod;
    }

    private static bool DerivesFrom(TypeDefinition type, TypeDefinition baseType)
    {
        TypeReference? current = type.BaseType;
        while (current is not null)
        {
            if (string.Equals(current.FullName, baseType.FullName, StringComparison.Ordinal))
            {
                return true;
            }

            TypeDefinition? resolved;
            try
            {
                resolved = current.Resolve();
            }
            catch (AssemblyResolutionException)
            {
                return false;
            }

            if (resolved is null)
            {
                return false;
            }

            if (resolved == baseType)
            {
                return true;
            }

            current = resolved.BaseType;
        }

        return false;
    }

    private static MethodDefinition CreateOverride(ModuleDefinition module, MethodDefinition baseMethod)
    {
        var method = new MethodDefinition(
            ShouldSerializeMethodName,
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual,
            module.TypeSystem.Boolean)
        {
            ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed,
        };
        method.Body = new MethodBody(method)
        {
            InitLocals = false,
            MaxStackSize = 8,
        };
        ILProcessor il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, baseMethod);
        il.Emit(OpCodes.Ret);
        return method;
    }
}
