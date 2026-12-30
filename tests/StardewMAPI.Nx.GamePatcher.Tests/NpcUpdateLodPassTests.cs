using System.Collections;
using System.Globalization;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class NpcUpdateLodPassTests
{
    private const string PassId = GamePatchCatalog.NpcUpdateLodId;
    private const string HelperTypeName = "StardewMAPI.Nx.Diagnostics.NpcUpdateLod";
    private const long BaseElapsedTicks = 166667; // 16.6667 ms fixed step

    private static (int ExitCode, string StdOut, string StdErr) Run(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Cli_ListAndHelp_MentionNpcUpdateLod()
    {
        (int listExit, string listOut, _) = Run("list");
        Assert.Equal(0, listExit);
        Assert.Contains(PassId, listOut, StringComparison.Ordinal);
        Assert.Contains("Time-slice non-current-location NPC updates", listOut, StringComparison.Ordinal);

        (int helpExit, string helpOut, string helpErr) = Run("--help");
        Assert.Equal(0, helpExit);
        Assert.Equal(string.Empty, helpErr);
        Assert.Contains("GamePatcher.Cli", helpOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Definition_IsDefaultPass_WithKillSwitchesAndMovingKnobDocumented()
    {
        GamePatchDefinition definition = GamePatcher.Passes.Single(pass => pass.Id == PassId);
        Assert.Equal(GamePatchRisk.Medium, definition.Risk);
        Assert.Null(definition.TargetAssembly);
        Assert.Contains("STARDEWMAPI_NPC_LOD=0", definition.Description, StringComparison.Ordinal);
        Assert.Contains("STARDEWMAPI_NPC_LOD_MOVING=0", definition.Description, StringComparison.Ordinal);
        Assert.Contains("STARDEWMAPI_NPC_LOD_DIAG=1", definition.Description, StringComparison.Ordinal);
        Assert.Contains("get_speed", definition.Description, StringComparison.Ordinal);
        Assert.Contains("updateCharacters", definition.Target, StringComparison.Ordinal);
        Assert.Contains(PassId, GamePatcher.Passes.Select(pass => pass.Id));
        Assert.DoesNotContain("Opt-in", definition.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_OnFixture_RedirectsCharacterUpdateCallToHelper_WithValidValueTypeCalls()
    {
        using var workspace = new TestWorkspace();
        string input = CopyNpcLodFixture(workspace);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Single(pass.Changes);
        Assert.Contains("redirect", pass.Changes[0].Edit, StringComparison.Ordinal);
        Assert.Contains(pass.Details, d => d.Contains(HelperTypeName, StringComparison.Ordinal));
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        Assert.True(report.Output!.Verified);

        using ModuleDefinition output = ModuleDefinition.ReadModule(report.Output.AssemblyPath);
        TypeDefinition helper = output.GetType(HelperTypeName) ?? throw new InvalidOperationException("helper type missing");
        Assert.True(helper.IsPublic && helper.IsAbstract && helper.IsSealed);
        MethodDefinition update = helper.Methods.Single(m => m.Name == "Update");
        Assert.True(update.IsPublic && update.IsStatic);
        Assert.Equal(3, update.Parameters.Count);
        Assert.Equal("StardewValley.Character", update.Parameters[0].ParameterType.FullName);
        Assert.Equal("Microsoft.Xna.Framework.GameTime", update.Parameters[1].ParameterType.FullName);
        Assert.Equal("StardewValley.GameLocation", update.Parameters[2].ParameterType.FullName);
        foreach (string name in new[] { "IsMovingDisabled", "Configure", "GetMode", "IsAlwaysFull", "IsClassicFull", "GetScaled", "MaybeLog" })
        {
            Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == name));
        }

        // v2: the throttle branch reads Character.speed (get_speed), sets the scaled speed (set_speed),
        // calls update, and restores the old speed (second set_speed).
        List<Instruction> updateCalls = update.Body.Instructions
            .Where(i => i.Operand is MethodReference m && m.DeclaringType.FullName == "StardewValley.Character")
            .ToList();
        Assert.Contains(updateCalls, i => i.Operand is MethodReference { Name: "get_speed" });
        Assert.Equal(2, updateCalls.Count(i => i.Operand is MethodReference { Name: "set_speed" }));
        Assert.Contains(updateCalls, i => i.Operand is MethodReference { Name: "update" });
        int firstGetSpeed = update.Body.Instructions.ToList().FindIndex(i => i.Operand is MethodReference { Name: "get_speed" });
        int firstSetSpeed = update.Body.Instructions.ToList().FindIndex(i => i.Operand is MethodReference { Name: "set_speed" });
        // Last Character.update call is the throttled branch (the first one is the full-rate fast path).
        int updateIndex = update.Body.Instructions.ToList().FindLastIndex(i => i.Operand is MethodReference { Name: "update", DeclaringType.FullName: "StardewValley.Character" });
        int lastSetSpeed = update.Body.Instructions.ToList().FindLastIndex(i => i.Operand is MethodReference { Name: "set_speed" });
        Assert.True(firstGetSpeed >= 0 && firstGetSpeed < firstSetSpeed && firstSetSpeed < updateIndex && updateIndex < lastSetSpeed);

        // Value-type instance methods (Int32.ToString, TimeSpan.get_Ticks) must be called on a managed
        // pointer (ldloca), otherwise mono-aot-cross rejects the helper with "Invalid IL code ... call".
        AssertValueTypeInstanceCallsUseAddress(helper);

        TypeDefinition location = output.GetType("StardewValley.GameLocation")!;
        MethodDefinition updateCharacters = location.Methods.Single(m => m.Name == "updateCharacters");
        var calls = updateCharacters.Body.Instructions.Where(i => i.OpCode.Code == Code.Call && i.Operand is MethodReference).Select(i => (MethodReference)i.Operand).ToList();
        Assert.Contains(calls, m => m.DeclaringType.FullName == HelperTypeName && m.Name == "Update");
        Assert.DoesNotContain(updateCharacters.Body.Instructions, i => i.Operand is MethodReference m && m.DeclaringType.FullName == "StardewValley.Character" && m.Name == "update");

        // Idempotent: a second scan sees the helper and skips.
        GamePatchReport second = GamePatcher.Scan(report.Output.AssemblyPath, new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(second.Errors);
        Assert.Equal(GamePatchStatus.Skipped, TestAssert.Pass(second, PassId).Status);
    }

    [Fact]
    public void Scan_AssemblyWithoutGameTypes_ReportsSkippedNotApplied()
    {
        GamePatchReport report = GamePatcher.Scan(TestWorkspace.LibraryAssemblyPath, new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("not found", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
    }

    [Fact]
    public void Patched_DefaultCadence_ThrottlesAllNonCurrentNpcsIncludingWalkersAndMonsters_WithScaledTimeAndSpeed()
    {
        using var env = new EnvScope("STARDEWMAPI_NPC_LOD", null);
        using var envMoving = new EnvScope("STARDEWMAPI_NPC_LOD_MOVING", null);
        using var envDiag = new EnvScope("STARDEWMAPI_NPC_LOD_DIAG", null);
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace);
        patched.InvokeStatic("StardewValley.Game1", "Reset");

        object current = patched.CreateInstance("StardewValley.GameLocation");
        object other = patched.CreateInstance("StardewValley.GameLocation");
        SetCurrentLocation(patched, current);

        // Current-location NPC: always full rate, unscaled time, speed never touched.
        object currentIdle = AddNpc(patched, current, "StardewValley.NPC");
        // Non-current location: still always full rate.
        object otherTemporaryController = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherTemporaryController, "temporaryController", patched.CreateInstance("StardewValley.PathFindController"));
        object otherDirections = AddNpc(patched, other, "StardewValley.NPC");
        SetProperty(otherDirections, "DirectionsToNewLocation", new object());
        object otherForce = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherForce, "forceUpdateTimer", 10);
        object otherHorse = AddNpc(patched, other, "StardewValley.Characters.Horse");
        // Non-current location with a farmer: full rate.
        object occupied = patched.CreateInstance("StardewValley.GameLocation");
        object farmer = patched.CreateInstance("StardewValley.Farmer");
        object farmers = GetField(occupied, "farmers");
        PatchedAssembly.InvokeMethod(farmers.GetType(), "Add", isStatic: false, instance: farmers, args: [farmer]);
        object occupiedIdle = AddNpc(patched, occupied, "StardewValley.NPC");

        var alwaysFull = new[] { currentIdle, otherTemporaryController, otherDirections, otherForce, otherHorse, occupiedIdle };

        // v2 default (STARDEWMAPI_NPC_LOD_MOVING unset -> 1): idle, walkers, square, schedule delay,
        // isMoving() and Monster in non-current locations are all throttled at 1/3 with scaled time/speed.
        object otherIdle = AddNpc(patched, other, "StardewValley.NPC");
        object otherWalking = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherWalking, "controller", patched.CreateInstance("StardewValley.PathFindController"));
        object otherSquare = AddNpc(patched, other, "StardewValley.NPC");
        SetProperty(otherSquare, "IsWalkingInSquare", true);
        object otherDelay = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherDelay, "currentScheduleDelay", 0.5f);
        object otherMoving = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherMoving, "moving", true);
        object otherMonster = AddNpc(patched, other, "StardewValley.Monsters.Monster");

        var throttled = new[] { otherIdle, otherWalking, otherSquare, otherDelay, otherMoving, otherMonster };

        const int ticks = 300;
        var lastTotals = new Dictionary<object, long>();
        int[] callsBefore = throttled.Select(npc => GetInt(npc, "UpdateCalls")).ToArray();
        var allNpcs = alwaysFull.Concat(throttled).ToArray();
        for (int tick = 1; tick <= ticks; tick++)
        {
            patched.SetStaticField("StardewValley.Game1", "ticks", tick);
            var time = patched.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
            patched.Invoke(current, "TickCharacters", time);
            patched.Invoke(other, "TickCharacters", time);
            patched.Invoke(occupied, "TickCharacters", time);
            Assert.Equal(BaseElapsedTicks, ((TimeSpan)GetProperty(time, "ElapsedGameTime")).Ticks); // original GameTime is never mutated
            for (int i = 0; i < throttled.Length; i++)
            {
                if (GetInt(throttled[i], "UpdateCalls") != callsBefore[i])
                {
                    callsBefore[i] = GetInt(throttled[i], "UpdateCalls");
                    lastTotals[throttled[i]] = ((TimeSpan)GetProperty(time, "TotalGameTime")).Ticks;
                }
            }

            foreach (object npc in allNpcs)
            {
                Assert.Equal(2, GetPropertyInt(npc, "speed")); // old speed restored after every call
            }
        }

        foreach (object npc in alwaysFull)
        {
            Assert.Equal(ticks, GetInt(npc, "UpdateCalls"));
            Assert.Equal(BaseElapsedTicks, GetLong(npc, "LastElapsedTicks"));
            Assert.Equal(2, GetInt(npc, "LastSpeedDuringUpdate"));
            Assert.Equal(0, GetInt(npc, "SpeedSetCalls"));
        }

        foreach (object npc in throttled)
        {
            Assert.Equal(ticks / 3, GetInt(npc, "UpdateCalls"));
            Assert.Equal(3 * BaseElapsedTicks, GetLong(npc, "LastElapsedTicks"));
            Assert.Equal(lastTotals[npc], GetLong(npc, "LastTotalTicks"));
            Assert.Equal(6, GetInt(npc, "LastSpeedDuringUpdate")); // speed 2 * period 3
            Assert.Equal(2 * (ticks / 3), GetInt(npc, "SpeedSetCalls"));
            Assert.NotSame(GetField(currentIdle, "LastTime"), GetField(npc, "LastTime"));
        }

        // Diagnostic counters (incremented even with DIAG off): 5 of the 6 throttled kinds are "classic
        // moving" kinds (idle is not), so _lodMove = 5 kinds * 100 updates.
        Assert.Equal(1800, patched.GetStaticInt(HelperTypeName, "_full")); // 6 always-full NPCs * 300
        Assert.Equal(600, patched.GetStaticInt(HelperTypeName, "_lod")); // 6 throttled NPCs * 100
        Assert.Equal(500, patched.GetStaticInt(HelperTypeName, "_lodMove"));
        Assert.Equal(1200, patched.GetStaticInt(HelperTypeName, "_skip")); // 6 throttled NPCs * 200
    }

    [Fact]
    public void Patched_EventFestivalPauseAndTemporaryLocation_KeepFullUpdatesIncludingWalkers()
    {
        using var env = new EnvScope("STARDEWMAPI_NPC_LOD", null);
        using var envMoving = new EnvScope("STARDEWMAPI_NPC_LOD_MOVING", null);
        using var envDiag = new EnvScope("STARDEWMAPI_NPC_LOD_DIAG", null);
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace);
        patched.InvokeStatic("StardewValley.Game1", "Reset");
        object current = patched.CreateInstance("StardewValley.GameLocation");
        object other = patched.CreateInstance("StardewValley.GameLocation");
        SetCurrentLocation(patched, current);
        object idle = AddNpc(patched, other, "StardewValley.NPC");
        object walker = AddNpc(patched, other, "StardewValley.NPC");
        SetField(walker, "controller", patched.CreateInstance("StardewValley.PathFindController"));
        object monster = AddNpc(patched, other, "StardewValley.Monsters.Monster");
        object horse = AddNpc(patched, other, "StardewValley.Characters.Horse");
        object force = AddNpc(patched, other, "StardewValley.NPC");
        SetField(force, "forceUpdateTimer", 5);

        void RunTicks(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                int tick = (int)patched.GetStaticField("StardewValley.Game1", "ticks")! + 1;
                patched.SetStaticField("StardewValley.Game1", "ticks", tick);
                var time = patched.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
                patched.Invoke(current, "TickCharacters", time);
                patched.Invoke(other, "TickCharacters", time);
            }
        }

        RunTicks(30);
        Assert.Equal(10, GetInt(idle, "UpdateCalls"));
        Assert.Equal(10, GetInt(walker, "UpdateCalls"));
        Assert.Equal(10, GetInt(monster, "UpdateCalls"));
        Assert.Equal(30, GetInt(horse, "UpdateCalls"));
        Assert.Equal(30, GetInt(force, "UpdateCalls"));
        Assert.Equal(6, GetInt(walker, "LastSpeedDuringUpdate"));

        // Game1.eventUp -> full rate for every character, original unscaled GameTime and speed.
        patched.SetStaticField("StardewValley.Game1", "eventUp", true);
        RunTicks(30);
        foreach (object npc in new[] { idle, walker, monster })
        {
            Assert.Equal(40, GetInt(npc, "UpdateCalls"));
            Assert.Equal(BaseElapsedTicks, GetLong(npc, "LastElapsedTicks"));
            Assert.Equal(2, GetInt(npc, "LastSpeedDuringUpdate"));
        }

        Assert.Equal(60, GetInt(horse, "UpdateCalls"));
        Assert.Equal(60, GetInt(force, "UpdateCalls"));
        patched.SetStaticField("StardewValley.Game1", "eventUp", false);

        // Festival -> full rate.
        patched.SetStaticField("StardewValley.Game1", "festival", true);
        RunTicks(30);
        Assert.Equal(70, GetInt(idle, "UpdateCalls"));
        Assert.Equal(70, GetInt(walker, "UpdateCalls"));
        Assert.Equal(70, GetInt(monster, "UpdateCalls"));
        patched.SetStaticField("StardewValley.Game1", "festival", false);

        // location.currentEvent != null -> full rate.
        SetField(other, "currentEvent", patched.CreateInstance("StardewValley.Event"));
        RunTicks(30);
        Assert.Equal(100, GetInt(idle, "UpdateCalls"));
        Assert.Equal(100, GetInt(walker, "UpdateCalls"));
        Assert.Equal(100, GetInt(monster, "UpdateCalls"));
        SetField(other, "currentEvent", null);

        // Temporary location -> full rate.
        SetProperty(other, "IsTemporary", true);
        RunTicks(30);
        Assert.Equal(130, GetInt(idle, "UpdateCalls"));
        Assert.Equal(130, GetInt(walker, "UpdateCalls"));
        Assert.Equal(130, GetInt(monster, "UpdateCalls"));
        SetProperty(other, "IsTemporary", false);

        // Current location set to null -> full rate.
        SetCurrentLocation(patched, null);
        RunTicks(30);
        Assert.Equal(160, GetInt(idle, "UpdateCalls"));
        Assert.Equal(160, GetInt(walker, "UpdateCalls"));
        Assert.Equal(160, GetInt(monster, "UpdateCalls"));
        SetCurrentLocation(patched, current);

        // Paused (shouldTimePass false): only forceUpdateTimer NPCs and Horse run, with the original unscaled time.
        patched.SetStaticField("StardewValley.Game1", "timePasses", false);
        int forceBefore = GetInt(force, "UpdateCalls");
        int idleBefore = GetInt(idle, "UpdateCalls");
        int walkerBefore = GetInt(walker, "UpdateCalls");
        int horseBefore = GetInt(horse, "UpdateCalls");
        RunTicks(9);
        Assert.Equal(forceBefore + 9, GetInt(force, "UpdateCalls"));
        Assert.Equal(horseBefore + 9, GetInt(horse, "UpdateCalls"));
        Assert.Equal(idleBefore, GetInt(idle, "UpdateCalls"));
        Assert.Equal(walkerBefore, GetInt(walker, "UpdateCalls"));
        Assert.Equal(BaseElapsedTicks, GetLong(force, "LastElapsedTicks"));
        Assert.Equal(BaseElapsedTicks, GetLong(horse, "LastElapsedTicks"));
        Assert.Equal(2, GetInt(walker, "LastSpeedDuringUpdate"));
        patched.SetStaticField("StardewValley.Game1", "timePasses", true);
    }

    [Fact]
    public void Patched_MovingLodDisabled_RestoresV1Policy_OnlyIdleNpcsThrottled()
    {
        using var env = new EnvScope("STARDEWMAPI_NPC_LOD", null);
        using var envMoving = new EnvScope("STARDEWMAPI_NPC_LOD_MOVING", "0");
        using var envDiag = new EnvScope("STARDEWMAPI_NPC_LOD_DIAG", null);
        using var workspace = new TestWorkspace();

        foreach (string disabledValue in new[] { "0", "off", "false" })
        {
            envMoving.Value = disabledValue;
            using PatchedAssembly patched = ApplyAndLoad(workspace, workspaceName: "v1-" + disabledValue);
            patched.InvokeStatic("StardewValley.Game1", "Reset");
            object current = patched.CreateInstance("StardewValley.GameLocation");
            object other = patched.CreateInstance("StardewValley.GameLocation");
            SetCurrentLocation(patched, current);

            object idle = AddNpc(patched, other, "StardewValley.NPC");
            object walking = AddNpc(patched, other, "StardewValley.NPC");
            SetField(walking, "controller", patched.CreateInstance("StardewValley.PathFindController"));
            object square = AddNpc(patched, other, "StardewValley.NPC");
            SetProperty(square, "IsWalkingInSquare", true);
            object delay = AddNpc(patched, other, "StardewValley.NPC");
            SetField(delay, "currentScheduleDelay", 0.5f);
            object moving = AddNpc(patched, other, "StardewValley.NPC");
            SetField(moving, "moving", true);
            object monster = AddNpc(patched, other, "StardewValley.Monsters.Monster");
            object horse = AddNpc(patched, other, "StardewValley.Characters.Horse");
            object temporaryController = AddNpc(patched, other, "StardewValley.NPC");
            SetField(temporaryController, "temporaryController", patched.CreateInstance("StardewValley.PathFindController"));
            object directions = AddNpc(patched, other, "StardewValley.NPC");
            SetProperty(directions, "DirectionsToNewLocation", new object());
            object force = AddNpc(patched, other, "StardewValley.NPC");
            SetField(force, "forceUpdateTimer", 10);

            var fullRate = new[] { walking, square, delay, moving, monster, horse, temporaryController, directions, force };
            for (int tick = 1; tick <= 90; tick++)
            {
                patched.SetStaticField("StardewValley.Game1", "ticks", tick);
                var time = patched.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
                patched.Invoke(current, "TickCharacters", time);
                patched.Invoke(other, "TickCharacters", time);
                Assert.Equal(2, GetPropertyInt(idle, "speed"));
                foreach (object npc in fullRate)
                {
                    Assert.Equal(2, GetPropertyInt(npc, "speed"));
                }
            }

            foreach (object npc in fullRate)
            {
                Assert.Equal(90, GetInt(npc, "UpdateCalls"));
                Assert.Equal(BaseElapsedTicks, GetLong(npc, "LastElapsedTicks"));
                Assert.Equal(2, GetInt(npc, "LastSpeedDuringUpdate"));
                Assert.Equal(0, GetInt(npc, "SpeedSetCalls"));
            }

            Assert.Equal(30, GetInt(idle, "UpdateCalls"));
            Assert.Equal(3 * BaseElapsedTicks, GetLong(idle, "LastElapsedTicks"));
            Assert.Equal(6, GetInt(idle, "LastSpeedDuringUpdate"));
            Assert.Equal(810, patched.GetStaticInt(HelperTypeName, "_full")); // 9 always-full NPCs * 90
            Assert.Equal(30, patched.GetStaticInt(HelperTypeName, "_lod"));
            Assert.Equal(0, patched.GetStaticInt(HelperTypeName, "_lodMove"));
            Assert.Equal(60, patched.GetStaticInt(HelperTypeName, "_skip"));
        }
    }

    [Fact]
    public void Patched_KillSwitch_CustomPeriod_AndTimeReference()
    {
        using var workspace = new TestWorkspace();
        using var env = new EnvScope("STARDEWMAPI_NPC_LOD", "0");
        using var envMoving = new EnvScope("STARDEWMAPI_NPC_LOD_MOVING", null);
        using var envDiag = new EnvScope("STARDEWMAPI_NPC_LOD_DIAG", null);
        using (PatchedAssembly off = ApplyAndLoad(workspace, workspaceName: "off"))
        {
            off.InvokeStatic("StardewValley.Game1", "Reset");
            object current = off.CreateInstance("StardewValley.GameLocation");
            object other = off.CreateInstance("StardewValley.GameLocation");
            SetCurrentLocation(off, current);
            object idle = AddNpc(off, other, "StardewValley.NPC");
            object walking = AddNpc(off, other, "StardewValley.NPC");
            SetField(walking, "controller", off.CreateInstance("StardewValley.PathFindController"));
            object monster = AddNpc(off, other, "StardewValley.Monsters.Monster");
            for (int tick = 1; tick <= 30; tick++)
            {
                off.SetStaticField("StardewValley.Game1", "ticks", tick);
                var time = off.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
                off.Invoke(other, "TickCharacters", time);
                Assert.Same(time, GetField(idle, "LastTime"));
                Assert.Same(time, GetField(walking, "LastTime"));
                Assert.Same(time, GetField(monster, "LastTime"));
            }

            foreach (object npc in new[] { idle, walking, monster })
            {
                Assert.Equal(30, GetInt(npc, "UpdateCalls"));
                Assert.Equal(BaseElapsedTicks, GetLong(npc, "LastElapsedTicks"));
                Assert.Equal(0, GetInt(npc, "SpeedSetCalls"));
            }
        }

        env.Value = "2";
        using (PatchedAssembly period2 = ApplyAndLoad(workspace, workspaceName: "p2"))
        {
            period2.InvokeStatic("StardewValley.Game1", "Reset");
            object current = period2.CreateInstance("StardewValley.GameLocation");
            object other = period2.CreateInstance("StardewValley.GameLocation");
            SetCurrentLocation(period2, current);
            object idle = AddNpc(period2, other, "StardewValley.NPC");
            object walking = AddNpc(period2, other, "StardewValley.NPC");
            SetField(walking, "controller", period2.CreateInstance("StardewValley.PathFindController"));
            for (int tick = 1; tick <= 40; tick++)
            {
                period2.SetStaticField("StardewValley.Game1", "ticks", tick);
                var time = period2.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
                period2.Invoke(other, "TickCharacters", time);
            }

            Assert.Equal(20, GetInt(idle, "UpdateCalls"));
            Assert.Equal(2 * BaseElapsedTicks, GetLong(idle, "LastElapsedTicks"));
            Assert.Equal(4, GetInt(idle, "LastSpeedDuringUpdate")); // speed 2 * period 2
            Assert.Equal(20, GetInt(walking, "UpdateCalls"));
            Assert.Equal(2 * BaseElapsedTicks, GetLong(walking, "LastElapsedTicks"));
            Assert.Equal(4, GetInt(walking, "LastSpeedDuringUpdate"));
            Assert.Equal(2, GetPropertyInt(walking, "speed"));
        }

        env.Value = "off";
        using (PatchedAssembly offWord = ApplyAndLoad(workspace, workspaceName: "offword"))
        {
            offWord.InvokeStatic("StardewValley.Game1", "Reset");
            object current = offWord.CreateInstance("StardewValley.GameLocation");
            object other = offWord.CreateInstance("StardewValley.GameLocation");
            SetCurrentLocation(offWord, current);
            object idle = AddNpc(offWord, other, "StardewValley.NPC");
            for (int tick = 1; tick <= 12; tick++)
            {
                offWord.SetStaticField("StardewValley.Game1", "ticks", tick);
                var time = offWord.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
                offWord.Invoke(other, "TickCharacters", time);
            }

            Assert.Equal(12, GetInt(idle, "UpdateCalls"));
            Assert.Equal(BaseElapsedTicks, GetLong(idle, "LastElapsedTicks"));
            Assert.Equal(0, GetInt(idle, "SpeedSetCalls"));
        }
    }

    [Fact]
    public void Patched_SpeedScaling_ClampsAt12_AndRestoresOldValue()
    {
        using var env = new EnvScope("STARDEWMAPI_NPC_LOD", null);
        using var envMoving = new EnvScope("STARDEWMAPI_NPC_LOD_MOVING", null);
        using var envDiag = new EnvScope("STARDEWMAPI_NPC_LOD_DIAG", null);
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace);
        patched.InvokeStatic("StardewValley.Game1", "Reset");
        object current = patched.CreateInstance("StardewValley.GameLocation");
        object other = patched.CreateInstance("StardewValley.GameLocation");
        SetCurrentLocation(patched, current);

        object slowWalker = AddNpc(patched, other, "StardewValley.NPC");
        SetField(slowWalker, "controller", patched.CreateInstance("StardewValley.PathFindController"));
        SetProperty(slowWalker, "speed", 5); // 5 * 3 = 15 -> clamped 12
        object fastMonster = AddNpc(patched, other, "StardewValley.Monsters.Monster");
        SetProperty(fastMonster, "speed", 4); // 4 * 3 = 12 (exact boundary)
        object zeroSpeedNpc = AddNpc(patched, other, "StardewValley.NPC");
        SetField(zeroSpeedNpc, "controller", patched.CreateInstance("StardewValley.PathFindController"));
        SetProperty(zeroSpeedNpc, "speed", 0); // 0 * 3 = 0

        for (int tick = 1; tick <= 30; tick++)
        {
            patched.SetStaticField("StardewValley.Game1", "ticks", tick);
            var time = patched.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
            patched.Invoke(other, "TickCharacters", time);
            Assert.Equal(5, GetPropertyInt(slowWalker, "speed"));
            Assert.Equal(4, GetPropertyInt(fastMonster, "speed"));
            Assert.Equal(0, GetPropertyInt(zeroSpeedNpc, "speed"));
        }

        Assert.Equal(10, GetInt(slowWalker, "UpdateCalls"));
        Assert.Equal(12, GetInt(slowWalker, "LastSpeedDuringUpdate"));
        Assert.Equal(10, GetInt(fastMonster, "UpdateCalls"));
        Assert.Equal(12, GetInt(fastMonster, "LastSpeedDuringUpdate"));
        Assert.Equal(10, GetInt(zeroSpeedNpc, "UpdateCalls"));
        Assert.Equal(0, GetInt(zeroSpeedNpc, "LastSpeedDuringUpdate"));
    }

    [Fact]
    public void Patched_ThrottledUpdateThrows_RestoresOriginalSpeed()
    {
        using var env = new EnvScope("STARDEWMAPI_NPC_LOD", null);
        using var envMoving = new EnvScope("STARDEWMAPI_NPC_LOD_MOVING", null);
        using var envDiag = new EnvScope("STARDEWMAPI_NPC_LOD_DIAG", null);
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace);
        patched.InvokeStatic("StardewValley.Game1", "Reset");
        object current = patched.CreateInstance("StardewValley.GameLocation");
        object other = patched.CreateInstance("StardewValley.GameLocation");
        SetCurrentLocation(patched, current);
        object npc = AddNpc(patched, other, "StardewValley.NPC");
        SetField(npc, "controller", patched.CreateInstance("StardewValley.PathFindController"));
        SetField(npc, "ThrowOnUpdate", true);
        SetProperty(npc, "speed", 5);

        int throws = 0;
        for (int tick = 1; tick <= 12; tick++)
        {
            patched.SetStaticField("StardewValley.Game1", "ticks", tick);
            var time = patched.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
            try
            {
                patched.Invoke(other, "TickCharacters", time);
            }
            catch (TargetInvocationException)
            {
                throws++;
            }

            Assert.Equal(5, GetPropertyInt(npc, "speed"));
        }

        Assert.True(throws > 0, "expected at least one throttled update to throw");
        Assert.Equal(5, GetPropertyInt(npc, "speed"));
    }

    [Fact]
    public void RealGameDll_WhenPresent_AppliesPassWithSpeedScalingAndVerifies()
    {
        const string steam = @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Stardew Valley.dll";
        if (!File.Exists(steam))
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string inputHash = TestWorkspace.Sha256OfFile(steam);
        GamePatchReport report = GamePatcher.Apply(steam, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(steam));
        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.True(report.Output!.Verified);
        Assert.Contains(pass.Changes, c => c.Method.StartsWith("StardewValley.GameLocation::updateCharacters", StringComparison.Ordinal));

        using ModuleDefinition output = ModuleDefinition.ReadModule(report.Output.AssemblyPath);
        TypeDefinition helper = output.GetType(HelperTypeName) ?? throw new InvalidOperationException("helper type missing");
        MethodDefinition update = helper.Methods.Single(m => m.Name == "Update");
        Assert.Contains(update.Body.Instructions, i => i.Operand is MethodReference { Name: "get_speed", DeclaringType.FullName: "StardewValley.Character" });
        Assert.Equal(2, update.Body.Instructions.Count(i => i.Operand is MethodReference { Name: "set_speed", DeclaringType.FullName: "StardewValley.Character" }));
        AssertValueTypeInstanceCallsUseAddress(helper);
    }

    /// <summary>
    /// Every call to an instance method declared on a value type (System.Int32, System.TimeSpan) in the
    /// generated helper must load its 'this' as a managed pointer (ldloca), not the value (ldloc/ldsfld/ldc):
    /// desktop JIT tolerates the value form, mono-aot-cross rejects it with "Invalid IL code ... call".
    /// </summary>
    private static void AssertValueTypeInstanceCallsUseAddress(TypeDefinition helper)
    {
        foreach (MethodDefinition method in helper.Methods.Where(m => m.HasBody))
        {
            IList<Instruction> instructions = method.Body.Instructions;
            for (int i = 0; i < instructions.Count; i++)
            {
                Instruction instruction = instructions[i];
                if (instruction.OpCode.Code != Code.Call || instruction.Operand is not MethodReference callee)
                {
                    continue;
                }

                bool valueTypeInstance = callee.DeclaringType.FullName is "System.Int32" or "System.TimeSpan" && callee.HasThis;
                if (!valueTypeInstance)
                {
                    continue;
                }

                Assert.True(i > 0, $"{method.Name}: value-type call {callee.FullName} at index 0 has no 'this' load");
                Code previous = instructions[i - 1].OpCode.Code;
                Assert.True(
                    previous is Code.Ldloca or Code.Ldloca_S,
                    $"{method.Name}: call to value-type instance method {callee.FullName} at index {i} must take its 'this' from ldloca, found {previous}");
            }
        }
    }

    private static string CopyNpcLodFixture(TestWorkspace workspace)
    {
        string source = Path.Combine(AppContext.BaseDirectory, "FixtureNpcLod.dll");
        Assert.True(File.Exists(source), $"FixtureNpcLod.dll not found at {source}");
        string directory = workspace.PathOf("game");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, "FixtureNpcLod.dll");
        File.WriteAllBytes(target, File.ReadAllBytes(source));
        return target;
    }

    private static PatchedAssembly ApplyAndLoad(TestWorkspace workspace, string? workspaceName = null)
    {
        string input = CopyNpcLodFixture(workspace);
        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out" + (workspaceName ?? string.Empty)), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        Assert.Equal(GamePatchStatus.Applied, TestAssert.Pass(report, PassId).Status);
        return PatchedAssembly.Load(report.Output!.AssemblyPath);
    }

    /// <summary>Sets a process environment variable for the duration of a test and restores the previous value.</summary>
    private sealed class EnvScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _old;

        public EnvScope(string name, string? value)
        {
            _name = name;
            _old = Environment.GetEnvironmentVariable(name);
            Value = value;
        }

        public string? Value
        {
            set => Environment.SetEnvironmentVariable(_name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _old);
    }

    private static object AddNpc(PatchedAssembly patched, object location, string npcTypeName)
    {
        object npc = patched.CreateInstance(npcTypeName);
        object characters = GetField(location, "characters");
        ((IList)characters).Add(npc);
        return npc;
    }

    private static void SetCurrentLocation(PatchedAssembly patched, object? location)
    {
        PropertyInfo property = patched.Type("StardewValley.Game1").GetProperty("currentLocation", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("Game1.currentLocation property missing");
        property.SetValue(null, location);
    }

    private static object GetField(object instance, string name)
    {
        FieldInfo field = instance.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Field {instance.GetType().FullName}.{name} not found");
        return field.GetValue(instance)!;
    }

    private static void SetField(object instance, string name, object? value)
    {
        FieldInfo field = instance.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Field {instance.GetType().FullName}.{name} not found");
        field.SetValue(instance, value);
    }

    private static object GetProperty(object instance, string name)
    {
        PropertyInfo property = instance.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Property {instance.GetType().FullName}.{name} not found");
        return property.GetValue(instance)!;
    }

    private static void SetProperty(object instance, string name, object? value)
    {
        PropertyInfo property = instance.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Property {instance.GetType().FullName}.{name} not found");
        property.SetValue(instance, value);
    }

    private static int GetPropertyInt(object instance, string name) => (int)GetProperty(instance, name);

    private static int GetInt(object instance, string name) => (int)GetField(instance, name);

    private static long GetLong(object instance, string name) => (long)GetField(instance, name);
}
