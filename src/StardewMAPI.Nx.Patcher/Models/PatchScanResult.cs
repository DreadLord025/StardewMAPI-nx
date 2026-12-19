namespace StardewMAPI.Nx.Patcher;

/// <summary>Scan results for one mod assembly.</summary>
public sealed class AssemblyScanResult
{
    public string AssemblyPath { get; set; } = "";

    public string AssemblyName { get; set; } = "";

    public List<HarmonyPatchInfo> Patches { get; set; } = [];

    public List<HarmonyDynamicCallInfo> DynamicCalls { get; set; } = [];

    public List<string> Warnings { get; set; } = [];
}

/// <summary>Aggregate result of scanning one or more mod assemblies.</summary>
public sealed class PatchScanResult
{
    public DateTimeOffset ScannedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public List<AssemblyScanResult> Assemblies { get; set; } = [];

    public int PatchCount => Assemblies.Sum(a => a.Patches.Count);

    public int DynamicCallCount => Assemblies.Sum(a => a.DynamicCalls.Count);
}
