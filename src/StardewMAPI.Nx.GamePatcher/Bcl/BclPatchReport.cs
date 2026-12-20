namespace StardewMAPI.Nx.GamePatcher.Bcl;

/// <summary>One verified edit applied to the <c>System.Private.Xml</c> reflection serializer.</summary>
/// <param name="Method">Display name of the edited type and method.</param>
/// <param name="Edit">Human-readable description of the edit.</param>
/// <param name="Detail">Supporting detail (instruction offsets, added method size, or before/after values).</param>
public sealed record BclPatchChange(string Method, string Edit, string Detail);

/// <summary>Outcome of patching a <c>System.Private.Xml.dll</c> assembly.</summary>
/// <param name="InputPath">Full path of the input assembly (never modified).</param>
/// <param name="OutputPath">Full path of the patched output assembly, or <see langword="null"/> when nothing was written.</param>
/// <param name="Status">Whether the input was patched, was already patched, or failed validation.</param>
/// <param name="Verified">Whether the written output was re-read and re-checked.</param>
/// <param name="OutputSha256">Lowercase SHA-256 of the written output, or <see langword="null"/>.</param>
/// <param name="OutputSizeBytes">Size of the written output in bytes.</param>
/// <param name="Changes">Verified edits (empty when the input was already patched).</param>
/// <param name="Errors">Validation or I/O errors; non-empty means no output was written.</param>
public sealed record BclPatchReport(
    string InputPath,
    string? OutputPath,
    BclPatchStatus Status,
    bool Verified,
    string? OutputSha256,
    long OutputSizeBytes,
    IReadOnlyList<BclPatchChange> Changes,
    IReadOnlyList<string> Errors)
{
    /// <summary>Gets whether the patch completed without errors.</summary>
    public bool Succeeded => Errors.Count == 0 && Status is BclPatchStatus.Applied or BclPatchStatus.AlreadyPatched;
}

/// <summary>Status of a <c>System.Private.Xml.dll</c> BCL patch run.</summary>
public enum BclPatchStatus
{
    /// <summary>The input was patched and the output was verified.</summary>
    Applied,

    /// <summary>The input already contains every edit; it was copied to the output unchanged.</summary>
    AlreadyPatched,

    /// <summary>The input was missing, could not be read, or did not contain the expected serializer methods.</summary>
    Failed,
}
