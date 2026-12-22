using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class XtileDrawCachePassTests
{
    private const string PassId = GamePatchCatalog.XtileDrawCacheId;

    private static (int ExitCode, string StdOut, string StdErr) Run(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Definition_IsLowRiskDefaultPass_TargetingXTile()
    {
        GamePatchDefinition definition = GamePatcher.Passes.Single(pass => pass.Id == PassId);
        Assert.Equal(GamePatchRisk.Low, definition.Risk);
        Assert.Equal("xTile", definition.TargetAssembly);
        Assert.Contains("XnaDisplayDevice.DrawTile", definition.Description, StringComparison.Ordinal);
        Assert.Contains(GamePatchCatalog.XtileAssemblyName, definition.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_ListAndHelp_MentionXtileDrawCache()
    {
        (int listExit, string listOut, _) = Run("list");
        Assert.Equal(0, listExit);
        Assert.Contains(PassId, listOut, StringComparison.Ordinal);
        Assert.Contains("Cache xTile per-tile tile-sheet lookup", listOut, StringComparison.Ordinal);
        Assert.Contains("assembly:    xTile", listOut, StringComparison.Ordinal);
    }

    [Fact]
    public void ScanAssemblies_XTileAbsent_IsSkipped_AndPresent_IsAvailable_OnlyForXTileSlot()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");

        GamePatchSetReport absent = GamePatcher.ScanAssemblies(workspace.PathOf("game"));
        Assert.Empty(absent.Errors);
        GameAssemblyPatchReport absentSlot = absent.Assemblies.Single(a => a.TargetAssembly == "xTile");
        Assert.False(absentSlot.Present);
        GamePatchResult skipped = TestAssert.Pass(absentSlot.Report, PassId);
        Assert.Equal(GamePatchStatus.Skipped, skipped.Status);

        workspace.CopyXtileFixtureToGameDirectory();
        GamePatchSetReport present = GamePatcher.ScanAssemblies(workspace.PathOf("game"));
        Assert.Empty(present.Errors);
        GameAssemblyPatchReport xtileSlot = present.Assemblies.Single(a => a.TargetAssembly == "xTile");
        Assert.True(xtileSlot.Present);
        Assert.Equal(GamePatchStatus.Available, TestAssert.Pass(xtileSlot.Report, PassId).Status);

        // The xTile pass belongs only to the xTile slot, never to the main assembly.
        GameAssemblyPatchReport mainSlot = present.Assemblies.Single(a => a.TargetAssembly == "Stardew Valley");
        Assert.DoesNotContain(mainSlot.Report.Passes, pass => pass.Id == PassId);
    }

    [Fact]
    public void ApplyAssemblies_PatchesXTileFixture_AndPatchedDrawTilePreservesDrawingAndCachesLookups()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyXtileFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), outputDir, new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        GameAssemblyPatchReport xtileSlot = report.Assemblies.Single(a => a.TargetAssembly == "xTile");
        GamePatchResult pass = TestAssert.Pass(xtileSlot.Report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Contains(pass.Changes, change => change.Method.EndsWith("::DrawTile(xTile.Tiles.Tile, xTile.Dimensions.Location, System.Single)", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method.EndsWith("::LoadTileSheet(xTile.Tiles.TileSheet)", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method.EndsWith("::DisposeTileSheet(xTile.Tiles.TileSheet)", StringComparison.Ordinal));

        string patchedDll = Path.Combine(outputDir, "xTile.dll");
        Assert.True(File.Exists(patchedDll), "patched xTile.dll was not written");

        var alc = new AssemblyLoadContext("xtile-patched-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            Assembly asm = alc.LoadFromAssemblyPath(patchedDll);
            var h = new XtileHarness(asm);

            // 1. First draw of sheet A: cache miss -> LoadTileSheet once, bounds/position/depth passed through.
            h.Draw(h.TileA0, 64, 128, 0.25f);
            Assert.Equal(1, h.LoadTileSheetCalls);
            Assert.Equal("A", h.LastTextureSource);
            Assert.Equal((0, 0, 16, 16), h.LastSourceRectangle);
            Assert.Equal((64f, 128f), h.LastTilePosition);
            Assert.Equal(0.25f, h.LastLayerDepth);
            Assert.Same(h.TileA0, h.LastTile);
            object texA = h.LastTexture;

            // 2. Second tile of the same sheet: cache hit (no LoadTileSheet, same texture), new tile index bounds.
            h.Draw(h.TileA1, 70, 140, 0.5f);
            Assert.Equal(1, h.LoadTileSheetCalls);
            Assert.Same(texA, h.LastTexture);
            Assert.Equal((16, 32, 16, 16), h.LastSourceRectangle); // tileIndex 9 on a 4-wide sheet
            Assert.Equal((70f, 140f), h.LastTilePosition);

            // 3. Tile of another sheet: dictionary path, LoadTileSheet once more.
            h.Draw(h.TileB1, 10, 20, 0.75f);
            Assert.Equal(2, h.LoadTileSheetCalls);
            Assert.Equal("B", h.LastTextureSource);
            Assert.Equal((16, 0, 16, 16), h.LastSourceRectangle); // tileIndex 1 on a 2-wide sheet

            // 4. Back to sheet A: dictionary hit (not a reload), original texture instance reused.
            h.Draw(h.TileA1, 0, 0, 0f);
            Assert.Equal(2, h.LoadTileSheetCalls);
            Assert.Same(texA, h.LastTexture);

            // 5. LoadTileSheet clears the cache: the reloaded texture is picked up on the next draw.
            h.LoadSheet(h.SheetA);
            Assert.Equal(3, h.LoadTileSheetCalls);
            h.Draw(h.TileA0, 0, 0, 0.1f);
            Assert.NotSame(texA, h.LastTexture);
            Assert.Equal("A", h.LastTextureSource);
            object texAReloaded = h.LastTexture;

            // 6. DisposeTileSheet clears the cache and the dictionary: next draw reloads.
            h.DisposeSheet(h.SheetA);
            h.Draw(h.TileA0, 0, 0, 0.1f);
            Assert.Equal(4, h.LoadTileSheetCalls);
            Assert.NotSame(texAReloaded, h.LastTexture);
            Assert.Equal("A", h.LastTextureSource);

            // 7. Disposed texture: drawing is skipped (virtual DrawImpl not called). Uses its own sheet C so
            //    sheet A stays usable for the remaining steps.
            object sheetC = h.NewSheet("C", 4);
            object tileC0 = h.NewStaticTile(sheetC, 2);
            h.Draw(tileC0, 7, 8, 0.2f);
            Assert.Equal(5, h.LoadTileSheetCalls);
            Assert.Equal("C", h.LastTextureSource);
            h.SetDisposed(h.LastTexture, true);
            object? beforeTile = h.LastTile;
            h.Draw(tileC0, 5, 6, 0.2f);
            Assert.Same(beforeTile, h.LastTile);
            Assert.Equal(5, h.LoadTileSheetCalls);

            // 8. Animated tile: TileSheet/TileIndex getters are read exactly once per DrawTile call.
            object animated = h.NewAnimated(new[] { h.TileA0, h.TileA1 }, 100);
            h.SetElapsedTime(150); // frame 1 -> TileA1 bounds (16, 32)
            h.Draw(animated, 128, 256, 0.3f);
            Assert.Equal(1, h.GetInt(animated, "TileSheetReads"));
            Assert.Equal(1, h.GetInt(animated, "TileIndexReads"));
            Assert.Equal((16, 32, 16, 16), h.LastSourceRectangle);
            Assert.Equal((128f, 256f), h.LastTilePosition);
            h.SetElapsedTime(0); // frame 0 -> TileA0 bounds (0, 0)
            h.Draw(animated, 128, 256, 0.3f);
            Assert.Equal(2, h.GetInt(animated, "TileSheetReads"));
            Assert.Equal(2, h.GetInt(animated, "TileIndexReads"));
            Assert.Equal((0, 0, 16, 16), h.LastSourceRectangle);

            // 9. Null tile is a no-op.
            object? prevTile = h.LastTile;
            h.Draw(null, 1, 2, 0.4f);
            Assert.Same(prevTile, h.LastTile);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void Apply_OnXTileFixture_SecondRunSkipsAsAlreadyPatched()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyXtileFixtureToGameDirectory();
        string firstOutput = workspace.PathOf("out1");

        GamePatchSetReport first = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), firstOutput, new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Equal(GamePatchStatus.Applied, TestAssert.Pass(first.Assemblies.Single(a => a.TargetAssembly == "xTile").Report, PassId).Status);

        GamePatchSetReport second = GamePatcher.ApplyAssemblies(firstOutput, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = TestAssert.Pass(second.Assemblies.Single(a => a.TargetAssembly == "xTile").Report, PassId);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("Already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reflection wrapper over the (fixture-built) xTile assembly so the test never binds its types at compile time.</summary>
    private sealed class XtileHarness
    {
        private readonly Type _deviceType;
        private readonly Type _tileType;
        private readonly Type _sheetType;
        private readonly object _device;
        private readonly MethodInfo _drawTile;
        private readonly MethodInfo _loadTileSheet;
        private readonly MethodInfo _disposeTileSheet;
        private readonly FieldInfo _lastTile;
        private readonly FieldInfo _lastDepth;
        private readonly FieldInfo _lastTexture;
        private readonly FieldInfo _lastRect;
        private readonly FieldInfo _lastPos;
        private readonly FieldInfo _loadCalls;

        public XtileHarness(Assembly asm)
        {
            _deviceType = asm.GetType("xTile.Display.XnaDisplayDevice", throwOnError: true)!;
            _tileType = asm.GetType("xTile.Tiles.Tile", throwOnError: true)!;
            _sheetType = asm.GetType("xTile.Tiles.TileSheet", throwOnError: true)!;
            _device = Activator.CreateInstance(_deviceType)!;
            _drawTile = _deviceType.GetMethod("DrawTile")!;
            _loadTileSheet = _deviceType.GetMethod("LoadTileSheet")!;
            _disposeTileSheet = _deviceType.GetMethod("DisposeTileSheet")!;
            _lastTile = Static("LastTile");
            _lastDepth = Static("LastLayerDepth");
            _lastTexture = Static("LastTexture");
            _lastRect = Static("LastSourceRectangle");
            _lastPos = Static("LastTilePosition");
            _loadCalls = Static("LoadTileSheetCalls");

            SheetA = NewSheet("A", 4);
            SheetB = NewSheet("B", 2);
            TileA0 = NewStaticTile(SheetA, 0);
            TileA1 = NewStaticTile(SheetA, 9);
            TileB1 = NewStaticTile(SheetB, 1);
        }

        public object SheetA { get; }

        public object SheetB { get; }

        public object TileA0 { get; }

        public object TileA1 { get; }

        public object TileB1 { get; }

        public int LoadTileSheetCalls => (int)_loadCalls.GetValue(null)!;

        public object? LastTile => _lastTile.GetValue(null);

        public float LastLayerDepth => (float)_lastDepth.GetValue(null)!;

        public object LastTexture => _lastTexture.GetValue(null)!;

        public string LastTextureSource => (string)LastTexture.GetType().GetProperty("Source")!.GetValue(LastTexture)!;

        public (float X, float Y) LastTilePosition
        {
            get
            {
                object v = _lastPos.GetValue(null)!;
                Type t = v.GetType();
                return ((float)t.GetField("X")!.GetValue(v)!, (float)t.GetField("Y")!.GetValue(v)!);
            }
        }

        public (int X, int Y, int W, int H) LastSourceRectangle
        {
            get
            {
                object r = _lastRect.GetValue(null)!;
                Type t = r.GetType();
                return ((int)t.GetField("X")!.GetValue(r)!, (int)t.GetField("Y")!.GetValue(r)!, (int)t.GetField("Width")!.GetValue(r)!, (int)t.GetField("Height")!.GetValue(r)!);
            }
        }

        private FieldInfo Static(string name) => _deviceType.GetField(name, BindingFlags.Public | BindingFlags.Static)!;

        public object NewSheet(string source, int width) => Activator.CreateInstance(_sheetType, source, width)!;

        public object NewStaticTile(object sheet, int index) => Activator.CreateInstance(_tileType.Assembly.GetType("xTile.Tiles.StaticTile", throwOnError: true)!, sheet, index)!;

        public object NewAnimated(object[] frames, long frameInterval)
        {
            Type staticTileType = _tileType.Assembly.GetType("xTile.Tiles.StaticTile", throwOnError: true)!;
            Array typed = Array.CreateInstance(staticTileType, frames.Length);
            for (int i = 0; i < frames.Length; i++)
            {
                typed.SetValue(frames[i], i);
            }

            return Activator.CreateInstance(_tileType.Assembly.GetType("xTile.Tiles.AnimatedTile", throwOnError: true)!, typed, frameInterval)!;
        }

        public void SetElapsedTime(long elapsed)
        {
            _tileType.Assembly.GetType("xTile.Tiles.AnimatedTile", throwOnError: true)!.GetField("ElapsedTime", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, elapsed);
        }

        public int GetInt(object target, string property) => (int)target.GetType().GetProperty(property)!.GetValue(target)!;

        public void SetDisposed(object texture, bool value) => texture.GetType().GetProperty("IsDisposed")!.SetValue(texture, value);

        public void Draw(object? tile, int x, int y, float depth)
        {
            Type locationType = _tileType.Assembly.GetType("xTile.Dimensions.Location", throwOnError: true)!;
            object location = Activator.CreateInstance(locationType, x, y)!;
            _drawTile.Invoke(_device, [tile, location, depth]);
        }

        public void LoadSheet(object sheet) => _loadTileSheet.Invoke(_device, [sheet]);

        public void DisposeSheet(object sheet) => _disposeTileSheet.Invoke(_device, [sheet]);
    }
}
