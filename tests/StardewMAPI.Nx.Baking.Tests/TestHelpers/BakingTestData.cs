using System.Text;
using System.Text.Json;

namespace StardewMAPI.Nx.Baking.Tests;

/// <summary>Paths of the compiled fixture mod assemblies in the test output directory.</summary>
internal sealed record ModsRootFixture(string ModsRoot, string ZuluDirectory, string AlphaDirectory, string PackDirectory);

/// <summary>Builders for fixture mod folders, manifests and Harmony patch plans.</summary>
internal static class BakingTestData
{
    public static string StubSmapiPath => Path.Combine(AppContext.BaseDirectory, "StardewModdingAPI.dll");

    public static string FixtureAssemblyPath(string fileName) => Path.Combine(AppContext.BaseDirectory, fileName);

    public static string SourceManifest(
        string uniqueId,
        string version = "1.0.0",
        string entryDll = "Mod.dll",
        string? name = null,
        string author = "Baking Tests",
        string? description = null,
        string dependenciesJson = "[]",
        string? updateKeysJson = null,
        string? minimumApiVersion = null,
        string? minimumGameVersion = null)
    {
        var builder = new StringBuilder();
        builder.Append("{\n");
        builder.Append("  \"Name\": ").Append(Json(uniqueId)).Append(",\n");
        builder.Append("  \"Author\": ").Append(Json(author)).Append(",\n");
        builder.Append("  \"Version\": ").Append(Json(version)).Append(",\n");
        builder.Append("  \"Description\": ").Append(Json(description ?? $"Test mod {uniqueId}")).Append(",\n");
        builder.Append("  \"UniqueID\": ").Append(Json(uniqueId)).Append(",\n");
        builder.Append("  \"EntryDll\": ").Append(Json(entryDll)).Append(",\n");
        if (minimumApiVersion is not null)
            builder.Append("  \"MinimumApiVersion\": ").Append(Json(minimumApiVersion)).Append(",\n");
        if (minimumGameVersion is not null)
            builder.Append("  \"MinimumGameVersion\": ").Append(Json(minimumGameVersion)).Append(",\n");
        if (updateKeysJson is not null)
            builder.Append("  \"UpdateKeys\": ").Append(updateKeysJson).Append(",\n");
        builder.Append("  \"Dependencies\": ").Append(dependenciesJson).Append('\n');
        builder.Append("}\n");
        return builder.ToString();
    }

    public static string ContentPackManifest(
        string uniqueId,
        string version = "1.0.0",
        string contentPackFor = "Pathoschild.ContentPatcher",
        string? minimumVersion = null,
        string dependenciesJson = "[]")
    {
        var builder = new StringBuilder();
        builder.Append("{\n");
        builder.Append("  \"Name\": ").Append(Json(uniqueId)).Append(",\n");
        builder.Append("  \"Author\": \"Baking Tests\",\n");
        builder.Append("  \"Version\": ").Append(Json(version)).Append(",\n");
        builder.Append("  \"Description\": ").Append(Json($"Content pack {uniqueId}")).Append(",\n");
        builder.Append("  \"UniqueID\": ").Append(Json(uniqueId)).Append(",\n");
        builder.Append("  \"ContentPackFor\": {\n");
        builder.Append("    \"UniqueID\": ").Append(Json(contentPackFor));
        if (minimumVersion is not null)
            builder.Append(",\n    \"MinimumVersion\": ").Append(Json(minimumVersion));
        builder.Append("\n  },\n");
        builder.Append("  \"Dependencies\": ").Append(dependenciesJson).Append('\n');
        builder.Append("}\n");
        return builder.ToString();
    }

    /// <summary>Create a temp mods root with two assembly mods (a.alpha depends on z.core) and one content pack.</summary>
    public static ModsRootFixture CreateModsRoot(TempDirectory temp, string relativeRoot = "mods")
    {
        temp.CreateDirectory(relativeRoot);

        string zuluDirectory = temp.CreateDirectory($"{relativeRoot}/Zulu Core");
        temp.CreateFile(
            $"{relativeRoot}/Zulu Core/manifest.json",
            SourceManifest(
                "z.core",
                version: "2.1.0",
                entryDll: "FixtureModZulu.dll",
                description: "Zulu core mod",
                updateKeysJson: "[\"Nexus:1234\"]"));
        File.Copy(FixtureAssemblyPath("FixtureModZulu.dll"), Path.Combine(zuluDirectory, "FixtureModZulu.dll"), overwrite: true);

        string alphaDirectory = temp.CreateDirectory($"{relativeRoot}/Alpha Mod");
        temp.CreateFile(
            $"{relativeRoot}/Alpha Mod/manifest.json",
            SourceManifest(
                "a.alpha",
                version: "1.4.0",
                entryDll: "FixtureModAlpha.dll",
                description: "Alpha dependent mod",
                dependenciesJson: "[{ \"UniqueID\": \"z.core\", \"MinimumVersion\": \"2.0.0\", \"IsRequired\": true }]"));
        File.Copy(FixtureAssemblyPath("FixtureModAlpha.dll"), Path.Combine(alphaDirectory, "FixtureModAlpha.dll"), overwrite: true);

        string packDirectory = temp.CreateDirectory($"{relativeRoot}/Pack");
        temp.CreateFile(
            $"{relativeRoot}/Pack/manifest.json",
            ContentPackManifest(
                "b.pack",
                version: "1.0.0",
                contentPackFor: "z.core",
                minimumVersion: "2.0.0",
                dependenciesJson: "[{ \"UniqueID\": \"a.alpha\", \"IsRequired\": false }]"));
        temp.CreateFile($"{relativeRoot}/Pack/content.json", "{}\n");

        return new ModsRootFixture(temp.PathOf(relativeRoot), zuluDirectory, alphaDirectory, packDirectory);
    }

    /// <summary>Create a single-mod root whose manifest points at the given fixture DLL file name.</summary>
    public static string CreateSingleModRoot(
        TempDirectory temp,
        string uniqueId,
        string fixtureDllFileName,
        string relativeRoot = "mods",
        string? manifestEntryDll = null)
    {
        string folderName = uniqueId.Replace('/', '_');
        string modDirectory = temp.CreateDirectory($"{relativeRoot}/{folderName}");
        string entryDll = manifestEntryDll ?? fixtureDllFileName;
        temp.CreateFile(
            $"{relativeRoot}/{folderName}/manifest.json",
            SourceManifest(uniqueId, version: "1.0.0", entryDll: entryDll));
        string fixturePath = FixtureAssemblyPath(fixtureDllFileName);
        if (File.Exists(fixturePath) && string.Equals(entryDll, fixtureDllFileName, StringComparison.OrdinalIgnoreCase))
            File.Copy(fixturePath, Path.Combine(modDirectory, fixtureDllFileName), overwrite: true);

        return temp.PathOf(relativeRoot);
    }

    public static string PascalCaseArrayPlanJson => """
        [
          {
            "ModId": "a.alpha",
            "Owner": "a.alpha",
            "Target": "StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)",
            "TargetAssembly": "Stardew Valley",
            "Kind": "Prefix",
            "PatchMethod": "FixtureModAlpha.Patches:Update_Prefix",
            "Priority": 500,
            "Before": [ "z.core" ],
            "After": [],
            "Category": null,
            "Discovery": "attribute",
            "Status": "Applied",
            "Reason": null
          },
          {
            "ModId": "z.core",
            "Owner": "z.core",
            "Target": "StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)",
            "TargetAssembly": "Stardew Valley",
            "Kind": "Transpiler",
            "PatchMethod": "FixtureModZulu.Patches:Update_Transpiler",
            "Priority": 400,
            "Before": [],
            "After": [ "a.alpha" ],
            "Category": "fixture",
            "Discovery": "attribute",
            "Status": "Unsupported",
            "Reason": "transpiler patches are not supported by the offline patcher"
          }
        ]
        """;

    public static string CamelCaseObjectPlanJson => """
        {
          "entries": [
            {
              "modId": "a.alpha",
              "owner": "a.alpha",
              "target": "StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)",
              "targetAssembly": "Stardew Valley",
              "kind": "postfix",
              "patchMethod": "FixtureModAlpha.Patches:Update_Postfix",
              "priority": 400,
              "before": [],
              "after": [],
              "discovery": "attribute",
              "status": "skipped",
              "reason": "not applied: plan built from scan results only",
              "targetType": "StardewValley.Game1",
              "targetMethod": "Update",
              "targetParameters": [ "Microsoft.Xna.Framework.GameTime" ],
              "arguments": [ "__instance" ]
            }
          ],
          "dynamicCalls": [
            {
              "modId": "a.alpha",
              "sourceType": "FixtureModAlpha.DynamicCalls",
              "sourceMethod": "ApplyDynamic",
              "api": "Patch",
              "status": "unsupported",
              "reason": "dynamic"
            }
          ]
        }
        """;

    public static string NumericEnumPlanJson => """
        [
          { "modId": "a.alpha", "target": "X::Y", "kind": 2, "status": 1 },
          { "modId": "z.core", "target": "X::Z", "kind": "Postfix", "status": "unsupported", "priority": 600 }
        ]
        """;

    public static string Json(string value) => JsonSerializer.Serialize(value);
}
