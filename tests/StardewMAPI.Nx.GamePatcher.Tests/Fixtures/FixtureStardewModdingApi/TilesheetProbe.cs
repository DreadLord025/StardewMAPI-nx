using System.Diagnostics.CodeAnalysis;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI.Framework.Content;

namespace StardewModdingAPI
{
    /// <summary>Stub mirror of SMAPI's <c>IAssetName</c>.</summary>
    public interface IAssetName
    {
        string Name { get; }
    }
}

namespace StardewModdingAPI.Framework.Content
{
    /// <summary>Stub mirror of SMAPI's <c>AssetName</c>.</summary>
    public sealed class AssetName : IAssetName
    {
        public AssetName(string name)
        {
            this.Name = name;
        }

        public string Name { get; }
    }
}

namespace StardewValley
{
    /// <summary>Stub of <c>LocalizedContentManager.LanguageCode</c>.</summary>
    public static class LocalizedContentManager
    {
        public enum LanguageCode
        {
            en,
        }
    }
}

namespace StardewModdingAPI.Framework
{
    /// <summary>Stub mirror of SMAPI's <c>ContentCoordinator.ParseAssetName</c>.</summary>
    public class ContentCoordinator
    {
        public StardewModdingAPI.Framework.Content.AssetName ParseAssetName(string name, bool allowLocales) => new(name);
    }
}

namespace StardewModdingAPI.Framework.ContentManagers
{
    /// <summary>Stub mirror of SMAPI's internal <c>IContentManager</c> (tilesheet probe members only).</summary>
    public interface IContentManager
    {
        StardewValley.LocalizedContentManager.LanguageCode Language { get; }

        bool DoesAssetExist<T>(IAssetName assetName)
            where T : notnull;

        T LoadLocalized<T>(IAssetName assetName, StardewValley.LocalizedContentManager.LanguageCode language, bool useCache)
            where T : notnull;
    }

    /// <summary>Configurable fake game content manager for exercising the patched tilesheet probe.</summary>
    public sealed class FakeGameContentManager : IContentManager
    {
        public StardewValley.LocalizedContentManager.LanguageCode Language => StardewValley.LocalizedContentManager.LanguageCode.en;

        public bool DoesAssetExistResult { get; set; } = true;

        public bool DoesAssetExistThrows { get; set; }

        public bool LoadLocalizedThrows { get; set; }

        public int DoesAssetExistCalls { get; private set; }

        public int LoadLocalizedCalls { get; private set; }

        public bool DoesAssetExist<T>(IAssetName assetName)
            where T : notnull
        {
            this.DoesAssetExistCalls++;
            if (this.DoesAssetExistThrows)
            {
                throw new InvalidOperationException("DoesAssetExist failed");
            }

            return this.DoesAssetExistResult;
        }

        public T LoadLocalized<T>(IAssetName assetName, StardewValley.LocalizedContentManager.LanguageCode language, bool useCache)
            where T : notnull
        {
            this.LoadLocalizedCalls++;
            if (this.LoadLocalizedThrows)
            {
                throw new InvalidOperationException("LoadLocalized failed");
            }

            return default!;
        }
    }

    /// <summary>Stub mirror of SMAPI's <c>BaseContentManager.Coordinator</c> field.</summary>
    public abstract class BaseContentManager
    {
        protected readonly ContentCoordinator Coordinator = new();
    }

    /// <summary>
    /// Stub mirror of SMAPI 4.5.2's <c>ModContentManager.TryGetTilesheetAssetName</c> game-assets probe
    /// (the <c>LoadLocalized&lt;Texture2D&gt;</c> existence check) with a public test entry point.
    /// </summary>
    public sealed partial class ModContentManager
    {
        private readonly IContentManager GameContentManager;
        private readonly HashSet<string> ContentFolderFiles = new(StringComparer.OrdinalIgnoreCase);

        public ModContentManager()
            : this(null!)
        {
        }

        public ModContentManager(IContentManager gameContentManager)
        {
            this.GameContentManager = gameContentManager;
        }

        /// <summary>Registers a file in the fake game content folder for <c>GetContentFolderFileExists</c>.</summary>
        public void AddContentFolderFile(string key) => this.ContentFolderFiles.Add(key);

        /// <summary>Test entry point that calls the private target method.</summary>
        public bool TryGetTilesheetAssetNameForTest(string relativePath, out IAssetName? assetName, out string? error)
            => this.TryGetTilesheetAssetName("", relativePath, out assetName, out error);

        private bool TryGetTilesheetAssetName(string modRelativeMapFolder, string relativePath, out IAssetName? assetName, [NotNullWhen(false)] out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                assetName = null;
                return true;
            }

            AssetName contentKey = this.Coordinator.ParseAssetName(this.GetContentKeyForTilesheetImageSource(modRelativeMapFolder, relativePath), allowLocales: false);
            try
            {
                this.GameContentManager.LoadLocalized<Texture2D>(contentKey, this.GameContentManager.Language, useCache: true);
                assetName = contentKey;
                return true;
            }
            catch
            {
                if (this.GetContentFolderFileExists(contentKey.Name))
                {
                    throw;
                }
            }

            assetName = null;
            error = "The tilesheet couldn't be found relative to either the map file or the game's content folder.";
            return false;
        }

        private bool GetContentFolderFileExists(string key) => this.ContentFolderFiles.Contains(key);

        private string GetContentKeyForTilesheetImageSource(string modRelativeMapFolder, string relativePath)
        {
            string key = relativePath;
            int separator = relativePath.IndexOf('/');
            string firstSegment = separator < 0 ? relativePath : relativePath[..separator];
            if (firstSegment == "..")
            {
                key = relativePath["..".Length..].TrimStart('/');
            }
            else if (!firstSegment.Equals("Maps", StringComparison.OrdinalIgnoreCase))
            {
                key = "Maps/" + relativePath;
            }

            if (key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                key = key[..^4];
            }

            return key;
        }
    }
}
