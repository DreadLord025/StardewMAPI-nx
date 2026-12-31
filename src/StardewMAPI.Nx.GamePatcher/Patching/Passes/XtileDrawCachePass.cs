using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass (target assembly <c>xTile</c>): lazy tilesheet textures + last-lookup draw cache in
/// <c>xTile.Display.XnaDisplayDevice</c>.
/// <para>
/// Part 1 - draw cache (unchanged from the original pass): <c>DrawTile</c> reads
/// <c>Tile.TileSheet</c>/<c>Tile.TileIndex</c> once per tile and caches the last
/// <c>TileSheet -&gt; Texture2D</c> lookup in two private fields (<c>_lastTileSheet</c>/<c>_lastTexture</c>)
/// so repeated tiles of the same sheet skip the dictionary hash/Equals; <c>LoadTileSheet</c> and
/// <c>DisposeTileSheet</c> clear that cache.
/// </para>
/// <para>
/// Part 2 - lazy tilesheet loading: the original <c>LoadTileSheet(TileSheet)</c> eagerly called
/// <c>m_contentManager.Load&lt;Texture2D&gt;(tileSheet.ImageSource)</c>, so <c>GameLocation.loadMap</c> /
/// <c>updateSeasonalTileSheets</c> / <c>Map.LoadTileSheets</c> uploaded the tilesheet textures of every
/// location in the world during new-game creation. The rewritten <c>LoadTileSheet</c> only drops any
/// existing binding for the sheet (<c>m_tileSheetTextures.Remove(sheet)</c> + cache clear); the texture is
/// loaded on demand by <c>DrawTile</c> through the new private helper <c>LoadTileSheetTexture(sheet)</c>,
/// which calls <c>m_contentManager.Load&lt;Texture2D&gt;</c> through <c>TryLoadTexture(string)</c> (swallows
/// load failures) and, when the sheet's <c>ImageSource</c> fails, retries the same file name with the other
/// seasonal prefixes (<c>spring_</c>/<c>summer_</c>/<c>fall_</c>/<c>winter_</c>) - the deferred equivalent of
/// the <c>updateSeasonalTileSheets</c> try/catch fallback - keeping the prefix that loaded and rewriting
/// <c>sheet.ImageSource</c>. When no candidate loads, the tile is skipped (drawn like a disposed texture)
/// instead of throwing inside the render loop.
/// </para>
/// <para>
/// Part 3 - eviction helpers for the generic content cache tuning: <c>PreloadTileSheets(Map)</c> loads all
/// tilesheets of a map that are not bound yet (called for the current location's map when it changes, so
/// the current location's sheets are ready before the first draw), <c>GetLoadedTileSheets()</c> returns the
/// sheets currently bound by this device and <c>DisposeTileSheet</c> drops them. The content-cache helper
/// (<c>StardewMAPI.Nx.ModContent.ContentCacheTuning</c>) uses those to release non-current locations.
/// </para>
/// <para>
/// The public/virtual surface of <c>DrawTile</c> (same signature, same arguments/order of
/// <c>DrawImpl</c>, same bounds/position stores), the <c>IsDisposed</c> skip and the exception behavior of
/// <c>LoadTileSheet</c> (now never loads, so never throws) are preserved; <c>GetSeasonalTilesheetName</c>
/// is unaffected.
/// </para>
/// </summary>
internal sealed class XtileDrawCachePass : IGamePatchPass
{
    internal const string DeviceTypeName = "xTile.Display.XnaDisplayDevice";
    internal const string LastTileSheetFieldName = "_lastTileSheet";
    internal const string LastTextureFieldName = "_lastTexture";
    internal const string FailedTileSheetsFieldName = "_failedTileSheets";
    internal const string LoadTileSheetTextureMethodName = "LoadTileSheetTexture";
    internal const string TryLoadTextureMethodName = "TryLoadTexture";
    internal const string GetSeasonalAlternativeMethodName = "GetSeasonalAlternative";
    internal const string PreloadTileSheetsMethodName = "PreloadTileSheets";
    internal const string GetLoadedTileSheetsMethodName = "GetLoadedTileSheets";
    internal const string TileBoundsCacheFieldName = "_tileBoundsCache";
    internal const string RowDepthLocalName = "rowDepth";
    internal const int TileBoundsCacheMaxEntries = 16384;

    /// <summary>Seasonal file-name prefixes tried, in order, when a tilesheet's own ImageSource fails to load.</summary>
    internal static readonly string[] SeasonPrefixes = ["spring_", "summer_", "fall_", "winter_"];

    private const string TileSheetParameterType = "xTile.Tiles.TileSheet";
    private const string TileSheetTypeName = "xTile.Tiles.TileSheet";
    private const string LayerTypeName = "xTile.Layers.Layer";
    private const string XTileRectangleTypeName = "xTile.Dimensions.Rectangle";
    private const string TextureTypeName = "Microsoft.Xna.Framework.Graphics.Texture2D";
    private const string ContentManagerTypeName = "Microsoft.Xna.Framework.Content.ContentManager";
    private const string MapTypeName = "xTile.Map";
    private const string ContentManagerFieldName = "m_contentManager";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.XtileDrawCacheId,
        "Cache xTile per-tile tile-sheet lookup + lazy tilesheet loading",
        "Rewrites xTile.Display.XnaDisplayDevice.DrawTile to cache the last TileSheet->Texture2D lookup (reads Tile.TileSheet and Tile.TileIndex once per tile instead of 3-5 getter calls, compares the sheet by reference against _lastTileSheet and reuses _lastTexture, cleared by LoadTileSheet/DisposeTileSheet), caches TileSheet.GetTileImageBounds(int) in a lazily built Rectangle[] bounds table (cleared by the SheetSize/SheetWidth/SheetHeight setters; out-of-range indices and oversized/empty sheets keep the original modulo/division arithmetic) and hoists the Layer.DrawNormal per-tile layerDepth computation (row index, pixelZoom and sort_offset) into a per-row local, and to load tilesheet textures lazily: LoadTileSheet(TileSheet) no longer calls ContentManager.Load<Texture2D> (it only drops an existing binding for the sheet), so GameLocation.loadMap/updateSeasonalTileSheets/Map.LoadTileSheets stop uploading the tilesheets of every location in the world during new-game creation; DrawTile loads the texture on first use through the new private LoadTileSheetTexture(TileSheet) helper (ContentManager.Load<Texture2D> via TryLoadTexture(string), which swallows failures, then retries the other seasonal prefixes spring_/summer_/fall_/winter_ and keeps the ImageSource that loaded, the deferred equivalent of the updateSeasonalTileSheets catch/revert; a sheet whose every candidate fails is skipped like a disposed texture instead of throwing in the render loop). Adds public helpers PreloadTileSheets(Map) (load the current map's unbound sheets) and GetLoadedTileSheets() (snapshot of bound sheets) used by the generic content-cache tuning helper to release tilesheets of non-current locations and evict idle unreferenced textures from the content cache.",
        "xTile.dll: xTile.Display.XnaDisplayDevice.DrawTile(Tile, Location, Single); LoadTileSheet(TileSheet); DisposeTileSheet(TileSheet); xTile.Tiles.TileSheet.GetTileImageBounds(Int32) + SheetSize/SheetWidth/SheetHeight setters; xTile.Layers.Layer.DrawNormal(...). Adds LoadTileSheetTexture(TileSheet), TryLoadTexture(string), GetSeasonalAlternative(string, int), PreloadTileSheets(Map), GetLoadedTileSheets() and TileSheet._tileBoundsCache; hoists the Layer.DrawNormal row depth into a new rowDepth local.",
        GamePatchRisk.Low,
        "DrawTile keeps its signature, bounds/position stores, IsDisposed skip, virtual DrawImpl call and source rectangle; it only reads TileSheet/TileIndex once and loads a sheet's texture on a dictionary miss. LoadTileSheet(TileSheet) becomes a lazy invalidation (drops the sheet's binding and clears the one-entry cache) instead of an eager ContentManager.Load<Texture2D>; LoadTileSheets(Map) stays a loop of LoadTileSheet calls and is therefore cheap, and the first DrawTile of a sheet performs the load. Seasonal fallback: when a tilesheet's ImageSource fails to load, the other season prefixes of the same file name are tried (the authored spring_/summer_/fall_/winter_ name keeps working when a seasonal variant is missing, matching the original updateSeasonalTileSheets catch/revert); a sheet that cannot be loaded at all is skipped tile-by-tile (drawn like a disposed texture, no exception inside DrawWorld). Current-location textures are kept; non-current sheets are released by StardewMAPI.Nx.ModContent.ContentCacheTuning and reloaded from the content cache (or repacked from disk on a cache miss) on the next visit. Requires the xTile 1.0.0.0 shape shipped with Stardew Valley 1.6.15 (Texture2D/ContentManager field m_contentManager, TileSheet.ImageSource, Generic Dictionary<TileSheet,Texture2D> m_tileSheetTextures); other shapes are reported Unsupported. The xTile pass lives in the xTile target slot (--pass xtile-draw-cache can also patch a single xTile.dll).",
        GamePatchCatalog.XtileAssemblyName);

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? device = module.GetType(DeviceTypeName);
        if (device is null)
        {
            return execution.Skipped($"Target type '{DeviceTypeName}' was not found in this assembly.");
        }

        bool completeExisting = HasCompletePatchShape(device);
        if (completeExisting)
        {
            return execution.Skipped($"Already patched: '{DeviceTypeName}' already has the '{LastTileSheetFieldName}' cache field and all lazy-load/content-cache helper methods.");
        }

        if (HasAnyPatchMarker(device))
        {
            return execution.Unsupported(
                $"Partially patched/legacy input: '{DeviceTypeName}' carries some xtile-draw-cache markers (cache fields/helper methods) but not the complete expected shape (fields {LastTileSheetFieldName}/{LastTextureFieldName}/{FailedTileSheetsFieldName}, helpers {LoadTileSheetTextureMethodName}/{TryLoadTextureMethodName}/{GetSeasonalAlternativeMethodName}/{PreloadTileSheetsMethodName}/{GetLoadedTileSheetsMethodName}); repair the input xTile.dll first.");
        }

        MethodDefinition? drawTile = FindSingleMethod(device, "DrawTile", static parameters => parameters.Count == 3);
        MethodDefinition? loadTileSheet = FindSingleMethod(device, "LoadTileSheet", static parameters => parameters.Count == 1 && parameters[0].ParameterType.FullName == TileSheetParameterType);
        MethodDefinition? disposeTileSheet = FindSingleMethod(device, "DisposeTileSheet", static parameters => parameters.Count == 1 && parameters[0].ParameterType.FullName == TileSheetParameterType);
        if (drawTile is null || loadTileSheet is null || disposeTileSheet is null)
        {
            return execution.Unsupported(
                $"Expected '{DeviceTypeName}.DrawTile(Tile,Location,Single)', 'LoadTileSheet(TileSheet)' and 'DisposeTileSheet(TileSheet)' with IL bodies; refusing to patch.");
        }

        if (drawTile.Body.ExceptionHandlers.Count > 0 || loadTileSheet.Body.ExceptionHandlers.Count > 0 || disposeTileSheet.Body.ExceptionHandlers.Count > 0)
        {
            return execution.Unsupported("XnaDisplayDevice methods contain exception handlers; refusing to rewrite DrawTile.");
        }

        List<Instruction> original = drawTile.Body.Instructions.ToList();
        List<Instruction> originalLoad = loadTileSheet.Body.Instructions.ToList();
        List<Instruction> originalDispose = disposeTileSheet.Body.Instructions.ToList();
        MethodReference? getTileSheet = FindCall(original, "get_TileSheet");
        MethodReference? getTileIndex = FindCall(original, "get_TileIndex");
        MethodReference? getTileImageBounds = FindCall(original, "GetTileImageBounds");
        MethodReference? tryGetValue = FindCall(original, "TryGetValue");
        MethodReference? getIsDisposed = FindCall(original, "get_IsDisposed");
        FieldReference? dictionary = original
            .Select(static instruction => instruction.Operand)
            .OfType<FieldReference>()
            .FirstOrDefault(static field => field.Name == "m_tileSheetTextures" && field.FieldType.IsGenericInstance);

        if (getTileSheet is null || getTileIndex is null || getTileImageBounds is null || tryGetValue is null || getIsDisposed is null || dictionary is null)
        {
            return execution.Unsupported("XnaDisplayDevice.DrawTile does not have the expected xTile 1.0.0.0 shape (tile getters, GetTileImageBounds, m_tileSheetTextures.TryGetValue, GraphicsResource.IsDisposed); refusing to patch.");
        }

        int isDisposedIndex = original.FindIndex(instruction => ReferenceEquals(instruction.Operand, getIsDisposed));
        if (isDisposedIndex < 0 || isDisposedIndex + 2 >= original.Count)
        {
            return execution.Unsupported("XnaDisplayDevice.DrawTile: IsDisposed check not found where expected; refusing to patch.");
        }

        Instruction isDisposedBranch = original[isDisposedIndex + 1];
        Instruction lastReturn = original[^1];
        if (isDisposedBranch.OpCode.Code is not (Code.Brtrue or Code.Brtrue_S)
            || isDisposedBranch.Operand is not Instruction target
            || !ReferenceEquals(target, lastReturn)
            || lastReturn.OpCode.Code != Code.Ret)
        {
            return execution.Unsupported("XnaDisplayDevice.DrawTile: unexpected IsDisposed branch shape; refusing to patch.");
        }

        // The block after "if (!tex.IsDisposed)" up to (not including) the final ret is reused verbatim
        // (m_tilePosition.X/Y = location.X/Y; m_sourceRectangle.* ; DrawImpl(tile, location, layerDepth, tex)).
        int tailStart = isDisposedIndex + 2;
        int tailEndExclusive = original.Count - 1;
        var tail = new List<Instruction>();
        for (int i = tailStart; i < tailEndExclusive; i++)
        {
            Instruction source = original[i];
            Instruction clone = source.Operand switch
            {
                null => Instruction.Create(source.OpCode),
                MethodReference method => Instruction.Create(source.OpCode, method),
                FieldReference field => Instruction.Create(source.OpCode, field),
                VariableDefinition variable => Instruction.Create(source.OpCode, variable),
                TypeReference type => Instruction.Create(source.OpCode, type),
                _ => throw new NotSupportedException("Unexpected operand in the DrawTile drawing block."),
            };
            tail.Add(clone);
        }

        if (tail.Count == 0)
        {
            return execution.Unsupported("XnaDisplayDevice.DrawTile: drawing block is empty; refusing to patch.");
        }

        VariableDefinition? boundsVariable = drawTile.Body.Variables.FirstOrDefault(variable => variable.VariableType.FullName == "xTile.Dimensions.Rectangle");
        VariableDefinition? textureVariable = drawTile.Body.Variables.FirstOrDefault(variable => variable.VariableType.FullName == TextureTypeName);
        if (boundsVariable is null || textureVariable is null)
        {
            return execution.Unsupported("XnaDisplayDevice.DrawTile: expected Rectangle and Texture2D locals were not found; refusing to patch.");
        }

        foreach (Instruction instruction in tail)
        {
            if (instruction.Operand is VariableDefinition used && !ReferenceEquals(used, boundsVariable) && !ReferenceEquals(used, textureVariable))
            {
                return execution.Unsupported("XnaDisplayDevice.DrawTile: drawing block uses an unexpected local; refusing to patch.");
            }
        }

        // Refs the lazy loader needs from the original code.
        FieldDefinition? contentManagerField = device.Fields.FirstOrDefault(field => field.Name == ContentManagerFieldName && field.FieldType.FullName == ContentManagerTypeName);
        MethodReference? loadTexture = originalLoad
            .Select(static instruction => instruction.Operand)
            .OfType<MethodReference>()
            .FirstOrDefault(static method => method.Name == "Load" && method is GenericInstanceMethod generic && generic.GenericArguments.Count == 1 && generic.GenericArguments[0].FullName == TextureTypeName);
        MethodReference? removeFromDictionary = originalLoad.Select(static instruction => instruction.Operand).OfType<MethodReference>().FirstOrDefault(static method => method.Name == "Remove")
            ?? originalDispose.Select(static instruction => instruction.Operand).OfType<MethodReference>().FirstOrDefault(static method => method.Name == "Remove");
        MethodReference? setDictionaryItem = originalLoad.Select(static instruction => instruction.Operand).OfType<MethodReference>().FirstOrDefault(static method => method.Name == "set_Item");
        TypeReference tileSheetType = getTileSheet.ReturnType;
        TypeDefinition? tileSheetDefinition = tileSheetType.Resolve();
        MethodReference? getImageSource = tileSheetDefinition?.Methods.FirstOrDefault(static method => method.Name == "get_ImageSource" && method.Parameters.Count == 0);
        MethodReference? setImageSource = tileSheetDefinition?.Methods.FirstOrDefault(static method => method.Name == "set_ImageSource" && method.Parameters.Count == 1);
        TypeDefinition? mapType = module.GetType(MapTypeName);
        MethodReference? getTileSheets = mapType?.Methods.FirstOrDefault(static method => method.Name == "get_TileSheets" && method.Parameters.Count == 0 && method.HasBody);
        TypeReference textureType = textureVariable.VariableType;

        if (contentManagerField is null || loadTexture is null || removeFromDictionary is null || setDictionaryItem is null
            || getImageSource is null || setImageSource is null || getTileSheets is null || getTileSheets.ReturnType is not GenericInstanceType)
        {
            return execution.Unsupported(
                "XnaDisplayDevice does not have the expected lazy-loading shape (m_contentManager ContentManager field, LoadTileSheet calling ContentManager.Load<Texture2D>/Dictionary set_Item/Remove, TileSheet.ImageSource, Map.TileSheets); refusing to patch.");
        }

        TypeReference exceptionType = FindOrAddType(module, "System", "Exception");

        // New private fields must be attached to the type before the emitted IL is formatted/verified
        // (IlFormatting resolves FieldDefinition.DeclaringType).
        var lastTileSheetField = new FieldDefinition(LastTileSheetFieldName, FieldAttributes.Private, tileSheetType);
        var lastTextureField = new FieldDefinition(LastTextureFieldName, FieldAttributes.Private, textureType);
        var failedTileSheetsField = new FieldDefinition(FailedTileSheetsFieldName, FieldAttributes.Private, new TypeReference("System.Collections", "Hashtable", module, module.TypeSystem.CoreLibrary));
        device.Fields.Add(lastTileSheetField);
        device.Fields.Add(lastTextureField);
        device.Fields.Add(failedTileSheetsField);

        var tileSheetVariable = new VariableDefinition(tileSheetType);
        var tileIndexVariable = new VariableDefinition(module.TypeSystem.Int32);
        drawTile.Body.Variables.Add(tileSheetVariable);
        drawTile.Body.Variables.Add(tileIndexVariable);

        // New helper methods (attached to the device type before the rewritten DrawTile references them).
        var refs = new LoaderReferences(module, dictionary, contentManagerField, loadTexture, removeFromDictionary, setDictionaryItem, (GenericInstanceMethod)loadTexture, textureType, tileSheetType, getImageSource, setImageSource, getTileSheets, (GenericInstanceType)getTileSheets.ReturnType, exceptionType)
        {
            FailedTileSheetsField = failedTileSheetsField,
        };
        MethodDefinition tryLoadTexture = AddTryLoadTexture(module, device, refs);
        MethodDefinition getSeasonalAlternative = AddGetSeasonalAlternative(module, device);
        MethodDefinition loadTileSheetTexture = AddLoadTileSheetTexture(module, device, refs, tryLoadTexture, getSeasonalAlternative);
        MethodDefinition preloadTileSheets = AddPreloadTileSheets(module, device, refs, loadTileSheetTexture);
        MethodDefinition getLoadedTileSheets = AddGetLoadedTileSheets(module, device, refs);

        execution.CommitEdit(drawTile, "read TileSheet/TileIndex once and cache the last TileSheet->Texture2D lookup; on a dictionary miss load the texture lazily via LoadTileSheetTexture(sheet) (cleared by LoadTileSheet/DisposeTileSheet)", editor =>
        {
            IList<Instruction> live = editor.Instructions;
            live.Clear();

            void Emit(OpCode opCode, object? operand = null)
            {
                Instruction created = operand switch
                {
                    null => Instruction.Create(opCode),
                    Instruction instruction => Instruction.Create(opCode, instruction),
                    MethodReference method => Instruction.Create(opCode, method),
                    FieldReference field => Instruction.Create(opCode, field),
                    VariableDefinition variable => Instruction.Create(opCode, variable),
                    TypeReference type => Instruction.Create(opCode, type),
                    _ => throw new InvalidOperationException($"Unsupported operand '{operand}' for {opCode}."),
                };
                live.Add(created);
            }

            Instruction lookup = Instruction.Create(OpCodes.Ldarg_0);
            Instruction cacheStore = Instruction.Create(OpCodes.Ldarg_0);
            Instruction afterLookup = Instruction.Create(OpCodes.Ldloc, textureVariable);
            Instruction exit = Instruction.Create(OpCodes.Ret);

            // if (tile != null) {
            Emit(OpCodes.Ldarg_1);
            Emit(OpCodes.Brfalse, exit);

            //     TileSheet sheet = tile.TileSheet;
            Emit(OpCodes.Ldarg_1);
            Emit(OpCodes.Callvirt, getTileSheet);
            Emit(OpCodes.Stloc, tileSheetVariable);

            //     int tileIndex = tile.TileIndex;
            Emit(OpCodes.Ldarg_1);
            Emit(OpCodes.Callvirt, getTileIndex);
            Emit(OpCodes.Stloc, tileIndexVariable);

            //     Texture2D tex;
            //     if (sheet == _lastTileSheet) { tex = _lastTexture; } else { ...lookup...; _lastTileSheet = sheet; _lastTexture = tex; }
            Emit(OpCodes.Ldloc, tileSheetVariable);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldfld, lastTileSheetField);
            Emit(OpCodes.Bne_Un, lookup);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldfld, lastTextureField);
            Emit(OpCodes.Stloc, textureVariable);
            Emit(OpCodes.Br, afterLookup);

            // lookup: if (!m_tileSheetTextures.TryGetValue(sheet, out tex)) { tex = LoadTileSheetTexture(sheet); }
            live.Add(lookup);
            Emit(OpCodes.Ldfld, dictionary);
            Emit(OpCodes.Ldloc, tileSheetVariable);
            Emit(OpCodes.Ldloca, textureVariable);
            Emit(OpCodes.Callvirt, tryGetValue);
            Emit(OpCodes.Brtrue, cacheStore);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldloc, tileSheetVariable);
            Emit(OpCodes.Call, loadTileSheetTexture);
            Emit(OpCodes.Stloc, textureVariable);

            // cacheStore: _lastTileSheet = sheet; _lastTexture = tex;
            live.Add(cacheStore);
            Emit(OpCodes.Ldloc, tileSheetVariable);
            Emit(OpCodes.Stfld, lastTileSheetField);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldloc, textureVariable);
            Emit(OpCodes.Stfld, lastTextureField);

            // afterLookup: if (tex != null && !tex.IsDisposed) { bounds = sheet.GetTileImageBounds(tileIndex); ...original stores + DrawImpl... }
            live.Add(afterLookup);
            Instruction boundsStart = Instruction.Create(OpCodes.Ldloc, tileSheetVariable);
            Emit(OpCodes.Brfalse, exit);
            Emit(OpCodes.Ldloc, textureVariable);
            Emit(OpCodes.Callvirt, getIsDisposed);
            Emit(OpCodes.Brtrue, exit);
            live.Add(boundsStart);
            Emit(OpCodes.Ldloc, tileIndexVariable);
            Emit(OpCodes.Callvirt, getTileImageBounds);
            Emit(OpCodes.Stloc, boundsVariable);
            foreach (Instruction instruction in tail)
            {
                live.Add(instruction);
            }

            live.Add(exit);

            if (drawTile.Body.MaxStackSize < 8)
            {
                drawTile.Body.MaxStackSize = 8;
            }
        });

        // Lazy LoadTileSheet: drop any existing binding/failure marker and clear the one-entry cache; the texture is
        // loaded by DrawTile on demand (LoadTileSheetTexture).
        execution.CommitEdit(loadTileSheet, "make LoadTileSheet lazy: drop the sheet's existing texture binding (m_tileSheetTextures.Remove), clear any cached load failure (_failedTileSheets.Remove) and clear the _lastTileSheet cache instead of calling ContentManager.Load<Texture2D>", editor =>
        {
            var replacement = new List<Instruction>
            {
                Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Ldfld, dictionary),
                Instruction.Create(OpCodes.Ldarg_1),
                Instruction.Create(OpCodes.Callvirt, removeFromDictionary),
                Instruction.Create(OpCodes.Pop),
            };
            Instruction skipFailedRemove = Instruction.Create(OpCodes.Ldarg_0);
            replacement.Add(Instruction.Create(OpCodes.Ldarg_0));
            replacement.Add(Instruction.Create(OpCodes.Ldfld, failedTileSheetsField));
            replacement.Add(Instruction.Create(OpCodes.Brfalse, skipFailedRemove));
            replacement.Add(Instruction.Create(OpCodes.Ldarg_0));
            replacement.Add(Instruction.Create(OpCodes.Ldfld, failedTileSheetsField));
            replacement.Add(Instruction.Create(OpCodes.Ldarg_1));
            replacement.Add(Instruction.Create(OpCodes.Callvirt, refs.HashtableRemove));
            replacement.Add(skipFailedRemove);
            replacement.Add(Instruction.Create(OpCodes.Ldnull));
            replacement.Add(Instruction.Create(OpCodes.Stfld, lastTileSheetField));
            replacement.Add(Instruction.Create(OpCodes.Ret));
            editor.ReplaceBody(replacement);
            loadTileSheet.Body.MaxStackSize = 4;
        });

        execution.CommitEdit(disposeTileSheet, $"clear the {LastTextureFieldName} cache ({LastTileSheetFieldName} = null) and the failed-sheet marker on entry", editor =>
        {
            InsertCacheClear(disposeTileSheet, lastTileSheetField);
            InsertFailedSheetClear(disposeTileSheet, failedTileSheetsField, refs.HashtableRemove);
            if (disposeTileSheet.Body.MaxStackSize < 4)
            {
                disposeTileSheet.Body.MaxStackSize = 4;
            }
        });

        execution.AddDetail(
            $"DrawTile: TileSheet/TileIndex are read once per call; repeated draws of the same TileSheet take a reference-equality fast path (sheet == {LastTileSheetFieldName}) and reuse {LastTextureFieldName} instead of Dictionary<TileSheet,Texture2D>.TryGetValue; a dictionary miss loads the texture lazily via '{LoadTileSheetTextureMethodName}(sheet)' and caches it in m_tileSheetTextures. LoadTileSheet(TileSheet) no longer calls ContentManager.Load<Texture2D>; it drops any existing binding for the sheet and clears {LastTileSheetFieldName}, so the next draw reloads it. DisposeTileSheet drops the binding and clears {LastTileSheetFieldName}.");
        execution.AddDetail(
            $"'{LoadTileSheetTextureMethodName}(TileSheet)': calls '{TryLoadTextureMethodName}(string)' (ContentManager.Load<Texture2D> in a try/catch returning null on failure); on failure retries '{GetSeasonalAlternativeMethodName}(string, int)' for seasons spring_/summer_/fall_/winter_, keeps the ImageSource that loaded in tileSheet.ImageSource, stores the texture in m_tileSheetTextures and returns it; when every candidate fails it records the sheet in _failedTileSheets and returns null so DrawTile skips the tile without retrying the load on every draw (LoadTileSheet/DisposeTileSheet clear the marker; error logging/toast is left to the content-error hook).");
        execution.AddDetail(
            $"'{PreloadTileSheetsMethodName}(Map)': loads every tilesheet of the map that is not bound yet; '{GetLoadedTileSheetsMethodName}()': returns the TileSheets currently bound by this device (TileSheet[] snapshot).");
        // Part 4 (optional, best effort): cache the TileSheet.GetTileImageBounds(tileIndex) lookup table so
        // the per-tile 16*(idx % SheetWidth) / 16*(idx / SheetWidth) integer divisions become one array load.
        if (TryAddTileSheetBoundsCache(module, execution, out string boundsDetail))
        {
            execution.AddDetail(boundsDetail);
        }

        // Part 5 (optional, best effort): hoist the per-tile layerDepth computation of Layer.DrawNormal out of
        // the inner tile loop (the depth only depends on the row index and sort_offset).
        if (TryHoistLayerDrawRowDepth(module, execution, out string rowDepthDetail))
        {
            execution.AddDetail(rowDepthDetail);
        }

        return execution.Applied(
            $"Rewrote '{DeviceTypeName}.DrawTile' to read TileSheet/TileIndex once per tile, cache the last TileSheet->Texture2D lookup (fields {LastTileSheetFieldName}/{LastTextureFieldName}) and load textures lazily on a miss; made LoadTileSheet lazy; added public helpers {PreloadTileSheetsMethodName}(Map) and {GetLoadedTileSheetsMethodName}().");
    }

    private static MethodDefinition? FindSingleMethod(TypeDefinition type, string name, Func<Mono.Collections.Generic.Collection<ParameterDefinition>, bool> predicate) =>
        type.Methods.FirstOrDefault(method => method.Name == name && method.HasBody && predicate(method.Parameters));

    private static MethodReference? FindCall(List<Instruction> instructions, string name) =>
        instructions
            .Select(static instruction => instruction.Operand)
            .OfType<MethodReference>()
            .FirstOrDefault(method => method.Name == name);

    /// <summary>Finds a type reference in the module or adds one to the core library scope.</summary>
    private static TypeReference FindOrAddType(ModuleDefinition module, string ns, string name)
    {
        string fullName = ns + "." + name;
        TypeReference? existing = module.GetTypeReferences().FirstOrDefault(reference => reference.FullName == fullName);
        if (existing is not null)
        {
            return existing;
        }

        return new TypeReference(ns, name, module, module.TypeSystem.CoreLibrary);
    }

    private static void InsertFailedSheetClear(MethodDefinition method, FieldDefinition failedField, MethodReference remove)
    {
        IList<Instruction> live = method.Body.Instructions;
        if (live.Count == 0)
        {
            throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(method)} has an empty body.");
        }

        Instruction first = live[0];
        Instruction ldarg0 = Instruction.Create(OpCodes.Ldarg_0);
        Instruction ldfld = Instruction.Create(OpCodes.Ldfld, failedField);
        Instruction brfalse = Instruction.Create(OpCodes.Brfalse, first);
        Instruction ldarg0Call = Instruction.Create(OpCodes.Ldarg_0);
        Instruction ldfldCall = Instruction.Create(OpCodes.Ldfld, failedField);
        Instruction ldarg1 = Instruction.Create(OpCodes.Ldarg_1);
        Instruction callRemove = Instruction.Create(OpCodes.Callvirt, remove);

        foreach (Instruction instruction in live)
        {
            if (ReferenceEquals(instruction.Operand, first))
            {
                instruction.Operand = ldarg0;
            }
            else if (instruction.Operand is Instruction[] targets)
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    if (ReferenceEquals(targets[i], first))
                    {
                        targets[i] = ldarg0;
                    }
                }
            }
        }

        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, first))
            {
                handler.TryStart = ldarg0;
            }
            else if (ReferenceEquals(handler.TryEnd, first))
            {
                handler.TryEnd = ldarg0;
            }
            else if (ReferenceEquals(handler.HandlerStart, first))
            {
                handler.HandlerStart = ldarg0;
            }
            else if (ReferenceEquals(handler.HandlerEnd, first))
            {
                handler.HandlerEnd = ldarg0;
            }
            else if (ReferenceEquals(handler.FilterStart, first))
            {
                handler.FilterStart = ldarg0;
            }
        }

        live.Insert(0, callRemove);
        live.Insert(0, ldarg1);
        live.Insert(0, ldfldCall);
        live.Insert(0, ldarg0Call);
        live.Insert(0, brfalse);
        live.Insert(0, ldfld);
        live.Insert(0, ldarg0);
    }

    /// <summary>Inserts <c>this._lastTileSheet = null;</c> at the start of the method, retargeting branch/EH boundaries that pointed at the old first instruction.</summary>
    private static void InsertCacheClear(MethodDefinition method, FieldDefinition lastTileSheetField)
    {
        IList<Instruction> live = method.Body.Instructions;
        if (live.Count == 0)
        {
            throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(method)} has an empty body.");
        }

        Instruction first = live[0];
        Instruction ldarg0 = Instruction.Create(OpCodes.Ldarg_0);
        Instruction ldnull = Instruction.Create(OpCodes.Ldnull);
        Instruction stfld = Instruction.Create(OpCodes.Stfld, lastTileSheetField);

        foreach (Instruction instruction in live)
        {
            if (ReferenceEquals(instruction.Operand, first))
            {
                instruction.Operand = ldarg0;
            }
            else if (instruction.Operand is Instruction[] targets)
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    if (ReferenceEquals(targets[i], first))
                    {
                        targets[i] = ldarg0;
                    }
                }
            }
        }

        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, first))
            {
                handler.TryStart = ldarg0;
            }

            if (ReferenceEquals(handler.TryEnd, first))
            {
                handler.TryEnd = ldarg0;
            }

            if (ReferenceEquals(handler.HandlerStart, first))
            {
                handler.HandlerStart = ldarg0;
            }

            if (ReferenceEquals(handler.HandlerEnd, first))
            {
                handler.HandlerEnd = ldarg0;
            }

            if (ReferenceEquals(handler.FilterStart, first))
            {
                handler.FilterStart = ldarg0;
            }
        }

        live.Insert(0, ldarg0);
        live.Insert(1, ldnull);
        live.Insert(2, stfld);
        if (method.Body.MaxStackSize < 8)
        {
            method.Body.MaxStackSize = 8;
        }
    }

    /// <summary>Method references and types shared by the emitted lazy-loading helpers.</summary>
    private sealed class LoaderReferences
    {
        public LoaderReferences(ModuleDefinition module, FieldReference dictionary, FieldReference contentManager, MethodReference loadTexture, MethodReference dictionaryRemove, MethodReference dictionarySetItem, GenericInstanceMethod loadTextureGeneric, TypeReference textureType, TypeReference tileSheetType, MethodReference getImageSource, MethodReference setImageSource, MethodReference getTileSheets, GenericInstanceType tileSheetsCollectionType, TypeReference exceptionType)
        {
            Module = module;
            Dictionary = dictionary;
            DictionaryType = dictionary.FieldType;
            ContentManager = contentManager;
            LoadTexture = loadTexture;
            DictionaryRemove = dictionaryRemove;
            DictionarySetItem = dictionarySetItem;
            LoadTextureGeneric = loadTextureGeneric;
            TextureType = textureType;
            TileSheetType = tileSheetType;
            GetImageSource = getImageSource;
            SetImageSource = setImageSource;
            GetTileSheets = getTileSheets;
            TileSheetsCollectionType = tileSheetsCollectionType;
            ExceptionType = exceptionType;

            TypeReference intType = module.TypeSystem.Int32;
            TypeReference stringType = module.TypeSystem.String;
            TypeReference boolType = module.TypeSystem.Boolean;
            TypeReference objectType = module.TypeSystem.Object;
            TypeReference arrayType = new TypeReference("System", "Array", module, module.TypeSystem.CoreLibrary);

            // Non-generic System.Collections interfaces (System.Runtime): used for generic collections so no
            // MemberRef signature mentions a generic parameter (Cecil writes constructed signatures with the
            // substituted types, which CoreCLR does not match against the generic method definition).
            IListType = new TypeReference("System.Collections", "IList", module, module.TypeSystem.CoreLibrary);
            ICollectionType = new TypeReference("System.Collections", "ICollection", module, module.TypeSystem.CoreLibrary);
            IDictionaryType = new TypeReference("System.Collections", "IDictionary", module, module.TypeSystem.CoreLibrary);
            ObjectType = objectType;

            DictionaryCount = new MethodReference("get_Count", intType, DictionaryType) { HasThis = true };
            IListCount = new MethodReference("get_Count", intType, ICollectionType) { HasThis = true };
            IListGetItem = new MethodReference("get_Item", objectType, IListType) { HasThis = true };
            IListGetItem.Parameters.Add(new ParameterDefinition(intType));
            IDictionaryKeys = new MethodReference("get_Keys", ICollectionType, IDictionaryType) { HasThis = true };
            ICollectionCopyTo = new MethodReference("CopyTo", module.TypeSystem.Void, ICollectionType) { HasThis = true };
            ICollectionCopyTo.Parameters.Add(new ParameterDefinition(arrayType));
            ICollectionCopyTo.Parameters.Add(new ParameterDefinition(intType));
            ArrayType = arrayType;

            HashtableType = new TypeReference("System.Collections", "Hashtable", module, module.TypeSystem.CoreLibrary);
            HashtableCtor = new MethodReference(".ctor", module.TypeSystem.Void, HashtableType) { HasThis = true };
            HashtableContainsKey = new MethodReference("ContainsKey", boolType, HashtableType) { HasThis = true };
            HashtableContainsKey.Parameters.Add(new ParameterDefinition(objectType));
            HashtableSetItem = new MethodReference("set_Item", module.TypeSystem.Void, HashtableType) { HasThis = true };
            HashtableSetItem.Parameters.Add(new ParameterDefinition(objectType));
            HashtableSetItem.Parameters.Add(new ParameterDefinition(objectType));
            HashtableRemove = new MethodReference("Remove", module.TypeSystem.Void, HashtableType) { HasThis = true };
            HashtableRemove.Parameters.Add(new ParameterDefinition(objectType));
        }

        public ModuleDefinition Module { get; }

        public FieldReference Dictionary { get; }

        public TypeReference DictionaryType { get; }

        public FieldReference ContentManager { get; }

        public MethodReference LoadTexture { get; }

        public GenericInstanceMethod LoadTextureGeneric { get; }

        public MethodReference DictionaryRemove { get; }

        public MethodReference DictionarySetItem { get; }

        public MethodReference DictionaryCount { get; }

        public TypeReference ObjectType { get; }

        public TypeReference IListType { get; }

        public TypeReference ICollectionType { get; }

        public TypeReference IDictionaryType { get; }

        public MethodReference IListCount { get; }

        public MethodReference IListGetItem { get; }

        public MethodReference IDictionaryKeys { get; }

        public MethodReference ICollectionCopyTo { get; }

        public TypeReference ArrayType { get; }

        public FieldReference? FailedTileSheetsField { get; init; }

        public TypeReference? HashtableType { get; init; }

        public MethodReference HashtableCtor { get; } = null!;

        public MethodReference HashtableContainsKey { get; } = null!;

        public MethodReference HashtableSetItem { get; } = null!;

        public MethodReference HashtableRemove { get; } = null!;

        public TypeReference TextureType { get; }

        public TypeReference TileSheetType { get; }

        public MethodReference GetImageSource { get; }

        public MethodReference SetImageSource { get; }

        public MethodReference GetTileSheets { get; }

        public GenericInstanceType TileSheetsCollectionType { get; }

        public TypeReference ExceptionType { get; }
    }

    /// <summary>
    /// <c>private Texture2D TryLoadTexture(string source)</c>:
    /// <code>
    /// try { return m_contentManager.Load&lt;Texture2D&gt;(source); } catch (Exception) { return null; }
    /// </code>
    /// </summary>
    private static MethodDefinition AddTryLoadTexture(ModuleDefinition module, TypeDefinition device, LoaderReferences refs)
    {
        var method = new MethodDefinition(TryLoadTextureMethodName, MethodAttributes.Private | MethodAttributes.HideBySig, refs.TextureType);
        method.Parameters.Add(new ParameterDefinition("source", ParameterAttributes.None, module.TypeSystem.String));
        method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 4 };
        var result = new VariableDefinition(refs.TextureType);
        method.Body.Variables.Add(result);

        Instruction loadResult = Instruction.Create(OpCodes.Ldloc, result);
        Instruction leaveTry = Instruction.Create(OpCodes.Leave_S, loadResult);
        Instruction leaveCatch = Instruction.Create(OpCodes.Leave_S, loadResult);
        Instruction tryStart = Instruction.Create(OpCodes.Ldarg_0);
        Instruction handlerStart = Instruction.Create(OpCodes.Pop);

        method.Body.Instructions.Add(tryStart);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldfld, refs.ContentManager));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_1));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, refs.LoadTexture));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Stloc, result));
        method.Body.Instructions.Add(leaveTry);

        method.Body.Instructions.Add(handlerStart);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Stloc, result));
        method.Body.Instructions.Add(leaveCatch);

        // loadResult: return result;
        method.Body.Instructions.Add(loadResult);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        // The leave instructions are part of their protected blocks: TryStart/TryEnd and
        // HandlerStart/HandlerEnd delimit the regions, so TryEnd is the handler start and HandlerEnd the
        // loadResult label.
        method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
        {
            CatchType = refs.ExceptionType,
            TryStart = tryStart,
            TryEnd = handlerStart,
            HandlerStart = handlerStart,
            HandlerEnd = loadResult,
        });
        device.Methods.Add(method);
        return method;
    }

    /// <summary>
    /// <c>private static string GetSeasonalAlternative(string source, int season)</c>: replaces the first
    /// 7 characters of the file name of <paramref name="source"/> with the requested season prefix; returns
    /// null when the source is null or its file name is shorter than 7 characters.
    /// </summary>
    private static MethodDefinition AddGetSeasonalAlternative(ModuleDefinition module, TypeDefinition device)
    {
        var method = new MethodDefinition(GetSeasonalAlternativeMethodName, MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.String);
        method.Parameters.Add(new ParameterDefinition("source", ParameterAttributes.None, module.TypeSystem.String));
        method.Parameters.Add(new ParameterDefinition("season", ParameterAttributes.None, module.TypeSystem.Int32));
        method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 8 };
        var nameStart = new VariableDefinition(module.TypeSystem.Int32);
        var prefix = new VariableDefinition(module.TypeSystem.String);
        var head = new VariableDefinition(module.TypeSystem.String);
        var tail = new VariableDefinition(module.TypeSystem.String);
        method.Body.Variables.Add(nameStart);
        method.Body.Variables.Add(prefix);
        method.Body.Variables.Add(head);
        method.Body.Variables.Add(tail);

        Instruction notNull = Instruction.Create(OpCodes.Nop);
        Instruction inRange = Instruction.Create(OpCodes.Nop);
        Instruction season1 = Instruction.Create(OpCodes.Nop);
        Instruction season2 = Instruction.Create(OpCodes.Nop);
        Instruction season3 = Instruction.Create(OpCodes.Nop);
        Instruction build = Instruction.Create(OpCodes.Nop);
        ILProcessor il = method.Body.GetILProcessor();

        // if (source == null) return null;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brtrue, notNull);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);

        // nameStart = source.LastIndexOfAny(new[] { '/', '\\' }) + 1;
        il.Append(notNull);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_2);
        il.Emit(OpCodes.Newarr, module.TypeSystem.Char);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)'/');
        il.Emit(OpCodes.Stelem_I2);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)'\\');
        il.Emit(OpCodes.Stelem_I2);
        il.Emit(OpCodes.Callvirt, new MethodReference("LastIndexOfAny", module.TypeSystem.Int32, module.TypeSystem.String) { HasThis = true, Parameters = { new ParameterDefinition(new ArrayType(module.TypeSystem.Char)) } });
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, nameStart);

        // if (nameStart + 7 > source.Length) return null;
        il.Emit(OpCodes.Ldloc, nameStart);
        il.Emit(OpCodes.Ldc_I4_7);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, new MethodReference("get_Length", module.TypeSystem.Int32, module.TypeSystem.String) { HasThis = true });
        il.Emit(OpCodes.Ble, inRange);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);

        // prefix = season == 0 ? "spring_" : season == 1 ? "summer_" : season == 2 ? "fall_" : "winter_";
        il.Append(inRange);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brtrue, season1);
        il.Emit(OpCodes.Ldstr, SeasonPrefixes[0]);
        il.Emit(OpCodes.Stloc, prefix);
        il.Emit(OpCodes.Br, build);

        il.Append(season1);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Bne_Un, season2);
        il.Emit(OpCodes.Ldstr, SeasonPrefixes[1]);
        il.Emit(OpCodes.Stloc, prefix);
        il.Emit(OpCodes.Br, build);

        il.Append(season2);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I4_2);
        il.Emit(OpCodes.Bne_Un, season3);
        il.Emit(OpCodes.Ldstr, SeasonPrefixes[2]);
        il.Emit(OpCodes.Stloc, prefix);
        il.Emit(OpCodes.Br, build);

        il.Append(season3);
        il.Emit(OpCodes.Ldstr, SeasonPrefixes[3]);
        il.Emit(OpCodes.Stloc, prefix);

        // head = source.Substring(0, nameStart); tail = source.Substring(nameStart + 7);
        il.Append(build);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, nameStart);
        il.Emit(OpCodes.Callvirt, new MethodReference("Substring", module.TypeSystem.String, module.TypeSystem.String) { HasThis = true, Parameters = { new ParameterDefinition(module.TypeSystem.Int32), new ParameterDefinition(module.TypeSystem.Int32) } });
        il.Emit(OpCodes.Stloc, head);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, nameStart);
        il.Emit(OpCodes.Ldc_I4_7);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Callvirt, new MethodReference("Substring", module.TypeSystem.String, module.TypeSystem.String) { HasThis = true, Parameters = { new ParameterDefinition(module.TypeSystem.Int32) } });
        il.Emit(OpCodes.Stloc, tail);

        // return string.Concat(string.Concat(head, prefix), tail);
        il.Emit(OpCodes.Ldloc, head);
        il.Emit(OpCodes.Ldloc, prefix);
        il.Emit(OpCodes.Call, ConcatReference(module));
        il.Emit(OpCodes.Ldloc, tail);
        il.Emit(OpCodes.Call, ConcatReference(module));
        il.Emit(OpCodes.Ret);

        device.Methods.Add(method);
        return method;
    }

    private static MethodReference ConcatReference(ModuleDefinition module)
    {
        var concat = new MethodReference("Concat", module.TypeSystem.String, module.TypeSystem.String) { HasThis = false };
        concat.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        concat.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        return concat;
    }

    /// <summary>
    /// <c>private Texture2D LoadTileSheetTexture(TileSheet tileSheet)</c>:
    /// <code>
    /// string source = tileSheet.ImageSource;
    /// string loaded = source;
    /// Texture2D tex = TryLoadTexture(source);
    /// if (tex == null) {
    ///     loaded = GetSeasonalAlternative(source, 0); tex = TryLoadTexture(loaded);
    ///     if (tex == null) { loaded = GetSeasonalAlternative(source, 1); tex = TryLoadTexture(loaded); }
    ///     if (tex == null) { loaded = GetSeasonalAlternative(source, 2); tex = TryLoadTexture(loaded); }
    ///     if (tex == null) { loaded = GetSeasonalAlternative(source, 3); tex = TryLoadTexture(loaded); }
    ///     if (tex == null) return null;
    ///     tileSheet.ImageSource = loaded;
    /// }
    /// m_tileSheetTextures[tileSheet] = tex;
    /// return tex;
    /// </code>
    /// </summary>
    private static MethodDefinition AddLoadTileSheetTexture(ModuleDefinition module, TypeDefinition device, LoaderReferences refs, MethodDefinition tryLoadTexture, MethodDefinition getSeasonalAlternative)
    {
        var method = new MethodDefinition(LoadTileSheetTextureMethodName, MethodAttributes.Private | MethodAttributes.HideBySig, refs.TextureType);
        method.Parameters.Add(new ParameterDefinition("tileSheet", ParameterAttributes.None, refs.TileSheetType));
        method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 8 };
        var source = new VariableDefinition(module.TypeSystem.String);
        var loaded = new VariableDefinition(module.TypeSystem.String);
        var tex = new VariableDefinition(refs.TextureType);
        method.Body.Variables.Add(source);
        method.Body.Variables.Add(loaded);
        method.Body.Variables.Add(tex);

        ILProcessor il = method.Body.GetILProcessor();
        Instruction store = Instruction.Create(OpCodes.Ldarg_0);

        // if (this._failedTileSheets != null && this._failedTileSheets.ContainsKey(tileSheet)) return null;
        Instruction notFailed = Instruction.Create(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, refs.FailedTileSheetsField!);
        il.Emit(OpCodes.Brfalse, notFailed);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, refs.FailedTileSheetsField!);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, refs.HashtableContainsKey);
        il.Emit(OpCodes.Brfalse, notFailed);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);

        // string source = tileSheet.ImageSource; string loaded = source;
        il.Append(notFailed);
        il.Emit(OpCodes.Callvirt, refs.GetImageSource);
        il.Emit(OpCodes.Stloc, source);
        il.Emit(OpCodes.Ldloc, source);
        il.Emit(OpCodes.Stloc, loaded);

        // Texture2D tex = TryLoadTexture(source);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, source);
        il.Emit(OpCodes.Call, tryLoadTexture);
        il.Emit(OpCodes.Stloc, tex);
        il.Emit(OpCodes.Ldloc, tex);
        il.Emit(OpCodes.Brtrue, store);

        Instruction[] successLabels = [Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldarg_1)];
        for (int season = 0; season < SeasonPrefixes.Length; season++)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, source);
            il.Emit(OpCodes.Ldc_I4, season);
            il.Emit(OpCodes.Call, getSeasonalAlternative);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, loaded);
            il.Emit(OpCodes.Call, tryLoadTexture);
            il.Emit(OpCodes.Stloc, tex);
            il.Emit(OpCodes.Ldloc, tex);
            il.Emit(OpCodes.Brtrue, successLabels[season]);
        }

        // every candidate failed: remember the failure in _failedTileSheets and return null so DrawTile skips
        // the tile without retrying ContentManager.Load on every draw; LoadTileSheet/DisposeTileSheet clear it.
        // if (this._failedTileSheets == null) this._failedTileSheets = new Hashtable();
        Instruction failedReady = Instruction.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, refs.FailedTileSheetsField!);
        il.Emit(OpCodes.Brtrue, failedReady);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Newobj, refs.HashtableCtor);
        il.Emit(OpCodes.Stfld, refs.FailedTileSheetsField!);
        il.Append(failedReady);
        il.Emit(OpCodes.Ldfld, refs.FailedTileSheetsField!);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, refs.HashtableSetItem);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);

        for (int season = 0; season < SeasonPrefixes.Length; season++)
        {
            il.Append(successLabels[season]);
            il.Emit(OpCodes.Ldloc, loaded);
            il.Emit(OpCodes.Callvirt, refs.SetImageSource);
            if (season == SeasonPrefixes.Length - 1)
            {
                // only the last success path falls through to the shared store block
            }
            else
            {
                il.Emit(OpCodes.Br, store);
            }
        }

        // m_tileSheetTextures[tileSheet] = tex; return tex;
        il.Append(store);
        il.Emit(OpCodes.Ldfld, refs.Dictionary);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloc, tex);
        il.Emit(OpCodes.Callvirt, refs.DictionarySetItem);
        il.Emit(OpCodes.Ldloc, tex);
        il.Emit(OpCodes.Ret);

        device.Methods.Add(method);
        return method;
    }

    /// <summary>
    /// <c>public void PreloadTileSheets(Map map)</c>: loads every tilesheet of <paramref name="map"/> that is
    /// not bound yet via <c>LoadTileSheetTexture</c>.
    /// </summary>
    private static MethodDefinition AddPreloadTileSheets(ModuleDefinition module, TypeDefinition device, LoaderReferences refs, MethodDefinition loadTileSheetTexture)
    {
        var method = new MethodDefinition(PreloadTileSheetsMethodName, MethodAttributes.Public | MethodAttributes.HideBySig, module.TypeSystem.Void);
        TypeReference mapType = module.GetType(MapTypeName)!;
        method.Parameters.Add(new ParameterDefinition("map", ParameterAttributes.None, mapType));
        method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 4 };
        var sheets = new VariableDefinition(refs.IListType);
        var index = new VariableDefinition(module.TypeSystem.Int32);
        var sheet = new VariableDefinition(refs.TileSheetType);
        method.Body.Variables.Add(sheets);
        method.Body.Variables.Add(index);
        method.Body.Variables.Add(sheet);

        Instruction check = Instruction.Create(OpCodes.Ldloc, index);
        Instruction next = Instruction.Create(OpCodes.Ldloc, index);
        Instruction ok = Instruction.Create(OpCodes.Nop);
        Instruction body = Instruction.Create(OpCodes.Ldloc, sheets);
        ILProcessor il = method.Body.GetILProcessor();

        // if (map == null) return;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brtrue, ok);
        il.Emit(OpCodes.Ret);

        // IList sheets = (IList)map.TileSheets; for (int i = 0; i < sheets.Count; i++) { TileSheet sheet = (TileSheet)sheets[i]; LoadTileSheetTexture(sheet); }
        // (LoadTileSheetTexture replaces an existing binding with the same cached texture, so no ContainsKey test is needed.)
        il.Append(ok);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, refs.GetTileSheets);
        il.Emit(OpCodes.Castclass, refs.IListType);
        il.Emit(OpCodes.Stloc, sheets);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, index);
        il.Emit(OpCodes.Br, check);

        il.Append(body);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Callvirt, refs.IListGetItem);
        il.Emit(OpCodes.Castclass, refs.TileSheetType);
        il.Emit(OpCodes.Stloc, sheet);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, sheet);
        il.Emit(OpCodes.Call, loadTileSheetTexture);
        il.Emit(OpCodes.Pop);

        il.Append(next);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, index);

        il.Append(check);
        il.Emit(OpCodes.Ldloc, sheets);
        il.Emit(OpCodes.Callvirt, refs.IListCount);
        il.Emit(OpCodes.Blt, body);
        il.Emit(OpCodes.Ret);

        device.Methods.Add(method);
        return method;
    }

    /// <summary>
    /// <c>public TileSheet[] GetLoadedTileSheets()</c>:
    /// <code>
    /// var keys = new TileSheet[m_tileSheetTextures.Count];
    /// m_tileSheetTextures.Keys.CopyTo(keys, 0);
    /// return keys;
    /// </code>
    /// </summary>
    private static MethodDefinition AddGetLoadedTileSheets(ModuleDefinition module, TypeDefinition device, LoaderReferences refs)
    {
        var arrayType = new ArrayType(refs.TileSheetType);
        var method = new MethodDefinition(GetLoadedTileSheetsMethodName, MethodAttributes.Public | MethodAttributes.HideBySig, arrayType);
        method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 8 };
        var keys = new VariableDefinition(arrayType);
        method.Body.Variables.Add(keys);

        ILProcessor il = method.Body.GetILProcessor();

        // TileSheet[] keys = new TileSheet[m_tileSheetTextures.Count];
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, refs.Dictionary);
        il.Emit(OpCodes.Callvirt, refs.DictionaryCount);
        il.Emit(OpCodes.Newarr, refs.TileSheetType);
        il.Emit(OpCodes.Stloc, keys);

        // ((IDictionary)m_tileSheetTextures).Keys.CopyTo(keys, 0);  (non-generic interfaces: key snapshot without KeyCollection<TKey,TValue>)
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, refs.Dictionary);
        il.Emit(OpCodes.Castclass, refs.IDictionaryType);
        il.Emit(OpCodes.Callvirt, refs.IDictionaryKeys);
        il.Emit(OpCodes.Ldloc, keys);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Callvirt, refs.ICollectionCopyTo);
        il.Emit(OpCodes.Ldloc, keys);
        il.Emit(OpCodes.Ret);

        device.Methods.Add(method);
        return method;
    }

    /// <summary>
    /// Part 4 (optional, best effort): adds <c>private Rectangle[] _tileBoundsCache</c> to
    /// <c>xTile.Tiles.TileSheet</c>, rewrites <c>GetTileImageBounds(int)</c> to build the bounds table once
    /// (per sheet size, up to <see cref="TileBoundsCacheMaxEntries"/> entries) and return
    /// <c>cache[tileIndex]</c> for in-range indices, keeping the original
    /// <c>16 * (idx % SheetWidth), 16 * (idx / SheetWidth)</c> arithmetic as the fallback for out-of-range
    /// indices or oversized/empty sheets, and clears the cache in the SheetSize/SheetWidth/SheetHeight
    /// setters. Returns false (no edit) when the xTile shape does not match exactly.
    /// </summary>
    private static bool TryAddTileSheetBoundsCache(ModuleDefinition module, GamePatchExecution execution, out string detail)
    {
        detail = string.Empty;
        TypeDefinition? tileSheet = module.GetType(TileSheetTypeName);
        if (tileSheet is null || tileSheet.Fields.Any(field => field.Name == TileBoundsCacheFieldName))
        {
            return false;
        }

        MethodDefinition? getBounds = tileSheet.Methods.FirstOrDefault(method => method.Name == "GetTileImageBounds"
            && method.HasBody && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "System.Int32"
            && method.ReturnType.FullName == XTileRectangleTypeName);
        MethodDefinition? setSheetSize = tileSheet.Methods.FirstOrDefault(method => method.Name == "set_SheetSize" && method.HasBody && method.Parameters.Count == 1);
        MethodDefinition? setSheetWidth = tileSheet.Methods.FirstOrDefault(method => method.Name == "set_SheetWidth" && method.HasBody && method.Parameters.Count == 1);
        MethodDefinition? setSheetHeight = tileSheet.Methods.FirstOrDefault(method => method.Name == "set_SheetHeight" && method.HasBody && method.Parameters.Count == 1);
        if (getBounds is null || setSheetSize is null || setSheetWidth is null || setSheetHeight is null)
        {
            return false;
        }

        if (getBounds.Body.ExceptionHandlers.Count > 0 || setSheetSize.Body.ExceptionHandlers.Count > 0
            || setSheetWidth.Body.ExceptionHandlers.Count > 0 || setSheetHeight.Body.ExceptionHandlers.Count > 0)
        {
            return false;
        }

        List<Instruction> original = getBounds.Body.Instructions.ToList();
        FieldReference? sheetSizeField = original.Select(static instruction => instruction.Operand).OfType<FieldReference>().FirstOrDefault(static field => field.Name == "m_sheetSize" && field.DeclaringType.FullName == TileSheetTypeName);
        FieldReference? widthField = original.Select(static instruction => instruction.Operand).OfType<FieldReference>().FirstOrDefault(static field => field.Name == "Width" && field.DeclaringType.FullName == "xTile.Dimensions.Size");
        FieldReference? heightField = original.Select(static instruction => instruction.Operand).OfType<FieldReference>().FirstOrDefault(static field => field.Name == "Height" && field.DeclaringType.FullName == "xTile.Dimensions.Size")
            ?? module.GetType("xTile.Dimensions.Size")?.Fields.FirstOrDefault(static field => field.Name == "Height");
        MethodReference? rectCtor = original.Select(static instruction => instruction.Operand).OfType<MethodReference>().FirstOrDefault(static method => method.Name == ".ctor" && method.DeclaringType.FullName == XTileRectangleTypeName && method.Parameters.Count == 4);
        bool hasRem = original.Any(static instruction => instruction.OpCode.Code == Code.Rem);
        bool hasDiv = original.Any(static instruction => instruction.OpCode.Code == Code.Div);
        if (sheetSizeField is null || widthField is null || heightField is null || rectCtor is null || !hasRem || !hasDiv)
        {
            return false;
        }

        // The setters must write m_sheetSize (whole struct, Width or Height) and end in a single ret.
        static bool SetterShape(MethodDefinition setter, FieldReference sheetSize, string? member) => setter.Body.Instructions.Count >= 2
            && setter.Body.Instructions[^1].OpCode.Code == Code.Ret
            && setter.Body.Instructions.Any(instruction => instruction.Operand is FieldReference field
                && field.Name == (member ?? "m_sheetSize")
                && (member is null ? field.DeclaringType.FullName == TileSheetTypeName : field.DeclaringType.FullName == "xTile.Dimensions.Size"));
        if (!SetterShape(setSheetSize, sheetSizeField, null) || !SetterShape(setSheetWidth, sheetSizeField, "Width") || !SetterShape(setSheetHeight, sheetSizeField, "Height"))
        {
            return false;
        }

        TypeReference boundsType = getBounds.ReturnType;
        var arrayType = new ArrayType(boundsType);
        var cacheField = new FieldDefinition(TileBoundsCacheFieldName, FieldAttributes.Private, arrayType);
        tileSheet.Fields.Add(cacheField);

        var cache = new VariableDefinition(arrayType);
        var width = new VariableDefinition(module.TypeSystem.Int32);
        var height = new VariableDefinition(module.TypeSystem.Int32);
        var y = new VariableDefinition(module.TypeSystem.Int32);
        var x = new VariableDefinition(module.TypeSystem.Int32);
        var index = new VariableDefinition(module.TypeSystem.Int32);
        getBounds.Body.Variables.Add(cache);
        getBounds.Body.Variables.Add(width);
        getBounds.Body.Variables.Add(height);
        getBounds.Body.Variables.Add(y);
        getBounds.Body.Variables.Add(x);
        getBounds.Body.Variables.Add(index);

        execution.CommitEdit(getBounds, $"cache the tile bounds table in {TileBoundsCacheFieldName} (bounds-table lookup for in-range indices, original modulo/division arithmetic as fallback) and clear it in the SheetSize/SheetWidth/SheetHeight setters", editor =>
        {
            IList<Instruction> live = editor.Instructions;
            live.Clear();

            void Emit(OpCode opCode, object? operand = null)
            {
                Instruction created = operand switch
                {
                    null => Instruction.Create(opCode),
                    Instruction instruction => Instruction.Create(opCode, instruction),
                    MethodReference method => Instruction.Create(opCode, method),
                    FieldReference field => Instruction.Create(opCode, field),
                    VariableDefinition variable => Instruction.Create(opCode, variable),
                    TypeReference type => Instruction.Create(opCode, type),
                    int value => Instruction.Create(opCode, value),
                    sbyte value => Instruction.Create(opCode, value),
                    float value => Instruction.Create(opCode, value),
                    _ => throw new InvalidOperationException($"Unsupported operand '{operand}' for {opCode}."),
                };
                live.Add(created);
            }

            Instruction haveCache = Instruction.Create(OpCodes.Ldloc, cache);
            Instruction notCacheable = Instruction.Create(OpCodes.Nop);
            Instruction yBody = Instruction.Create(OpCodes.Ldc_I4_0);
            Instruction xBody = Instruction.Create(OpCodes.Ldloc, cache);
            Instruction xCheck = Instruction.Create(OpCodes.Ldloc, x);
            Instruction yCheck = Instruction.Create(OpCodes.Ldloc, y);
            Instruction hit = Instruction.Create(OpCodes.Ldloc, cache);
            Instruction fallback = Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)16);

            // Rectangle[] cache = this._tileBoundsCache;
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldfld, cacheField);
            Emit(OpCodes.Stloc, cache);
            Emit(OpCodes.Ldloc, cache);
            Emit(OpCodes.Brtrue, haveCache);

            // int width = m_sheetSize.Width; int height = m_sheetSize.Height;
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldflda, sheetSizeField);
            Emit(OpCodes.Ldfld, widthField);
            Emit(OpCodes.Stloc, width);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldflda, sheetSizeField);
            Emit(OpCodes.Ldfld, heightField);
            Emit(OpCodes.Stloc, height);

            // if (width < 1 || height < 1 || width > Max || height > Max || width * height > Max) skip building.
            Emit(OpCodes.Ldloc, width);
            Emit(OpCodes.Ldc_I4_1);
            Emit(OpCodes.Blt, notCacheable);
            Emit(OpCodes.Ldloc, height);
            Emit(OpCodes.Ldc_I4_1);
            Emit(OpCodes.Blt, notCacheable);
            Emit(OpCodes.Ldloc, width);
            Emit(OpCodes.Ldc_I4, TileBoundsCacheMaxEntries);
            Emit(OpCodes.Bgt, notCacheable);
            Emit(OpCodes.Ldloc, height);
            Emit(OpCodes.Ldc_I4, TileBoundsCacheMaxEntries);
            Emit(OpCodes.Bgt, notCacheable);
            Emit(OpCodes.Ldloc, width);
            Emit(OpCodes.Ldloc, height);
            Emit(OpCodes.Mul);
            Emit(OpCodes.Ldc_I4, TileBoundsCacheMaxEntries);
            Emit(OpCodes.Bgt, notCacheable);

            // cache = new Rectangle[width * height]; index = 0;
            Emit(OpCodes.Ldloc, width);
            Emit(OpCodes.Ldloc, height);
            Emit(OpCodes.Mul);
            Emit(OpCodes.Newarr, boundsType);
            Emit(OpCodes.Stloc, cache);
            Emit(OpCodes.Ldc_I4_0);
            Emit(OpCodes.Stloc, index);
            Emit(OpCodes.Ldc_I4_0);
            Emit(OpCodes.Stloc, y);
            Emit(OpCodes.Br, yCheck);

            // for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) cache[index++] = new Rectangle(16 * x, 16 * y, 16, 16);
            live.Add(yBody);
            Emit(OpCodes.Stloc, x);
            Emit(OpCodes.Br, xCheck);
            live.Add(xBody);
            Emit(OpCodes.Ldloc, index);
            Emit(OpCodes.Ldc_I4_S, (sbyte)16);
            Emit(OpCodes.Ldloc, x);
            Emit(OpCodes.Mul);
            Emit(OpCodes.Ldc_I4_S, (sbyte)16);
            Emit(OpCodes.Ldloc, y);
            Emit(OpCodes.Mul);
            Emit(OpCodes.Ldc_I4_S, (sbyte)16);
            Emit(OpCodes.Ldc_I4_S, (sbyte)16);
            Emit(OpCodes.Newobj, rectCtor);
            Emit(OpCodes.Stelem_Any, boundsType);
            Emit(OpCodes.Ldloc, index);
            Emit(OpCodes.Ldc_I4_1);
            Emit(OpCodes.Add);
            Emit(OpCodes.Stloc, index);
            Emit(OpCodes.Ldloc, x);
            Emit(OpCodes.Ldc_I4_1);
            Emit(OpCodes.Add);
            Emit(OpCodes.Stloc, x);
            live.Add(xCheck);
            Emit(OpCodes.Ldloc, width);
            Emit(OpCodes.Blt, xBody);
            Emit(OpCodes.Ldloc, y);
            Emit(OpCodes.Ldc_I4_1);
            Emit(OpCodes.Add);
            Emit(OpCodes.Stloc, y);
            live.Add(yCheck);
            Emit(OpCodes.Ldloc, height);
            Emit(OpCodes.Blt, yBody);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldloc, cache);
            Emit(OpCodes.Stfld, cacheField);
            Emit(OpCodes.Br, haveCache);

            live.Add(notCacheable);
            live.Add(haveCache);
            Emit(OpCodes.Brfalse, fallback);

            // if ((uint)tileIndex < (uint)cache.Length) return cache[tileIndex];
            Emit(OpCodes.Ldarg_1);
            Emit(OpCodes.Ldloc, cache);
            Emit(OpCodes.Ldlen);
            Emit(OpCodes.Conv_I4);
            Emit(OpCodes.Blt_Un, hit);
            Emit(OpCodes.Br, fallback);

            live.Add(hit);
            Emit(OpCodes.Ldarg_1);
            Emit(OpCodes.Ldelem_Any, boundsType);
            Emit(OpCodes.Ret);

            // fallback: return new Rectangle(16 * (tileIndex % m_sheetSize.Width), 16 * (tileIndex / m_sheetSize.Width), 16, 16);
            live.Add(fallback);
            Emit(OpCodes.Ldarg_1);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldflda, sheetSizeField);
            Emit(OpCodes.Ldfld, widthField);
            Emit(OpCodes.Rem);
            Emit(OpCodes.Mul);
            Emit(OpCodes.Ldc_I4_S, (sbyte)16);
            Emit(OpCodes.Ldarg_1);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldflda, sheetSizeField);
            Emit(OpCodes.Ldfld, widthField);
            Emit(OpCodes.Div);
            Emit(OpCodes.Mul);
            Emit(OpCodes.Ldc_I4_S, (sbyte)16);
            Emit(OpCodes.Ldc_I4_S, (sbyte)16);
            Emit(OpCodes.Newobj, rectCtor);
            Emit(OpCodes.Ret);
            getBounds.Body.MaxStackSize = 8;
        });

        foreach (MethodDefinition setter in new[] { setSheetSize, setSheetWidth, setSheetHeight })
        {
            execution.CommitEdit(setter, $"clear {TileBoundsCacheFieldName} (this.{TileBoundsCacheFieldName} = null) before returning", editor =>
            {
                IList<Instruction> live = editor.Instructions;
                live.Insert(live.Count - 1, Instruction.Create(OpCodes.Ldarg_0));
                live.Insert(live.Count - 1, Instruction.Create(OpCodes.Ldnull));
                live.Insert(live.Count - 1, Instruction.Create(OpCodes.Stfld, cacheField));
            });
        }

        detail = $"TileSheet.GetTileImageBounds(int): caches a Rectangle[] bounds table ({TileBoundsCacheFieldName}, built lazily up to {TileBoundsCacheMaxEntries} tiles) and returns cache[tileIndex] for in-range indices instead of computing 16*(idx % SheetWidth) / 16*(idx / SheetWidth) on every tile; out-of-range indices and oversized/empty sheets keep the original arithmetic; SheetSize/SheetWidth/SheetHeight setters clear the cache.";
        return true;
    }

    /// <summary>
    /// Part 5 (optional, best effort): hoists the per-tile <c>layerDepth</c> computation of
    /// <c>xTile.Layers.Layer.DrawNormal</c> out of the inner tile loop. The depth only depends on the row
    /// index <c>j</c>, <c>pixelZoom</c> and <c>sort_offset</c>, so it is computed once per row into a new
    /// float local and copied to the original <c>layerDepth</c> local inside the loop. The original IL
    /// sequence is matched instruction by instruction and replaced with nops; anything unexpected leaves the
    /// method untouched and returns false.
    /// </summary>
    private static bool TryHoistLayerDrawRowDepth(ModuleDefinition module, GamePatchExecution execution, out string detail)
    {
        detail = string.Empty;
        TypeDefinition? layer = module.GetType(LayerTypeName);
        MethodDefinition? drawNormal = layer?.Methods.FirstOrDefault(method => method.Name == "DrawNormal" && method.HasBody
            && method.Parameters.Count == 5
            && method.Parameters[0].ParameterType.FullName == "xTile.Display.IDisplayDevice"
            && method.Parameters[1].ParameterType.FullName == XTileRectangleTypeName
            && method.Parameters[2].ParameterType.FullName == "xTile.Dimensions.Location"
            && method.Parameters[3].ParameterType.FullName == "System.Int32"
            && method.Parameters[4].ParameterType.FullName == "System.Single");
        if (drawNormal is null)
        {
            return false;
        }

        List<Instruction> ins = drawNormal.Body.Instructions.ToList();
        ParameterDefinition displayDevice = drawNormal.Parameters[1];
        ParameterDefinition pixelZoom = drawNormal.Parameters[3];
        ParameterDefinition sortOffset = drawNormal.Parameters[4];
        int blockStart = -1;
        int blockEnd = -1;
        VariableDefinition? rowLocal = null;
        VariableDefinition? layerDepthLocal = null;

        for (int i = 1; i + 20 < ins.Count; i++)
        {
            if (ins[i].OpCode.Code != Code.Ldc_R4 || ins[i].Operand is not float zero || zero != 0f
                || !IsStloc(ins[i + 1], out VariableDefinition ld) || ld.VariableType.FullName != "System.Single"
                || !IsLdarg(ins[i + 2], sortOffset) || ins[i + 3].OpCode.Code != Code.Ldc_R4 || ins[i + 3].Operand is not float zero2 || zero2 != 0f
                || ins[i + 4].OpCode.Code is not (Code.Blt_Un or Code.Blt_Un_S)
                || !IsLdloc(ins[i + 5], out VariableDefinition row) || row.VariableType.FullName != "System.Int32"
                || ins[i + 6].OpCode.Code != Code.Ldc_I4_S || ins[i + 6].Operand is not sbyte sixteen || sixteen != 16
                || !IsLdarg(ins[i + 7], pixelZoom) || ins[i + 8].OpCode.Code != Code.Mul || ins[i + 9].OpCode.Code != Code.Mul
                || ins[i + 10].OpCode.Code != Code.Ldc_I4_S || ins[i + 10].Operand is not sbyte sixteen2 || sixteen2 != 16
                || !IsLdarg(ins[i + 11], pixelZoom) || ins[i + 12].OpCode.Code != Code.Mul || ins[i + 13].OpCode.Code != Code.Add
                || ins[i + 14].OpCode.Code != Code.Conv_R4 || !IsLdarg(ins[i + 15], sortOffset) || ins[i + 16].OpCode.Code != Code.Add)
            {
                continue;
            }

            // ((float)(...)) + sort_offset [/ 10000f]: the redundant conv.r4 after the float add is emitted by
            // some compilers (xTile 1.0.0.0) and omitted by others (Roslyn net11 fixture); accept both.
            int p = i + 17;
            if (p < ins.Count && ins[p].OpCode.Code == Code.Conv_R4)
            {
                p++;
            }

            if (p + 6 >= ins.Count
                || ins[p].OpCode.Code != Code.Ldc_R4 || ins[p].Operand is not float tenThousand || tenThousand != 10000f
                || ins[p + 1].OpCode.Code != Code.Div || !IsStloc(ins[p + 2], out VariableDefinition ld2) || !ReferenceEquals(ld2, ld))
            {
                continue;
            }

            int end = p + 2;
            // ...ldloc tile; brfalse afterDraw; <depth block>; ldarg displayDevice; ldloc tile; ldloc location; ldloc layerDepth; callvirt DrawTile; afterDraw:
            Instruction afterBlock = ins[end + 1];
            if (ins[i - 1].OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) || !ReferenceEquals(ins[i - 1].Operand, ins[end + 6])
                || !ReferenceEquals(ins[i + 4].Operand, afterBlock)
                || !IsLdarg(ins[end + 1], displayDevice)
                || !IsLdloc(ins[end + 2], out _) || !IsLdloc(ins[end + 3], out _)
                || !IsLdloc(ins[end + 4], out VariableDefinition ld3) || !ReferenceEquals(ld3, ld)
                || ins[end + 5].OpCode.Code != Code.Callvirt || ins[end + 5].Operand is not MethodReference drawTile || drawTile.Name != "DrawTile")
            {
                continue;
            }

            blockStart = i;
            blockEnd = end;
            rowLocal = row;
            layerDepthLocal = ld;
            break;
        }

        if (blockStart < 0 || blockEnd < 0 || rowLocal is null || layerDepthLocal is null)
        {
            return false;
        }

        // Inner tile loop init: ldloc startColumn; stloc innerColumn; br innerHead, where innerHead is a
        // ldloc innerColumn after the layerDepth block. The inner column local is not the row local.
        int hoistAfter = -1;
        for (int k = blockStart - 1; k >= 2; k--)
        {
            if (ins[k].OpCode.Code is not (Code.Br or Code.Br_S) || ins[k].Operand is not Instruction head
                || !IsStloc(ins[k - 1], out VariableDefinition inner) || inner.VariableType.FullName != "System.Int32"
                || ReferenceEquals(inner, rowLocal)
                || !IsAnyLdloc(ins[k - 2])
                || !IsLdloc(head, out VariableDefinition headLocal) || !ReferenceEquals(headLocal, inner))
            {
                continue;
            }

            int headIndex = ins.IndexOf(head);
            if (headIndex <= blockStart)
            {
                continue;
            }

            hoistAfter = k;
            break;
        }

        if (hoistAfter < 0)
        {
            return false;
        }

        // The hoist goes right before the inner-loop init branch (after "stloc inner"), so it runs once
        // per outer (row) iteration; nothing may branch to the init branch itself.
        Instruction insertBefore = ins[hoistAfter];
        if (ins.Any(instruction => !ReferenceEquals(instruction, insertBefore) && ReferenceEquals(instruction.Operand, insertBefore))
            || drawNormal.Body.ExceptionHandlers.Any(handler => ReferenceEquals(handler.TryStart, insertBefore) || ReferenceEquals(handler.TryEnd, insertBefore)
                || ReferenceEquals(handler.HandlerStart, insertBefore) || ReferenceEquals(handler.HandlerEnd, insertBefore) || ReferenceEquals(handler.FilterStart, insertBefore)))
        {
            return false;
        }

        var rowDepth = new VariableDefinition(module.TypeSystem.Single);
        drawNormal.Body.Variables.Add(rowDepth);

        execution.CommitEdit(drawNormal, $"hoist the row layerDepth computation out of the inner tile loop into a new float local ({RowDepthLocalName}) and copy it to the original layerDepth local per tile", editor =>
        {
            IList<Instruction> live = editor.Instructions;

            // Replace the per-tile depth block with ldloc rowDepth / stloc layerDepth + nops.
            live[blockStart].OpCode = OpCodes.Ldloc;
            live[blockStart].Operand = rowDepth;
            live[blockStart + 1].OpCode = OpCodes.Stloc;
            live[blockStart + 1].Operand = layerDepthLocal;
            for (int k = blockStart + 2; k <= blockEnd; k++)
            {
                live[k].OpCode = OpCodes.Nop;
                live[k].Operand = null;
            }

            Instruction zero = Instruction.Create(OpCodes.Ldc_R4, 0f);
            Instruction done = Instruction.Create(OpCodes.Stloc, rowDepth);
            Instruction brDone = Instruction.Create(OpCodes.Br, done);

            var hoist = new List<Instruction>
            {
                Instruction.Create(OpCodes.Ldarg_S, sortOffset),
                Instruction.Create(OpCodes.Ldc_R4, 0f),
                Instruction.Create(OpCodes.Blt_Un, zero),
                Instruction.Create(OpCodes.Ldloc, rowLocal),
                Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)16),
                Instruction.Create(OpCodes.Ldarg_S, pixelZoom),
                Instruction.Create(OpCodes.Mul),
                Instruction.Create(OpCodes.Mul),
                Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)16),
                Instruction.Create(OpCodes.Ldarg_S, pixelZoom),
                Instruction.Create(OpCodes.Mul),
                Instruction.Create(OpCodes.Add),
                Instruction.Create(OpCodes.Conv_R4),
                Instruction.Create(OpCodes.Ldarg_S, sortOffset),
                Instruction.Create(OpCodes.Add),
                Instruction.Create(OpCodes.Ldc_R4, 10000f),
                Instruction.Create(OpCodes.Div),
                brDone,
                zero,
                done,
            };

            // live[hoistAfter] is the inner-loop init br; insert the hoist right before it.
            for (int k = 0; k < hoist.Count; k++)
            {
                live.Insert(hoistAfter + k, hoist[k]);
            }

            if (drawNormal.Body.MaxStackSize < 6)
            {
                drawNormal.Body.MaxStackSize = 6;
            }
        });

        detail = "Layer.DrawNormal: the per-tile layerDepth computation (j * 16 * pixelZoom + 16 * pixelZoom + sort_offset) / 10000f and its sort_offset >= 0 branch are hoisted out of the inner tile loop and computed once per row (new float local rowDepth); each drawn tile loads the precomputed depth instead of repeating the integer multiplies, branch and float division.";
        return true;
    }

    private static bool IsLdarg(Instruction instruction, ParameterDefinition parameter)
    {
        switch (instruction.OpCode.Code)
        {
            case Code.Ldarg_0:
                return parameter.Index == 0;
            case Code.Ldarg_1:
                return parameter.Index == 1;
            case Code.Ldarg_2:
                return parameter.Index == 2;
            case Code.Ldarg_3:
                return parameter.Index == 3;
            case Code.Ldarg:
            case Code.Ldarg_S:
                return ReferenceEquals(instruction.Operand, parameter);
            default:
                return false;
        }
    }

    private static bool IsAnyLdloc(Instruction instruction) =>
        instruction.OpCode.Code is Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3;

    private static bool IsLdloc(Instruction instruction, out VariableDefinition variable)
    {
        if (instruction.OpCode.Code is Code.Ldloc or Code.Ldloc_S && instruction.Operand is VariableDefinition local)
        {
            variable = local;
            return true;
        }

        variable = null!;
        return false;
    }

    private static bool IsStloc(Instruction instruction, out VariableDefinition variable)
    {
        if (instruction.OpCode.Code is Code.Stloc or Code.Stloc_S && instruction.Operand is VariableDefinition local)
        {
            variable = local;
            return true;
        }

        variable = null!;
        return false;
    }

    /// <summary>
    /// Gets whether <c>XnaDisplayDevice</c> carries the complete xtile-draw-cache shape: all cache fields, all
    /// lazy-loading/eviction helper methods with the expected signatures, a DrawTile body that uses the cache
    /// fields, and a lazy LoadTileSheet that no longer calls ContentManager.Load. Used for idempotency and by the
    /// main-assembly content-cache gate so a legacy/partial marker is never trusted as "already patched".
    /// </summary>
    internal static bool HasCompletePatchShape(TypeDefinition device)
    {
        bool hasLastTileSheet = device.Fields.Any(field => field.Name == LastTileSheetFieldName && field.FieldType.FullName == TileSheetTypeName);
        bool hasLastTexture = device.Fields.Any(field => field.Name == LastTextureFieldName && field.FieldType.FullName == TextureTypeName);
        bool hasFailed = device.Fields.Any(field => field.Name == FailedTileSheetsFieldName);
        if (!hasLastTileSheet || !hasLastTexture || !hasFailed)
        {
            return false;
        }

        bool hasLoadTileSheetTexture = device.Methods.Any(method => method.Name == LoadTileSheetTextureMethodName
            && method.HasBody
            && !method.IsStatic
            && method.Parameters.Count == 1
            && method.Parameters[0].ParameterType.FullName == TileSheetParameterType
            && method.ReturnType.FullName == TextureTypeName);
        bool hasTryLoadTexture = device.Methods.Any(method => method.Name == TryLoadTextureMethodName
            && method.HasBody
            && !method.IsStatic
            && method.Parameters.Count == 1
            && method.Parameters[0].ParameterType.FullName == "System.String"
            && method.ReturnType.FullName == TextureTypeName);
        bool hasGetSeasonalAlternative = device.Methods.Any(method => method.Name == GetSeasonalAlternativeMethodName
            && method.HasBody
            && method.IsStatic
            && method.Parameters.Count == 2
            && method.Parameters[0].ParameterType.FullName == "System.String"
            && method.Parameters[1].ParameterType.FullName == "System.Int32"
            && method.ReturnType.FullName == "System.String");
        bool hasPreloadTileSheets = device.Methods.Any(method => method.Name == PreloadTileSheetsMethodName
            && method.HasBody
            && method.IsPublic
            && !method.IsStatic
            && method.Parameters.Count == 1
            && method.Parameters[0].ParameterType.FullName == MapTypeName
            && method.ReturnType.MetadataType == MetadataType.Void);
        bool hasGetLoadedTileSheets = device.Methods.Any(method => method.Name == GetLoadedTileSheetsMethodName
            && method.HasBody
            && method.IsPublic
            && !method.IsStatic
            && method.Parameters.Count == 0
            && method.ReturnType is ArrayType array && array.ElementType.FullName == TileSheetTypeName);
        if (!hasLoadTileSheetTexture || !hasTryLoadTexture || !hasGetSeasonalAlternative || !hasPreloadTileSheets || !hasGetLoadedTileSheets)
        {
            return false;
        }

        MethodDefinition? drawTile = device.Methods.FirstOrDefault(method => method.Name == "DrawTile" && method.HasBody && method.Parameters.Count == 3);
        bool drawUsesCache = drawTile is not null
            && drawTile.Body.Instructions.Any(instruction => instruction.Operand is FieldReference field
                && field.DeclaringType.FullName == DeviceTypeName
                && field.Name is LastTileSheetFieldName or LastTextureFieldName);
        if (!drawUsesCache)
        {
            return false;
        }

        MethodDefinition? loadTileSheet = device.Methods.FirstOrDefault(method => method.Name == "LoadTileSheet" && method.HasBody && method.Parameters.Count == 1);
        bool loadIsLazy = loadTileSheet is not null
            && !loadTileSheet.Body.Instructions.Any(instruction => instruction.Operand is MethodReference called
                && called.DeclaringType.FullName == ContentManagerTypeName
                && called.Name == "Load");
        return loadIsLazy;
    }

    private static bool HasAnyPatchMarker(TypeDefinition device)
    {
        bool fieldMarker = device.Fields.Any(field => field.Name is LastTileSheetFieldName or LastTextureFieldName or FailedTileSheetsFieldName);
        bool methodMarker = device.Methods.Any(method => method.Name is LoadTileSheetTextureMethodName or TryLoadTextureMethodName or GetSeasonalAlternativeMethodName or PreloadTileSheetsMethodName or GetLoadedTileSheetsMethodName);
        return fieldMarker || methodMarker;
    }
}
