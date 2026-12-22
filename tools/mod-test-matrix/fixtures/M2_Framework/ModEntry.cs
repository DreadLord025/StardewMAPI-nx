using System.Collections.Generic;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley.GameData.Objects;

namespace Matrix.Framework;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        foreach (IContentPack pack in helper.ContentPacks.GetOwned())
        {
            Monitor.Log($"content pack: {pack.Manifest.UniqueID}", LogLevel.Debug);
        }

        helper.Events.Content.AssetRequested += (_, e) =>
        {
            // Content packs for this framework would contribute edits here; the matrix only checks
            // that content packs are discovered, catalogued and staged.
            if (e.Name.IsEquivalentTo("Data/Objects"))
            {
                e.Edit(asset =>
                {
                    IDictionary<string, ObjectData> data = asset.AsDictionary<string, ObjectData>().Data;
                    _ = data.Count;
                }, AssetEditPriority.Late);
            }
        };
    }
}
