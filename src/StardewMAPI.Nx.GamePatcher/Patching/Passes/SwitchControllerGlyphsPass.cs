using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 7: patches Utility.controllerMapSourceRect to shift the source rectangle Y by +576 px so the game
/// draws the Switch controller glyph band (rows 576-863) from the unchanged 841x1152 ControllerMaps sheet.
/// </summary>
internal sealed class SwitchControllerGlyphsPass : IGamePatchPass
{
    /// <summary>Vertical offset of the Switch band in the 841x1152 LooseSprites/ControllerMaps sheet.</summary>
    public const int SwitchGlyphRowOffset = 576;

    private const string UtilityType = "StardewValley.Utility";
    private const string TargetMethodName = "controllerMapSourceRect";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.SwitchControllerGlyphsId,
        "Draw Switch controller glyphs (controllerMapSourceRect +576 px)",
        "Rewrites StardewValley.Utility.controllerMapSourceRect(Rectangle) to return new Rectangle(x, y + 576, width, height) instead of the unchanged rectangle, selecting the Switch band (rows 576-863) of the 841x1152 LooseSprites/ControllerMaps sheet without modifying any XNB asset.",
        "StardewValley.Utility.controllerMapSourceRect(Microsoft.Xna.Framework.Rectangle)",
        GamePatchRisk.Low,
        "Callers must draw glyphs through Utility.controllerMapSourceRect; a direct texture read of Game1.controllerMaps would still use band 0. Localized ControllerMaps*.xnb sheets share the same four-band 841x1152 layout. The Switch band's glyph order is Y, B, A, X, -, +.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? utility = module.GetType(UtilityType);
        if (utility is null)
        {
            return execution.Skipped($"Target type '{UtilityType}' was not found in this assembly.");
        }

        List<MethodDefinition> candidates = utility.Methods
            .Where(method => method.Name == TargetMethodName)
            .ToList();
        if (candidates.Count == 0)
        {
            return execution.Skipped($"Target method '{UtilityType}.{TargetMethodName}(Rectangle)' was not found in this assembly.");
        }

        if (candidates.Count > 1)
        {
            return execution.Unsupported($"Multiple '{TargetMethodName}' overloads exist on '{UtilityType}'; refusing to guess which one to patch.");
        }

        MethodDefinition method = candidates[0];
        if (!method.HasBody
            || !method.IsStatic
            || method.Parameters.Count != 1
            || method.ReturnType.MetadataType != MetadataType.ValueType
            || method.Parameters[0].ParameterType.MetadataType != MetadataType.ValueType
            || method.ReturnType.FullName != method.Parameters[0].ParameterType.FullName)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(method)} has an unexpected signature; expected static Rectangle controllerMapSourceRect(Rectangle).");
        }

        // Check for the already-patched body before resolving the rectangle type: the patched output
        // assembly is often scanned/copied outside the game directory where MonoGame.Framework is absent.
        List<Instruction> expected = BuildShiftedBody(module, method.ReturnType);
        if (MatchesBody(method, expected))
        {
            return execution.Skipped($"Already patched: {UtilityType}.{TargetMethodName} already returns the rectangle shifted by +{SwitchGlyphRowOffset} px.");
        }

        if (!IsPassthrough(method))
        {
            return execution.Unsupported($"{UtilityType}.{TargetMethodName} has an unexpected body (expected 'ldarg.0; ret'); refusing to overwrite.");
        }

        TypeDefinition? rectangleDefinition = TryResolve(method.ReturnType);
        if (rectangleDefinition is null)
        {
            return execution.Unsupported($"Could not resolve rectangle type '{method.ReturnType.FullName}' to verify its X/Y/Width/Height fields and constructor; refusing to patch.");
        }

        if (!rectangleDefinition.IsValueType)
        {
            return execution.Unsupported($"Rectangle type '{method.ReturnType.FullName}' is not a value type; refusing to patch.");
        }

        foreach (string fieldName in new[] { "X", "Y", "Width", "Height" })
        {
            FieldDefinition? field = rectangleDefinition.Fields.FirstOrDefault(candidate => candidate.Name == fieldName && !candidate.IsStatic);
            if (field is null || field.FieldType.MetadataType != MetadataType.Int32)
            {
                return execution.Unsupported($"Rectangle type '{method.ReturnType.FullName}' does not expose the expected int32 field '{fieldName}'; refusing to patch.");
            }
        }

        bool hasIntConstructor = rectangleDefinition.Methods.Any(candidate =>
            candidate.Name == ".ctor"
            && !candidate.IsStatic
            && candidate.Parameters.Count == 4
            && candidate.Parameters.All(parameter => parameter.ParameterType.MetadataType == MetadataType.Int32));
        if (!hasIntConstructor)
        {
            return execution.Unsupported($"Rectangle type '{method.ReturnType.FullName}' has no (int, int, int, int) constructor; refusing to patch.");
        }

        TypeReference rectangleType = method.ReturnType;
        execution.CommitEdit(
            method,
            $"Return new Rectangle(x, y + {SwitchGlyphRowOffset}, width, height) instead of the input rectangle (Switch glyph band).",
            editor => editor.ReplaceBody(BuildShiftedBody(module, rectangleType)));
        execution.AddDetail($"Y is shifted by +{SwitchGlyphRowOffset} px to the Switch band (rows {SwitchGlyphRowOffset}-{SwitchGlyphRowOffset + 287} of the 841x1152 LooseSprites/ControllerMaps sheet); X, Width and Height are unchanged and no XNB asset is modified.");
        return execution.Applied($"{UtilityType}.{TargetMethodName} now shifts source rectangles down by +{SwitchGlyphRowOffset} px so the Switch controller glyph band is drawn.");
    }

    private static List<Instruction> BuildShiftedBody(ModuleDefinition module, TypeReference rectangleType)
    {
        TypeReference int32 = module.TypeSystem.Int32;
        FieldReference Field(string name) => new(name, int32, rectangleType);
        var constructor = new MethodReference(".ctor", module.TypeSystem.Void, rectangleType) { HasThis = true };
        for (int i = 0; i < 4; i++)
        {
            constructor.Parameters.Add(new ParameterDefinition(int32));
        }

        return
        [
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("X")),
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Y")),
            Instruction.Create(OpCodes.Ldc_I4, SwitchGlyphRowOffset),
            Instruction.Create(OpCodes.Add),
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Width")),
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Height")),
            Instruction.Create(OpCodes.Newobj, constructor),
            Instruction.Create(OpCodes.Ret),
        ];
    }

    private static bool IsPassthrough(MethodDefinition method)
    {
        MethodBody body = method.Body;
        return body.ExceptionHandlers.Count == 0
            && body.Instructions.Count == 2
            && body.Instructions[0].OpCode.Code == Code.Ldarg_0
            && body.Instructions[1].OpCode.Code == Code.Ret;
    }

    private static bool MatchesBody(MethodDefinition method, IReadOnlyList<Instruction> expected)
    {
        MethodBody body = method.Body;
        if (body.ExceptionHandlers.Count != 0 || body.Instructions.Count != expected.Count)
        {
            return false;
        }

        for (int i = 0; i < expected.Count; i++)
        {
            Instruction actual = body.Instructions[i];
            Instruction candidate = expected[i];
            if (actual.OpCode.Code != candidate.OpCode.Code)
            {
                return false;
            }

            if (!string.Equals(DescribeOperand(actual.Operand), DescribeOperand(candidate.Operand), StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string DescribeOperand(object? operand) => operand switch
    {
        null => string.Empty,
        FieldReference field => $"{field.DeclaringType.FullName}::{field.Name}",
        MethodReference method => IlFormatting.FormatMethod(method),
        TypeReference type => type.FullName,
        _ => Convert.ToString(operand, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private static TypeDefinition? TryResolve(TypeReference type)
    {
        try
        {
            return type.Resolve();
        }
        catch (AssemblyResolutionException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
