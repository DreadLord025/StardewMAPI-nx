using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Replaces SMAPI's <c>ModContentManager.LoadRawImageData(FileInfo, bool)</c> body with a call to
/// <c>[StardewMAPI.Nx.ModContent]StardewMAPI.Nx.ModContent.ModContentImages::LoadRawImageData(FileInfo, out int, out int)</c>
/// and wraps the result in SMAPI's own <c>RawTextureData(int, int, Color[])</c> record, removing the SkiaSharp
/// (<c>SKBitmap.Decode</c> / <c>SKPMColor.PreMultiply</c>) calls from the reachable SMAPI code path.
/// </summary>
internal sealed class UseManagedModContentImagesPass : IModContentImagesPatchPass
{
    private const string ModContentManagerType = "StardewModdingAPI.Framework.ContentManagers.ModContentManager";
    private const string TargetMethodName = "LoadRawImageData";
    private const string RawTextureDataType = "StardewModdingAPI.Framework.Content.RawTextureData";
    private const string FileInfoType = "System.IO.FileInfo";
    private const string ColorType = "Microsoft.Xna.Framework.Color";
    private const string MonoGameAssemblyName = "MonoGame.Framework";
    private const string SkiaBitmapType = "SkiaSharp.SKBitmap";
    private const string SkiaPmColorType = "SkiaSharp.SKPMColor";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.UseManagedModContentImagesId,
        "Decode mod content PNG images with the managed helper instead of SkiaSharp",
        "Replaces ModContentManager.LoadRawImageData(FileInfo, bool) in StardewModdingAPI.dll with a call to [StardewMAPI.Nx.ModContent]StardewMAPI.Nx.ModContent.ModContentImages.LoadRawImageData(FileInfo, out int, out int) and constructs SMAPI's internal RawTextureData(int, int, Color[]) record, so loading PNG mod content (IModContentHelper.Load<Texture2D> or <IRawTextureData>) no longer calls SkiaSharp (libSkiaSharp is unavailable on the Switch build).",
        "StardewModdingAPI.Framework.ContentManagers.ModContentManager::LoadRawImageData(System.IO.FileInfo, System.Boolean)",
        GamePatchRisk.Medium,
        "Targets StardewModdingAPI.dll (the no-JIT SMAPI 4.5.2 build). Enabled only when --mod-content-images <StardewMAPI.Nx.ModContent.dll> points at the compiled managed decoder; without it the pass is not selected. The patched SMAPI must ship StardewMAPI.Nx.ModContent.dll next to StardewModdingAPI.dll (aot-inputs). The decoder produces the same premultiplied Color pixels as desktop SkiaSharp for PNG files; non-PNG formats Skia could sniff (JPEG/WebP/BMP/GIF) are rejected with SMAPI's invalid-PNG error.",
        GamePatchCatalog.StardewModdingApiAssemblyName);

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModContentImagesReference? reference = execution.ModContentImages;
        if (reference is null)
        {
            return execution.Skipped("No StardewMAPI.Nx.ModContent reference assembly was supplied (--mod-content-images <StardewMAPI.Nx.ModContent.dll>); the pass is disabled.");
        }

        ModuleDefinition module = execution.Module;
        TypeDefinition? manager = module.GetType(ModContentManagerType);
        if (manager is null)
        {
            return execution.Skipped($"Target type '{ModContentManagerType}' was not found in this assembly.");
        }

        MethodDefinition? method = FindTargetMethod(manager);
        if (method is null)
        {
            return execution.Skipped($"Target method '{ModContentManagerType}::{TargetMethodName}({FileInfoType}, System.Boolean)' was not found in this assembly.");
        }

        if (!method.HasBody)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(method)}' has no IL body.");
        }

        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code == Code.Call
                && instruction.Operand is MethodReference existingCall
                && existingCall.DeclaringType.FullName == reference.TypeName
                && existingCall.Name == reference.MethodName)
            {
                return execution.Skipped($"Already patched: {IlFormatting.MethodDisplayName(method)} already calls {reference.TypeName}.{reference.MethodName}().");
            }
        }

        // Validate the known SkiaSharp implementation shape before touching the body.
        bool hasSkiaDecode = false;
        bool hasSkiaPremultiply = false;
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (instruction.Operand is MethodReference call)
            {
                if (call.DeclaringType.FullName == SkiaBitmapType && call.Name == "Decode")
                {
                    hasSkiaDecode = true;
                }
                else if (call.DeclaringType.FullName == SkiaPmColorType && call.Name == "PreMultiply")
                {
                    hasSkiaPremultiply = true;
                }
            }
        }

        if (!hasSkiaDecode || !hasSkiaPremultiply)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(method)} does not contain the expected SkiaSharp {SkiaBitmapType}.Decode and {SkiaPmColorType}.PreMultiply calls; refusing to patch an unknown implementation.");
        }

        TypeDefinition? rawTextureData = module.GetType(RawTextureDataType);
        MethodDefinition? rawTextureDataCtor = rawTextureData is null
            ? null
            : CecilMatch.FindMethod(
                rawTextureData,
                ".ctor",
                ctor => !ctor.IsStatic
                    && ctor.Parameters.Count == 3
                    && ctor.Parameters[0].ParameterType.MetadataType == MetadataType.Int32
                    && ctor.Parameters[1].ParameterType.MetadataType == MetadataType.Int32
                    && ctor.Parameters[2].ParameterType is ArrayType array
                    && array.ElementType.FullName == ColorType);
        if (rawTextureDataCtor is null)
        {
            return execution.Unsupported($"Target record constructor '{RawTextureDataType}..ctor(int, int, {ColorType}[])' was not found in this assembly.");
        }

        TypeReference? fileInfoType = FindTypeReference(module, FileInfoType);
        TypeReference? colorType = FindTypeReference(module, ColorType);
        if (fileInfoType is null || colorType is null)
        {
            return execution.Unsupported($"Assembly '{module.Assembly.Name.Name}' does not reference {FileInfoType} and/or {ColorType}; refusing to patch.");
        }

        int namespaceSeparator = reference.TypeName.LastIndexOf('.');
        if (namespaceSeparator <= 0 || namespaceSeparator == reference.TypeName.Length - 1)
        {
            return execution.Unsupported($"ModContent helper type name '{reference.TypeName}' is not namespace-qualified.");
        }

        string helperNamespace = reference.TypeName[..namespaceSeparator];
        string helperName = reference.TypeName[(namespaceSeparator + 1)..];
        string editDescription = $"Replace the SkiaSharp decode in {ModContentManagerType}::{TargetMethodName} with a call to [{reference.AssemblyName}]{reference.TypeName}::{reference.MethodName}({FileInfoType}, out int, out int) and construct {RawTextureDataType}(int, int, {ColorType}[]).";

        execution.CommitEdit(method, editDescription, editor =>
        {
            AssemblyNameReference helperReference = FindOrAddAssemblyReference(module, reference);
            var helperTypeReference = new TypeReference(helperNamespace, helperName, module, helperReference);
            var intByReference = new ByReferenceType(module.TypeSystem.Int32);
            var colorArray = new ArrayType(colorType);
            var helperMethodReference = new MethodReference(reference.MethodName, colorArray, helperTypeReference)
            {
                HasThis = false,
                ExplicitThis = false,
            };
            helperMethodReference.Parameters.Add(new ParameterDefinition("file", ParameterAttributes.None, fileInfoType));
            helperMethodReference.Parameters.Add(new ParameterDefinition("width", ParameterAttributes.Out, intByReference));
            helperMethodReference.Parameters.Add(new ParameterDefinition("height", ParameterAttributes.Out, intByReference));

            // ReplaceBody clears locals/handlers; re-add the three locals the new body uses.
            editor.ReplaceBody(Instruction.Create(OpCodes.Ret));
            MethodBody body = editor.Method.Body;
            var widthVariable = new VariableDefinition(module.TypeSystem.Int32);
            var heightVariable = new VariableDefinition(module.TypeSystem.Int32);
            var dataVariable = new VariableDefinition(colorArray);
            body.Variables.Add(widthVariable);
            body.Variables.Add(heightVariable);
            body.Variables.Add(dataVariable);
            body.InitLocals = true;

            editor.Instructions.Clear();
            // Instance method: argument 0 is 'this', argument 1 is the FileInfo parameter.
            editor.Instructions.Add(Instruction.Create(OpCodes.Ldarg_1));
            editor.Instructions.Add(Instruction.Create(OpCodes.Ldloca, widthVariable));
            editor.Instructions.Add(Instruction.Create(OpCodes.Ldloca, heightVariable));
            editor.Instructions.Add(Instruction.Create(OpCodes.Call, helperMethodReference));
            editor.Instructions.Add(Instruction.Create(OpCodes.Stloc, dataVariable));
            editor.Instructions.Add(Instruction.Create(OpCodes.Ldloc, widthVariable));
            editor.Instructions.Add(Instruction.Create(OpCodes.Ldloc, heightVariable));
            editor.Instructions.Add(Instruction.Create(OpCodes.Ldloc, dataVariable));
            editor.Instructions.Add(Instruction.Create(OpCodes.Newobj, rawTextureDataCtor));
            editor.Instructions.Add(Instruction.Create(OpCodes.Ret));
        });

        execution.AddDetail(
            $"Replaced {IlFormatting.MethodDisplayName(method)} with a call to [{reference.AssemblyName}]{reference.TypeName}::{reference.MethodName}({FileInfoType}, out int, out int) plus 'newobj {RawTextureDataType}::.ctor(int, int, {ColorType}[])' "
            + $"and ensured the '{reference.AssemblyName}' {reference.AssemblyVersion} assembly reference (StardewMAPI.Nx.ModContent SHA-256 {reference.Sha256}).");
        return execution.Applied(
            $"{ModContentManagerType}.{TargetMethodName} now decodes PNG mod content through the managed {reference.TypeName}.{reference.MethodName} helper instead of SkiaSharp; assembly reference '{reference.AssemblyName}' {reference.AssemblyVersion} is present.");
    }

    private static MethodDefinition? FindTargetMethod(TypeDefinition manager)
    {
        return CecilMatch.FindMethod(
            manager,
            TargetMethodName,
            method => !method.IsStatic
                && method.Parameters.Count == 2
                && method.Parameters[0].ParameterType.FullName == FileInfoType
                && method.Parameters[1].ParameterType.MetadataType == MetadataType.Boolean);
    }

    private static TypeReference? FindTypeReference(ModuleDefinition module, string fullName)
    {
        foreach (TypeReference reference in module.GetTypeReferences())
        {
            if (reference.FullName == fullName)
            {
                return reference;
            }
        }

        // Fallback for minimal fixtures that do not otherwise reference the type: Cecil writes the TypeRef on demand.
        if (fullName == FileInfoType)
        {
            return new TypeReference("System.IO", "FileInfo", module, module.TypeSystem.CoreLibrary);
        }

        if (fullName == ColorType)
        {
            AssemblyNameReference? monoGame = null;
            foreach (AssemblyNameReference candidate in module.AssemblyReferences)
            {
                if (string.Equals(candidate.Name, MonoGameAssemblyName, StringComparison.Ordinal))
                {
                    monoGame = candidate;
                    break;
                }
            }

            return monoGame is null ? null : new TypeReference("Microsoft.Xna.Framework", "Color", module, monoGame);
        }

        return null;
    }

    private static AssemblyNameReference FindOrAddAssemblyReference(ModuleDefinition module, ModContentImagesReference reference)
    {
        foreach (AssemblyNameReference candidate in module.AssemblyReferences)
        {
            if (string.Equals(candidate.Name, reference.AssemblyName, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        var added = new AssemblyNameReference(reference.AssemblyName, reference.AssemblyVersion);
        module.AssemblyReferences.Add(added);
        return added;
    }
}
