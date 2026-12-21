namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>
/// Marker for passes that run only when a content root is supplied through
/// <see cref="GamePatcherApplyOptions.ContentRoot"/>; they are left out of default scans and default applies.
/// </summary>
internal interface IContentRootPatchPass : IGamePatchPass
{
}
