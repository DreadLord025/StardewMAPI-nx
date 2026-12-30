using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>
/// Real-assembly proof for the lazy-tilesheet rewrite of the GamePatcher <c>xtile-draw-cache</c> pass on the
/// desktop xTile.dll shipped with Stardew Valley 1.6.15. The test is a no-op when the desktop game is not
/// installed; set STARDEWMAPI_NX_GAME_DLL (the Stardew Valley.dll path) to point at another install.
/// The game assembly is only ever read from its original location; the patched copy lives in a temp workspace.
/// </summary>
public sealed class XtileLazyRealDllTests
{
    private const string PassId = GamePatchCatalog.XtileDrawCacheId;
    private const string DeviceTypeName = "xTile.Display.XnaDisplayDevice";
    private const string TextureTypeName = "Microsoft.Xna.Framework.Graphics.Texture2D";

    [Fact]
    public void Apply_RealXTile_AppliesLazyTilesheetsAndIsIdempotent()
    {
        string? realXtile = FindRealXtileAssembly();
        if (realXtile is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = workspace.PathOf("game/xTile.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
        File.Copy(realXtile, input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        string outputPath = report.Output.AssemblyPath;

        using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(outputPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
        {
            TypeDefinition device = patched.MainModule.GetType(DeviceTypeName)!;
            Assert.NotNull(device.Fields.SingleOrDefault(field => field.Name == "_lastTileSheet" && field.FieldType.FullName == "xTile.Tiles.TileSheet"));
            Assert.NotNull(device.Fields.SingleOrDefault(field => field.Name == "_lastTexture" && field.FieldType.FullName == TextureTypeName));

            MethodDefinition drawTile = device.Methods.Single(method => method.Name == "DrawTile" && method.Parameters.Count == 3);
            MethodDefinition loadTileSheet = device.Methods.Single(method => method.Name == "LoadTileSheet" && method.Parameters.Count == 1);
            MethodDefinition disposeTileSheet = device.Methods.Single(method => method.Name == "DisposeTileSheet" && method.Parameters.Count == 1);
            MethodDefinition loadTileSheetTexture = device.Methods.Single(method => method.Name == "LoadTileSheetTexture");
            MethodDefinition tryLoadTexture = device.Methods.Single(method => method.Name == "TryLoadTexture");
            MethodDefinition getSeasonalAlternative = device.Methods.Single(method => method.Name == "GetSeasonalAlternative");
            MethodDefinition preloadTileSheets = device.Methods.Single(method => method.Name == "PreloadTileSheets");
            MethodDefinition getLoadedTileSheets = device.Methods.Single(method => method.Name == "GetLoadedTileSheets");

            // LoadTileSheet no longer loads anything: no ContentManager.Load<Texture2D> call, dictionary Remove + cache clear.
            Assert.DoesNotContain(loadTileSheet.Body.Instructions, instruction =>
                instruction.Operand is MethodReference method && method.Name == "Load" && method.DeclaringType.FullName == "Microsoft.Xna.Framework.Content.ContentManager");
            Assert.Contains(loadTileSheet.Body.Instructions, instruction => instruction.Operand is MethodReference method && method.Name == "Remove");
            Assert.Contains(loadTileSheet.Body.Instructions, instruction => instruction.Operand is FieldReference field && field.Name == "_lastTileSheet");
            Assert.True(loadTileSheet.Body.Instructions.Count <= 24, $"LoadTileSheet should be a short lazy invalidation, got {loadTileSheet.Body.Instructions.Count} instructions");

            // DrawTile loads through the private helper on a miss and checks for a null texture before drawing.
            Assert.Contains(drawTile.Body.Instructions, instruction => instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference method && method.Name == "LoadTileSheetTexture");
            Assert.DoesNotContain(drawTile.Body.Instructions, instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt && instruction.Operand is MethodReference method && method.Name == "LoadTileSheet");

            // DisposeTileSheet still removes the binding and now clears the one-entry cache + failed-sheet marker on entry.
            Assert.Contains(disposeTileSheet.Body.Instructions, instruction => instruction.Operand is FieldReference field && field.Name == "_lastTileSheet" && instruction.OpCode.Code == Code.Stfld);
            Assert.Contains(disposeTileSheet.Body.Instructions, instruction => instruction.Operand is FieldReference field && field.Name == "_failedTileSheets");
            Assert.Contains(disposeTileSheet.Body.Instructions, instruction => instruction.Operand is MethodReference method && method.Name == "Remove");

            // TryLoadTexture: one catch-all handler around ContentManager.Load<Texture2D>.
            ExceptionHandler handler = Assert.Single(tryLoadTexture.Body.ExceptionHandlers);
            Assert.Equal(ExceptionHandlerType.Catch, handler.HandlerType);
            Assert.Equal("System.Exception", handler.CatchType.FullName);
            Assert.Contains(tryLoadTexture.Body.Instructions, instruction => instruction.Operand is MethodReference method && method.Name == "Load" && method is GenericInstanceMethod generic && generic.GenericArguments[0].FullName == TextureTypeName);

            // LoadTileSheetTexture: calls TryLoadTexture 5 times (source + 4 seasonal candidates) and sets ImageSource on success.
            Assert.Equal(5, loadTileSheetTexture.Body.Instructions.Count(instruction => instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference method && method.Name == "TryLoadTexture"));
            Assert.Equal(4, loadTileSheetTexture.Body.Instructions.Count(instruction => instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference method && method.Name == "GetSeasonalAlternative"));
            Assert.Contains(loadTileSheetTexture.Body.Instructions, instruction => instruction.Operand is MethodReference method && method.Name == "set_ImageSource");

            // GetSeasonalAlternative: the four severity prefixes are embedded as string literals.
            string[] literals = getSeasonalAlternative.Body.Instructions.Where(instruction => instruction.OpCode.Code == Code.Ldstr).Select(instruction => (string)instruction.Operand!).ToArray();
            Assert.Equal(["spring_", "summer_", "fall_", "winter_"], literals);

            // PreloadTileSheets: loops map.TileSheets via non-generic IList and calls LoadTileSheetTexture.
            Assert.Contains(preloadTileSheets.Body.Instructions, instruction => instruction.Operand is MethodReference method && method.Name == "get_TileSheets");
            Assert.Contains(preloadTileSheets.Body.Instructions, instruction => instruction.OpCode.Code == Code.Castclass && instruction.Operand is TypeReference type && type.FullName == "System.Collections.IList");
            Assert.Contains(preloadTileSheets.Body.Instructions, instruction => instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference method && method.Name == "LoadTileSheetTexture");

            // GetLoadedTileSheets: snapshots the dictionary keys via IDictionary.Keys + ICollection.CopyTo.
            Assert.Contains(getLoadedTileSheets.Body.Instructions, instruction => instruction.Operand is MethodReference method && method.Name == "get_Keys" && method.DeclaringType.FullName == "System.Collections.IDictionary");
            Assert.Contains(getLoadedTileSheets.Body.Instructions, instruction => instruction.Operand is MethodReference method && method.Name == "CopyTo" && method.DeclaringType.FullName == "System.Collections.ICollection");
            Assert.Equal("xTile.Tiles.TileSheet[]", getLoadedTileSheets.ReturnType.FullName);

            // Hotpath part 4: TileSheet bounds table + invalidation in the SheetSize/SheetWidth/SheetHeight setters.
            TypeDefinition tileSheet = patched.MainModule.GetType("xTile.Tiles.TileSheet")!;
            Assert.NotNull(tileSheet.Fields.SingleOrDefault(field => field.Name == "_tileBoundsCache" && field.FieldType.FullName == "xTile.Dimensions.Rectangle[]"));
            MethodDefinition getBounds = tileSheet.Methods.Single(method => method.Name == "GetTileImageBounds" && method.Parameters.Count == 1);
            Assert.Contains(getBounds.Body.Instructions, instruction => instruction.Operand is FieldReference field && field.Name == "_tileBoundsCache");
            Assert.Contains(getBounds.Body.Instructions, instruction => instruction.OpCode.Code == Code.Newarr);
            Assert.Contains(getBounds.Body.Instructions, instruction => instruction.OpCode.Code == Code.Rem);
            Assert.Contains(getBounds.Body.Instructions, instruction => instruction.OpCode.Code == Code.Div);
            foreach (string setterName in new[] { "set_SheetSize", "set_SheetWidth", "set_SheetHeight" })
            {
                MethodDefinition setter = tileSheet.Methods.Single(method => method.Name == setterName);
                Assert.Contains(setter.Body.Instructions, instruction => instruction.Operand is FieldReference field && field.Name == "_tileBoundsCache");
            }

            // Hotpath part 5: Layer.DrawNormal row-depth hoist (extra float local, single /10000f, per-tile block nops).
            TypeDefinition layer = patched.MainModule.GetType("xTile.Layers.Layer")!;
            MethodDefinition drawNormal = layer.Methods.Single(method => method.Name == "DrawNormal");
            Assert.Equal(19, drawNormal.Body.Variables.Count);
            Assert.Equal("System.Single", drawNormal.Body.Variables[18].VariableType.FullName);
            Assert.Equal(1, drawNormal.Body.Instructions.Count(instruction => instruction.OpCode.Code == Code.Ldc_R4 && instruction.Operand is float value && value == 10000f));
            Assert.Contains(drawNormal.Body.Instructions, instruction => instruction.OpCode.Code == Code.Nop);
            Assert.Equal(1, drawNormal.Body.Instructions.Count(instruction => instruction.OpCode.Code == Code.Stloc && ReferenceEquals(instruction.Operand, drawNormal.Body.Variables[17])));
            Assert.Equal(1, drawNormal.Body.Instructions.Count(instruction => instruction.OpCode.Code == Code.Ldloc && ReferenceEquals(instruction.Operand, drawNormal.Body.Variables[18])));
        }

        // Second apply on the already-patched output: pass skipped, output copied bit-identically.
        GamePatchReport second = GamePatcher.Apply(outputPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
    }

    private static string? FindRealXtileAssembly()
    {
        string? overridePath = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_GAME_DLL");
        string? directory = !string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)
            ? Path.GetDirectoryName(overridePath)
            : @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley";
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        string candidate = Path.Combine(directory, "xTile.dll");
        return File.Exists(candidate) ? candidate : null;
    }
}
