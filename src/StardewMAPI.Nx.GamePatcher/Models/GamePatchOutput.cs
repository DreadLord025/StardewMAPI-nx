namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Identity of the patched assembly written to the output directory.</summary>
/// <param name="AssemblyPath">Full path of the written assembly.</param>
/// <param name="FileSizeBytes">Written file size in bytes.</param>
/// <param name="Sha256">Lowercase hex SHA-256 of the written file bytes.</param>
/// <param name="ModuleVersionId">Module MVID read back from the written assembly.</param>
/// <param name="Verified"><see langword="true"/> when the written assembly was re-read with Cecil and every recorded edit matched its verified body hash.</param>
public sealed record GamePatchOutput(
    string AssemblyPath,
    long FileSizeBytes,
    string Sha256,
    string ModuleVersionId,
    bool Verified);
