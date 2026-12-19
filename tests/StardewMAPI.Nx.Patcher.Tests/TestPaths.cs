namespace StardewMAPI.Nx.Patcher.Tests;

internal static class TestPaths
{
    public static string FixtureModAssembly => Path.Combine(AppContext.BaseDirectory, "FixtureMod.dll");

    public static string FixtureTargetAssembly => Path.Combine(AppContext.BaseDirectory, "FixtureTarget.dll");

    public static string CreateTempWorkspace()
    {
        string path = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.Patcher.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
