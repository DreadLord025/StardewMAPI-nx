using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>Public classification of one dynamic Harmony call site (used by the Analyzer for parity with the Patcher).</summary>
public sealed class HarmonyDynamicCallEvaluation
{
    public string CallerType { get; init; } = "";

    public string CallerMethod { get; init; } = "";

    public int IlOffset { get; init; }

    /// <summary>Harmony API name: <c>Patch</c>, <c>ReversePatch</c> or <c>PatchProcessor.Patch</c>.</summary>
    public string Api { get; init; } = "";

    /// <summary>True when the call arguments were statically resolved into concrete patch entries.</summary>
    public bool Resolved { get; init; }

    /// <summary>True when the call was resolved and every resolved entry is applicable offline (no transpiler, valid patch methods).</summary>
    public bool Supported { get; init; }

    /// <summary>True when the only reason <see cref="Supported"/> is false is that the resolved patch set includes a
    /// transpiler entry; the build pipeline applies those offline through StardewMAPI.Nx.TranspilerHost when transpilers are enabled.</summary>
    public bool RequiresTranspilerHost { get; init; }

    public string Reason { get; init; } = "";

    public string? OwnerId { get; init; }

    public string? Target { get; init; }

    public int PatchCount { get; init; }
}

internal sealed class ResolvedDynamicPatch
{
    public required HarmonyPatchInfo Info { get; init; }

    public required MethodDefinition Method { get; init; }
}

internal sealed class EvaluatedSite
{
    public string CallerType { get; init; } = "";

    public string CallerMethod { get; init; } = "";

    public int IlOffset { get; init; }

    public string Api { get; init; } = "";

    public bool Resolved { get; init; }

    public bool Supported { get; init; }

    public bool RequiresTranspilerHost { get; init; }

    public string Reason { get; init; } = "";

    public string? OwnerId { get; init; }

    public string? Target { get; init; }

    public List<ResolvedDynamicPatch> Patches { get; init; } = [];
}

internal sealed class HarmonyScanEvaluation
{
    public List<EvaluatedSite> Sites { get; } = [];

    public List<ResolvedDynamicPatch> ResolvedPatches { get; } = [];

    public Dictionary<MethodDefinition, Dictionary<int, EvaluatedSite>> SitesByMethod { get; } = [];
}

/// <summary>
/// Static evaluator for dynamic Harmony patch call sites (<c>Harmony.Patch</c>, <c>Harmony.ReversePatch</c> and
/// the simple <c>Harmony.CreateProcessor(...).Add*().Patch()</c> chain). It runs a small abstract interpreter
/// over the mod method body to resolve constant targets (<c>AccessTools.Method/DeclaredMethod/PropertyGetter/
/// PropertySetter/Constructor</c>, <c>ldtoken</c> method handles, static readonly fields initialized in the
/// cctor, simple helper methods and locals), <c>HarmonyMethod</c> arguments (<c>new HarmonyMethod(Type, name,
/// Type[])</c>, <c>new HarmonyMethod(MethodInfo[, priority, before, after, debug])</c>, field/ctordefault
/// initializers and <c>stfld</c> updates) and the Harmony owner ID (<c>new Harmony("id")</c>).
/// Anything that cannot be proven statically stays unresolved with a reason; values merged across branches
/// degrade to unknown instead of guessing.
/// </summary>
public static class HarmonySiteEvaluator
{
    /// <summary>Evaluates every dynamic Harmony patch call site in an assembly (for the Analyzer).</summary>
    public static IReadOnlyList<HarmonyDynamicCallEvaluation> EvaluateCallSites(AssemblyDefinition assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var evaluation = Evaluate(assembly, null);
        return evaluation.Sites
            .OrderBy(site => site.CallerType, StringComparer.Ordinal)
            .ThenBy(site => site.CallerMethod, StringComparer.Ordinal)
            .ThenBy(site => site.IlOffset)
            .Select(site => new HarmonyDynamicCallEvaluation
            {
                CallerType = site.CallerType,
                CallerMethod = site.CallerMethod,
                IlOffset = site.IlOffset,
                Api = site.Api,
                Resolved = site.Resolved,
                Supported = site.Supported,
                RequiresTranspilerHost = site.RequiresTranspilerHost,
                Reason = site.Reason,
                OwnerId = site.OwnerId,
                Target = site.Target,
                PatchCount = site.Patches.Count,
            })
            .ToList();
    }

    internal static HarmonyScanEvaluation Evaluate(AssemblyDefinition assembly, string? assemblyPath)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return new Engine(assembly, assemblyPath).Run();
    }

    /// <summary>Evaluates a [HarmonyPatch] class's static TargetMethod()/TargetMethods() method to concrete targets.</summary>
    internal static List<TargetSpec> EvaluateAttributeTargets(
        AssemblyDefinition assembly,
        string? assemblyPath,
        MethodDefinition method,
        out string? reason)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return new Engine(assembly, assemblyPath).EvaluateTargetsMethod(method, out reason);
    }

    /// <summary>Evaluates a [HarmonyPatch] class's static Prepare() method when it folds to a constant bool.</summary>
    internal static bool? EvaluatePrepareResult(AssemblyDefinition assembly, string? assemblyPath, MethodDefinition method)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return new Engine(assembly, assemblyPath).EvaluatePrepareMethod(method);
    }

    // ------------------------------------------------------------------------------------------------------
    // Abstract values / cells
    // ------------------------------------------------------------------------------------------------------

    internal sealed record EvalTypeRef(string Name, string? Assembly);

    internal sealed record TargetSpec(
        EvalTypeRef Type,
        string? MethodName,
        string MethodType,
        IReadOnlyList<string>? ParameterTypes,
        bool DeclaredOnly);

    internal sealed record MethodRefSpec(
        string DeclaringType,
        string? DeclaringAssembly,
        string MethodName,
        IReadOnlyList<string> ParameterTypes,
        bool IsStatic,
        bool IsConstructor);

    internal sealed class HarmonyMethodSpec
    {
        public string? PatchTypeName { get; set; }

        public string? PatchTypeAssembly { get; set; }

        public string? PatchMethodName { get; set; }

        /// <summary>Null = overload not specified; empty = parameterless; otherwise exact parameter type names.</summary>
        public IReadOnlyList<string>? PatchParameterTypes { get; set; }

        public bool PrioritySet { get; set; }

        public EvalValue PriorityValue { get; set; } = new EvalValue.Unknown("priority not initialized");

        public bool BeforeSet { get; set; }

        public EvalValue BeforeValue { get; set; } = new EvalValue.Unknown("before not initialized");

        public bool AfterSet { get; set; }

        public EvalValue AfterValue { get; set; } = new EvalValue.Unknown("after not initialized");

        public string? Category { get; set; }

        public string? Error { get; set; }

        public HarmonyMethodSpec Clone() => new()
        {
            PatchTypeName = PatchTypeName,
            PatchTypeAssembly = PatchTypeAssembly,
            PatchMethodName = PatchMethodName,
            PatchParameterTypes = PatchParameterTypes is null ? null : [.. PatchParameterTypes],
            PrioritySet = PrioritySet,
            PriorityValue = PriorityValue,
            BeforeSet = BeforeSet,
            BeforeValue = BeforeValue,
            AfterSet = AfterSet,
            AfterValue = AfterValue,
            Category = Category,
            Error = Error,
        };
    }

    internal abstract record EvalValue
    {
        public sealed record Unknown(string Reason) : EvalValue;

        public sealed record Null : EvalValue;

        public sealed record Int(long Value) : EvalValue;

        public sealed record Str(string Value) : EvalValue;

        public sealed record TypeRef(EvalTypeRef Type) : EvalValue;

        public sealed record TypeHandle(EvalTypeRef Type) : EvalValue;

        public sealed record MethodHandle(MethodRefSpec Method) : EvalValue;

        public sealed record Target(TargetSpec Spec) : EvalValue;

        public sealed record Harmony(string? Id) : EvalValue;

        public sealed record DelegateMethod(MethodRefSpec Method) : EvalValue;

        public sealed record This(EvalTypeRef Type) : EvalValue;

        public sealed record AssemblyRef(string? Name) : EvalValue;

        public sealed record LocalAddress(int Index) : EvalValue;

        public sealed record ArgAddress(int Slot) : EvalValue;

        public sealed record Cell(int Id) : EvalValue;
    }

    internal abstract class CellState
    {
        public abstract CellState Clone();
    }

    internal sealed class HarmonyMethodCell : CellState
    {
        public HarmonyMethodSpec Spec { get; set; } = new();

        public override CellState Clone() => new HarmonyMethodCell { Spec = Spec.Clone() };
    }

    internal sealed class ArrayCell : CellState
    {
        public string ElementType { get; set; } = "";

        public int? Length { get; set; }

        public Dictionary<int, EvalValue> Items { get; } = [];

        public bool UnknownContents { get; set; }

        public override CellState Clone()
        {
            var copy = new ArrayCell { ElementType = ElementType, Length = Length, UnknownContents = UnknownContents };
            foreach (var item in Items)
            {
                copy.Items[item.Key] = item.Value;
            }

            return copy;
        }
    }

    internal sealed class CollectionCell : CellState
    {
        public string ElementType { get; set; } = "";

        public List<EvalValue> Items { get; } = [];

        public bool UnknownContents { get; set; }

        public override CellState Clone()
        {
            var copy = new CollectionCell { ElementType = ElementType, UnknownContents = UnknownContents };
            copy.Items.AddRange(Items);
            return copy;
        }
    }

    internal sealed class EnumeratorCell : CellState
    {
        public List<EvalValue> Items { get; set; } = [];

        public int Index { get; set; }

        public bool Unknown { get; set; }

        public override CellState Clone() => new EnumeratorCell
        {
            Items = [.. Items],
            Index = Index,
            Unknown = Unknown,
        };
    }

    internal sealed class ProcessorCell : CellState
    {
        public EvalValue Target { get; set; } = new EvalValue.Unknown("target not initialized");

        public List<(string Kind, HarmonyMethodSpec Spec)> Patches { get; } = [];

        public override CellState Clone()
        {
            var copy = new ProcessorCell { Target = Target };
            foreach (var item in Patches)
            {
                copy.Patches.Add((item.Kind, item.Spec.Clone()));
            }

            return copy;
        }
    }

    internal sealed class EvalState
    {
        public List<EvalValue> Stack { get; set; } = [];

        public EvalValue[] Locals { get; set; } = [];

        public Dictionary<int, CellState> Cells { get; set; } = [];

        public Dictionary<string, EvalValue> StaticStores { get; set; } = new(StringComparer.Ordinal);

        public Dictionary<string, EvalValue> InstanceStores { get; set; } = new(StringComparer.Ordinal);

        public EvalState Clone()
        {
            var copy = new EvalState
            {
                Stack = [.. Stack],
                Locals = (EvalValue[])Locals.Clone(),
            };
            foreach (var cell in Cells)
            {
                copy.Cells[cell.Key] = cell.Value.Clone();
            }

            foreach (var store in StaticStores)
            {
                copy.StaticStores[store.Key] = store.Value;
            }

            foreach (var store in InstanceStores)
            {
                copy.InstanceStores[store.Key] = store.Value;
            }

            return copy;
        }
    }

    // ------------------------------------------------------------------------------------------------------
    // Value helpers
    // ------------------------------------------------------------------------------------------------------

    internal static class ValueOps
    {
        public static bool TypeEquals(EvalTypeRef? a, EvalTypeRef? b) =>
            ReferenceEquals(a, b) ||
            (a is not null && b is not null &&
             string.Equals(a.Name, b.Name, StringComparison.Ordinal) &&
             string.Equals(a.Assembly, b.Assembly, StringComparison.OrdinalIgnoreCase));

        public static bool SequenceEquals(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            if (a is null || b is null || a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool TargetEquals(TargetSpec? a, TargetSpec? b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            return a is not null && b is not null &&
                   TypeEquals(a.Type, b.Type) &&
                   string.Equals(a.MethodName, b.MethodName, StringComparison.Ordinal) &&
                   string.Equals(a.MethodType, b.MethodType, StringComparison.Ordinal) &&
                   SequenceEquals(a.ParameterTypes, b.ParameterTypes) &&
                   a.DeclaredOnly == b.DeclaredOnly;
        }

        public static bool MethodRefEquals(MethodRefSpec? a, MethodRefSpec? b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            return a is not null && b is not null &&
                   string.Equals(a.DeclaringType, b.DeclaringType, StringComparison.Ordinal) &&
                   string.Equals(a.DeclaringAssembly, b.DeclaringAssembly, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(a.MethodName, b.MethodName, StringComparison.Ordinal) &&
                   SequenceEquals(a.ParameterTypes, b.ParameterTypes) &&
                   a.IsStatic == b.IsStatic &&
                   a.IsConstructor == b.IsConstructor;
        }

        public static bool Equals(EvalValue? a, EvalValue? b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            if (a is null || b is null)
            {
                return false;
            }

            return (a, b) switch
            {
                (EvalValue.Unknown ua, EvalValue.Unknown ub) => string.Equals(ua.Reason, ub.Reason, StringComparison.Ordinal),
                (EvalValue.Null, EvalValue.Null) => true,
                (EvalValue.Int ia, EvalValue.Int ib) => ia.Value == ib.Value,
                (EvalValue.Str sa, EvalValue.Str sb) => string.Equals(sa.Value, sb.Value, StringComparison.Ordinal),
                (EvalValue.TypeRef ta, EvalValue.TypeRef tb) => TypeEquals(ta.Type, tb.Type),
                (EvalValue.TypeHandle ta, EvalValue.TypeHandle tb) => TypeEquals(ta.Type, tb.Type),
                (EvalValue.MethodHandle ma, EvalValue.MethodHandle mb) => MethodRefEquals(ma.Method, mb.Method),
                (EvalValue.DelegateMethod ma, EvalValue.DelegateMethod mb) => MethodRefEquals(ma.Method, mb.Method),
                (EvalValue.Target ta, EvalValue.Target tb) => TargetEquals(ta.Spec, tb.Spec),
                (EvalValue.Harmony ha, EvalValue.Harmony hb) => string.Equals(ha.Id, hb.Id, StringComparison.Ordinal),
                (EvalValue.This ta, EvalValue.This tb) => TypeEquals(ta.Type, tb.Type),
                (EvalValue.AssemblyRef aa, EvalValue.AssemblyRef ab) => string.Equals(aa.Name, ab.Name, StringComparison.OrdinalIgnoreCase),
                (EvalValue.LocalAddress la, EvalValue.LocalAddress lb) => la.Index == lb.Index,
                (EvalValue.ArgAddress aa, EvalValue.ArgAddress ab) => aa.Slot == ab.Slot,
                (EvalValue.Cell ca, EvalValue.Cell cb) => ca.Id == cb.Id,
                _ => false,
            };
        }

        public static bool SpecEquals(HarmonyMethodSpec a, HarmonyMethodSpec b) =>
            string.Equals(a.PatchTypeName, b.PatchTypeName, StringComparison.Ordinal) &&
            string.Equals(a.PatchTypeAssembly, b.PatchTypeAssembly, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.PatchMethodName, b.PatchMethodName, StringComparison.Ordinal) &&
            SequenceEquals(a.PatchParameterTypes, b.PatchParameterTypes) &&
            a.PrioritySet == b.PrioritySet &&
            Equals(a.PriorityValue, b.PriorityValue) &&
            a.BeforeSet == b.BeforeSet &&
            Equals(a.BeforeValue, b.BeforeValue) &&
            a.AfterSet == b.AfterSet &&
            Equals(a.AfterValue, b.AfterValue) &&
            string.Equals(a.Category, b.Category, StringComparison.Ordinal) &&
            string.Equals(a.Error, b.Error, StringComparison.Ordinal);

        public static bool CellEquals(CellState a, CellState b)
        {
            if (a is HarmonyMethodCell ha && b is HarmonyMethodCell hb)
            {
                return SpecEquals(ha.Spec, hb.Spec);
            }

            if (a is ArrayCell aa && b is ArrayCell ab)
            {
                if (!string.Equals(aa.ElementType, ab.ElementType, StringComparison.Ordinal) ||
                    aa.Length != ab.Length ||
                    aa.UnknownContents != ab.UnknownContents ||
                    aa.Items.Count != ab.Items.Count)
                {
                    return false;
                }

                foreach (var item in aa.Items)
                {
                    if (!ab.Items.TryGetValue(item.Key, out var other) || !Equals(item.Value, other))
                    {
                        return false;
                    }
                }

                return true;
            }

            if (a is CollectionCell ca && b is CollectionCell cb)
            {
                return string.Equals(ca.ElementType, cb.ElementType, StringComparison.Ordinal) &&
                       ca.UnknownContents == cb.UnknownContents &&
                       ca.Items.Count == cb.Items.Count &&
                       ca.Items.Zip(cb.Items).All(pair => Equals(pair.First, pair.Second));
            }

            if (a is EnumeratorCell ea && b is EnumeratorCell eb)
            {
                return ea.Index == eb.Index && ea.Unknown == eb.Unknown && ea.Items.Count == eb.Items.Count &&
                       ea.Items.Zip(eb.Items).All(pair => Equals(pair.First, pair.Second));
            }

            if (a is ProcessorCell pa && b is ProcessorCell pb)
            {
                if (!Equals(pa.Target, pb.Target) || pa.Patches.Count != pb.Patches.Count)
                {
                    return false;
                }

                for (int i = 0; i < pa.Patches.Count; i++)
                {
                    if (!string.Equals(pa.Patches[i].Kind, pb.Patches[i].Kind, StringComparison.Ordinal) ||
                        !SpecEquals(pa.Patches[i].Spec, pb.Patches[i].Spec))
                    {
                        return false;
                    }
                }

                return true;
            }

            return false;
        }

        public static bool StateEquals(EvalState a, EvalState b)
        {
            if (a.Stack.Count != b.Stack.Count || a.Locals.Length != b.Locals.Length || a.Cells.Count != b.Cells.Count ||
                a.StaticStores.Count != b.StaticStores.Count || a.InstanceStores.Count != b.InstanceStores.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Stack.Count; i++)
            {
                if (!Equals(a.Stack[i], b.Stack[i]))
                {
                    return false;
                }
            }

            for (int i = 0; i < a.Locals.Length; i++)
            {
                if (!Equals(a.Locals[i], b.Locals[i]))
                {
                    return false;
                }
            }

            foreach (var cell in a.Cells)
            {
                if (!b.Cells.TryGetValue(cell.Key, out var other) || !CellEquals(cell.Value, other))
                {
                    return false;
                }
            }

            foreach (var store in a.StaticStores)
            {
                if (!b.StaticStores.TryGetValue(store.Key, out var other) || !Equals(store.Value, other))
                {
                    return false;
                }
            }

            foreach (var store in a.InstanceStores)
            {
                if (!b.InstanceStores.TryGetValue(store.Key, out var other) || !Equals(store.Value, other))
                {
                    return false;
                }
            }

            return true;
        }
    }

    // ------------------------------------------------------------------------------------------------------
    // Interpreter engine
    // ------------------------------------------------------------------------------------------------------

    private sealed class Engine
    {
        private const int MaxFoldDepth = 4;
        private const int MaxBlockSteps = 6000;

        private readonly AssemblyDefinition _assembly;
        private readonly string? _assemblyPath;
        private readonly ModuleDefinition _module;
        private readonly string _assemblyName;
        private readonly HarmonyScanEvaluation _evaluation = new();
        private readonly Dictionary<string, TypeDefinition> _typesByName = new(StringComparer.Ordinal);
        private readonly Dictionary<string, EvalValue> _staticFieldCache = new(StringComparer.Ordinal);
        private readonly HashSet<string> _staticFieldsInProgress = new(StringComparer.Ordinal);
        private readonly Dictionary<TypeDefinition, Dictionary<string, EvalValue>> _cctorCache = [];
        private readonly HashSet<TypeDefinition> _cctorInProgress = [];
        private readonly HashSet<MethodDefinition> _activeFolds = [];
        private readonly Dictionary<string, AssemblyDefinition?> _assemblyCache = new(StringComparer.OrdinalIgnoreCase);
        private List<AssemblyDefinition>? _resolvableAssemblies;
        private int _nextCellId;

        public Engine(AssemblyDefinition assembly, string? assemblyPath)
        {
            _assembly = assembly;
            _assemblyPath = assemblyPath;
            _module = assembly.MainModule;
            _assemblyName = assembly.Name.Name;
            foreach (var type in EnumerateTypes(_module))
            {
                _typesByName[type.FullName] = type;
            }
        }

        public HarmonyScanEvaluation Run()
        {
            foreach (var type in EnumerateTypes(_module))
            {
                if (type.FullName == "<Module>")
                {
                    continue;
                }

                foreach (var method in type.Methods)
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    EvaluateTopLevel(method);
                }
            }

            return _evaluation;
        }

        private void EvaluateTopLevel(MethodDefinition method)
        {
            List<(Instruction Instruction, MethodReference Called, string Api)> callSites;
            try
            {
                callSites = FindPatchCalls(method);
            }
            catch (Exception)
            {
                return;
            }

            var recorded = new HashSet<int>();
            string? failure = null;
            try
            {
                int argCount = method.Parameters.Count + (method.HasThis ? 1 : 0);
                var args = new EvalValue[argCount];
                for (int i = 0; i < args.Length; i++)
                {
                    if (method.HasThis && i == 0)
                    {
                        // ponytail: bind `this` to the declaring type even for public non-sealed classes
                        // (a cross-assembly subclass overriding GetType()/fields is not modeled). This is what
                        // resolves `this.GetType()` in BasePatcher-style helpers and `this._typeField` reads.
                        args[i] = new EvalValue.This(new EvalTypeRef(method.DeclaringType.FullName, _assemblyName));
                    }
                    else
                    {
                        args[i] = new EvalValue.Unknown(method.HasThis
                            ? "receiver argument"
                            : $"parameter '{method.Parameters[method.HasThis ? i - 1 : i].Name}'");
                    }
                }

                var result = FoldMethod(method, args, genericMap: null, collectSites: true, depth: 0, recorded);
                if (!result.Success)
                {
                    failure = result.Error ?? "method body could not be statically evaluated";
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failure = "static evaluation failed: " + ex.Message;
            }

            // Every detected patch call site must be classified. Sites we never reached (dead code, catch
            // handlers, analysis failure) stay unresolved with a clear reason instead of being dropped.
            foreach (var (instruction, called, api) in callSites)
            {
                if (instruction.Offset < 0)
                {
                    continue;
                }

                if (recorded.Contains(instruction.Offset))
                {
                    continue;
                }

                var site = new EvaluatedSite
                {
                    CallerType = method.DeclaringType.FullName,
                    CallerMethod = method.Name,
                    IlOffset = instruction.Offset,
                    Api = api,
                    Resolved = false,
                    Supported = false,
                    Reason = failure ?? (api == "ReversePatch"
                        ? "Harmony.ReversePatch is not supported offline"
                        : "call site is not reachable on any statically analyzed path"),
                };
                AddSite(method, site);
            }
        }

        private sealed class FoldResult
        {
            public bool Success { get; set; }

            public string? Error { get; set; }

            public EvalValue? ReturnValue { get; set; }

            public Dictionary<string, EvalValue> StaticStores { get; set; } = new(StringComparer.Ordinal);

            public Dictionary<string, EvalValue> InstanceStores { get; set; } = new(StringComparer.Ordinal);

            public EvalState? ExitState { get; set; }

            public List<EvalValue> YieldedValues { get; } = [];
        }

        private sealed class ReturnSignal
        {
            public EvalValue? Value { get; init; }
        }

        private FoldResult FoldMethod(
            MethodDefinition method,
            EvalValue[] args,
            IReadOnlyDictionary<string, EvalTypeRef>? genericMap,
            bool collectSites,
            int depth,
            HashSet<int>? recordedOffsets,
            Dictionary<int, CellState>? externalCells = null)
        {
            var result = new FoldResult();
            if (!method.HasBody || method.Body.Instructions.Count == 0)
            {
                result.Error = "method has no IL body";
                return result;
            }

            if (_activeFolds.Contains(method))
            {
                result.Error = $"recursive helper '{method.FullName}'";
                return result;
            }

            _activeFolds.Add(method);
            try
            {
                var body = method.Body;
                var instructions = body.Instructions;
                var indexByInstruction = new Dictionary<Instruction, int>(instructions.Count);
                for (int i = 0; i < instructions.Count; i++)
                {
                    indexByInstruction[instructions[i]] = i;
                }

                var leaders = new SortedSet<int> { 0 };
                void AddTarget(Instruction? target)
                {
                    if (target is not null && indexByInstruction.TryGetValue(target, out int index))
                    {
                        leaders.Add(index);
                    }
                }

                bool IsControlTransfer(Instruction ins)
                {
                    switch (ins.OpCode.Code)
                    {
                        case Code.Br:
                        case Code.Br_S:
                        case Code.Leave:
                        case Code.Leave_S:
                        case Code.Brtrue:
                        case Code.Brtrue_S:
                        case Code.Brfalse:
                        case Code.Brfalse_S:
                        case Code.Beq:
                        case Code.Beq_S:
                        case Code.Bne_Un:
                        case Code.Bne_Un_S:
                        case Code.Bge:
                        case Code.Bge_S:
                        case Code.Bge_Un:
                        case Code.Bge_Un_S:
                        case Code.Bgt:
                        case Code.Bgt_S:
                        case Code.Bgt_Un:
                        case Code.Bgt_Un_S:
                        case Code.Ble:
                        case Code.Ble_S:
                        case Code.Ble_Un:
                        case Code.Ble_Un_S:
                        case Code.Blt:
                        case Code.Blt_S:
                        case Code.Blt_Un:
                        case Code.Blt_Un_S:
                        case Code.Switch:
                        case Code.Ret:
                        case Code.Throw:
                        case Code.Rethrow:
                        case Code.Endfinally:
                        case Code.Endfilter:
                        case Code.Jmp:
                            return true;
                        default:
                            return false;
                    }
                }

                for (int i = 0; i < instructions.Count; i++)
                {
                    var ins = instructions[i];
                    if (!IsControlTransfer(ins))
                    {
                        continue;
                    }

                    if (ins.Operand is Instruction target)
                    {
                        AddTarget(target);
                    }
                    else if (ins.Operand is Instruction[] targets)
                    {
                        foreach (var t in targets)
                        {
                            AddTarget(t);
                        }
                    }

                    if (i + 1 < instructions.Count)
                    {
                        leaders.Add(i + 1);
                    }
                }

                var leaderList = leaders.ToList();
                var blocks = new List<List<int>>(leaderList.Count);
                var blockIndexByStart = new Dictionary<int, int>(leaderList.Count);
                for (int b = 0; b < leaderList.Count; b++)
                {
                    int start = leaderList[b];
                    int end = b + 1 < leaderList.Count ? leaderList[b + 1] : instructions.Count;
                    blockIndexByStart[start] = b;
                    var list = new List<int>(end - start);
                    for (int i = start; i < end; i++)
                    {
                        list.Add(i);
                    }

                    blocks.Add(list);
                }

                var entryStates = new EvalState?[blocks.Count];
                var initialState = new EvalState
                {
                    Locals = new EvalValue[body.Variables.Count],
                };
                if (externalCells is not null)
                {
                    foreach (var cell in externalCells)
                    {
                        initialState.Cells[cell.Key] = cell.Value.Clone();
                    }
                }
                for (int i = 0; i < initialState.Locals.Length; i++)
                {
                    initialState.Locals[i] = new EvalValue.Unknown("uninitialized local");
                }

                entryStates[0] = initialState;
                var queue = new Queue<int>();
                queue.Enqueue(0);
                var exitStates = new List<EvalState>();
                var returnValues = new List<EvalValue?>();
                int steps = 0;
                var frame = new Frame(method, args, genericMap, collectSites, depth, recordedOffsets, result);

                bool Propagate(int fromBlock, int toBlock, EvalState state)
                {
                    if (toBlock < 0 || toBlock >= entryStates.Length)
                    {
                        return false;
                    }

                    var incoming = state;
                    var existing = entryStates[toBlock];
                    if (existing is null)
                    {
                        entryStates[toBlock] = incoming.Clone();
                        queue.Enqueue(toBlock);
                        return true;
                    }

                    var merged = JoinStates(existing, incoming);
                    if (ValueOps.StateEquals(existing, merged))
                    {
                        return false;
                    }

                    entryStates[toBlock] = merged;
                    queue.Enqueue(toBlock);
                    return true;
                }

                while (queue.Count > 0)
                {
                    if (++steps > MaxBlockSteps)
                    {
                        result.Error = "control-flow analysis limit exceeded";
                        return result;
                    }

                    int blockIndex = queue.Dequeue();
                    var entry = entryStates[blockIndex];
                    if (entry is null)
                    {
                        continue;
                    }

                    var state = entry.Clone();
                    var block = blocks[blockIndex];
                    bool terminated = false;
                    for (int k = 0; k < block.Count && !terminated; k++)
                    {
                        int instructionIndex = block[k];
                        var ins = instructions[instructionIndex];
                        var code = ins.OpCode.Code;

                        switch (code)
                        {
                            case Code.Nop:
                            case Code.Break:
                            case Code.Volatile:
                            case Code.Tail:
                            case Code.Unaligned:
                            case Code.Constrained:
                            case Code.Readonly:
                            case Code.No:
                                break;

                            case Code.Ldarg_0:
                                Push(state, GetArg(frame, 0));
                                break;
                            case Code.Ldarg_1:
                                Push(state, GetArg(frame, 1));
                                break;
                            case Code.Ldarg_2:
                                Push(state, GetArg(frame, 2));
                                break;
                            case Code.Ldarg_3:
                                Push(state, GetArg(frame, 3));
                                break;
                            case Code.Ldarg_S:
                            case Code.Ldarg:
                            {
                                int argumentIndex = -1;
                                if (ins.Operand is ParameterDefinition parameterDefinition)
                                {
                                    argumentIndex = parameterDefinition.Index + (frame.HasThis ? 1 : 0);
                                }

                                Push(state, GetArg(frame, argumentIndex));
                                break;
                            }
                            case Code.Starg_S:
                            case Code.Starg:
                                Pop(state);
                                break;
                            case Code.Ldloc_0:
                                Push(state, GetLocal(state, 0));
                                break;
                            case Code.Ldloc_1:
                                Push(state, GetLocal(state, 1));
                                break;
                            case Code.Ldloc_2:
                                Push(state, GetLocal(state, 2));
                                break;
                            case Code.Ldloc_3:
                                Push(state, GetLocal(state, 3));
                                break;
                            case Code.Ldloc_S:
                            case Code.Ldloc:
                                Push(state, GetLocal(state, ((VariableDefinition)ins.Operand).Index));
                                break;
                            case Code.Stloc_0:
                                SetLocal(state, 0, Pop(state));
                                break;
                            case Code.Stloc_1:
                                SetLocal(state, 1, Pop(state));
                                break;
                            case Code.Stloc_2:
                                SetLocal(state, 2, Pop(state));
                                break;
                            case Code.Stloc_3:
                                SetLocal(state, 3, Pop(state));
                                break;
                            case Code.Stloc_S:
                            case Code.Stloc:
                                SetLocal(state, ((VariableDefinition)ins.Operand).Index, Pop(state));
                                break;
                            case Code.Ldloca_S:
                            case Code.Ldloca:
                                Push(state, new EvalValue.LocalAddress(ins.Operand is VariableDefinition localVariable ? localVariable.Index : -1));
                                break;
                            case Code.Ldarga_S:
                            case Code.Ldarga:
                                Push(state, new EvalValue.ArgAddress(ins.Operand is ParameterDefinition addressParameter
                                    ? addressParameter.Index + (frame.HasThis ? 1 : 0)
                                    : -1));
                                break;
                            case Code.Ldnull:
                                Push(state, new EvalValue.Null());
                                break;
                            case Code.Ldc_I4_M1:
                                Push(state, new EvalValue.Int(-1));
                                break;
                            case Code.Ldc_I4_0:
                                Push(state, new EvalValue.Int(0));
                                break;
                            case Code.Ldc_I4_1:
                                Push(state, new EvalValue.Int(1));
                                break;
                            case Code.Ldc_I4_2:
                                Push(state, new EvalValue.Int(2));
                                break;
                            case Code.Ldc_I4_3:
                                Push(state, new EvalValue.Int(3));
                                break;
                            case Code.Ldc_I4_4:
                                Push(state, new EvalValue.Int(4));
                                break;
                            case Code.Ldc_I4_5:
                                Push(state, new EvalValue.Int(5));
                                break;
                            case Code.Ldc_I4_6:
                                Push(state, new EvalValue.Int(6));
                                break;
                            case Code.Ldc_I4_7:
                                Push(state, new EvalValue.Int(7));
                                break;
                            case Code.Ldc_I4_8:
                                Push(state, new EvalValue.Int(8));
                                break;
                            case Code.Ldc_I4_S:
                                Push(state, new EvalValue.Int((sbyte)ins.Operand));
                                break;
                            case Code.Ldc_I4:
                                Push(state, new EvalValue.Int((int)ins.Operand));
                                break;
                            case Code.Ldc_I8:
                                Push(state, new EvalValue.Int((long)ins.Operand));
                                break;
                            case Code.Ldc_R4:
                            case Code.Ldc_R8:
                                Push(state, new EvalValue.Unknown("floating point constant"));
                                break;
                            case Code.Ldstr:
                                Push(state, new EvalValue.Str((string)ins.Operand));
                                break;
                            case Code.Dup:
                                if (state.Stack.Count > 0)
                                {
                                    Push(state, state.Stack[^1]);
                                }
                                else
                                {
                                    Push(state, new EvalValue.Unknown("stack underflow"));
                                }

                                break;
                            case Code.Pop:
                                Pop(state);
                                break;
                            case Code.Ldtoken:
                                Push(state, EvaluateLdtoken(ins.Operand, frame));
                                break;
                            case Code.Ldftn:
                                if (ins.Operand is MethodReference ftnMethod)
                                {
                                    var methodRef = ToMethodRef(ftnMethod, frame.GenericMap);
                                    Push(state, methodRef is null
                                        ? new EvalValue.Unknown("method pointer could not be resolved")
                                        : new EvalValue.DelegateMethod(methodRef));
                                }
                                else
                                {
                                    Push(state, new EvalValue.Unknown("unsupported ldftn operand"));
                                }

                                break;
                            case Code.Ldsfld:
                                if (ins.Operand is FieldReference staticLoadField)
                                {
                                    string staticKey = StaticFieldKey(staticLoadField);
                                    if (state.StaticStores.TryGetValue(staticKey, out var localStaticValue))
                                    {
                                        Push(state, localStaticValue);
                                    }
                                    else
                                    {
                                        Push(state, LoadStaticField(staticLoadField, frame));
                                    }
                                }
                                else
                                {
                                    Push(state, new EvalValue.Unknown("unsupported ldsfld operand"));
                                }

                                break;
                            case Code.Ldsflda:
                                Push(state, new EvalValue.Unknown("address of static field"));
                                break;
                            case Code.Stsfld:
                            {
                                var value = Pop(state);
                                if (ins.Operand is FieldReference staticStoreField)
                                {
                                    state.StaticStores[StaticFieldKey(staticStoreField)] = value;
                                }

                                break;
                            }
                            case Code.Ldfld:
                            {
                                var obj = Pop(state);
                                Push(state, ReadInstanceField(state, obj, ins.Operand as FieldReference));
                                break;
                            }
                            case Code.Stfld:
                            {
                                var value = Pop(state);
                                var obj = Pop(state);
                                if (ins.Operand is FieldReference yieldedField &&
                                    yieldedField.Name is "<>2__current" or "<>1__current")
                                {
                                    if (!result.YieldedValues.Any(existing => ValueOps.Equals(existing, value)))
                                    {
                                        result.YieldedValues.Add(value);
                                    }
                                }

                                WriteInstanceField(state, obj, ins.Operand as FieldReference, value);
                                if (obj is EvalValue.This && ins.Operand is FieldReference instanceField)
                                {
                                    state.InstanceStores[instanceField.FullName] = value;
                                }

                                break;
                            }
                            case Code.Ldflda:
                                Pop(state);
                                Push(state, new EvalValue.Unknown("address of field"));
                                break;
                            case Code.Ldobj:
                                Push(state, ReadAddress(state, frame, Pop(state)));
                                break;
                            case Code.Stobj:
                            {
                                var value = Pop(state);
                                var address = Pop(state);
                                WriteAddress(state, address, value);
                                break;
                            }
                            case Code.Initobj:
                            {
                                var address = Pop(state);
                                if (address is EvalValue.LocalAddress localAddress &&
                                    localAddress.Index >= 0 && localAddress.Index < state.Locals.Length)
                                {
                                    state.Locals[localAddress.Index] = DefaultValue(ins.Operand as TypeReference);
                                }

                                break;
                            }
                            case Code.Cpobj:
                                Pop(state);
                                Pop(state);
                                break;
                            case Code.Ldind_I:
                            case Code.Ldind_I1:
                            case Code.Ldind_I2:
                            case Code.Ldind_I4:
                            case Code.Ldind_I8:
                            case Code.Ldind_R4:
                            case Code.Ldind_R8:
                            case Code.Ldind_Ref:
                            case Code.Ldind_U1:
                            case Code.Ldind_U2:
                            case Code.Ldind_U4:
                                Pop(state);
                                Push(state, new EvalValue.Unknown("loaded indirect value"));
                                break;
                            case Code.Stind_I:
                            case Code.Stind_I1:
                            case Code.Stind_I2:
                            case Code.Stind_I4:
                            case Code.Stind_I8:
                            case Code.Stind_R4:
                            case Code.Stind_R8:
                            case Code.Stind_Ref:
                                Pop(state);
                                Pop(state);
                                break;
                            case Code.Newarr:
                            {
                                var lengthValue = Pop(state);
                                int? length = lengthValue is EvalValue.Int intVal && intVal.Value is >= 0 and <= 4096
                                    ? (int)intVal.Value
                                    : null;
                                var elementType = ins.Operand is TypeReference elementRef
                                    ? ToEvalType(elementRef, frame.GenericMap)?.Name ?? elementRef.FullName
                                    : "System.Object";
                                var cell = new ArrayCell { ElementType = elementType, Length = length };
                                int id = _nextCellId++;
                                state.Cells[id] = cell;
                                Push(state, new EvalValue.Cell(id));
                                break;
                            }
                            case Code.Ldlen:
                            {
                                var arrayValue = Pop(state);
                                Push(state, arrayValue is EvalValue.Cell cellRef &&
                                            state.Cells.TryGetValue(cellRef.Id, out var cellState) &&
                                            cellState is ArrayCell arrayCell &&
                                            arrayCell.Length is int length
                                    ? new EvalValue.Int(length)
                                    : new EvalValue.Unknown("array length is not statically known"));
                                break;
                            }
                            case Code.Ldelem_I:
                            case Code.Ldelem_I1:
                            case Code.Ldelem_I2:
                            case Code.Ldelem_I4:
                            case Code.Ldelem_I8:
                            case Code.Ldelem_R4:
                            case Code.Ldelem_R8:
                            case Code.Ldelem_Ref:
                            case Code.Ldelem_U1:
                            case Code.Ldelem_U2:
                            case Code.Ldelem_U4:
                            case Code.Ldelem_Any:
                            {
                                var indexValue = Pop(state);
                                var arrayValue = Pop(state);
                                Push(state, ReadArrayElement(state, arrayValue, indexValue));
                                break;
                            }
                            case Code.Stelem_I:
                            case Code.Stelem_I1:
                            case Code.Stelem_I2:
                            case Code.Stelem_I4:
                            case Code.Stelem_I8:
                            case Code.Stelem_R4:
                            case Code.Stelem_R8:
                            case Code.Stelem_Ref:
                            case Code.Stelem_Any:
                            {
                                var value = Pop(state);
                                var indexValue = Pop(state);
                                var arrayValue = Pop(state);
                                WriteArrayElement(state, arrayValue, indexValue, value);
                                break;
                            }
                            case Code.Ldelema:
                            {
                                Pop(state);
                                Pop(state);
                                Push(state, new EvalValue.Unknown("address of array element"));
                                break;
                            }
                            case Code.Box:
                            case Code.Castclass:
                            case Code.Isinst:
                            case Code.Unbox_Any:
                                // Keep the value; boxing/casting does not change constants we care about.
                                break;
                            case Code.Conv_I:
                            case Code.Conv_I1:
                            case Code.Conv_I2:
                            case Code.Conv_I4:
                            case Code.Conv_I8:
                            case Code.Conv_Ovf_I:
                            case Code.Conv_Ovf_I_Un:
                            case Code.Conv_Ovf_I1:
                            case Code.Conv_Ovf_I1_Un:
                            case Code.Conv_Ovf_I2:
                            case Code.Conv_Ovf_I2_Un:
                            case Code.Conv_Ovf_I4:
                            case Code.Conv_Ovf_I4_Un:
                            case Code.Conv_Ovf_I8:
                            case Code.Conv_Ovf_I8_Un:
                            case Code.Conv_Ovf_U:
                            case Code.Conv_Ovf_U_Un:
                            case Code.Conv_Ovf_U1:
                            case Code.Conv_Ovf_U1_Un:
                            case Code.Conv_Ovf_U2:
                            case Code.Conv_Ovf_U2_Un:
                            case Code.Conv_Ovf_U4:
                            case Code.Conv_Ovf_U4_Un:
                            case Code.Conv_Ovf_U8:
                            case Code.Conv_Ovf_U8_Un:
                            case Code.Conv_R_Un:
                            case Code.Conv_R4:
                            case Code.Conv_R8:
                            case Code.Conv_U:
                            case Code.Conv_U1:
                            case Code.Conv_U2:
                            case Code.Conv_U4:
                            case Code.Conv_U8:
                            {
                                var value = Pop(state);
                                if (value is EvalValue.Int intValue)
                                {
                                    Push(state, new EvalValue.Int(intValue.Value));
                                }
                                else
                                {
                                    Push(state, new EvalValue.Unknown("converted value"));
                                }

                                break;
                            }
                            case Code.Add:
                            case Code.Sub:
                            case Code.Mul:
                            case Code.Div:
                            case Code.Div_Un:
                            case Code.Rem:
                            case Code.Rem_Un:
                            case Code.And:
                            case Code.Or:
                            case Code.Xor:
                            case Code.Shl:
                            case Code.Shr:
                            case Code.Shr_Un:
                            {
                                var right = Pop(state);
                                var left = Pop(state);
                                if (left is EvalValue.Int li && right is EvalValue.Int ri)
                                {
                                    long value = 0;
                                    bool ok = true;
                                    switch (code)
                                    {
                                        case Code.Add: value = li.Value + ri.Value; break;
                                        case Code.Sub: value = li.Value - ri.Value; break;
                                        case Code.Mul: value = li.Value * ri.Value; break;
                                        case Code.Div:
                                        case Code.Div_Un:
                                            if (ri.Value == 0) { ok = false; } else { value = li.Value / ri.Value; }
                                            break;
                                        case Code.Rem:
                                        case Code.Rem_Un:
                                            if (ri.Value == 0) { ok = false; } else { value = li.Value % ri.Value; }
                                            break;
                                        case Code.And: value = li.Value & ri.Value; break;
                                        case Code.Or: value = li.Value | ri.Value; break;
                                        case Code.Xor: value = li.Value ^ ri.Value; break;
                                        case Code.Shl: value = li.Value << (int)ri.Value; break;
                                        case Code.Shr:
                                        case Code.Shr_Un:
                                            value = li.Value >> (int)ri.Value;
                                            break;
                                    }

                                    Push(state, ok ? new EvalValue.Int(value) : new EvalValue.Unknown("arithmetic on constants"));
                                }
                                else
                                {
                                    Push(state, new EvalValue.Unknown("arithmetic result"));
                                }

                                break;
                            }
                            case Code.Neg:
                            case Code.Not:
                            {
                                var value = Pop(state);
                                Push(state, value is EvalValue.Int iv
                                    ? new EvalValue.Int(code == Code.Neg ? -iv.Value : ~iv.Value)
                                    : new EvalValue.Unknown("unary arithmetic result"));
                                break;
                            }
                            case Code.Ceq:
                            case Code.Cgt:
                            case Code.Cgt_Un:
                            case Code.Clt:
                            case Code.Clt_Un:
                            {
                                var right = Pop(state);
                                var left = Pop(state);
                                if (left is EvalValue.Int li && right is EvalValue.Int ri)
                                {
                                    bool comparison = code switch
                                    {
                                        Code.Ceq => li.Value == ri.Value,
                                        Code.Cgt or Code.Cgt_Un => li.Value > ri.Value,
                                        _ => li.Value < ri.Value,
                                    };
                                    Push(state, new EvalValue.Int(comparison ? 1 : 0));
                                }
                                else
                                {
                                    Push(state, new EvalValue.Unknown("comparison result"));
                                }

                                break;
                            }
                            case Code.Newobj:
                            {
                                if (ins.Operand is MethodReference ctor)
                                {
                                    var ctorArgs = PopArguments(state, ctor.Parameters.Count, includeThis: false, out _);
                                    Push(state, EvaluateNewobj(state, ctor, ctorArgs, frame));
                                }
                                else
                                {
                                    Push(state, new EvalValue.Unknown("unsupported newobj"));
                                }

                                break;
                            }
                            case Code.Call:
                            case Code.Callvirt:
                            {
                                if (ins.Operand is not MethodReference called)
                                {
                                    break;
                                }

                                var element = called is GenericInstanceMethod gim ? gim.ElementMethod : called;
                                // Capture patch call sites before arguments are popped.
                                if (frame.CollectSites &&
                                    IsPatchApiCall(element, out var apiName) &&
                                    frame.Method is not null &&
                                    frame.RecordedOffsets is not null)
                                {
                                    var site = CapturePatchSite(frame, state, element, apiName, ins.Offset);
                                    if (site is not null && frame.RecordedOffsets.Add(ins.Offset))
                                    {
                                        AddSite(frame.Method, site);
                                    }
                                }

                                var callArgs = PopArguments(state, element.Parameters.Count, element.HasThis, out var thisValue);
                                var resultValue = EvaluateCall(state, element, called, callArgs, thisValue, frame);
                                if (element.ReturnType.FullName != "System.Void")
                                {
                                    Push(state, resultValue);
                                }

                                break;
                            }
                            case Code.Ret:
                                terminated = true;
                                if (frame.Method!.ReturnType.FullName == "System.Void")
                                {
                                    returnValues.Add(null);
                                }
                                else
                                {
                                    returnValues.Add(Pop(state));
                                }

                                exitStates.Add(state);
                                break;
                            case Code.Br:
                            case Code.Br_S:
                            {
                                terminated = true;
                                if (ins.Operand is Instruction branchTarget &&
                                    indexByInstruction.TryGetValue(branchTarget, out int targetIndex))
                                {
                                    Propagate(blockIndex, blockIndexByStart[targetIndex], state);
                                }

                                break;
                            }
                            case Code.Leave:
                            case Code.Leave_S:
                            {
                                terminated = true;
                                if (ins.Operand is Instruction leaveTarget &&
                                    indexByInstruction.TryGetValue(leaveTarget, out int leaveIndex))
                                {
                                    var cleared = state.Clone();
                                    cleared.Stack = [];
                                    Propagate(blockIndex, blockIndexByStart[leaveIndex], cleared);
                                }

                                break;
                            }
                            case Code.Brtrue:
                            case Code.Brtrue_S:
                            case Code.Brfalse:
                            case Code.Brfalse_S:
                            {
                                terminated = true;
                                var condition = Pop(state);
                                bool? truth = EvaluateTruth(condition);
                                bool branchOnTrue = code is Code.Brtrue or Code.Brtrue_S;
                                bool lazyCachedDelegate = truth is null &&
                                    IsLazyStaticInitializationBranch(instructions, indexByInstruction, instructionIndex, ins);
                                if (lazyCachedDelegate)
                                {
                                    // Compiler caching pattern: ldsfld cache; dup; brtrue L; pop; ... newobj; dup; stsfld cache; L:
                                    // Take the initializer path; it produces the same cached value as the non-null path.
                                    truth = !branchOnTrue;
                                }

                                if (ins.Operand is Instruction condTarget &&
                                    indexByInstruction.TryGetValue(condTarget, out int condIndex))
                                {
                                    if (truth is null || truth.Value == branchOnTrue)
                                    {
                                        Propagate(blockIndex, blockIndexByStart[condIndex], state);
                                    }
                                }

                                if (truth is null || truth.Value != branchOnTrue)
                                {
                                    if (instructionIndex + 1 < instructions.Count)
                                    {
                                        Propagate(blockIndex, blockIndexByStart[instructionIndex + 1], state);
                                    }
                                }

                                break;
                            }
                            case Code.Beq:
                            case Code.Beq_S:
                            case Code.Bne_Un:
                            case Code.Bne_Un_S:
                            case Code.Bge:
                            case Code.Bge_S:
                            case Code.Bge_Un:
                            case Code.Bge_Un_S:
                            case Code.Bgt:
                            case Code.Bgt_S:
                            case Code.Bgt_Un:
                            case Code.Bgt_Un_S:
                            case Code.Ble:
                            case Code.Ble_S:
                            case Code.Ble_Un:
                            case Code.Ble_Un_S:
                            case Code.Blt:
                            case Code.Blt_S:
                            case Code.Blt_Un:
                            case Code.Blt_Un_S:
                            {
                                terminated = true;
                                var right = Pop(state);
                                var left = Pop(state);
                                bool? taken = EvaluateBranch(code, left, right);
                                if (ins.Operand is Instruction cmpTarget &&
                                    indexByInstruction.TryGetValue(cmpTarget, out int cmpIndex))
                                {
                                    if (taken is null || taken.Value)
                                    {
                                        Propagate(blockIndex, blockIndexByStart[cmpIndex], state);
                                    }
                                }

                                if (taken is null || !taken.Value)
                                {
                                    if (instructionIndex + 1 < instructions.Count)
                                    {
                                        Propagate(blockIndex, blockIndexByStart[instructionIndex + 1], state);
                                    }
                                }

                                break;
                            }
                            case Code.Switch:
                            {
                                terminated = true;
                                var value = Pop(state);
                                var targets = ins.Operand as Instruction[] ?? [];
                                bool precise = value is EvalValue.Int iv;
                                if (precise && value is EvalValue.Int switchValue)
                                {
                                    if (switchValue.Value >= 0 && switchValue.Value < targets.Length)
                                    {
                                        var targetInstruction = targets[(int)switchValue.Value];
                                        if (indexByInstruction.TryGetValue(targetInstruction, out int targetIdx))
                                        {
                                            Propagate(blockIndex, blockIndexByStart[targetIdx], state);
                                        }
                                    }
                                    else if (instructionIndex + 1 < instructions.Count)
                                    {
                                        Propagate(blockIndex, blockIndexByStart[instructionIndex + 1], state);
                                    }
                                }
                                else
                                {
                                    foreach (var targetInstruction in targets)
                                    {
                                        if (indexByInstruction.TryGetValue(targetInstruction, out int targetIdx))
                                        {
                                            Propagate(blockIndex, blockIndexByStart[targetIdx], state);
                                        }
                                    }

                                    if (instructionIndex + 1 < instructions.Count)
                                    {
                                        Propagate(blockIndex, blockIndexByStart[instructionIndex + 1], state);
                                    }
                                }

                                break;
                            }
                            case Code.Throw:
                            case Code.Rethrow:
                                terminated = true;
                                if (code == Code.Throw)
                                {
                                    Pop(state);
                                }

                                break;
                            case Code.Endfinally:
                            case Code.Endfilter:
                                terminated = true;
                                if (code == Code.Endfilter)
                                {
                                    Pop(state);
                                }

                                break;
                            case Code.Jmp:
                                terminated = true;
                                break;
                            default:
                                ApplyUnknownStackEffect(state, ins);
                                break;
                        }
                    }

                    if (!terminated)
                    {
                        if (instructionIndexAfter(block) is int nextIndex && blockIndexByStart.TryGetValue(nextIndex, out int fallthroughBlock))
                        {
                            Propagate(blockIndex, fallthroughBlock, state);
                        }
                    }
                }

                if (exitStates.Count == 0)
                {
                    result.Error = "method has no statically reachable return";
                    return result;
                }

                EvalState? mergedExit = exitStates[0];
                for (int i = 1; i < exitStates.Count; i++)
                {
                    mergedExit = JoinStates(mergedExit!, exitStates[i]);
                }

                result.Success = true;
                result.ExitState = mergedExit;
                result.StaticStores = mergedExit?.StaticStores ?? new Dictionary<string, EvalValue>(StringComparer.Ordinal);
                result.InstanceStores = mergedExit?.InstanceStores ?? new Dictionary<string, EvalValue>(StringComparer.Ordinal);
                if (method.ReturnType.FullName != "System.Void")
                {
                    EvalValue? mergedReturn = returnValues[0];
                    for (int i = 1; i < returnValues.Count; i++)
                    {
                        mergedReturn = mergedReturn is null || returnValues[i] is null
                            ? new EvalValue.Unknown("no return value")
                            : JoinValues(mergedReturn, returnValues[i]!);
                    }

                    result.ReturnValue = mergedReturn ?? new EvalValue.Unknown("no return value");
                }

                return result;

                int? instructionIndexAfter(List<int> blockIndices)
                {
                    if (blockIndices.Count == 0)
                    {
                        return null;
                    }

                    int next = blockIndices[^1] + 1;
                    return next < instructions.Count ? next : null;
                }
            }
            finally
            {
                _activeFolds.Remove(method);
            }
        }

        private static EvalValue ReadAddress(EvalState state, Frame frame, EvalValue address) => address switch
        {
            EvalValue.LocalAddress localAddress when localAddress.Index >= 0 && localAddress.Index < state.Locals.Length =>
                state.Locals[localAddress.Index],
            EvalValue.ArgAddress argumentAddress when argumentAddress.Slot >= 0 && argumentAddress.Slot < frame.Args.Length =>
                frame.Args[argumentAddress.Slot],
            _ => new EvalValue.Unknown("address value is not statically known"),
        };

        private static void WriteAddress(EvalState state, EvalValue address, EvalValue value)
        {
            if (address is EvalValue.LocalAddress localAddress &&
                localAddress.Index >= 0 && localAddress.Index < state.Locals.Length)
            {
                state.Locals[localAddress.Index] = value;
            }
        }

        private static EvalValue DefaultValue(TypeReference? type)
        {
            if (type is null)
            {
                return new EvalValue.Unknown("default value");
            }

            string fullName = type.FullName;
            if (fullName.StartsWith("System.Nullable`1", StringComparison.Ordinal) ||
                fullName is "System.String" or "System.Object" ||
                type is ArrayType)
            {
                return new EvalValue.Null();
            }

            return new EvalValue.Unknown($"default value of '{fullName}'");
        }

        private static bool IsLazyStaticInitializationBranch(
            IList<Instruction> instructions,
            Dictionary<Instruction, int> indexByInstruction,
            int branchIndex,
            Instruction branch)
        {
            if (branchIndex < 2 || branch.Operand is not Instruction target ||
                !indexByInstruction.TryGetValue(target, out int targetIndex) || targetIndex <= 0)
            {
                return false;
            }

            if (instructions[branchIndex - 1].OpCode.Code != Code.Dup ||
                instructions[branchIndex - 2].OpCode.Code != Code.Ldsfld ||
                instructions[branchIndex - 2].Operand is not FieldReference loadedField)
            {
                return false;
            }

            var store = instructions[targetIndex - 1];
            return store.OpCode.Code == Code.Stsfld &&
                   store.Operand is FieldReference storedField &&
                   string.Equals(storedField.FullName, loadedField.FullName, StringComparison.Ordinal);
        }

        private static bool? EvaluateBranch(Code code, EvalValue left, EvalValue right)
        {
            // Returns null when the comparison is not statically known.
            if (left is EvalValue.Int li && right is EvalValue.Int ri)
            {
                switch (code)
                {
                    case Code.Beq:
                    case Code.Beq_S:
                        return li.Value == ri.Value;
                    case Code.Bne_Un:
                    case Code.Bne_Un_S:
                        return li.Value != ri.Value;
                    case Code.Bge:
                    case Code.Bge_S:
                    case Code.Bge_Un:
                    case Code.Bge_Un_S:
                        return li.Value >= ri.Value;
                    case Code.Bgt:
                    case Code.Bgt_S:
                    case Code.Bgt_Un:
                    case Code.Bgt_Un_S:
                        return li.Value > ri.Value;
                    case Code.Ble:
                    case Code.Ble_S:
                    case Code.Ble_Un:
                    case Code.Ble_Un_S:
                        return li.Value <= ri.Value;
                    case Code.Blt:
                    case Code.Blt_S:
                    case Code.Blt_Un:
                    case Code.Blt_Un_S:
                        return li.Value < ri.Value;
                    default:
                        return null;
                }
            }

            if (left is EvalValue.Str ls && right is EvalValue.Str rs)
            {
                bool equal = string.Equals(ls.Value, rs.Value, StringComparison.Ordinal);
                switch (code)
                {
                    case Code.Beq:
                    case Code.Beq_S:
                        return equal;
                    case Code.Bne_Un:
                    case Code.Bne_Un_S:
                        return !equal;
                    default:
                        return null;
                }
            }

            if (left is EvalValue.Null || right is EvalValue.Null)
            {
                bool bothNull = left is EvalValue.Null && right is EvalValue.Null;
                switch (code)
                {
                    case Code.Beq:
                    case Code.Beq_S:
                        return bothNull;
                    case Code.Bne_Un:
                    case Code.Bne_Un_S:
                        return !bothNull;
                    default:
                        return null;
                }
            }

            return null;
        }

        private static bool? EvaluateTruth(EvalValue value) => value switch
        {
            EvalValue.Int i => i.Value != 0,
            EvalValue.Null => false,
            EvalValue.Str => true,
            EvalValue.Target => true,
            EvalValue.MethodHandle => true,
            EvalValue.TypeRef => true,
            EvalValue.TypeHandle => true,
            EvalValue.This => true,
            EvalValue.DelegateMethod => true,
            _ => null,
        };

        private void ApplyUnknownStackEffect(EvalState state, Instruction ins)
        {
            int popCount = ins.OpCode.StackBehaviourPop switch
            {
                StackBehaviour.Pop0 => 0,
                StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
                StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8
                    or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1
                    or StackBehaviour.Popref_popi => 2,
                StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8
                    or StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8
                    or StackBehaviour.Popref_popi_popref => 3,
                _ => 0,
            };
            for (int i = 0; i < popCount; i++)
            {
                Pop(state);
            }

            int pushCount = ins.OpCode.StackBehaviourPush switch
            {
                StackBehaviour.Push0 => 0,
                StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushref or StackBehaviour.Pushi8 or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 => 1,
                StackBehaviour.Push1_push1 => 2,
                _ => 0,
            };
            for (int i = 0; i < pushCount; i++)
            {
                Push(state, new EvalValue.Unknown("value of " + ins.OpCode.Name));
            }
        }

        private static EvalValue GetArg(Frame frame, int index) =>
            index >= 0 && index < frame.Args.Length ? frame.Args[index] : new EvalValue.Unknown("argument");

        private static EvalValue GetLocal(EvalState state, int index) =>
            index >= 0 && index < state.Locals.Length ? state.Locals[index] : new EvalValue.Unknown("local");

        private static void SetLocal(EvalState state, int index, EvalValue value)
        {
            if (index >= 0 && index < state.Locals.Length)
            {
                state.Locals[index] = value;
            }
        }

        private static EvalValue Pop(EvalState state)
        {
            if (state.Stack.Count == 0)
            {
                return new EvalValue.Unknown("stack underflow");
            }

            var value = state.Stack[^1];
            state.Stack.RemoveAt(state.Stack.Count - 1);
            return value;
        }

        private static void Push(EvalState state, EvalValue value) => state.Stack.Add(value);

        private List<EvalValue> PopArguments(EvalState state, int parameterCount, bool includeThis, out EvalValue thisValue)
        {
            thisValue = new EvalValue.Unknown("no receiver");
            var values = new EvalValue[parameterCount];
            for (int i = parameterCount - 1; i >= 0; i--)
            {
                values[i] = Pop(state);
            }

            if (includeThis)
            {
                thisValue = Pop(state);
            }

            return [.. values];
        }

        private static EvalState JoinStates(EvalState a, EvalState b)
        {
            var result = new EvalState();
            result.Stack = JoinStacks(a.Stack, b.Stack);
            int localCount = Math.Max(a.Locals.Length, b.Locals.Length);
            result.Locals = new EvalValue[localCount];
            for (int i = 0; i < localCount; i++)
            {
                var va = i < a.Locals.Length ? a.Locals[i] : new EvalValue.Unknown("uninitialized local");
                var vb = i < b.Locals.Length ? b.Locals[i] : new EvalValue.Unknown("uninitialized local");
                result.Locals[i] = JoinValues(va, vb);
            }

            foreach (var cell in a.Cells)
            {
                if (b.Cells.TryGetValue(cell.Key, out var other))
                {
                    var joined = JoinCells(cell.Value, other);
                    if (joined is not null)
                    {
                        result.Cells[cell.Key] = joined;
                    }
                }
            }

            var storeKeys = new HashSet<string>(a.StaticStores.Keys, StringComparer.Ordinal);
            storeKeys.UnionWith(b.StaticStores.Keys);
            foreach (var key in storeKeys)
            {
                if (a.StaticStores.TryGetValue(key, out var va) && b.StaticStores.TryGetValue(key, out var vb))
                {
                    result.StaticStores[key] = JoinValues(va, vb);
                }
                else
                {
                    result.StaticStores[key] = new EvalValue.Unknown("static field differs across branches");
                }
            }

            var instanceStoreKeys = new HashSet<string>(a.InstanceStores.Keys, StringComparer.Ordinal);
            instanceStoreKeys.UnionWith(b.InstanceStores.Keys);
            foreach (var key in instanceStoreKeys)
            {
                if (a.InstanceStores.TryGetValue(key, out var va) && b.InstanceStores.TryGetValue(key, out var vb))
                {
                    result.InstanceStores[key] = JoinValues(va, vb);
                }
                else
                {
                    result.InstanceStores[key] = new EvalValue.Unknown("instance field differs across branches");
                }
            }

            return result;
        }

        private static List<EvalValue> JoinStacks(List<EvalValue> a, List<EvalValue> b)
        {
            int length = Math.Max(a.Count, b.Count);
            var result = new List<EvalValue>(length);
            for (int offset = 1; offset <= length; offset++)
            {
                int ia = a.Count - offset;
                int ib = b.Count - offset;
                EvalValue va = ia >= 0 ? a[ia] : new EvalValue.Unknown("stack value from another branch");
                EvalValue vb = ib >= 0 ? b[ib] : new EvalValue.Unknown("stack value from another branch");
                result.Add(JoinValues(va, vb));
            }

            result.Reverse();
            return result;
        }

        private static EvalValue JoinValues(EvalValue a, EvalValue b) =>
            ValueOps.Equals(a, b) ? a : new EvalValue.Unknown("value differs across branches");

        private static CellState? JoinCells(CellState a, CellState b)
        {
            if (a is HarmonyMethodCell ha && b is HarmonyMethodCell hb)
            {
                if (ValueOps.SpecEquals(ha.Spec, hb.Spec))
                {
                    return new HarmonyMethodCell { Spec = ha.Spec.Clone() };
                }

                return new HarmonyMethodCell
                {
                    Spec = new HarmonyMethodSpec
                    {
                        Error = ha.Spec.Error ?? hb.Spec.Error ?? "HarmonyMethod value differs across branches",
                    },
                };
            }

            if (a is ArrayCell aa && b is ArrayCell ab && string.Equals(aa.ElementType, ab.ElementType, StringComparison.Ordinal))
            {
                var merged = new ArrayCell
                {
                    ElementType = aa.ElementType,
                    Length = aa.Length == ab.Length ? aa.Length : null,
                    UnknownContents = aa.UnknownContents || ab.UnknownContents || aa.Length != ab.Length,
                };
                if (!merged.UnknownContents)
                {
                    var keys = new HashSet<int>(aa.Items.Keys);
                    keys.UnionWith(ab.Items.Keys);
                    foreach (int key in keys)
                    {
                        if (aa.Items.TryGetValue(key, out var va) && ab.Items.TryGetValue(key, out var vb))
                        {
                            var joined = JoinValues(va, vb);
                            if (joined is EvalValue.Unknown)
                            {
                                merged.UnknownContents = true;
                                break;
                            }

                            merged.Items[key] = joined;
                        }
                        else
                        {
                            merged.UnknownContents = true;
                            break;
                        }
                    }
                }

                return merged;
            }

            if (a is CollectionCell ca && b is CollectionCell cb &&
                string.Equals(ca.ElementType, cb.ElementType, StringComparison.Ordinal) &&
                !ca.UnknownContents && !cb.UnknownContents && ca.Items.Count == cb.Items.Count)
            {
                var merged = new CollectionCell { ElementType = ca.ElementType };
                for (int i = 0; i < ca.Items.Count; i++)
                {
                    var joined = JoinValues(ca.Items[i], cb.Items[i]);
                    if (joined is EvalValue.Unknown)
                    {
                        merged.UnknownContents = true;
                        break;
                    }

                    merged.Items.Add(joined);
                }

                return merged;
            }

            if (a is ProcessorCell pa && b is ProcessorCell pb)
            {
                if (ValueOps.Equals(pa.Target, pb.Target) && pa.Patches.Count == pb.Patches.Count)
                {
                    bool same = true;
                    for (int i = 0; i < pa.Patches.Count; i++)
                    {
                        if (!string.Equals(pa.Patches[i].Kind, pb.Patches[i].Kind, StringComparison.Ordinal) ||
                            !ValueOps.SpecEquals(pa.Patches[i].Spec, pb.Patches[i].Spec))
                        {
                            same = false;
                            break;
                        }
                    }

                    if (same)
                    {
                        return pa.Clone();
                    }
                }

                return null;
            }

            return null;
        }

        // --------------------------------------------------------------------------------------------------
        // Values: fields, arrays, typeof/ldtoken
        // --------------------------------------------------------------------------------------------------

        private static string StaticFieldKey(FieldReference field) =>
            (field.DeclaringType?.FullName ?? "") + "::" + field.Name;

        private EvalValue EvaluateLdtoken(object? operand, Frame frame)
        {
            switch (operand)
            {
                case TypeReference typeReference:
                {
                    var evalType = ToEvalType(typeReference, frame.GenericMap);
                    return evalType is null
                        ? new EvalValue.Unknown($"type token '{typeReference.FullName}' could not be resolved (open generic parameter)")
                        : new EvalValue.TypeHandle(evalType);
                }
                case MethodReference methodReference:
                {
                    var methodRef = ToMethodRef(methodReference, frame.GenericMap);
                    return methodRef is null
                        ? new EvalValue.Unknown($"method token '{methodReference.FullName}' could not be resolved")
                        : new EvalValue.MethodHandle(methodRef);
                }
                default:
                    return new EvalValue.Unknown("unsupported ldtoken operand");
            }
        }

        public List<TargetSpec> EvaluateTargetsMethod(MethodDefinition method, out string? reason)
        {
            reason = null;
            var targets = new List<TargetSpec>();
            if (!method.HasBody)
            {
                reason = "method has no IL body";
                return targets;
            }

            if (!method.IsStatic)
            {
                reason = "TargetMethod/TargetMethods must be static";
                return targets;
            }

            if (method.Parameters.Count != 0)
            {
                reason = "TargetMethod/TargetMethods with parameters is not statically modelled";
                return targets;
            }

            var stateMachineType = GetIteratorStateMachineType(method);
            if (stateMachineType is not null)
            {
                var moveNext = stateMachineType.Methods.FirstOrDefault(m => m.Name == "MoveNext" && m.HasBody);
                if (moveNext is null)
                {
                    reason = $"iterator state machine '{stateMachineType.FullName}' has no MoveNext body";
                    return targets;
                }

                var moveNextArgs = moveNext.HasThis
                    ? new EvalValue[] { new EvalValue.This(new EvalTypeRef(stateMachineType.FullName, _assemblyName)) }
                    : Array.Empty<EvalValue>();
                var iteratorFold = FoldMethod(moveNext, moveNextArgs, genericMap: null, collectSites: false, depth: 0, recordedOffsets: null);
                if (!iteratorFold.Success)
                {
                    reason = "iterator MoveNext could not be statically evaluated: " + iteratorFold.Error;
                    return targets;
                }

                foreach (var yielded in iteratorFold.YieldedValues)
                {
                    if (!ExtractTargetsFromValue(yielded, iteratorFold.ExitState, targets, ref reason, depth: 0))
                    {
                        break;
                    }
                }

                if (targets.Count == 0 && reason is null)
                {
                    reason = "TargetMethods iterator yielded no statically known MethodBase";
                }

                return targets;
            }

            var fold = FoldMethod(method, Array.Empty<EvalValue>(), genericMap: null, collectSites: false, depth: 0, recordedOffsets: null);
            if (!fold.Success)
            {
                reason = "TargetMethod could not be statically evaluated: " + fold.Error;
                return targets;
            }

            ExtractTargetsFromValue(fold.ReturnValue, fold.ExitState, targets, ref reason, depth: 0);
            if (targets.Count == 0 && reason is null)
            {
                reason = "TargetMethod returned no statically known MethodBase";
            }

            return targets;
        }

        public bool? EvaluatePrepareMethod(MethodDefinition method)
        {
            if (!method.IsStatic || !method.HasBody || method.Parameters.Count != 0 ||
                method.ReturnType.FullName != "System.Boolean")
            {
                return null;
            }

            var fold = FoldMethod(method, Array.Empty<EvalValue>(), genericMap: null, collectSites: false, depth: 0, recordedOffsets: null);
            return fold.Success && fold.ReturnValue is EvalValue.Int value ? value.Value != 0 : null;
        }

        private TypeDefinition? GetIteratorStateMachineType(MethodDefinition method)
        {
            foreach (var attribute in method.CustomAttributes)
            {
                if (attribute.AttributeType.FullName != "System.Runtime.CompilerServices.IteratorStateMachineAttribute" ||
                    attribute.ConstructorArguments.Count == 0)
                {
                    continue;
                }

                if (attribute.ConstructorArguments[0].Value is TypeReference stateMachineRef)
                {
                    if (stateMachineRef is TypeDefinition definition)
                    {
                        return definition;
                    }

                    var resolved = FindTypeInModule(_module, stateMachineRef.FullName);
                    if (resolved is not null)
                    {
                        return resolved;
                    }
                }
            }

            // Fallback: C# names the nested iterator type "<MethodName>d__N".
            string prefix = "<" + method.Name + ">";
            foreach (var nested in method.DeclaringType.NestedTypes)
            {
                if (nested.Name.StartsWith(prefix, StringComparison.Ordinal) && nested.Methods.Any(m => m.Name == "MoveNext"))
                {
                    return nested;
                }
            }

            return null;
        }

        private bool ExtractTargetsFromValue(EvalValue? value, EvalState? state, List<TargetSpec> targets, ref string? reason, int depth)
        {
            if (depth > 8)
            {
                reason = "target collection nesting is too deep";
                return false;
            }

            switch (value)
            {
                case EvalValue.Target target:
                    if (!targets.Any(existing => ValueOps.TargetEquals(existing, target.Spec)))
                    {
                        targets.Add(target.Spec);
                    }

                    return true;

                case EvalValue.MethodHandle handle:
                {
                    var spec = TargetFromMethodRef(handle.Method);
                    if (!targets.Any(existing => ValueOps.TargetEquals(existing, spec)))
                    {
                        targets.Add(spec);
                    }

                    return true;
                }

                case EvalValue.Null:
                    return true;

                case EvalValue.Cell cellRef when state is not null && state.Cells.TryGetValue(cellRef.Id, out var cell):
                {
                    var items = new List<EvalValue>();
                    if (cell is ArrayCell { UnknownContents: false, Length: not null } array)
                    {
                        for (int i = 0; i < array.Length.Value; i++)
                        {
                            if (!array.Items.TryGetValue(i, out var item))
                            {
                                reason = $"target array element {i} is not statically known";
                                return false;
                            }

                            items.Add(item);
                        }
                    }
                    else if (cell is CollectionCell { UnknownContents: false } collection)
                    {
                        items.AddRange(collection.Items);
                    }
                    else
                    {
                        reason = "returned target collection contents are not statically known";
                        return false;
                    }

                    foreach (var item in items)
                    {
                        if (!ExtractTargetsFromValue(item, state, targets, ref reason, depth + 1))
                        {
                            return false;
                        }
                    }

                    return true;
                }

                case EvalValue.Unknown unknown:
                    reason = unknown.Reason;
                    return false;

                default:
                    reason = "return value is not a statically known MethodBase or method collection";
                    return false;
            }
        }

        private MethodRefSpec? ToMethodRef(MethodReference method, IReadOnlyDictionary<string, EvalTypeRef>? genericMap)
        {
            var declaring = method.DeclaringType;
            if (declaring is null)
            {
                return null;
            }

            var elementDeclaring = declaring is GenericInstanceType git ? git.ElementType : declaring;
            var declaringType = ToEvalType(elementDeclaring, genericMap);
            if (declaringType is null)
            {
                return null;
            }

            var parameterTypes = new List<string>(method.Parameters.Count);
            foreach (var parameter in method.Parameters)
            {
                var parameterType = ToEvalType(parameter.ParameterType, genericMap);
                if (parameterType is null)
                {
                    return null;
                }

                parameterTypes.Add(parameterType.Name);
            }

            return new MethodRefSpec(
                declaringType.Name,
                declaringType.Assembly,
                method.Name,
                parameterTypes,
                !method.HasThis,
                method.Name is ".ctor" or ".cctor");
        }

        private EvalValue LoadStaticField(FieldReference fieldReference, Frame frame)
        {
            var fieldType = fieldReference.FieldType?.FullName;
            if (fieldType == "HarmonyLib.Harmony")
            {
                // Receiver identity only supplies the owner ID when it is a literal; a field receiver is valid
                // for patching even when the ID is not statically known.
                return new EvalValue.Harmony(null);
            }

            if (!TryResolveField(fieldReference, out var field))
            {
                return new EvalValue.Unknown($"static field '{fieldReference.DeclaringType?.FullName}::{fieldReference.Name}' is not defined in this assembly");
            }

            string key = field.FullName;
            if (_staticFieldCache.TryGetValue(key, out var cached))
            {
                return MaterializeStaticValue(cached);
            }

            if (_staticFieldsInProgress.Contains(key))
            {
                return new EvalValue.Unknown($"static field '{field.Name}' has a circular initializer");
            }

            _staticFieldsInProgress.Add(key);
            try
            {
                EvalValue value;
                bool eligible = field.IsInitOnly || CountStaticStores(field) <= 1;
                string storeKey = StaticFieldKey(fieldReference);
                if (eligible && TryGetCctorStores(field.DeclaringType, out var stores) &&
                    stores.TryGetValue(storeKey, out var stored))
                {
                    value = stored;
                }
                else
                {
                    value = new EvalValue.Unknown($"static field '{field.DeclaringType.FullName}::{field.Name}' is not initialized with a statically known value");
                }

                if (value is not EvalValue.Cell)
                {
                    _staticFieldCache[key] = value;
                }

                return MaterializeStaticValue(value);
            }
            finally
            {
                _staticFieldsInProgress.Remove(key);
            }
        }

        private static EvalValue MaterializeStaticValue(EvalValue value) =>
            value is EvalValue.Cell
                ? new EvalValue.Unknown("static field is initialized with an object allocated in the static constructor")
                : value;

        private bool TryResolveField(FieldReference reference, out FieldDefinition field)
        {
            field = null!;
            TypeReference declaring = reference.DeclaringType;
            while (declaring is TypeSpecification specification)
            {
                declaring = specification.ElementType;
            }

            TypeDefinition? type = declaring switch
            {
                TypeDefinition definition when definition.Module == _module => definition,
                _ => FindType(declaring.FullName),
            };
            if (type is null)
            {
                return false;
            }

            foreach (var candidate in type.Fields)
            {
                if (candidate.Name == reference.Name)
                {
                    field = candidate;
                    return true;
                }
            }

            return false;
        }

        private readonly Dictionary<FieldDefinition, int> _staticStoreCounts = [];

        private int CountStaticStores(FieldDefinition field)
        {
            if (_staticStoreCounts.TryGetValue(field, out int count))
            {
                return count;
            }

            count = 0;
            foreach (var type in EnumerateTypes(_module))
            {
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    foreach (var ins in method.Body.Instructions)
                    {
                        if (ins.OpCode.Code == Code.Stsfld &&
                            ins.Operand is FieldReference reference &&
                            reference.Name == field.Name &&
                            string.Equals(reference.DeclaringType?.FullName, field.DeclaringType.FullName, StringComparison.Ordinal))
                        {
                            count++;
                        }
                    }
                }
            }

            _staticStoreCounts[field] = count;
            return count;
        }

        private bool TryGetCctorStores(TypeDefinition type, out Dictionary<string, EvalValue> stores)
        {
            if (_cctorCache.TryGetValue(type, out var cached))
            {
                stores = cached;
                return stores.Count > 0;
            }

            if (_cctorInProgress.Contains(type))
            {
                stores = [];
                return false;
            }

            var cctor = type.Methods.FirstOrDefault(m => m.IsConstructor && m.IsStatic && m.HasBody);
            if (cctor is null)
            {
                _cctorCache[type] = [];
                stores = [];
                return false;
            }

            _cctorInProgress.Add(type);
            try
            {
                var emptyArgs = Array.Empty<EvalValue>();
                var fold = FoldMethod(cctor, emptyArgs, genericMap: null, collectSites: false, depth: 1, recordedOffsets: null);
                stores = fold.Success
                    ? new Dictionary<string, EvalValue>(fold.StaticStores, StringComparer.Ordinal)
                    : [];
                _cctorCache[type] = stores;
                return stores.Count > 0;
            }
            finally
            {
                _cctorInProgress.Remove(type);
            }
        }

        private EvalValue ReadInstanceField(EvalState state, EvalValue target, FieldReference? field)
        {
            if (field is null)
            {
                return new EvalValue.Unknown("unsupported ldfld");
            }

            if (field.DeclaringType?.FullName == "HarmonyLib.HarmonyMethod" &&
                target is EvalValue.Cell cellRef &&
                state.Cells.TryGetValue(cellRef.Id, out var cell) &&
                cell is HarmonyMethodCell hm)
            {
                return field.Name switch
                {
                    "priority" => hm.Spec.PriorityValue,
                    "before" => hm.Spec.BeforeValue,
                    "after" => hm.Spec.AfterValue,
                    _ => new EvalValue.Unknown($"HarmonyMethod field '{field.Name}' is not tracked"),
                };
            }

            if (target is EvalValue.This thisValue &&
                TryResolveField(field, out var fieldDefinition) &&
                IsSameOrDerivedFrom(thisValue.Type.Name, fieldDefinition.DeclaringType.FullName) &&
                TryGetInstanceFieldValue(fieldDefinition, out var initializedValue))
            {
                return initializedValue;
            }

            return new EvalValue.Unknown($"field '{field.DeclaringType?.FullName}::{field.Name}' is not statically known");
        }

        private readonly Dictionary<string, EvalValue> _instanceFieldCache = new(StringComparer.Ordinal);
        private readonly HashSet<string> _instanceFieldInProgress = new(StringComparer.Ordinal);

        private bool TryGetInstanceFieldValue(FieldDefinition field, out EvalValue value)
        {
            string key = field.FullName;
            if (_instanceFieldCache.TryGetValue(key, out var cached))
            {
                value = MaterializeStaticValue(cached);
                return true;
            }

            if (_instanceFieldInProgress.Contains(key))
            {
                value = new EvalValue.Unknown($"instance field '{field.Name}' has a circular initializer");
                return false;
            }

            _instanceFieldInProgress.Add(key);
            try
            {
                if (CountInstanceFieldStores(field) != 1)
                {
                    value = new EvalValue.Unknown($"instance field '{field.DeclaringType.FullName}::{field.Name}' is not initialized once in a constructor");
                    _instanceFieldCache[key] = value;
                    return true;
                }

                var ownerType = field.DeclaringType;
                MethodDefinition? initializerCtor = null;
                foreach (var method in ownerType.Methods)
                {
                    if (!method.HasBody || !method.IsConstructor || method.IsStatic)
                    {
                        continue;
                    }

                    foreach (var ins in method.Body.Instructions)
                    {
                        if (ins.OpCode.Code == Code.Stfld && ins.Operand is FieldReference reference &&
                            string.Equals(reference.FullName, field.FullName, StringComparison.Ordinal))
                        {
                            initializerCtor = method;
                            break;
                        }
                    }

                    if (initializerCtor is not null)
                    {
                        break;
                    }
                }

                if (initializerCtor is null)
                {
                    value = new EvalValue.Unknown($"instance field '{field.DeclaringType.FullName}::{field.Name}' is not initialized in a constructor");
                    _instanceFieldCache[key] = value;
                    return true;
                }

                var ctorArgs = new EvalValue[initializerCtor.Parameters.Count + 1];
                ctorArgs[0] = new EvalValue.This(new EvalTypeRef(ownerType.FullName, _assemblyName));
                for (int i = 1; i < ctorArgs.Length; i++)
                {
                    ctorArgs[i] = new EvalValue.Unknown($"constructor parameter '{initializerCtor.Parameters[i - 1].Name}'");
                }

                var fold = FoldMethod(initializerCtor, ctorArgs, genericMap: null, collectSites: false, depth: 2, recordedOffsets: null);
                if (fold.Success && fold.InstanceStores.TryGetValue(key, out var stored) && stored is not EvalValue.Cell)
                {
                    _instanceFieldCache[key] = stored;
                    value = stored;
                    return true;
                }

                value = new EvalValue.Unknown($"instance field '{field.DeclaringType.FullName}::{field.Name}' is not initialized with a statically known value");
                _instanceFieldCache[key] = value;
                return true;
            }
            finally
            {
                _instanceFieldInProgress.Remove(key);
            }
        }

        private int CountInstanceFieldStores(FieldDefinition field)
        {
            int count = 0;
            foreach (var type in EnumerateTypes(_module))
            {
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    foreach (var ins in method.Body.Instructions)
                    {
                        if (ins.OpCode.Code == Code.Stfld && ins.Operand is FieldReference reference &&
                            reference.Name == field.Name &&
                            string.Equals(reference.DeclaringType?.FullName, field.DeclaringType.FullName, StringComparison.Ordinal))
                        {
                            count++;
                        }
                    }
                }
            }

            return count;
        }

        private void WriteInstanceField(EvalState state, EvalValue target, FieldReference? field, EvalValue value)
        {
            if (field is null)
            {
                return;
            }

            if (field.DeclaringType?.FullName != "HarmonyLib.HarmonyMethod" ||
                target is not EvalValue.Cell cellRef ||
                !state.Cells.TryGetValue(cellRef.Id, out var cell) ||
                cell is not HarmonyMethodCell hm)
            {
                return;
            }

            switch (field.Name)
            {
                case "priority":
                    hm.Spec.PrioritySet = true;
                    hm.Spec.PriorityValue = value;
                    break;
                case "before":
                    hm.Spec.BeforeSet = true;
                    hm.Spec.BeforeValue = value;
                    break;
                case "after":
                    hm.Spec.AfterSet = true;
                    hm.Spec.AfterValue = value;
                    break;
                case "category":
                    if (value is EvalValue.Str category)
                    {
                        hm.Spec.Category = category.Value;
                    }

                    break;
                case "methodName":
                    if (value is EvalValue.Str methodName)
                    {
                        hm.Spec.PatchMethodName = methodName.Value;
                    }
                    else if (value is EvalValue.Null)
                    {
                        hm.Spec.PatchMethodName = null;
                    }
                    else
                    {
                        hm.Spec.Error ??= "HarmonyMethod.methodName is not a constant string";
                    }

                    break;
                case "declaringType":
                    if (value is EvalValue.TypeRef typeValue)
                    {
                        hm.Spec.PatchTypeName = typeValue.Type.Name;
                        hm.Spec.PatchTypeAssembly = typeValue.Type.Assembly;
                    }
                    else if (value is EvalValue.Null)
                    {
                        hm.Spec.PatchTypeName = null;
                        hm.Spec.PatchTypeAssembly = null;
                    }
                    else
                    {
                        hm.Spec.Error ??= "HarmonyMethod.declaringType is not a statically known type";
                    }

                    break;
                case "argumentTypes":
                {
                    if (!TryGetTypeArray(state, value, out var types, out bool isNull, out string? reason))
                    {
                        hm.Spec.Error ??= "HarmonyMethod.argumentTypes: " + reason;
                        break;
                    }

                    hm.Spec.PatchParameterTypes = isNull ? null : types!.Select(t => t.Name).ToList();
                    break;
                }
                case "method":
                    if (value is EvalValue.Null)
                    {
                        hm.Spec.PatchTypeName = null;
                        hm.Spec.PatchMethodName = null;
                        hm.Spec.PatchParameterTypes = null;
                    }
                    else if (TryBuildSpecFromMethodValue(value, out var methodSpec, out string? methodReason))
                    {
                        hm.Spec.PatchTypeName = methodSpec!.PatchTypeName;
                        hm.Spec.PatchTypeAssembly = methodSpec.PatchTypeAssembly;
                        hm.Spec.PatchMethodName = methodSpec.PatchMethodName;
                        hm.Spec.PatchParameterTypes = methodSpec.PatchParameterTypes;
                    }
                    else
                    {
                        hm.Spec.Error ??= "HarmonyMethod.method: " + methodReason;
                    }

                    break;
            }
        }

        private EvalValue ReadArrayElement(EvalState state, EvalValue arrayValue, EvalValue indexValue)
        {
            if (arrayValue is EvalValue.Cell cellRef &&
                state.Cells.TryGetValue(cellRef.Id, out var cell) &&
                cell is ArrayCell arrayCell &&
                !arrayCell.UnknownContents &&
                indexValue is EvalValue.Int index &&
                arrayCell.Items.TryGetValue((int)index.Value, out var item))
            {
                return item;
            }

            return new EvalValue.Unknown("array element is not statically known");
        }

        private static void WriteArrayElement(EvalState state, EvalValue arrayValue, EvalValue indexValue, EvalValue value)
        {
            if (arrayValue is not EvalValue.Cell cellRef ||
                !state.Cells.TryGetValue(cellRef.Id, out var cell) ||
                cell is not ArrayCell arrayCell)
            {
                return;
            }

            if (arrayCell.UnknownContents || indexValue is not EvalValue.Int index || index.Value < 0 || index.Value > 4096)
            {
                arrayCell.UnknownContents = true;
                return;
            }

            arrayCell.Items[(int)index.Value] = value;
        }

        // --------------------------------------------------------------------------------------------------
        // Calls
        // --------------------------------------------------------------------------------------------------

        private static bool IsPatchApiCall(MethodReference called, out string api)
        {
            api = "";
            string declaring = called.DeclaringType?.FullName ?? "";
            if (declaring == "HarmonyLib.Harmony")
            {
                if (called.Name == "Patch")
                {
                    api = "Patch";
                    return true;
                }

                if (called.Name == "ReversePatch")
                {
                    api = "ReversePatch";
                    return true;
                }
            }
            else if (declaring == "HarmonyLib.PatchProcessor" && called.Name == "Patch")
            {
                api = "PatchProcessor.Patch";
                return true;
            }

            return false;
        }

        private List<(Instruction Instruction, MethodReference Called, string Api)> FindPatchCalls(MethodDefinition method)
        {
            var result = new List<(Instruction, MethodReference, string)>();
            if (!method.HasBody)
            {
                return result;
            }

            foreach (var ins in method.Body.Instructions)
            {
                if (ins.OpCode.Code is not (Code.Call or Code.Callvirt))
                {
                    continue;
                }

                var called = ins.Operand switch
                {
                    GenericInstanceMethod generic => generic.ElementMethod,
                    MethodReference reference => reference,
                    _ => null,
                };
                if (called is not null && IsPatchApiCall(called, out var api))
                {
                    result.Add((ins, called, api));
                }
            }

            return result;
        }

        private EvaluatedSite? CapturePatchSite(Frame frame, EvalState state, MethodReference called, string api, int offset)
        {
            string declaring = called.DeclaringType?.FullName ?? "";
            if (declaring == "HarmonyLib.Harmony" && api == "Patch")
            {
                if (state.Stack.Count < 6)
                {
                    return Unresolved(frame, api, offset, "Harmony.Patch stack layout could not be statically analyzed");
                }

                var finalizer = state.Stack[^1];
                var transpiler = state.Stack[^2];
                var postfix = state.Stack[^3];
                var prefix = state.Stack[^4];
                var target = state.Stack[^5];
                var receiver = state.Stack[^6];
                return ResolveHarmonyPatchCall(frame, state, api, offset, receiver, target, prefix, postfix, transpiler, finalizer);
            }

            if (declaring == "HarmonyLib.Harmony" && api == "ReversePatch")
            {
                return Unresolved(frame, api, offset, "Harmony.ReversePatch is not supported offline (no reverse-patch IL copy)");
            }

            if (declaring == "HarmonyLib.PatchProcessor" && api == "PatchProcessor.Patch")
            {
                if (state.Stack.Count < 1)
                {
                    return Unresolved(frame, api, offset, "PatchProcessor.Patch receiver could not be statically analyzed");
                }

                var receiver = state.Stack[^1];
                if (receiver is not EvalValue.Cell cellRef ||
                    !state.Cells.TryGetValue(cellRef.Id, out var cell) ||
                    cell is not ProcessorCell processor)
                {
                    return Unresolved(frame, api, offset, ReceiverReason(receiver, "PatchProcessor"));
                }

                return ResolveProcessorPatchCall(frame, state, api, offset, processor);
            }

            return null;
        }

        private EvaluatedSite Unresolved(Frame frame, string api, int offset, string reason)
        {
            var site = new EvaluatedSite
            {
                CallerType = frame.Method!.DeclaringType.FullName,
                CallerMethod = frame.Method.Name,
                IlOffset = offset,
                Api = api,
                Resolved = false,
                Supported = false,
                Reason = reason,
            };
            return site;
        }

        private EvaluatedSite ResolveHarmonyPatchCall(
            Frame frame,
            EvalState state,
            string api,
            int offset,
            EvalValue receiver,
            EvalValue targetValue,
            EvalValue prefixValue,
            EvalValue postfixValue,
            EvalValue transpilerValue,
            EvalValue finalizerValue)
        {
            var callerType = frame.Method!.DeclaringType.FullName;
            var callerMethod = frame.Method.Name;

            List<TargetSpec> targetSpecs;
            bool haveTarget = TryGetTarget(state, targetValue, out var targetSpec, out string? targetReason);
            if (!haveTarget && frame.Method is not null &&
                TryGetTupleLoopResolutions(frame.Method, offset, out var tupleResolutions) && tupleResolutions.Count > 0)
            {
                var tuplePatches = new List<ResolvedDynamicPatch>();
                string? tupleFailure = null;
                string? tupleOwner = receiver is EvalValue.Harmony tupleHarmony ? tupleHarmony.Id : null;
                var tupleTargets = new List<TargetSpec>();
                foreach (var resolution in tupleResolutions)
                {
                    var site = MaterializeSite(frame, state, api, offset, tupleOwner, resolution.Target, resolution.Slots);
                    if (!site.Resolved)
                    {
                        tupleFailure ??= site.Reason;
                        continue;
                    }

                    tupleTargets.Add(resolution.Target);
                    tuplePatches.AddRange(site.Patches);
                }

                if (tuplePatches.Count > 0)
                {
                    string tupleDisplay = string.Join("; ", tupleTargets.Select(FormatTargetDisplay));
                    return new EvaluatedSite
                    {
                        CallerType = callerType,
                        CallerMethod = callerMethod,
                        IlOffset = offset,
                        Api = api,
                        Resolved = true,
                        Supported = tuplePatches.All(patch =>
                            patch.Info.PatchKind != PatchKind.Transpiler && patch.Method.IsStatic && !patch.Method.HasGenericParameters),
                        Reason = $"resolved statically to {tuplePatches.Count} patch entries over {tupleTargets.Count} tuple-loop target(s) on {tupleDisplay}",
                        OwnerId = tupleOwner,
                        Target = tupleDisplay,
                        Patches = tuplePatches,
                    };
                }

                return UnresolvedAt(callerType, callerMethod, api, offset, tupleFailure ?? "tuple loop patch targets could not be resolved");
            }

            if (haveTarget)
            {
                targetSpecs = [targetSpec!];
            }
            else if (frame.Method is not null && TryGetLoopTargets(frame.Method, offset, out var loopTargets))
            {
                targetSpecs = loopTargets;
            }
            else
            {
                return UnresolvedAt(callerType, callerMethod, api, offset, "target argument could not be statically resolved: " + targetReason);
            }

            var slotValues = new (string Kind, EvalValue Value)[]
            {
                ("prefix", prefixValue),
                ("postfix", postfixValue),
                ("transpiler", transpilerValue),
                ("finalizer", finalizerValue),
            };

            var resolvedSlots = new List<(string Kind, HarmonyMethodSpec Spec)>();
            foreach (var (kind, value) in slotValues)
            {
                var status = TryGetHarmonyMethod(state, value, out var spec, out string? reason);
                if (status == SlotStatus.Absent)
                {
                    continue;
                }

                if (status == SlotStatus.Unresolved)
                {
                    return UnresolvedAt(callerType, callerMethod, api, offset, $"{kind} argument could not be statically resolved: {reason}");
                }

                if (spec!.Error is not null)
                {
                    return UnresolvedAt(callerType, callerMethod, api, offset, $"{kind} HarmonyMethod could not be statically resolved: {spec.Error}");
                }

                resolvedSlots.Add((kind, spec));
            }

            if (resolvedSlots.Count == 0)
            {
                return UnresolvedAt(callerType, callerMethod, api, offset, "Harmony.Patch call supplies no prefix/postfix/transpiler/finalizer HarmonyMethod argument");
            }

            string? ownerId = receiver is EvalValue.Harmony harmonyValue ? harmonyValue.Id : null;
            if (targetSpecs.Count == 1)
            {
                return MaterializeSite(frame, state, api, offset, ownerId, targetSpecs[0], resolvedSlots);
            }

            // Multiple targets (for example an AccessTools.AllTypes()/GetAllSubclassTypes loop): one site
            // with one patch entry per concrete target type.
            var combinedPatches = new List<ResolvedDynamicPatch>();
            string? combineFailure = null;
            foreach (var candidateTarget in targetSpecs)
            {
                var site = MaterializeSite(frame, state, api, offset, ownerId, candidateTarget, resolvedSlots);
                if (!site.Resolved)
                {
                    combineFailure ??= site.Reason;
                    continue;
                }

                combinedPatches.AddRange(site.Patches);
            }

            if (combinedPatches.Count == 0)
            {
                return UnresolvedAt(callerType, callerMethod, api, offset, combineFailure ?? "no loop target patches were resolved");
            }

            bool fullySupported = combinedPatches.All(patch =>
                patch.Info.PatchKind != PatchKind.Transpiler && patch.Method.IsStatic && !patch.Method.HasGenericParameters);
            string targetDisplay = string.Join("; ", targetSpecs.Select(FormatTargetDisplay));
            return new EvaluatedSite
            {
                CallerType = callerType,
                CallerMethod = callerMethod,
                IlOffset = offset,
                Api = api,
                Resolved = true,
                Supported = fullySupported,
                Reason = $"resolved statically to {combinedPatches.Count} patch entry(ies) over {targetSpecs.Count} loop target(s) on {targetDisplay}",
                OwnerId = ownerId,
                Target = targetDisplay,
                Patches = combinedPatches,
            };
        }

        private EvaluatedSite ResolveProcessorPatchCall(Frame frame, EvalState state, string api, int offset, ProcessorCell processor)
        {
            var callerType = frame.Method!.DeclaringType.FullName;
            var callerMethod = frame.Method.Name;
            if (!TryGetTarget(state, processor.Target, out var targetSpec, out string? targetReason))
            {
                return UnresolvedAt(callerType, callerMethod, api, offset, "PatchProcessor target could not be statically resolved: " + targetReason);
            }

            if (processor.Patches.Count == 0)
            {
                return UnresolvedAt(callerType, callerMethod, api, offset, "PatchProcessor.Patch call adds no prefix/postfix/transpiler/finalizer");
            }

            var resolvedSlots = new List<(string Kind, HarmonyMethodSpec Spec)>();
            foreach (var (kind, spec) in processor.Patches)
            {
                if (spec.Error is not null)
                {
                    return UnresolvedAt(callerType, callerMethod, api, offset, $"{kind} HarmonyMethod could not be statically resolved: {spec.Error}");
                }

                resolvedSlots.Add((kind, spec));
            }

            return MaterializeSite(frame, state, api, offset, ownerId: null, targetSpec!, resolvedSlots);
        }

        private EvaluatedSite MaterializeSite(
            Frame frame,
            EvalState state,
            string api,
            int offset,
            string? ownerId,
            TargetSpec target,
            List<(string Kind, HarmonyMethodSpec Spec)> slots)
        {
            var callerType = frame.Method!.DeclaringType.FullName;
            var callerMethod = frame.Method.Name;
            var patches = new List<ResolvedDynamicPatch>();
            string? failure = null;

            foreach (var (kind, spec) in slots)
            {
                var patchKind = kind switch
                {
                    "prefix" => PatchKind.Prefix,
                    "postfix" => PatchKind.Postfix,
                    "transpiler" => PatchKind.Transpiler,
                    _ => PatchKind.Finalizer,
                };

                if (!TryGetOrdering(state, spec, out int? explicitPriority, out List<string>? explicitBefore, out List<string>? explicitAfter, out string? orderingReason))
                {
                    failure ??= $"{kind} HarmonyMethod ordering could not be statically resolved: {orderingReason}";
                    continue;
                }

                if (!TryResolvePatchMethod(spec, out var method, out string? methodReason))
                {
                    failure ??= $"{kind} patch method could not be resolved: {methodReason}";
                    continue;
                }

                var info = BuildDynamicPatchInfo(
                    method!,
                    patchKind,
                    explicitPriority,
                    explicitBefore,
                    explicitAfter,
                    spec.Category,
                    target,
                    ownerId);
                patches.Add(new ResolvedDynamicPatch { Info = info, Method = method! });
            }

            if (patches.Count != slots.Count)
            {
                return UnresolvedAt(callerType, callerMethod, api, offset, failure ?? "one or more patch methods could not be resolved");
            }

            if (patches.Count == 0)
            {
                return UnresolvedAt(callerType, callerMethod, api, offset, "no patch entries were produced");
            }

            // Offline applicability mirrors PatchApplier.ValidatePatchMethodBasic (non-transpiler kinds).
            string? unsupportedReason = null;
            var hasTranspiler = false;
            foreach (var patch in patches)
            {
                var info = patch.Info;
                if (info.PatchKind == PatchKind.Transpiler)
                {
                    hasTranspiler = true;
                    continue;
                }

                if (!patch.Method.IsStatic)
                {
                    unsupportedReason = "instance patch methods are not supported (Harmony requires static patch methods)";
                }
                else if (patch.Method.HasGenericParameters || IsInGenericType(patch.Method.DeclaringType))
                {
                    unsupportedReason = "generic patch methods/types are not supported by the offline patcher";
                }
                else if (!HarmonyPatchRules.IsSupportedReturnType(info, out string returnReason))
                {
                    unsupportedReason = returnReason;
                }
                else if (info.TargetMethodType is not ("Normal" or "Getter" or "Setter" or "Constructor" or "StaticConstructor"))
                {
                    unsupportedReason = $"Harmony MethodType '{info.TargetMethodType}' is not supported by the offline patcher";
                }
            }

            // Transpilers are applied offline by the Patcher/TranspilerHost pipeline when transpilers are enabled
            // (stage_patch/stage_bake default); keep them out of the base-supported set for callers that plan
            // without transpilers, but record that the transpiler host is the only requirement.
            var requiresTranspilerHost = unsupportedReason is null && hasTranspiler;
            var targetDisplay = FormatTargetDisplay(target);
            int kindCount = patches.Count;
            string reason;
            if (unsupportedReason is not null)
            {
                reason = $"resolved statically to {kindCount} patch entr{(kindCount == 1 ? "y" : "ies")} on {targetDisplay}, but not fully applicable offline: {unsupportedReason}";
            }
            else if (requiresTranspilerHost)
            {
                reason = $"resolved statically to {kindCount} patch entr{(kindCount == 1 ? "y" : "ies")} on {targetDisplay}, including a transpiler patch executed offline by the transpiler host when enabled";
            }
            else
            {
                reason = $"resolved statically to {kindCount} patch entr{(kindCount == 1 ? "y" : "ies")} on {targetDisplay}";
            }

            return new EvaluatedSite
            {
                CallerType = callerType,
                CallerMethod = callerMethod,
                IlOffset = offset,
                Api = api,
                Resolved = true,
                Supported = unsupportedReason is null && !hasTranspiler,
                RequiresTranspilerHost = requiresTranspilerHost,
                Reason = reason,
                OwnerId = ownerId,
                Target = targetDisplay,
                Patches = patches,
            };
        }

        private static string ReceiverReason(EvalValue receiver, string apiType) => receiver switch
        {
            EvalValue.Unknown unknown => unknown.Reason,
            EvalValue.Null => $"{apiType} receiver is null",
            EvalValue.Harmony => "receiver is a Harmony instance",
            _ => $"{apiType} receiver is not statically known",
        };

        private static bool TryGetOrdering(
            EvalState state,
            HarmonyMethodSpec spec,
            out int? priority,
            out List<string>? before,
            out List<string>? after,
            out string? reason)
        {
            priority = null;
            before = null;
            after = null;
            reason = null;

            if (spec.PrioritySet)
            {
                if (spec.PriorityValue is EvalValue.Unknown priorityUnknown)
                {
                    reason = $"priority is not a constant ({priorityUnknown.Reason})";
                    return false;
                }

                if (spec.PriorityValue is EvalValue.Null)
                {
                    // Unset like Harmony's default -1: fall back to method attributes / Priority.Normal.
                    priority = null;
                }
                else if (!TryGetInt(spec.PriorityValue, out int requested))
                {
                    reason = "priority is not a constant integer";
                    return false;
                }
                else if (requested >= 0)
                {
                    priority = requested;
                }
                else
                {
                    priority = null;
                }
            }

            if (spec.BeforeSet)
            {
                if (spec.BeforeValue is EvalValue.Null)
                {
                    before = [];
                }
                else if (!TryGetStringArray(state, spec.BeforeValue, out var beforeStrings, out string? beforeReason))
                {
                    reason = $"before is not a constant string array ({beforeReason})";
                    return false;
                }
                else
                {
                    before = beforeStrings ?? [];
                }
            }

            if (spec.AfterSet)
            {
                if (spec.AfterValue is EvalValue.Null)
                {
                    after = [];
                }
                else if (!TryGetStringArray(state, spec.AfterValue, out var afterStrings, out string? afterReason))
                {
                    reason = $"after is not a constant string array ({afterReason})";
                    return false;
                }
                else
                {
                    after = afterStrings ?? [];
                }
            }

            return true;
        }

        private static EvaluatedSite UnresolvedAt(string callerType, string callerMethod, string api, int offset, string reason) => new()
        {
            CallerType = callerType,
            CallerMethod = callerMethod,
            IlOffset = offset,
            Api = api,
            Resolved = false,
            Supported = false,
            Reason = reason,
        };

        private void AddSite(MethodDefinition method, EvaluatedSite site)
        {
            _evaluation.Sites.Add(site);
            if (!_evaluation.SitesByMethod.TryGetValue(method, out var byOffset))
            {
                byOffset = [];
                _evaluation.SitesByMethod[method] = byOffset;
            }

            // Alt offset key (duplicate instructions have unique offsets in a body).
            byOffset[site.IlOffset] = site;
            foreach (var patch in site.Patches)
            {
                var info = patch.Info;
                bool duplicate = _evaluation.ResolvedPatches.Any(existing =>
                    ReferenceEquals(existing.Method, patch.Method) &&
                    existing.Info.PatchKind == info.PatchKind &&
                    string.Equals(existing.Info.TargetTypeName, info.TargetTypeName, StringComparison.Ordinal) &&
                    string.Equals(existing.Info.TargetMethodName, info.TargetMethodName, StringComparison.Ordinal) &&
                    string.Equals(existing.Info.TargetMethodType, info.TargetMethodType, StringComparison.Ordinal) &&
                    ValueOps.SequenceEquals(existing.Info.TargetParameterTypes, info.TargetParameterTypes));
                if (!duplicate)
                {
                    _evaluation.ResolvedPatches.Add(patch);
                }
            }
        }

        private static string FormatTargetDisplay(TargetSpec target)
        {
            string methodName = target.MethodType switch
            {
                "Constructor" or "StaticConstructor" => target.MethodType == "StaticConstructor" ? ".cctor" : ".ctor",
                "Getter" => "get_" + (target.MethodName ?? ""),
                "Setter" => "set_" + (target.MethodName ?? ""),
                _ => target.MethodName ?? "",
            };
            var parameters = target.ParameterTypes is null ? "*" : string.Join(",", target.ParameterTypes);
            return $"{target.Type.Name}::{methodName}({parameters})";
        }

        // --------------------------------------------------------------------------------------------------
        // Argument value extraction
        // --------------------------------------------------------------------------------------------------

        private enum SlotStatus
        {
            Absent,
            Present,
            Unresolved,
        }

        private static SlotStatus TryGetHarmonyMethod(EvalState state, EvalValue value, out HarmonyMethodSpec? spec, out string? reason)
        {
            spec = null;
            reason = null;
            switch (value)
            {
                case EvalValue.Null:
                    return SlotStatus.Absent;
                case EvalValue.Unknown unknown:
                    reason = unknown.Reason;
                    return SlotStatus.Unresolved;
                case EvalValue.Cell cellRef:
                    if (state.Cells.TryGetValue(cellRef.Id, out var cell) && cell is HarmonyMethodCell hm)
                    {
                        spec = hm.Spec;
                        return SlotStatus.Present;
                    }

                    reason = "HarmonyMethod object was not tracked";
                    return SlotStatus.Unresolved;
                default:
                    reason = "argument is not a HarmonyMethod value";
                    return SlotStatus.Unresolved;
            }
        }

        private static bool TryGetTarget(EvalState state, EvalValue value, out TargetSpec? spec, out string? reason)
        {
            spec = null;
            reason = null;
            switch (value)
            {
                case EvalValue.Target target:
                    spec = target.Spec;
                    return true;
                case EvalValue.Null:
                    reason = "value is null";
                    return false;
                case EvalValue.Unknown unknown:
                    reason = unknown.Reason;
                    return false;
                case EvalValue.MethodHandle handle:
                    spec = TargetFromMethodRef(handle.Method);
                    return true;
                default:
                    reason = "value is not a statically resolved MethodBase";
                    return false;
            }
        }

        private static TargetSpec TargetFromMethodRef(MethodRefSpec method)
        {
            if (method.IsConstructor)
            {
                return new TargetSpec(
                    new EvalTypeRef(method.DeclaringType, method.DeclaringAssembly),
                    null,
                    method.MethodName == ".cctor" ? "StaticConstructor" : "Constructor",
                    method.ParameterTypes,
                    DeclaredOnly: false);
            }

            return new TargetSpec(
                new EvalTypeRef(method.DeclaringType, method.DeclaringAssembly),
                method.MethodName,
                "Normal",
                method.ParameterTypes,
                DeclaredOnly: false);
        }

        private static bool TryGetTypeValue(EvalState state, EvalValue value, out EvalTypeRef? type, out string? reason)
        {
            type = null;
            reason = null;
            switch (value)
            {
                case EvalValue.TypeRef typeRef:
                    type = typeRef.Type;
                    return true;
                case EvalValue.TypeHandle typeHandle:
                    type = typeHandle.Type;
                    return true;
                case EvalValue.Null:
                    reason = "type is null";
                    return false;
                case EvalValue.Unknown unknown:
                    reason = unknown.Reason;
                    return false;
                default:
                    reason = "value is not a statically known System.Type";
                    return false;
            }
        }

        private static bool TryGetString(EvalValue value, out string? text, out string? reason)
        {
            text = null;
            reason = null;
            switch (value)
            {
                case EvalValue.Str str:
                    text = str.Value;
                    return true;
                case EvalValue.Null:
                    reason = "string is null";
                    return false;
                case EvalValue.Unknown unknown:
                    reason = unknown.Reason;
                    return false;
                default:
                    reason = "value is not a constant string";
                    return false;
            }
        }

        private static bool TryGetTypeArray(
            EvalState state,
            EvalValue value,
            out List<EvalTypeRef>? types,
            out bool isNull,
            out string? reason)
        {
            types = null;
            isNull = false;
            reason = null;

            if (value is EvalValue.Null)
            {
                isNull = true;
                return true;
            }

            if (value is EvalValue.Unknown unknown)
            {
                reason = unknown.Reason;
                return false;
            }

            if (value is not EvalValue.Cell cellRef ||
                !state.Cells.TryGetValue(cellRef.Id, out var cell) ||
                cell is not ArrayCell arrayCell ||
                arrayCell.ElementType != "System.Type")
            {
                reason = "value is not a statically known System.Type[]";
                return false;
            }

            if (arrayCell.UnknownContents || arrayCell.Length is null)
            {
                reason = "System.Type[] contents are not statically known";
                return false;
            }

            var list = new List<EvalTypeRef>(arrayCell.Length.Value);
            for (int i = 0; i < arrayCell.Length.Value; i++)
            {
                if (!arrayCell.Items.TryGetValue(i, out var item))
                {
                    reason = $"System.Type[] element {i} is not statically known";
                    return false;
                }

                if (!TryGetTypeValue(state, item, out var elementType, out string? elementReason))
                {
                    reason = $"System.Type[] element {i}: {elementReason}";
                    return false;
                }

                list.Add(elementType!);
            }

            types = list;
            return true;
        }

        private static bool TryGetStringArray(EvalState state, EvalValue value, out List<string>? strings, out string? reason)
        {
            strings = null;
            reason = null;
            if (value is EvalValue.Null)
            {
                return true;
            }

            if (value is EvalValue.Unknown unknown)
            {
                reason = unknown.Reason;
                return false;
            }

            if (value is not EvalValue.Cell cellRef ||
                !state.Cells.TryGetValue(cellRef.Id, out var cell) ||
                cell is not ArrayCell arrayCell ||
                arrayCell.ElementType != "System.String" ||
                arrayCell.UnknownContents ||
                arrayCell.Length is null)
            {
                reason = "string[] contents are not statically known";
                return false;
            }

            var list = new List<string>(arrayCell.Length.Value);
            for (int i = 0; i < arrayCell.Length.Value; i++)
            {
                if (!arrayCell.Items.TryGetValue(i, out var item) || item is not EvalValue.Str str)
                {
                    reason = $"string[] element {i} is not statically known";
                    return false;
                }

                list.Add(str.Value);
            }

            strings = list;
            return true;
        }

        private static bool TryGetInt(EvalValue value, out int result)
        {
            if (value is EvalValue.Int intValue && intValue.Value is >= int.MinValue and <= int.MaxValue)
            {
                result = (int)intValue.Value;
                return true;
            }

            result = 0;
            return false;
        }

        // --------------------------------------------------------------------------------------------------
        // HarmonyMethod construction / conversion
        // --------------------------------------------------------------------------------------------------

        // --------------------------------------------------------------------------------------------------
        // Type/member resolution helpers (resolved through the assembly resolver, so target assemblies
        // referenced by the mod - game, SMAPI - can be enumerated for Type.GetMethods/AllTypes filters)
        // --------------------------------------------------------------------------------------------------

        private AssemblyDefinition? GetAssembly(string? simpleName)
        {
            if (string.IsNullOrEmpty(simpleName))
            {
                return null;
            }

            if (string.Equals(simpleName, _assemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return _assembly;
            }

            if (_assemblyCache.TryGetValue(simpleName, out var cached))
            {
                return cached;
            }

            AssemblyDefinition? resolved = null;
            try
            {
                var reference = _module.AssemblyReferences
                    .FirstOrDefault(r => string.Equals(r.Name, simpleName, StringComparison.OrdinalIgnoreCase));
                if (reference is not null && _module.AssemblyResolver is not null)
                {
                    resolved = _module.AssemblyResolver.Resolve(reference);
                }
            }
            catch (Exception)
            {
                resolved = null;
            }

            _assemblyCache[simpleName] = resolved;
            return resolved;
        }

        private List<AssemblyDefinition> GetResolvableAssemblies()
        {
            if (_resolvableAssemblies is not null)
            {
                return _resolvableAssemblies;
            }

            var result = new List<AssemblyDefinition> { _assembly };
            foreach (var reference in _module.AssemblyReferences)
            {
                string name = reference.Name;
                if (name.StartsWith("System", StringComparison.Ordinal) ||
                    name.StartsWith("Microsoft", StringComparison.Ordinal) ||
                    name is "netstandard" or "mscorlib")
                {
                    continue;
                }

                var assembly = GetAssembly(name);
                if (assembly is not null && !result.Contains(assembly))
                {
                    result.Add(assembly);
                }
            }

            _resolvableAssemblies = result;
            return result;
        }

        private TypeDefinition? ResolveTypeDefinition(EvalTypeRef type)
        {
            var local = FindType(type.Name);
            if (local is not null)
            {
                return local;
            }

            if (!string.IsNullOrEmpty(type.Assembly))
            {
                var assembly = GetAssembly(type.Assembly);
                if (assembly is not null)
                {
                    return FindTypeInModule(assembly.MainModule, type.Name);
                }

                return null;
            }

            foreach (var assembly in GetResolvableAssemblies())
            {
                var found = FindTypeInModule(assembly.MainModule, type.Name);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private static TypeDefinition? FindTypeInModule(ModuleDefinition module, string name)
        {
            string normalized = name.Replace('+', '/');
            int comma = normalized.IndexOf(',');
            if (comma >= 0)
            {
                normalized = normalized[..comma].Trim();
            }

            var direct = module.GetType(normalized);
            if (direct is not null)
            {
                return direct;
            }

            foreach (var type in EnumerateTypes(module))
            {
                if (string.Equals(type.FullName.Replace('+', '/'), normalized, StringComparison.Ordinal))
                {
                    return type;
                }
            }

            return null;
        }

        private bool IsAssignableType(EvalTypeRef destination, EvalTypeRef source)
        {
            string destinationName = destination.Name.Replace('+', '/');
            if (string.Equals(source.Name.Replace('+', '/'), destinationName, StringComparison.Ordinal))
            {
                return true;
            }

            var sourceDef = ResolveTypeDefinition(source);
            var destinationDef = ResolveTypeDefinition(destination);
            if (destinationDef is null || sourceDef is null)
            {
                return false;
            }

            string? destinationResolvedName = destinationDef.FullName.Replace('+', '/');
            var pending = new Stack<TypeReference>();
            pending.Push(sourceDef);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            int guard = 0;
            while (pending.Count > 0 && guard++ < 512)
            {
                var current = pending.Pop();
                var element = current is GenericInstanceType git ? git.ElementType : current;
                string currentName = (element is TypeDefinition definition ? definition.FullName : element.FullName).Replace('+', '/');
                if (!visited.Add(currentName))
                {
                    continue;
                }

                if (string.Equals(currentName, destinationName, StringComparison.Ordinal) ||
                    string.Equals(currentName, destinationResolvedName, StringComparison.Ordinal))
                {
                    return true;
                }

                var currentDef = element as TypeDefinition ?? ResolveTypeDefinition(new EvalTypeRef(element.FullName, GetAssemblyName(element)));
                if (currentDef is null)
                {
                    continue;
                }

                if (currentDef.BaseType is not null)
                {
                    pending.Push(currentDef.BaseType);
                }

                foreach (var iface in currentDef.Interfaces)
                {
                    pending.Push(iface.InterfaceType);
                }
            }

            return false;
        }

        private static bool IsPublicMethod(MethodDefinition method) => method.IsPublic;

        private static int DefaultMethodFlags => 0x1C; // Public | Instance | Static

        private List<MethodDefinition> GetTypeMethods(EvalTypeRef typeRef, int flags, bool hasFlags)
        {
            var result = new List<MethodDefinition>();
            var type = ResolveTypeDefinition(typeRef);
            if (type is null)
            {
                return result;
            }

            bool declaredOnly = hasFlags && (flags & 0x2) != 0;
            bool staticFlag = !hasFlags || (flags & 0x8) != 0;
            bool instanceFlag = !hasFlags || (flags & 0x4) != 0;
            bool publicFlag = !hasFlags || (flags & 0x10) != 0;
            bool nonPublicFlag = hasFlags && (flags & 0x20) != 0;
            TypeDefinition? current = type;
            int guard = 0;
            while (current is not null && guard++ < 64)
            {
                foreach (var method in current.Methods)
                {
                    if (method.IsConstructor)
                    {
                        continue;
                    }

                    if (method.IsStatic ? !staticFlag : !instanceFlag)
                    {
                        continue;
                    }

                    bool isPublic = IsPublicMethod(method);
                    if (isPublic ? !publicFlag : !nonPublicFlag)
                    {
                        continue;
                    }

                    if (current != type && !isPublic && !hasFlags)
                    {
                        continue;
                    }

                    result.Add(method);
                }

                if (declaredOnly)
                {
                    break;
                }

                var baseReference = current.BaseType;
                if (baseReference is null)
                {
                    break;
                }

                current = baseReference is TypeDefinition definition
                    ? definition
                    : ResolveTypeDefinition(new EvalTypeRef(baseReference.FullName, GetAssemblyName(baseReference)));
            }

            return result;
        }

        private EvalValue MakeMethodCollection(IEnumerable<MethodDefinition> methods, EvalState state)
        {
            var cell = new CollectionCell { ElementType = "System.Reflection.MethodInfo" };
            foreach (var method in methods)
            {
                var methodRef = ToMethodRef(method, genericMap: null);
                if (methodRef is not null)
                {
                    cell.Items.Add(new EvalValue.Target(TargetFromMethodRef(methodRef)));
                }
            }

            int id = _nextCellId++;
            state.Cells[id] = cell;
            return new EvalValue.Cell(id);
        }

        private EvalValue MakeTypeCollection(IEnumerable<TypeDefinition> types, EvalState state)
        {
            var cell = new CollectionCell { ElementType = "System.Type" };
            foreach (var type in types)
            {
                cell.Items.Add(new EvalValue.TypeRef(new EvalTypeRef(type.FullName, GetAssemblyName(type))));
            }

            int id = _nextCellId++;
            state.Cells[id] = cell;
            return new EvalValue.Cell(id);
        }

        private static bool TryGetCollectionItems(EvalState state, EvalValue value, out List<EvalValue>? items)
        {
            items = null;
            if (value is not EvalValue.Cell cellRef || !state.Cells.TryGetValue(cellRef.Id, out var cell))
            {
                return false;
            }

            switch (cell)
            {
                case CollectionCell { UnknownContents: false } collection:
                    items = [.. collection.Items];
                    return true;
                case ArrayCell { UnknownContents: false, Length: not null } array:
                {
                    var list = new List<EvalValue>(array.Length.Value);
                    for (int i = 0; i < array.Length.Value; i++)
                    {
                        if (!array.Items.TryGetValue(i, out var item))
                        {
                            return false;
                        }

                        list.Add(item);
                    }

                    items = list;
                    return true;
                }
                default:
                    return false;
            }
        }

        private MethodDefinition? ResolveMethodRef(MethodRefSpec spec)
        {
            var type = FindType(spec.DeclaringType);
            if (type is null)
            {
                type = ResolveTypeDefinition(new EvalTypeRef(spec.DeclaringType, spec.DeclaringAssembly));
            }

            if (type is null)
            {
                return null;
            }

            foreach (var method in type.Methods)
            {
                if (method.Name != spec.MethodName || method.Parameters.Count != spec.ParameterTypes.Count)
                {
                    continue;
                }

                bool match = true;
                for (int i = 0; i < method.Parameters.Count; i++)
                {
                    if (!string.Equals(
                            TypeCompat.Normalize(method.Parameters[i].ParameterType.FullName),
                            TypeCompat.Normalize(spec.ParameterTypes[i]),
                            StringComparison.Ordinal))
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    return method;
                }
            }

            return null;
        }

        private bool TryInvokeDelegate(
            EvalValue predicate,
            EvalValue[] arguments,
            int depth,
            out EvalValue? result,
            out string? reason)
        {
            result = null;
            reason = null;
            if (predicate is not EvalValue.DelegateMethod delegateMethod)
            {
                reason = "value is not a statically known delegate";
                return false;
            }

            var method = ResolveMethodRef(delegateMethod.Method);
            if (method is null || !method.HasBody)
            {
                reason = $"delegate target '{delegateMethod.Method.DeclaringType}::{delegateMethod.Method.MethodName}' could not be resolved";
                return false;
            }

            if (method.Parameters.Count != arguments.Length)
            {
                reason = $"delegate target '{method.FullName}' is not a lambda with {arguments.Length} parameter(s)";
                return false;
            }

            if (depth > MaxFoldDepth + 2)
            {
                reason = "lambda evaluation depth exceeded";
                return false;
            }

            int thisOffset = method.HasThis ? 1 : 0;
            var foldArgs = new EvalValue[arguments.Length + thisOffset];
            if (method.HasThis)
            {
                // Lambdas are often compiled as instance methods on compiler-generated closure types
                // (<>c / <>c__DisplayClass). Pass an unknown receiver; non-capturing lambdas never read it.
                foldArgs[0] = new EvalValue.This(new EvalTypeRef(method.DeclaringType.FullName, _assemblyName));
            }

            for (int i = 0; i < arguments.Length; i++)
            {
                foldArgs[i + thisOffset] = arguments[i];
            }

            var fold = FoldMethod(method, foldArgs, genericMap: null, collectSites: false, depth: depth, recordedOffsets: null);
            if (!fold.Success || fold.ReturnValue is null)
            {
                reason = $"lambda '{method.FullName}' could not be statically evaluated: {fold.Error ?? "no return value"}";
                return false;
            }

            result = fold.ReturnValue;
            return true;
        }

        private bool TryInvokePredicate(EvalValue predicate, EvalValue argument, int depth, out bool matched, out string? reason)
        {
            matched = false;
            if (!TryInvokeDelegate(predicate, [argument], depth, out var result, out reason))
            {
                return false;
            }

            bool? truth = result is null ? null : EvaluateTruth(result);
            if (truth is null)
            {
                reason = result is EvalValue.Unknown unknown
                    ? "lambda predicate result is not a known boolean: " + unknown.Reason
                    : $"lambda predicate returned '{result?.GetType().Name ?? "null"}' instead of a boolean";
                return false;
            }

            matched = truth.Value;
            return true;
        }

        private EvalValue EvaluateTypeLikeMemberAccess(
            string declaring,
            string name,
            MethodReference element,
            List<EvalValue> args,
            EvalValue thisValue,
            EvalState state,
            Frame frame)
        {
            if (declaring == "StardewModdingAPI.Constants" && name is "get_TargetPlatform" or "get_Platform")
            {
                // GamePlatform.Switch = Platform.Switch = 4 (matches the no-JIT SMAPI constants on the Switch host).
                return new EvalValue.Int(4);
            }

            if (declaring is ("System.Reflection.MemberInfo" or "System.Reflection.MethodBase" or "System.Reflection.MethodInfo") &&
                args.Count == 0)
            {
                if (name == "get_Name")
                {
                    return thisValue switch
                    {
                        EvalValue.Target target when target.Spec.MethodName is not null => new EvalValue.Str(target.Spec.MethodName),
                        EvalValue.MethodHandle handle => new EvalValue.Str(handle.Method.MethodName),
                        _ => new EvalValue.Unknown($"member name receiver is not a statically known method ({thisValue.GetType().Name})"),
                    };
                }

                if (name == "get_DeclaringType")
                {
                    return thisValue switch
                    {
                        EvalValue.Target target => new EvalValue.TypeRef(target.Spec.Type),
                        EvalValue.MethodHandle handle => new EvalValue.TypeRef(new EvalTypeRef(handle.Method.DeclaringType, handle.Method.DeclaringAssembly)),
                        _ => new EvalValue.Unknown("declaring type receiver is not a statically known method"),
                    };
                }

                if (name == "GetParameters" && thisValue is EvalValue.Target)
                {
                    return new EvalValue.Unknown("MethodInfo.GetParameters is not statically modelled");
                }
            }

            if (declaring == "System.Type")
            {
                if (name == "GetTypeFromHandle" && args.Count == 1)
                {
                    return args[0] is EvalValue.TypeHandle handle
                        ? new EvalValue.TypeRef(handle.Type)
                        : new EvalValue.Unknown("typeof(...) operand could not be statically resolved");
                }

                if (name == "GetType" && args.Count == 1 && args[0] is EvalValue.Str typeString)
                {
                    return new EvalValue.TypeRef(ParseTypeName(typeString.Value));
                }

                if (!TryGetTypeValue(state, thisValue, out var receiverType, out string? receiverReason))
                {
                    if (name is "GetMethods" or "GetMethod" or "GetNestedTypes" or "IsAssignableFrom" or "IsSubclassOf" or "get_Name" or "get_FullName" or "get_BaseType")
                    {
                        return new EvalValue.Unknown($"Type.{name} declaring type could not be statically resolved: {receiverReason}");
                    }

                    return null!;
                }

                if (name == "get_Assembly" && args.Count == 0)
                {
                    return new EvalValue.AssemblyRef(receiverType!.Assembly);
                }

                if (name == "get_Name" && args.Count == 0)
                {
                    return new EvalValue.Str(SimpleTypeName(receiverType!.Name));
                }

                if (name == "get_FullName" && args.Count == 0)
                {
                    return new EvalValue.Str(receiverType!.Name.Replace('/', '+'));
                }

                if (name == "get_BaseType" && args.Count == 0)
                {
                    var def = ResolveTypeDefinition(receiverType!);
                    return def?.BaseType is { } baseType
                        ? new EvalValue.TypeRef(new EvalTypeRef(baseType.FullName, GetAssemblyName(baseType)))
                        : new EvalValue.Null();
                }

                if (name == "IsAssignableFrom" && args.Count == 1)
                {
                    if (TryGetTypeValue(state, args[0], out var sourceType, out string? reason))
                    {
                        return new EvalValue.Int(IsAssignableType(receiverType!, sourceType!) ? 1 : 0);
                    }

                    return new EvalValue.Unknown($"Type.IsAssignableFrom argument could not be statically resolved: {reason}");
                }

                if (name == "IsSubclassOf" && args.Count == 1)
                {
                    if (TryGetTypeValue(state, args[0], out var sourceType, out string? reason))
                    {
                        bool same = string.Equals(receiverType!.Name.Replace('+', '/'), sourceType!.Name.Replace('+', '/'), StringComparison.Ordinal);
                        return new EvalValue.Int(!same && IsAssignableType(receiverType!, sourceType!) ? 1 : 0);
                    }

                    return new EvalValue.Unknown($"Type.IsSubclassOf argument could not be statically resolved: {reason}");
                }

                if (name == "GetMethods")
                {
                    int flags = DefaultMethodFlags;
                    bool hasFlags = false;
                    if (args.Count >= 1 && TryGetInt(args[0], out int explicitFlags))
                    {
                        flags = explicitFlags;
                        hasFlags = true;
                    }
                    else if (args.Count >= 1 && args[0] is not EvalValue.Null and not EvalValue.Unknown)
                    {
                        return new EvalValue.Unknown("Type.GetMethods BindingFlags is not a constant");
                    }

                    var methods = GetTypeMethods(receiverType!, flags, hasFlags);
                    return MakeMethodCollection(methods, state);
                }

                if (name == "GetConstructors")
                {
                    int ctorFlags = DefaultMethodFlags;
                    bool hasCtorFlags = false;
                    if (args.Count >= 1 && TryGetInt(args[0], out int explicitCtorFlags))
                    {
                        ctorFlags = explicitCtorFlags;
                        hasCtorFlags = true;
                    }

                    var ctorType = ResolveTypeDefinition(receiverType!);
                    if (ctorType is null)
                    {
                        return new EvalValue.Unknown($"Type.GetConstructors type '{receiverType!.Name}' could not be resolved");
                    }

                    bool ctorStatic = hasCtorFlags && (ctorFlags & 0x8) != 0;
                    bool ctorPublic = !hasCtorFlags || (ctorFlags & 0x10) != 0;
                    bool ctorNonPublic = hasCtorFlags && (ctorFlags & 0x20) != 0;
                    var ctors = ctorType.Methods
                        .Where(m => m.IsConstructor && m.IsStatic == ctorStatic && (IsPublicMethod(m) ? ctorPublic : ctorNonPublic))
                        .ToList();
                    return MakeMethodCollection(ctors, state);
                }

                if (name == "GetNestedTypes")
                {
                    var def = ResolveTypeDefinition(receiverType!);
                    if (def is null)
                    {
                        return new EvalValue.Unknown($"Type.GetNestedTypes type '{receiverType!.Name}' could not be resolved");
                    }

                    return MakeTypeCollection(def.NestedTypes, state);
                }

                if (name == "GetMethod" && args.Count >= 1)
                {
                    if (!TryGetString(args[0], out var methodName, out string? nameReason))
                    {
                        return new EvalValue.Unknown($"Type.GetMethod name could not be statically resolved: {nameReason}");
                    }

                    int flags = DefaultMethodFlags;
                    bool hasFlags = false;
                    EvalValue? parameterArrayValue = null;
                    if (element.Parameters.Count == args.Count)
                    {
                        for (int i = 0; i < element.Parameters.Count; i++)
                        {
                            string parameterTypeName = element.Parameters[i].ParameterType.FullName;
                            if (parameterTypeName == "System.Type[]")
                            {
                                parameterArrayValue = args[i];
                            }
                            else if (parameterTypeName == "System.Reflection.BindingFlags" && TryGetInt(args[i], out int parsedFlags))
                            {
                                flags = parsedFlags;
                                hasFlags = true;
                            }
                        }
                    }
                    else
                    {
                        foreach (var arg in args.Skip(1))
                        {
                            if (TryGetInt(arg, out int candidateFlags) && candidateFlags is >= 0 and <= 0x3FF)
                            {
                                flags = candidateFlags;
                                hasFlags = true;
                                break;
                            }
                        }
                    }

                    List<string>? parameterTypes = null;
                    if (parameterArrayValue is not null)
                    {
                        if (!TryGetTypeArray(state, parameterArrayValue, out var typeArray, out bool isNull, out string? arrayReason))
                        {
                            return new EvalValue.Unknown($"Type.GetMethod parameter types could not be statically resolved: {arrayReason}");
                        }

                        if (!isNull)
                        {
                            parameterTypes = typeArray!.Select(t => t.Name).ToList();
                        }
                    }

                    var candidates = GetTypeMethods(receiverType!, flags, hasFlags)
                        .Where(m => m.Name == methodName)
                        .Where(m => parameterTypes is null ||
                                    (m.Parameters.Count == parameterTypes.Count &&
                                     m.Parameters.Select(p => TypeCompat.Normalize(p.ParameterType.FullName))
                                         .SequenceEqual(parameterTypes.Select(TypeCompat.Normalize), StringComparer.Ordinal)))
                        .ToList();

                    var resolvedDef = ResolveTypeDefinition(receiverType!);
                    var receiverEvalType = receiverType!;
                    if (candidates.Count == 0)
                    {
                        return new EvalValue.Null();
                    }

                    if (candidates.Count > 1)
                    {
                        // Reflection returns a MethodInfo at runtime; without argumentTypes/flags proving a
                        // single overload, emit the bare name so the applier reports the ambiguity.
                        return new EvalValue.Target(new TargetSpec(receiverEvalType, methodName, "Normal", parameterTypes, DeclaredOnly: hasFlags && (flags & 0x2) != 0));
                    }

                    var chosen = candidates[0];
                    var methodRef = ToMethodRef(chosen, genericMap: null);
                    return methodRef is not null
                        ? new EvalValue.Target(TargetFromMethodRef(methodRef))
                        : new EvalValue.Target(new TargetSpec(receiverEvalType, methodName, "Normal", parameterTypes, DeclaredOnly: false));
                }

                if (name == "GetType" && thisValue is EvalValue.This)
                {
                    return new EvalValue.TypeRef(thisValue is EvalValue.This t ? t.Type : receiverType!);
                }
            }

            if (declaring == "System.Reflection.Assembly" && name == "GetType" && args.Count >= 1)
            {
                if (args[0] is EvalValue.Str typeName)
                {
                    var parsed = ParseTypeName(typeName.Value);
                    string? assemblyName = parsed.Assembly ?? (thisValue as EvalValue.AssemblyRef)?.Name;
                    return new EvalValue.TypeRef(new EvalTypeRef(parsed.Name, assemblyName));
                }

                return new EvalValue.Unknown("Assembly.GetType argument is not a constant string");
            }

            if (declaring == "System.Reflection.Assembly" && name == "GetTypes" && args.Count == 0)
            {
                string? assemblyName = (thisValue as EvalValue.AssemblyRef)?.Name;
                var assembly = GetAssembly(assemblyName);
                if (assembly is null)
                {
                    return new EvalValue.Unknown($"Assembly.GetTypes assembly '{assemblyName ?? "?"}' could not be resolved");
                }

                return MakeTypeCollection(EnumerateTypes(assembly.MainModule), state);
            }

            if (declaring == "System.String" && args.Count >= 1)
            {
                if (thisValue is EvalValue.Str strValue)
                {
                    if (args[0] is EvalValue.Str argStr &&
                        name is "Contains" or "StartsWith" or "EndsWith" or "Equals")
                    {
                        bool result = name switch
                        {
                            "Contains" => strValue.Value.Contains(argStr.Value, StringComparison.Ordinal),
                            "StartsWith" => strValue.Value.StartsWith(argStr.Value, StringComparison.Ordinal),
                            "EndsWith" => strValue.Value.EndsWith(argStr.Value, StringComparison.Ordinal),
                            _ => string.Equals(strValue.Value, argStr.Value, StringComparison.Ordinal),
                        };
                        return new EvalValue.Int(result ? 1 : 0);
                    }
                }
            }

            if (declaring == "System.Linq.Enumerable" && args.Count >= 1)
            {
                if (name is "ToList" or "ToArray" && args.Count == 1 && TryGetCollectionItems(state, args[0], out var allItems))
                {
                    var copy = new CollectionCell { ElementType = "System.Object" };
                    copy.Items.AddRange(allItems!);
                    int id = _nextCellId++;
                    state.Cells[id] = copy;
                    return new EvalValue.Cell(id);
                }

                if (name is "Where" or "FirstOrDefault" or "First" or "Any" or "Count" && args.Count >= 1 &&
                    TryGetCollectionItems(state, args[0], out var sourceItems))
                {
                    var predicate = args.Count >= 2 ? args[1] : null;
                    if (name == "Count" && args.Count == 1)
                    {
                        return sourceItems is null ? new EvalValue.Unknown("collection contents are not statically known") : new EvalValue.Int(sourceItems.Count);
                    }

                    if (predicate is null)
                    {
                        return new EvalValue.Unknown($"Enumerable.{name} has no predicate");
                    }

                    var filtered = new List<EvalValue>();
                    foreach (var item in sourceItems!)
                    {
                        if (!TryInvokePredicate(predicate, item, frame.Depth + 1, out bool matched, out string? predicateReason))
                        {
                            return new EvalValue.Unknown($"Enumerable.{name} predicate could not be evaluated: {predicateReason}");
                        }

                        if (matched)
                        {
                            filtered.Add(item);
                        }
                    }

                    if (name == "Where")
                    {
                        var result = new CollectionCell { ElementType = "System.Object" };
                        result.Items.AddRange(filtered);
                        int id = _nextCellId++;
                        state.Cells[id] = result;
                        return new EvalValue.Cell(id);
                    }

                    if (name is "Any" or "Count")
                    {
                        return new EvalValue.Int(filtered.Count > 0 ? 1 : 0);
                    }

                    return filtered.Count > 0 ? filtered[0] : new EvalValue.Null();
                }

                if (name == "Select" && args.Count == 2 && TryGetCollectionItems(state, args[0], out var selectItems))
                {
                    var selector = args[1];
                    var result = new CollectionCell { ElementType = "System.Object" };
                    foreach (var item in selectItems!)
                    {
                        if (!TryInvokeDelegate(selector, [item], frame.Depth + 1, out var mapped, out string? selectorReason) || mapped is null)
                        {
                            return new EvalValue.Unknown($"Enumerable.Select lambda could not be evaluated: {selectorReason}");
                        }

                        result.Items.Add(mapped);
                    }

                    int id = _nextCellId++;
                    state.Cells[id] = result;
                    return new EvalValue.Cell(id);
                }
            }

            if (declaring.StartsWith("System.Collections.Generic.List`1", StringComparison.Ordinal) ||
                declaring.StartsWith("System.Collections.Generic.HashSet`1", StringComparison.Ordinal) ||
                declaring.StartsWith("System.Collections.Generic.IList`1", StringComparison.Ordinal) ||
                declaring.StartsWith("System.Collections.Generic.ICollection`1", StringComparison.Ordinal) ||
                declaring.StartsWith("System.Collections.Generic.IEnumerable`1", StringComparison.Ordinal))
            {
                var targetCell = ResolveCellValue(state, frame, thisValue);
                bool isCollection = targetCell is EvalValue.Cell cellRef &&
                                    state.Cells.TryGetValue(cellRef.Id, out var cellState) &&
                                    cellState is CollectionCell;
                if (name == "GetEnumerator" && args.Count == 0 && isCollection)
                {
                    var source = (CollectionCell)state.Cells[((EvalValue.Cell)targetCell!).Id];
                    int id = _nextCellId++;
                    state.Cells[id] = new EnumeratorCell { Items = [.. source.Items], Unknown = source.UnknownContents };
                    return new EvalValue.Cell(id);
                }

                if (name == "Add" && args.Count == 1 && targetCell is EvalValue.Cell addCell &&
                    state.Cells.TryGetValue(addCell.Id, out var addState) && addState is CollectionCell addCollection &&
                    !addCollection.UnknownContents)
                {
                    addCollection.Items.Add(args[0]);
                    return new EvalValue.Unknown("void call");
                }

                if (name == "AddRange" && args.Count == 1 && targetCell is EvalValue.Cell rangeCell &&
                    state.Cells.TryGetValue(rangeCell.Id, out var rangeState) && rangeState is CollectionCell rangeCollection &&
                    TryGetCollectionItems(state, args[0], out var rangeItems))
                {
                    rangeCollection.Items.AddRange(rangeItems!);
                    return new EvalValue.Unknown("void call");
                }

                if (name is "ToList" or "ToArray" && args.Count == 0 && isCollection)
                {
                    var source = (CollectionCell)state.Cells[((EvalValue.Cell)targetCell!).Id];
                    var copy = new CollectionCell { ElementType = source.ElementType, UnknownContents = source.UnknownContents };
                    copy.Items.AddRange(source.Items);
                    int id = _nextCellId++;
                    state.Cells[id] = copy;
                    return new EvalValue.Cell(id);
                }

                if (name == "get_Count" && args.Count == 0 && isCollection)
                {
                    var source = (CollectionCell)state.Cells[((EvalValue.Cell)targetCell!).Id];
                    return source.UnknownContents ? new EvalValue.Unknown("collection contents are not statically known") : new EvalValue.Int(source.Items.Count);
                }

                if (name is "Contains" or "Remove" && args.Count == 1 && isCollection)
                {
                    var source = (CollectionCell)state.Cells[((EvalValue.Cell)targetCell!).Id];
                    if (source.UnknownContents)
                    {
                        return new EvalValue.Unknown($"collection.{name} on unknown contents");
                    }

                    int found = source.Items.FindIndex(item => ValueOps.Equals(item, args[0]));
                    if (name == "Contains")
                    {
                        return new EvalValue.Int(found >= 0 ? 1 : 0);
                    }

                    if (found >= 0)
                    {
                        source.Items.RemoveAt(found);
                    }

                    return new EvalValue.Unknown("void call");
                }

                if (name is "Find" or "FindAll" or "FirstOrDefault" or "First" or "Any" or "Where" &&
                    args.Count == 1 && isCollection)
                {
                    var source = (CollectionCell)state.Cells[((EvalValue.Cell)targetCell!).Id];
                    if (source.UnknownContents)
                    {
                        return new EvalValue.Unknown($"collection.{name} contents are not statically known");
                    }

                    var filtered = new List<EvalValue>();
                    foreach (var item in source.Items)
                    {
                        if (!TryInvokePredicate(args[0], item, frame.Depth + 1, out bool matched, out string? predicateReason))
                        {
                            return new EvalValue.Unknown($"collection.{name} predicate could not be evaluated: {predicateReason}");
                        }

                        if (matched)
                        {
                            filtered.Add(item);
                        }
                    }

                    if (name == "Where" || name == "FindAll")
                    {
                        var resultCell = new CollectionCell { ElementType = source.ElementType };
                        resultCell.Items.AddRange(filtered);
                        int id = _nextCellId++;
                        state.Cells[id] = resultCell;
                        return new EvalValue.Cell(id);
                    }

                    if (name == "Any")
                    {
                        return new EvalValue.Int(filtered.Count > 0 ? 1 : 0);
                    }

                    return filtered.Count > 0 ? filtered[0] : new EvalValue.Null();
                }
            }

            if (declaring.StartsWith("System.Collections.Generic.IEnumerator`1", StringComparison.Ordinal))
            {
                var resolved = ResolveCellValue(state, frame, thisValue);
                EvalValue? cellValue = null;
                CellState? cellState = null;
                if (resolved is EvalValue.Cell enumeratorRef && state.Cells.TryGetValue(enumeratorRef.Id, out var stateValue))
                {
                    cellValue = resolved;
                    cellState = stateValue;
                }

                if (cellState is EnumeratorCell enumerator)
                {
                    if (name == "MoveNext" && args.Count == 0)
                    {
                        if (enumerator.Unknown)
                        {
                            return new EvalValue.Unknown("enumerator contents are not statically known");
                        }

                        enumerator.Index++;
                        return new EvalValue.Int(enumerator.Index < enumerator.Items.Count ? 1 : 0);
                    }

                    if (name == "get_Current" && args.Count == 0)
                    {
                        if (enumerator.Unknown || enumerator.Index < 0 || enumerator.Index >= enumerator.Items.Count)
                        {
                            return new EvalValue.Unknown("enumerator current element is not statically known");
                        }

                        return enumerator.Items[enumerator.Index];
                    }
                }
            }

            return null!;
        }

        private static EvalValue ResolveCellValue(EvalState state, Frame frame, EvalValue value) => value switch
        {
            EvalValue.LocalAddress localAddress when localAddress.Index >= 0 && localAddress.Index < state.Locals.Length => state.Locals[localAddress.Index],
            EvalValue.ArgAddress argumentAddress when argumentAddress.Slot >= 0 && argumentAddress.Slot < frame.Args.Length => frame.Args[argumentAddress.Slot],
            _ => value,
        };

        private static string SimpleTypeName(string fullName)
        {
            int nested = Math.Max(fullName.LastIndexOf('/'), fullName.LastIndexOf('+'));
            int dot = fullName.LastIndexOf('.');
            int cut = Math.Max(nested, dot);
            return cut >= 0 && cut + 1 < fullName.Length ? fullName[(cut + 1)..] : fullName;
        }

        private EvalValue EvaluateNewobj(EvalState state, MethodReference ctor, List<EvalValue> args, Frame frame)
        {
            string declaring = ctor.DeclaringType?.FullName ?? "";
            if (declaring.StartsWith("System.Nullable`1", StringComparison.Ordinal) && args.Count == 1)
            {
                return args[0];
            }

            if (ctor.DeclaringType is GenericInstanceType collectionInstance &&
                (declaring.StartsWith("System.Collections.Generic.List`1", StringComparison.Ordinal) ||
                 declaring.StartsWith("System.Collections.Generic.HashSet`1", StringComparison.Ordinal)))
            {
                string elementType = collectionInstance.GenericArguments.Count == 1
                    ? collectionInstance.GenericArguments[0].FullName
                    : "System.Object";
                var collection = new CollectionCell { ElementType = elementType };
                if (args.Count == 1)
                {
                    if (TryGetCollectionItems(state, args[0], out var sourceItems))
                    {
                        collection.Items.AddRange(sourceItems!);
                    }
                    else
                    {
                        collection.UnknownContents = true;
                    }
                }

                int collectionId = _nextCellId++;
                state.Cells[collectionId] = collection;
                return new EvalValue.Cell(collectionId);
            }

            if (declaring == "HarmonyLib.HarmonyMethod")
            {
                var spec = BuildHarmonyMethodFromConstructor(state, ctor, args);
                int id = _nextCellId++;
                state.Cells[id] = new HarmonyMethodCell { Spec = spec };
                return new EvalValue.Cell(id);
            }

            if (declaring == "HarmonyLib.Harmony")
            {
                string? ownerId = args.Count == 1 && args[0] is EvalValue.Str owner ? owner.Value : null;
                return new EvalValue.Harmony(ownerId);
            }

            if (IsDelegateType(ctor.DeclaringType) && args.Count == 2)
            {
                // Delegate construction: (object target, IntPtr method). ldftn produces DelegateMethod.
                if (args[1] is EvalValue.DelegateMethod delegateMethod)
                {
                    return new EvalValue.DelegateMethod(delegateMethod.Method);
                }

                return new EvalValue.Unknown($"delegate '{ctor.DeclaringType?.FullName}' target is not statically known");
            }

            return new EvalValue.Unknown($"object created by '{ctor.DeclaringType?.FullName}' is not statically tracked");
        }

        private static bool IsDelegateType(TypeReference? type)
        {
            if (type is null)
            {
                return false;
            }

            string name = type.FullName;
            if (name is "System.Func`1" or "System.Action" || name.StartsWith("System.Func`", StringComparison.Ordinal) ||
                name.StartsWith("System.Action`", StringComparison.Ordinal) ||
                name.StartsWith("System.Predicate`", StringComparison.Ordinal) ||
                name.StartsWith("System.Comparison`", StringComparison.Ordinal))
            {
                return true;
            }

            try
            {
                var definition = type.Resolve();
                var current = definition?.BaseType;
                int guard = 0;
                while (current is not null && guard++ < 32)
                {
                    if (current.FullName is "System.MulticastDelegate" or "System.Delegate")
                    {
                        return true;
                    }

                    var resolved = current.Resolve();
                    current = resolved?.BaseType;
                }
            }
            catch (Exception)
            {
                // Best-effort; unresolved types are treated as non-delegates.
            }

            return false;
        }

        private HarmonyMethodSpec BuildHarmonyMethodFromConstructor(EvalState state, MethodReference ctor, List<EvalValue> args)
        {
            var spec = new HarmonyMethodSpec();
            var parameters = ctor.Parameters;
            if (parameters.Count == 0)
            {
                return spec;
            }

            string firstParam = parameters[0].ParameterType.FullName;
            if (parameters.Count == 1 && firstParam == "HarmonyLib.HarmonyMethod")
            {
                if (TryGetHarmonyMethod(state, args[0], out var original, out string? originalReason) == SlotStatus.Present && original is not null)
                {
                    return original.Clone();
                }

                spec.Error = "HarmonyMethod copy constructor argument could not be statically resolved: " + originalReason;
                return spec;
            }

            if (parameters.Count == 1 && firstParam is "System.Reflection.MethodInfo" or "System.Delegate")
            {
                if (!TryBuildSpecFromMethodValue(args[0], out var methodSpec, out string? reason))
                {
                    spec.Error = "HarmonyMethod(method) argument could not be statically resolved: " + reason;
                    return spec;
                }

                return methodSpec!;
            }

            if (parameters.Count == 3 && firstParam == "System.Type")
            {
                if (!TryGetTypeValue(state, args[0], out var type, out string? typeReason))
                {
                    spec.Error = "HarmonyMethod declaring type could not be statically resolved: " + typeReason;
                    return spec;
                }

                if (!TryGetString(args[1], out var methodName, out string? nameReason))
                {
                    spec.Error = "HarmonyMethod method name could not be statically resolved: " + nameReason;
                    return spec;
                }

                spec.PatchTypeName = type!.Name;
                spec.PatchTypeAssembly = type.Assembly;
                spec.PatchMethodName = methodName;
                if (!TryGetTypeArray(state, args[2], out var argumentTypes, out bool argsNull, out string? argsReason))
                {
                    spec.Error = "HarmonyMethod argumentTypes could not be statically resolved: " + argsReason;
                    return spec;
                }

                spec.PatchParameterTypes = argsNull ? null : argumentTypes!.Select(t => t.Name).ToList();
                return spec;
            }

            if (parameters.Count == 5 && firstParam == "System.Reflection.MethodInfo")
            {
                if (!TryBuildSpecFromMethodValue(args[0], out var methodSpec, out string? reason))
                {
                    spec.Error = "HarmonyMethod(method, ...) argument could not be statically resolved: " + reason;
                    return spec;
                }

                spec = methodSpec!.Clone();
                spec.PrioritySet = true;
                spec.PriorityValue = args[1];
                spec.BeforeSet = true;
                spec.BeforeValue = args[2];
                spec.AfterSet = true;
                spec.AfterValue = args[3];
                return spec;
            }

            if (parameters.Count == 1 && firstParam == "System.Delegate")
            {
                if (!TryBuildSpecFromMethodValue(args[0], out var methodSpec, out string? reason))
                {
                    spec.Error = "HarmonyMethod(delegate) argument could not be statically resolved: " + reason;
                    return spec;
                }

                return methodSpec!;
            }

            spec.Error = $"unsupported HarmonyMethod constructor '({string.Join(", ", parameters.Select(p => p.ParameterType.FullName))})'";
            return spec;
        }

        private static bool TryBuildSpecFromMethodValue(EvalValue value, out HarmonyMethodSpec? spec, out string? reason)
        {
            spec = null;
            reason = null;

            switch (value)
            {
                case EvalValue.Target target:
                    if (target.Spec.MethodType == "Normal" && target.Spec.MethodName is not null)
                    {
                        spec = new HarmonyMethodSpec
                        {
                            PatchTypeName = target.Spec.Type.Name,
                            PatchTypeAssembly = target.Spec.Type.Assembly,
                            PatchMethodName = target.Spec.MethodName,
                            PatchParameterTypes = target.Spec.ParameterTypes?.ToList(),
                        };
                        return true;
                    }

                    if (target.Spec.MethodType is "Getter" or "Setter" && target.Spec.MethodName is not null)
                    {
                        spec = new HarmonyMethodSpec
                        {
                            PatchTypeName = target.Spec.Type.Name,
                            PatchTypeAssembly = target.Spec.Type.Assembly,
                            PatchMethodName = (target.Spec.MethodType == "Getter" ? "get_" : "set_") + target.Spec.MethodName,
                        };
                        return true;
                    }

                    reason = "MethodInfo does not reference a normal patch method";
                    return false;

                case EvalValue.MethodHandle handle:
                    spec = new HarmonyMethodSpec
                    {
                        PatchTypeName = handle.Method.DeclaringType,
                        PatchTypeAssembly = handle.Method.DeclaringAssembly,
                        PatchMethodName = handle.Method.MethodName,
                        PatchParameterTypes = handle.Method.ParameterTypes.ToList(),
                    };
                    return true;

                case EvalValue.DelegateMethod delegateMethod:
                    spec = new HarmonyMethodSpec
                    {
                        PatchTypeName = delegateMethod.Method.DeclaringType,
                        PatchTypeAssembly = delegateMethod.Method.DeclaringAssembly,
                        PatchMethodName = delegateMethod.Method.MethodName,
                        PatchParameterTypes = delegateMethod.Method.ParameterTypes.ToList(),
                    };
                    return true;

                case EvalValue.Unknown unknown:
                    reason = unknown.Reason;
                    return false;

                case EvalValue.Null:
                    reason = "method value is null";
                    return false;

                default:
                    reason = "value is not a statically resolved method";
                    return false;
            }
        }

        // --------------------------------------------------------------------------------------------------
        // Call modelling
        // --------------------------------------------------------------------------------------------------

        private EvalValue EvaluateCall(
            EvalState state,
            MethodReference element,
            MethodReference original,
            List<EvalValue> args,
            EvalValue thisValue,
            Frame frame)
        {
            string declaring = element.DeclaringType?.FullName ?? "";
            string name = element.Name;

            if (declaring.StartsWith("System.Nullable`1", StringComparison.Ordinal))
            {
                var underlying = thisValue switch
                {
                    EvalValue.ArgAddress argumentAddress => GetArg(frame, argumentAddress.Slot),
                    EvalValue.LocalAddress localAddress => GetLocal(state, localAddress.Index),
                    _ => thisValue,
                };
                if (name == "get_HasValue")
                {
                    return underlying switch
                    {
                        EvalValue.Null => new EvalValue.Int(0),
                        EvalValue.Unknown unknown => new EvalValue.Unknown(unknown.Reason),
                        _ => new EvalValue.Int(1),
                    };
                }

                if (name == "get_Value")
                {
                    return underlying switch
                    {
                        EvalValue.Null => new EvalValue.Unknown("Nullable<T> has no value"),
                        _ => underlying,
                    };
                }
            }

            if (declaring == "System.Object" && name == "GetType" && args.Count == 0 && thisValue is EvalValue.This thisValueInfo)
            {
                return new EvalValue.TypeRef(thisValueInfo.Type);
            }

            var modelled = EvaluateTypeLikeMemberAccess(declaring, name, element, args, thisValue, state, frame);
            if (modelled is not null)
            {
                return modelled;
            }

            if (declaring == "System.Reflection.Assembly" && name == "GetType" && args.Count >= 1)
            {
                if (args[0] is EvalValue.Str typeName)
                {
                    var parsed = ParseTypeName(typeName.Value);
                    string? assemblyName = parsed.Assembly ?? (thisValue as EvalValue.AssemblyRef)?.Name;
                    return new EvalValue.TypeRef(new EvalTypeRef(parsed.Name, assemblyName));
                }

                return new EvalValue.Unknown("Assembly.GetType argument is not a constant string");
            }

            if (declaring == "System.Type")
            {
                if (name == "GetTypeFromHandle" && args.Count == 1)
                {
                    return args[0] is EvalValue.TypeHandle handle
                        ? new EvalValue.TypeRef(handle.Type)
                        : new EvalValue.Unknown("typeof(...) operand could not be statically resolved");
                }

                if (name == "GetType" && args.Count == 1 && args[0] is EvalValue.Str typeString)
                {
                    return new EvalValue.TypeRef(ParseTypeName(typeString.Value));
                }

                if (name == "get_Assembly" && args.Count == 0 && thisValue is EvalValue.TypeRef receiverType)
                {
                    return new EvalValue.AssemblyRef(receiverType.Type.Assembly);
                }

                if (name == "GetMethod" && args.Count >= 1)
                {
                    if (!TryGetTypeValue(state, thisValue, out var declaringType, out string? typeReason))
                    {
                        return new EvalValue.Unknown($"Type.GetMethod declaring type could not be statically resolved: {typeReason}");
                    }

                    if (!TryGetString(args[0], out var methodName, out string? nameReason))
                    {
                        return new EvalValue.Unknown($"Type.GetMethod name could not be statically resolved: {nameReason}");
                    }

                    EvalValue? parameterArrayValue = null;
                    if (element.Parameters.Count == args.Count)
                    {
                        for (int i = 0; i < element.Parameters.Count; i++)
                        {
                            if (element.Parameters[i].ParameterType.FullName == "System.Type[]")
                            {
                                parameterArrayValue = args[i];
                                break;
                            }
                        }
                    }

                    List<string>? parameterTypes = null;
                    if (parameterArrayValue is not null)
                    {
                        if (!TryGetTypeArray(state, parameterArrayValue, out var typeArray, out bool isNull, out string? arrayReason))
                        {
                            return new EvalValue.Unknown($"Type.GetMethod parameter types could not be statically resolved: {arrayReason}");
                        }

                        if (!isNull)
                        {
                            parameterTypes = typeArray!.Select(t => t.Name).ToList();
                        }
                    }

                    return new EvalValue.Target(new TargetSpec(declaringType!, methodName, "Normal", parameterTypes, DeclaredOnly: false));
                }
            }

            if (declaring == "System.Reflection.MethodBase" && name == "GetMethodFromHandle" && args.Count >= 1)
            {
                if (args[0] is EvalValue.MethodHandle handle)
                {
                    return new EvalValue.Target(TargetFromMethodRef(handle.Method));
                }

                return new EvalValue.Unknown("MethodBase.GetMethodFromHandle operand could not be statically resolved");
            }

            if (declaring == "System.Reflection.MethodInfo" && name is "op_Equality" or "op_Inequality" && args.Count == 2)
            {
                bool? equal = TryCompareMethodValues(args[0], args[1]);
                if (equal is null)
                {
                    return new EvalValue.Unknown("MethodInfo comparison is not statically known");
                }

                return new EvalValue.Int((name == "op_Equality" ? equal.Value : !equal.Value) ? 1 : 0);
            }

            if (declaring == "System.String")
            {
                if (name == "Concat" && args.Count >= 2 && args.All(a => a is EvalValue.Str or EvalValue.Null))
                {
                    return new EvalValue.Str(string.Concat(args.Select(a => a is EvalValue.Str s ? s.Value : "")));
                }

                if (name is "op_Equality" or "op_Inequality" && args.Count == 2)
                {
                    if (args[0] is EvalValue.Str ls && args[1] is EvalValue.Str rs)
                    {
                        bool equal = string.Equals(ls.Value, rs.Value, StringComparison.Ordinal);
                        return new EvalValue.Int((name == "op_Equality" ? equal : !equal) ? 1 : 0);
                    }

                    if (args[0] is EvalValue.Null && args[1] is EvalValue.Null)
                    {
                        return new EvalValue.Int(name == "op_Equality" ? 1 : 0);
                    }

                    string detail = string.Join(", ", args.Select(a => a is EvalValue.Unknown u ? u.Reason : a.GetType().Name));
                    return new EvalValue.Unknown($"String.{name} operands are not constant strings ({detail})");
                }
            }

            if (declaring == "System.Reflection.MethodInfo" && name == "GetBaseDefinition" && args.Count == 0 && thisValue is EvalValue.Target)
            {
                return thisValue;
            }

            if (declaring == "HarmonyLib.AccessTools")
            {
                return EvaluateAccessToolsCall(name, args, state);
            }

            if (declaring == "HarmonyLib.HarmonyMethod" && name == "op_Implicit" && args.Count == 1)
            {
                if (!TryBuildSpecFromMethodValue(args[0], out var methodSpec, out string? reason))
                {
                    int badId = _nextCellId++;
                    state.Cells[badId] = new HarmonyMethodCell { Spec = new HarmonyMethodSpec { Error = "HarmonyMethod implicit conversion: " + reason } };
                    return new EvalValue.Cell(badId);
                }

                int id = _nextCellId++;
                state.Cells[id] = new HarmonyMethodCell { Spec = methodSpec! };
                return new EvalValue.Cell(id);
            }

            if (declaring == "HarmonyLib.Harmony" && name == "CreateProcessor" && args.Count == 1)
            {
                var processor = new ProcessorCell { Target = args[0] };
                int id = _nextCellId++;
                state.Cells[id] = processor;
                return new EvalValue.Cell(id);
            }

            if (declaring == "HarmonyLib.PatchProcessor")
            {
                if (name is "AddPrefix" or "AddPostfix" or "AddTranspiler" or "AddFinalizer" && args.Count == 1)
                {
                    if (thisValue is EvalValue.Cell cellRef &&
                        state.Cells.TryGetValue(cellRef.Id, out var cell) &&
                        cell is ProcessorCell processor)
                    {
                        string kind = name switch
                        {
                            "AddPrefix" => "prefix",
                            "AddPostfix" => "postfix",
                            "AddTranspiler" => "transpiler",
                            _ => "finalizer",
                        };

                        if (args[0] is EvalValue.Unknown unknownArg)
                        {
                            var bad = new HarmonyMethodSpec { Error = unknownArg.Reason };
                            processor.Patches.Add((kind, bad));
                        }
                        else if (TryGetHarmonyMethod(state, args[0], out var hmSpec, out string? hmReason) == SlotStatus.Present && hmSpec is not null)
                        {
                            processor.Patches.Add((kind, hmSpec.Clone()));
                        }
                        else if (TryBuildSpecFromMethodValue(args[0], out var methodSpec, out string? methodReason))
                        {
                            processor.Patches.Add((kind, methodSpec!));
                        }
                        else
                        {
                            processor.Patches.Add((kind, new HarmonyMethodSpec { Error = hmReason ?? methodReason ?? "argument is not a HarmonyMethod or MethodInfo" }));
                        }
                    }

                    return thisValue;
                }

                if (name == "Patch" && thisValue is EvalValue.Cell)
                {
                    return new EvalValue.Unknown("PatchProcessor.Patch return value");
                }
            }

            if (declaring == "HarmonyLib.Harmony" && name == "Patch")
            {
                return new EvalValue.Unknown("Harmony.Patch return value");
            }

            // Simple helper methods in the same module: evaluate the helper body with the bound arguments.
            var helper = TryResolveSameModuleMethod(original);
            if (helper is not null && TryEvaluateSubclassHelper(helper, args, state, out var subclassResult))
            {
                return subclassResult;
            }

            if (helper is not null && frame.Depth < MaxFoldDepth && !helper.IsConstructor)
            {
                var genericMap = BuildGenericMap(original, helper, frame.GenericMap);
                int thisOffset = helper.HasThis ? 1 : 0;
                var helperArgs = new EvalValue[args.Count + thisOffset];
                if (helper.HasThis)
                {
                    helperArgs[0] = thisValue;
                }

                for (int i = 0; i < args.Count; i++)
                {
                    helperArgs[i + thisOffset] = args[i];
                }

                var helperCells = CollectReferencedCells(state, helperArgs);
                bool collectHelperSites = frame.CollectSites && ContainsPatchCall(helper);
                var fold = FoldMethod(
                    helper,
                    helperArgs,
                    genericMap,
                    collectSites: collectHelperSites,
                    depth: frame.Depth + 1,
                    recordedOffsets: collectHelperSites ? [] : null,
                    externalCells: helperCells);
                if (fold.Success && fold.ReturnValue is not null)
                {
                    var returnValue = fold.ReturnValue;
                    if (returnValue is EvalValue.Cell returnedCell &&
                        fold.ExitState is not null &&
                        fold.ExitState.Cells.TryGetValue(returnedCell.Id, out _))
                    {
                        // Cell ids are engine-global; copy the returned cell and every cell it references
                        // (for example a string[] created for HarmonyMethod.before/after inside the helper)
                        // into the caller state so later reads can resolve them.
                        var referenced = CollectReferencedCells(fold.ExitState, [returnedCell]);
                        foreach (var cell in referenced)
                        {
                            state.Cells[cell.Key] = cell.Value.Clone();
                        }

                        return returnedCell;
                    }

                    return returnValue;
                }

                if (!fold.Success)
                {
                    return new EvalValue.Unknown($"call '{helper.DeclaringType.FullName}::{helper.Name}' could not be statically evaluated: {fold.Error}");
                }

                return new EvalValue.Unknown($"call '{helper.DeclaringType.FullName}::{helper.Name}' returned no value");
            }

            if (element.ReturnType.FullName == "System.Void")
            {
                return new EvalValue.Unknown("void call");
            }

            string calleeName = element.DeclaringType is null
                ? name
                : $"{element.DeclaringType.FullName}::{name}";
            return new EvalValue.Unknown($"call to '{calleeName}' is not statically modelled");
        }

        private static bool? TryCompareMethodValues(EvalValue a, EvalValue b)
        {
            bool aKnown = a is EvalValue.Target or EvalValue.MethodHandle or EvalValue.Null;
            bool bKnown = b is EvalValue.Target or EvalValue.MethodHandle or EvalValue.Null;
            if (!aKnown || !bKnown)
            {
                return null;
            }

            if (a is EvalValue.Null || b is EvalValue.Null)
            {
                return a is EvalValue.Null && b is EvalValue.Null;
            }

            var ta = a switch
            {
                EvalValue.Target target => target.Spec,
                EvalValue.MethodHandle handle => TargetFromMethodRef(handle.Method),
                _ => null,
            };
            var tb = b switch
            {
                EvalValue.Target target => target.Spec,
                EvalValue.MethodHandle handle => TargetFromMethodRef(handle.Method),
                _ => null,
            };
            return ValueOps.TargetEquals(ta, tb);
        }

        private EvalValue EvaluateAccessToolsCall(string name, List<EvalValue> args, EvalState state)
        {
            if (name == "AllTypes" && args.Count == 0)
            {
                var types = new List<TypeDefinition>();
                foreach (var assembly in GetResolvableAssemblies())
                {
                    types.AddRange(EnumerateTypes(assembly.MainModule));
                }

                return MakeTypeCollection(types, state);
            }

            if (name == "TypeByName" && args.Count == 1)
            {
                if (args[0] is EvalValue.Str typeName)
                {
                    return new EvalValue.TypeRef(ParseTypeName(typeName.Value));
                }

                return new EvalValue.Unknown("AccessTools.TypeByName argument is not a constant string");
            }

            bool declaredOnly = name.StartsWith("Declared", StringComparison.Ordinal);
            string baseName = declaredOnly ? name["Declared".Length..] : name;

            if (baseName is "Method" && (args.Count == 4 || args.Count == 3))
            {
                EvalTypeRef? declaringType = null;
                string? methodName = null;
                EvalValue parametersValue;
                EvalValue genericsValue;
                if (args.Count == 4)
                {
                    if (!TryGetTypeValue(state, args[0], out declaringType, out string? typeReason))
                    {
                        return new EvalValue.Unknown($"AccessTools.{name} declaring type could not be statically resolved: {typeReason}");
                    }

                    if (!TryGetString(args[1], out methodName, out string? nameReason))
                    {
                        return new EvalValue.Unknown($"AccessTools.{name} method name could not be statically resolved: {nameReason}");
                    }

                    parametersValue = args[2];
                    genericsValue = args[3];
                }
                else
                {
                    if (!TryGetString(args[0], out string? typeColonMethod, out string? stringReason))
                    {
                        return new EvalValue.Unknown($"AccessTools.{name} type/method string could not be statically resolved: {stringReason}");
                    }

                    if (!TryParseTypeColonMember(typeColonMethod!, out var parsedType, out var parsedMember))
                    {
                        return new EvalValue.Unknown($"AccessTools.{name} string '{typeColonMethod}' is not a 'Type:Method' constant");
                    }

                    declaringType = parsedType;
                    methodName = parsedMember;
                    parametersValue = args[1];
                    genericsValue = args[2];
                }

                if (!TryGetTypeArray(state, parametersValue, out var parameters, out bool parametersNull, out string? paramsReason))
                {
                    return new EvalValue.Unknown($"AccessTools.{name} parameter types could not be statically resolved: {paramsReason}");
                }

                if (genericsValue is not EvalValue.Null and not EvalValue.Unknown)
                {
                    // Generic method instantiation: the target method is generic and the offline patcher rejects
                    // generic targets; record parameter types but keep the generic argument array out of the spec.
                    if (!TryGetTypeArray(state, genericsValue, out _, out _, out string? genericsReason))
                    {
                        return new EvalValue.Unknown($"AccessTools.{name} generic arguments could not be statically resolved: {genericsReason}");
                    }
                }
                else if (genericsValue is EvalValue.Unknown unknownGenerics)
                {
                    return new EvalValue.Unknown($"AccessTools.{name} generic arguments could not be statically resolved: {unknownGenerics.Reason}");
                }

                return new EvalValue.Target(new TargetSpec(
                    declaringType!,
                    methodName,
                    "Normal",
                    parametersNull ? null : parameters!.Select(t => t.Name).ToList(),
                    declaredOnly));
            }

            if (baseName is "PropertyGetter" or "PropertySetter")
            {
                string methodType = baseName == "PropertyGetter" ? "Getter" : "Setter";
                if (args.Count == 2)
                {
                    if (!TryGetTypeValue(state, args[0], out var declaringType, out string? typeReason))
                    {
                        return new EvalValue.Unknown($"AccessTools.{name} declaring type could not be statically resolved: {typeReason}");
                    }

                    if (!TryGetString(args[1], out var propertyName, out string? nameReason))
                    {
                        return new EvalValue.Unknown($"AccessTools.{name} property name could not be statically resolved: {nameReason}");
                    }

                    return new EvalValue.Target(new TargetSpec(declaringType!, propertyName, methodType, null, declaredOnly));
                }

                if (args.Count == 1)
                {
                    if (!TryGetString(args[0], out var typeColonProperty, out string? stringReason))
                    {
                        return new EvalValue.Unknown($"AccessTools.{name} type/property string could not be statically resolved: {stringReason}");
                    }

                    if (!TryParseTypeColonMember(typeColonProperty!, out var parsedType, out var parsedMember))
                    {
                        return new EvalValue.Unknown($"AccessTools.{name} string '{typeColonProperty}' is not a 'Type:Property' constant");
                    }

                    return new EvalValue.Target(new TargetSpec(parsedType!, parsedMember, methodType, null, declaredOnly));
                }
            }

            if (baseName == "Constructor" && args.Count == 3)
            {
                if (!TryGetTypeValue(state, args[0], out var declaringType, out string? typeReason))
                {
                    return new EvalValue.Unknown($"AccessTools.{name} declaring type could not be statically resolved: {typeReason}");
                }

                if (!TryGetTypeArray(state, args[1], out var parameters, out bool parametersNull, out string? paramsReason))
                {
                    return new EvalValue.Unknown($"AccessTools.{name} parameter types could not be statically resolved: {paramsReason}");
                }

                bool? searchForStatic = args[2] switch
                {
                    EvalValue.Int i => i.Value != 0,
                    EvalValue.Unknown => null,
                    _ => null,
                };
                if (searchForStatic is null)
                {
                    return new EvalValue.Unknown($"AccessTools.{name} searchForStatic flag is not a constant");
                }

                return new EvalValue.Target(new TargetSpec(
                    declaringType!,
                    null,
                    searchForStatic.Value ? "StaticConstructor" : "Constructor",
                    parametersNull ? null : parameters!.Select(t => t.Name).ToList(),
                    declaredOnly));
            }

            // DeclaredPropertyGetter/Setter is handled by baseName above; Indexer*/First*/Field* are not
            // MethodBase-producing calls we model.
            return new EvalValue.Unknown($"call to 'HarmonyLib.AccessTools::{name}' is not statically modelled");
        }

        private static bool TryParseTypeColonMember(string text, out EvalTypeRef? type, out string? member)
        {
            type = null;
            member = null;
            int colon = text.IndexOf(':');
            if (colon <= 0 || colon >= text.Length - 1)
            {
                return false;
            }

            string typePart = text[..colon];
            string memberPart = text[(colon + 1)..];
            if (memberPart.StartsWith(':'))
            {
                memberPart = memberPart[1..];
            }

            if (typePart.Length == 0 || memberPart.Length == 0)
            {
                return false;
            }

            type = ParseTypeName(typePart);
            member = memberPart;
            return true;
        }

        private static EvalTypeRef ParseTypeName(string raw)
        {
            string text = raw.Trim();
            int depth = 0;
            int split = -1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '[')
                {
                    depth++;
                }
                else if (c == ']')
                {
                    depth--;
                }
                else if (c == ',' && depth == 0)
                {
                    split = i;
                    break;
                }
            }

            if (split < 0)
            {
                return new EvalTypeRef(text, null);
            }

            string name = text[..split].Trim();
            string rest = text[(split + 1)..].Trim();
            int nextComma = rest.IndexOf(',');
            string assembly = (nextComma >= 0 ? rest[..nextComma] : rest).Trim();
            return new EvalTypeRef(name, assembly.Length == 0 ? null : assembly);
        }

        // --------------------------------------------------------------------------------------------------
        // Patch method resolution / HarmonyPatchInfo construction
        // --------------------------------------------------------------------------------------------------

        private bool TryResolvePatchMethod(HarmonyMethodSpec spec, out MethodDefinition? method, out string? reason)
        {
            method = null;
            reason = null;
            if (!string.IsNullOrEmpty(spec.Error))
            {
                reason = spec.Error;
                return false;
            }

            if (string.IsNullOrEmpty(spec.PatchTypeName))
            {
                reason = "HarmonyMethod does not specify a patch declaring type";
                return false;
            }

            if (string.IsNullOrEmpty(spec.PatchMethodName))
            {
                reason = "HarmonyMethod does not specify a patch method name";
                return false;
            }

            if (!string.IsNullOrEmpty(spec.PatchTypeAssembly) &&
                !string.Equals(spec.PatchTypeAssembly, _assemblyName, StringComparison.OrdinalIgnoreCase))
            {
                reason = $"patch type '{spec.PatchTypeName}' is declared in assembly '{spec.PatchTypeAssembly}', not the scanned mod assembly '{_assemblyName}'";
                return false;
            }

            var type = FindType(spec.PatchTypeName);
            if (type is null)
            {
                reason = $"patch type '{spec.PatchTypeName}' was not found in assembly '{_assemblyName}'";
                return false;
            }

            var candidates = FindPatchMethods(type, spec.PatchMethodName, spec.PatchParameterTypes);
            if (candidates.Count == 0)
            {
                reason = $"patch method '{type.FullName}::{spec.PatchMethodName}' was not found" +
                         (spec.PatchParameterTypes is null ? "" : $" with parameter types ({string.Join(", ", spec.PatchParameterTypes)})");
                return false;
            }

            if (candidates.Count > 1)
            {
                reason = $"patch method '{type.FullName}::{spec.PatchMethodName}' is ambiguous ({candidates.Count} overloads); specify argumentTypes in HarmonyMethod";
                return false;
            }

            method = candidates[0];
            return true;
        }

        private List<MethodDefinition> FindPatchMethods(TypeDefinition type, string name, IReadOnlyList<string>? parameterTypes)
        {
            var found = new List<MethodDefinition>();
            TypeDefinition? current = type;
            int guard = 0;
            while (current is not null && guard++ < 64)
            {
                foreach (var candidate in current.Methods)
                {
                    if (candidate.IsConstructor || candidate.Name != name)
                    {
                        continue;
                    }

                    if (parameterTypes is not null)
                    {
                        if (candidate.Parameters.Count != parameterTypes.Count)
                        {
                            continue;
                        }

                        bool match = true;
                        for (int i = 0; i < parameterTypes.Count; i++)
                        {
                            string actual = TypeCompat.Normalize(candidate.Parameters[i].ParameterType.FullName);
                            string expected = TypeCompat.Normalize(parameterTypes[i]);
                            // HarmonyMethod argumentTypes may use reflection Type names with '+' nested separators.
                            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                            {
                                match = false;
                                break;
                            }
                        }

                        if (!match)
                        {
                            continue;
                        }
                    }

                    found.Add(candidate);
                }

                if (found.Count > 0)
                {
                    break;
                }

                var baseReference = current.BaseType;
                if (baseReference is null)
                {
                    break;
                }

                var baseType = TypeCompat.Resolve(baseReference);
                if (baseType is null || baseType.Module != _module)
                {
                    break;
                }

                current = baseType;
            }

            return found;
        }

        private HarmonyPatchInfo BuildDynamicPatchInfo(
            MethodDefinition method,
            PatchKind kind,
            int? explicitPriority,
            List<string>? explicitBefore,
            List<string>? explicitAfter,
            string? explicitCategory,
            TargetSpec target,
            string? ownerId)
        {
            int priority = explicitPriority ?? HarmonyScanner.ReadPriority(method.CustomAttributes) ?? 400;
            List<string> before = explicitBefore ?? HarmonyScanner.ReadNameArray(method.CustomAttributes, HarmonyScanner.HarmonyBeforeAttribute) ?? [];
            List<string> after = explicitAfter ?? HarmonyScanner.ReadNameArray(method.CustomAttributes, HarmonyScanner.HarmonyAfterAttribute) ?? [];
            string? category = explicitCategory ?? HarmonyScanner.ReadCategory(method.CustomAttributes);
            var patchType = method.DeclaringType;

            var info = new HarmonyPatchInfo
            {
                SourceAssembly = _assemblyName,
                SourceAssemblyPath = _assemblyPath,
                SourceType = patchType.FullName,
                SourceMethod = method.Name,
                PatchMethodIsStatic = method.IsStatic,
                PatchKind = kind,
                Priority = priority,
                Before = before,
                After = after,
                HasRoleAttribute = false,
                Discovery = "dynamic",
                Category = category,
                TargetTypeName = target.Type.Name,
                TargetAssembly = target.Type.Assembly,
                TargetAssemblyQualifiedName = target.Type.Assembly is null
                    ? target.Type.Name
                    : target.Type.Name + ", " + target.Type.Assembly,
                TargetMethodName = target.MethodName,
                TargetMethodType = target.MethodType,
                TargetParameterTypes = target.ParameterTypes is null ? [] : [.. target.ParameterTypes],
                TargetParameterTypesSpecified = target.ParameterTypes is not null,
                TargetDeclaredOnly = target.DeclaredOnly,
                HarmonyOwnerId = ownerId,
                PatchReturnType = method.ReturnType.FullName,
                PatchParameterTypes = method.Parameters.Select(p => p.ParameterType.FullName).ToList(),
                ParameterNames = method.Parameters.Select(p => p.Name).ToList(),
                ArgumentNames = method.Parameters
                    .Select(p => p.Name)
                    .Where(n => n.StartsWith("__", StringComparison.Ordinal))
                    .ToList(),
                OriginalInstructions = method.HasBody ? IlFormatting.DumpInstructions(method.Body) : [],
            };
            return info;
        }

        private static Dictionary<int, CellState> CollectReferencedCells(EvalState state, EvalValue[] values)
        {
            var result = new Dictionary<int, CellState>();
            var pending = new Stack<EvalValue>();
            foreach (var value in values)
            {
                pending.Push(value);
            }

            while (pending.Count > 0)
            {
                var value = pending.Pop();
                if (value is not EvalValue.Cell cell || result.ContainsKey(cell.Id) ||
                    !state.Cells.TryGetValue(cell.Id, out var cellState))
                {
                    continue;
                }

                result[cell.Id] = cellState.Clone();
                switch (cellState)
                {
                    case ArrayCell arrayCell:
                        foreach (var item in arrayCell.Items.Values)
                        {
                            pending.Push(item);
                        }

                        break;
                    case CollectionCell collectionCell:
                        foreach (var item in collectionCell.Items)
                        {
                            pending.Push(item);
                        }

                        break;
                    case HarmonyMethodCell harmonyMethod:
                        pending.Push(harmonyMethod.Spec.PriorityValue);
                        pending.Push(harmonyMethod.Spec.BeforeValue);
                        pending.Push(harmonyMethod.Spec.AfterValue);
                        break;
                    case ProcessorCell processor:
                        pending.Push(processor.Target);
                        break;
                }
            }

            return result;
        }

        private bool IsSameOrDerivedFrom(string? typeName, string? baseFullName)
        {
            if (string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(baseFullName))
            {
                return false;
            }

            var current = FindType(typeName);
            int guard = 0;
            while (current is not null && guard++ < 64)
            {
                if (string.Equals(current.FullName.Replace('+', '/'), baseFullName.Replace('+', '/'), StringComparison.Ordinal))
                {
                    return true;
                }

                var baseReference = current.BaseType;
                if (baseReference is null)
                {
                    break;
                }

                current = baseReference is TypeDefinition definition ? definition : FindType(baseReference.FullName);
            }

            return false;
        }

        private TypeDefinition? FindType(string name)
        {
            string normalized = name.Replace('+', '/');
            int comma = normalized.IndexOf(',');
            if (comma >= 0)
            {
                normalized = normalized[..comma].Trim();
            }

            if (_typesByName.TryGetValue(normalized, out var type))
            {
                return type;
            }

            foreach (var candidate in _typesByName)
            {
                if (string.Equals(candidate.Key.Replace('+', '/'), normalized, StringComparison.Ordinal))
                {
                    return candidate.Value;
                }
            }

            return null;
        }

        private readonly Dictionary<MethodDefinition, bool> _containsPatchCallCache = [];

        private bool ContainsPatchCall(MethodDefinition method)
        {
            if (_containsPatchCallCache.TryGetValue(method, out bool cached))
            {
                return cached;
            }

            // Guard against recursive helper cycles while computing the transitive answer.
            _containsPatchCallCache[method] = false;
            bool result = false;
            if (method.HasBody)
            {
                foreach (var ins in method.Body.Instructions)
                {
                    if (ins.OpCode.Code is not (Code.Call or Code.Callvirt) ||
                        ins.Operand is not MethodReference called)
                    {
                        continue;
                    }

                    var element = called is GenericInstanceMethod gim ? gim.ElementMethod : called;
                    if (IsPatchApiCall(element, out _))
                    {
                        result = true;
                        break;
                    }

                    var nested = TryResolveSameModuleMethod(called);
                    if (nested is not null && !ReferenceEquals(nested, method) && ContainsPatchCall(nested))
                    {
                        result = true;
                        break;
                    }
                }
            }

            _containsPatchCallCache[method] = result;
            return result;
        }

        /// <summary>
        /// Recognizes helpers of the shape <c>static IEnumerable&lt;Type&gt;/Type[] GetAllSubclassTypes(Type)</c>
        /// that enumerate loaded assemblies and filter with <c>IsSubclassOf</c>/<c>IsAssignableFrom</c>.
        /// </summary>
        private bool TryEvaluateSubclassHelper(MethodDefinition helper, List<EvalValue> args, EvalState state, out EvalValue result)
        {
            result = null!;
            if (!helper.IsStatic || helper.HasThis || helper.Parameters.Count != 1 || args.Count != 1)
            {
                return false;
            }

            string returnTypeName = helper.ReturnType.FullName;
            bool returnsTypes = returnTypeName.Contains("System.Type", StringComparison.Ordinal) ||
                                returnTypeName.Contains("IEnumerable", StringComparison.Ordinal);
            if (!returnsTypes || !helper.HasBody)
            {
                return false;
            }

            if (!TryGetTypeValue(state, args[0], out var baseType, out _))
            {
                return false;
            }

            bool filtersSubclasses = false;
            foreach (var ins in helper.Body.Instructions)
            {
                if (ins.OpCode.Code is Code.Call or Code.Callvirt &&
                    ins.Operand is MethodReference called &&
                    called.DeclaringType?.FullName == "System.Type" &&
                    called.Name is "IsSubclassOf" or "IsAssignableFrom")
                {
                    filtersSubclasses = true;
                    break;
                }
            }

            if (!filtersSubclasses)
            {
                return false;
            }

            var candidates = new List<TypeDefinition>();
            foreach (var assembly in GetResolvableAssemblies())
            {
                foreach (var type in EnumerateTypes(assembly.MainModule))
                {
                    if (type.FullName == "<Module>" ||
                        string.Equals(type.FullName, baseType!.Name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var candidateRef = new EvalTypeRef(type.FullName, GetAssemblyName(type));
                    if (IsAssignableType(baseType!, candidateRef))
                    {
                        candidates.Add(type);
                    }
                }
            }

            result = MakeTypeCollection(candidates, state);
            return true;
        }

        private readonly Dictionary<MethodDefinition, Dictionary<int, List<TargetSpec>>> _loopTargetCache = [];

        /// <summary>
        /// Resolves Harmony.Patch targets computed inside <c>foreach (Type t in AccessTools.AllTypes()/mod.GetAllSubclassTypes(...))</c>
        /// loops by structural IL analysis: filter base type from <c>IsAssignableFrom</c>/<c>IsSubclassOf</c>,
        /// method name/parameter types from <c>AccessTools.Method(t, "name", ...)</c>, candidate types from the
        /// referenced target assemblies.
        /// </summary>
        private bool TryGetLoopTargets(MethodDefinition method, int patchOffset, out List<TargetSpec> targets)
        {
            if (!_loopTargetCache.TryGetValue(method, out var byOffset))
            {
                byOffset = AnalyzeLoopTargets(method);
                _loopTargetCache[method] = byOffset;
            }

            return byOffset.TryGetValue(patchOffset, out targets!);
        }

        private Dictionary<int, List<TargetSpec>> AnalyzeLoopTargets(MethodDefinition method)
        {
            var result = new Dictionary<int, List<TargetSpec>>();
            if (!method.HasBody)
            {
                return result;
            }

            var instructions = method.Body.Instructions;
            var filters = new List<(EvalTypeRef Type, bool IncludeBase)>();
            bool sawAllTypes = false;
            for (int i = 0; i < instructions.Count; i++)
            {
                var ins = instructions[i];
                if (ins.OpCode.Code is not (Code.Call or Code.Callvirt) || ins.Operand is not MethodReference called)
                {
                    continue;
                }

                string declaring = called.DeclaringType?.FullName ?? "";
                if ((declaring == "HarmonyLib.AccessTools" && called.Name == "AllTypes") ||
                    (declaring == "System.Type" && called.Name == "GetTypes" && called.Parameters.Count == 0))
                {
                    sawAllTypes = true;
                }

                if (declaring == "System.Type" && called.Name is "IsAssignableFrom" or "IsSubclassOf" &&
                    TryExtractTypeTokenBefore(instructions, i, out var filterType) && filterType is not null)
                {
                    filters.Add((new EvalTypeRef(filterType.FullName, GetAssemblyName(filterType)), called.Name == "IsAssignableFrom"));
                }
            }

            // Mod helper like Utility.GetAllSubclassTypes(typeof(Furniture)): a static Type-collection
            // helper whose body filters with IsSubclassOf/IsAssignableFrom.
            for (int i = 0; i < instructions.Count; i++)
            {
                var ins = instructions[i];
                if (ins.OpCode.Code is not (Code.Call or Code.Callvirt) || ins.Operand is not MethodReference called)
                {
                    continue;
                }

                var helper = TryResolveSameModuleMethod(called);
                if (helper is null || !helper.IsStatic || helper.Parameters.Count != 1 || !IsTypeCollectionReturn(helper.ReturnType))
                {
                    continue;
                }

                bool filtersInside = helper.DeclaringType.Methods.Any(candidate =>
                    candidate.HasBody && candidate.Body.Instructions.Any(bodyIns =>
                        bodyIns.OpCode.Code is Code.Call or Code.Callvirt &&
                        bodyIns.Operand is MethodReference bodyCalled &&
                        bodyCalled.DeclaringType?.FullName == "System.Type" &&
                        bodyCalled.Name is "IsSubclassOf" or "IsAssignableFrom"));
                if (!filtersInside && !helper.Name.Contains("Subclass", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!TryExtractTypeTokenBefore(instructions, i, out var helperBase) || helperBase is null)
                {
                    continue;
                }

                filters.Add((new EvalTypeRef(helperBase.FullName, GetAssemblyName(helperBase)), IncludeBase: false));
            }

            if (filters.Count == 0 && !sawAllTypes)
            {
                return result;
            }

            for (int i = 0; i < instructions.Count; i++)
            {
                var ins = instructions[i];
                if (ins.OpCode.Code is not (Code.Call or Code.Callvirt) || ins.Operand is not MethodReference called)
                {
                    continue;
                }

                if (called.DeclaringType?.FullName != "HarmonyLib.AccessTools" ||
                    called.Name is not ("Method" or "DeclaredMethod") ||
                    called.Parameters.Count < 3)
                {
                    continue;
                }

                if (!TryExtractDynamicAccessToolsCall(instructions, i, out string methodName, out var parameterTypes, out bool declaredOnly))
                {
                    continue;
                }

                int patchIndex = -1;
                for (int j = i + 1; j < instructions.Count; j++)
                {
                    if (instructions[j].OpCode.Code is Code.Call or Code.Callvirt &&
                        instructions[j].Operand is MethodReference patchCalled &&
                        IsPatchApiCall(patchCalled, out _))
                    {
                        patchIndex = j;
                        break;
                    }
                }

                if (patchIndex < 0)
                {
                    continue;
                }

                var targets = ResolveLoopTargets(filters, sawAllTypes, methodName, parameterTypes, declaredOnly);
                if (targets.Count > 0)
                {
                    result[instructions[patchIndex].Offset] = targets;
                }
            }

            return result;
        }

        private readonly Dictionary<MethodDefinition, Dictionary<int, List<(TargetSpec Target, List<(string Kind, HarmonyMethodSpec Spec)> Slots)>>> _tupleLoopCache = [];

        /// <summary>
        /// Recognizes loops over a literal list of <c>(string methodName, Type targetType, Type patchType)</c>
        /// tuples that resolve targets with <c>GetMethods(...).Find(m =&gt; m.Name == tuple.Item1)</c> and patch
        /// Prefix/Postfix methods at runtime (the BetterJunimos registration shape).
        /// </summary>
        private bool TryGetTupleLoopResolutions(
            MethodDefinition method,
            int patchOffset,
            out List<(TargetSpec Target, List<(string Kind, HarmonyMethodSpec Spec)> Slots)> resolutions)
        {
            if (!_tupleLoopCache.TryGetValue(method, out var byOffset))
            {
                byOffset = AnalyzeTupleLoopResolutions(method);
                _tupleLoopCache[method] = byOffset;
            }

            return byOffset.TryGetValue(patchOffset, out resolutions!);
        }

        private Dictionary<int, List<(TargetSpec Target, List<(string Kind, HarmonyMethodSpec Spec)> Slots)>> AnalyzeTupleLoopResolutions(MethodDefinition method)
        {
            var result = new Dictionary<int, List<(TargetSpec Target, List<(string Kind, HarmonyMethodSpec Spec)> Slots)>>();
            if (!method.HasBody)
            {
                return result;
            }

            var instructions = method.Body.Instructions;
            var localTypes = new Dictionary<int, TypeReference>();
            for (int i = 0; i < instructions.Count; i++)
            {
                if (instructions[i].OpCode.Code is Code.Call or Code.Callvirt &&
                    instructions[i].Operand is MethodReference called &&
                    called.DeclaringType?.FullName == "System.Type" && called.Name == "GetTypeFromHandle" &&
                    i > 0 && instructions[i - 1].OpCode.Code == Code.Ldtoken &&
                    instructions[i - 1].Operand is TypeReference tokenType &&
                    i + 1 < instructions.Count && TryGetStlocIndex(instructions[i + 1], out int localIndex))
                {
                    localTypes[localIndex] = tokenType;
                }
            }

            var tuples = new List<(string MethodName, TypeReference TargetType, TypeReference PatchType)>();
            for (int i = 0; i < instructions.Count; i++)
            {
                if (instructions[i].OpCode.Code is not (Code.Call or Code.Callvirt) ||
                    instructions[i].Operand is not MethodReference called)
                {
                    continue;
                }

                var element = called is GenericInstanceMethod generic ? generic.ElementMethod : called;
                if (element.Parameters.Count != 4 ||
                    !element.Parameters[0].ParameterType.FullName.StartsWith("System.Collections.Generic.IList`1", StringComparison.Ordinal) ||
                    !element.Parameters[0].ParameterType.FullName.Contains("System.Tuple`3", StringComparison.Ordinal))
                {
                    continue;
                }

                int ldstrIndex = -1;
                for (int j = i - 1; j >= Math.Max(0, i - 30); j--)
                {
                    if (instructions[j].OpCode.Code == Code.Ldstr && instructions[j].Operand is string)
                    {
                        ldstrIndex = j;
                        break;
                    }
                }

                if (ldstrIndex < 0 || instructions[ldstrIndex].Operand is not string methodName)
                {
                    continue;
                }

                var producers = new List<TypeReference>();
                for (int j = ldstrIndex + 1; j < i; j++)
                {
                    var ins = instructions[j];
                    if (ins.OpCode.Code == Code.Ldtoken && ins.Operand is TypeReference directType &&
                        j + 1 < i && instructions[j + 1].OpCode.Code is Code.Call or Code.Callvirt &&
                        instructions[j + 1].Operand is MethodReference handle &&
                        handle.DeclaringType?.FullName == "System.Type" && handle.Name == "GetTypeFromHandle")
                    {
                        producers.Add(directType);
                        continue;
                    }

                    if (TryGetLdlocIndex(ins, out int localIndex) && localTypes.TryGetValue(localIndex, out var localType))
                    {
                        producers.Add(localType);
                    }
                }

                if (producers.Count >= 2)
                {
                    tuples.Add((methodName, producers[0], producers[1]));
                }
            }

            if (tuples.Count == 0)
            {
                return result;
            }

            var resolutions = new List<(TargetSpec Target, List<(string Kind, HarmonyMethodSpec Spec)> Slots)>();
            foreach (var (methodName, targetTypeRef, patchTypeRef) in tuples)
            {
                var targetTypeDef = ResolveTypeDefinition(new EvalTypeRef(targetTypeRef.FullName, GetAssemblyName(targetTypeRef)));
                if (targetTypeDef is null)
                {
                    continue;
                }

                var targetTypeEval = new EvalTypeRef(targetTypeDef.FullName, GetAssemblyName(targetTypeDef));
                var candidates = GetTypeMethods(targetTypeEval, 0x14 /* Instance | Public */, hasFlags: true)
                    .Where(m => !m.IsConstructor && m.Name == methodName)
                    .ToList();
                if (candidates.Count == 0)
                {
                    continue;
                }

                var chosen = candidates[0];
                var targetSpec = new TargetSpec(
                    new EvalTypeRef(chosen.DeclaringType.FullName, GetAssemblyName(chosen.DeclaringType)),
                    chosen.Name,
                    "Normal",
                    chosen.Parameters.Select(p => TypeCompat.Normalize(p.ParameterType.FullName)).ToList(),
                    DeclaredOnly: false);

                var patchTypeDef = FindTypeInModule(_module, patchTypeRef.FullName);
                if (patchTypeDef is null)
                {
                    continue;
                }

                var slots = new List<(string Kind, HarmonyMethodSpec Spec)>();
                foreach (string kindName in new[] { "Prefix", "Postfix" })
                {
                    var patchMethod = patchTypeDef.Methods.FirstOrDefault(m => m.IsStatic && !m.IsConstructor && m.Name == kindName);
                    if (patchMethod is null)
                    {
                        continue;
                    }

                    slots.Add((kindName.ToLowerInvariant(), new HarmonyMethodSpec
                    {
                        PatchTypeName = patchTypeDef.FullName,
                        PatchTypeAssembly = _assemblyName,
                        PatchMethodName = patchMethod.Name,
                    }));
                }

                if (slots.Count > 0)
                {
                    resolutions.Add((targetSpec, slots));
                }
            }

            if (resolutions.Count == 0)
            {
                return result;
            }

            foreach (var ins in instructions)
            {
                if (ins.OpCode.Code is Code.Call or Code.Callvirt &&
                    ins.Operand is MethodReference called &&
                    IsPatchApiCall(called, out _))
                {
                    result[ins.Offset] = resolutions;
                }
            }

            return result;
        }

        private static bool TryGetStlocIndex(Instruction instruction, out int index)
        {
            switch (instruction.OpCode.Code)
            {
                case Code.Stloc_0: index = 0; return true;
                case Code.Stloc_1: index = 1; return true;
                case Code.Stloc_2: index = 2; return true;
                case Code.Stloc_3: index = 3; return true;
                case Code.Stloc_S:
                case Code.Stloc:
                    index = instruction.Operand is VariableDefinition variable ? variable.Index : -1;
                    return index >= 0;
                default:
                    index = -1;
                    return false;
            }
        }

        private static bool TryGetLdlocIndex(Instruction instruction, out int index)
        {
            switch (instruction.OpCode.Code)
            {
                case Code.Ldloc_0: index = 0; return true;
                case Code.Ldloc_1: index = 1; return true;
                case Code.Ldloc_2: index = 2; return true;
                case Code.Ldloc_3: index = 3; return true;
                case Code.Ldloc_S:
                case Code.Ldloc:
                    index = instruction.Operand is VariableDefinition variable ? variable.Index : -1;
                    return index >= 0;
                default:
                    index = -1;
                    return false;
            }
        }

        private static bool IsTypeCollectionReturn(TypeReference returnType)
        {
            if (returnType is ArrayType array)
            {
                return array.ElementType.FullName == "System.Type";
            }

            if (returnType is GenericInstanceType generic &&
                generic.ElementType.FullName is "System.Collections.Generic.IEnumerable`1" or
                    "System.Collections.Generic.List`1" or
                    "System.Collections.Generic.IList`1" or
                    "System.Collections.Generic.ICollection`1" or
                    "System.Collections.Generic.IReadOnlyList`1" or
                    "System.Collections.Generic.IReadOnlyCollection`1")
            {
                return generic.GenericArguments.Count == 1 && generic.GenericArguments[0].FullName == "System.Type";
            }

            return false;
        }

        private bool TryExtractTypeTokenBefore(IList<Instruction> instructions, int callIndex, out TypeReference? type)
        {
            type = null;
            int lower = Math.Max(0, callIndex - 8);
            for (int i = callIndex - 1; i >= lower; i--)
            {
                var ins = instructions[i];
                if (ins.OpCode.Code is Code.Call or Code.Callvirt &&
                    ins.Operand is MethodReference called &&
                    called.DeclaringType?.FullName == "System.Type" && called.Name == "GetTypeFromHandle" &&
                    i - 1 >= 0 && instructions[i - 1].OpCode.Code == Code.Ldtoken &&
                    instructions[i - 1].Operand is TypeReference tokenType)
                {
                    type = tokenType;
                    return true;
                }
            }

            return false;
        }

        private static bool TryExtractDynamicAccessToolsCall(
            IList<Instruction> instructions,
            int callIndex,
            out string methodName,
            out List<string>? parameterTypes,
            out bool declaredOnly)
        {
            methodName = "";
            parameterTypes = null;
            declaredOnly = false;
            var call = instructions[callIndex];
            if (call.Operand is MethodReference called)
            {
                declaredOnly = called.Name.StartsWith("Declared", StringComparison.Ordinal);
            }

            int ldstrIndex = -1;
            int lower = Math.Max(0, callIndex - 60);
            for (int i = callIndex - 1; i >= lower; i--)
            {
                if (instructions[i].OpCode.Code == Code.Ldstr && instructions[i].Operand is string text)
                {
                    ldstrIndex = i;
                    methodName = text;
                    break;
                }
            }

            if (ldstrIndex < 0 || string.IsNullOrEmpty(methodName))
            {
                return false;
            }

            // The first argument (a Type) must be a loop variable loaded with ldloc/ldarg, not typeof(...).
            if (ldstrIndex == 0)
            {
                return false;
            }

            var typeLoader = instructions[ldstrIndex - 1].OpCode.Code;
            bool dynamicType = typeLoader is Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3
                or Code.Ldarg or Code.Ldarg_S or Code.Ldarg_0 or Code.Ldarg_1 or Code.Ldarg_2 or Code.Ldarg_3;
            if (!dynamicType)
            {
                return false;
            }

            // AccessTools.Method(type, name, Type[] parameters, Type[] generics): collect any typeof(...)
            // token passed as a parameter type array element between the name literal and the call.
            var paramTypes = new List<string>();
            for (int i = ldstrIndex + 1; i < callIndex; i++)
            {
                if (instructions[i].OpCode.Code == Code.Ldtoken && instructions[i].Operand is TypeReference paramType &&
                    i + 1 < callIndex && instructions[i + 1].OpCode.Code is Code.Call or Code.Callvirt &&
                    instructions[i + 1].Operand is MethodReference handleCall &&
                    handleCall.DeclaringType?.FullName == "System.Type" && handleCall.Name == "GetTypeFromHandle")
                {
                    paramTypes.Add(paramType.FullName);
                }
            }

            parameterTypes = paramTypes;
            return true;
        }

        private List<TargetSpec> ResolveLoopTargets(
            List<(EvalTypeRef Type, bool IncludeBase)> filters,
            bool sawAllTypes,
            string methodName,
            List<string>? parameterTypes,
            bool declaredOnly)
        {
            var candidateTypes = new List<TypeDefinition>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (filters.Count > 0)
            {
                foreach (var filter in filters)
                {
                    foreach (var assembly in GetResolvableAssemblies())
                    {
                        foreach (var type in EnumerateTypes(assembly.MainModule))
                        {
                            if (type.FullName == "<Module>")
                            {
                                continue;
                            }

                            string fullName = type.FullName.Replace('+', '/');
                            var candidateRef = new EvalTypeRef(type.FullName, GetAssemblyName(type));
                            bool same = string.Equals(fullName, filter.Type.Name.Replace('+', '/'), StringComparison.Ordinal);
                            if (same ? !filter.IncludeBase : !IsAssignableType(filter.Type, candidateRef))
                            {
                                continue;
                            }

                            if (seen.Add(fullName))
                            {
                                candidateTypes.Add(type);
                            }
                        }
                    }
                }
            }
            else if (sawAllTypes)
            {
                foreach (var assembly in GetResolvableAssemblies())
                {
                    foreach (var type in EnumerateTypes(assembly.MainModule))
                    {
                        if (type.FullName != "<Module>" && seen.Add(type.FullName.Replace('+', '/')))
                        {
                            candidateTypes.Add(type);
                        }
                    }
                }
            }

            var declaringTypes = new List<TypeDefinition>();
            var seenDeclaring = new HashSet<string>(StringComparer.Ordinal);
            foreach (var candidate in candidateTypes)
            {
                var found = FindLoopMethod(candidate, methodName, parameterTypes, declaredOnly);
                if (found is not null && seenDeclaring.Add(found.DeclaringType.FullName))
                {
                    declaringTypes.Add(found.DeclaringType);
                }
            }

            var result = new List<TargetSpec>();
            foreach (var declaring in declaringTypes)
            {
                result.Add(new TargetSpec(
                    new EvalTypeRef(declaring.FullName, GetAssemblyName(declaring)),
                    methodName,
                    "Normal",
                    parameterTypes is { Count: > 0 } ? parameterTypes : null,
                    declaredOnly));
            }

            return result;
        }

        private MethodDefinition? FindLoopMethod(TypeDefinition type, string methodName, List<string>? parameterTypes, bool declaredOnly)
        {
            TypeDefinition? current = type;
            int guard = 0;
            while (current is not null && guard++ < 64)
            {
                var matches = new List<MethodDefinition>();
                foreach (var candidate in current.Methods)
                {
                    if (candidate.IsConstructor || candidate.Name != methodName)
                    {
                        continue;
                    }

                    if (parameterTypes is not null && parameterTypes.Count > 0)
                    {
                        if (candidate.Parameters.Count != parameterTypes.Count)
                        {
                            continue;
                        }

                        bool match = true;
                        for (int i = 0; i < parameterTypes.Count; i++)
                        {
                            if (!string.Equals(
                                    TypeCompat.Normalize(candidate.Parameters[i].ParameterType.FullName),
                                    TypeCompat.Normalize(parameterTypes[i]),
                                    StringComparison.Ordinal))
                            {
                                match = false;
                                break;
                            }
                        }

                        if (!match)
                        {
                            continue;
                        }
                    }

                    matches.Add(candidate);
                }

                if (matches.Count == 1)
                {
                    return matches[0];
                }

                if (matches.Count > 1)
                {
                    return null; // overloaded: AccessTools.Method with null argumentTypes would be ambiguous
                }

                if (declaredOnly)
                {
                    break;
                }

                var baseReference = current.BaseType;
                if (baseReference is null)
                {
                    break;
                }

                current = baseReference is TypeDefinition definition
                    ? definition
                    : ResolveTypeDefinition(new EvalTypeRef(baseReference.FullName, GetAssemblyName(baseReference)));
            }

            return null;
        }

        private MethodDefinition? TryResolveSameModuleMethod(MethodReference called)
        {
            var element = called is GenericInstanceMethod gim ? gim.ElementMethod : called;
            if (element is MethodDefinition definition)
            {
                return definition.Module == _module ? definition : null;
            }

            if (element.DeclaringType is null)
            {
                return null;
            }

            TypeReference declaring = element.DeclaringType;
            while (declaring is TypeSpecification specification)
            {
                declaring = specification.ElementType;
            }

            TypeDefinition? type = declaring switch
            {
                TypeDefinition td when td.Module == _module => td,
                _ => FindType(declaring.FullName),
            };
            if (type is null)
            {
                return null;
            }

            foreach (var candidate in type.Methods)
            {
                if (candidate.Name != element.Name || candidate.Parameters.Count != element.Parameters.Count)
                {
                    continue;
                }

                bool match = true;
                for (int i = 0; i < candidate.Parameters.Count; i++)
                {
                    if (!string.Equals(
                            TypeCompat.Normalize(candidate.Parameters[i].ParameterType.FullName),
                            TypeCompat.Normalize(element.Parameters[i].ParameterType.FullName),
                            StringComparison.Ordinal))
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    return candidate;
                }
            }

            return null;
        }

        private Dictionary<string, EvalTypeRef>? BuildGenericMap(
            MethodReference called,
            MethodDefinition helper,
            IReadOnlyDictionary<string, EvalTypeRef>? callerMap)
        {
            Dictionary<string, EvalTypeRef>? map = null;
            if (called is GenericInstanceMethod generic && generic.GenericArguments.Count == helper.GenericParameters.Count)
            {
                map = [];
                for (int i = 0; i < generic.GenericArguments.Count; i++)
                {
                    var resolved = ToEvalType(generic.GenericArguments[i], callerMap);
                    if (resolved is null)
                    {
                        return null;
                    }

                    map["m" + i] = resolved;
                }
            }

            if (called.DeclaringType is GenericInstanceType declaringInstance &&
                helper.DeclaringType.HasGenericParameters &&
                declaringInstance.GenericArguments.Count == helper.DeclaringType.GenericParameters.Count)
            {
                map ??= [];
                for (int i = 0; i < declaringInstance.GenericArguments.Count; i++)
                {
                    var resolved = ToEvalType(declaringInstance.GenericArguments[i], callerMap);
                    if (resolved is null)
                    {
                        return null;
                    }

                    map["t" + i] = resolved;
                }
            }

            return map;
        }

        private EvalTypeRef? ToEvalType(TypeReference type, IReadOnlyDictionary<string, EvalTypeRef>? genericMap)
        {
            switch (type)
            {
                case GenericParameter genericParameter:
                {
                    string key = (genericParameter.Type == GenericParameterType.Method ? "m" : "t") +
                                 genericParameter.Position.ToString(CultureInfo.InvariantCulture);
                    if (genericMap is not null && genericMap.TryGetValue(key, out var mapped))
                    {
                        return mapped;
                    }

                    return null;
                }
                case RequiredModifierType required:
                    return ToEvalType(required.ElementType, genericMap);
                case OptionalModifierType optional:
                    return ToEvalType(optional.ElementType, genericMap);
                case PinnedType pinned:
                    return ToEvalType(pinned.ElementType, genericMap);
                case ByReferenceType byReference:
                {
                    var element = ToEvalType(byReference.ElementType, genericMap);
                    return element is null ? null : new EvalTypeRef(element.Name + "&", element.Assembly);
                }
                case PointerType pointer:
                {
                    var element = ToEvalType(pointer.ElementType, genericMap);
                    return element is null ? null : new EvalTypeRef(element.Name + "*", element.Assembly);
                }
                case ArrayType array:
                {
                    var element = ToEvalType(array.ElementType, genericMap);
                    if (element is null)
                    {
                        return null;
                    }

                    string suffix = array.IsVector ? "[]" : "[" + new string(',', Math.Max(0, array.Rank - 1)) + "]";
                    return new EvalTypeRef(element.Name + suffix, element.Assembly);
                }
                case GenericInstanceType genericInstance:
                {
                    var element = ToEvalType(genericInstance.ElementType, genericMap);
                    if (element is null)
                    {
                        return null;
                    }

                    var arguments = new List<string>(genericInstance.GenericArguments.Count);
                    foreach (var argument in genericInstance.GenericArguments)
                    {
                        var resolvedArgument = ToEvalType(argument, genericMap);
                        if (resolvedArgument is null)
                        {
                            return null;
                        }

                        arguments.Add(resolvedArgument.Name);
                    }

                    return new EvalTypeRef(element.Name + "<" + string.Join(",", arguments) + ">", element.Assembly);
                }
                case FunctionPointerType:
                    return null;
                default:
                    return new EvalTypeRef(type.FullName, GetAssemblyName(type));
            }
        }

        private static string? GetAssemblyName(TypeReference type)
        {
            TypeReference current = type;
            while (current is TypeSpecification specification)
            {
                current = specification.ElementType;
            }

            if (current is TypeDefinition definition)
            {
                return definition.Module.Assembly?.Name.Name;
            }

            return current.Scope switch
            {
                AssemblyNameReference assemblyName => assemblyName.Name,
                ModuleDefinition module => module.Assembly?.Name.Name,
                _ => null,
            };
        }

        private static IEnumerable<TypeDefinition> EnumerateTypes(ModuleDefinition module)
        {
            foreach (var type in module.Types)
            {
                foreach (var item in EnumerateTypeAndNested(type))
                {
                    yield return item;
                }
            }

            static IEnumerable<TypeDefinition> EnumerateTypeAndNested(TypeDefinition type)
            {
                yield return type;
                foreach (var nested in type.NestedTypes)
                {
                    foreach (var item in EnumerateTypeAndNested(nested))
                    {
                        yield return item;
                    }
                }
            }
        }

        private static bool IsInGenericType(TypeDefinition type)
        {
            TypeDefinition? current = type;
            while (current is not null)
            {
                if (current.HasGenericParameters)
                {
                    return true;
                }

                current = current.DeclaringType;
            }

            return false;
        }

        private sealed class Frame
        {
            public Frame(
                MethodDefinition method,
                EvalValue[] args,
                IReadOnlyDictionary<string, EvalTypeRef>? genericMap,
                bool collectSites,
                int depth,
                HashSet<int>? recordedOffsets,
                FoldResult result)
            {
                Method = method;
                Args = args;
                HasThis = method.HasThis;
                GenericMap = genericMap;
                CollectSites = collectSites;
                Depth = depth;
                RecordedOffsets = recordedOffsets;
                Result = result;
            }

            public MethodDefinition Method { get; }

            public bool HasThis { get; }

            public EvalValue[] Args { get; }

            public IReadOnlyDictionary<string, EvalTypeRef>? GenericMap { get; }

            public bool CollectSites { get; }

            public int Depth { get; }

            public HashSet<int>? RecordedOffsets { get; }

            public FoldResult Result { get; }

            public string ModuleAssemblyName => Method.Module.Assembly?.Name.Name ?? "";

            public string? AssemblyPath => null;
        }
    }
}
