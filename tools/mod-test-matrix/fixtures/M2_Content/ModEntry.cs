using System.Collections.Generic;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley.GameData.Objects;

namespace Matrix.Content;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        helper.Events.Content.AssetRequested += OnAssetRequested;
    }

    private void OnAssetRequested(object? sender, AssetRequestedEventArgs e)
    {
        if (e.Name.IsEquivalentTo("Data/Objects"))
        {
            e.Edit(asset =>
            {
                IDictionary<string, ObjectData> data = asset.AsDictionary<string, ObjectData>().Data;
                if (data.TryGetValue("(O)388", out ObjectData? wood))
                {
                    wood.Price += 1;
                }
            }, AssetEditPriority.Default);
        }
        else if (e.Name.IsEquivalentTo("M2/CustomAsset"))
        {
            e.LoadFrom(() => new Dictionary<string, string> { ["source"] = "mod" }, AssetLoadPriority.Exclusive);
            e.Edit(asset => { asset.AsDictionary<string, string>().Data["state"] = "edited"; }, AssetEditPriority.Late);
        }
    }
}
