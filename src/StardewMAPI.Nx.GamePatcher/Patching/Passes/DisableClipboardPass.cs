using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 6: makes DesktopClipboard.GetText/SetText no-ops so clipboard use never calls SdlClipboard
/// (SDL2.dll) or TextCopy (user32.dll).
/// </summary>
internal sealed class DisableClipboardPass : IGamePatchPass
{
    private const string DesktopClipboardType = "StardewValley.DesktopClipboard";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.DisableClipboardId,
        "Disable desktop clipboard native paths",
        "Replaces StardewValley.DesktopClipboard.GetText(ref string) and SetText(string) with stubs: GetText writes null to output and returns false, SetText returns false. Neither method calls SdlClipboard (SDL2.dll) or TextCopy's ClipboardService (user32.dll).",
        "StardewValley.DesktopClipboard.GetText(ref string); StardewValley.DesktopClipboard.SetText(string)",
        GamePatchRisk.Low,
        "Copy/paste in chat, invite codes and text boxes is unavailable (the game treats it as a clipboard failure). TextCopy/SDL2 references remain in metadata but are no longer reached from DesktopClipboard.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? clipboard = module.GetType(DesktopClipboardType);
        if (clipboard is null)
        {
            return execution.Skipped($"Target type '{DesktopClipboardType}' was not found in this assembly.");
        }

        MethodDefinition? getText = CecilMatch.FindMethod(clipboard, "GetText", static method => method.IsStatic && method.Parameters.Count == 1);
        MethodDefinition? setText = CecilMatch.FindMethod(clipboard, "SetText", static method => method.IsStatic && method.Parameters.Count == 1);
        if (getText is null || setText is null)
        {
            var missing = new List<string>();
            if (getText is null)
            {
                missing.Add("DesktopClipboard.GetText(ref string)");
            }

            if (setText is null)
            {
                missing.Add("DesktopClipboard.SetText(string)");
            }

            return execution.Skipped($"Target method(s) not found in this assembly: {string.Join(", ", missing)}.");
        }

        if (!getText.HasBody || !setText.HasBody)
        {
            return execution.Unsupported("DesktopClipboard.GetText/SetText have no IL body.");
        }

        bool getTextSignatureValid = getText.ReturnType.MetadataType == MetadataType.Boolean
            && getText.Parameters[0].ParameterType is ByReferenceType byReference
            && byReference.ElementType.MetadataType == MetadataType.String;
        bool setTextSignatureValid = setText.ReturnType.MetadataType == MetadataType.Boolean
            && setText.Parameters[0].ParameterType.MetadataType == MetadataType.String;
        if (!getTextSignatureValid || !setTextSignatureValid)
        {
            return execution.Unsupported("DesktopClipboard.GetText/SetText have unexpected signatures; expected static bool GetText(ref string) and static bool SetText(string).");
        }

        bool getTextPatched = IsPatchedGetText(getText);
        bool setTextPatched = IsPatchedSetText(setText);
        if (getTextPatched && setTextPatched)
        {
            return execution.Skipped("Already patched: DesktopClipboard.GetText/SetText are clipboard no-ops.");
        }

        if (!getTextPatched)
        {
            execution.CommitEdit(
                getText,
                "Replace DesktopClipboard.GetText(ref string) with output = null; return false (no SdlClipboard/TextCopy calls).",
                static editor => editor.ReplaceBody(
                    Instruction.Create(OpCodes.Ldarg_0),
                    Instruction.Create(OpCodes.Ldnull),
                    Instruction.Create(OpCodes.Stind_Ref),
                    Instruction.Create(OpCodes.Ldc_I4_0),
                    Instruction.Create(OpCodes.Ret)));
            execution.AddDetail("DesktopClipboard.GetText writes null to the output parameter and returns false.");
        }

        if (!setTextPatched)
        {
            execution.CommitEdit(
                setText,
                "Replace DesktopClipboard.SetText(string) with return false (no SdlClipboard/TextCopy calls).",
                static editor => editor.ReplaceBody(
                    Instruction.Create(OpCodes.Ldc_I4_0),
                    Instruction.Create(OpCodes.Ret)));
            execution.AddDetail("DesktopClipboard.SetText returns false without writing to a clipboard.");
        }

        return execution.Applied("DesktopClipboard.GetText/SetText are clipboard no-ops; SdlClipboard (SDL2.dll) and TextCopy (user32.dll) are no longer called.");
    }

    private static bool IsPatchedGetText(MethodDefinition method)
    {
        MethodBody body = method.Body;
        return body.ExceptionHandlers.Count == 0
            && body.Instructions.Count == 5
            && body.Instructions[0].OpCode.Code == Code.Ldarg_0
            && body.Instructions[1].OpCode.Code == Code.Ldnull
            && body.Instructions[2].OpCode.Code == Code.Stind_Ref
            && body.Instructions[3].OpCode.Code == Code.Ldc_I4_0
            && body.Instructions[4].OpCode.Code == Code.Ret;
    }

    private static bool IsPatchedSetText(MethodDefinition method)
    {
        MethodBody body = method.Body;
        return body.ExceptionHandlers.Count == 0
            && body.Instructions.Count == 2
            && body.Instructions[0].OpCode.Code == Code.Ldc_I4_0
            && body.Instructions[1].OpCode.Code == Code.Ret;
    }
}
