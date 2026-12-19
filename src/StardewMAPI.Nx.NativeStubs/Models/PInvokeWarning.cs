namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Kind of a non-fatal finding produced by the scanner or stub planner.</summary>
public enum PInvokeWarningKind
{
    /// <summary>A stubbed function returns a pointer/handle/string/object/array; the zero stub yields NULL for callers that dereference it.</summary>
    PointerReturn,

    /// <summary>A stubbed Steamworks interface/handle getter returns a pointer that Steamworks.NET dereferences.</summary>
    SteamHandleGetter,

    /// <summary>A stubbed function returns <c>float</c>/<c>double</c>; the zero stub only sets x0 and does not define the v0 floating-point result on AArch64.</summary>
    FloatingPointReturn,

    /// <summary>A symbol is declared by both a real-linked library and a stub-target library; the stub is suppressed.</summary>
    RealLibraryCollision,

    /// <summary>A launcher/CRT-critical symbol (for example <c>main</c>) was refused for stubbing.</summary>
    ReservedSymbol,

    /// <summary>A symbol name cannot be represented in an ELF/GNU as symbol table and was skipped.</summary>
    InvalidElfName,

    /// <summary>Several raw module reference names normalize to the same canonical library (for example <c>Kernel32.dll</c> and <c>kernel32</c>).</summary>
    LibraryAlias,

    /// <summary>A file has a CLI metadata header but could not be read as a managed assembly; it was skipped.</summary>
    InvalidManagedImage,

    /// <summary>A <c>*.deps.json</c> runtime manifest could not be used to exclude self-contained runtime assemblies.</summary>
    RuntimeManifest,
}

/// <summary>A non-fatal finding about a symbol, library or scanned file.</summary>
/// <param name="Kind">Category of the finding.</param>
/// <param name="Symbol">Affected native symbol, canonical library name, or file name for file-level findings.</param>
/// <param name="Library">Declaring library for symbol-level findings, otherwise <see langword="null"/>.</param>
/// <param name="Message">Human-readable explanation.</param>
public sealed record PInvokeWarning(
    PInvokeWarningKind Kind,
    string Symbol,
    string? Library,
    string Message);
