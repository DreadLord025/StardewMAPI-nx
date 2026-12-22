using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 7: selects the Switch controller glyph band (rows 576-863) in <c>Utility.controllerMapSourceRect</c>,
/// remaps the A/B glyph cells to logical Switch labels (Xbox slots A/B sit at band-0 x=541/569, while the Switch
/// band row is laid out by physical position Y,B,A,X,-,+), and redirects <c>TooManyFarmsMenu.draw</c>'s direct
/// <c>Game1.controllerMaps</c> draw of the Xbox A glyph to the Switch A glyph.
/// </summary>
internal sealed class SwitchControllerGlyphsPass : IGamePatchPass
{
    /// <summary>Vertical offset of the Switch band in the 841x1152 LooseSprites/ControllerMaps sheet.</summary>
    public const int SwitchGlyphRowOffset = 576;

    /// <summary>Band-local Y of the six-glyph row in the 841x1152 ControllerMaps sheet.</summary>
    public const int GlyphRowY = 260;

    /// <summary>Band-0 logical A/B glyph cell X positions (28 px cells: A at 541, B at 569).</summary>
    public const int CellA = 541;
    public const int CellB = 569;

    /// <summary>Band-0 logical A/B glyph interior X positions used by 26 px rects (A at 542, B at 570).</summary>
    public const int InteriorA = 542;
    public const int InteriorB = 570;

    private const string UtilityType = "StardewValley.Utility";
    private const string TargetMethodName = "controllerMapSourceRect";
    private const string TooManyFarmsMenuType = "StardewValley.Menus.TooManyFarmsMenu";
    private const string DrawMethodName = "draw";
    private const string RectangleType = "Microsoft.Xna.Framework.Rectangle";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.SwitchControllerGlyphsId,
        "Draw Switch controller glyphs (band +576, A/B slot remap, direct draw)",
        "Rewrites StardewValley.Utility.controllerMapSourceRect(Rectangle) to select the Switch band (y + 576) and swap the A/B glyph cells so logical Stardew buttons match the Switch band row (physical order Y, B, A, X, -, +) under the Switch-label SDL mapping (a:b0, b:b1, x:b3, y:b2). Also redirects StardewValley.Menus.TooManyFarmsMenu.draw's direct Game1.controllerMaps draw of (542, 260, 26, 26) (Xbox A) to (570, 836, 26, 26) (Switch A). No XNB asset is modified.",
        "StardewValley.Utility.controllerMapSourceRect(Microsoft.Xna.Framework.Rectangle); StardewValley.Menus.TooManyFarmsMenu.draw(Microsoft.Xna.Framework.Graphics.SpriteBatch)",
        GamePatchRisk.Low,
        "Callers must draw glyphs through Utility.controllerMapSourceRect; TooManyFarmsMenu.draw is the only direct Game1.controllerMaps reader in 1.6.15.24356 and is patched here when present. Localized ControllerMaps*.xnb sheets share the same four-band 841x1152 layout. An asset overlay that copies the Switch band into band 0 with the same A/B slot swap can cover direct readers without the IL pass (StardewMAPI.Nx.SwitchAssets glyphs command).");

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
        bool sourcePatched = MatchesBody(method, expected);
        if (!sourcePatched && !IsPassthrough(method) && !IsLegacyShiftedBody(method))
        {
            return execution.Unsupported($"{UtilityType}.{TargetMethodName} has an unexpected body (expected 'ldarg.0; ret'); refusing to overwrite.");
        }

        DirectGlyphAnalysis direct = AnalyzeDirectGlyphRead(module);
        if (direct.Error is not null)
        {
            return execution.Unsupported(direct.Error);
        }

        if (sourcePatched && direct.Kind != DirectGlyphKind.Unpatched)
        {
            return execution.Skipped($"Already patched: {UtilityType}.{TargetMethodName} already selects the Switch band with A/B glyph remap and no unpatched direct controllerMaps draw remains.");
        }

        TypeDefinition? rectangleDefinition = null;
        if (!sourcePatched)
        {
            rectangleDefinition = TryResolve(method.ReturnType);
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
        }

        if (!sourcePatched)
        {
            TypeReference rectangleType = method.ReturnType;
            execution.CommitEdit(
                method,
                $"Return new Rectangle(x', y + {SwitchGlyphRowOffset}, width, height) with the Switch band A/B glyph x-remap (x 569<->541, 570<->542 for glyph rects at y={GlyphRowY}, 26/28 px).",
                editor =>
                {
                    editor.ReplaceBody(BuildShiftedBody(module, rectangleType));
                    editor.Method.Body.Variables.Add(new VariableDefinition(module.TypeSystem.Int32));
                    editor.Method.Body.Variables.Add(new VariableDefinition(module.TypeSystem.Int32));
                    editor.Method.Body.InitLocals = true;
                });
            execution.AddDetail($"Y is shifted by +{SwitchGlyphRowOffset} px to the Switch band (rows {SwitchGlyphRowOffset}-{SwitchGlyphRowOffset + 287} of the 841x1152 LooseSprites/ControllerMaps sheet); glyph rects on row y={GlyphRowY} with 26/28 px width and height swap the band-0 A/B cells so logical Stardew A/B draw the physical Switch A/B glyphs from the Switch band.");
        }

        if (direct.Kind == DirectGlyphKind.Unpatched)
        {
            DirectGlyphMatch match = direct.Match!;
            MethodDefinition drawMethod = direct.Method!;
            execution.CommitEdit(
                drawMethod,
                "Redirect direct Game1.controllerMaps glyph rect (542, 260, 26, 26) to the Switch band A glyph (570, 836, 26, 26).",
                editor =>
                {
                    match.XConstant.Operand = InteriorB;
                    int yLoadIndex = editor.Instructions.IndexOf(match.YLoad);
                    editor.Instructions.Insert(yLoadIndex + 1, Instruction.Create(OpCodes.Ldc_I4, SwitchGlyphRowOffset));
                    editor.Instructions.Insert(yLoadIndex + 2, Instruction.Create(OpCodes.Add));
                });
            execution.AddDetail($"Direct Game1.controllerMaps read in {TooManyFarmsMenuType}.{DrawMethodName} (Xbox A glyph rect 542,260,26,26) now draws the Switch band A glyph at 570,{GlyphRowY + SwitchGlyphRowOffset},26,26.");
        }
        else if (direct.Kind == DirectGlyphKind.Absent)
        {
            execution.AddDetail($"{TooManyFarmsMenuType}.{DrawMethodName} is not present in this assembly; only controllerMapSourceRect was patched.");
        }

        return execution.Applied($"{UtilityType}.{TargetMethodName} now selects the Switch controller glyph band with A/B logical-slot remapping and {TooManyFarmsMenuType}.{DrawMethodName}'s direct controllerMaps glyph draw is redirected to the Switch band.");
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

        Instruction loadX = Instruction.Create(OpCodes.Ldloc_0);
        Instruction loadY = Instruction.Create(OpCodes.Ldloc_1);
        Instruction widthOk = Instruction.Create(OpCodes.Nop);
        Instruction heightOk = Instruction.Create(OpCodes.Nop);
        Instruction notCellA = Instruction.Create(OpCodes.Nop);
        Instruction notCellB = Instruction.Create(OpCodes.Nop);
        Instruction notInteriorA = Instruction.Create(OpCodes.Nop);
        Instruction notInteriorB = Instruction.Create(OpCodes.Nop);
        Instruction returnValue = Instruction.Create(OpCodes.Nop);

        return
        [
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("X")),
            Instruction.Create(OpCodes.Stloc_0),
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Y")),
            Instruction.Create(OpCodes.Ldc_I4, SwitchGlyphRowOffset),
            Instruction.Create(OpCodes.Add),
            Instruction.Create(OpCodes.Stloc_1),

            // Only the six-glyph row (band-local y=260, 26/28 px rects) is remapped; tutorial panels and help art keep their x.
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Y")),
            Instruction.Create(OpCodes.Ldc_I4, GlyphRowY),
            Instruction.Create(OpCodes.Bne_Un, returnValue),

            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Width")),
            Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)28),
            Instruction.Create(OpCodes.Beq, widthOk),
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Width")),
            Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)26),
            Instruction.Create(OpCodes.Bne_Un, returnValue),
            widthOk,

            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Height")),
            Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)28),
            Instruction.Create(OpCodes.Beq, heightOk),
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Height")),
            Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)26),
            Instruction.Create(OpCodes.Bne_Un, returnValue),
            heightOk,

            // Logical B cell (band-0 x=569) -> Switch band B cell (x=541).
            Instruction.Create(OpCodes.Ldloc_0),
            Instruction.Create(OpCodes.Ldc_I4, CellB),
            Instruction.Create(OpCodes.Bne_Un, notCellA),
            Instruction.Create(OpCodes.Ldc_I4, CellA),
            Instruction.Create(OpCodes.Stloc_0),
            Instruction.Create(OpCodes.Br, returnValue),
            notCellA,

            // Logical A cell (band-0 x=541) -> Switch band A cell (x=569).
            Instruction.Create(OpCodes.Ldloc_0),
            Instruction.Create(OpCodes.Ldc_I4, CellA),
            Instruction.Create(OpCodes.Bne_Un, notCellB),
            Instruction.Create(OpCodes.Ldc_I4, CellB),
            Instruction.Create(OpCodes.Stloc_0),
            Instruction.Create(OpCodes.Br, returnValue),
            notCellB,

            // Logical B glyph interior (x=570) -> Switch band B glyph interior (x=542).
            Instruction.Create(OpCodes.Ldloc_0),
            Instruction.Create(OpCodes.Ldc_I4, InteriorB),
            Instruction.Create(OpCodes.Bne_Un, notInteriorA),
            Instruction.Create(OpCodes.Ldc_I4, InteriorA),
            Instruction.Create(OpCodes.Stloc_0),
            Instruction.Create(OpCodes.Br, returnValue),
            notInteriorA,

            // Logical A glyph interior (x=542) -> Switch band A glyph interior (x=570).
            Instruction.Create(OpCodes.Ldloc_0),
            Instruction.Create(OpCodes.Ldc_I4, InteriorA),
            Instruction.Create(OpCodes.Bne_Un, notInteriorB),
            Instruction.Create(OpCodes.Ldc_I4, InteriorB),
            Instruction.Create(OpCodes.Stloc_0),
            notInteriorB,

            returnValue,
            loadX,
            loadY,
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Width")),
            Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, Field("Height")),
            Instruction.Create(OpCodes.Newobj, constructor),
            Instruction.Create(OpCodes.Ret),
        ];
    }

    private static DirectGlyphAnalysis AnalyzeDirectGlyphRead(ModuleDefinition module)
    {
        TypeDefinition? menu = module.GetType(TooManyFarmsMenuType);
        if (menu is null)
        {
            return DirectGlyphAnalysis.Absent;
        }

        List<MethodDefinition> methods = menu.Methods
            .Where(method => method.Name == DrawMethodName && !method.IsStatic)
            .ToList();
        if (methods.Count == 0)
        {
            return DirectGlyphAnalysis.Absent;
        }

        if (methods.Count > 1)
        {
            return DirectGlyphAnalysis.Fail($"Multiple '{TooManyFarmsMenuType}.{DrawMethodName}' overloads exist; refusing to guess which one reads Game1.controllerMaps.");
        }

        MethodDefinition draw = methods[0];
        if (!draw.HasBody)
        {
            return DirectGlyphAnalysis.Fail($"{TooManyFarmsMenuType}.{DrawMethodName} has no IL body.");
        }

        List<DirectGlyphMatch> unpatched = FindDirectGlyphReads(draw, patched: false);
        List<DirectGlyphMatch> patched = FindDirectGlyphReads(draw, patched: true);
        if (unpatched.Count == 1 && patched.Count == 0)
        {
            return DirectGlyphAnalysis.Unpatched(draw, unpatched[0]);
        }

        if (unpatched.Count == 0 && patched.Count == 1)
        {
            return DirectGlyphAnalysis.Patched;
        }

        return DirectGlyphAnalysis.Fail(
            $"{TooManyFarmsMenuType}.{DrawMethodName} has an unexpected controllerMaps glyph rectangle shape (found {unpatched.Count} unpatched and {patched.Count} patched Rectangle(542, 260, 26, 26) constructions); refusing to patch.");
    }

    private static List<DirectGlyphMatch> FindDirectGlyphReads(MethodDefinition method, bool patched)
    {
        var matches = new List<DirectGlyphMatch>();
        var instructions = method.Body.Instructions;
        for (int i = 0; i < instructions.Count; i++)
        {
            int expectedX = patched ? InteriorB : InteriorA;
            int extra = patched ? 2 : 0;
            if (i + 5 + extra >= instructions.Count)
            {
                continue;
            }

            if (instructions[i].OpCode.Code is not (Code.Ldloca_S or Code.Ldloca))
            {
                continue;
            }

            if (!TryGetInt32(instructions[i + 1], out int xValue) || xValue != expectedX)
            {
                continue;
            }

            if (!IsLoadLocal(instructions[i + 2]))
            {
                continue;
            }

            int next = i + 3;
            if (patched)
            {
                if (!TryGetInt32(instructions[i + 3], out int yOffset) || yOffset != SwitchGlyphRowOffset
                    || instructions[i + 4].OpCode.Code != Code.Add)
                {
                    continue;
                }

                next = i + 5;
            }

            if (!TryGetInt32(instructions[next], out int width) || width != 26
                || !TryGetInt32(instructions[next + 1], out int height) || height != 26)
            {
                continue;
            }

            if (instructions[next + 2].OpCode.Code is not (Code.Newobj or Code.Call)
                || instructions[next + 2].Operand is not MethodReference ctor
                || ctor.Name != ".ctor"
                || ctor.DeclaringType.FullName != RectangleType
                || ctor.Parameters.Count != 4
                || ctor.Parameters.Any(parameter => parameter.ParameterType.MetadataType != MetadataType.Int32))
            {
                continue;
            }

            matches.Add(new DirectGlyphMatch(instructions[i + 1], instructions[i + 2]));
        }

        return matches;
    }

    private static bool TryGetInt32(Instruction instruction, out int value)
    {
        if (instruction.OpCode.Code == Code.Ldc_I4 && instruction.Operand is int operand)
        {
            value = operand;
            return true;
        }

        if (instruction.OpCode.Code == Code.Ldc_I4_S && instruction.Operand is sbyte shortOperand)
        {
            value = shortOperand;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool IsLoadLocal(Instruction instruction) => instruction.OpCode.Code is
        Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3 or Code.Ldloc_S or Code.Ldloc;

    /// <summary>Recognizes the old 12-instruction y+576-only body so patched outputs can be upgraded in place.</summary>
    private static bool IsLegacyShiftedBody(MethodDefinition method)
    {
        MethodBody body = method.Body;
        if (body.ExceptionHandlers.Count != 0 || body.Instructions.Count != 12)
        {
            return false;
        }

        Code[] codes =
        [
            Code.Ldarg_0, Code.Ldfld, Code.Ldarg_0, Code.Ldfld, Code.Ldc_I4, Code.Add,
            Code.Ldarg_0, Code.Ldfld, Code.Ldarg_0, Code.Ldfld, Code.Newobj, Code.Ret,
        ];
        string[] fields = ["X", "Y", "Width", "Height"];
        int codeIndex = 0;
        int fieldIndex = 0;
        foreach (Instruction instruction in body.Instructions)
        {
            if (instruction.OpCode.Code != codes[codeIndex])
            {
                return false;
            }

            if (instruction.OpCode.Code == Code.Ldfld)
            {
                if (instruction.Operand is not FieldReference field || field.Name != fields[fieldIndex])
                {
                    return false;
                }

                fieldIndex++;
            }
            else if (instruction.OpCode.Code == Code.Ldc_I4)
            {
                if (!TryGetInt32(instruction, out int offset) || offset != SwitchGlyphRowOffset)
                {
                    return false;
                }
            }
            else if (instruction.OpCode.Code == Code.Newobj)
            {
                if (instruction.Operand is not MethodReference ctor
                    || ctor.Name != ".ctor"
                    || ctor.DeclaringType.FullName != method.ReturnType.FullName
                    || ctor.Parameters.Count != 4)
                {
                    return false;
                }
            }

            codeIndex++;
        }

        return fieldIndex == fields.Length;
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

        var actualIndices = new Dictionary<Instruction, int>(body.Instructions.Count);
        for (int i = 0; i < body.Instructions.Count; i++)
        {
            actualIndices[body.Instructions[i]] = i;
        }

        var expectedIndices = new Dictionary<Instruction, int>(expected.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            expectedIndices[expected[i]] = i;
        }

        for (int i = 0; i < expected.Count; i++)
        {
            Instruction actual = body.Instructions[i];
            Instruction candidate = expected[i];
            if (actual.OpCode.Code != candidate.OpCode.Code)
            {
                return false;
            }

            if (candidate.Operand is Instruction expectedTarget)
            {
                if (actual.Operand is not Instruction actualTarget
                    || !actualIndices.TryGetValue(actualTarget, out int actualIndex)
                    || !expectedIndices.TryGetValue(expectedTarget, out int expectedIndex)
                    || actualIndex != expectedIndex)
                {
                    return false;
                }

                continue;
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

    private sealed record DirectGlyphMatch(Instruction XConstant, Instruction YLoad);

    private enum DirectGlyphKind
    {
        Absent,
        Unpatched,
        Patched,
    }

    private sealed record DirectGlyphAnalysis(DirectGlyphKind Kind, MethodDefinition? Method, DirectGlyphMatch? Match, string? Error)
    {
        public static DirectGlyphAnalysis Absent { get; } = new(DirectGlyphKind.Absent, null, null, null);

        public static DirectGlyphAnalysis Patched { get; } = new(DirectGlyphKind.Patched, null, null, null);

        public static DirectGlyphAnalysis Unpatched(MethodDefinition method, DirectGlyphMatch match) =>
            new(DirectGlyphKind.Unpatched, method, match, null);

        public static DirectGlyphAnalysis Fail(string error) => new(DirectGlyphKind.Absent, null, null, error);
    }
}
