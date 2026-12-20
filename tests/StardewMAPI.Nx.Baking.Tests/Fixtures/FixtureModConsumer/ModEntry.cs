using StardewModdingAPI;

namespace FixtureConsumerMod;

/// <summary>A GMCM-like API interface copy declared inside the consumer mod (mirrors real mods such as NPCMapLocations).</summary>
public interface IGenericModConfigMenuApi
{
    void Register(IManifest mod, Action reset, Action save, bool titleScreenOnly = false);

    void AddBoolOption(IManifest mod, Func<bool> getValue, Action<bool> setValue, Func<string> name, Func<string>? tooltip = null, string? fieldId = null);

    void AddSectionTitle(IManifest mod, Func<string> text, Func<string>? tooltip = null);
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        IGenericModConfigMenuApi? api = helper.ModRegistry.GetApi<IGenericModConfigMenuApi>("spacechase0.GenericModConfigMenu");
        _ = api;
    }
}
