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
        Assert.Contains("Time-slice idle NPC updates", listOut, StringComparison.Ordinal);

        (int helpExit, string helpOut, string helpErr) = Run("--help");
        Assert.Equal(0, helpExit);
        Assert.Equal(string.Empty, helpErr);
        Assert.Contains("GamePatcher.Cli", helpOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Definition_IsDefaultLowRiskPass_WithKillSwitchDocumented()
    {
        GamePatchDefinition definition = GamePatcher.Passes.Single(pass => pass.Id == PassId);
        Assert.Equal(GamePatchRisk.Low, definition.Risk);
        Assert.Null(definition.TargetAssembly);
        Assert.Contains("STARDEWMAPI_NPC_LOD=0", definition.Description, StringComparison.Ordinal);
        Assert.Contains("STARDEWMAPI_NPC_LOD_DIAG=1", definition.Description, StringComparison.Ordinal);
        Assert.Contains("updateCharacters", definition.Target, StringComparison.Ordinal);
        Assert.Contains(PassId, GamePatcher.Passes.Select(pass => pass.Id));
        Assert.DoesNotContain("Opt-in", definition.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_OnFixture_RedirectsCharacterUpdateCallToHelper()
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
        foreach (string name in new[] { "Configure", "GetMode", "IsFullUpdate", "GetScaled", "MaybeLog" })
        {
            Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == name));
        }

        // Int32.ToString() is an instance method on a value type: its 'this' must be an address
        // (ldloca), otherwise Mono AOT rejects the helper with "Invalid IL code ... call".
        MethodDefinition maybeLog = helper.Methods.Single(m => m.Name == "MaybeLog");
        for (int i = 1; i < maybeLog.Body.Instructions.Count; i++)
        {
            Instruction instruction = maybeLog.Body.Instructions[i];
            if (instruction.OpCode.Code == Code.Call
                && instruction.Operand is MethodReference { Name: "ToString", DeclaringType.FullName: "System.Int32" })
            {
                Code previous = maybeLog.Body.Instructions[i - 1].OpCode.Code;
                Assert.True(previous is Code.Ldloca or Code.Ldloca_S, $"MaybeLog must pass an int address to Int32.ToString (found {previous} at index {i})");
            }
        }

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
    public void Patched_DefaultCadence_ThrottlesOnlyIdleNonCurrentNpcs_WithScaledTime()
    {
        using var env = new EnvScope("STARDEWMAPI_NPC_LOD", null);
        using var envDiag = new EnvScope("STARDEWMAPI_NPC_LOD_DIAG", null);
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace);
        patched.InvokeStatic("StardewValley.Game1", "Reset");

        object current = patched.CreateInstance("StardewValley.GameLocation");
        object other = patched.CreateInstance("StardewValley.GameLocation");
        SetCurrentLocation(patched, current);

        // Current-location idle NPC: always full rate.
        object currentIdle = AddNpc(patched, current, "StardewValley.NPC");
        // Non-current idle NPC: throttled (default period 3).
        object otherIdle = AddNpc(patched, other, "StardewValley.NPC");
        // Non-current active NPCs: always full rate.
        object otherWalking = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherWalking, "controller", patched.CreateInstance("StardewValley.PathFindController"));
        object otherTemporaryController = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherTemporaryController, "temporaryController", patched.CreateInstance("StardewValley.PathFindController"));
        object otherSquare = AddNpc(patched, other, "StardewValley.NPC");
        SetProperty(otherSquare, "IsWalkingInSquare", true);
        object otherDirections = AddNpc(patched, other, "StardewValley.NPC");
        SetProperty(otherDirections, "DirectionsToNewLocation", new object());
        object otherDelay = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherDelay, "currentScheduleDelay", 0.5f);
        object otherForce = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherForce, "forceUpdateTimer", 10);
        object otherMoving = AddNpc(patched, other, "StardewValley.NPC");
        SetField(otherMoving, "moving", true);
        object otherMonster = AddNpc(patched, other, "StardewValley.Monsters.Monster");
        object otherHorse = AddNpc(patched, other, "StardewValley.Characters.Horse");
        // Non-current location with a farmer: full rate.
        object occupied = patched.CreateInstance("StardewValley.GameLocation");
        object farmer = patched.CreateInstance("StardewValley.Farmer");
        object farmers = GetField(occupied, "farmers");
        PatchedAssembly.InvokeMethod(farmers.GetType(), "Add", isStatic: false, instance: farmers, args: [farmer]);
        object occupiedIdle = AddNpc(patched, occupied, "StardewValley.NPC");

        var active = new[]
        {
            currentIdle, otherWalking, otherTemporaryController, otherSquare, otherDirections, otherDelay, otherForce, otherMoving, otherMonster, otherHorse, occupiedIdle,
        };

        const int ticks = 300;
        int idleCallsBefore = 0;
        long idleLastTotal = 0;
        for (int tick = 1; tick <= ticks; tick++)
        {
            patched.SetStaticField("StardewValley.Game1", "ticks", tick);
            var time = patched.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
            patched.Invoke(current, "TickCharacters", time);
            patched.Invoke(other, "TickCharacters", time);
            patched.Invoke(occupied, "TickCharacters", time);
            Assert.Equal(BaseElapsedTicks, ((TimeSpan)GetProperty(time, "ElapsedGameTime")).Ticks); // original GameTime is never mutated
            if (GetInt(otherIdle, "UpdateCalls") != idleCallsBefore)
            {
                idleCallsBefore = GetInt(otherIdle, "UpdateCalls");
                idleLastTotal = ((TimeSpan)GetProperty(time, "TotalGameTime")).Ticks;
            }
        }

        foreach (object npc in active)
        {
            Assert.Equal(ticks, GetInt(npc, "UpdateCalls"));
        }

        // Idle non-current NPC: exactly one in every 3 game ticks, with 3x scaled elapsed time.
        Assert.Equal(ticks / 3, GetInt(otherIdle, "UpdateCalls"));
        Assert.Equal(3 * BaseElapsedTicks, GetLong(otherIdle, "LastElapsedTicks"));
        Assert.Equal(idleLastTotal, GetLong(otherIdle, "LastTotalTicks"));
        Assert.NotSame(GetField(currentIdle, "LastTime"), GetField(otherIdle, "LastTime"));
    }

    [Fact]
    public void Patched_EventFestivalPauseAndTemporaryLocation_KeepFullUpdates()
    {
        using var env = new EnvScope("STARDEWMAPI_NPC_LOD", null);
        using var envDiag = new EnvScope("STARDEWMAPI_NPC_LOD_DIAG", null);
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace);
        patched.InvokeStatic("StardewValley.Game1", "Reset");
        object current = patched.CreateInstance("StardewValley.GameLocation");
        object other = patched.CreateInstance("StardewValley.GameLocation");
        SetCurrentLocation(patched, current);
        object idle = AddNpc(patched, other, "StardewValley.NPC");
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

        // Game1.eventUp -> full rate.
        patched.SetStaticField("StardewValley.Game1", "eventUp", true);
        RunTicks(30);
        Assert.Equal(40, GetInt(idle, "UpdateCalls"));
        Assert.Equal(60, GetInt(force, "UpdateCalls"));
        Assert.Equal(BaseElapsedTicks, GetLong(idle, "LastElapsedTicks"));
        patched.SetStaticField("StardewValley.Game1", "eventUp", false);

        // Festival -> full rate.
        patched.SetStaticField("StardewValley.Game1", "festival", true);
        RunTicks(30);
        Assert.Equal(70, GetInt(idle, "UpdateCalls"));
        patched.SetStaticField("StardewValley.Game1", "festival", false);

        // location.currentEvent != null -> full rate.
        SetField(other, "currentEvent", patched.CreateInstance("StardewValley.Event"));
        RunTicks(30);
        Assert.Equal(100, GetInt(idle, "UpdateCalls"));
        SetField(other, "currentEvent", null);

        // Temporary location -> full rate.
        SetProperty(other, "IsTemporary", true);
        RunTicks(30);
        Assert.Equal(130, GetInt(idle, "UpdateCalls"));
        SetProperty(other, "IsTemporary", false);

        // Current location set to null -> full rate.
        SetCurrentLocation(patched, null);
        RunTicks(30);
        Assert.Equal(160, GetInt(idle, "UpdateCalls"));
        SetCurrentLocation(patched, current);
        // Paused (shouldTimePass false): only forceUpdateTimer NPCs run, with the original unscaled time.
        patched.SetStaticField("StardewValley.Game1", "timePasses", false);
        int forceBefore = GetInt(force, "UpdateCalls");
        int idleBefore = GetInt(idle, "UpdateCalls");
        RunTicks(9);
        Assert.Equal(forceBefore + 9, GetInt(force, "UpdateCalls"));
        Assert.Equal(idleBefore, GetInt(idle, "UpdateCalls"));
        Assert.Equal(BaseElapsedTicks, GetLong(force, "LastElapsedTicks"));
        patched.SetStaticField("StardewValley.Game1", "timePasses", true);
    }

    [Fact]
    public void Patched_KillSwitch_AndCustomPeriod_AndTimeReference()
    {
        using var workspace = new TestWorkspace();
        using var env = new EnvScope("STARDEWMAPI_NPC_LOD", "0");
        using var envDiag = new EnvScope("STARDEWMAPI_NPC_LOD_DIAG", null);
        using (PatchedAssembly off = ApplyAndLoad(workspace, workspaceName: "off"))
        {
            off.InvokeStatic("StardewValley.Game1", "Reset");
            object current = off.CreateInstance("StardewValley.GameLocation");
            object other = off.CreateInstance("StardewValley.GameLocation");
            SetCurrentLocation(off, current);
            object idle = AddNpc(off, other, "StardewValley.NPC");
            for (int tick = 1; tick <= 30; tick++)
            {
                off.SetStaticField("StardewValley.Game1", "ticks", tick);
                var time = off.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
                off.Invoke(other, "TickCharacters", time);
                Assert.Same(time, GetField(idle, "LastTime"));
            }

            Assert.Equal(30, GetInt(idle, "UpdateCalls"));
            Assert.Equal(BaseElapsedTicks, GetLong(idle, "LastElapsedTicks"));
        }

        env.Value = "2";
        using (PatchedAssembly period2 = ApplyAndLoad(workspace, workspaceName: "p2"))
        {
            period2.InvokeStatic("StardewValley.Game1", "Reset");
            object current = period2.CreateInstance("StardewValley.GameLocation");
            object other = period2.CreateInstance("StardewValley.GameLocation");
            SetCurrentLocation(period2, current);
            object idle = AddNpc(period2, other, "StardewValley.NPC");
            for (int tick = 1; tick <= 40; tick++)
            {
                period2.SetStaticField("StardewValley.Game1", "ticks", tick);
                var time = period2.CreateInstance("Microsoft.Xna.Framework.GameTime", TimeSpan.FromTicks(BaseElapsedTicks * tick), TimeSpan.FromTicks(BaseElapsedTicks), false);
                period2.Invoke(other, "TickCharacters", time);
            }

            Assert.Equal(20, GetInt(idle, "UpdateCalls"));
            Assert.Equal(2 * BaseElapsedTicks, GetLong(idle, "LastElapsedTicks"));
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
        }
    }

    [Fact]
    public void RealGameDll_WhenPresent_AppliesPassAndFullDefaultSetVerified()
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

    private static int GetInt(object instance, string name) => (int)GetField(instance, name);

    private static long GetLong(object instance, string name) => (long)GetField(instance, name);
}
