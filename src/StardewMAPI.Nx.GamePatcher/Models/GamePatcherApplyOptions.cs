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
    /// layout (<c>Content</c> relative to the cwd <c>sdmc:/stardew</c>) otherwise. When explicitly selecting
    /// the pass without a value, <see cref="GamePatchCatalog.DefaultNspContentRoot"/> is used.
    /// </summary>
    public string? ContentRoot { get; init; }

    /// <summary>Gets the default options that apply every pass.</summary>
    public static GamePatcherApplyOptions All { get; } = new();
}
