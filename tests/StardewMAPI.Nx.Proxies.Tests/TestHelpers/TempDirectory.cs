using System.Text;

namespace StardewMAPI.Nx.Proxies.Tests;

/// <summary>Creates a unique temporary directory per test and removes it on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string? label = null)
    {
        string suffix = Guid.NewGuid().ToString("N");
        string name = string.IsNullOrWhiteSpace(label) ? suffix : $"{label}-{suffix}";
        Root = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.Proxies.Tests", name);
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathOf(string relativePath)
    {
        string normalized = relativePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        return Path.Combine(Root, normalized);
    }

    public string CreateDirectory(string relativePath)
    {
        string fullPath = PathOf(relativePath);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    public string CreateFile(string relativePath, string content = "")
    {
        string fullPath = PathOf(relativePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return fullPath;
    }

    public string CopyFile(string relativePath, string sourcePath)
    {
        string fullPath = PathOf(relativePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.Copy(sourcePath, fullPath, overwrite: true);
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of test temp directories.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of test temp directories.
        }
    }
}
