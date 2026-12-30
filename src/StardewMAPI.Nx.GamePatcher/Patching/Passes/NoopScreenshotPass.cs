using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 8: makes every Game1.takeMapScreenshot overload return null so the only SkiaSharp call sites in the
/// game (SKSurface/SKBitmap/SKImage encode) are unreachable.
/// </summary>
internal sealed class NoopScreenshotPass : IGamePatchPass
{
    private const string Game1Type = "StardewValley.Game1";
    private const string TargetMethodName = "takeMapScreenshot";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.NoopScreenshotId,
        "No-op Game1.takeMapScreenshot (remove SkiaSharp path)",
        "Replaces every instance Game1.takeMapScreenshot overload returning string with 'ldnull; ret'. Callers already handle a null result, and the SkiaSharp SKSurface/SKBitmap/SKImage PNG pipeline (libSkiaSharp) is no longer reachable from the game.",
        "StardewValley.Game1.takeMapScreenshot(...) overloads (1.6.15: public (Nullable<float>, string, Action) and private (GameLocation, float, string, Action))",
        GamePatchRisk.Low,
        "Map screenshots are unavailable (the options/menu screenshot actions do nothing). The SkiaSharp assembly reference remains in metadata for other code, but the game's only SkiaSharp-using method is disabled.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? game1 = module.GetType(Game1Type);
        if (game1 is null)
        {
            return execution.Skipped($"Target type '{Game1Type}' was not found in this assembly.");
        }

        List<MethodDefinition> candidates = game1.Methods
            .Where(method => method.Name == TargetMethodName)
            .ToList();
        if (candidates.Count == 0)
        {
            return execution.Unsupported($"Target type '{Game1Type}' exists but method '{Game1Type}.{TargetMethodName}' was not found; the game version shape changed and the SkiaSharp screenshot path cannot be disabled.");
        }

        List<MethodDefinition> screenshotOverloads = candidates
            .Where(method => method.HasBody && !method.IsStatic && method.ReturnType.MetadataType == MetadataType.String)
            .ToList();
        if (screenshotOverloads.Count == 0)
        {
            return execution.Unsupported($"{Game1Type}.{TargetMethodName} exists but none of its overloads is an instance method returning string; refusing to patch.");
        }

        List<MethodDefinition> pending = screenshotOverloads
            .Where(method => !IsNullReturnOnly(method))
            .ToList();
        if (pending.Count == 0)
        {
            return execution.Skipped($"Already patched: every {Game1Type}.{TargetMethodName} overload returns null.");
        }

        int patchedCount = 0;
        foreach (MethodDefinition method in pending)
        {
            string displayName = IlFormatting.MethodDisplayName(method);
            execution.CommitEdit(
                method,
                "Replace body with ldnull; ret (no SkiaSharp surface/bitmap/PNG encoding).",
                static editor => editor.ReplaceBody(
                    Instruction.Create(OpCodes.Ldnull),
                    Instruction.Create(OpCodes.Ret)));
            execution.AddDetail($"'{displayName}' now returns null.");
            patchedCount++;
        }

        return execution.Applied($"{patchedCount} {Game1Type}.{TargetMethodName} overload(s) now return null; SkiaSharp calls are no longer reachable.");
    }

    private static bool IsNullReturnOnly(MethodDefinition method)
    {
        MethodBody body = method.Body;
        return body.ExceptionHandlers.Count == 0
            && body.Instructions.Count == 2
            && body.Instructions[0].OpCode.Code == Code.Ldnull
            && body.Instructions[1].OpCode.Code == Code.Ret;
    }
}
