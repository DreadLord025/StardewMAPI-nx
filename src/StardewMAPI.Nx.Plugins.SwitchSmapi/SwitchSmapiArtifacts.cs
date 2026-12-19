namespace StardewMAPI.Nx.Plugins.SwitchSmapi;

/// <summary>Canonical managed assembly names consumed from Switch-SMAPI.</summary>
public static class SwitchSmapiArtifacts
{
    public const string SwitchSmapiAssembly = "SwitchSMAPI.dll";
    public const string StardewModdingApiAssembly = "StardewModdingAPI.dll";
    public const string CoreInterfacesAssembly = "SMAPI.Toolkit.CoreInterfaces.dll";
    public const string HarmonyAssembly = "0Harmony.dll";
    public const string NewtonsoftJsonAssembly = "Newtonsoft.Json.dll";
    public const string MicrosoftCSharpAssembly = "Microsoft.CSharp.dll";

    public static IReadOnlyList<string> RequiredManagedAssemblies { get; } =
    [
        SwitchSmapiAssembly,
        StardewModdingApiAssembly,
        CoreInterfacesAssembly,
        HarmonyAssembly,
        NewtonsoftJsonAssembly,
        MicrosoftCSharpAssembly,
    ];
}
