namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Result of loading a policy override file or JSON document, without throwing for expected failures.</summary>
/// <param name="Policy">Loaded policy when successful, otherwise <see langword="null"/>.</param>
/// <param name="Error">Error message when unsuccessful, otherwise <see langword="null"/>.</param>
public readonly record struct PolicyLoadResult(PInvokePolicy? Policy, string? Error)
{
    /// <summary>Gets a value indicating whether a policy was loaded.</summary>
    public bool IsSuccess => Policy is not null && Error is null;

    /// <summary>Creates a successful result.</summary>
    /// <param name="policy">Loaded policy.</param>
    /// <returns>A successful result.</returns>
    public static PolicyLoadResult Success(PInvokePolicy policy) => new(policy, null);

    /// <summary>Creates a failed result.</summary>
    /// <param name="error">Human-readable error.</param>
    /// <returns>A failed result.</returns>
    public static PolicyLoadResult Failure(string error) => new(null, error);
}

/// <summary>Loads <see cref="PInvokePolicy"/> override files.</summary>
public static class PInvokePolicyLoader
{
    /// <summary>Parses a policy JSON document and applies its fields on top of <see cref="PInvokePolicy.Default"/>.</summary>
    /// <param name="json">JSON object with optional <c>realLibraries</c>, <c>excludeSymbols</c>, <c>excludeLibraries</c> and <c>stubLibraryPatterns</c> arrays.</param>
    /// <returns>The loaded policy or a failure describing the invalid input.</returns>
    public static PolicyLoadResult LoadJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            PInvokePolicyFile? file = NativeStubsJson.Deserialize<PInvokePolicyFile>(json);
            if (file is null)
            {
                return PolicyLoadResult.Failure("Policy document is empty.");
            }

            return PolicyLoadResult.Success(file.ApplyTo(PInvokePolicy.Default));
        }
        catch (System.Text.Json.JsonException ex)
        {
            return PolicyLoadResult.Failure($"Invalid policy JSON: {ex.Message}");
        }
        catch (NotSupportedException ex)
        {
            return PolicyLoadResult.Failure($"Invalid policy JSON: {ex.Message}");
        }
    }

    /// <summary>Reads and parses a policy override file.</summary>
    /// <param name="path">Path of the JSON policy file.</param>
    /// <returns>The loaded policy or a failure describing the I/O or parse error.</returns>
    public static PolicyLoadResult LoadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return PolicyLoadResult.Failure("Policy file path is empty.");
        }

        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            return PolicyLoadResult.Failure($"Policy file not found: '{fullPath}'.");
        }

        try
        {
            return LoadJson(File.ReadAllText(fullPath));
        }
        catch (IOException ex)
        {
            return PolicyLoadResult.Failure($"Could not read policy file '{fullPath}': {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            return PolicyLoadResult.Failure($"Could not read policy file '{fullPath}': {ex.Message}");
        }
    }
}
