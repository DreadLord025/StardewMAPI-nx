using System;
using StardewModdingAPI;
using StardewModdingAPI.Events;

namespace Matrix.Trivial;

/// <summary>Simple serializable config class (ReadConfig/WriteConfig round-trips config.json).</summary>
public sealed class ModConfig
{
    public bool Enabled { get; set; } = true;
    public int GreetingCount { get; set; } = 3;
    public string Greeting { get; set; } = "Hello from M1";
}

/// <summary>Minimal copy of the Generic Mod Config Menu API surface a mod requests through GetApi.</summary>
public interface IGenericModConfigMenuApi
{
    void Register(IManifest mod, Action reset, Action save, bool titleScreenOnly = false);
    void Unregister(IManifest mod);
    void AddSectionTitle(IManifest mod, Func<string> text, Func<string>? tooltip = null);
    void AddBoolOption(IManifest mod, Func<bool> getValue, Action<bool> setValue, Func<string> name, Func<string>? tooltip = null, string? fieldId = null);
    void AddNumberOption(IManifest mod, Func<int> getValue, Action<int> setValue, Func<string> name, Func<string>? tooltip = null, int? min = null, int? max = null, int? interval = null, string? fieldId = null);
    void AddTextOption(IManifest mod, Func<string> getValue, Action<string> setValue, Func<string> name, Func<string>? tooltip = null, string[]? allowedValues = null, Func<string, string>? formatAllowedValue = null, string? fieldId = null);
}

public sealed class ModEntry : Mod
{
    private ModConfig _config = new();
    private IGenericModConfigMenuApi? _gmcm;

    public override void Entry(IModHelper helper)
    {
        _config = helper.ReadConfig<ModConfig>();
        helper.Events.GameLoop.GameLaunched += OnGameLaunched;
        helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
        helper.Events.GameLoop.DayStarted += OnDayStarted;
        Monitor.Log($"M1 entry: enabled={_config.Enabled} count={_config.GreetingCount}", LogLevel.Debug);
    }

    private void OnGameLaunched(object? sender, GameLaunchedEventArgs e)
    {
        _gmcm = Helper.ModRegistry.GetApi<IGenericModConfigMenuApi>("spacechase0.GenericModConfigMenu");
        if (_gmcm is null)
        {
            Monitor.Log("GMCM not installed; continuing without config menu.", LogLevel.Trace);
            return;
        }

        _gmcm.Register(ModManifest, () => _config = new ModConfig(), () => Helper.WriteConfig(_config));
        _gmcm.AddSectionTitle(ModManifest, () => "M1 Trivial");
        _gmcm.AddBoolOption(ModManifest, () => _config.Enabled, value => _config.Enabled = value, () => "Enabled");
        _gmcm.AddNumberOption(ModManifest, () => _config.GreetingCount, value => _config.GreetingCount = value, () => "Greeting count", min: 1, max: 10);
        _gmcm.AddTextOption(ModManifest, () => _config.Greeting, value => _config.Greeting = value, () => "Greeting");
    }

    private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
    {
        Monitor.Log($"M1 save loaded (greeting={Helper.Translation.Get("greeting", new { modName = ModManifest.Name })})", LogLevel.Info);
    }

    private void OnDayStarted(object? sender, DayStartedEventArgs e)
    {
        if (!_config.Enabled)
        {
            return;
        }

        for (int i = 0; i < _config.GreetingCount; i++)
        {
            Monitor.Log(_config.Greeting, LogLevel.Trace);
        }
    }
}
