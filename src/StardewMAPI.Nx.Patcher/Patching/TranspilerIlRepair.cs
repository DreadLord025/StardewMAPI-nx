using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.CecilIl;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Repairs mixed int/float stack types in transpiler output by inserting the missing
/// <c>conv.r4</c>/<c>conv.r8</c>/<c>conv.i4</c> conversions (using temporary locals when the value to
/// convert is not on top of the evaluation stack). Real Harmony transpilers such as SpaceCore's
/// NPC.draw patch emit <c>int32 * float32</c> and pass resulting float32 rectangle arguments to
/// <c>Rectangle(int,int,int,int)</c>, which desktop Mono tolerates but the Mono AOT verifier rejects
/// (Invalid IL code ... mul). Only issues explicitly classified as numeric mismatches are repaired;
/// anything else is left for the importer to reject and roll back.
/// </summary>
internal static class TranspilerIlRepair
{
    public static int RepairNumericConversions(MethodDefinition method, IReadOnlyList<IlTypeIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(issues);
        if (!method.HasBody || issues.Count == 0)
        {
            return 0;
        }

        MethodBody body = method.Body;
        var byInstruction = new Dictionary<Instruction, List<IlTypeIssue>>();
        var order = new List<Instruction>();
        foreach (IlTypeIssue issue in issues)
        {
            if (!issue.CanRepairNumeric && !issue.CanRepairCallArgument)
            {
                continue;
            }

            if (!byInstruction.TryGetValue(issue.Instruction, out List<IlTypeIssue>? list))
            {
                list = [];
                byInstruction[issue.Instruction] = list;
                order.Add(issue.Instruction);
            }

            list.Add(issue);
        }

        int repaired = 0;
        foreach (Instruction target in order)
        {
            if (!body.Instructions.Contains(target))
            {
                continue;
            }

            List<IlTypeIssue> targetIssues = byInstruction[target];
            IlTypeIssue? numericIssue = targetIssues.FirstOrDefault(issue => issue.CanRepairNumeric);
            if (numericIssue is not null)
            {
                repaired += RepairBinaryNumeric(method, body, target, numericIssue);
                continue;
            }

            List<IlTypeIssue> callIssues = targetIssues.Where(issue => issue.CanRepairCallArgument).ToList();
            if (callIssues.Count > 0)
            {
                repaired += RepairCallArguments(method, body, target, callIssues);
            }
        }

        return repaired;
    }

    private static int RepairBinaryNumeric(MethodDefinition method, MethodBody body, Instruction target, IlTypeIssue issue)
    {
        bool leftFloat = issue.LeftKind is IlValueKind.Float32 or IlValueKind.Float64;
        bool rightFloat = issue.RightKind is IlValueKind.Float32 or IlValueKind.Float64;
        bool leftInteger = issue.LeftKind is IlValueKind.Int32 or IlValueKind.Int64 or IlValueKind.NativeInt;
        bool rightInteger = issue.RightKind is IlValueKind.Int32 or IlValueKind.Int64 or IlValueKind.NativeInt;
        if (!((leftFloat && rightInteger) || (leftInteger && rightFloat)))
        {
            return 0;
        }

        bool toDouble = issue.LeftKind == IlValueKind.Float64 || issue.RightKind == IlValueKind.Float64;
        OpCode convert = toDouble ? OpCodes.Conv_R8 : OpCodes.Conv_R4;
        var inserted = new List<Instruction>(4);

        if (leftInteger)
        {
            // Stack on entry: [..., int32, float]. Pop the float into a temp, convert the int, reload it.
            var temp = new VariableDefinition(toDouble ? method.Module.TypeSystem.Double : method.Module.TypeSystem.Single);
            body.Variables.Add(temp);
            body.InitLocals = true;
            inserted.Add(Instruction.Create(OpCodes.Stloc, temp));
            inserted.Add(Instruction.Create(convert));
            inserted.Add(Instruction.Create(OpCodes.Ldloc, temp));
        }
        else
        {
            // Stack on entry: [..., float, int32]. The top int32 can be converted in place.
            inserted.Add(Instruction.Create(convert));
        }

        InsertBefore(body, target, inserted);
        return 1;
    }

    private static int RepairCallArguments(MethodDefinition method, MethodBody body, Instruction target, List<IlTypeIssue> issues)
    {
        IlValueKind[]? argumentKinds = issues[0].ArgumentKinds;
        IlValueKind[]? parameterKinds = issues[0].ParameterKinds;
        if (argumentKinds is null || parameterKinds is null
            || argumentKinds.Length == 0
            || argumentKinds.Length != parameterKinds.Length
            || issues.Any(issue => issue.ArgumentKinds != argumentKinds || issue.ParameterKinds != parameterKinds))
        {
            return 0;
        }

        int minIndex = issues.Min(issue => issue.ArgumentIndex);
        if (minIndex < 0 || minIndex >= argumentKinds.Length)
        {
            return 0;
        }

        // Validate the whole spill plan before touching the body: every parameter above the first
        // converted one must be a numeric primitive (so it can live in a temp local) and every type
        // difference must be a repairable int<->float conversion.
        for (int i = minIndex; i < argumentKinds.Length; i++)
        {
            if (argumentKinds[i] != parameterKinds[i])
            {
                if (ConversionOpCode(argumentKinds[i], parameterKinds[i]) is null)
                {
                    return 0;
                }
            }

            if (i > minIndex && TempType(method.Module, argumentKinds[i]) is null)
            {
                return 0;
            }
        }

        var inserted = new List<Instruction>();
        var temps = new Dictionary<int, VariableDefinition>();
        for (int i = argumentKinds.Length - 1; i > minIndex; i--)
        {
            var temp = new VariableDefinition(TempType(method.Module, argumentKinds[i])!);
            body.Variables.Add(temp);
            body.InitLocals = true;
            temps[i] = temp;
            inserted.Add(Instruction.Create(OpCodes.Stloc, temp));
        }

        if (argumentKinds[minIndex] != parameterKinds[minIndex])
        {
            inserted.Add(Instruction.Create(ConversionOpCode(argumentKinds[minIndex], parameterKinds[minIndex])!.Value));
        }

        int converted = 1;
        for (int i = minIndex + 1; i < argumentKinds.Length; i++)
        {
            inserted.Add(Instruction.Create(OpCodes.Ldloc, temps[i]));
            if (argumentKinds[i] != parameterKinds[i])
            {
                inserted.Add(Instruction.Create(ConversionOpCode(argumentKinds[i], parameterKinds[i])!.Value));
                converted++;
            }
        }

        InsertBefore(body, target, inserted);
        return converted;
    }

    private static TypeReference? TempType(ModuleDefinition module, IlValueKind kind) => kind switch
    {
        IlValueKind.Int32 => module.TypeSystem.Int32,
        IlValueKind.Int64 => module.TypeSystem.Int64,
        IlValueKind.NativeInt => module.TypeSystem.IntPtr,
        IlValueKind.Float32 => module.TypeSystem.Single,
        IlValueKind.Float64 => module.TypeSystem.Double,
        _ => null,
    };

    private static OpCode? ConversionOpCode(IlValueKind actual, IlValueKind formal)
    {
        if (actual is IlValueKind.Float32 or IlValueKind.Float64)
        {
            return formal switch
            {
                IlValueKind.Int32 => OpCodes.Conv_I4,
                IlValueKind.Int64 => OpCodes.Conv_I8,
                IlValueKind.NativeInt => OpCodes.Conv_I,
                _ => null,
            };
        }

        if (actual is IlValueKind.Int32 or IlValueKind.Int64 or IlValueKind.NativeInt)
        {
            return formal switch
            {
                IlValueKind.Float32 => OpCodes.Conv_R4,
                IlValueKind.Float64 => OpCodes.Conv_R8,
                _ => null,
            };
        }

        return null;
    }

    private static void InsertBefore(MethodBody body, Instruction target, List<Instruction> inserted)
    {
        int targetIndex = body.Instructions.IndexOf(target);
        for (int i = 0; i < inserted.Count; i++)
        {
            body.Instructions.Insert(targetIndex + i, inserted[i]);
        }

        RedirectReferences(body, target, inserted[0]);
    }

    private static void RedirectReferences(MethodBody body, Instruction oldTarget, Instruction newTarget)
    {
        foreach (Instruction instruction in body.Instructions)
        {
            switch (instruction.Operand)
            {
                case Instruction branch when ReferenceEquals(branch, oldTarget):
                    instruction.Operand = newTarget;
                    break;
                case Instruction[] targets:
                    for (int i = 0; i < targets.Length; i++)
                    {
                        if (ReferenceEquals(targets[i], oldTarget))
                        {
                            targets[i] = newTarget;
                        }
                    }

                    break;
            }
        }

        foreach (ExceptionHandler handler in body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, oldTarget))
            {
                handler.TryStart = newTarget;
            }

            if (ReferenceEquals(handler.TryEnd, oldTarget))
            {
                handler.TryEnd = newTarget;
            }

            if (ReferenceEquals(handler.HandlerStart, oldTarget))
            {
                handler.HandlerStart = newTarget;
            }

            if (ReferenceEquals(handler.HandlerEnd, oldTarget))
            {
                handler.HandlerEnd = newTarget;
            }

            if (ReferenceEquals(handler.FilterStart, oldTarget))
            {
                handler.FilterStart = newTarget;
            }
        }
    }
}
