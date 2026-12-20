namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>
/// Marker for passes that run only when a compiled <c>ContentReaders.dll</c> reference assembly is supplied through
/// <see cref="GamePatcherApplyOptions.ContentReadersPath"/>; they are left out of default scans and default applies.
/// </summary>
internal interface IContentReadersPatchPass : IGamePatchPass
{
}
