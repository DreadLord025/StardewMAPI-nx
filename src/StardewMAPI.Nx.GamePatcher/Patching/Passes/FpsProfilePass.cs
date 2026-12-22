using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Diagnostic-only, opt-in pass: adds a lightweight per-frame CPU profiler to the game loop so a
/// hardware build can show where a frame goes (update vs draw, lighting, location draw/update,
/// HUD, weather, ...) together with the GC collection counts.
/// <para>
/// It adds one helper type, <c>StardewMAPI.Nx.Diagnostics.FpsProfile</c> (no new assembly
/// reference: only <c>System.Diagnostics.Stopwatch</c>, <c>System.GC</c>, <c>System.Console</c>
/// and <c>System.String</c> members that the game assembly already references; the helper is
/// AOT-compiled with the game assembly like the <c>save-timing</c> helper), with:
/// </para>
/// <list type="bullet">
/// <item><description><c>Begin(int slot)</c> / <c>End(int slot)</c>: accumulates the elapsed
/// <c>Stopwatch.GetTimestamp()</c> ticks of a named section into a fixed 15-slot table
/// (no allocation, no I/O per call);</description></item>
/// <item><description><c>Frame()</c>: called at the end of <c>Game1.Draw</c>; counts frames and
/// the frame period, and once per second prints one line to stdout (the launcher log) and
/// resets the window:</description></item>
/// </list>
/// <code>
/// fps-profile: frames=60 avg=16800us update=4300us draw=12100us world=11400us lighting=300us
///   lightmap=200us weather=150us hud=250us upd.loc=3500us loc.draw=6200us loc.water=80us
///   loc.floor=200us loc.above=700us loc.front=150us loc.upd=1800us loc.upd2=400us
///   gc=3/0/0 heapDelta=123kB
/// </code>
/// <para>
/// All time values are microseconds per frame (averaged over the printed window); <c>avg</c> is
/// the mean interval between <c>Frame()</c> calls (the frame period, including the present).
/// The timers are cumulative per slot, so nested sections are counted in both slots (e.g.
/// <c>update</c> includes <c>upd.loc</c>, <c>draw</c> includes <c>world</c>). Sections not
/// covered by a slot (xTile layer draws inside <c>world</c>, menus, SMAPI hook callbacks) appear
/// in the remainder of their parent slot. <c>gc</c> is <c>GC.CollectionCount(0/1/2)</c> over
/// the window and <c>heapDelta</c> is the change of <c>GC.GetTotalMemory(false)</c> in KiB.
/// </para>
/// <para>
/// This pass changes no game logic, no save data and no rendering; it only inserts a few
/// Stopwatch reads and integer adds per frame. Opt-in: <c>--fps-profile</c> (or
/// <c>--pass fps-profile</c>); meant for a diagnostic NRO/NSP build, not for release builds.
/// Combine with the native mgruntime profiler (<c>MGRUNTIME_PROFILE=1</c>, <c>mg-profile:</c>
/// lines) for the draw-call / state-change / Vulkan CPU breakdown.
/// </para>
/// </summary>
internal sealed class FpsProfilePass : IOptInPatchPass
{
    internal const string HelperTypeName = "StardewMAPI.Nx.Diagnostics.FpsProfile";
    internal const string BeginMethodName = "Begin";
    internal const string EndMethodName = "End";
    internal const string FrameMethodName = "Frame";
    internal const string LogPrefix = "fps-profile: ";

    /// <summary>Slot identifiers and log labels; the order matches the <c>fps-profile:</c> line.</summary>
    internal static readonly (int Id, string Label)[] Slots =
    [
        (0, "update"),
        (1, "draw"),
        (2, "world"),
        (3, "lighting"),
        (4, "lightmap"),
        (5, "weather"),
        (6, "hud"),
        (7, "upd.loc"),
        (8, "loc.draw"),
        (9, "loc.water"),
        (10, "loc.floor"),
        (11, "loc.above"),
        (12, "loc.front"),
        (13, "loc.upd"),
        (14, "loc.upd2"),
    ];

    private const int SlotCount = 15;

    private sealed record SlotTarget(string TypeName, string MethodName, string[] ParameterTypes, int SlotId, bool FrameAfterEnd, bool Core);

    private static readonly SlotTarget[] Targets =
    [
        new("StardewValley.Game1", "Update", ["Microsoft.Xna.Framework.GameTime"], 0, FrameAfterEnd: false, Core: true),
        new("StardewValley.Game1", "Draw", ["Microsoft.Xna.Framework.GameTime"], 1, FrameAfterEnd: true, Core: true),
        new("StardewValley.Game1", "DrawWorld", ["Microsoft.Xna.Framework.GameTime", "Microsoft.Xna.Framework.Graphics.RenderTarget2D"], 2, FrameAfterEnd: false, Core: true),
        new("StardewValley.Game1", "DrawLighting", ["Microsoft.Xna.Framework.GameTime", "Microsoft.Xna.Framework.Graphics.RenderTarget2D"], 3, FrameAfterEnd: false, Core: false),
        new("StardewValley.Game1", "DrawLightmapOnScreen", ["Microsoft.Xna.Framework.GameTime", "Microsoft.Xna.Framework.Graphics.RenderTarget2D"], 4, FrameAfterEnd: false, Core: false),
        new("StardewValley.Game1", "drawWeather", ["Microsoft.Xna.Framework.GameTime", "Microsoft.Xna.Framework.Graphics.RenderTarget2D"], 5, FrameAfterEnd: false, Core: false),
        new("StardewValley.Game1", "drawHUD", [], 6, FrameAfterEnd: false, Core: false),
        new("StardewValley.Game1", "UpdateLocations", ["Microsoft.Xna.Framework.GameTime"], 7, FrameAfterEnd: false, Core: false),
        new("StardewValley.GameLocation", "draw", ["Microsoft.Xna.Framework.Graphics.SpriteBatch"], 8, FrameAfterEnd: false, Core: true),
        new("StardewValley.GameLocation", "drawWater", ["Microsoft.Xna.Framework.Graphics.SpriteBatch"], 9, FrameAfterEnd: false, Core: false),
        new("StardewValley.GameLocation", "drawFloorDecorations", ["Microsoft.Xna.Framework.Graphics.SpriteBatch"], 10, FrameAfterEnd: false, Core: false),
        new("StardewValley.GameLocation", "drawAboveFrontLayer", ["Microsoft.Xna.Framework.Graphics.SpriteBatch"], 11, FrameAfterEnd: false, Core: false),
        new("StardewValley.GameLocation", "drawAboveAlwaysFrontLayer", ["Microsoft.Xna.Framework.Graphics.SpriteBatch"], 12, FrameAfterEnd: false, Core: false),
        new("StardewValley.GameLocation", "UpdateWhenCurrentLocation", ["Microsoft.Xna.Framework.GameTime"], 13, FrameAfterEnd: false, Core: false),
        new("StardewValley.GameLocation", "updateEvenIfFarmerIsntHere", ["Microsoft.Xna.Framework.GameTime", "System.Boolean"], 14, FrameAfterEnd: false, Core: false),
    ];

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.FpsProfileId,
        "Log per-frame CPU section timings (diagnostic, opt-in)",
        "Adds a StardewMAPI.Nx.Diagnostics.FpsProfile helper type (Begin(int)/End(int) slot timers over Stopwatch.GetTimestamp(), Frame() prints one 'fps-profile: frames=.. avg=..us update=..us draw=..us world=..us lighting=..us lightmap=..us weather=..us hud=..us upd.loc=..us loc.draw=..us loc.water=..us loc.floor=..us loc.above=..us loc.front=..us loc.upd=..us loc.upd2=..us gc=g0/g1/g2 heapDelta=..kB' line per second to stdout -> launcher.log and resets the window) and calls it at Game1.Update, Game1.Draw (+Frame), Game1.DrawWorld, DrawLighting, DrawLightmapOnScreen, drawWeather, drawHUD, UpdateLocations, GameLocation.draw, drawWater, drawFloorDecorations, drawAboveFrontLayer, drawAboveAlwaysFrontLayer, UpdateWhenCurrentLocation and updateEvenIfFarmerIsntHere. Diagnostic build only; changes no game logic or rendering.",
        "StardewValley.Game1::Update(GameTime), Draw(GameTime), DrawWorld(GameTime,RenderTarget2D), DrawLighting(GameTime,RenderTarget2D), DrawLightmapOnScreen(GameTime,RenderTarget2D), drawWeather(GameTime,RenderTarget2D), drawHUD(), UpdateLocations(GameTime); StardewValley.GameLocation::draw(SpriteBatch), drawWater(SpriteBatch), drawFloorDecorations(SpriteBatch), drawAboveFrontLayer(SpriteBatch), drawAboveAlwaysFrontLayer(SpriteBatch), UpdateWhenCurrentLocation(GameTime), updateEvenIfFarmerIsntHere(GameTime,bool)",
        GamePatchRisk.Low,
        "Opt-in diagnostic: selected only with --fps-profile (or --pass fps-profile); never part of the default pass set. Adds one type to Stardew Valley.dll and a few Stopwatch reads/integer adds per frame (no per-frame allocation or I/O; one Console.WriteLine per second). For a diagnostic NRO/NSP build only: remove the flag for release builds.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        if (module.GetType(HelperTypeName) is not null)
        {
            return execution.Skipped($"Already patched: '{HelperTypeName}' is already present in this assembly.");
        }

        // Resolve every target before editing anything.
        var resolved = new List<(SlotTarget Target, MethodDefinition Method)>();
        var missing = new List<string>();
        foreach (SlotTarget target in Targets)
        {
            TypeDefinition? type = module.GetType(target.TypeName);
            MethodDefinition? method = type is null
                ? null
                : CecilMatch.FindMethod(type, target.MethodName, candidate => MatchesSignature(candidate, target.ParameterTypes));
            if (method is null || !method.HasBody || method.ReturnType.FullName != "System.Void")
            {
                missing.Add($"{target.TypeName}::{target.MethodName}({string.Join(",", target.ParameterTypes)})");
                continue;
            }

            resolved.Add((target, method));
        }

        if (missing.Count > 0)
        {
            return execution.Unsupported(
                $"Expected game loop methods were not found with a void IL body: {string.Join("; ", missing)}; refusing to patch.");
        }

        // Validate the insertion points. A ret that sits on an exception-handler boundary is left
        // uninstrumented (Begin at the method entry simply stays without an End on that path; the next
        // Begin overwrites the start tick, so the next frame is unaffected). A non-core method whose
        // entry or every ret conflicts is dropped instead of risking invalid IL.
        var plans = new List<(SlotTarget Target, MethodDefinition Method, List<InsertPoint> Points)>();
        var skippedSlots = new List<string>();
        var partialSlots = new List<string>();
        foreach ((SlotTarget target, MethodDefinition method) in resolved)
        {
            string? conflict = ValidateInsertionPoints(method, out List<InsertPoint> points, out int skippedRets);
            if (conflict is not null)
            {
                if (target.Core)
                {
                    return execution.Unsupported($"{IlFormatting.MethodDisplayName(method)}: {conflict}; refusing to patch.");
                }

                skippedSlots.Add($"{Slots[target.SlotId].Label} ({method.Name}: {conflict})");
                continue;
            }

            if (skippedRets > 0)
            {
                partialSlots.Add($"{Slots[target.SlotId].Label} ({method.Name}: {skippedRets} ret(s) on an exception-handler boundary left untimed)");
            }

            plans.Add((target, method, points));
        }

        // Build and add the helper type (not verified by CommitEdit because it is new code generated here).
        MethodDefinition begin = EnsureHelperType(module, out MethodDefinition end, out MethodDefinition frame);
        foreach ((SlotTarget target, MethodDefinition method, List<InsertPoint> points) in plans)
        {
            int slot = target.SlotId;
            execution.CommitEdit(method, $"profile {Slots[slot].Label}: Begin({slot})/End({slot}){(target.FrameAfterEnd ? " + Frame()" : string.Empty)} at entry/returns", editor => InsertSequences(method, points, slot, target.FrameAfterEnd, begin, end, frame));
        }

        var detail = new System.Text.StringBuilder();
        detail.Append("Log lines (stdout -> launcher.log), one per second: 'fps-profile: frames=<n> avg=<us>us update=<us>us draw=<us>us world=<us>us lighting=<us>us lightmap=<us>us weather=<us>us hud=<us>us upd.loc=<us>us loc.draw=<us>us loc.water=<us>us loc.floor=<us>us loc.above=<us>us loc.front=<us>us loc.upd=<us>us loc.upd2=<us>us gc=<gen0>/<gen1>/<gen2> heapDelta=<KiB>kB'. ");
        detail.Append("All times are microseconds per frame (averaged over the window); 'avg' is the mean interval between Frame() calls (frame period incl. present). Slots are cumulative, so nested sections count in both parents and children (draw includes world; update includes upd.loc). ");
        detail.Append($"Slots: {string.Join(", ", Slots.Select(s => $"{s.Id}={s.Label}"))}. ");
        detail.Append("Not covered by slots (appears in the parent remainder): xTile layer tile draws (background/building/front/alwaysFront layers drawn from Game1.DrawWorld via xTile Layer.Draw), menus, SMAPI rendering hook callbacks. ");
        if (skippedSlots.Count > 0)
        {
            detail.Append($"Skipped slots (exception-handler boundary at entry/every ret): {string.Join("; ", skippedSlots)}. ");
        }

        if (partialSlots.Count > 0)
        {
            detail.Append($"Partially timed methods (returns on an exception-handler boundary are not counted): {string.Join("; ", partialSlots)}. ");
        }

        detail.Append("Pair with the native mgruntime profiler (MGRUNTIME_PROFILE=1 -> 'mg-profile:' lines) for draw calls, state rebinds, descriptor updates and Vulkan CPU times.");
        execution.AddDetail(detail.ToString());
        return execution.Applied(
            $"Added per-frame CPU profiling: '{HelperTypeName}.{BeginMethodName}/{EndMethodName}(int)' slot timers + '{FrameMethodName}()' (prints one 'fps-profile:' line per second to stdout) at {plans.Count} game loop methods. Diagnostic build only.");
    }

    private sealed class InsertPoint
    {
        public InsertPoint(Instruction anchor, bool retarget, string kind)
        {
            Anchor = anchor;
            Retarget = retarget;
            Kind = kind;
        }

        public Instruction Anchor { get; }

        public bool Retarget { get; }

        /// <summary>"begin" or "end".</summary>
        public string Kind { get; }
    }

    private static bool MatchesSignature(MethodDefinition method, string[] parameterTypes)
    {
        if (method.Parameters.Count != parameterTypes.Length)
        {
            return false;
        }

        for (int i = 0; i < parameterTypes.Length; i++)
        {
            if (method.Parameters[i].ParameterType.FullName != parameterTypes[i])
            {
                return false;
            }
        }

        return true;
    }

    private static string? ValidateInsertionPoints(MethodDefinition method, out List<InsertPoint> points, out int skippedRets)
    {
        points = [];
        skippedRets = 0;
        Mono.Collections.Generic.Collection<Instruction> instructions = method.Body.Instructions;
        if (instructions.Count == 0 || instructions[^1].OpCode.Code != Code.Ret)
        {
            return "method does not end with a ret";
        }

        if (instructions[0].OpCode.Code == Code.Ret)
        {
            return "method body is a single ret";
        }

        if (HasUnsafeInsertionRole(method, instructions[0]))
        {
            return "entry instruction starts an exception handler";
        }

        points.Add(new InsertPoint(instructions[0], retarget: true, "begin"));

        int safeEnds = 0;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].OpCode.Code != Code.Ret)
            {
                continue;
            }

            if (HasUnsafeInsertionRole(method, instructions[i]))
            {
                skippedRets++;
                continue;
            }

            points.Add(new InsertPoint(instructions[i], retarget: true, "end"));
            safeEnds++;
        }

        if (safeEnds == 0)
        {
            return "every ret instruction starts an exception handler";
        }

        return null;
    }

    /// <summary>
    /// Gets whether inserting instructions immediately before <paramref name="candidate"/> would be unsafe:
    /// true when the instruction starts an exception handler or a filter. Try/exception-handler *end* boundaries
    /// (TryEnd/HandlerEnd) and TryStart are safe because <see cref="InsertSequences"/> retargets them to the first
    /// inserted instruction, so the protected / handler regions keep exactly the same original instructions.
    /// </summary>
    private static bool HasUnsafeInsertionRole(MethodDefinition method, Instruction candidate)
    {
        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.HandlerStart, candidate) || ReferenceEquals(handler.FilterStart, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static void InsertSequences(MethodDefinition method, IReadOnlyList<InsertPoint> points, int slot, bool frameAfterEnd, MethodDefinition begin, MethodDefinition end, MethodDefinition frame)
    {
        IList<Instruction> live = method.Body.Instructions;
        foreach (InsertPoint point in points)
        {
            // Every insertion point gets its own Instruction instances: a method may have several rets.
            Instruction[] inserted = point.Kind == "begin"
                ? [Instruction.Create(OpCodes.Ldc_I4, slot), Instruction.Create(OpCodes.Call, begin)]
                : frameAfterEnd
                    ? [Instruction.Create(OpCodes.Ldc_I4, slot), Instruction.Create(OpCodes.Call, end), Instruction.Create(OpCodes.Call, frame)]
                    : [Instruction.Create(OpCodes.Ldc_I4, slot), Instruction.Create(OpCodes.Call, end)];

            int index = -1;
            for (int i = 0; i < live.Count; i++)
            {
                if (ReferenceEquals(live[i], point.Anchor))
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(method)} no longer contains the anchor instruction for '{point.Kind}'.");
            }

            if (point.Retarget)
            {
                foreach (Instruction instruction in live)
                {
                    if (ReferenceEquals(instruction.Operand, point.Anchor))
                    {
                        instruction.Operand = inserted[0];
                    }
                    else if (instruction.Operand is Instruction[] targets)
                    {
                        for (int t = 0; t < targets.Length; t++)
                        {
                            if (ReferenceEquals(targets[t], point.Anchor))
                            {
                                targets[t] = inserted[0];
                            }
                        }
                    }
                }

                foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
                {
                    if (ReferenceEquals(handler.TryStart, point.Anchor))
                    {
                        handler.TryStart = inserted[0];
                    }

                    if (ReferenceEquals(handler.TryEnd, point.Anchor))
                    {
                        handler.TryEnd = inserted[0];
                    }

                    if (ReferenceEquals(handler.HandlerStart, point.Anchor))
                    {
                        handler.HandlerStart = inserted[0];
                    }

                    if (ReferenceEquals(handler.HandlerEnd, point.Anchor))
                    {
                        handler.HandlerEnd = inserted[0];
                    }

                    if (ReferenceEquals(handler.FilterStart, point.Anchor))
                    {
                        handler.FilterStart = inserted[0];
                    }
                }
            }

            for (int i = 0; i < inserted.Length; i++)
            {
                live.Insert(index + i, inserted[i]);
            }
        }

        if (method.Body.MaxStackSize < 8)
        {
            method.Body.MaxStackSize = 8;
        }
    }

    // ---------------------------------------------------------------------------------------------------
    // Helper type generation: StardewMAPI.Nx.Diagnostics.FpsProfile
    // ---------------------------------------------------------------------------------------------------

    private sealed class ProfileReferences
    {
        private readonly Dictionary<string, MethodReference> _methods = new(StringComparer.Ordinal);

        public ProfileReferences(ModuleDefinition module)
        {
            foreach (TypeDefinition type in module.GetTypes())
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    foreach (Instruction instruction in method.Body.Instructions)
                    {
                        if (instruction.Operand is MethodReference called)
                        {
                            string key = $"{called.DeclaringType.FullName}::{called.Name}({string.Join(",", called.Parameters.Select(static parameter => parameter.ParameterType.FullName))})";
                            _methods.TryAdd(key, called);
                        }
                    }
                }
            }

            ConsoleWriteLine = Require("System.Console::WriteLine(System.String)");
            StringConcat2 = Require("System.String::Concat(System.String,System.String)");
            Int64ToString = Require("System.Int64::ToString()");
            GcCollectionCount = Require("System.GC::CollectionCount(System.Int32)");
            GcGetTotalMemory = Require("System.GC::GetTotalMemory(System.Boolean)");

            TypeReference? stopwatch = module.GetTypeReferences().FirstOrDefault(static type => type.FullName == "System.Diagnostics.Stopwatch");
            if (stopwatch is null)
            {
                throw new InvalidOperationException("Type reference 'System.Diagnostics.Stopwatch' was not found in this game assembly.");
            }

            StopwatchGetTimestamp = new MethodReference("GetTimestamp", module.TypeSystem.Int64, stopwatch) { HasThis = false };
            StopwatchFrequency = new FieldReference("Frequency", module.TypeSystem.Int64, stopwatch);
        }

        public MethodReference ConsoleWriteLine { get; }

        public MethodReference StringConcat2 { get; }

        public MethodReference Int64ToString { get; }

        public MethodReference GcCollectionCount { get; }

        public MethodReference GcGetTotalMemory { get; }

        public MethodReference StopwatchGetTimestamp { get; }

        public FieldReference StopwatchFrequency { get; }

        private MethodReference Require(string key) =>
            _methods.TryGetValue(key, out MethodReference? method)
                ? method
                : throw new InvalidOperationException($"Required method reference '{key}' was not found in this game assembly.");
    }

    private static MethodDefinition EnsureHelperType(ModuleDefinition module, out MethodDefinition end, out MethodDefinition frame)
    {
        var refs = new ProfileReferences(module);
        var helperType = new TypeDefinition(
            "StardewMAPI.Nx.Diagnostics",
            "FpsProfile",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
            module.TypeSystem.Object);
        module.Types.Add(helperType);

        FieldDefinition acc = AddStaticField(helperType, "acc", new ArrayType(module.TypeSystem.Int64));
        FieldDefinition beg = AddStaticField(helperType, "beg", new ArrayType(module.TypeSystem.Int64));
        FieldDefinition lastPrint = AddStaticField(helperType, "lastPrint", module.TypeSystem.Int64);
        FieldDefinition frameCount = AddStaticField(helperType, "frameCount", module.TypeSystem.Int64);
        FieldDefinition frameTicks = AddStaticField(helperType, "frameTicks", module.TypeSystem.Int64);
        FieldDefinition lastFrame = AddStaticField(helperType, "lastFrame", module.TypeSystem.Int64);
        FieldDefinition heapLast = AddStaticField(helperType, "heapLast", module.TypeSystem.Int64);

        MethodDefinition init = AddStaticMethod(helperType, "Init", module.TypeSystem.Void);
        MethodDefinition print = AddStaticMethod(helperType, "Print", module.TypeSystem.Void, ("now", module.TypeSystem.Int64));
        MethodDefinition scale = AddStaticMethod(helperType, "Scale", module.TypeSystem.Int64, ("ticks", module.TypeSystem.Int64), ("freq", module.TypeSystem.Int64));
        MethodDefinition begin = AddStaticMethod(helperType, BeginMethodName, module.TypeSystem.Void, ("id", module.TypeSystem.Int32));
        end = AddStaticMethod(helperType, EndMethodName, module.TypeSystem.Void, ("id", module.TypeSystem.Int32));
        frame = AddStaticMethod(helperType, FrameMethodName, module.TypeSystem.Void);

        EmitInit(init, module, refs, acc, beg, lastPrint, lastFrame, heapLast);
        EmitBegin(begin, refs, acc, beg, init);
        EmitEnd(end, refs, acc, beg);
        EmitFrame(frame, refs, acc, frameCount, frameTicks, lastFrame, lastPrint, init, print);
        EmitScale(scale);
        EmitPrint(print, module, refs, acc, lastPrint, frameCount, frameTicks, heapLast, scale);
        return begin;
    }

    private static FieldDefinition AddStaticField(TypeDefinition type, string name, TypeReference fieldType)
    {
        var field = new FieldDefinition(name, FieldAttributes.Private | FieldAttributes.Static, fieldType);
        type.Fields.Add(field);
        return field;
    }

    private static MethodDefinition AddStaticMethod(TypeDefinition type, string name, TypeReference returnType, params (string Name, TypeReference Type)[] parameters)
    {
        var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, returnType);
        method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 16 };
        foreach ((string parameterName, TypeReference parameterType) in parameters)
        {
            method.Parameters.Add(new ParameterDefinition(parameterName, ParameterAttributes.None, parameterType));
        }

        type.Methods.Add(method);
        return method;
    }
    private static void EmitInit(MethodDefinition method, ModuleDefinition module, ProfileReferences refs, FieldDefinition acc, FieldDefinition beg, FieldDefinition lastPrint, FieldDefinition lastFrame, FieldDefinition heapLast)
    {
        ILProcessor il = method.Body.GetILProcessor();
        VariableDefinition now = new(module.TypeSystem.Int64);
        method.Body.Variables.Add(now);

        // acc = new long[SlotCount]; beg = new long[SlotCount];
        il.Emit(OpCodes.Ldc_I4, SlotCount);
        il.Emit(OpCodes.Newarr, module.TypeSystem.Int64);
        il.Emit(OpCodes.Stsfld, acc);
        il.Emit(OpCodes.Ldc_I4, SlotCount);
        il.Emit(OpCodes.Newarr, module.TypeSystem.Int64);
        il.Emit(OpCodes.Stsfld, beg);

        // long now = Stopwatch.GetTimestamp(); lastPrint = now; lastFrame = now;
        il.Emit(OpCodes.Call, refs.StopwatchGetTimestamp);
        il.Emit(OpCodes.Stloc, now);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Stsfld, lastPrint);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Stsfld, lastFrame);

        // heapLast = GC.GetTotalMemory(false);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, refs.GcGetTotalMemory);
        il.Emit(OpCodes.Stsfld, heapLast);
        il.Emit(OpCodes.Ret);
    }

    private static void EmitBegin(MethodDefinition method, ProfileReferences refs, FieldDefinition acc, FieldDefinition beg, MethodDefinition init)
    {
        ILProcessor il = method.Body.GetILProcessor();

        // if (acc == null) Init();
        Instruction afterInit = Instruction.Create(OpCodes.Nop);
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Brtrue, afterInit);
        il.Emit(OpCodes.Call, init);
        il.Append(afterInit);

        // beg[id] = Stopwatch.GetTimestamp();
        il.Emit(OpCodes.Ldsfld, beg);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, refs.StopwatchGetTimestamp);
        il.Emit(OpCodes.Stelem_I8);
        il.Emit(OpCodes.Ret);
    }

    private static void EmitEnd(MethodDefinition method, ProfileReferences refs, FieldDefinition acc, FieldDefinition beg)
    {
        ILProcessor il = method.Body.GetILProcessor();

        // if (acc == null) return;  (End without Init only happens if Begin was never called)
        Instruction cont = Instruction.Create(OpCodes.Nop);
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Brtrue, cont);
        il.Emit(OpCodes.Ret);
        il.Append(cont);

        // acc[id] += Stopwatch.GetTimestamp() - beg[id];
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldelem_I8);
        il.Emit(OpCodes.Call, refs.StopwatchGetTimestamp);
        il.Emit(OpCodes.Ldsfld, beg);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldelem_I8);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stelem_I8);
        il.Emit(OpCodes.Ret);
    }

    private static void EmitFrame(MethodDefinition method, ProfileReferences refs, FieldDefinition acc, FieldDefinition frameCount, FieldDefinition frameTicks, FieldDefinition lastFrame, FieldDefinition lastPrint, MethodDefinition init, MethodDefinition print)
    {
        ILProcessor il = method.Body.GetILProcessor();
        VariableDefinition now = new(method.Module.TypeSystem.Int64);
        method.Body.Variables.Add(now);

        // if (acc == null) Init();
        Instruction afterInit = Instruction.Create(OpCodes.Nop);
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Brtrue, afterInit);
        il.Emit(OpCodes.Call, init);
        il.Append(afterInit);

        // long now = Stopwatch.GetTimestamp();
        il.Emit(OpCodes.Call, refs.StopwatchGetTimestamp);
        il.Emit(OpCodes.Stloc, now);

        // frameCount++;
        il.Emit(OpCodes.Ldsfld, frameCount);
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, frameCount);

        // frameTicks += now - lastFrame;
        il.Emit(OpCodes.Ldsfld, frameTicks);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Ldsfld, lastFrame);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, frameTicks);

        // lastFrame = now;
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Stsfld, lastFrame);

        // if (now - lastPrint >= Stopwatch.Frequency) Print(now);
        Instruction done = Instruction.Create(OpCodes.Ret);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Ldsfld, lastPrint);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldsfld, refs.StopwatchFrequency);
        il.Emit(OpCodes.Blt, done);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Call, print);
        il.Append(done);
    }

    private static void EmitScale(MethodDefinition method)
    {
        ILProcessor il = method.Body.GetILProcessor();

        // return ticks * 1000000L / freq;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I8, 1000000L);
        il.Emit(OpCodes.Mul);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Div);
        il.Emit(OpCodes.Ret);
    }

    private static void EmitPrint(MethodDefinition method, ModuleDefinition module, ProfileReferences refs, FieldDefinition acc, FieldDefinition lastPrint, FieldDefinition frameCount, FieldDefinition frameTicks, FieldDefinition heapLast, MethodDefinition scale)
    {
        ILProcessor il = method.Body.GetILProcessor();
        TypeSystem ts = module.TypeSystem;
        // Locals: line(0), tmp(1), freq(2), frames(3), heap(4), heapDelta(5).
        var line = new VariableDefinition(ts.String);
        var tmp = new VariableDefinition(ts.Int64);
        var freq = new VariableDefinition(ts.Int64);
        var frames = new VariableDefinition(ts.Int64);
        var heap = new VariableDefinition(ts.Int64);
        var heapDelta = new VariableDefinition(ts.Int64);
        method.Body.Variables.Add(line);
        method.Body.Variables.Add(tmp);
        method.Body.Variables.Add(freq);
        method.Body.Variables.Add(frames);
        method.Body.Variables.Add(heap);
        method.Body.Variables.Add(heapDelta);

        void AppendText(string text)
        {
            // line = string.Concat(line, text);
            il.Emit(OpCodes.Ldloc, line);
            il.Emit(OpCodes.Ldstr, text);
            il.Emit(OpCodes.Call, refs.StringConcat2);
            il.Emit(OpCodes.Stloc, line);
        }

        void AppendTmp()
        {
            // line = string.Concat(line, tmp.ToString());
            il.Emit(OpCodes.Ldloc, line);
            il.Emit(OpCodes.Ldloca, tmp);
            il.Emit(OpCodes.Call, refs.Int64ToString);
            il.Emit(OpCodes.Call, refs.StringConcat2);
            il.Emit(OpCodes.Stloc, line);
        }

        void AppendSlot(int slot, string label)
        {
            // line += " label=" + Scale(acc[slot], freq) + "us"
            AppendText(" " + label + "=");
            il.Emit(OpCodes.Ldsfld, acc);
            il.Emit(OpCodes.Ldc_I4, slot);
            il.Emit(OpCodes.Ldelem_I8);
            il.Emit(OpCodes.Ldloc, freq);
            il.Emit(OpCodes.Call, scale);
            il.Emit(OpCodes.Stloc, tmp);
            AppendTmp();
            AppendText("us");
        }

        void AppendGcCount(int generation)
        {
            // tmp = (long)GC.CollectionCount(generation); line += tmp.ToString();
            il.Emit(OpCodes.Ldc_I4, generation);
            il.Emit(OpCodes.Call, refs.GcCollectionCount);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Stloc, tmp);
            AppendTmp();
        }

        // long freq = Stopwatch.Frequency;
        il.Emit(OpCodes.Ldsfld, refs.StopwatchFrequency);
        il.Emit(OpCodes.Stloc, freq);

        // long frames = frameCount; if (frames < 1) frames = 1;
        il.Emit(OpCodes.Ldsfld, frameCount);
        il.Emit(OpCodes.Stloc, frames);
        Instruction framesOk = Instruction.Create(OpCodes.Nop);
        il.Emit(OpCodes.Ldloc, frames);
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Bge, framesOk);
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Stloc, frames);
        il.Append(framesOk);

        // long heap = GC.GetTotalMemory(false);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, refs.GcGetTotalMemory);
        il.Emit(OpCodes.Stloc, heap);

        // long heapDelta = (heap - heapLast) / 1024L;
        il.Emit(OpCodes.Ldloc, heap);
        il.Emit(OpCodes.Ldsfld, heapLast);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I8, 1024L);
        il.Emit(OpCodes.Div);
        il.Emit(OpCodes.Stloc, heapDelta);

        // heapLast = heap;
        il.Emit(OpCodes.Ldloc, heap);
        il.Emit(OpCodes.Stsfld, heapLast);

        // string line = "fps-profile: frames=";
        il.Emit(OpCodes.Ldstr, LogPrefix + "frames=");
        il.Emit(OpCodes.Stloc, line);

        // line += frames.ToString() + " avg=";
        il.Emit(OpCodes.Ldloc, frames);
        il.Emit(OpCodes.Stloc, tmp);
        AppendTmp();
        AppendText(" avg=");

        // tmp = frameTicks * 1000000L / freq / frames;
        il.Emit(OpCodes.Ldsfld, frameTicks);
        il.Emit(OpCodes.Ldc_I8, 1000000L);
        il.Emit(OpCodes.Mul);
        il.Emit(OpCodes.Ldloc, freq);
        il.Emit(OpCodes.Div);
        il.Emit(OpCodes.Ldloc, frames);
        il.Emit(OpCodes.Div);
        il.Emit(OpCodes.Stloc, tmp);
        AppendTmp();
        AppendText("us");

        foreach ((int id, string label) in Slots)
        {
            AppendSlot(id, label);
        }

        AppendText(" gc=");
        AppendGcCount(0);
        AppendText("/");
        AppendGcCount(1);
        AppendText("/");
        AppendGcCount(2);

        AppendText(" heapDelta=");
        il.Emit(OpCodes.Ldloc, heapDelta);
        il.Emit(OpCodes.Stloc, tmp);
        AppendTmp();
        AppendText("kB");

        // Console.WriteLine(line);
        il.Emit(OpCodes.Ldloc, line);
        il.Emit(OpCodes.Call, refs.ConsoleWriteLine);

        // Reset the window: acc[0..SlotCount-1] = 0; frameCount = 0; frameTicks = 0; lastPrint = now;
        for (int slot = 0; slot < SlotCount; slot++)
        {
            il.Emit(OpCodes.Ldsfld, acc);
            il.Emit(OpCodes.Ldc_I4, slot);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Stelem_I8);
        }

        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, frameCount);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, frameTicks);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Stsfld, lastPrint);
        il.Emit(OpCodes.Ret);
    }
}
