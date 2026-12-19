namespace StardewMAPI.Nx.Cli.Tests;

/// <summary>Creates a unique temporary directory per test and removes it on dispose.</summary>
internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "StardewMAPI.Nx.Cli.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string PathOf(string relativePath)
    {
        var normalized = relativePath
            .Replace('/', System.IO.Path.DirectorySeparatorChar)
            .Replace('\\', System.IO.Path.DirectorySeparatorChar);
        return System.IO.Path.Combine(Path, normalized);
    }

    public string CreateDirectory(string relativePath)
    {
        var fullPath = PathOf(relativePath);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    public string CreateFile(string relativePath, string content = "")
    {
        var fullPath = PathOf(relativePath);
        var directory = System.IO.Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of temp fixture directory.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of temp fixture directory.
        }
    }
}
