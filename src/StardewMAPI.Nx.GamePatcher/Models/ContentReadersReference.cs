namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Verified reference to a compiled <c>ContentReaders.dll</c> used by the <c>register-baked-content-readers</c> pass.</summary>
public sealed record ContentReadersReference
{
    /// <summary>Gets the absolute path of the supplied <c>ContentReaders.dll</c>.</summary>
    public required string AssemblyPath { get; init; }

    /// <summary>Gets the simple assembly name of the supplied assembly (<c>ContentReaders</c>).</summary>
    public required string AssemblyName { get; init; }

    /// <summary>Gets the assembly version recorded in the supplied assembly.</summary>
    public required Version AssemblyVersion { get; init; }

    /// <summary>Gets the lowercase SHA-256 hash of the supplied assembly bytes.</summary>
    public required string Sha256 { get; init; }

    /// <summary>Gets the full type name of the generated registration class (<c>StardewMAPI.Nx.ContentReaders.ContentReaderRegistration</c>).</summary>
    public required string RegistrationTypeName { get; init; }

    /// <summary>Gets the name of the static parameterless void registration method (<c>Register</c>).</summary>
    public required string RegisterMethodName { get; init; }
}
