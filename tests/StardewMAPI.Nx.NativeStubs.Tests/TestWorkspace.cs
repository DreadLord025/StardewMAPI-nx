using System.Security.Cryptography;

namespace StardewMAPI.Nx.NativeStubs.Tests;

/// <summary>Per-test temporary workspace with helper paths for synthetic game directories and outputs.</summary>
internal sealed class TestWorkspace : IDisposable
{
    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.NativeStubs.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public static string FixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureNativeGame.dll");

    public static string RuntimeFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureRuntime.dll");

    public string PathOf(string relativePath) => Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Creates <c>game/FixtureNativeGame.dll</c> as a copy of the built fixture assembly and returns the directory.</summary>
    public string CopyFixtureToGameDirectory(string relativePath = "game")
    {
        string directory = PathOf(relativePath);
        Directory.CreateDirectory(directory);
        File.Copy(FixtureAssemblyPath, Path.Combine(directory, "FixtureNativeGame.dll"), overwrite: true);
        return directory;
    }

    public string CopyRuntimeFixtureTo(string directory)
    {
        string target = Path.Combine(directory, "FixtureRuntime.dll");
        File.Copy(RuntimeFixtureAssemblyPath, target, overwrite: true);
        return target;
    }

    public string CreateDirectory(string relativePath)
    {
        string directory = PathOf(relativePath);
        Directory.CreateDirectory(directory);
        return directory;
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

    public string CreateBytes(string relativePath, byte[] bytes)
    {
        string path = PathOf(relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(path, bytes);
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
            // Best-effort cleanup of temp test directory.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of temp test directory.
        }
    }
}
