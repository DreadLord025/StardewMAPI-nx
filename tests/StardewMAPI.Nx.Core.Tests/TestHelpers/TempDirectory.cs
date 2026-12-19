using System.Text;

namespace StardewMAPI.Nx.Core.Tests;

/// <summary>Creates a unique temporary directory per test and removes it on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string? label = null)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var name = string.IsNullOrWhiteSpace(label) ? suffix : $"{label}-{suffix}";
        Root = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.Tests", name);
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathOf(string relativePath)
    {
        var normalized = relativePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        return Path.Combine(Root, normalized);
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
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return fullPath;
    }

    public string CreateBinaryFile(string relativePath, byte[] content)
    {
        var fullPath = PathOf(relativePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(fullPath, content);
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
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
