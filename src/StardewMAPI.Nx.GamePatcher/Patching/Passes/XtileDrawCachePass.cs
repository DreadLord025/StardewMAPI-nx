using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 20 (target assembly <c>xTile</c>): caches the per-tile Texture2D lookup in
/// <c>xTile.Display.XnaDisplayDevice.DrawTile</c> so drawing a tile no longer evaluates the
/// <c>Tile.TileSheet</c> / <c>Tile.TileIndex</c> getters three to five times and hashes the tile sheet
/// into <c>Dictionary&lt;TileSheet, Texture2D&gt;.TryGetValue</c> on every tile.
/// <para>
/// Original <c>DrawTile(Tile tile, Location location, float layerDepth)</c>:
/// </para>
/// <code>
/// if (tile != null) {
///     Rectangle r = tile.TileSheet.GetTileImageBounds(tile.TileIndex);          // 1 read of each getter
///     if (!m_tileSheetTextures.TryGetValue(tile.TileSheet, out var tex)) {      // 2nd read of TileSheet
///         LoadTileSheet(tile.TileSheet);                                        // 3rd
///         tex = m_tileSheetTextures[tile.TileSheet];                            // 4th
///     }
///     if (!tex.IsDisposed) { ... m_tilePosition / m_sourceRectangle ...; DrawImpl(tile, location, layerDepth, tex); }
/// }
/// </code>
/// <para>
/// Patched:
/// </para>
/// <code>
/// if (tile != null) {
///     TileSheet sheet = tile.TileSheet;   // read once
///     int tileIndex = tile.TileIndex;     // read once
///     Texture2D tex;
///     if (sheet == _lastTileSheet) {      // reference compare, no hash/Equals/virtual calls
///         tex = _lastTexture;
///     } else {
///         if (!m_tileSheetTextures.TryGetValue(sheet, out tex)) {
///             LoadTileSheet(sheet);
///             tex = m_tileSheetTextures[sheet];
///         }
///         _lastTileSheet = sheet;
///         _lastTexture = tex;
///     }
///     if (!tex.IsDisposed) {
///         Rectangle r = sheet.GetTileImageBounds(tileIndex);
///         ... same m_tilePosition / m_sourceRectangle stores ...
///         DrawImpl(tile, location, layerDepth, tex);
///     }
/// }
/// </code>
/// <para>
/// <c>LoadTileSheet(TileSheet)</c> and <c>DisposeTileSheet(TileSheet)</c> clear the cache
/// (<c>_lastTileSheet = null</c>) as their first statement, so a reloaded or re-registered sheet
/// texture is picked up on the next draw. Both fields are private on <c>XnaDisplayDevice</c>
/// (<c>_lastTileSheet</c> of type <c>TileSheet</c>, <c>_lastTexture</c> of type <c>Texture2D</c>).
/// The public/virtual surface, the DrawImpl call (same arguments, same order), the source rectangle,
/// the tile position, the IsDisposed check and the exception behavior are unchanged; animated tiles
/// still advance one frame per DrawTile call because TileSheet/TileIndex are read exactly once per call.
/// </para>
/// </summary>
internal sealed class XtileDrawCachePass : IGamePatchPass
{
    internal const string DeviceTypeName = "xTile.Display.XnaDisplayDevice";
    internal const string LastTileSheetFieldName = "_lastTileSheet";
    internal const string LastTextureFieldName = "_lastTexture";
    private const string TileSheetParameterType = "xTile.Tiles.TileSheet";
    private const string TextureTypeName = "Microsoft.Xna.Framework.Graphics.Texture2D";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.XtileDrawCacheId,
        "Cache xTile per-tile tile-sheet lookup",
        "Rewrites xTile.Display.XnaDisplayDevice.DrawTile to read Tile.TileSheet and Tile.TileIndex once per tile (instead of 3-5 getter calls, each of which does animation-frame arithmetic on animated tiles), cache the last TileSheet->Texture2D lookup in two new private fields (_lastTileSheet/_lastTexture) so repeated tiles of the same sheet skip the Dictionary<TileSheet,Texture2D> hash/Equals/virtual get_Equals in TryGetValue, and compares reference equality with the cached sheet first; LoadTileSheet and DisposeTileSheet clear the cache. Bounds, source rectangle, position, IsDisposed check, LoadTileSheet-on-miss and the virtual DrawImpl call are preserved.",
        "xTile.dll: xTile.Display.XnaDisplayDevice.DrawTile(Tile, Location, Single); LoadTileSheet(TileSheet); DisposeTileSheet(TileSheet)",
        GamePatchRisk.Low,
        "Behaviour-preserving cache: the only observable differences are that Tile.TileSheet/Tile.TileIndex getters are called once per DrawTile (was 3-5 times; animated-tile frame math was previously evaluated redundantly, with the same result because the frame depends only on TileSheet.ElapsedTime, which does not change inside DrawTile unless a custom Tile/DisplayDevice subclass mutates it) and that the last Texture2D is kept in a field until the next cache miss (a second field reference, not a new object). Requires the xTile 1.0.0.0 shape shipped with Stardew Valley 1.6.15; other shapes are reported Unsupported. The xTile pass lives in the xTile target slot (--pass xtile-draw-cache can also patch a single xTile.dll).",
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

        if (device.Fields.Any(field => field.Name == LastTileSheetFieldName))
        {
            return execution.Skipped($"Already patched: '{DeviceTypeName}' already has the '{LastTileSheetFieldName}' cache field.");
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
        MethodReference? getTileSheet = FindCall(original, "get_TileSheet");
        MethodReference? getTileIndex = FindCall(original, "get_TileIndex");
        MethodReference? getTileImageBounds = FindCall(original, "GetTileImageBounds");
        MethodReference? tryGetValue = FindCall(original, "TryGetValue");
        MethodReference? getItem = FindCall(original, "get_Item");
        MethodReference? getIsDisposed = FindCall(original, "get_IsDisposed");
        FieldReference? dictionary = original
            .Select(static instruction => instruction.Operand)
            .OfType<FieldReference>()
            .FirstOrDefault(static field => field.Name == "m_tileSheetTextures" && field.FieldType.IsGenericInstance);

        if (getTileSheet is null || getTileIndex is null || getTileImageBounds is null || tryGetValue is null || getItem is null || getIsDisposed is null || dictionary is null)
        {
            return execution.Unsupported("XnaDisplayDevice.DrawTile does not have the expected xTile 1.0.0.0 shape (tile getters, GetTileImageBounds, m_tileSheetTextures.TryGetValue/get_Item, GraphicsResource.IsDisposed); refusing to patch.");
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

        // New private fields must be attached to the type before the emitted IL is formatted/verified
        // (IlFormatting resolves FieldDefinition.DeclaringType).
        TypeReference tileSheetType = getTileSheet.ReturnType;
        TypeReference textureType = textureVariable.VariableType;
        var lastTileSheetField = new FieldDefinition(LastTileSheetFieldName, FieldAttributes.Private, tileSheetType);
        var lastTextureField = new FieldDefinition(LastTextureFieldName, FieldAttributes.Private, textureType);
        device.Fields.Add(lastTileSheetField);
        device.Fields.Add(lastTextureField);

        var tileSheetVariable = new VariableDefinition(tileSheetType);
        var tileIndexVariable = new VariableDefinition(module.TypeSystem.Int32);
        drawTile.Body.Variables.Add(tileSheetVariable);
        drawTile.Body.Variables.Add(tileIndexVariable);

        execution.CommitEdit(drawTile, "read TileSheet/TileIndex once and cache the last TileSheet->Texture2D lookup (cleared by LoadTileSheet/DisposeTileSheet)", editor =>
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

            // lookup: if (!m_tileSheetTextures.TryGetValue(sheet, out tex)) { LoadTileSheet(sheet); tex = m_tileSheetTextures[sheet]; }
            live.Add(lookup);
            Emit(OpCodes.Ldfld, dictionary);
            Emit(OpCodes.Ldloc, tileSheetVariable);
            Emit(OpCodes.Ldloca, textureVariable);
            Emit(OpCodes.Callvirt, tryGetValue);
            Emit(OpCodes.Brtrue, cacheStore);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldloc, tileSheetVariable);
            Emit(OpCodes.Call, loadTileSheet);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldfld, dictionary);
            Emit(OpCodes.Ldloc, tileSheetVariable);
            Emit(OpCodes.Callvirt, getItem);
            Emit(OpCodes.Stloc, textureVariable);

            // cacheStore: _lastTileSheet = sheet; _lastTexture = tex;
            live.Add(cacheStore);
            Emit(OpCodes.Ldloc, tileSheetVariable);
            Emit(OpCodes.Stfld, lastTileSheetField);
            Emit(OpCodes.Ldarg_0);
            Emit(OpCodes.Ldloc, textureVariable);
            Emit(OpCodes.Stfld, lastTextureField);

            // afterLookup: if (!tex.IsDisposed) { bounds = sheet.GetTileImageBounds(tileIndex); ...original stores + DrawImpl... }
            live.Add(afterLookup);
            Emit(OpCodes.Callvirt, getIsDisposed);
            Emit(OpCodes.Brtrue, exit);
            Emit(OpCodes.Ldloc, tileSheetVariable);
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

        string clearEdit = $"clear the {LastTextureFieldName} cache ({LastTileSheetFieldName} = null) on entry";
        execution.CommitEdit(loadTileSheet, clearEdit, editor => InsertCacheClear(loadTileSheet, lastTileSheetField));
        execution.CommitEdit(disposeTileSheet, clearEdit, editor => InsertCacheClear(disposeTileSheet, lastTileSheetField));

        execution.AddDetail(
            $"DrawTile: TileSheet/TileIndex are read once per call; repeated draws of the same TileSheet take a reference-equality fast path (sheet == {LastTileSheetFieldName}) and reuse {LastTextureFieldName} instead of Dictionary<TileSheet,Texture2D>.TryGetValue; a cache miss still calls LoadTileSheet(sheet) and looks the texture up if absent. LoadTileSheet and DisposeTileSheet set {LastTileSheetFieldName} = null first so a reloaded/removed sheet texture is never served stale.");
        return execution.Applied(
            $"Rewrote '{DeviceTypeName}.DrawTile' to read TileSheet/TileIndex once per tile and cache the last TileSheet->Texture2D lookup (fields {LastTileSheetFieldName}/{LastTextureFieldName}); LoadTileSheet/DisposeTileSheet clear the cache.");
    }

    private static MethodDefinition? FindSingleMethod(TypeDefinition type, string name, Func<Mono.Collections.Generic.Collection<ParameterDefinition>, bool> predicate) =>
        type.Methods.FirstOrDefault(method => method.Name == name && method.HasBody && predicate(method.Parameters));

    private static MethodReference? FindCall(List<Instruction> instructions, string name) =>
        instructions
            .Select(static instruction => instruction.Operand)
            .OfType<MethodReference>()
            .FirstOrDefault(method => method.Name == name);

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
}
