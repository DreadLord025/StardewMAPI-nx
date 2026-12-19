using System.Text;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

internal static class TestFixtures
{
    public static readonly string CleanFixtureAssemblyPath = typeof(global::CleanModFixture.CleanModEntry).Assembly.Location;
    public static readonly string RichFixtureAssemblyPath = typeof(global::TestModFixture.ModEntry).Assembly.Location;

    public static string CreateGameInstall(
        TemporaryDirectory temp,
        string relativePath = "Game",
        string version = "1.6.15",
        bool includeOptionalFiles = true,
        bool includeExecutable = true)
    {
        var root = Path.GetFullPath(temp.PathOf(relativePath));
        Directory.CreateDirectory(root);

        var depsJson = $$"""
            {
              "runtimeTarget": { "name": ".NETCoreApp,Version=v6.0" },
              "targets": {
                ".NETCoreApp,Version=v6.0": {
                  "Stardew Valley/{{version}}": {
                    "runtime": {}
                  }
                }
              }
            }
            """;
        File.WriteAllText(Path.Combine(root, "Stardew Valley.deps.json"), depsJson, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, "Stardew Valley.dll"), "fake-game-assembly", new UTF8Encoding(false));
        Directory.CreateDirectory(Path.Combine(root, "Content"));

        if (includeOptionalFiles)
        {
            foreach (var fileName in new[]
                     {
                         "StardewValley.GameData.dll",
                         "MonoGame.Framework.dll",
                         "xTile.dll",
                         "BmFont.dll",
                     })
            {
                File.WriteAllText(Path.Combine(root, fileName), "fake", new UTF8Encoding(false));
            }
        }

        if (includeExecutable)
        {
            File.WriteAllText(Path.Combine(root, "Stardew Valley.exe"), "fake", new UTF8Encoding(false));
        }

        return root;
    }

    public static void CopyCleanFixture(string destinationDirectory)
    {
        var sourceDirectory = Path.GetDirectoryName(CleanFixtureAssemblyPath)!;
        Directory.CreateDirectory(destinationDirectory);
        foreach (var fileName in new[] { "CleanModFixture.dll", "StardewModdingAPI.dll", "0Harmony.dll" })
        {
            CopyFixtureFile(sourceDirectory, destinationDirectory, fileName);
        }
    }

    public static void CopyRichFixture(string destinationDirectory)
    {
        var sourceDirectory = Path.GetDirectoryName(RichFixtureAssemblyPath)!;
        Directory.CreateDirectory(destinationDirectory);
        foreach (var fileName in new[] { "TestModFixture.dll", "StardewModdingAPI.dll", "0Harmony.dll", "FixtureStubs.dll" })
        {
            CopyFixtureFile(sourceDirectory, destinationDirectory, fileName);
        }
    }

    public static string WriteManifest(
        string modDirectory,
        string uniqueId,
        string name,
        string version,
        string entryDll,
        string dependenciesJson = "[]",
        string author = "Tests")
    {
        Directory.CreateDirectory(modDirectory);
        var manifest = $$"""
            {
              "Name": "{{name}}",
              "Author": "{{author}}",
              "Version": "{{version}}",
              "Description": "Test mod {{name}}",
              "UniqueID": "{{uniqueId}}",
              "EntryDll": "{{entryDll}}",
              "MinimumApiVersion": "4.0.0",
              "Dependencies": {{dependenciesJson}}
            }
            """;
        var manifestPath = Path.Combine(modDirectory, "manifest.json");
        File.WriteAllText(manifestPath, manifest, new UTF8Encoding(false));
        return manifestPath;
    }

    public static string WriteContentPackManifest(
        string modDirectory,
        string uniqueId,
        string name,
        string version = "1.0.0",
        string contentPackFor = "Pathoschild.ContentPatcher",
        string dependenciesJson = "[]")
    {
        Directory.CreateDirectory(modDirectory);
        var manifest = $$"""
            {
              "Name": "{{name}}",
              "Author": "Tests",
              "Version": "{{version}}",
              "UniqueID": "{{uniqueId}}",
              "ContentPackFor": {
                "UniqueID": "{{contentPackFor}}"
              },
              "Dependencies": {{dependenciesJson}}
            }
            """;
        var manifestPath = Path.Combine(modDirectory, "manifest.json");
        File.WriteAllText(manifestPath, manifest, new UTF8Encoding(false));
        return manifestPath;
    }

    public static string CreateCleanMod(
        string modsRoot,
        string folderName,
        string uniqueId,
        string version = "1.0.0",
        string dependenciesJson = "[]",
        string? name = null)
    {
        var directory = Path.Combine(modsRoot, folderName);
        CopyCleanFixture(directory);
        WriteManifest(directory, uniqueId, name ?? folderName, version, "CleanModFixture.dll", dependenciesJson);
        return directory;
    }

    public static string CreateRichMod(
        string modsRoot,
        string folderName,
        string uniqueId,
        string version = "1.0.0",
        string dependenciesJson = "[]",
        string? name = null)
    {
        var directory = Path.Combine(modsRoot, folderName);
        CopyRichFixture(directory);
        WriteManifest(directory, uniqueId, name ?? folderName, version, "TestModFixture.dll", dependenciesJson);
        return directory;
    }

    public static string CreateContentPack(
        string modsRoot,
        string folderName,
        string uniqueId,
        string? name = null,
        string version = "1.0.0",
        string contentPackFor = "Test.Lib",
        string dependenciesJson = "[]")
    {
        var directory = Path.Combine(modsRoot, folderName);
        WriteContentPackManifest(directory, uniqueId, name ?? folderName, version, contentPackFor, dependenciesJson);
        return directory;
    }

    private static void CopyFixtureFile(string sourceDirectory, string destinationDirectory, string fileName)
    {
        var source = Path.Combine(sourceDirectory, fileName);
        Assert.True(File.Exists(source), $"Fixture dependency not found: {source}");
        File.Copy(source, Path.Combine(destinationDirectory, fileName), overwrite: true);
    }
}
