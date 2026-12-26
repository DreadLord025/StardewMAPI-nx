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
        Assert.Contains("lazily", definition.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("GetLoadedTileSheets", definition.Description, StringComparison.Ordinal);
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
    public void ApplyAssemblies_PatchesXTileFixture_AndPatchedDrawTileLoadsLazilyAndCachesLookups()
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

            // 0. Lazy LoadTileSheet: the device's LoadTileSheet no longer loads anything and leaves no binding;
            //    Map.LoadTileSheets-style eager loading is therefore free.
            h.LoadSheet(h.SheetA);
            Assert.Equal(0, h.ContentLoadCalls);
            Assert.Empty(h.GetLoadedSheets());

            // 1. First draw of sheet A: dictionary miss -> ContentManager.Load<Texture2D> once (through the new
            //    private TryLoadTexture helper), bounds/position/depth passed through, texture bound.
            h.Draw(h.TileA0, 64, 128, 0.25f);
            Assert.Equal(1, h.ContentLoadCalls);
            Assert.Equal("A", h.LastTextureSource);
            Assert.Equal((0, 0, 16, 16), h.LastSourceRectangle);
            Assert.Equal((64f, 128f), h.LastTilePosition);
            Assert.Equal(0.25f, h.LastLayerDepth);
            Assert.Same(h.TileA0, h.LastTile);
            object texA = h.LastTexture;
            Assert.Equal([h.SheetA], h.GetLoadedSheets());

            // 2. Second tile of the same sheet: one-entry cache hit (no ContentManager.Load), same texture.
            h.Draw(h.TileA1, 70, 140, 0.5f);
            Assert.Equal(1, h.ContentLoadCalls);
            Assert.Same(texA, h.LastTexture);
            Assert.Equal((16, 32, 16, 16), h.LastSourceRectangle); // tileIndex 9 on a 4-wide sheet
            Assert.Equal((70f, 140f), h.LastTilePosition);

            // 3. Tile of another sheet: dictionary miss -> loaded once, then cached in the dictionary.
            h.Draw(h.TileB1, 10, 20, 0.75f);
            Assert.Equal(2, h.ContentLoadCalls);
            Assert.Equal("B", h.LastTextureSource);
            Assert.Equal((16, 0, 16, 16), h.LastSourceRectangle); // tileIndex 1 on a 2-wide sheet
            Assert.Equal(2, h.GetLoadedSheets().Length);

            // 4. Back to sheet A: dictionary hit (not a reload), original texture instance reused.
            h.Draw(h.TileA1, 0, 0, 0f);
            Assert.Equal(2, h.ContentLoadCalls);
            Assert.Same(texA, h.LastTexture);

            // 5. LoadTileSheet is lazy invalidation: it drops the binding and clears the one-entry cache
            //    without loading; the next draw reloads a fresh texture.
            h.LoadSheet(h.SheetA);
            Assert.Equal(2, h.ContentLoadCalls);
            Assert.DoesNotContain(h.SheetA, h.GetLoadedSheets());
            h.Draw(h.TileA0, 0, 0, 0.1f);
            Assert.Equal(3, h.ContentLoadCalls);
            Assert.NotSame(texA, h.LastTexture);
            Assert.Equal("A", h.LastTextureSource);
            object texAReloaded = h.LastTexture;

            // 6. DisposeTileSheet clears the cache and the dictionary: next draw reloads.
            h.DisposeSheet(h.SheetA);
            h.Draw(h.TileA0, 0, 0, 0.1f);
            Assert.Equal(4, h.ContentLoadCalls);
            Assert.NotSame(texAReloaded, h.LastTexture);
            Assert.Equal("A", h.LastTextureSource);

            // 7. Disposed texture: drawing is skipped (virtual DrawImpl not called). Uses its own sheet C so
            //    sheet A stays usable for the remaining steps.
            object sheetC = h.NewSheet("C", 4);
            object tileC0 = h.NewStaticTile(sheetC, 2);
            h.Draw(tileC0, 7, 8, 0.2f);
            Assert.Equal(5, h.ContentLoadCalls);
            Assert.Equal("C", h.LastTextureSource);
            h.SetDisposed(h.LastTexture, true);
            object? beforeTile = h.LastTile;
            h.Draw(tileC0, 5, 6, 0.2f);
            Assert.Same(beforeTile, h.LastTile);
            Assert.Equal(5, h.ContentLoadCalls);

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
    public void Apply_OnXTileFixture_SeasonalFallbackAndMissingSheetSafety()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyXtileFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), outputDir, new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);

        var alc = new AssemblyLoadContext("xtile-springfall-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            Assembly asm = alc.LoadFromAssemblyPath(Path.Combine(outputDir, "xTile.dll"));
            var h = new XtileHarness(asm);
            h.ResetContent(missing: ["winter_town"]);

            // A winter-localized sheet whose winter_ asset is missing falls back through the other season
            // prefixes in order (spring_ -> summer_ -> fall_ -> winter_): spring_town loads first and the
            // sheet's ImageSource is rewritten to the name that actually loaded.
            object map = h.NewMap();
            object sheet = h.NewSheet(map, "winter_town", 4);
            h.MapAddSheet(map, sheet);
            object tile = h.NewStaticTile(sheet, 5);
            h.Draw(tile, 16, 32, 0.5f);
            Assert.Equal("spring_town", h.SheetSource(sheet));
            Assert.Equal("spring_town", h.LastTextureSource);
            Assert.Equal(["winter_town", "spring_town"], h.ContentRequests);

            // If spring_ is missing too, the next candidate that exists wins (summer_town).
            object map2 = h.NewMap();
            object sheet2 = h.NewSheet(map2, "winter_cave", 4);
            h.MapAddSheet(map2, sheet2);
            h.ResetContent(missing: ["winter_cave", "spring_cave"]);
            object tile2 = h.NewStaticTile(sheet2, 1);
            h.Draw(tile2, 0, 0, 0.5f);
            Assert.Equal("summer_cave", h.SheetSource(sheet2));
            Assert.Equal("summer_cave", h.LastTextureSource);
            Assert.Equal(["winter_cave", "spring_cave", "summer_cave"], h.ContentRequests);

            // A sheet that cannot be loaded under any prefix does not throw inside DrawTile: the tile is
            // skipped (like a disposed texture), all four candidates were tried, nothing is bound.
            object map3 = h.NewMap();
            object sheet3 = h.NewSheet(map3, "spring_broken", 4);
            h.MapAddSheet(map3, sheet3);
            h.ResetContent(missing: ["spring_broken", "summer_broken", "fall_broken", "winter_broken"]);
            object tile3 = h.NewStaticTile(sheet3, 0);
            object? beforeTile = h.LastTile;
            h.Draw(tile3, 1, 2, 0.5f);
            Assert.Same(beforeTile, h.LastTile);
            // The 4 candidates are tried in order spring_, summer_, fall_, winter_; the first equals the
            // failed source and is retried once (a failed load is a cheap exception before any texture exists).
            Assert.Equal(["spring_broken", "spring_broken", "summer_broken", "fall_broken", "winter_broken"], h.ContentRequests);
            Assert.DoesNotContain(sheet3, h.GetLoadedSheets());

            // A non-seasonal file name shorter than the prefix is left untouched (no candidate), too.
            object sheetShort = h.NewSheet("x", 4);
            h.ResetContent(missing: ["x"]);
            h.Draw(h.NewStaticTile(sheetShort, 0), 0, 0, 0.5f);
            Assert.Equal(["x"], h.ContentRequests);
            Assert.Equal("x", h.SheetSource(sheetShort));
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void Apply_OnXTileFixture_PreloadAndGetLoadedTileSheetsDriveEviction()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyXtileFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), outputDir, new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);

        var alc = new AssemblyLoadContext("xtile-evict-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            Assembly asm = alc.LoadFromAssemblyPath(Path.Combine(outputDir, "xTile.dll"));
            var h = new XtileHarness(asm);
            h.ResetContent();

            // Two maps: old (2 sheets) and current (2 sheets, one of them shared).
            object oldMap = h.NewMap();
            object oldA = h.NewSheet(oldMap, "Maps/old_a", 4);
            object oldShared = h.NewSheet(oldMap, "Maps/shared", 4);
            h.MapAddSheet(oldMap, oldA);
            h.MapAddSheet(oldMap, oldShared);

            object currentMap = h.NewMap();
            object curShared = h.NewSheet(currentMap, "Maps/shared", 4);
            object curB = h.NewSheet(currentMap, "Maps/cur_b", 4);
            h.MapAddSheet(currentMap, curShared);
            h.MapAddSheet(currentMap, curB);

            // PreloadTileSheets loads every unbound sheet of the map; a null map is a no-op.
            h.PreloadSheets(null);
            Assert.Equal(0, h.ContentLoadCalls);
            h.PreloadSheets(oldMap);
            Assert.Equal(["Maps/old_a", "Maps/shared"], h.ContentRequests);
            Assert.Equal(2, h.GetLoadedSheets().Length);

            // Preloading again rebinds the sheets (the content manager cache returns the same textures): no new bindings.
            h.PreloadSheets(oldMap);
            Assert.Equal(4, h.ContentLoadCalls);
            Assert.Equal(2, h.GetLoadedSheets().Length);

            // GetLoadedTileSheets returns the bound TileSheet instances (same objects as the map's sheets).
            h.PreloadSheets(currentMap);
            Assert.Equal(6, h.ContentLoadCalls);
            Assert.Equal(4, h.GetLoadedSheets().Length);
            Assert.Contains(oldA, h.GetLoadedSheets());
            Assert.Contains(curB, h.GetLoadedSheets());

            // The content-cache helper pattern: dispose every loaded sheet that is not part of the current
            // map; shared/current sheets stay bound.
            var keep = new HashSet<object> { curShared, curB };
            foreach (object sheet in h.GetLoadedSheets())
            {
                if (!keep.Contains(sheet))
                {
                    h.DisposeSheet(sheet);
                }
            }

            Assert.Equal(["Maps/cur_b", "Maps/shared"], h.GetLoadedSheets().Select(h.SheetSource).OrderBy(s => s, StringComparer.Ordinal).ToArray());

            // Drawing a tile of the current map needs no new load (still bound); drawing the evicted old
            // sheet loads it again through the content manager (cache miss path in the real game).
            h.ResetContent();
            object curTile = h.NewStaticTile(curB, 0);
            h.Draw(curTile, 0, 0, 0.5f);
            Assert.Equal(0, h.ContentLoadCalls);
            object oldTile = h.NewStaticTile(oldA, 0);
            h.Draw(oldTile, 0, 0, 0.5f);
            Assert.Equal(1, h.ContentLoadCalls);
            Assert.Equal("Maps/old_a", h.LastTextureSource);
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
        GamePatchResult firstPass = TestAssert.Pass(first.Assemblies.Single(a => a.TargetAssembly == "xTile").Report, PassId);
        Assert.True(firstPass.Status == GamePatchStatus.Applied, firstPass.Reason + " | errors: " + string.Join("; ", first.Errors));

        GamePatchSetReport second = GamePatcher.ApplyAssemblies(firstOutput, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = TestAssert.Pass(second.Assemblies.Single(a => a.TargetAssembly == "xTile").Report, PassId);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("Already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reflection wrapper over the (fixture-built) xTile assembly so the test never binds its types at compile time.</summary>
    private sealed class XtileHarness
    {
        private readonly Assembly _asm;
        private readonly Type _deviceType;
        private readonly Type _tileType;
        private readonly Type _sheetType;
        private readonly Type _mapType;
        private readonly Type _contentManagerType;
        private readonly object _device;
        private readonly MethodInfo _drawTile;
        private readonly MethodInfo _loadTileSheet;
        private readonly MethodInfo _disposeTileSheet;
        private readonly MethodInfo _preloadTileSheets;
        private readonly MethodInfo _getLoadedTileSheets;
        private readonly FieldInfo _lastTile;
        private readonly FieldInfo _lastDepth;
        private readonly FieldInfo _lastTexture;
        private readonly FieldInfo _lastRect;
        private readonly FieldInfo _lastPos;

        public XtileHarness(Assembly asm)
        {
            _asm = asm;
            _deviceType = asm.GetType("xTile.Display.XnaDisplayDevice", throwOnError: true)!;
            _tileType = asm.GetType("xTile.Tiles.Tile", throwOnError: true)!;
            _sheetType = asm.GetType("xTile.Tiles.TileSheet", throwOnError: true)!;
            _mapType = asm.GetType("xTile.Map", throwOnError: true)!;
            _contentManagerType = asm.GetType("Microsoft.Xna.Framework.Content.ContentManager", throwOnError: true)!;
            _device = Activator.CreateInstance(_deviceType)!;
            _drawTile = _deviceType.GetMethod("DrawTile")!;
            _loadTileSheet = _deviceType.GetMethod("LoadTileSheet")!;
            _disposeTileSheet = _deviceType.GetMethod("DisposeTileSheet")!;
            _preloadTileSheets = _deviceType.GetMethod("PreloadTileSheets")!;
            _getLoadedTileSheets = _deviceType.GetMethod("GetLoadedTileSheets")!;
            _lastTile = Static("LastTile");
            _lastDepth = Static("LastLayerDepth");
            _lastTexture = Static("LastTexture");
            _lastRect = Static("LastSourceRectangle");
            _lastPos = Static("LastTilePosition");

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

        public int ContentLoadCalls => (int)_contentManagerType.GetField("LoadCalls", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        public string[] ContentRequests
        {
            get
            {
                var list = (List<string>)_contentManagerType.GetField("Requested", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
                return list.ToArray();
            }
        }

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

        public void ResetContent(string[]? missing = null)
        {
            _contentManagerType.GetMethod("Reset", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
            if (missing is not null)
            {
                var set = (HashSet<string>)_contentManagerType.GetField("Missing", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
                foreach (string name in missing)
                {
                    set.Add(name);
                }
            }
        }

        private FieldInfo Static(string name) => _deviceType.GetField(name, BindingFlags.Public | BindingFlags.Static)!;

        public object NewSheet(string source, int width) => Activator.CreateInstance(_sheetType, source, width)!;

        public object NewSheet(object map, string source, int width) => Activator.CreateInstance(_sheetType, map, source, width)!;

        public object NewMap() => Activator.CreateInstance(_mapType)!;

        public void MapAddSheet(object map, object sheet) => _mapType.GetMethod("AddTileSheet")!.Invoke(map, [sheet]);

        public string SheetSource(object sheet) => (string)_sheetType.GetProperty("ImageSource")!.GetValue(sheet)!;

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

        public void PreloadSheets(object? map) => _preloadTileSheets.Invoke(_device, [map]);

        public object[] GetLoadedSheets() => (object[])_getLoadedTileSheets.Invoke(_device, [])!;
    }
}
