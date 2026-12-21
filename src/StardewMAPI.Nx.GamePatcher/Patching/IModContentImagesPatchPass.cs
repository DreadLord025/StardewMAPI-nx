namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>
/// Marker for passes that run only when a compiled <c>StardewMAPI.Nx.ModContent.dll</c> reference assembly is supplied
/// through <see cref="GamePatcherApplyOptions.ModContentImagesPath"/>; they are left out of default scans and applies.
/// </summary>
internal interface IModContentImagesPatchPass : IGamePatchPass
{
}
