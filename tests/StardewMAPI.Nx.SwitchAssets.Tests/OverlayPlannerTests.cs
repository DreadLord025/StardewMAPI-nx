using System.Text.Json;
using NUnit.Framework;

namespace StardewMAPI.Nx.SwitchAssets.Tests;

[TestFixture]
public sealed class OverlayPlannerTests
{
    private static (TempDirectory Temp, ContentDiffReport Diff, string Pc, string Switch) CreateFixture()
    {
        var temp = new TempDirectory();
        string pc = temp.CreateDirectory("pc");
        string sw = temp.CreateDirectory("switch");

        temp.WriteText("pc/LooseSprites/Cursors.xnb", "pc-cursor");
        temp.WriteText("pc/Strings/Strings.xnb", "same-strings");
        temp.WriteText("pc/Data/Objects.xnb", "pc-objects");
        temp.WriteText("pc/Maps/Farm.xnb", "pc-farm");
        temp.WriteText("pc/Mobile/OnlyPc.xnb", "pc-mobile");

        temp.WriteText("switch/LooseSprites/Cursors.xnb", "switch-cursor");
        temp.WriteText("switch/LooseSprites/ControllerGlyphs.xnb", "glyphs-bytes");
        temp.WriteText("switch/Strings/Strings.xnb", "same-strings");
        temp.WriteText("switch/Data/Objects.xnb", "switch-objects");
        temp.WriteText("switch/Data/Other.xnb", "other-switch");

        ContentDiffReport diff = ContentDiffService.Compare(pc, sw);
        return (temp, diff, pc, sw);
    }

    [Test]
    public void Create_SwitchAssetsOnly_SelectsOnlyChangedOrAddedSwitchCandidates()
    {
        (TempDirectory temp, ContentDiffReport diff, _, string sw) = CreateFixture();
        using (temp)
        {
            Assert.That(diff.Candidates.Select(c => (c.RelativePath, c.Status)), Is.EqualTo(new[]
            {
                ("LooseSprites/ControllerGlyphs.xnb", FileDiffStatus.Added),
                ("LooseSprites/Cursors.xnb", FileDiffStatus.Different),
                ("Strings/Strings.xnb", FileDiffStatus.Same),
            }));

            OverlayManifest manifest = OverlayPlanner.Create(diff, OverlaySelection.SwitchAssetsOnly);

            Assert.That(manifest.SchemaVersion, Is.EqualTo(OverlayPlanner.ManifestSchemaVersion));
            Assert.That(manifest.Mode, Is.EqualTo(OverlayMode.SwitchAssetsOnly));
            Assert.That(manifest.SourceContentDirectory, Is.EqualTo(Path.GetFullPath(sw)));
            Assert.That(manifest.OverlayDirectory, Is.EqualTo("switch/StardewMAPI-nx/Content"));
            Assert.That(manifest.Files.Select(f => f.RelativePath), Is.EqualTo(new[]
            {
                "LooseSprites/ControllerGlyphs.xnb",
                "LooseSprites/Cursors.xnb",
            }));
            Assert.That(manifest.FileCount, Is.EqualTo(2));
            Assert.That(manifest.TotalBytes, Is.EqualTo(25));

            OverlayFileEntry glyphs = manifest.Files[0];
            Assert.That(glyphs.TargetPath, Is.EqualTo("switch/StardewMAPI-nx/Content/LooseSprites/ControllerGlyphs.xnb"));
            Assert.That(glyphs.SizeBytes, Is.EqualTo(12));
            Assert.That(glyphs.Sha256, Is.EqualTo(TestData.Sha256Hex("glyphs-bytes")));
            Assert.That(glyphs.Reasons, Is.EqualTo(new[] { "loose sprites", "controller", "glyph" }));

            OverlayFileEntry cursors = manifest.Files[1];
            Assert.That(cursors.TargetPath, Is.EqualTo("switch/StardewMAPI-nx/Content/LooseSprites/Cursors.xnb"));
            Assert.That(cursors.SizeBytes, Is.EqualTo(13));
            Assert.That(cursors.Sha256, Is.EqualTo(TestData.Sha256Hex("switch-cursor")));
            Assert.That(cursors.Reasons, Is.EqualTo(new[] { "loose sprites", "cursor" }));

            Assert.That(manifest.Files.Any(f => f.RelativePath == "Strings/Strings.xnb"), Is.False,
                "An identical candidate does not need an overlay copy.");
        }
    }

    [Test]
    public void Create_AllSwitchOverrides_IncludesEveryAddedOrDifferentFile()
    {
        (TempDirectory temp, ContentDiffReport diff, _, _) = CreateFixture();
        using (temp)
        {
            OverlayManifest manifest = OverlayPlanner.Create(diff, OverlayMode.AllSwitchOverrides);

            Assert.That(manifest.Mode, Is.EqualTo(OverlayMode.AllSwitchOverrides));
            Assert.That(manifest.Files.Select(f => f.RelativePath), Is.EqualTo(new[]
            {
                "Data/Objects.xnb",
                "Data/Other.xnb",
                "LooseSprites/ControllerGlyphs.xnb",
                "LooseSprites/Cursors.xnb",
            }));
            Assert.That(manifest.TotalBytes, Is.EqualTo(51));
            Assert.That(manifest.Files.Any(f => f.RelativePath == "Strings/Strings.xnb"), Is.False);
            Assert.That(manifest.Files.Any(f => f.RelativePath == "Maps/Farm.xnb"), Is.False);
            Assert.That(manifest.Files.Any(f => f.RelativePath == "Mobile/OnlyPc.xnb"), Is.False);
            Assert.That(manifest.Files.Single(f => f.RelativePath == "LooseSprites/Cursors.xnb").Reasons,
                Is.EqualTo(new[] { "loose sprites", "cursor" }));
            Assert.That(manifest.Files.Single(f => f.RelativePath == "Data/Objects.xnb").Reasons, Is.Empty);
        }
    }

    [Test]
    public void Create_ExplicitList_ResolvesRequestedFilesAndValidatesPaths()
    {
        (TempDirectory temp, ContentDiffReport diff, _, _) = CreateFixture();
        using (temp)
        {
            OverlayManifest manifest = OverlayPlanner.Create(
                diff,
                OverlaySelection.Explicit(["strings/strings.xnb", "Data\\Objects.xnb"]));

            Assert.That(manifest.Mode, Is.EqualTo(OverlayMode.ExplicitList));
            Assert.That(manifest.Files.Select(f => f.RelativePath), Is.EqualTo(new[]
            {
                "Data/Objects.xnb",
                "Strings/Strings.xnb",
            }));
            Assert.That(manifest.Files[0].Reasons, Is.EqualTo(new[] { "explicit" }));
            Assert.That(manifest.Files[1].Reasons, Is.EqualTo(new[] { "explicit", "strings" }));

            Assert.Throws<ArgumentException>(() =>
                OverlayPlanner.Create(diff, OverlaySelection.Explicit(["Data/DoesNotExist.xnb"])));
            Assert.Throws<ArgumentException>(() =>
                OverlayPlanner.Create(diff, OverlaySelection.Explicit(["../escape.xnb"])));
            Assert.Throws<ArgumentException>(() =>
                OverlayPlanner.Create(diff, OverlaySelection.Explicit(["/absolute/Data/Objects.xnb"])));
            Assert.Throws<ArgumentException>(() =>
                OverlayPlanner.Create(diff, OverlaySelection.Explicit(["Data//Objects.xnb"])));
            Assert.Throws<ArgumentException>(() =>
                OverlayPlanner.Create(diff, OverlayMode.ExplicitList));
        }
    }

    [Test]
    public void CopyToPayload_CopiesSelectedFilesPreservingPathsAndWritesManifest()
    {
        (TempDirectory temp, ContentDiffReport diff, _, _) = CreateFixture();
        using (temp)
        {
            string output = temp.CombinePath("payload");
            OverlayManifest manifest = OverlayPlanner.Create(diff, OverlaySelection.SwitchAssetsOnly);

            OverlayCopyResult result = OverlayPlanner.CopyToPayload(manifest, output);

            Assert.That(result.OutputDirectory, Is.EqualTo(Path.GetFullPath(output)));
            Assert.That(result.ContentDirectory, Is.EqualTo(Path.Combine(Path.GetFullPath(output), "switch", "StardewMAPI-nx", "Content")));
            Assert.That(result.ManifestPath, Is.EqualTo(Path.Combine(Path.GetFullPath(output), "overlay-manifest.json")));
            Assert.That(result.CopiedFileCount, Is.EqualTo(2));
            Assert.That(result.CopiedBytes, Is.EqualTo(25));

            Assert.That(File.ReadAllText(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "LooseSprites", "Cursors.xnb")),
                Is.EqualTo("switch-cursor"));
            Assert.That(File.ReadAllText(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "LooseSprites", "ControllerGlyphs.xnb")),
                Is.EqualTo("glyphs-bytes"));
            Assert.That(File.Exists(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "Strings", "Strings.xnb")), Is.False);
            Assert.That(File.Exists(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "Data", "Objects.xnb")), Is.False);
            Assert.That(File.Exists(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "Maps", "Farm.xnb")), Is.False);
            Assert.That(File.Exists(result.ManifestPath), Is.True);

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(result.ManifestPath));
            JsonElement root = document.RootElement;
            Assert.That(root.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("mode").GetString(), Is.EqualTo("SwitchAssetsOnly"));
            Assert.That(root.GetProperty("overlayDirectory").GetString(), Is.EqualTo("switch/StardewMAPI-nx/Content"));
            Assert.That(root.GetProperty("fileCount").GetInt32(), Is.EqualTo(2));
            Assert.That(root.GetProperty("totalBytes").GetInt64(), Is.EqualTo(25));
            JsonElement files = root.GetProperty("files");
            Assert.That(files.GetArrayLength(), Is.EqualTo(2));
            Assert.That(files[0].GetProperty("relativePath").GetString(),
                Is.EqualTo("LooseSprites/ControllerGlyphs.xnb"));
            Assert.That(files[0].GetProperty("targetPath").GetString(),
                Is.EqualTo("switch/StardewMAPI-nx/Content/LooseSprites/ControllerGlyphs.xnb"));
            Assert.That(files[0].GetProperty("sha256").GetString(), Is.EqualTo(TestData.Sha256Hex("glyphs-bytes")));
            Assert.That(files[1].GetProperty("relativePath").GetString(),
                Is.EqualTo("LooseSprites/Cursors.xnb"));

            // Copying again is idempotent and overwrites existing payload files.
            OverlayCopyResult second = OverlayPlanner.CopyToPayload(manifest, output);
            Assert.That(second.CopiedFileCount, Is.EqualTo(2));
            Assert.That(File.ReadAllText(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "LooseSprites", "Cursors.xnb")),
                Is.EqualTo("switch-cursor"));
        }
    }

    [Test]
    public void PlanAndCopy_WithExplicitSelection_WritesOnlyRequestedFiles()
    {
        (TempDirectory temp, ContentDiffReport diff, _, _) = CreateFixture();
        using (temp)
        {
            string output = temp.CombinePath("payload");
            OverlayCopyResult result = OverlayPlanner.PlanAndCopy(
                diff,
                OverlaySelection.Explicit(["Data/Other.xnb"]),
                output);

            Assert.That(result.CopiedFileCount, Is.EqualTo(1));
            Assert.That(File.ReadAllText(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "Data", "Other.xnb")),
                Is.EqualTo("other-switch"));
            Assert.That(File.Exists(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "LooseSprites", "Cursors.xnb")), Is.False);

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(result.ManifestPath));
            Assert.That(document.RootElement.GetProperty("mode").GetString(), Is.EqualTo("ExplicitList"));
            Assert.That(document.RootElement.GetProperty("files")[0].GetProperty("relativePath").GetString(),
                Is.EqualTo("Data/Other.xnb"));
        }
    }

    [Test]
    public void CopyToPayload_RejectsTraversalInManifest()
    {
        (TempDirectory temp, ContentDiffReport diff, _, _) = CreateFixture();
        using (temp)
        {
            OverlayManifest manifest = OverlayPlanner.Create(diff, OverlaySelection.SwitchAssetsOnly);
            OverlayManifest unsafeManifest = manifest with
            {
                Files =
                [
                    new OverlayFileEntry(
                        "../escape.xnb",
                        "switch/StardewMAPI-nx/Content/../escape.xnb",
                        1,
                        new string('0', 64),
                        Array.Empty<string>()),
                ],
            };

            string output = temp.CombinePath("unsafe-output");
            Assert.Throws<ArgumentException>(() => OverlayPlanner.CopyToPayload(unsafeManifest, output));
            Assert.That(File.Exists(temp.CombinePath("escape.xnb")), Is.False);
            Assert.That(File.Exists(Path.Combine(output, "escape.xnb")), Is.False);
            Assert.That(File.Exists(Path.Combine(output, "switch", "StardewMAPI-nx", "escape.xnb")), Is.False);
        }
    }

    [Test]
    public void Create_ExplicitLocaleFile_IsRejectedWhenLocaleVariantsIgnored()
    {
        using var temp = new TempDirectory();
        string pc = temp.CreateDirectory("pc");
        string sw = temp.CreateDirectory("switch");
        temp.WriteText("pc/Strings/Strings.xnb", "base");
        temp.WriteText("switch/Strings/Strings.xnb", "base");
        temp.WriteText("switch/Strings/Strings.de-DE.xnb", "de");

        ContentDiffReport diff = ContentDiffService.Compare(
            pc,
            sw,
            new ContentDiffOptions { IgnoreLocaleVariants = true });

        Assert.Throws<ArgumentException>(() =>
            OverlayPlanner.Create(diff, OverlaySelection.Explicit(["Strings/Strings.de-DE.xnb"])));
    }
}
