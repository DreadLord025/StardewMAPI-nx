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

        MethodDefinition? baseMethod = FindShouldSerializeMethod(itemType);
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

        var candidates = new List<TypeDefinition>();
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

            candidates.Add(type);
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

        candidates.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.FullName, right.FullName));
        string edit =
            $"Add public override bool {ShouldSerializeMethodName}() forwarding to {ItemTypeFullName}.{ShouldSerializeMethodName}() so the reflection XML writer's DeclaredOnly ShouldSerialize lookup finds it on the runtime type.";

        foreach (TypeDefinition type in candidates)
        {
            MethodDefinition method = CreateOverride(module, baseMethod);
            execution.CommitMethodAddition(type, method, edit);
        }

        execution.AddDetail(
            $"Added {ShouldSerializeMethodName}() to {candidates.Count} concrete '{ItemTypeFullName}'-derived type(s) "
            + $"({string.Join(", ", candidates.Select(static type => type.FullName))})"
            + (alreadyDeclared.Count > 0
                ? $"; {alreadyDeclared.Count} type(s) already declared it and were left unchanged ({string.Join(", ", alreadyDeclared.Select(static type => type.FullName).OrderBy(static name => name, StringComparer.Ordinal))})."
                : "."));
        return execution.Applied(
            $"Added a {ShouldSerializeMethodName}() override forwarding to {ItemTypeFullName}.{ShouldSerializeMethodName}() on {candidates.Count} concrete Item-derived type(s); "
            + "every concrete Item type now resolves ShouldSerializeparentSheetIndex via BindingFlags.DeclaredOnly with unchanged serialization behavior.");
    }

    private static MethodDefinition? FindShouldSerializeMethod(TypeDefinition type)
    {
        foreach (MethodDefinition method in type.Methods)
        {
            if (string.Equals(method.Name, ShouldSerializeMethodName, StringComparison.Ordinal))
            {
                return method;
            }
        }

        return null;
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
