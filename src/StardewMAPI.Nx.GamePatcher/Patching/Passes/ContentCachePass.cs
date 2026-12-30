using System.Collections.ObjectModel;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass (main game assembly): hooks the generic content-cache tuning helper into <c>Game1.Draw(GameTime)</c>.
/// <para>
/// Adds the small static helper type <c>StardewMAPI.Nx.Diagnostics.ContentCacheHook</c> with
/// <c>public static void Tick()</c>:
/// </para>
/// <code>
/// GameLocation location = Game1.currentLocation;
/// if (location == null) return;
/// StardewMAPI.Nx.ModContent.ContentCacheTuning.Tick(location.map, Game1.mapDisplayDevice, Game1.content, Game1.gameMode);
/// </code>
/// <para>
/// and inserts a call to it at the entry of <c>Game1.Draw(GameTime)</c>. Running at Draw entry (once per
/// frame, before any SpriteBatch/World rendering) means a location change made during the previous Update is
/// seen before the new location is drawn: <c>ContentCacheTuning.Tick</c> then drops the display device's
/// references to tilesheets of other maps, asks the patched xTile device to preload the current map's sheets
/// (<c>XnaDisplayDevice.PreloadTileSheets</c>, so the first draw is a plain cache hit) and, while the game
/// is in the playing mode, runs the memory-pressure or release-triggered idle texture sweep
/// (<c>ContentManager.SelectIdleAssets</c> + <c>ContentManager.EvictUnreferencedAssets</c>). The helper swallows
/// every exception, so the hook never changes
/// game behaviour; textures still referenced by game state, mods or the current map are never disposed.
/// </para>
/// <para>
/// No new assembly is shipped: <c>StardewMAPI.Nx.ModContent.dll</c> is already linked into the NRO for the
/// loading screen / managed PNG decoder helpers. Requires the rebuilt compat MonoGame
/// (<c>ContentEviction</c>, <c>ContentManager.SelectIdleAssets</c>/<c>EvictUnreferencedAssets</c>) and the patched xTile.dll
/// (<c>xtile-draw-cache</c> pass). Kill switch: <c>STARDEWMAPI_CONTENT_CACHE=0</c> in <c>aot_config.ini</c>
/// <c>[mono] env</c>.
/// </para>
/// </summary>
internal sealed class ContentCachePass : IModContentImagesPatchPass
{
    internal const string HelperNamespace = "StardewMAPI.Nx.Diagnostics";
    internal const string HelperTypeName = GamePatchCatalog.ContentCacheHookTypeName;
    internal const string TickMethodName = "Tick";
    internal const string HelperAssemblyName = "StardewMAPI.Nx.ModContent";
    internal const string TuningTypeName = GamePatchCatalog.ContentCacheTuningTypeName;
    internal const string TuningMethodName = "Tick";
    private const string Game1TypeName = "StardewValley.Game1";
    private const string GameTimeTypeName = "Microsoft.Xna.Framework.GameTime";
    private const string ContentManagerTypeName = "Microsoft.Xna.Framework.Content.ContentManager";
    private const string MonoGameAssemblyName = "MonoGame.Framework";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.ContentCacheId,
        "Content cache tuning hook (lazy tilesheet eviction + idle texture eviction)",
        "Adds the helper type StardewMAPI.Nx.Diagnostics.ContentCacheHook (public static void Tick()) to Stardew Valley.dll and calls it at the entry of Game1.Draw(GameTime). Tick() reads Game1.currentLocation, returns when it is null, and calls StardewMAPI.Nx.ModContent.ContentCacheTuning.Tick(location.map, Game1.mapDisplayDevice, Game1.content, (int)Game1.gameMode). ContentCacheTuning drains the deferred main-thread texture finalizer queue every frame, and when the current location's map changes it drops the patched xTile display device's references to tilesheets of every other map, remembers their asset names and preloads the current map's sheets (XnaDisplayDevice.PreloadTileSheets). While gameMode is the playing mode it periodically (cooldown + exponential backoff) runs ContentManager.SelectIdleAssets(typeof(Texture2D), current-map tilesheet names, released names, ...) and ContentManager.EvictUnreferencedAssets(candidates, typeof(Texture2D)) when newlib heap pressure (launcher probe mgruntime::stmapi_mem_newlib_used_mb/_total_mb, default threshold 78%) or the number of released sheets is high: candidate textures are removed from the content cache and tested through a weak reference after a GC; textures still referenced by game state, mods or the current map are restored untouched, unreferenced ones stay removed and reload through the normal SMAPI/Content Patcher pipeline on the next load. Generic: no mod names, no game logic changes, every failure is swallowed. Knobs in aot_config.ini [mono] env: STARDEWMAPI_CONTENT_CACHE=0 (kill switch), STARDEWMAPI_CONTENT_CACHE_PCT, STARDEWMAPI_CONTENT_CACHE_MAX, STARDEWMAPI_CONTENT_CACHE_RELEASE, STARDEWMAPI_CONTENT_CACHE_INTERVAL_MS, STARDEWMAPI_CONTENT_CACHE_LOG=0 (log lines content-cache: ...).",
        "StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime); adds StardewMAPI.Nx.Diagnostics.ContentCacheHook (Tick) using StardewValley.Game1.currentLocation/get_currentLocation, StardewValley.GameLocation.map, Game1.mapDisplayDevice, Game1.content, Game1.gameMode and StardewMAPI.Nx.ModContent.ContentCacheTuning.Tick",
        GamePatchRisk.Low,
        "Behaviour-preserving hook: the emitted helper only reads four Game1/GameLocation fields, calls the helper and returns; ContentCacheTuning.Tick wraps its whole body in try/catch, ContentEviction.Pump disposes finalized textures on the main thread, and the idle sweep never disposes a texture that survived the weak-reference test (external strong reference from game state, a mod, the current map or a stack local restores the cache entry unchanged). Requires native xTile.dll patched by the xtile-draw-cache pass (XnaDisplayDevice.GetLoadedTileSheets/DisposeTileSheet/PreloadTileSheets), the compat MonoGame.Framework.dll with ContentEviction/ContentManager.SelectIdleAssets/EvictUnreferencedAssets, and the rebuilt StardewMAPI.Nx.ModContent.dll (ContentCacheTuning) staged next to the other mod-extras assemblies; the launcher must export stmapi_mem_newlib_used_mb/stmapi_mem_newlib_total_mb in main.c (when the P/Invoke is missing, e.g. desktop/emulator, the pressure probe is disabled and sweeps only run on the release-count trigger). The cache-miss reload path is SMAPI's normal LoadExact pipeline (Content Patcher loaders/editors run again). Assets referenced by game objects or mods cannot be freed by design; only unreferenced Texture2D cache entries are evicted. Kill switch: STARDEWMAPI_CONTENT_CACHE=0.",
        null);

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;

        if (module.GetType(HelperTypeName) is not null)
        {
            return execution.Skipped($"Already patched: '{HelperTypeName}' is already present in this assembly.");
        }

        ModContentImagesReference? reference = execution.ModContentImages;
        if (reference is null)
        {
            return execution.Unsupported(
                $"Pass '{Definition.Id}' requires --mod-content-images <StardewMAPI.Nx.ModContent.dll> so the helper reference uses the real assembly version and its ContentCacheTuning.Tick signature can be validated; refusing to emit an unchecked reference.");
        }

        if (!execution.XtileDrawCachePatched)
        {
            return execution.Unsupported(
                $"Pass '{Definition.Id}' requires the paired xTile.dll to be patched by 'xtile-draw-cache' (XnaDisplayDevice.PreloadTileSheets/GetLoadedTileSheets helpers called by {TuningTypeName}.{TuningMethodName}); refusing to emit a hook whose xTile calls would fail at runtime.");
        }

        TypeDefinition? game1 = module.GetType(Game1TypeName);
        if (game1 is null)
        {
            return execution.Skipped($"Target type '{Game1TypeName}' was not found in this assembly.");
        }

        MethodDefinition? draw = game1.Methods.FirstOrDefault(method => method.Name == "Draw" && method.HasBody && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == GameTimeTypeName);
        MethodDefinition? getCurrentLocation = game1.Methods.FirstOrDefault(method => method.Name == "get_currentLocation" && method.IsStatic && method.HasBody && method.Parameters.Count == 0);
        FieldDefinition? mapDisplayDevice = game1.Fields.FirstOrDefault(field => field.Name == "mapDisplayDevice" && field.IsStatic);
        FieldDefinition? content = game1.Fields.FirstOrDefault(field => field.Name == "content" && field.IsStatic);
        MethodDefinition? getGameMode = game1.Methods.FirstOrDefault(method => method.Name == "get_gameMode" && method.IsStatic && method.HasBody && method.Parameters.Count == 0);
        if (draw is null || getCurrentLocation is null || mapDisplayDevice is null || content is null || getGameMode is null)
        {
            return execution.Unsupported(
                $"Expected '{Game1TypeName}.Draw(GameTime)', static 'get_currentLocation()', static fields 'mapDisplayDevice'/'content' and static 'get_gameMode()' with IL bodies; refusing to patch.");
        }

        TypeDefinition? locationType = getCurrentLocation.ReturnType.Resolve();
        FieldDefinition? mapField = locationType?.Fields.FirstOrDefault(field => field.Name == "map" && !field.IsStatic);
        if (locationType is null || mapField is null)
        {
            return execution.Unsupported(
                $"Expected '{getCurrentLocation.ReturnType.FullName}.map' instance field; refusing to patch.");
        }

        TypeReference? contentManagerType = module.GetTypeReferences().FirstOrDefault(reference => reference.FullName == ContentManagerTypeName);
        contentManagerType ??= module.GetType(ContentManagerTypeName);
        contentManagerType ??= FindOrAddMonoGameType(module, "Microsoft.Xna.Framework.Content", "ContentManager");
        if (contentManagerType is null)
        {
            return execution.Unsupported($"Could not resolve/reference '{ContentManagerTypeName}'; refusing to patch.");
        }

        if (!HasContentCacheTuningTick(reference, mapField.FieldType, mapDisplayDevice.FieldType, out string tuningError))
        {
            return execution.Unsupported(tuningError);
        }

        AssemblyNameReference helperAssembly = FindOrAddAssemblyReference(module, reference.AssemblyName, reference.AssemblyVersion);
        var tuningType = new TypeReference("StardewMAPI.Nx.ModContent", "ContentCacheTuning", module, helperAssembly);
        var tuningTick = new MethodReference(TuningMethodName, module.TypeSystem.Void, tuningType)
        {
            HasThis = false,
            ExplicitThis = false,
        };
        tuningTick.Parameters.Add(new ParameterDefinition("currentMap", ParameterAttributes.None, mapField.FieldType));
        tuningTick.Parameters.Add(new ParameterDefinition("device", ParameterAttributes.None, mapDisplayDevice.FieldType));
        tuningTick.Parameters.Add(new ParameterDefinition("content", ParameterAttributes.None, contentManagerType));
        tuningTick.Parameters.Add(new ParameterDefinition("gameMode", ParameterAttributes.None, module.TypeSystem.Int32));

        // Game1.gameMode is a byte property; widen to int for the helper parameter.
        bool gameModeReturnsInt = getGameMode.ReturnType.FullName == module.TypeSystem.Int32.FullName;
        bool gameModeReturnsByte = getGameMode.ReturnType.FullName == module.TypeSystem.Byte.FullName;
        if (!gameModeReturnsInt && !gameModeReturnsByte)
        {
            return execution.Unsupported($"Unexpected '{Game1TypeName}.get_gameMode()' return type '{getGameMode.ReturnType.FullName}'; refusing to patch.");
        }

        // Helper type: public static class ContentCacheHook { public static void Tick() { ... } }
        var helperType = new TypeDefinition(HelperNamespace, "ContentCacheHook", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object);
        module.Types.Add(helperType);
        var tick = new MethodDefinition(TickMethodName, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Void);
        helperType.Methods.Add(tick);
        tick.Body = new MethodBody(tick) { InitLocals = true, MaxStackSize = 4 };
        var locationVariable = new VariableDefinition(locationType);
        tick.Body.Variables.Add(locationVariable);

        ILProcessor il = tick.Body.GetILProcessor();
        Instruction exit = Instruction.Create(OpCodes.Ret);
        il.Emit(OpCodes.Call, getCurrentLocation);
        il.Emit(OpCodes.Stloc, locationVariable);
        il.Emit(OpCodes.Ldloc, locationVariable);
        il.Emit(OpCodes.Brfalse, exit);
        il.Emit(OpCodes.Ldloc, locationVariable);
        il.Emit(OpCodes.Ldfld, mapField);
        il.Emit(OpCodes.Ldsfld, mapDisplayDevice);
        il.Emit(OpCodes.Ldsfld, content);
        il.Emit(OpCodes.Call, getGameMode);
        if (gameModeReturnsByte)
        {
            il.Emit(OpCodes.Conv_U1);
        }

        il.Emit(OpCodes.Call, tuningTick);
        il.Emit(OpCodes.Ret);
        il.Append(exit);

        execution.CommitEdit(draw, $"call {HelperTypeName}.{TickMethodName}() at the entry of Game1.Draw(GameTime)", editor =>
        {
            editor.Instructions.Insert(0, Instruction.Create(OpCodes.Call, tick));
            if (editor.Method.Body.MaxStackSize < 4)
            {
                editor.Method.Body.MaxStackSize = 4;
            }
        });

        execution.AddDetail($"Added '{HelperTypeName}.{TickMethodName}()': GameLocation location = Game1.currentLocation; if (location == null) return; {TuningTypeName}.{TuningMethodName}(location.map, Game1.mapDisplayDevice, Game1.content, (int)Game1.gameMode);");
        execution.AddDetail("ContentCacheTuning.Tick (StardewMAPI.Nx.ModContent): drains finalized-texture disposals on the main thread every frame; on a map change releases non-current tilesheets from the xTile display device and preloads the current map's sheets; in playing mode sweeps idle unreferenced Texture2D cache entries when newlib pressure/released-sheet count crosses the configured trigger. Kill switch STARDEWMAPI_CONTENT_CACHE=0.");
        return execution.Applied("Content cache tuning hook installed at the entry of Game1.Draw(GameTime) via StardewMAPI.Nx.Diagnostics.ContentCacheHook.Tick() -> StardewMAPI.Nx.ModContent.ContentCacheTuning.Tick(...).");
    }

    private static bool HasContentCacheTuningTick(ModContentImagesReference reference, TypeReference mapType, TypeReference deviceType, out string error)
    {
        error = "";
        try
        {
            using AssemblyDefinition helper = AssemblyReader.Read(reference.AssemblyPath);
            if (!string.Equals(helper.Name.Name, HelperAssemblyName, StringComparison.Ordinal))
            {
                error = $"ModContent assembly '{reference.AssemblyPath}' contains assembly '{helper.Name.Name}' but '{HelperAssemblyName}' was expected; refusing to patch.";
                return false;
            }

            TypeDefinition? tuning = helper.MainModule.GetType(TuningTypeName);
            MethodDefinition? tick = tuning is null
                ? null
                : tuning.Methods.FirstOrDefault(static method => method.Name == TuningMethodName
                    && method.IsStatic
                    && method.IsPublic
                    && !method.HasGenericParameters
                    && method.Parameters.Count == 4
                    && method.ReturnType.FullName == "System.Void");
            if (tick is null)
            {
                error = $"ModContent assembly '{reference.AssemblyPath}' does not contain public static void {TuningTypeName}.{TuningMethodName}({mapType.FullName}, {deviceType.FullName}, {ContentManagerTypeName}, System.Int32); refusing to patch.";
                return false;
            }

            string expected0 = mapType.FullName;
            string expected1 = deviceType.FullName;
            string actual0 = tick.Parameters[0].ParameterType.FullName;
            string actual1 = tick.Parameters[1].ParameterType.FullName;
            string actual2 = tick.Parameters[2].ParameterType.FullName;
            string actual3 = tick.Parameters[3].ParameterType.FullName;
            if (actual0 != expected0 || actual1 != expected1 || actual2 != ContentManagerTypeName || actual3 != "System.Int32")
            {
                error = $"ModContent assembly '{reference.AssemblyPath}' has {TuningTypeName}.{TuningMethodName}({actual0}, {actual1}, {actual2}, {actual3}) but ({expected0}, {expected1}, {ContentManagerTypeName}, System.Int32) is required; refusing to patch.";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            error = $"Failed to read ModContent assembly '{reference.AssemblyPath}': {ex.Message}";
            return false;
        }
    }

    private static AssemblyNameReference FindOrAddAssemblyReference(ModuleDefinition module, string name, Version version)
    {
        AssemblyNameReference? existing = module.AssemblyReferences.FirstOrDefault(reference => reference.Name == name);
        if (existing is not null)
        {
            existing.Version = version;
            return existing;
        }

        var added = new AssemblyNameReference(name, version);
        module.AssemblyReferences.Add(added);
        return added;
    }

    private static TypeReference? FindOrAddMonoGameType(ModuleDefinition module, string ns, string name)
    {
        AssemblyNameReference? monoGame = module.AssemblyReferences.FirstOrDefault(reference => reference.Name == MonoGameAssemblyName);
        return monoGame is null ? null : new TypeReference(ns, name, module, monoGame);
    }
}
