using Microsoft.Xna.Framework.Content;

namespace StardewMAPI.Nx.ModContent;

/// <summary>Stub of the content-cache tuning helper validated by the content-cache pass.</summary>
public static class ContentCacheTuning
{
    /// <summary>Counts Tick invocations in this process.</summary>
    public static int TickCalls;

    public static void Tick(object currentMap, object device, ContentManager content, int gameMode)
    {
        _ = currentMap;
        _ = device;
        _ = content;
        _ = gameMode;
        TickCalls++;
    }
}
