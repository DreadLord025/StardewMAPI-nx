namespace StardewMAPI.Nx.GamePatcher.Bcl;

/// <summary>
/// Writes a patched BCL assembly to a temporary file next to the output, verifies that temporary file and
/// only then atomically moves it over the output path. An existing output is never overwritten or deleted
/// when writing or verification fails.
/// </summary>
internal static class BclAtomicOutput
{
    public static IReadOnlyList<string> WriteVerifiedAtomically(
        string outputPath,
        Action<string> writeTemp,
        Func<string, IReadOnlyList<string>> verifyTemp,
        out byte[]? outputBytes)
    {
        outputBytes = null;
        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            writeTemp(tempPath);
            IReadOnlyList<string> errors = verifyTemp(tempPath);
            if (errors.Count > 0)
            {
                return errors;
            }

            outputBytes = File.ReadAllBytes(tempPath);
            File.Move(tempPath, outputPath, overwrite: true);
            return [];
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup of the temporary file.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup of the temporary file.
            }
        }
    }
}
