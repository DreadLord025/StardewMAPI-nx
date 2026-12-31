namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Options controlling which passes <see cref="GamePatcher.Apply"/> runs.</summary>
public sealed record GamePatcherApplyOptions
{
    /// <summary>Gets the pass identifiers to apply, in any order. <see langword="null"/> or an empty list applies every pass in catalog order.</summary>
    public IReadOnlyList<string>? PassIds { get; init; }

    /// <summary>
    /// Gets the path of a compiled <c>ContentReaders.dll</c> (assembly name <c>ContentReaders</c> with
    /// <c>StardewMAPI.Nx.ContentReaders.ContentReaderRegistration.Register()</c>). When supplied, the
    /// <c>register-baked-content-readers</c> pass is enabled and selected by default; without it the pass is not
    /// selected (explicitly requesting it is an error).
    /// </summary>
    public string? ContentReadersPath { get; init; }

    /// <summary>
    /// Gets the NSP content root (for example <c>romfs:/Content</c>). When supplied, the
    /// <c>nsp-content-root</c> pass is enabled and selected by default; the patched <c>GameRunner..ctor</c>
    /// uses this root when the launcher sets <c>STARDEWMAPI_NX_CONTENT_ROOT</c> and falls back to the SD
    /// layout (<c>Content</c> relative to the cwd <c>sdmc:/switch/StardewMAPI-nx</c>) otherwise. When explicitly selecting
    /// the pass without a value, <see cref="GamePatchCatalog.DefaultNspContentRoot"/> is used.
    /// </summary>
    public string? ContentRoot { get; init; }

    /// <summary>
    /// Gets the path of a compiled <c>StardewMAPI.Nx.ModContent.dll</c> (assembly name <c>StardewMAPI.Nx.ModContent</c> with
    /// <c>StardewMAPI.Nx.ModContent.ModContentImages.LoadRawImageData(FileInfo, out int, out int)</c>). When supplied, the
    /// <c>use-managed-mod-content-images</c> pass (target <c>StardewModdingAPI</c>) is enabled and selected by default;
    /// without it the pass is not selected (explicitly requesting it is an error).
    /// </summary>
    public string? ModContentImagesPath { get; init; }

    /// <summary>
    /// Gets optional directories searched by the Cecil assembly resolver when reading/writing target assemblies (in
    /// addition to the input assembly directory and the application directory). Needed when a target assembly such as
    /// <c>StardewModdingAPI.dll</c> has metadata constants whose types live in a game assembly (for example
    /// <c>MonoGame.Framework.dll</c>) that is not next to the input file.
    /// </summary>
    public IReadOnlyList<string>? ReferenceDirectories { get; init; }

    /// <summary>
    /// Gets a value indicating whether the opt-in <c>compress-saves-zlib</c> pass is included in the default pass set
    /// for <see cref="GamePatcher.Scan"/>, <see cref="GamePatcher.Apply"/> and the assembly-set variants. When
    /// <see langword="true"/> the pass runs in addition to every other applicable default pass; when
    /// <see langword="false"/> (the default) it runs only when <see cref="PassIds"/> lists
    /// <see cref="GamePatchCatalog.CompressSavesZlibId"/> explicitly.
    /// </summary>
    public bool ZlibSaves { get; init; }

    /// <summary>
    /// Gets a value indicating whether the opt-in <c>json-saves</c> pass is included in the default pass set for
    /// <see cref="GamePatcher.Scan"/>, <see cref="GamePatcher.Apply"/> and the assembly-set variants. The pass
    /// replaces the main-save XML serializer with the generated typed JSON serializer
    /// (<c>SaveSerialization.dll</c>: <c>SaveJsonCodec.Write/Deserialize</c>, <c>SJ01</c> + zlib container; legacy
    /// plain-XML and zlib-XML saves still load). Mutually exclusive with <see cref="ZlibSaves"/> (the JSON container
    /// compresses its own payload). The default is <see langword="false"/>.
    /// </summary>
    public bool JsonSaves { get; init; }

    /// <summary>
    /// Gets a value indicating whether the opt-in diagnostic <c>save-timing</c> pass is included in the default pass
    /// set for <see cref="GamePatcher.Scan"/>, <see cref="GamePatcher.Apply"/> and the assembly-set variants. The pass
    /// adds <c>StardewMAPI.Nx.Diagnostics.SaveTiming.Mark(string)</c> calls (which print
    /// <c>save-timing: &lt;label&gt; t=&lt;ms&gt;ms</c> to stdout / the launcher log) at the save and load phase boundaries.
    /// Diagnostic builds only; the default is <see langword="false"/>.
    /// </summary>
    public bool SaveTiming { get; init; }

    /// <summary>
    /// Gets a value indicating whether the opt-in diagnostic <c>fps-profile</c> pass is included in the default pass
    /// set for <see cref="GamePatcher.Scan"/>, <see cref="GamePatcher.Apply"/> and the assembly-set variants. The pass
    /// adds <c>StardewMAPI.Nx.Diagnostics.FpsProfile.Begin/End(int)</c> slot timers and a <c>Frame()</c> call that
    /// prints one <c>fps-profile: frames=.. avg=..us gap=..us update=..us draw=..us ... runner.upd=..us runner.draw=..us gc=../../.. allocDelta=..kB updCalls=..</c> line and one <c>fps-profile-max: frame=..us gap=..us ... gcDelta=../../..</c> line per
    /// second to stdout (the launcher log; <c>gap</c> is the time from the end of Game1.Draw to the next Game1.Update entry). Diagnostic builds only; the default is <see langword="false"/>.
    /// </summary>
    public bool FpsProfile { get; init; }

    /// <summary>
    /// Gets a value indicating whether the opt-in <c>switch-osk</c> pass is included in the default pass set for
    /// <see cref="GamePatcher.Scan"/>, <see cref="GamePatcher.Apply"/> and the assembly-set variants. The pass adds
    /// <c>StardewMAPI.Nx.Diagnostics.OskBridge</c> and hooks <c>Game1.showTextEntry(TextBox)</c> so text input fields
    /// open the Nintendo Switch system keyboard (libnx <c>swkbd</c> via the launcher's <c>stmapi_show_keyboard</c>)
    /// instead of the game's in-game <c>TextEntryMenu</c>; when the native keyboard is unavailable the helper returns
    /// <see langword="false"/> and the original in-game keyboard opens unchanged. Switch builds only; the default is
    /// <see langword="false"/>.
    /// </summary>
    public bool SwitchOsk { get; init; }

    /// <summary>
    /// Optional explicit path to the generated <c>SaveSerialization.dll</c> helper required by the
    /// <c>json-saves</c> pass. When omitted the helper is located next to the input/output assembly,
    /// in the reference directories, via <c>STARDEWMAPI_NX_SAVE_SERIALIZATION</c>, or in the
    /// <c>save-serialization</c> sibling stage directory.
    /// </summary>
    public string? SaveSerializationPath { get; init; }

    /// <summary>Gets the default options that apply every pass.</summary>
    public static GamePatcherApplyOptions All { get; } = new();
}
