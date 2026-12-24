namespace FixtureSmapiTarget.Framework.ContentManagers;

/// <summary>Synthetic SMAPI content-manager target (StardewUI patches HandleUnknownFileType in the real SMAPI).</summary>
public class ModContentManager
{
    public string HandleUnknownFileType(string relativePath)
    {
        return "raw:" + relativePath;
    }
}
