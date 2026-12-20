using System.Security.Cryptography;

namespace StardewMAPI.Nx.ContentReaders.Tests;

/// <summary>Per-test temporary workspace.</summary>
internal sealed class TestWorkspace : IDisposable
{
    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.ContentReaders.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public static string ReferenceStubsAssemblyPath => Path.Combine(AppContext.BaseDirectory, "ReferenceStubs.dll");

    public string PathOf(string relativePath) => Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public string CreateDirectory(string relativePath)
    {
        string directory = PathOf(relativePath);
        Directory.CreateDirectory(directory);
        return directory;
    }

    public string CopyFile(string sourcePath, string relativeDestination)
    {
        string destination = PathOf(relativeDestination);
        string? directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.Copy(sourcePath, destination, overwrite: true);
        return destination;
    }

    public string CreateFile(string relativePath, string content)
    {
        string path = PathOf(relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content);
        return path;
    }

    public static string Sha256OfFile(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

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
            // Best-effort cleanup of the temp workspace.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the temp workspace.
        }
    }
}
