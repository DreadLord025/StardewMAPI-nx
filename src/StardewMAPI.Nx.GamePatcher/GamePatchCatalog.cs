namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Stable identifiers of the built-in game patch passes.</summary>
public static class GamePatchCatalog
{
    /// <summary>Simple name of the Newtonsoft.Json assembly targeted by <see cref="DisableNewtonsoftDynamicDelegatesId"/>.</summary>
    public const string NewtonsoftJsonAssemblyName = "Newtonsoft.Json";

    /// <summary>Disables <c>LocalMultiplayer.Initialize</c> dynamic-code generation at startup.</summary>
    public const string DisableLocalMultiplayerInitId = "disable-local-multiplayer-init";

    /// <summary>Removes the <c>Force.DeepCloner</c> call from <c>GameRunner.SetInstanceDefaults</c>.</summary>
    public const string DisableDeepClonerId = "disable-deepcloner";

    /// <summary>Makes <c>KeyboardInput.Initialize</c> (Imm32/user32 hook) a no-op.</summary>
    public const string DisableKeyboardDispatcherId = "disable-keyboard-dispatcher";

    /// <summary>Removes <c>Process.Kill()</c> from the <c>GameRunner</c> exit handler.</summary>
    public const string DisableProcessKillId = "disable-process-kill";

    /// <summary>Makes <c>Program.get_sdk</c> construct <c>NullSDKHelper</c> instead of <c>SteamHelper</c>.</summary>
    public const string StubSdkId = "stub-sdk";

    /// <summary>Makes <c>DesktopClipboard.GetText/SetText</c> no-ops without SdlClipboard/TextCopy calls.</summary>
    public const string DisableClipboardId = "disable-clipboard";

    /// <summary>Shifts <c>Utility.controllerMapSourceRect</c> to the Switch glyph band (+576 px).</summary>
    public const string SwitchControllerGlyphsId = "switch-controller-glyphs";

    /// <summary>Makes <c>Game1.takeMapScreenshot</c> return <see langword="null"/> without SkiaSharp.</summary>
    public const string NoopScreenshotId = "noop-screenshot";

    /// <summary>Switches <c>Program.defaultCompression</c> to <c>NullNetCompression</c> and stubs LZ4/LWJGL native compression.</summary>
    public const string DisableLz4CompressionId = "disable-lz4-compression";

    /// <summary>Forces Newtonsoft.Json to use late-bound reflection delegates instead of compiled expressions or dynamic methods.</summary>
    public const string DisableNewtonsoftDynamicDelegatesId = "disable-newtonsoft-dynamic-delegates";

    /// <summary>Adds <c>ShouldSerializeparentSheetIndex()</c> overrides to concrete <c>Item</c>-derived types so the .NET 9 reflection XML writer does not throw when saving items.</summary>
    public const string AddItemShouldSerializeOverridesId = "add-item-should-serialize-overrides";

    /// <summary>Simple assembly name of the generated content-reader registration assembly.</summary>
    public const string ContentReadersAssemblyName = "ContentReaders";

    /// <summary>Full type name of the generated registration class inside <see cref="ContentReadersAssemblyName"/>.</summary>
    public const string ContentReaderRegistrationTypeName = "StardewMAPI.Nx.ContentReaders.ContentReaderRegistration";

    /// <summary>Calls <c>ContentReaderRegistration.Register()</c> in <c>StardewValley.Game1..ctor()</c> so baked XNB readers are registered before content loads.</summary>
    public const string RegisterBakedContentReadersId = "register-baked-content-readers";

    /// <summary>Loads game Content from the NSP Program NCA RomFS (<c>romfs:/Content</c>) when the launcher reports RomFS Content, keeping SD fallback otherwise.</summary>
    public const string NspContentRootId = "nsp-content-root";

    /// <summary>Default NSP content root embedded by <see cref="NspContentRootId"/> when the launcher sets <see cref="NspContentRootEnvVar"/>.</summary>
    public const string DefaultNspContentRoot = "romfs:/Content";

    /// <summary>Environment variable the launcher sets to the RomFS content root when <c>romfs:/Content/ContentHashes.json</c> exists.</summary>
    public const string NspContentRootEnvVar = "STARDEWMAPI_NX_CONTENT_ROOT";

    /// <summary>SD-card content root returned by the patched <c>LocalizedContentManager.GetContentRoot()</c> (the launcher mirrors <c>ContentHashes.json</c> there).</summary>
    public const string SdContentRoot = "/switch/StardewMAPI-nx/Content";

    /// <summary>Simple name of the no-JIT SMAPI engine assembly targeted by <see cref="UseManagedModContentImagesId"/>.</summary>
    public const string StardewModdingApiAssemblyName = "StardewModdingAPI";

    /// <summary>Simple assembly name of the managed PNG decode helper used by <see cref="UseManagedModContentImagesId"/>.</summary>
    public const string ModContentImagesAssemblyName = "StardewMAPI.Nx.ModContent";

    /// <summary>Full type name of the managed image helper class inside <see cref="ModContentImagesAssemblyName"/>.</summary>
    public const string ModContentImagesTypeName = "StardewMAPI.Nx.ModContent.ModContentImages";

    /// <summary>Replaces <c>ModContentManager.LoadRawImageData</c>'s SkiaSharp decode with the managed <c>ModContentImages</c> helper.</summary>
    public const string UseManagedModContentImagesId = "use-managed-mod-content-images";

    /// <summary>Opt-in pass on no-JIT <c>StardewModdingAPI.dll</c>: probes map tilesheet existence with <c>DoesAssetExist</c> instead of loading the texture.</summary>
    public const string SmapiLazyTilesheetProbeId = "smapi-lazy-tilesheet-probe";

    /// <summary>Full type name of the tilesheet-probe switch helper inside <see cref="ModContentImagesAssemblyName"/>.</summary>
    public const string TilesheetLookupTypeName = "StardewMAPI.Nx.ModContent.TilesheetLookup";

    /// <summary>Method on <see cref="TilesheetLookupTypeName"/> returning whether the lazy tilesheet existence probe is enabled.</summary>
    public const string TilesheetLookupMethodName = "LazyExistsEnabled";

    /// <summary>Compresses the main save file (<c>SaveGame.getSaveEnumerator</c>) with the game's own <c>Ionic.Zlib.ZlibStream.CompressBuffer</c> (official Switch save format); opt-in.</summary>
    public const string CompressSavesZlibId = "compress-saves-zlib";

    /// <summary>Simple name of the generated typed-JSON save serializer helper assembly.</summary>
    public const string SaveSerializationAssemblyName = "SaveSerialization";

    /// <summary>Assembly version of the generated <c>SaveSerialization.dll</c> (generated csproj Version 0.1.0).</summary>
    public const string SaveSerializationAssemblyVersion = "0.1.0.0";

    /// <summary>Full type name of the container codec inside <see cref="SaveSerializationAssemblyName"/>.</summary>
    public const string SaveCodecTypeName = "StardewMAPI.Nx.SaveSerialization.SaveJsonCodec";

    /// <summary>Writes/reads the main save file with the generated typed JSON serializer (<c>SJ01</c> + zlib container); opt-in, mutually exclusive with <see cref="CompressSavesZlibId"/>.</summary>
    public const string JsonSavesId = "json-saves";

    /// <summary>Diagnostic: logs save/load phase timings (<c>save-timing: &lt;label&gt; t=&lt;ms&gt;ms</c>) to stdout (launcher log); opt-in.</summary>
    public const string SaveTimingId = "save-timing";

    /// <summary>Diagnostic: logs per-frame CPU section timings + frame gap + GC counts (<c>fps-profile: frames=.. avg=..us gap=..us update=..us draw=..us ... runner.upd=..us runner.draw=..us gc=../../.. allocDelta=..kB updCalls=..</c> and <c>fps-profile-max: frame=..us gap=..us ... gcDelta=../../..</c>; <c>gap</c> is the time from the end of Game1.Draw to the next Game1.Update entry) to stdout (launcher log); opt-in.</summary>
    public const string FpsProfileId = "fps-profile";

    /// <summary>Library name of the launcher's direct P/Invoke symbols (resolved at link time from the launcher objects, like <c>stmapi_thread_pin</c>).</summary>
    public const string LauncherNativeLibraryName = "mgruntime";

    /// <summary>Launcher entry point (<c>src/native/switch_osk.c</c>) that shows the Switch system keyboard (libnx <c>swkbdShow</c>) and blocks until OK/Cancel.</summary>
    public const string ShowKeyboardEntryPoint = "stmapi_show_keyboard";

    /// <summary>Shows the Nintendo Switch system keyboard (libnx <c>swkbd</c>) for text input fields by hooking <c>Game1.showTextEntry(TextBox)</c> to <c>StardewMAPI.Nx.Diagnostics.OskBridge.Show(TextBox)</c>; falls back to the in-game keyboard when the native call is unavailable; opt-in.</summary>
    public const string SwitchOskId = "switch-osk";
    /// <summary>Simple name of the xTile map renderer assembly targeted by <see cref="XtileDrawCacheId"/>.</summary>
    public const string XtileAssemblyName = "xTile";

    /// <summary>Caches the per-tile TileSheet-&gt;Texture2D lookup in <c>xTile.Display.XnaDisplayDevice.DrawTile</c> (reads TileSheet/TileIndex once; cache cleared by LoadTileSheet/DisposeTileSheet) and makes tilesheet loading lazy (LoadTileSheet no longer calls ContentManager.Load; DrawTile loads on demand; adds PreloadTileSheets/GetLoadedTileSheets helpers).</summary>
    public const string XtileDrawCacheId = "xtile-draw-cache";

    /// <summary>Hooks <c>Game1.Draw</c> to <c>StardewMAPI.Nx.ModContent.ContentCacheTuning.Tick</c> (tilesheet eviction on map changes + pressure/release-triggered idle texture eviction from the content cache).</summary>
    public const string ContentCacheId = "content-cache";

    /// <summary>Full type name of the content-cache hook helper added to Stardew Valley.dll by <see cref="ContentCacheId"/>.</summary>
    public const string ContentCacheHookTypeName = "StardewMAPI.Nx.Diagnostics.ContentCacheHook";

    /// <summary>Full type name of the runtime content-cache tuning helper in <c>StardewMAPI.Nx.ModContent</c>.</summary>
    public const string ContentCacheTuningTypeName = "StardewMAPI.Nx.ModContent.ContentCacheTuning";

    /// <summary>Time-slices non-current-location NPC updates, including walkers and monsters (wraps Character.update in GameLocation.updateCharacters with StardewMAPI.Nx.Diagnostics.NpcUpdateLod; scaled elapsed time + temporarily scaled Character.speed; kill switches STARDEWMAPI_NPC_LOD=0, STARDEWMAPI_NPC_LOD_MOVING=0).</summary>
    public const string NpcUpdateLodId = "npc-update-lod";

    /// <summary>Shows an in-game loading status screen by calling <c>StardewMAPI.Nx.ModContent.LoadingScreen.Show</c> at the entry of Game1.LoadContent()/loadForNewGame(bool).</summary>
    public const string LoadingScreenId = "loading-screen";

    /// <summary>Opt-in generic conduit for mod assemblies: rewrites runtime <c>DynamicMethod</c>/<c>ILGenerator</c> and <c>Expression.Compile()</c> to the AOT-safe <c>StardewMAPI.Nx.JitShim</c> interpreter.</summary>
    public const string AotJitShimId = "aot-jit-shim";
}
