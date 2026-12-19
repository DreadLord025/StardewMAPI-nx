namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Stable identifiers of the built-in game patch passes.</summary>
public static class GamePatchCatalog
{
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
}
