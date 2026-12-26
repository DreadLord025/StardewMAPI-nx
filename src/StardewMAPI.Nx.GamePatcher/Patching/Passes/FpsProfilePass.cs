using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Diagnostic-only, opt-in pass: adds a lightweight per-frame CPU profiler to the game loop so a
/// hardware build can show where a frame goes (update vs draw, lighting, location draw/update,
/// HUD, weather, xTile layer draws, per-object/per-terrain-feature draw and update, ...) together
/// with the GC collection counts.
/// <para>
/// It adds one helper type, <c>StardewMAPI.Nx.Diagnostics.FpsProfile</c> (no new assembly
/// reference: only <c>System.Diagnostics.Stopwatch</c>, <c>System.GC</c>, <c>System.Console</c>
/// and <c>System.String</c> members/types that the game assembly already references — the
/// <c>GC.GetTotalAllocatedBytes(bool)</c> member ref is added against the existing
/// <c>System.GC</c> type reference; the helper is AOT-compiled with the game assembly like the
/// <c>save-timing</c> helper), with:
/// </para>
/// <list type="bullet">
/// <item><description><c>Begin(int slot)</c> / <c>End(int slot)</c>: accumulates the elapsed
/// <c>Stopwatch.GetTimestamp()</c> ticks of a named section into a fixed 21-slot table (20
/// named slots plus the per-frame <c>gap</c> slot) and keeps the largest single occurrence of
/// each slot (no allocation, no I/O per call);</description></item>
/// <item><description><c>Frame()</c>: called at the end of <c>Game1.Draw</c>; counts frames and
/// the frame period (plus the largest frame period), and once per second prints an average line
/// and a max line to stdout (the launcher log) and resets the window;</description></item>
/// </list>
/// <para>
/// Slots 0-14 are method entry/return timers (see <see cref="Targets"/>); slots 15-19 are
/// call-site wrappers (see <see cref="CallSiteTargets"/>): the call site is redirected to a
/// generated static wrapper that does <c>Begin(slot)</c>, calls the original method (same
/// virtual dispatch), <c>End(slot)</c> and returns the original result.
/// </para>
/// <code>
/// fps-profile: frames=60 avg=16800us update=4300us draw=12100us ... tile=3100us obj.draw=900us
///   tf.draw=1200us obj.upd=500us tf.upd=700us gc=3/0/0 allocDelta=123kB gap=400us updCalls=60
/// fps-profile-max: frame=24000us update=9000us draw=15000us ... tile=4200us obj.draw=180us
///   tf.draw=400us obj.upd=40us tf.upd=90us gap=15000us
/// </code>
/// <para>
/// <c>gap</c> is the part of the frame period that ran <b>outside</b> <c>Game1.Update</c> and
/// <c>Game1.Draw</c> since the previous <c>Frame()</c> call (frame period minus the update and
/// draw bodies accumulated between two frames): Present/vsync wait, fixed-timestep spin,
/// SMAPI/mod per-frame handlers that wrap the methods, logging, GC pauses, scheduling. On the
/// average line it is the mean per frame; on the max line it is the worst single-frame gap of
/// the window (compare it with <c>frame</c> and with the native <c>mg-profile:</c> pacing
/// fields acquire/prepare/presentAll to tell present blocking from CPU gaps). <c>updCalls</c> is
/// the number of <c>Game1.Update</c> calls in the window: with a fixed timestep the MonoGame
/// catch-up loop runs two Updates for one Draw when a frame is late, which shows up as
/// <c>updCalls &gt; frames</c>.
/// </para>
/// <para>
/// All time values are microseconds; slot values are totals over the printed window (divide
/// by <c>frames</c> for a per-frame mean), <c>avg</c> is the mean interval between
/// <c>Frame()</c> calls (the frame period, including the present), and <c>gap</c> is the part
/// of the frame period spent outside <c>Game1.Update</c>/<c>Game1.Draw</c> (window total;
/// the max line reports the worst single-frame gap). The second line is the largest value seen in the window for each
/// slot: for slots that run once per frame (update, draw, world, lighting, ...) that is the worst
/// frame; for per-call slots (loc.draw, tile, obj.draw, tf.draw, obj.upd, tf.upd) it is the
/// worst single call (e.g. one location draw or one layer draw), and <c>frame</c> is the worst
/// frame period. The timers are cumulative per slot, so nested sections are counted in both
/// slots (e.g. <c>update</c> includes <c>upd.loc</c>, <c>draw</c> includes <c>world</c> and
/// <c>tile</c>). Sections not covered by a slot (menus, SMAPI hook callbacks) appear in the
/// remainder of their parent slot. <c>gc</c> is <c>GC.CollectionCount(0/1/2)</c> over the
/// window and <c>allocDelta</c> is the total allocated bytes reported by
/// <c>GC.GetTotalAllocatedBytes(false)</c> during the window in KiB (on Mono sgen that is an
/// O(1) read of a counter cached at the last GC: it advances in windows with a collection and
/// is 0 otherwise; <c>gc</c> shows the collections). It deliberately does not call
/// <c>GC.GetTotalMemory</c> (major-heap walk under the GC lock, 60-75 ms once per second in world) and
/// <c>GC.GetAllocatedBytesForCurrentThread</c> is not available in the trimmed BCL CoreLib used
/// by the AOT build.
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
    internal const string MaxLogPrefix = "fps-profile-max: ";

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
        (15, "tile"),
        (16, "obj.draw"),
        (17, "tf.draw"),
        (18, "obj.upd"),
        (19, "tf.upd"),
    ];

    /// <summary>
    /// Per-frame gap slot (printed at the end of both lines as <c>gap=..us</c>): frame period
    /// minus the Update and Draw bodies that ran since the previous <c>Frame()</c> call, i.e.
    /// everything outside <c>Game1.Update</c>/<c>Game1.Draw</c> (Present, vsync/present wait,
    /// fixed-timestep spin, SMAPI/mod event handlers that wrap the methods, logging, GC, ...).
    /// The max line reports the worst single-frame gap of the window.
    /// </summary>
    internal const int GapSlot = 20;

    internal const int SlotCount = 21;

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

    /// <summary>
    /// Call sites redirected to a generated static wrapper (Begin(slot), call the original method, End(slot)).
    /// The host method is resolved by <see cref="HostTypeName"/>/<see cref="HostMethodName"/>/<see cref="HostParameterTypes"/>;
    /// every call instruction inside it whose target matches <see cref="CalleeTypeName"/>/<see cref="CalleeMethodName"/>/<see cref="CalleeParameterTypes"/>
    /// is wrapped.
    /// </summary>
    private sealed record CallSiteTarget(
        string HostTypeName,
        string HostMethodName,
        string[] HostParameterTypes,
        string CalleeTypeName,
        string CalleeMethodName,
        string[] CalleeParameterTypes,
        int SlotId,
        string Description);

    private static readonly CallSiteTarget[] CallSiteTargets =
    [
        new(
            "StardewValley.Game1", "DrawWorld", ["Microsoft.Xna.Framework.GameTime", "Microsoft.Xna.Framework.Graphics.RenderTarget2D"],
            "xTile.Layers.Layer", "Draw", ["xTile.Display.IDisplayDevice", "xTile.Dimensions.Rectangle", "xTile.Dimensions.Location", "System.Boolean", "System.Int32", "System.Single"],
            15, "xTile layer draws (background/building/front/alwaysFront) in Game1.DrawWorld"),
        new(
            "StardewValley.GameLocation", "draw", ["Microsoft.Xna.Framework.Graphics.SpriteBatch"],
            "StardewValley.Object", "draw", ["Microsoft.Xna.Framework.Graphics.SpriteBatch", "System.Int32", "System.Int32", "System.Single"],
            16, "per-object draws in GameLocation.draw"),
        new(
            "StardewValley.GameLocation", "drawAboveFrontLayer", ["Microsoft.Xna.Framework.Graphics.SpriteBatch"],
            "StardewValley.TerrainFeatures.TerrainFeature", "draw", ["Microsoft.Xna.Framework.Graphics.SpriteBatch"],
            17, "per-terrain-feature draws in GameLocation.drawAboveFrontLayer"),
        new(
            "StardewValley.GameLocation", "UpdateWhenCurrentLocation", ["Microsoft.Xna.Framework.GameTime"],
            "StardewValley.Object", "updateWhenCurrentLocation", ["Microsoft.Xna.Framework.GameTime"],
            18, "per-object updates in GameLocation.UpdateWhenCurrentLocation"),
        new(
            "StardewValley.GameLocation", "UpdateWhenCurrentLocation", ["Microsoft.Xna.Framework.GameTime"],
            "StardewValley.TerrainFeatures.TerrainFeature", "tickUpdate", ["Microsoft.Xna.Framework.GameTime"],
            19, "per-terrain-feature updates in GameLocation.UpdateWhenCurrentLocation"),
    ];

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.FpsProfileId,
        "Log per-frame CPU section timings (diagnostic, opt-in)",
        "Adds a StardewMAPI.Nx.Diagnostics.FpsProfile helper type (Begin(int)/End(int) slot timers over Stopwatch.GetTimestamp(), Frame() prints one 'fps-profile: frames=.. avg=..us update=..us draw=..us ... loc.upd2=..us tile=..us obj.draw=..us tf.draw=..us obj.upd=..us tf.upd=..us gc=g0/g1/g2 allocDelta=..kB gap=..us updCalls=<n>' average line and one 'fps-profile-max: frame=..us update=..us ... tile=..us ... tf.upd=..us gap=..us' worst-case line per second to stdout -> launcher.log and resets the window). Times 15 game loop methods (Game1.Update, Draw (+Frame), DrawWorld, DrawLighting, DrawLightmapOnScreen, drawWeather, drawHUD, UpdateLocations; GameLocation.draw, drawWater, drawFloorDecorations, drawAboveFrontLayer, drawAboveAlwaysFrontLayer, UpdateWhenCurrentLocation, updateEvenIfFarmerIsntHere) and 5 hot call sites (xTile.Layer.Draw x4 in Game1.DrawWorld, Object.draw x2 in GameLocation.draw, TerrainFeature.draw x1 in drawAboveFrontLayer, Object.updateWhenCurrentLocation x2 and TerrainFeature.tickUpdate x2 in UpdateWhenCurrentLocation). Diagnostic build only; changes no game logic or rendering.",
        "StardewValley.Game1::Update(GameTime), Draw(GameTime), DrawWorld(GameTime,RenderTarget2D), DrawLighting(GameTime,RenderTarget2D), DrawLightmapOnScreen(GameTime,RenderTarget2D), drawWeather(GameTime,RenderTarget2D), drawHUD(), UpdateLocations(GameTime); StardewValley.GameLocation::draw(SpriteBatch), drawWater(SpriteBatch), drawFloorDecorations(SpriteBatch), drawAboveFrontLayer(SpriteBatch), drawAboveAlwaysFrontLayer(SpriteBatch), UpdateWhenCurrentLocation(GameTime), updateEvenIfFarmerIsntHere(GameTime,bool); call sites: xTile.Layers.Layer::Draw in Game1.DrawWorld, StardewValley.Object::draw in GameLocation.draw, StardewValley.TerrainFeatures.TerrainFeature::draw in drawAboveFrontLayer, StardewValley.Object::updateWhenCurrentLocation and StardewValley.TerrainFeatures.TerrainFeature::tickUpdate in UpdateWhenCurrentLocation",
        GamePatchRisk.Low,
        "Opt-in diagnostic: selected only with --fps-profile (or --pass fps-profile); never part of the default pass set. Adds one type to Stardew Valley.dll, a few Stopwatch reads/integer adds per frame and 5 tiny static call-site wrappers (no per-frame allocation or I/O; two Console.WriteLine per second; allocDelta uses GC.GetTotalAllocatedBytes(false), an O(1) cached counter, not GC.GetTotalMemory). For a diagnostic NRO/NSP build only: remove the flag for release builds.");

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

        var sitePlans = new List<(CallSiteTarget Target, MethodDefinition Host, List<Instruction> Calls, MethodReference Callee)>();
        var missingSites = new List<string>();
        foreach (CallSiteTarget target in CallSiteTargets)
        {
            TypeDefinition? type = module.GetType(target.HostTypeName);
            MethodDefinition? host = type is null
                ? null
                : CecilMatch.FindMethod(type, target.HostMethodName, candidate => MatchesSignature(candidate, target.HostParameterTypes));
            if (host is null || !host.HasBody)
            {
                missingSites.Add($"{target.HostTypeName}::{target.HostMethodName}({string.Join(",", target.HostParameterTypes)}) (host of {Slots[target.SlotId].Label})");
                continue;
            }

            var calls = new List<Instruction>();
            MethodReference? callee = null;
            foreach (Instruction instruction in host.Body.Instructions)
            {
                if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt) || instruction.Operand is not MethodReference called)
                {
                    continue;
                }

                if (called.DeclaringType.FullName == target.CalleeTypeName
                    && called.Name == target.CalleeMethodName
                    && MatchesSignature(called, target.CalleeParameterTypes))
                {
                    calls.Add(instruction);
                    callee ??= called;
                }
            }

            if (calls.Count == 0 || callee is null)
            {
                missingSites.Add($"{target.CalleeTypeName}::{target.CalleeMethodName}({string.Join(",", target.CalleeParameterTypes)}) call in {target.HostTypeName}::{target.HostMethodName} ({Slots[target.SlotId].Label})");
                continue;
            }

            sitePlans.Add((target, host, calls, callee));
        }

        if (missing.Count > 0 || missingSites.Count > 0)
        {
            var all = new List<string>(missing);
            all.AddRange(missingSites);
            return execution.Unsupported(
                $"Expected game loop methods / call sites were not found: {string.Join("; ", all)}; refusing to patch.");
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
        TypeDefinition helper = EnsureHelperType(module, out MethodDefinition begin, out MethodDefinition end, out MethodDefinition frame);

        // One static wrapper method per call-site target; the host call sites are redirected to it.
        var wrappers = new List<(CallSiteTarget Target, MethodDefinition Host, List<Instruction> Calls, MethodDefinition Wrapper)>();
        foreach ((CallSiteTarget target, MethodDefinition host, List<Instruction> calls, MethodReference callee) in sitePlans)
        {
            MethodDefinition wrapper = AddCallSiteWrapper(module, helper, begin, end, target, callee, calls[0].OpCode);
            wrappers.Add((target, host, calls, wrapper));
        }

        foreach ((SlotTarget target, MethodDefinition method, List<InsertPoint> points) in plans)
        {
            int slot = target.SlotId;
            execution.CommitEdit(method, $"profile {Slots[slot].Label}: Begin({slot})/End({slot}){(target.FrameAfterEnd ? " + Frame()" : string.Empty)} at entry/returns", editor => InsertSequences(method, points, slot, target.FrameAfterEnd, begin, end, frame));
        }

        foreach ((CallSiteTarget target, MethodDefinition host, List<Instruction> calls, MethodDefinition wrapper) in wrappers)
        {
            string description = target.Description;
            execution.CommitEdit(host, $"profile {Slots[target.SlotId].Label}: wrap {calls.Count} call(s) to {target.CalleeTypeName}::{target.CalleeMethodName} with Begin({target.SlotId})/End({target.SlotId})", editor =>
            {
                foreach (Instruction call in calls)
                {
                    call.OpCode = OpCodes.Call;
                    call.Operand = wrapper;
                }
            });
        }

        var detail = new System.Text.StringBuilder();
        detail.Append("Log lines (stdout -> launcher.log), one pair per second: 'fps-profile: frames=<n> avg=<us>us update=<us>us draw=<us>us world=<us>us lighting=<us>us lightmap=<us>us weather=<us>us hud=<us>us upd.loc=<us>us loc.draw=<us>us loc.water=<us>us loc.floor=<us>us loc.above=<us>us loc.front=<us>us loc.upd=<us>us loc.upd2=<us>us tile=<us>us obj.draw=<us>us tf.draw=<us>us obj.upd=<us>us tf.upd=<us>us gc=<gen0>/<gen1>/<gen2> allocDelta=<KiB>kB gap=<us>us updCalls=<n>' and 'fps-profile-max: frame=<us>us update=<us>us ... tf.upd=<us>us gap=<us>us'. ");
        detail.Append("gap is the part of the frame period outside Game1.Update and Game1.Draw (frame period minus the update/draw bodies accumulated since the previous Frame() call: Present/vsync wait, fixed-timestep spin, SMAPI/mod handlers that wrap the methods, logging, GC, scheduling); avg line = window total (divide by frames for per frame), max line = worst single-frame gap. updCalls = Game1.Update calls in the window (fixed-timestep catch-up runs 2 Updates for 1 Draw: updCalls > frames). ");
        detail.Append("allocDelta is the total allocated bytes during the window in KiB from GC.GetTotalAllocatedBytes(false) (O(1) read of the allocation counter cached at the last GC: advances in windows with a collection, 0 otherwise; gc shows the collections); it does not call GC.GetTotalMemory (major-heap walk under the GC lock, 60-75 ms once per second in world), and GC.GetAllocatedBytesForCurrentThread is absent from the trimmed BCL CoreLib used by the AOT build. ");
        detail.Append("Average line: microseconds per frame (averaged over the window); 'avg' is the mean interval between Frame() calls (frame period incl. present). Max line: largest single value in the window ('frame' = worst frame period; once-per-frame slots = worst frame; per-call slots loc.draw/tile/obj.draw/tf.draw/obj.upd/tf.upd = worst single call). Slots are cumulative, so nested sections count in both parents and children (draw includes world and tile; update includes upd.loc). ");
        detail.Append($"Slots: {string.Join(", ", Slots.Select(s => $"{s.Id}={s.Label}"))}. ");
        detail.Append("Call-site wrappers: ");
        detail.Append(string.Join("; ", sitePlans.Select(p => $"{Slots[p.Target.SlotId].Label}={p.Calls.Count}x {p.Target.CalleeTypeName}::{p.Target.CalleeMethodName} in {p.Target.HostTypeName}::{p.Target.HostMethodName}")));
        detail.Append(". ");
        detail.Append("Not covered by slots (appears in the parent remainder): menus, SMAPI rendering hook callbacks, lighting internals and water/terrain details inside the measured methods. ");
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
        int siteCount = sitePlans.Sum(plan => plan.Calls.Count);
        return execution.Applied(
            $"Added per-frame CPU profiling: '{HelperTypeName}.{BeginMethodName}/{EndMethodName}(int)' slot timers + '{FrameMethodName}()' (prints one 'fps-profile:' average line and one 'fps-profile-max:' worst-case line per second to stdout) at {plans.Count} game loop methods and {siteCount} hot call sites ({sitePlans.Count} wrappers). Diagnostic build only.");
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

    private static bool MatchesSignature(MethodDefinition method, string[] parameterTypes) =>
        MatchesSignature((IMethodSignature)method, parameterTypes);

    private static bool MatchesSignature(MethodReference method, string[] parameterTypes) =>
        MatchesSignature((IMethodSignature)method, parameterTypes);

    private static bool MatchesSignature(IMethodSignature method, string[] parameterTypes)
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

    /// <summary>
    /// Replaces every short-form branch (<c>br.s</c>, <c>brtrue.s</c>, ... <c>leave.s</c>) in the method by its
    /// long form. Inserting instructions at entry/returns shifts branch distances and could overflow the 1-byte
    /// relative offset of an existing short branch (e.g. a branch at the far end of a large method that targets
    /// the entry instruction, now retargeted to the inserted Begin block); the long form has a 4-byte offset and
    /// cannot overflow. Widening changes no semantics.
    /// </summary>
    private static void WidenShortBranches(MethodDefinition method)
    {
        foreach (Instruction instruction in method.Body.Instructions)
        {
            OpCode? wide = instruction.OpCode.Code switch
            {
                Code.Br_S => OpCodes.Br,
                Code.Brfalse_S => OpCodes.Brfalse,
                Code.Brtrue_S => OpCodes.Brtrue,
                Code.Beq_S => OpCodes.Beq,
                Code.Bge_S => OpCodes.Bge,
                Code.Bgt_S => OpCodes.Bgt,
                Code.Ble_S => OpCodes.Ble,
                Code.Blt_S => OpCodes.Blt,
                Code.Bne_Un_S => OpCodes.Bne_Un,
                Code.Bge_Un_S => OpCodes.Bge_Un,
                Code.Bgt_Un_S => OpCodes.Bgt_Un,
                Code.Ble_Un_S => OpCodes.Ble_Un,
                Code.Blt_Un_S => OpCodes.Blt_Un,
                Code.Leave_S => OpCodes.Leave,
                _ => null,
            };
            if (wide is OpCode longForm)
            {
                instruction.OpCode = longForm;
            }
        }
    }

    private static void InsertSequences(MethodDefinition method, IReadOnlyList<InsertPoint> points, int slot, bool frameAfterEnd, MethodDefinition begin, MethodDefinition end, MethodDefinition frame)
    {
        WidenShortBranches(method);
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
                RetargetAnchor(method, point.Anchor, inserted[0]);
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

    /// <summary>Redirects every branch operand and exception-handler boundary that referenced <paramref name="anchor"/> to <paramref name="replacement"/>.</summary>
    private static void RetargetAnchor(MethodDefinition method, Instruction anchor, Instruction replacement)
    {
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (ReferenceEquals(instruction.Operand, anchor))
            {
                instruction.Operand = replacement;
            }
            else if (instruction.Operand is Instruction[] targets)
            {
                for (int t = 0; t < targets.Length; t++)
                {
                    if (ReferenceEquals(targets[t], anchor))
                    {
                        targets[t] = replacement;
                    }
                }
            }
        }

        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, anchor))
            {
                handler.TryStart = replacement;
            }

            if (ReferenceEquals(handler.TryEnd, anchor))
            {
                handler.TryEnd = replacement;
            }

            if (ReferenceEquals(handler.HandlerStart, anchor))
            {
                handler.HandlerStart = replacement;
            }

            if (ReferenceEquals(handler.HandlerEnd, anchor))
            {
                handler.HandlerEnd = replacement;
            }

            if (ReferenceEquals(handler.FilterStart, anchor))
            {
                handler.FilterStart = replacement;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------
    // Call-site wrapper generation: static void/ret FpsProfile.Wrap_<slot>(<declaring type> target, <params...>)
    // ---------------------------------------------------------------------------------------------------

    private static MethodDefinition AddCallSiteWrapper(ModuleDefinition module, TypeDefinition helper, MethodDefinition begin, MethodDefinition end, CallSiteTarget target, MethodReference callee, OpCode siteOpCode)
    {
        string name = "Wrap_" + target.SlotId;
        // Public: the wrapper is called from game methods (e.g. Game1.DrawWorld) and Mono's AOT runtime
        // enforces access checks at run time, so a private wrapper fails with MethodAccessException.
        var wrapper = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, callee.ReturnType);
        wrapper.Body = new MethodBody(wrapper) { InitLocals = true, MaxStackSize = 16 };

        // A callvirt/call instruction on an instance method consumes the instance first: the wrapper takes it as arg 0.
        bool hasTarget = callee.HasThis;
        if (hasTarget)
        {
            wrapper.Parameters.Add(new ParameterDefinition("target", ParameterAttributes.None, callee.DeclaringType));
        }

        foreach (ParameterDefinition parameter in callee.Parameters)
        {
            wrapper.Parameters.Add(new ParameterDefinition(parameter.Name ?? ("a" + wrapper.Parameters.Count), ParameterAttributes.None, parameter.ParameterType));
        }

        helper.Methods.Add(wrapper);
        ILProcessor il = wrapper.Body.GetILProcessor();
        bool returnsValue = callee.ReturnType.FullName != "System.Void";
        VariableDefinition? result = null;
        if (returnsValue)
        {
            // Use the module's own type reference for primitive returns so the new method never depends on a
            // foreign corlib TypeRef (e.g. System.Boolean / System.Void).
            TypeReference returnType = callee.ReturnType.MetadataType switch
            {
                MetadataType.Boolean => module.TypeSystem.Boolean,
                MetadataType.Void => module.TypeSystem.Void,
                _ => callee.ReturnType,
            };
            wrapper.ReturnType = returnType;
            result = new VariableDefinition(returnType);
            wrapper.Body.Variables.Add(result);
        }

        // Begin(slot);
        il.Emit(OpCodes.Ldc_I4, target.SlotId);
        il.Emit(OpCodes.Call, begin);

        // Call the original method with unchanged receiver/arguments.
        if (hasTarget)
        {
            il.Emit(OpCodes.Ldarg_0);
        }

        for (int i = hasTarget ? 1 : 0; i < wrapper.Parameters.Count; i++)
        {
            switch (i)
            {
                case 0: il.Emit(OpCodes.Ldarg_0); break;
                case 1: il.Emit(OpCodes.Ldarg_1); break;
                case 2: il.Emit(OpCodes.Ldarg_2); break;
                case 3: il.Emit(OpCodes.Ldarg_3); break;
                default: il.Emit(OpCodes.Ldarg, wrapper.Parameters[i]); break;
            }
        }

        il.Emit(siteOpCode.Code == Code.Callvirt && callee.HasThis ? OpCodes.Callvirt : OpCodes.Call, callee);
        if (result is not null)
        {
            il.Emit(OpCodes.Stloc, result);
        }

        // End(slot);
        il.Emit(OpCodes.Ldc_I4, target.SlotId);
        il.Emit(OpCodes.Call, end);

        if (result is not null)
        {
            il.Emit(OpCodes.Ldloc, result);
        }

        il.Emit(OpCodes.Ret);
        return wrapper;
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
            // GC.GetTotalAllocatedBytes(false) is O(1) on Mono (two cached counters, no lock, no
            // heap walk), unlike GC.GetTotalMemory which walks the whole major heap under the GC
            // lock. GC.GetAllocatedBytesForCurrentThread is absent from the trimmed BCL CoreLib used
            // by the AOT build, so use GetTotalAllocatedBytes instead. The game does not call it
            // yet, so reuse the existing System.GC type reference from CollectionCount (no new
            // assembly reference) to add the member reference.
            GcGetTotalAllocatedBytes = _methods.TryGetValue("System.GC::GetTotalAllocatedBytes(System.Boolean)", out MethodReference? totalAllocated)
                ? totalAllocated
                : CreateGcMethodReference(module, GcCollectionCount.DeclaringType, "GetTotalAllocatedBytes", module.TypeSystem.Boolean);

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

        public MethodReference GcGetTotalAllocatedBytes { get; }

        private static MethodReference CreateGcMethodReference(ModuleDefinition module, TypeReference gcType, string name, TypeReference parameterType)
        {
            var method = new MethodReference(name, module.TypeSystem.Int64, gcType) { HasThis = false };
            method.Parameters.Add(new ParameterDefinition(parameterType));
            return method;
        }

        public MethodReference StopwatchGetTimestamp { get; }

        public FieldReference StopwatchFrequency { get; }

        private MethodReference Require(string key) =>
            _methods.TryGetValue(key, out MethodReference? method)
                ? method
                : throw new InvalidOperationException($"Required method reference '{key}' was not found in this game assembly.");
    }

    private static TypeDefinition EnsureHelperType(ModuleDefinition module, out MethodDefinition begin, out MethodDefinition end, out MethodDefinition frame)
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
        FieldDefinition max = AddStaticField(helperType, "max", new ArrayType(module.TypeSystem.Int64));
        FieldDefinition lastPrint = AddStaticField(helperType, "lastPrint", module.TypeSystem.Int64);
        FieldDefinition frameCount = AddStaticField(helperType, "frameCount", module.TypeSystem.Int64);
        FieldDefinition frameTicks = AddStaticField(helperType, "frameTicks", module.TypeSystem.Int64);
        FieldDefinition frameMax = AddStaticField(helperType, "frameMax", module.TypeSystem.Int64);
        FieldDefinition lastFrame = AddStaticField(helperType, "lastFrame", module.TypeSystem.Int64);
        FieldDefinition allocLast = AddStaticField(helperType, "allocLast", module.TypeSystem.Int64);
        // Per-frame work accumulators for the gap slot: time spent in Game1.Update / Game1.Draw
        // calls since the previous Frame() (reset by Frame()).
        FieldDefinition workUpd = AddStaticField(helperType, "workUpd", module.TypeSystem.Int64);
        FieldDefinition workDraw = AddStaticField(helperType, "workDraw", module.TypeSystem.Int64);
        // Number of Game1.Update calls in the window (End(0) calls). With a fixed timestep
        // the Tick catch-up loop can run two Updates for one Draw: updCalls > frames.
        FieldDefinition updCalls = AddStaticField(helperType, "updCalls", module.TypeSystem.Int64);

        MethodDefinition init = AddStaticMethod(helperType, "Init", module.TypeSystem.Void);
        MethodDefinition print = AddStaticMethod(helperType, "Print", module.TypeSystem.Void, ("now", module.TypeSystem.Int64));
        MethodDefinition scale = AddStaticMethod(helperType, "Scale", module.TypeSystem.Int64, ("ticks", module.TypeSystem.Int64), ("freq", module.TypeSystem.Int64));
        begin = AddStaticMethod(helperType, BeginMethodName, module.TypeSystem.Void, ("id", module.TypeSystem.Int32));
        end = AddStaticMethod(helperType, EndMethodName, module.TypeSystem.Void, ("id", module.TypeSystem.Int32));
        frame = AddStaticMethod(helperType, FrameMethodName, module.TypeSystem.Void);

        EmitInit(init, module, refs, acc, beg, max, lastPrint, lastFrame, allocLast);
        EmitBegin(begin, refs, acc, beg, init);
        EmitEnd(end, module, refs, acc, beg, max, workUpd, workDraw, updCalls);
        EmitFrame(frame, module, refs, acc, max, frameCount, frameTicks, frameMax, lastFrame, lastPrint, workUpd, workDraw, init, print);
        EmitScale(scale);
        EmitPrint(print, module, refs, acc, max, lastPrint, frameCount, frameTicks, frameMax, allocLast, workUpd, workDraw, updCalls, scale);
        return helperType;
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

    private static void EmitInit(MethodDefinition method, ModuleDefinition module, ProfileReferences refs, FieldDefinition acc, FieldDefinition beg, FieldDefinition max, FieldDefinition lastPrint, FieldDefinition lastFrame, FieldDefinition allocLast)
    {
        ILProcessor il = method.Body.GetILProcessor();
        VariableDefinition now = new(module.TypeSystem.Int64);
        method.Body.Variables.Add(now);

        // acc = new long[SlotCount]; beg = new long[SlotCount]; max = new long[SlotCount];
        foreach (FieldDefinition field in new[] { acc, beg, max })
        {
            il.Emit(OpCodes.Ldc_I4, SlotCount);
            il.Emit(OpCodes.Newarr, module.TypeSystem.Int64);
            il.Emit(OpCodes.Stsfld, field);
        }

        // long now = Stopwatch.GetTimestamp(); lastPrint = now; lastFrame = now;
        il.Emit(OpCodes.Call, refs.StopwatchGetTimestamp);
        il.Emit(OpCodes.Stloc, now);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Stsfld, lastPrint);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Stsfld, lastFrame);

        // allocLast = GC.GetTotalAllocatedBytes(false);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, refs.GcGetTotalAllocatedBytes);
        il.Emit(OpCodes.Stsfld, allocLast);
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

    private static void EmitEnd(MethodDefinition method, ModuleDefinition module, ProfileReferences refs, FieldDefinition acc, FieldDefinition beg, FieldDefinition max, FieldDefinition workUpd, FieldDefinition workDraw, FieldDefinition updCalls)
    {
        ILProcessor il = method.Body.GetILProcessor();
        VariableDefinition elapsed = new(module.TypeSystem.Int64);
        method.Body.Variables.Add(elapsed);

        // if (acc == null) return;  (End without Init only happens if Begin was never called)
        Instruction cont = Instruction.Create(OpCodes.Nop);
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Brtrue, cont);
        il.Emit(OpCodes.Ret);
        il.Append(cont);

        // long elapsed = Stopwatch.GetTimestamp() - beg[id];
        il.Emit(OpCodes.Call, refs.StopwatchGetTimestamp);
        il.Emit(OpCodes.Ldsfld, beg);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldelem_I8);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stloc, elapsed);

        // acc[id] += elapsed;
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldelem_I8);
        il.Emit(OpCodes.Ldloc, elapsed);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stelem_I8);

        // if (elapsed > max[id]) max[id] = elapsed;
        Instruction afterMax = Instruction.Create(OpCodes.Nop);
        il.Emit(OpCodes.Ldloc, elapsed);
        il.Emit(OpCodes.Ldsfld, max);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldelem_I8);
        il.Emit(OpCodes.Ble, afterMax);
        il.Emit(OpCodes.Ldsfld, max);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, elapsed);
        il.Emit(OpCodes.Stelem_I8);
        il.Append(afterMax);

        // Gap accounting: workUpd += elapsed when id == 0 (Game1.Update), workDraw += elapsed
        // when id == 1 (Game1.Draw); Frame() subtracts both from the frame period.
        Instruction drawCheck = Instruction.Create(OpCodes.Ldarg_0);
        Instruction endDone = Instruction.Create(OpCodes.Ret);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Bne_Un, drawCheck);
        il.Emit(OpCodes.Ldsfld, workUpd);
        il.Emit(OpCodes.Ldloc, elapsed);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, workUpd);
        // updCalls++ (one Game1.Update call completed)
        il.Emit(OpCodes.Ldsfld, updCalls);
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, updCalls);
        il.Emit(OpCodes.Br, endDone);
        il.Append(drawCheck);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Bne_Un, endDone);
        il.Emit(OpCodes.Ldsfld, workDraw);
        il.Emit(OpCodes.Ldloc, elapsed);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, workDraw);
        il.Append(endDone);
    }

    private static void EmitFrame(MethodDefinition method, ModuleDefinition module, ProfileReferences refs, FieldDefinition acc, FieldDefinition max, FieldDefinition frameCount, FieldDefinition frameTicks, FieldDefinition frameMax, FieldDefinition lastFrame, FieldDefinition lastPrint, FieldDefinition workUpd, FieldDefinition workDraw, MethodDefinition init, MethodDefinition print)
    {
        ILProcessor il = method.Body.GetILProcessor();
        VariableDefinition now = new(module.TypeSystem.Int64);
        method.Body.Variables.Add(now);
        VariableDefinition delta = new(module.TypeSystem.Int64);
        method.Body.Variables.Add(delta);
        VariableDefinition gap = new(module.TypeSystem.Int64);
        method.Body.Variables.Add(gap);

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

        // long delta = now - lastFrame;
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Ldsfld, lastFrame);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stloc, delta);

        // frameTicks += delta;
        il.Emit(OpCodes.Ldsfld, frameTicks);
        il.Emit(OpCodes.Ldloc, delta);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, frameTicks);

        // if (delta > frameMax) frameMax = delta;
        Instruction afterFrameMax = Instruction.Create(OpCodes.Nop);
        il.Emit(OpCodes.Ldloc, delta);
        il.Emit(OpCodes.Ldsfld, frameMax);
        il.Emit(OpCodes.Ble, afterFrameMax);
        il.Emit(OpCodes.Ldloc, delta);
        il.Emit(OpCodes.Stsfld, frameMax);
        il.Append(afterFrameMax);

        // lastFrame = now;
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Stsfld, lastFrame);

        // Gap slot: long gap = delta - workUpd - workDraw; workUpd = 0; workDraw = 0;
        // Everything in the frame period that is not inside Game1.Update / Game1.Draw
        // (Present, vsync wait, fixed-timestep spin, SMAPI/mod handlers outside the
        // timed method bodies, logging, GC pauses, ...). Multiple updates before one
        // draw are all accumulated in workUpd by End(0).
        il.Emit(OpCodes.Ldloc, delta);
        il.Emit(OpCodes.Ldsfld, workUpd);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldsfld, workDraw);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stloc, gap);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, workUpd);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, workDraw);

        // acc[GapSlot] += gap;
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Ldc_I4, GapSlot);
        il.Emit(OpCodes.Ldsfld, acc);
        il.Emit(OpCodes.Ldc_I4, GapSlot);
        il.Emit(OpCodes.Ldelem_I8);
        il.Emit(OpCodes.Ldloc, gap);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stelem_I8);

        // if (gap > max[GapSlot]) max[GapSlot] = gap;
        Instruction afterGapMax = Instruction.Create(OpCodes.Nop);
        il.Emit(OpCodes.Ldloc, gap);
        il.Emit(OpCodes.Ldsfld, max);
        il.Emit(OpCodes.Ldc_I4, GapSlot);
        il.Emit(OpCodes.Ldelem_I8);
        il.Emit(OpCodes.Ble, afterGapMax);
        il.Emit(OpCodes.Ldsfld, max);
        il.Emit(OpCodes.Ldc_I4, GapSlot);
        il.Emit(OpCodes.Ldloc, gap);
        il.Emit(OpCodes.Stelem_I8);
        il.Append(afterGapMax);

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

    private static void EmitPrint(MethodDefinition method, ModuleDefinition module, ProfileReferences refs, FieldDefinition acc, FieldDefinition max, FieldDefinition lastPrint, FieldDefinition frameCount, FieldDefinition frameTicks, FieldDefinition frameMax, FieldDefinition allocLast, FieldDefinition workUpd, FieldDefinition workDraw, FieldDefinition updCalls, MethodDefinition scale)
    {
        ILProcessor il = method.Body.GetILProcessor();
        TypeSystem ts = module.TypeSystem;
        // Locals: line(0), tmp(1), freq(2), frames(3), alloc(4), allocDelta(5).
        var line = new VariableDefinition(ts.String);
        var tmp = new VariableDefinition(ts.Int64);
        var freq = new VariableDefinition(ts.Int64);
        var frames = new VariableDefinition(ts.Int64);
        var alloc = new VariableDefinition(ts.Int64);
        var allocDelta = new VariableDefinition(ts.Int64);
        method.Body.Variables.Add(line);
        method.Body.Variables.Add(tmp);
        method.Body.Variables.Add(freq);
        method.Body.Variables.Add(frames);
        method.Body.Variables.Add(alloc);
        method.Body.Variables.Add(allocDelta);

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

        void AppendSlotValue(FieldDefinition array, int slot)
        {
            // tmp = Scale(array[slot], freq); line += tmp.ToString()
            il.Emit(OpCodes.Ldsfld, array);
            il.Emit(OpCodes.Ldc_I4, slot);
            il.Emit(OpCodes.Ldelem_I8);
            il.Emit(OpCodes.Ldloc, freq);
            il.Emit(OpCodes.Call, scale);
            il.Emit(OpCodes.Stloc, tmp);
            AppendTmp();
        }

        void AppendSlot(FieldDefinition array, int slot, string label)
        {
            // line += " label=" + Scale(array[slot], freq) + "us"
            AppendText(" " + label + "=");
            AppendSlotValue(array, slot);
            AppendText("us");
        }

        void AppendGap(FieldDefinition array)
        {
            // line += " gap=" + Scale(array[GapSlot], freq) + "us"
            AppendText(" gap=");
            AppendSlotValue(array, GapSlot);
            AppendText("us");
        }

        void AppendTicks(FieldDefinition ticks)
        {
            // tmp = Scale(ticks, freq); line += tmp.ToString() + "us"
            il.Emit(OpCodes.Ldsfld, ticks);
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

        // long alloc = GC.GetTotalAllocatedBytes(false);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, refs.GcGetTotalAllocatedBytes);
        il.Emit(OpCodes.Stloc, alloc);

        // long allocDelta = (alloc - allocLast) / 1024L;
        il.Emit(OpCodes.Ldloc, alloc);
        il.Emit(OpCodes.Ldsfld, allocLast);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I8, 1024L);
        il.Emit(OpCodes.Div);
        il.Emit(OpCodes.Stloc, allocDelta);

        // ---- average line ----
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
            AppendSlot(acc, id, label);
        }

        AppendText(" gc=");
        AppendGcCount(0);
        AppendText("/");
        AppendGcCount(1);
        AppendText("/");
        AppendGcCount(2);

        AppendText(" allocDelta=");
        il.Emit(OpCodes.Ldloc, allocDelta);
        il.Emit(OpCodes.Stloc, tmp);
        AppendTmp();
        AppendText("kB");

        // gap= (average per frame outside Update/Draw) + updCalls= (Game1.Update calls in window)
        AppendGap(acc);
        AppendText(" updCalls=");
        il.Emit(OpCodes.Ldsfld, updCalls);
        il.Emit(OpCodes.Stloc, tmp);
        AppendTmp();

        // Console.WriteLine(line);
        il.Emit(OpCodes.Ldloc, line);
        il.Emit(OpCodes.Call, refs.ConsoleWriteLine);

        // ---- max line ----
        // line = "fps-profile-max: frame=";
        il.Emit(OpCodes.Ldstr, MaxLogPrefix + "frame=");
        il.Emit(OpCodes.Stloc, line);
        AppendTicks(frameMax);
        foreach ((int id, string label) in Slots)
        {
            AppendSlot(max, id, label);
        }

        // gap= (worst single-frame gap outside Update/Draw)
        AppendGap(max);

        // Console.WriteLine(line);
        il.Emit(OpCodes.Ldloc, line);
        il.Emit(OpCodes.Call, refs.ConsoleWriteLine);

        // allocLast = GC.GetTotalAllocatedBytes(false); sampled after printing so this
        // helper's own line-building strings are not counted in the next window's allocDelta.
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, refs.GcGetTotalAllocatedBytes);
        il.Emit(OpCodes.Stsfld, allocLast);

        // Reset the window: acc[0..SlotCount-1] = 0; max[0..SlotCount-1] = 0; frameCount = 0; frameTicks = 0; frameMax = 0; lastPrint = now;
        for (int slot = 0; slot < SlotCount; slot++)
        {
            foreach (FieldDefinition array in new[] { acc, max })
            {
                il.Emit(OpCodes.Ldsfld, array);
                il.Emit(OpCodes.Ldc_I4, slot);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Conv_I8);
                il.Emit(OpCodes.Stelem_I8);
            }
        }

        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, frameCount);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, frameTicks);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, frameMax);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, workUpd);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, workDraw);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Stsfld, updCalls);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Stsfld, lastPrint);
        il.Emit(OpCodes.Ret);
    }
}
