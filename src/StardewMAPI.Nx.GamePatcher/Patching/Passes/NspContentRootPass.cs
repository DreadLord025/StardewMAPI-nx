using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 13: makes the game load Content from the NSP Program NCA RomFS while keeping the SD-card Content
/// layout working for NRO/SD-package builds.
/// </summary>
/// <remarks>
/// <para>
/// <c>StardewValley.GameRunner..ctor</c> sets <c>Content.RootDirectory = "Content"</c> once; every other content
/// manager copies <c>Content.RootDirectory</c>. The pass replaces that <c>ldstr "Content"</c> with an
/// environment-gated root: when the launcher sets <c>STARDEWMAPI_NX_CONTENT_ROOT</c> (it does so only when the
/// Program NCA RomFS contains <c>Content/ContentHashes.json</c>) <c>RootDirectory</c> becomes the configured NSP
/// content root (default <c>romfs:/Content</c>, resolved by MonoGame's native <c>fopen</c> through libnx's
/// <c>romfs:</c> devoptab); otherwise it stays <c>"Content"</c> (relative to the launcher's cwd
/// <c>sdmc:/switch/StardewMAPI-nx</c>, i.e. the SD layout), so the same patched assembly runs from an NRO on SD too.
/// </para>
/// <para>
/// <c>StardewValley.LocalizedContentManager.GetContentRoot()</c> only feeds
/// <c>File.Exists(Path.Combine(GetContentRoot(), "ContentHashes.json"))</c>, which goes through .NET
/// <c>System.IO</c> and cannot reach <c>romfs:</c> while the cwd is on the SD card. The pass replaces its body with
/// the constant SD root <c>"/switch/StardewMAPI-nx/Content"</c>; the launcher mirrors
/// <c>romfs:/Content/ContentHashes.json</c> to
/// <c>sdmc:/switch/StardewMAPI-nx/Content/ContentHashes.json</c> for NSP builds and the SD layout already has the
/// file there.
/// </para>
/// </remarks>
internal sealed class NspContentRootPass : IContentRootPatchPass
{
    private const string GameRunnerType = "StardewValley.GameRunner";
    private const string LocalizedContentManagerType = "StardewValley.LocalizedContentManager";
    private const string ContentManagerType = "Microsoft.Xna.Framework.Content.ContentManager";
    private const string RootDirectoryPropertyName = "RootDirectory";
    private const string ContentRootFieldName = "_CachedContentRoot";
    private const string SdFallbackRoot = "Content";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.NspContentRootId,
        "Load Content from the NSP RomFS (environment-gated content root)",
        "Rewrites the Content.RootDirectory assignment in StardewValley.GameRunner..ctor so it uses the configured NSP content root (default 'romfs:/Content') when the launcher sets STARDEWMAPI_NX_CONTENT_ROOT and keeps 'Content' otherwise, and replaces StardewValley.LocalizedContentManager.GetContentRoot() with the constant '/switch/StardewMAPI-nx/Content' so ContentHashes.json is read from the SD mirror.",
        "StardewValley.GameRunner..ctor() (ContentManager.RootDirectory setter) and StardewValley.LocalizedContentManager.GetContentRoot()",
        GamePatchRisk.Low,
        "Only selected when --content-root <root> is supplied (stage_patch.sh --content-root; default root 'romfs:/Content'). NSP builds need Content embedded at romfs:/Content and the launcher's ContentHashes.json mirror on SD; the same patched assembly still runs from an NRO on SD because the launcher sets STARDEWMAPI_NX_CONTENT_ROOT only when romfs:/Content/ContentHashes.json exists.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        string root = (execution.ContentRoot ?? GamePatchCatalog.DefaultNspContentRoot).Trim();
        if (root.Length == 0)
        {
            return execution.Unsupported("The NSP content root is empty; pass a non-empty root (for example 'romfs:/Content').");
        }

        ModuleDefinition module = execution.Module;
        TypeDefinition? gameRunner = module.GetType(GameRunnerType);
        TypeDefinition? localizedContentManager = module.GetType(LocalizedContentManagerType);
        if (gameRunner is null || localizedContentManager is null)
        {
            string missingType = gameRunner is null ? GameRunnerType : LocalizedContentManagerType;
            return execution.Skipped($"Target type '{missingType}' was not found in this assembly.");
        }

        MethodDefinition? constructor = CecilMatch.FindMethod(gameRunner, ".ctor", static method => !method.IsStatic && method.Parameters.Count == 0);
        if (constructor is null)
        {
            return execution.Skipped($"Target method '{GameRunnerType}..ctor()' was not found in this assembly.");
        }

        MethodDefinition? getContentRoot = localizedContentManager.Methods.FirstOrDefault(method =>
            method.Name == "GetContentRoot"
            && !method.IsStatic
            && method.Parameters.Count == 0
            && method.ReturnType.MetadataType == MetadataType.String);
        if (getContentRoot is null)
        {
            return execution.Skipped($"Target method '{LocalizedContentManagerType}.GetContentRoot()' was not found in this assembly.");
        }

        if (!constructor.HasBody)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(constructor)}' has no IL body.");
        }

        if (!getContentRoot.HasBody)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(getContentRoot)}' has no IL body.");
        }

        // Validate both targets completely before committing any edit (a partial patch must never be written).
        Mono.Collections.Generic.Collection<Instruction> instructions = constructor.Body.Instructions;
        var setterCalls = new List<Instruction>();
        foreach (Instruction instruction in instructions)
        {
            if (instruction.OpCode.Code is Code.Call or Code.Callvirt
                && instruction.Operand is MethodReference called
                && called.DeclaringType.FullName == ContentManagerType
                && called.Name == "set_" + RootDirectoryPropertyName
                && called.Parameters.Count == 1)
            {
                setterCalls.Add(instruction);
            }
        }

        if (setterCalls.Count != 1)
        {
            return execution.Unsupported(
                $"{IlFormatting.MethodDisplayName(constructor)} has {setterCalls.Count} {ContentManagerType}.{RootDirectoryPropertyName} setter call(s); expected exactly one; refusing to patch.");
        }

        Instruction setterCall = setterCalls[0];
        int setterIndex = instructions.IndexOf(setterCall);
        CtorBodyPlan constructorPlan = AnalyzeConstructor(constructor, setterIndex, root);
        if (constructorPlan.Kind == PlanKind.Unsupported)
        {
            return execution.Unsupported(constructorPlan.Reason);
        }

        bool getContentRootPatched = IsConstantReturn(getContentRoot, GamePatchCatalog.SdContentRoot);
        if (!getContentRootPatched && !HasOriginalGetContentRootShape(getContentRoot))
        {
            return execution.Unsupported(
                $"{IlFormatting.MethodDisplayName(getContentRoot)} has an unexpected body (expected the cached TitleContainer.Location + ContentManager.RootDirectory lookup); refusing to overwrite.");
        }

        if (constructorPlan.Kind == PlanKind.AlreadyPatched && getContentRootPatched)
        {
            return execution.Skipped(
                $"Already patched: GameRunner..ctor already selects content root '{root}' via {GamePatchCatalog.NspContentRootEnvVar} and GetContentRoot() already returns '{GamePatchCatalog.SdContentRoot}'.");
        }

        if (constructorPlan.Kind == PlanKind.Edit)
        {
            Instruction originalRootLoad = constructorPlan.Instruction!;
            execution.CommitEdit(
                constructor,
                $"Replace ldstr \"{SdFallbackRoot}\" with an environment-gated root: {GamePatchCatalog.NspContentRootEnvVar} set -> \"{root}\" (NSP RomFS), else \"{SdFallbackRoot}\" (SD layout, cwd sdmc:/switch/StardewMAPI-nx).",
                editor => ReplaceRootLoad(editor, originalRootLoad, setterCall, root));
            execution.AddDetail(
                $"{GameRunnerType}..ctor sets Content.RootDirectory to '{root}' when {GamePatchCatalog.NspContentRootEnvVar} is non-empty (NSP with romfs:/Content/ContentHashes.json) and to \"{SdFallbackRoot}\" when it is unset (NRO/SD layout).");
        }
        else
        {
            execution.AddDetail($"GameRunner..ctor already selects content root '{root}' via {GamePatchCatalog.NspContentRootEnvVar}.");
        }

        if (!getContentRootPatched)
        {
            execution.CommitEdit(
                getContentRoot,
                $"Return constant SD content root \"{GamePatchCatalog.SdContentRoot}\" (ContentHashes.json is read through System.IO from the launcher's SD mirror).",
                static editor => editor.ReplaceBody(
                    Instruction.Create(OpCodes.Ldstr, GamePatchCatalog.SdContentRoot),
                    Instruction.Create(OpCodes.Ret)));
            execution.AddDetail(
                $"{LocalizedContentManagerType}.GetContentRoot() returns \"{GamePatchCatalog.SdContentRoot}\"; the launcher mirrors romfs:/Content/ContentHashes.json to sdmc:/switch/StardewMAPI-nx/Content/ContentHashes.json on NSP builds and the SD layout already stores it there.");
        }

        if (constructorPlan.Kind == PlanKind.Edit && !getContentRootPatched)
        {
            return execution.Applied(
                $"Content.RootDirectory is '{root}' when {GamePatchCatalog.NspContentRootEnvVar} is set and \"{SdFallbackRoot}\" otherwise; GetContentRoot() returns \"{GamePatchCatalog.SdContentRoot}\". NSP builds load Content from the RomFS, NRO/SD builds keep using SD Content.");
        }

        if (constructorPlan.Kind == PlanKind.Edit)
        {
            return execution.Applied(
                $"Content.RootDirectory is '{root}' when {GamePatchCatalog.NspContentRootEnvVar} is set and \"{SdFallbackRoot}\" otherwise; GetContentRoot() was already patched.");
        }

        return execution.Applied(
            $"GetContentRoot() now returns \"{GamePatchCatalog.SdContentRoot}\"; the GameRunner..ctor content root was already patched.");
    }

    private enum PlanKind
    {
        Edit,
        AlreadyPatched,
        Unsupported,
    }

    private sealed record CtorBodyPlan(PlanKind Kind, string Reason, Instruction? Instruction = null);

    private static CtorBodyPlan AnalyzeConstructor(MethodDefinition constructor, int setterIndex, string root)
    {
        Mono.Collections.Generic.Collection<Instruction> instructions = constructor.Body.Instructions;
        if (setterIndex < 1 || instructions[setterIndex - 1].OpCode.Code != Code.Ldstr)
        {
            return new CtorBodyPlan(PlanKind.Unsupported, $"{IlFormatting.MethodDisplayName(constructor)} does not load a string constant right before the ContentManager.{RootDirectoryPropertyName} setter; refusing to patch.");
        }

        Instruction previous = instructions[setterIndex - 1];
        string? previousString = previous.Operand as string;

        // Patched shape (7 instructions before the setter):
        //   ldstr "STARDEWMAPI_NX_CONTENT_ROOT"; call string Environment::GetEnvironmentVariable(string);
        //   call bool String::IsNullOrEmpty(string); brtrue <ldstr "Content">; ldstr "<root>"; br <setter>;
        //   ldstr "Content";  set_RootDirectory
        if (previousString == SdFallbackRoot
            && setterIndex >= 7
            && IsEnvironmentGateAt(instructions, setterIndex, out string? embeddedRoot))
        {
            if (!string.Equals(embeddedRoot, root, StringComparison.Ordinal))
            {
                return new CtorBodyPlan(
                    PlanKind.Unsupported,
                    $"{IlFormatting.MethodDisplayName(constructor)} is already patched with content root '{embeddedRoot}'; rebuild from an unpatched input to change it to '{root}'.");
            }

            return new CtorBodyPlan(PlanKind.AlreadyPatched, string.Empty);
        }

        if (!string.Equals(previousString, SdFallbackRoot, StringComparison.Ordinal))
        {
            return new CtorBodyPlan(PlanKind.Unsupported, $"{IlFormatting.MethodDisplayName(constructor)} assigns ContentManager.{RootDirectoryPropertyName} the unexpected string '{previousString ?? "(non-string)"}'; expected \"{SdFallbackRoot}\"; refusing to patch.");
        }

        Instruction beforeLdstr = instructions[setterIndex - 2];
        if (beforeLdstr.OpCode.Code is not (Code.Call or Code.Callvirt)
            || beforeLdstr.Operand is not MethodReference contentGetter
            || contentGetter.Name != "get_Content"
            || contentGetter.ReturnType.FullName != ContentManagerType)
        {
            return new CtorBodyPlan(PlanKind.Unsupported, $"{IlFormatting.MethodDisplayName(constructor)} does not load Content right before the RootDirectory assignment (expected 'call get_Content(); ldstr \"Content\"'); refusing to patch.");
        }

        if (IsBranchOrHandlerTarget(constructor, previous))
        {
            return new CtorBodyPlan(PlanKind.Unsupported, $"{IlFormatting.MethodDisplayName(constructor)} branches to the content-root ldstr instruction; refusing to replace it in place.");
        }

        return new CtorBodyPlan(PlanKind.Edit, string.Empty, previous);
    }

    private static bool IsEnvironmentGateAt(Mono.Collections.Generic.Collection<Instruction> instructions, int setterIndex, out string? embeddedRoot)
    {
        embeddedRoot = null;
        // Layout: [s-7] ldstr env, [s-6] call GetEnvironmentVariable, [s-5] call IsNullOrEmpty,
        //         [s-4] brtrue -> [s-1], [s-3] ldstr <root>, [s-2] br -> setter, [s-1] ldstr "Content".
        Instruction ldstrEnv = instructions[setterIndex - 7];
        Instruction callGetEnv = instructions[setterIndex - 6];
        Instruction callIsNullOrEmpty = instructions[setterIndex - 5];
        Instruction branchToSd = instructions[setterIndex - 4];
        Instruction ldstrRoot = instructions[setterIndex - 3];
        Instruction branchToSetter = instructions[setterIndex - 2];
        Instruction ldstrSd = instructions[setterIndex - 1];
        Instruction setterCall = instructions[setterIndex];

        if (ldstrEnv.OpCode.Code != Code.Ldstr || !string.Equals(ldstrEnv.Operand as string, GamePatchCatalog.NspContentRootEnvVar, StringComparison.Ordinal))
            return false;
        if (callGetEnv.OpCode.Code != Code.Call || callGetEnv.Operand is not MethodReference getEnv || getEnv.Name != "GetEnvironmentVariable")
            return false;
        if (callIsNullOrEmpty.OpCode.Code != Code.Call || callIsNullOrEmpty.Operand is not MethodReference isNullOrEmpty || isNullOrEmpty.Name != "IsNullOrEmpty")
            return false;
        if (branchToSd.OpCode.Code is not (Code.Brtrue or Code.Brtrue_S) || !ReferenceEquals(branchToSd.Operand, ldstrSd))
            return false;
        if (ldstrRoot.OpCode.Code != Code.Ldstr || ldstrRoot.Operand is not string root ||
            branchToSetter.OpCode.Code is not (Code.Br or Code.Br_S) || !ReferenceEquals(branchToSetter.Operand, setterCall))
            return false;
        if (ldstrSd.OpCode.Code != Code.Ldstr || !string.Equals(ldstrSd.Operand as string, SdFallbackRoot, StringComparison.Ordinal))
            return false;

        embeddedRoot = root;
        return true;
    }

    private static bool IsBranchOrHandlerTarget(MethodDefinition method, Instruction target)
    {
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (ReferenceEquals(instruction.Operand, target))
            {
                return true;
            }

            if (instruction.Operand is Instruction[] targets && targets.Any(candidate => ReferenceEquals(candidate, target)))
            {
                return true;
            }
        }

        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, target)
                || ReferenceEquals(handler.TryEnd, target)
                || ReferenceEquals(handler.HandlerStart, target)
                || ReferenceEquals(handler.HandlerEnd, target)
                || ReferenceEquals(handler.FilterStart, target))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasOriginalGetContentRootShape(MethodDefinition method)
    {
        if (method.Body.ExceptionHandlers.Count != 0)
        {
            return false;
        }

        bool loadsCachedField = false;
        bool readsRootDirectory = false;
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code == Code.Ldfld
                && instruction.Operand is FieldReference field
                && field.Name == ContentRootFieldName
                && field.DeclaringType.FullName == LocalizedContentManagerType)
            {
                loadsCachedField = true;
            }
            else if (instruction.OpCode.Code is Code.Call or Code.Callvirt
                && instruction.Operand is MethodReference called
                && called.DeclaringType.FullName == ContentManagerType
                && called.Name == "get_" + RootDirectoryPropertyName)
            {
                readsRootDirectory = true;
            }
        }

        return loadsCachedField && readsRootDirectory;
    }

    private static bool IsConstantReturn(MethodDefinition method, string value) =>
        method.Body.ExceptionHandlers.Count == 0
        && method.Body.Instructions.Count == 2
        && method.Body.Instructions[0].OpCode.Code == Code.Ldstr
        && string.Equals(method.Body.Instructions[0].Operand as string, value, StringComparison.Ordinal)
        && method.Body.Instructions[1].OpCode.Code == Code.Ret;

    private static void ReplaceRootLoad(MethodEditor editor, Instruction originalRootLoad, Instruction setterCall, string root)
    {
        IList<Instruction> instructions = editor.Instructions;
        int index = -1;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (ReferenceEquals(instructions[i], originalRootLoad))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            throw new InvalidOperationException("The content-root ldstr instruction is no longer present in the method body.");
        }

        ModuleDefinition module = editor.Method.Module;
        MethodReference getEnvironmentVariable = CreateEnvironmentGetEnvironmentVariable(module);
        MethodReference isNullOrEmpty = CreateStringIsNullOrEmpty(module);

        Instruction ldstrEnv = Instruction.Create(OpCodes.Ldstr, GamePatchCatalog.NspContentRootEnvVar);
        Instruction callGetEnv = Instruction.Create(OpCodes.Call, getEnvironmentVariable);
        Instruction callIsNullOrEmpty = Instruction.Create(OpCodes.Call, isNullOrEmpty);
        Instruction ldstrSd = Instruction.Create(OpCodes.Ldstr, SdFallbackRoot);
        Instruction ldstrRoot = Instruction.Create(OpCodes.Ldstr, root);
        Instruction branchToSd = Instruction.Create(OpCodes.Brtrue, ldstrSd);
        Instruction branchToSetter = Instruction.Create(OpCodes.Br, setterCall);

        instructions.Insert(index, ldstrEnv);
        instructions.Insert(index + 1, callGetEnv);
        instructions.Insert(index + 2, callIsNullOrEmpty);
        instructions.Insert(index + 3, branchToSd);
        instructions.Insert(index + 4, ldstrRoot);
        instructions.Insert(index + 5, branchToSetter);
        instructions.Insert(index + 6, ldstrSd);
        instructions.RemoveAt(index + 7);
    }

    private static MethodReference CreateEnvironmentGetEnvironmentVariable(ModuleDefinition module)
    {
        TypeReference environmentType = module.GetTypeReferences().FirstOrDefault(reference => reference.FullName == "System.Environment")
            ?? CreateSystemEnvironmentType(module);
        var method = new MethodReference("GetEnvironmentVariable", module.TypeSystem.String, environmentType)
        {
            HasThis = false,
            ExplicitThis = false,
        };
        method.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        return method;
    }

    private static TypeReference CreateSystemEnvironmentType(ModuleDefinition module)
    {
        AssemblyNameReference? scope = module.AssemblyReferences.FirstOrDefault(reference => reference.Name == "System.Runtime")
            ?? module.AssemblyReferences.FirstOrDefault(reference => reference.Name is "System.Private.CoreLib" or "netstandard" or "mscorlib");
        return scope is null
            ? new TypeReference("System", "Environment", module, module.TypeSystem.CoreLibrary)
            : new TypeReference("System", "Environment", module, scope);
    }

    private static MethodReference CreateStringIsNullOrEmpty(ModuleDefinition module)
    {
        var method = new MethodReference("IsNullOrEmpty", module.TypeSystem.Boolean, module.TypeSystem.String)
        {
            HasThis = false,
            ExplicitThis = false,
        };
        method.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        return method;
    }
}
