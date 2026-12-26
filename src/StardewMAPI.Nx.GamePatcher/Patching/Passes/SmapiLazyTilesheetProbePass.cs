using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass (no-JIT <c>StardewModdingAPI.dll</c>): makes the map tilesheet existence probe in
/// <c>ModContentManager.TryGetTilesheetAssetName(string, string, out IAssetName, out string)</c> cheap.
/// <para>
/// Upstream SMAPI resolves a map tilesheet that is not a file in the content pack folder by calling
/// <c>this.GameContentManager.LoadLocalized&lt;Texture2D&gt;(contentKey, Language, useCache: true)</c> just to see
/// whether the asset exists. That loads the full texture through the content pipeline (Content Patcher
/// <c>Load</c> patches: read PNG from the mod folder + managed PNG decode + GPU upload; vanilla tilesheets:
/// XNB decode + upload) for every tilesheet of every map loaded through <c>ModContentManager</c>
/// (<c>FixTilesheetPaths</c>), i.e. Content Patcher map <c>Load</c> replacements, <c>EditMap</c> source maps and
/// custom location maps - even though the patched xTile display device loads tilesheets lazily on first draw.
/// </para>
/// <para>
/// The pass inserts, at the start of the existing <c>try</c> block (before the <c>LoadLocalized</c> call):
/// </para>
/// <code>
/// if (StardewMAPI.Nx.ModContent.TilesheetLookup.LazyExistsEnabled()
///     &amp;&amp; this.GameContentManager.DoesAssetExist&lt;Texture2D&gt;(contentKey))
/// {
///     assetName = contentKey;
///     return true;
/// }
/// // original LoadLocalized probe (localized-only tilesheets, legacy loaders, or kill switch)
/// </code>
/// <para>
/// <c>DoesAssetExist&lt;Texture2D&gt;</c> on the game content manager checks the vanilla content file, managed
/// asset keys and content-pipeline load operations (Content Patcher loaders) without decoding or uploading any
/// texture. When it returns false the original <c>LoadLocalized</c> probe still runs unchanged, so localized
/// tilesheets and loaders that do not report existence behave exactly as before. The inserted code stays
/// inside the method's existing <c>try</c>/<c>catch (object)</c> block, so the error handling is unchanged.
/// Kill switch: <c>STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0</c> in <c>aot_config.ini</c> <c>[mono] env</c>.
/// </para>
/// </summary>
internal sealed class SmapiLazyTilesheetProbePass : IOptInPatchPass
{
    internal const string ModContentManagerTypeName = "StardewModdingAPI.Framework.ContentManagers.ModContentManager";
    internal const string ContentManagerInterfaceTypeName = "StardewModdingAPI.Framework.ContentManagers.IContentManager";
    internal const string AssetNameTypeName = "StardewModdingAPI.Framework.Content.AssetName";
    internal const string TryGetTilesheetAssetNameMethodName = "TryGetTilesheetAssetName";
    internal const string GameContentManagerFieldName = "GameContentManager";
    internal const string DoesAssetExistMethodName = "DoesAssetExist";
    internal const string LoadLocalizedMethodName = "LoadLocalized";
    internal const string TextureTypeName = "Microsoft.Xna.Framework.Graphics.Texture2D";
    internal const string HelperAssemblyName = GamePatchCatalog.ModContentImagesAssemblyName;
    internal const string HelperTypeName = GamePatchCatalog.TilesheetLookupTypeName;
    internal const string HelperMethodName = GamePatchCatalog.TilesheetLookupMethodName;

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.SmapiLazyTilesheetProbeId,
        "SMAPI map tilesheet existence probe asks DoesAssetExist instead of loading the texture",
        "In StardewModdingAPI.dll ModContentManager.TryGetTilesheetAssetName(string, string, out IAssetName, out string), before the game-assets probe GameContentManager.LoadLocalized<Texture2D>(contentKey, Language, useCache: true), inserts: if StardewMAPI.Nx.ModContent.TilesheetLookup.LazyExistsEnabled() && GameContentManager.DoesAssetExist<Texture2D>(contentKey) { assetName = contentKey; return true; }. Loading a mod map through ModContentManager (Content Patcher map Load/EditMap source maps, custom locations) resolves its tilesheets without decoding/uploading the tilesheet textures; when DoesAssetExist is false the original LoadLocalized probe still runs. Kill switch: STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0.",
        "StardewModdingAPI.Framework.ContentManagers.ModContentManager::TryGetTilesheetAssetName(System.String, System.String, StardewModdingAPI.IAssetName&, System.String&); adds an assembly reference to StardewMAPI.Nx.ModContent (TilesheetLookup.LazyExistsEnabled) and calls IContentManager.DoesAssetExist<Texture2D>(IAssetName)",
        GamePatchRisk.Low,
        "Behaviour-preserving optimisation of SMAPI's existence check: the original try/catch and the original LoadLocalized probe (fallback when DoesAssetExist<Texture2D> returns false) are kept; only the fast path returns early with the same assetName. Targets the no-JIT SMAPI 4.5.2 build's known method shape (refuses unknown IL). Requires StardewMAPI.Nx.ModContent.dll (TilesheetLookup) next to StardewModdingAPI.dll in aot-inputs. A tilesheet that DoesAssetExist reports as existing but whose loader fails at load time now fails at first draw/use instead of at map load. Kill switch: STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0 restores the eager LoadLocalized probe at runtime.",
        GamePatchCatalog.StardewModdingApiAssemblyName);

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;

        TypeDefinition? manager = module.GetType(ModContentManagerTypeName);
        if (manager is null)
        {
            return execution.Skipped($"Target type '{ModContentManagerTypeName}' was not found in this assembly.");
        }

        MethodDefinition? method = manager.Methods.FirstOrDefault(static m =>
            m.Name == TryGetTilesheetAssetNameMethodName
            && !m.IsStatic
            && m.ReturnType.MetadataType == MetadataType.Boolean
            && m.Parameters.Count == 4
            && m.Parameters[0].ParameterType.FullName == "System.String"
            && m.Parameters[1].ParameterType.FullName == "System.String"
            && m.Parameters[2].ParameterType is ByReferenceType assetNameParam
            && assetNameParam.ElementType.FullName == "StardewModdingAPI.IAssetName"
            && m.Parameters[3].ParameterType is ByReferenceType errorParam
            && errorParam.ElementType.FullName == "System.String");
        if (method is null)
        {
            return execution.Skipped($"Target method '{ModContentManagerTypeName}::{TryGetTilesheetAssetNameMethodName}(string, string, out IAssetName, out string)' was not found in this assembly.");
        }

        if (!method.HasBody)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(method)}' has no IL body.");
        }

        IList<Instruction> instructions = method.Body.Instructions;
        if (instructions.Any(static instruction => instruction.Operand is MethodReference call
            && call.DeclaringType.FullName == HelperTypeName
            && call.Name == HelperMethodName))
        {
            return execution.Skipped($"Already patched: {IlFormatting.MethodDisplayName(method)} already probes tilesheets with {HelperTypeName}.{HelperMethodName}().");
        }

        // Validate the known no-JIT SMAPI 4.5.2 shape before touching the body:
        //   .try { ... ldarg.0; ldfld IContentManager GameContentManager; ldloc assetName; ldarg.0; ldfld IContentManager GameContentManager; callvirt get_Language; ldc.i4.1; callvirt LoadLocalized<Texture2D>(IAssetName, LanguageCode, bool); pop; ... } catch [System.Object] { ... }
        if (method.Body.ExceptionHandlers.Count != 1)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(method)}' has {method.Body.ExceptionHandlers.Count} exception handler(s); expected the single try/catch(Object) of SMAPI 4.5.2; refusing to patch.");
        }

        ExceptionHandler handler = method.Body.ExceptionHandlers[0];
        if (handler.HandlerType != ExceptionHandlerType.Catch || handler.CatchType?.FullName != "System.Object" || handler.TryStart is null || handler.TryEnd is null)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(method)}' does not have the expected try/catch(Object) shape; refusing to patch.");
        }

        int loadCallIndex = -1;
        GenericInstanceMethod? loadLocalized = null;
        for (int i = 0; i < instructions.Count; i++)
        {
            Instruction instruction = instructions[i];
            if (instruction.OpCode.Code == Code.Callvirt
                && instruction.Operand is GenericInstanceMethod generic
                && generic.ElementMethod.Name == LoadLocalizedMethodName
                && generic.ElementMethod.DeclaringType.FullName == ContentManagerInterfaceTypeName
                && generic.GenericArguments.Count == 1
                && generic.GenericArguments[0].FullName == TextureTypeName)
            {
                if (loadCallIndex >= 0)
                {
                    return execution.Unsupported($"'{IlFormatting.MethodDisplayName(method)}' contains more than one IContentManager.LoadLocalized<Texture2D> call; refusing to patch an unknown implementation.");
                }

                loadCallIndex = i;
                loadLocalized = generic;
            }
        }

        if (loadCallIndex < 0 || loadLocalized is null)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(method)}' does not contain the expected IContentManager.LoadLocalized<Texture2D> probe; refusing to patch an unknown implementation.");
        }

        const int sequenceBeforeCall = 7;
        if (loadCallIndex < sequenceBeforeCall || loadCallIndex + 1 >= instructions.Count)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(method)}': IContentManager.LoadLocalized<Texture2D> probe has no room for the expected argument sequence; refusing to patch.");
        }

        Instruction argSequenceStart = instructions[loadCallIndex - sequenceBeforeCall];
        Instruction popAfterCall = instructions[loadCallIndex + 1];

        // contentKey local: stored right before the try block starts (real SMAPI IL: stloc.0; .try { ... }).
        Instruction? beforeTry = null;
        for (int i = 1; i < instructions.Count; i++)
        {
            if (ReferenceEquals(instructions[i], handler.TryStart))
            {
                beforeTry = instructions[i - 1];
                break;
            }
        }

        VariableDefinition? contentKeyVariable = beforeTry is not null && TryGetStoredLocal(method.Body, beforeTry, out VariableDefinition? storedKey) ? storedKey : null;
        VariableDefinition? resultVariable = instructions.Count >= 2 && instructions[^1].OpCode.Code == Code.Ret && TryGetLoadedLocal(method.Body, instructions[^2], out VariableDefinition? loadedResult) ? loadedResult : null;
        if (contentKeyVariable is null
            || contentKeyVariable.VariableType.FullName != AssetNameTypeName
            || resultVariable is null
            || resultVariable.VariableType.MetadataType != MetadataType.Boolean)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(method)}': expected an AssetName contentKey local stored right before the try block and a bool result local returned by 'ldloc; ret'; refusing to patch.");
        }

        bool shapeMatches =
            instructions[loadCallIndex - 7].OpCode.Code == Code.Ldarg_0
            && instructions[loadCallIndex - 6].OpCode.Code == Code.Ldfld
            && instructions[loadCallIndex - 6].Operand is FieldReference firstField
            && firstField.Name == GameContentManagerFieldName
            && firstField.DeclaringType.FullName == ModContentManagerTypeName
            && TryGetLoadedLocal(method.Body, instructions[loadCallIndex - 5], out VariableDefinition? keyLoadedForArgument)
            && ReferenceEquals(keyLoadedForArgument, contentKeyVariable)
            && instructions[loadCallIndex - 4].OpCode.Code == Code.Ldarg_0
            && instructions[loadCallIndex - 3].OpCode.Code == Code.Ldfld
            && instructions[loadCallIndex - 3].Operand is FieldReference secondField
            && secondField.Name == GameContentManagerFieldName
            && instructions[loadCallIndex - 2].OpCode.Code == Code.Callvirt
            && instructions[loadCallIndex - 2].Operand is MethodReference getLanguage
            && getLanguage.Name == "get_Language"
            && getLanguage.DeclaringType.FullName == ContentManagerInterfaceTypeName
            && instructions[loadCallIndex - 1].OpCode.Code == Code.Ldc_I4_1
            && popAfterCall.OpCode.Code == Code.Pop;
        if (!shapeMatches)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(method)}': IContentManager.LoadLocalized<Texture2D> probe does not have the expected (GameContentManager, contentKey, Language, true) argument sequence; refusing to patch.");
        }

        TypeReference? contentManagerType = module.GetType(ContentManagerInterfaceTypeName) ?? (TypeReference?)module.GetTypeReferences().FirstOrDefault(static r => r.FullName == ContentManagerInterfaceTypeName);
        MethodDefinition? doesAssetExistDefinition = contentManagerType?.Resolve()?.Methods.FirstOrDefault(static m =>
            m.Name == DoesAssetExistMethodName
            && m.HasGenericParameters
            && m.GenericParameters.Count == 1
            && m.Parameters.Count == 1
            && m.Parameters[0].ParameterType.FullName == "StardewModdingAPI.IAssetName"
            && m.ReturnType.MetadataType == MetadataType.Boolean);
        if (doesAssetExistDefinition is null)
        {
            return execution.Unsupported($"Could not resolve '{ContentManagerInterfaceTypeName}.{DoesAssetExistMethodName}<T>(IAssetName)'; refusing to patch.");
        }

        TypeReference textureType = loadLocalized.GenericArguments[0];
        var doesAssetExist = new GenericInstanceMethod(doesAssetExistDefinition);
        doesAssetExist.GenericArguments.Add(textureType);
        FieldReference contentManagerField = ((FieldReference)instructions[loadCallIndex - 6].Operand);

        AssemblyNameReference helperAssembly = FindOrAddAssemblyReference(module, HelperAssemblyName, new Version(0, 1, 0, 0));
        const string helperNamespace = "StardewMAPI.Nx.ModContent";
        var helperType = new TypeReference(helperNamespace, "TilesheetLookup", module, helperAssembly);
        var helperCall = new MethodReference(HelperMethodName, module.TypeSystem.Boolean, helperType)
        {
            HasThis = false,
            ExplicitThis = false,
        };

        Instruction retResult = instructions[^2];
        string editDescription = $"Insert a fast path at the start of the try block of {ModContentManagerTypeName}::{TryGetTilesheetAssetNameMethodName}: when {HelperTypeName}.{HelperMethodName}() is true and GameContentManager.DoesAssetExist<Texture2D>(contentKey) is true, set assetName = contentKey and return true without calling LoadLocalized<Texture2D> (the original probe stays as the fallback).";

        execution.CommitEdit(method, editDescription, editor =>
        {
            IList<Instruction> live = editor.Instructions;
            Instruction originalStart = argSequenceStart;
            Instruction callHelper = Instruction.Create(OpCodes.Call, helperCall);
            Instruction skipFastPath = Instruction.Create(OpCodes.Brfalse, originalStart);
            Instruction loadThis = Instruction.Create(OpCodes.Ldarg_0);
            Instruction loadContentManager = Instruction.Create(OpCodes.Ldfld, contentManagerField);
            Instruction loadKeyForExists = Instruction.Create(OpCodes.Ldloc, contentKeyVariable);
            Instruction callDoesAssetExist = Instruction.Create(OpCodes.Callvirt, doesAssetExist);
            Instruction skipFastPathOnMissing = Instruction.Create(OpCodes.Brfalse, originalStart);
            Instruction loadOutAssetName = Instruction.Create(OpCodes.Ldarg_3);
            Instruction loadKeyResult = Instruction.Create(OpCodes.Ldloc, contentKeyVariable);
            Instruction storeOutAssetName = Instruction.Create(OpCodes.Stind_Ref);
            Instruction loadTrue = Instruction.Create(OpCodes.Ldc_I4_1);
            Instruction storeResult = Instruction.Create(OpCodes.Stloc, resultVariable);
            Instruction leaveToReturn = Instruction.Create(OpCodes.Leave, retResult);

            int index = live.IndexOf(originalStart);
            if (index < 0)
            {
                throw new InvalidOperationException("Could not locate the insertion point in the method body.");
            }

            Instruction[] inserted =
            [
                callHelper,
                skipFastPath,
                loadThis,
                loadContentManager,
                loadKeyForExists,
                callDoesAssetExist,
                skipFastPathOnMissing,
                loadOutAssetName,
                loadKeyResult,
                storeOutAssetName,
                loadTrue,
                storeResult,
                leaveToReturn,
            ];
            foreach (Instruction instruction in inserted)
            {
                live.Insert(index++, instruction);
            }

            // Keep the inserted probe inside the original try block: exceptions from DoesAssetExist/
            // LazyExistsEnabled are then handled exactly like exceptions from LoadLocalized (catch -> rethrow
            // only when the vanilla content file exists, otherwise "tilesheet not found").
            editor.Method.Body.ExceptionHandlers[0].TryStart = callHelper;

            if (editor.Method.Body.MaxStackSize < 4)
            {
                editor.Method.Body.MaxStackSize = 4;
            }
        });

        execution.AddDetail($"Added '{HelperTypeName}.{HelperMethodName}()' + 'GameContentManager.DoesAssetExist<{textureType.Name}>(contentKey)' fast path before 'IContentManager.LoadLocalized<{textureType.Name}>(contentKey, GameContentManager.Language, true)' in '{ModContentManagerTypeName}::{TryGetTilesheetAssetNameMethodName}'.");
        execution.AddDetail($"The original try/catch(Object) and the original LoadLocalized<{textureType.Name}> probe remain as fallback (localized tilesheets, legacy loaders, or STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0).");
        return execution.Applied($"Tilesheet existence probe in {ModContentManagerTypeName}::{TryGetTilesheetAssetNameMethodName} now returns early via GameContentManager.DoesAssetExist<{textureType.Name}> without loading the texture when the asset exists.");
    }

    private static bool TryGetStoredLocal(MethodBody body, Instruction instruction, out VariableDefinition? variable)
    {
        int index = instruction.OpCode.Code switch
        {
            Code.Stloc_0 => 0,
            Code.Stloc_1 => 1,
            Code.Stloc_2 => 2,
            Code.Stloc_3 => 3,
            _ => -1,
        };
        if (index >= 0)
        {
            variable = index < body.Variables.Count ? body.Variables[index] : null;
            return variable is not null;
        }

        if (instruction.OpCode.Code is Code.Stloc or Code.Stloc_S && instruction.Operand is VariableDefinition direct)
        {
            variable = direct;
            return true;
        }

        variable = null;
        return false;
    }

    private static bool TryGetLoadedLocal(MethodBody body, Instruction instruction, out VariableDefinition? variable)
    {
        int index = instruction.OpCode.Code switch
        {
            Code.Ldloc_0 => 0,
            Code.Ldloc_1 => 1,
            Code.Ldloc_2 => 2,
            Code.Ldloc_3 => 3,
            _ => -1,
        };
        if (index >= 0)
        {
            variable = index < body.Variables.Count ? body.Variables[index] : null;
            return variable is not null;
        }

        if (instruction.OpCode.Code is Code.Ldloc or Code.Ldloc_S && instruction.Operand is VariableDefinition direct)
        {
            variable = direct;
            return true;
        }

        variable = null;
        return false;
    }

    private static AssemblyNameReference FindOrAddAssemblyReference(ModuleDefinition module, string name, Version version)
    {
        AssemblyNameReference? existing = module.AssemblyReferences.FirstOrDefault(reference => reference.Name == name);
        if (existing is not null)
        {
            return existing;
        }

        var added = new AssemblyNameReference(name, version);
        module.AssemblyReferences.Add(added);
        return added;
    }
}
