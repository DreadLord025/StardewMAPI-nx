using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>
/// Behaviour tests for the hotpath additions of the <c>xtile-draw-cache</c> pass on the synthetic xTile
/// fixture (the fixture mirrors the xTile 1.0.0.0 TileSheet/DrawNormal shape):
/// <list type="bullet">
/// <item><c>TileSheet.GetTileImageBounds(int)</c> bounds-table cache: identical rectangles for in-range and
/// out-of-range indices, cache invalidation through the SheetSize/SheetWidth/SheetHeight setters, arithmetic
/// fallback for oversized sheets;</item>
/// <item><c>Layer.DrawNormal</c> row-depth hoist: the pass adds a float rowDepth local, leaves a single float
/// division in the method and the patched DrawNormal emits exactly the same (tile, x, y, layerDepth) sequence
/// as the original algorithm for static layers, negative/NaN/zero sort offsets, scrolled viewports, sparse
/// rows and non-zero display offsets.</item>
/// </list>
/// </summary>
public sealed class XtileLayerHotpathTests
{
    private const string PassId = GamePatchCatalog.XtileDrawCacheId;

    [Fact]
    public void PatchedFixture_TileSheetBoundsCache_MatchesFormulaAndInvalidates()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyXtileFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), outputDir, new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report.Assemblies.Single(a => a.TargetAssembly == "xTile").Report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Contains(pass.Changes, change => change.Method.EndsWith("::GetTileImageBounds(System.Int32)", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method.EndsWith("::set_SheetSize(xTile.Dimensions.Size)", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method.EndsWith("::set_SheetWidth(System.Int32)", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method.EndsWith("::set_SheetHeight(System.Int32)", StringComparison.Ordinal));

        var alc = new AssemblyLoadContext("xtile-bounds-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            Assembly asm = alc.LoadFromAssemblyPath(Path.Combine(outputDir, "xTile.dll"));
            Type sheetType = asm.GetType("xTile.Tiles.TileSheet", throwOnError: true)!;
            Type sizeType = asm.GetType("xTile.Dimensions.Size", throwOnError: true)!;
            MethodInfo getBounds = sheetType.GetMethod("GetTileImageBounds")!;
            FieldInfo cacheField = sheetType.GetField("_tileBoundsCache", BindingFlags.Instance | BindingFlags.NonPublic)!;

            object sheet = Activator.CreateInstance(sheetType, "sheet", 30)!;
            Assert.Null(cacheField.GetValue(sheet));

            // In-range and out-of-range indices all equal the original formula; the first call builds the table.
            foreach (int index in new[] { -1000, -1, 0, 1, 2, 29, 30, 31, 59, 60, 599, 600, 12345 })
            {
                AssertBounds(sheet, getBounds, index, 30);
            }

            object? cache = cacheField.GetValue(sheet);
            Assert.NotNull(cache);
            Assert.Equal(30 * 1, ((Array)cache!).Length);

            for (int index = 0; index < 30; index++)
            {
                AssertBounds(sheet, getBounds, index, 30);
            }

            // SheetWidth setter clears the cache; the rebuilt table uses the new width (30 -> 10).
            sheetType.GetProperty("SheetWidth")!.SetValue(sheet, 10);
            Assert.Null(cacheField.GetValue(sheet));
            AssertBounds(sheet, getBounds, 35, 10);
            AssertBounds(sheet, getBounds, 599, 10);
            AssertBounds(sheet, getBounds, 0, 10);
            AssertBounds(sheet, getBounds, 10, 10);
            AssertBounds(sheet, getBounds, 600, 10);
            Assert.NotNull(cacheField.GetValue(sheet));

            // SheetHeight setter clears the cache as well; the formula only uses the width.
            sheetType.GetProperty("SheetHeight")!.SetValue(sheet, 7);
            Assert.Null(cacheField.GetValue(sheet));
            AssertBounds(sheet, getBounds, 35, 10);
            Assert.NotNull(cacheField.GetValue(sheet));

            // SheetSize setter clears the cache and the table follows the new size (10x7 -> 20x5).
            object newSize = Activator.CreateInstance(sizeType, 20, 5)!;
            sheetType.GetProperty("SheetSize")!.SetValue(sheet, newSize);
            Assert.Null(cacheField.GetValue(sheet));
            AssertBounds(sheet, getBounds, 35, 20);
            AssertBounds(sheet, getBounds, 99, 20);
            AssertBounds(sheet, getBounds, 100, 20);
            AssertBounds(sheet, getBounds, 500, 20);

            // A sheet over the cache limit (129x129 = 16641 > 16384 entries) keeps the arithmetic fallback.
            object bigSheet = Activator.CreateInstance(sheetType, "big", 4)!;
            sheetType.GetProperty("SheetSize")!.SetValue(bigSheet, Activator.CreateInstance(sizeType, 129, 129)!);
            AssertBounds(bigSheet, getBounds, 0, 129);
            AssertBounds(bigSheet, getBounds, 129 * 128 + 5, 129);
            AssertBounds(bigSheet, getBounds, 16640, 129);
            AssertBounds(bigSheet, getBounds, 20000, 129);
            Assert.Null(cacheField.GetValue(bigSheet));

            // Zero/negative width keeps the original behaviour (division by zero) instead of throwing in the table builder.
            object zeroSheet = Activator.CreateInstance(sheetType, "zero", 0)!;
            TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() => getBounds.Invoke(zeroSheet, [0]));
            Assert.IsType<DivideByZeroException>(ex.InnerException);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void PatchedFixture_LayerDrawNormal_MatchesOriginalAndHoistsRowDepth()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyXtileFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), outputDir, new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report.Assemblies.Single(a => a.TargetAssembly == "xTile").Report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Contains(pass.Changes, change => change.Method.StartsWith("xTile.Layers.Layer::DrawNormal(", StringComparison.Ordinal));

        string patchedDll = Path.Combine(outputDir, "xTile.dll");
        using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(patchedDll, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
        {
            MethodDefinition drawNormal = patched.MainModule.GetType("xTile.Layers.Layer")!.Methods.Single(method => method.Name == "DrawNormal");
            Assert.Equal(19, drawNormal.Body.Variables.Count);
            Assert.Equal("System.Single", drawNormal.Body.Variables[18].VariableType.FullName);
            // Only the hoisted per-row float division (/ 10000f) remains; the per-tile one was replaced by nops.
            Assert.Equal(1, drawNormal.Body.Instructions.Count(instruction => instruction.OpCode.Code == Code.Ldc_R4 && instruction.Operand is float value && value == 10000f));

            // The hoisted depth is copied into the original layerDepth local (V_17) before every DrawTile call.
            var layerDepthLocal = drawNormal.Body.Variables[17];
            Assert.Equal("System.Single", layerDepthLocal.VariableType.FullName);
            int stores = drawNormal.Body.Instructions.Count(instruction => instruction.OpCode.Code == Code.Stloc && ReferenceEquals(instruction.Operand, layerDepthLocal));
            Assert.Equal(1, stores);
            int loads = drawNormal.Body.Instructions.Count(instruction => instruction.OpCode.Code == Code.Ldloc && ReferenceEquals(instruction.Operand, drawNormal.Body.Variables[18]));
            Assert.Equal(1, loads);
        }

        var alc = new AssemblyLoadContext("xtile-layer-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            Assembly asm = alc.LoadFromAssemblyPath(patchedDll);
            Type mapType = asm.GetType("xTile.Map", throwOnError: true)!;
            Type sheetType = asm.GetType("xTile.Tiles.TileSheet", throwOnError: true)!;
            Type tileType = asm.GetType("xTile.Tiles.StaticTile", throwOnError: true)!;
            Type layerType = asm.GetType("xTile.Layers.Layer", throwOnError: true)!;
            Type sizeType = asm.GetType("xTile.Dimensions.Size", throwOnError: true)!;
            Type rectType = asm.GetType("xTile.Dimensions.Rectangle", throwOnError: true)!;
            Type locType = asm.GetType("xTile.Dimensions.Location", throwOnError: true)!;
            Type deviceType = asm.GetType("xTile.Display.RecordingDisplayDevice", throwOnError: true)!;
            Type deviceInterface = asm.GetType("xTile.Display.IDisplayDevice", throwOnError: true)!;
            FieldInfo callsField = deviceType.GetField("Calls", BindingFlags.Public | BindingFlags.Static)!;
            MethodInfo reset = deviceType.GetMethod("Reset", BindingFlags.Public | BindingFlags.Static)!;

            object map = Activator.CreateInstance(mapType)!;
            object sheet = Activator.CreateInstance(sheetType, "sheet", 30)!;
            const int layerWidth = 12;
            const int layerHeight = 9;
            object layer = Activator.CreateInstance(layerType, "Back", map, Activator.CreateInstance(sizeType, layerWidth, layerHeight)!, Activator.CreateInstance(sizeType, 16, 16))!;
            object device = Activator.CreateInstance(deviceType)!;
            PropertyInfo indexer = layerType.GetProperty("Item", [typeof(int), typeof(int)])!;
            MethodInfo draw = layerType.GetMethod("Draw")!;

            var tiles = new int[layerWidth, layerHeight];
            for (int y = 0; y < layerHeight; y++)
            {
                for (int x = 0; x < layerWidth; x++)
                {
                    int pattern = (x * 7 + y * 3) % 4;
                    tiles[x, y] = pattern == 0 ? -1 : pattern + 30 * ((x + y) % 3);
                }
            }

            (int Vx, int Vy, int Vw, int Vh, int Zoom, float SortOffset, int OffX, int OffY)[] cases =
            [
                (0, 0, 1280, 720, 4, -1f, 0, 0),
                (0, 0, 1280, 720, 4, 0f, 0, 0),
                (0, 0, 1280, 720, 4, 0.5f, 0, 0),
                (0, 0, 1280, 720, 4, 64.5f, 0, 0),
                (100, 200, 1280, 720, 4, -1f, 0, 0),
                (100, 200, 1280, 720, 4, 0f, 0, 0),
                (100, 200, 1280, 720, 4, 96f, 3, -7),
                (63, 65, 640, 360, 4, 0f, 0, 0),
                (63, 65, 640, 360, 4, -1f, 11, 13),
                (1, 1, 300, 200, 4, 0f, 0, 0),
                (64, 64, 64, 64, 4, 0f, 0, 0),
                (0, 0, 1280, 720, 4, float.NaN, 0, 0),
                (-50, -30, 1280, 720, 4, 0f, 0, 0),
                (0, 0, 1280, 720, 4, 1e-6f, 0, 0),
                (0, 0, 1280, 720, 4, -0f, 0, 0),
            ];

            foreach (var c in cases)
            {
                for (int y = 0; y < layerHeight; y++)
                {
                    for (int x = 0; x < layerWidth; x++)
                    {
                        if (tiles[x, y] >= 0)
                        {
                            indexer.SetValue(layer, Activator.CreateInstance(tileType, sheet, tiles[x, y])!, [x, y]);
                        }
                    }
                }

                reset.Invoke(null, null);
                object viewport = Activator.CreateInstance(rectType, c.Vx, c.Vy, c.Vw, c.Vh)!;
                object offset = Activator.CreateInstance(locType, c.OffX, c.OffY)!;
                draw.Invoke(layer, [device, viewport, offset, false, c.Zoom, c.SortOffset]);
                var actual = ReadCalls(callsField);
                var expected = ExpectedDrawNormal(tiles, layerWidth, layerHeight, c.Vx, c.Vy, c.Vw, c.Vh, c.Zoom, c.SortOffset, c.OffX, c.OffY);
                Assert.Equal(expected.Count, actual.Count);
                Assert.True(expected.Count > 0);
                for (int i = 0; i < expected.Count; i++)
                {
                    Assert.Equal(expected[i], actual[i]);
                }
            }
        }
        finally
        {
            alc.Unload();
        }
    }

    private static void AssertBounds(object sheet, MethodInfo getBounds, int index, int sheetWidth)
    {
        object bounds = getBounds.Invoke(sheet, [index])!;
        Type rectType = bounds.GetType();
        int x = (int)rectType.GetProperty("X")!.GetValue(bounds)!;
        int y = (int)rectType.GetProperty("Y")!.GetValue(bounds)!;
        int w = (int)rectType.GetProperty("Width")!.GetValue(bounds)!;
        int h = (int)rectType.GetProperty("Height")!.GetValue(bounds)!;
        Assert.Equal(16 * (index % sheetWidth), x);
        Assert.Equal(16 * (index / sheetWidth), y);
        Assert.Equal(16, w);
        Assert.Equal(16, h);
    }

    private static List<(int Index, int X, int Y, float Depth)> ReadCalls(FieldInfo callsField)
    {
        var calls = new List<(int, int, int, float)>();
        foreach (object? item in (System.Collections.IEnumerable)callsField.GetValue(null)!)
        {
            var tuple = (ITuple)item!;
            calls.Add(((int)tuple[0]!, (int)tuple[1]!, (int)tuple[2]!, (float)tuple[3]!));
        }
        return calls;
    }

    private static List<(int Index, int X, int Y, float Depth)> ExpectedDrawNormal(
        int[,] tiles, int layerWidth, int layerHeight, int vx, int vy, int vw, int vh, int pixelZoom, float sortOffset, int offsetX, int offsetY)
    {
        var result = new List<(int, int, int, float)>();
        int tilePx = pixelZoom * 16;
        int tilePy = pixelZoom * 16;
        static int Wrap(int value, int span)
        {
            value %= span;
            if (value < 0)
            {
                value += span;
            }
            return value;
        }

        int originX = Wrap(vx, tilePx);
        int originY = Wrap(vy, tilePy);
        int left = vx >= 0 ? vx / tilePx : (vx - tilePx + 1) / tilePx;
        int top = vy >= 0 ? vy / tilePy : (vy - tilePy + 1) / tilePy;
        int offX = offsetX;
        int offY = offsetY;
        if (left < 0)
        {
            offX -= left * tilePx;
            left = 0;
        }
        if (top < 0)
        {
            offY -= top * tilePy;
            top = 0;
        }
        int cols = 1 + (vw - 1) / tilePx;
        int rows = 1 + (vh - 1) / tilePy;
        if (originX != 0)
        {
            cols++;
        }
        if (originY != 0)
        {
            rows++;
        }
        int right = Math.Min(left + cols, layerWidth);
        int bottom = Math.Min(top + rows, layerHeight);
        int locX0 = offX - originX;
        int locY = offY - originY;
        for (int j = top; j < bottom; j++)
        {
            int locX = locX0;
            for (int k = left; k < right; k++)
            {
                int tileIndex = tiles[k, j];
                if (tileIndex >= 0)
                {
                    float layerDepth = 0f;
                    if (sortOffset >= 0f)
                    {
                        layerDepth = ((float)(j * (16 * pixelZoom) + 16 * pixelZoom) + sortOffset) / 10000f;
                    }
                    result.Add((tileIndex, locX, locY, layerDepth));
                }
                locX += tilePx;
            }
            locY += tilePy;
        }
        return result;
    }
}
