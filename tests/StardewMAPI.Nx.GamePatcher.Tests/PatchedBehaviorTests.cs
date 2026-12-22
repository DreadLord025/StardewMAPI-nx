using System.Collections;
using System.Reflection;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class PatchedBehaviorTests
{
    [Fact]
    public void OriginalFixture_MirrorsUnpatchedGameBehaviour()
    {
        using var workspace = new TestWorkspace();
        string original = workspace.CopyFixtureToGameDirectory();
        using PatchedAssembly fixture = PatchedAssembly.Load(original);

        // GameRunner ctor calls LocalMultiplayer.Initialize.
        object runner = fixture.CreateInstance("StardewValley.GameRunner");
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.LocalMultiplayer", "InitializeCalls"));
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.LocalMultiplayer", "GenerateCalls"));
        Assert.True((bool)runner.GetType().GetField("ConstructorRan")!.GetValue(runner)!);

        // SetInstanceDefaults calls Force.DeepCloner.DeepClone<object>, producing a copy.
        fixture.SetStaticField("StardewValley.GameRunner", "instance", runner);
        fixture.SetStaticField("StardewValley.FixtureStatics", "Value", null);
        object instance = fixture.CreateInstance("StardewValley.InstanceGame");
        PatchedAssembly.InvokeMethod(fixture.Type("StardewValley.GameRunner"), "SetInstanceDefaults", isStatic: true, instance: null, args: [instance]);
        Assert.Equal(1, fixture.GetStaticInt("Force.DeepCloner.DeepClonerExtensions", "DeepCloneCalls"));
        object? value = fixture.GetStaticField("StardewValley.FixtureStatics", "Value");
        Assert.NotNull(value);
        Assert.NotSame(fixture.GetStaticField("StardewValley.FixtureStatics", "DefaultObject"), value);
        Assert.Equal("CloneMarker", value.GetType().Name);

        // ExitHandler calls Process.GetCurrentProcess().Kill() (the fixture's safe Process stands in).
        fixture.Invoke(runner, "ExitHandler", null, EventArgs.Empty);
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.ProcessKillProbe", "KillCalls"));
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.ProcessKillProbe", "ExecuteCalls"));

        // KeyboardInput.Initialize runs and marks itself initialized.
        fixture.InvokeStatic("StardewValley.KeyboardInput", "Initialize", fixture.CreateInstance("StardewValley.GameWindow"));
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.KeyboardInput", "InitializeCalls"));
        Assert.True((bool)fixture.GetStaticField("StardewValley.KeyboardInput", "Initialized")!);

        // Program.get_sdk creates SteamHelper.
        object sdk = fixture.InvokeStatic("StardewValley.Program", "get_sdk")!;
        Assert.Equal("StardewValley.SDKs.Steam.SteamHelper", sdk.GetType().FullName);
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.SDKs.Steam.SteamHelper", "CtorCalls"));

        // DesktopClipboard uses SdlClipboard/TextCopy.
        object?[] getArgs = ["before"];
        Assert.True((bool)fixture.InvokeStatic("StardewValley.DesktopClipboard", "GetText", getArgs)!);
        Assert.Equal("sdl-clipboard", getArgs[0]);
        Assert.True((bool)fixture.InvokeStatic("StardewValley.DesktopClipboard", "SetText", "hello")!);
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.NativeClipboard.SdlClipboard", "GetCalls"));
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.NativeClipboard.SdlClipboard", "SetCalls"));

        // Utility.controllerMapSourceRect returns the rectangle unchanged.
        Type rectangleType = fixture.Type("Microsoft.Xna.Framework.Rectangle");
        object unchanged = fixture.InvokeStatic("StardewValley.Utility", "controllerMapSourceRect", CreateRectangle(rectangleType, 10, 20, 32, 48))!;
        Assert.Equal(20, GetRectangleField(rectangleType, unchanged, "Y"));

        // Game1.takeMapScreenshot runs its normal body.
        object game = fixture.CreateInstance("StardewValley.Game1");
        Assert.Equal("shot", fixture.Invoke(game, "takeMapScreenshot", null, "shot", null));
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.Game1", "TakeMapScreenshotCalls"));
        Assert.Equal(1, fixture.GetStaticInt("StardewValley.Game1", "TakeMapScreenshotCoreCalls"));
    }

    [Fact]
    public void Patched_LocalMultiplayerInit_GameRunnerCtorAndAddGameInstance_AreSafe()
    {
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace, "disable-local-multiplayer-init");

        object runner = patched.CreateInstance("StardewValley.GameRunner");
        Assert.Equal(0, patched.GetStaticInt("StardewValley.LocalMultiplayer", "InitializeCalls"));
        Assert.Equal(0, patched.GetStaticInt("StardewValley.LocalMultiplayer", "GenerateCalls"));
        Assert.True((bool)runner.GetType().GetField("ConstructorRan")!.GetValue(runner)!);

        // Calling LocalMultiplayer.Initialize directly is also a no-op.
        patched.InvokeStatic("StardewValley.LocalMultiplayer", "Initialize");
        Assert.Equal(0, patched.GetStaticInt("StardewValley.LocalMultiplayer", "InitializeCalls"));

        // AddGameInstance no longer fails on a null StaticVarHolderType and leaves staticVarHolder null.
        patched.SetStaticField("StardewValley.GameRunner", "instance", runner);
        object playerIndex = Enum.Parse(patched.Type("Microsoft.Xna.Framework.PlayerIndex"), "One");
        patched.Invoke(runner, "AddGameInstance", playerIndex);

        var gameInstances = (ICollection)runner.GetType().GetField("gameInstances")!.GetValue(runner)!;
        Assert.Single(gameInstances.Cast<object>());
        object gamePtr = runner.GetType().GetField("gamePtr")!.GetValue(runner)!;
        Assert.NotNull(gamePtr);
        object? staticVarHolder = gamePtr.GetType()
            .GetField("staticVarHolder", BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy)!
            .GetValue(gamePtr);
        Assert.Null(staticVarHolder);
        Assert.True((bool)gamePtr.GetType().GetProperty("Initialized")!.GetValue(gamePtr)!);
        Assert.Equal(0, patched.GetStaticInt("StardewValley.LocalMultiplayer", "InitializeCalls"));
    }

    [Fact]
    public void Patched_DisableDeepCloner_AssignsDefaultDirectlyWithoutCallingCloner()
    {
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace, "disable-deepcloner");

        object runner = patched.CreateInstance("StardewValley.GameRunner");
        Assert.Equal(1, patched.GetStaticInt("StardewValley.LocalMultiplayer", "InitializeCalls"));
        patched.SetStaticField("StardewValley.GameRunner", "instance", runner);
        patched.SetStaticField("StardewValley.FixtureStatics", "Value", null);
        object instance = patched.CreateInstance("StardewValley.InstanceGame");

        PatchedAssembly.InvokeMethod(patched.Type("StardewValley.GameRunner"), "SetInstanceDefaults", isStatic: true, instance: null, args: [instance]);

        Assert.Equal(0, patched.GetStaticInt("Force.DeepCloner.DeepClonerExtensions", "DeepCloneCalls"));
        object? value = patched.GetStaticField("StardewValley.FixtureStatics", "Value");
        object? defaultObject = patched.GetStaticField("StardewValley.FixtureStatics", "DefaultObject");
        Assert.NotNull(value);
        Assert.Same(defaultObject, value);
    }

    [Fact]
    public void Patched_KeyboardInput_Initialize_IsNoop()
    {
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace, "disable-keyboard-dispatcher");

        object window = patched.CreateInstance("StardewValley.GameWindow");
        patched.InvokeStatic("StardewValley.KeyboardInput", "Initialize", window);
        patched.InvokeStatic("StardewValley.KeyboardInput", "Initialize", window);

        Assert.Equal(0, patched.GetStaticInt("StardewValley.KeyboardInput", "InitializeCalls"));
        Assert.False((bool)patched.GetStaticField("StardewValley.KeyboardInput", "Initialized")!);
    }

    [Fact]
    public void PartialApply_LeavesUnselectedKeyboardInputWorking()
    {
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace, "switch-controller-glyphs");

        object window = patched.CreateInstance("StardewValley.GameWindow");
        patched.InvokeStatic("StardewValley.KeyboardInput", "Initialize", window);

        Assert.Equal(1, patched.GetStaticInt("StardewValley.KeyboardInput", "InitializeCalls"));
        Assert.True((bool)patched.GetStaticField("StardewValley.KeyboardInput", "Initialized")!);
    }

    [Fact]
    public void Patched_ProcessKill_IsRemovedFromGameRunnerExitHandler()
    {
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace, "disable-process-kill");

        object runner = patched.CreateInstance("StardewValley.GameRunner");
        patched.Invoke(runner, "ExitHandler", null, EventArgs.Empty);

        Assert.Equal(0, patched.GetStaticInt("StardewValley.ProcessKillProbe", "KillCalls"));
        Assert.Equal(1, patched.GetStaticInt("StardewValley.ProcessKillProbe", "ExecuteCalls"));
    }

    [Fact]
    public void Patched_StubSdk_ReturnsCachedNullSdkHelper_WithoutTouchingSteamHelper()
    {
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace, "stub-sdk");

        object? first = patched.InvokeStatic("StardewValley.Program", "get_sdk");
        Assert.NotNull(first);
        Assert.Equal("StardewValley.SDKs.NullSDKHelper", first.GetType().FullName);
        Assert.Equal(0, patched.GetStaticInt("StardewValley.SDKs.Steam.SteamHelper", "CtorCalls"));
        Assert.Equal(1, patched.GetStaticInt("StardewValley.SDKs.NullSDKHelper", "CtorCalls"));

        object? second = patched.InvokeStatic("StardewValley.Program", "get_sdk");
        Assert.Same(first, second);
        Assert.Equal(1, patched.GetStaticInt("StardewValley.SDKs.NullSDKHelper", "CtorCalls"));
    }

    [Fact]
    public void Patched_DesktopClipboard_NoopsWithoutCallingNativeBackends()
    {
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace, "disable-clipboard");

        Assert.False((bool)patched.InvokeStatic("StardewValley.DesktopClipboard", "SetText", "hello")!);
        Assert.Equal(0, patched.GetStaticInt("StardewValley.NativeClipboard.SdlClipboard", "SetCalls"));
        Assert.Equal(0, patched.GetStaticInt("TextCopy.ClipboardService", "SetCalls"));

        object?[] getArgs = ["before"];
        Assert.False((bool)patched.InvokeStatic("StardewValley.DesktopClipboard", "GetText", getArgs)!);
        Assert.Null(getArgs[0]);
        Assert.Equal(0, patched.GetStaticInt("StardewValley.NativeClipboard.SdlClipboard", "GetCalls"));
        Assert.Equal(0, patched.GetStaticInt("TextCopy.ClipboardService", "GetCalls"));
    }

    [Fact]
    public void Patched_SwitchControllerGlyphs_ShiftsSourceRectangleYBy576()
    {
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace, "switch-controller-glyphs");
        Type rectangleType = patched.Type("Microsoft.Xna.Framework.Rectangle");

        object shifted = patched.InvokeStatic("StardewValley.Utility", "controllerMapSourceRect", CreateRectangle(rectangleType, 10, 20, 32, 48))!;
        Assert.Equal(10, GetRectangleField(rectangleType, shifted, "X"));
        Assert.Equal(20 + 576, GetRectangleField(rectangleType, shifted, "Y"));
        Assert.Equal(32, GetRectangleField(rectangleType, shifted, "Width"));
        Assert.Equal(48, GetRectangleField(rectangleType, shifted, "Height"));

        object glyph = patched.InvokeStatic("StardewValley.Utility", "controllerMapSourceRect", CreateRectangle(rectangleType, 513, 260, 28, 28))!;
        Assert.Equal(513, GetRectangleField(rectangleType, glyph, "X"));
        Assert.Equal(260 + 576, GetRectangleField(rectangleType, glyph, "Y"));
        Assert.Equal(28, GetRectangleField(rectangleType, glyph, "Width"));
        Assert.Equal(28, GetRectangleField(rectangleType, glyph, "Height"));

        // Logical B cell (band-0 x=569, e.g. LocalCoopJoinMenu cancel prompt) -> Switch band B cell (x=541).
        object cancelCell = patched.InvokeStatic("StardewValley.Utility", "controllerMapSourceRect", CreateRectangle(rectangleType, 569, 260, 28, 28))!;
        Assert.Equal(541, GetRectangleField(rectangleType, cancelCell, "X"));
        Assert.Equal(260 + 576, GetRectangleField(rectangleType, cancelCell, "Y"));

        // Logical A cell (x=541) -> Switch band A cell (x=569).
        object confirmCell = patched.InvokeStatic("StardewValley.Utility", "controllerMapSourceRect", CreateRectangle(rectangleType, 541, 260, 28, 28))!;
        Assert.Equal(569, GetRectangleField(rectangleType, confirmCell, "X"));
        Assert.Equal(260 + 576, GetRectangleField(rectangleType, confirmCell, "Y"));

        // 26 px glyph interiors (x=570 B, x=542 A) swap the same way.
        object cancelInterior = patched.InvokeStatic("StardewValley.Utility", "controllerMapSourceRect", CreateRectangle(rectangleType, 570, 260, 26, 26))!;
        Assert.Equal(542, GetRectangleField(rectangleType, cancelInterior, "X"));
        object confirmInterior = patched.InvokeStatic("StardewValley.Utility", "controllerMapSourceRect", CreateRectangle(rectangleType, 542, 260, 26, 26))!;
        Assert.Equal(570, GetRectangleField(rectangleType, confirmInterior, "X"));

        // Non-glyph rects keep X even when their X happens to equal a glyph coordinate; only Y shifts.
        object panel = patched.InvokeStatic("StardewValley.Utility", "controllerMapSourceRect", CreateRectangle(rectangleType, 542, 0, 160, 96))!;
        Assert.Equal(542, GetRectangleField(rectangleType, panel, "X"));
        Assert.Equal(576, GetRectangleField(rectangleType, panel, "Y"));
        object wideRow = patched.InvokeStatic("StardewValley.Utility", "controllerMapSourceRect", CreateRectangle(rectangleType, 569, 260, 168, 28))!;
        Assert.Equal(569, GetRectangleField(rectangleType, wideRow, "X"));
    }

    [Fact]
    public void Patched_NoopScreenshot_ReturnsNullWithoutCallingCore()
    {
        using var workspace = new TestWorkspace();
        using PatchedAssembly patched = ApplyAndLoad(workspace, "noop-screenshot");
        object game = patched.CreateInstance("StardewValley.Game1");

        Assert.Null(patched.Invoke(game, "takeMapScreenshot", null, "shot", null));
        Assert.Null(patched.Invoke(game, "takeMapScreenshot", null, 1f, "shot", null));
        Assert.Equal(0, patched.GetStaticInt("StardewValley.Game1", "TakeMapScreenshotCalls"));
        Assert.Equal(0, patched.GetStaticInt("StardewValley.Game1", "TakeMapScreenshotCoreCalls"));
    }

    private static PatchedAssembly ApplyAndLoad(TestWorkspace workspace, params string[] passIds)
    {
        string input = workspace.CopyFixtureToGameDirectory();
        GamePatcherApplyOptions? options = passIds.Length == 0 ? null : new GamePatcherApplyOptions { PassIds = passIds };
        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), options);
        Assert.Empty(report.Errors);
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        return PatchedAssembly.Load(report.Output.AssemblyPath);
    }

    private static object CreateRectangle(Type rectangleType, int x, int y, int width, int height) =>
        Activator.CreateInstance(rectangleType, [x, y, width, height])!;

    private static int GetRectangleField(Type rectangleType, object rectangle, string fieldName) =>
        (int)rectangleType.GetField(fieldName)!.GetValue(rectangle)!;
}
