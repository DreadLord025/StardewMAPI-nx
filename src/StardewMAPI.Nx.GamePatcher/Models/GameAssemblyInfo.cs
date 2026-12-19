namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Identity of the input game assembly as read for a scan or apply operation.</summary>
/// <param name="AssemblyPath">Full path of the input assembly.</param>
/// <param name="AssemblyName">Simple assembly name from metadata.</param>
/// <param name="AssemblyVersion">Assembly version from metadata.</param>
/// <param name="FileVersion">Win32 file version, or <see langword="null"/> when unavailable.</param>
/// <param name="ModuleVersionId">Module MVID (GUID) from metadata.</param>
/// <param name="TargetFramework">Target framework moniker from <c>TargetFrameworkAttribute</c>, or <see langword="null"/>.</param>
/// <param name="FileSizeBytes">Input file size in bytes.</param>
/// <param name="Sha256">Lowercase hex SHA-256 of the input file bytes.</param>
public sealed record GameAssemblyInfo(
    string AssemblyPath,
    string AssemblyName,
    string AssemblyVersion,
    string? FileVersion,
    string ModuleVersionId,
    string? TargetFramework,
    long FileSizeBytes,
    string Sha256);
