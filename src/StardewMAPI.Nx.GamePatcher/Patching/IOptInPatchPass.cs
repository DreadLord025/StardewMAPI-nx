namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>
/// Marker for opt-in passes that are left out of default scans and default applies. They run only when their option
/// enables them (<see cref="GamePatcherApplyOptions.ZlibSaves"/> for <c>compress-saves-zlib</c>) or when the pass id
/// is listed explicitly in <see cref="GamePatcherApplyOptions.PassIds"/>.
/// </summary>
internal interface IOptInPatchPass : IGamePatchPass
{
}
