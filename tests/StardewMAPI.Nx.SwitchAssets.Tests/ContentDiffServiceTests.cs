using NUnit.Framework;

namespace StardewMAPI.Nx.SwitchAssets.Tests;

[TestFixture]
public sealed class ContentDiffServiceTests
{
    [Test]
    public void Compare_ClassifiesAddedRemovedCommonSameAndDifferentFiles()
    {
        using var temp = new TempDirectory();
        string pc = temp.CreateDirectory("pc");
        string sw = temp.CreateDirectory("switch");

        temp.WriteText("pc/Data/Objects.xnb", "same-objects");
        temp.WriteText("pc/LooseSprites/Cursors.xnb", "pc-cursor");
        temp.WriteText("pc/Maps/Farm.xnb", "pc-farm");
        temp.WriteText("pc/Data/OnlyPc.xnb", "pc-only");

        temp.WriteText("switch/Data/Objects.xnb", "same-objects");
        temp.WriteText("switch/LooseSprites/Cursors.xnb", "switch-cursor-123");
        temp.WriteText("switch/LooseSprites/ControllerGlyphs.xnb", "glyphs");
        temp.WriteText("switch/Strings/Strings.xnb", "switch-strings");
        temp.WriteText("switch/Data/Extra.xnb", "sw");

        ContentDiffReport report = ContentDiffService.Compare(pc, sw);

        Assert.That(report.PcContentDirectory, Is.EqualTo(Path.GetFullPath(pc)));
        Assert.That(report.SwitchContentDirectory, Is.EqualTo(Path.GetFullPath(sw)));
        Assert.That(report.Options, Is.EqualTo(ContentDiffOptions.Default));

        Assert.That(report.AddedFiles, Is.EqualTo(new[]
        {
            "Data/Extra.xnb",
            "LooseSprites/ControllerGlyphs.xnb",
            "Strings/Strings.xnb",
        }));
        Assert.That(report.RemovedFiles, Is.EqualTo(new[]
        {
            "Data/OnlyPc.xnb",
            "Maps/Farm.xnb",
        }));
        Assert.That(report.CommonFiles, Is.EqualTo(new[]
        {
            "Data/Objects.xnb",
            "LooseSprites/Cursors.xnb",
        }));
        Assert.That(report.SameFiles, Is.EqualTo(new[] { "Data/Objects.xnb" }));
        Assert.That(report.DifferentFiles, Is.EqualTo(new[] { "LooseSprites/Cursors.xnb" }));

        Assert.That(report.TotalPcBytes, Is.EqualTo(35));
        Assert.That(report.TotalSwitchBytes, Is.EqualTo(51));
        Assert.That(report.AddedBytes, Is.EqualTo(22));
        Assert.That(report.RemovedBytes, Is.EqualTo(14));
        Assert.That(report.SameBytes, Is.EqualTo(12));
        Assert.That(report.DifferentPcBytes, Is.EqualTo(9));
        Assert.That(report.DifferentSwitchBytes, Is.EqualTo(17));
        Assert.That(report.IgnoredLocaleFileCount, Is.EqualTo(0));

        Assert.That(report.Candidates.Select(c => c.RelativePath), Is.EqualTo(new[]
        {
            "LooseSprites/ControllerGlyphs.xnb",
            "LooseSprites/Cursors.xnb",
            "Strings/Strings.xnb",
        }));

        AssetCandidate controllerGlyphs = report.Candidates[0];
        Assert.That(controllerGlyphs.Status, Is.EqualTo(FileDiffStatus.Added));
        Assert.That(controllerGlyphs.SizeBytes, Is.EqualTo(6));
        Assert.That(controllerGlyphs.Sha256, Is.EqualTo(TestData.Sha256Hex("glyphs")));
        Assert.That(controllerGlyphs.MatchReasons, Is.EqualTo(new[] { "loose sprites", "controller", "glyph" }));
        Assert.That(controllerGlyphs.IsChangedFromPc, Is.True);

        AssetCandidate cursors = report.Candidates[1];
        Assert.That(cursors.Status, Is.EqualTo(FileDiffStatus.Different));
        Assert.That(cursors.SizeBytes, Is.EqualTo(17));
        Assert.That(cursors.Sha256, Is.EqualTo(TestData.Sha256Hex("switch-cursor-123")));
        Assert.That(cursors.MatchReasons, Is.EqualTo(new[] { "loose sprites", "cursor" }));

        AssetCandidate strings = report.Candidates[2];
        Assert.That(strings.Status, Is.EqualTo(FileDiffStatus.Added));
        Assert.That(strings.MatchReasons, Is.EqualTo(new[] { "strings" }));

        Assert.That(report.Folders.Select(f => f.TopLevelFolder), Is.EqualTo(new[]
        {
            "Data",
            "LooseSprites",
            "Maps",
            "Strings",
        }));

        FolderDiffSummary data = report.Folders[0];
        Assert.That(data.AddedFiles, Is.EqualTo(1));
        Assert.That(data.RemovedFiles, Is.EqualTo(1));
        Assert.That(data.SameFiles, Is.EqualTo(1));
        Assert.That(data.DifferentFiles, Is.EqualTo(0));
        Assert.That(data.AddedBytes, Is.EqualTo(2));
        Assert.That(data.RemovedBytes, Is.EqualTo(7));
        Assert.That(data.SameBytes, Is.EqualTo(12));
        Assert.That(data.CommonFiles, Is.EqualTo(1));

        FolderDiffSummary looseSprites = report.Folders[1];
        Assert.That(looseSprites.AddedFiles, Is.EqualTo(1));
        Assert.That(looseSprites.AddedBytes, Is.EqualTo(6));
        Assert.That(looseSprites.DifferentFiles, Is.EqualTo(1));
        Assert.That(looseSprites.DifferentPcBytes, Is.EqualTo(9));
        Assert.That(looseSprites.DifferentSwitchBytes, Is.EqualTo(17));

        FolderDiffSummary maps = report.Folders[2];
        Assert.That(maps.RemovedFiles, Is.EqualTo(1));
        Assert.That(maps.RemovedBytes, Is.EqualTo(7));

        FolderDiffSummary stringsFolder = report.Folders[3];
        Assert.That(stringsFolder.AddedFiles, Is.EqualTo(1));
        Assert.That(stringsFolder.AddedBytes, Is.EqualTo(14));
    }

    [Test]
    public void Compare_WithIgnoreLocaleVariants_ExcludesLocalizedFilesAndTracksIgnoredCount()
    {
        using var temp = new TempDirectory();
        string pc = temp.CreateDirectory("pc");
        string sw = temp.CreateDirectory("switch");

        temp.WriteText("pc/Data/Objects.xnb", "obj");
        temp.WriteText("pc/Strings/Strings.xnb", "base");
        temp.WriteText("pc/Strings/Strings.de-DE.xnb", "de-pc");
        temp.WriteText("pc/Strings/Strings.fr-FR.xnb", "fr-pc");

        temp.WriteText("switch/Data/Objects.xnb", "obj");
        temp.WriteText("switch/Strings/Strings.xnb", "base");
        temp.WriteText("switch/Strings/Strings.de-DE.xnb", "de-switch");
        temp.WriteText("switch/Strings/Strings.ja-JP.xnb", "ja-switch");

        ContentDiffReport withLocales = ContentDiffService.Compare(pc, sw);
        Assert.That(withLocales.AddedFiles, Is.EqualTo(new[] { "Strings/Strings.ja-JP.xnb" }));
        Assert.That(withLocales.RemovedFiles, Is.EqualTo(new[] { "Strings/Strings.fr-FR.xnb" }));
        Assert.That(withLocales.DifferentFiles, Is.EqualTo(new[] { "Strings/Strings.de-DE.xnb" }));
        Assert.That(withLocales.CommonFiles, Is.EqualTo(new[]
        {
            "Data/Objects.xnb",
            "Strings/Strings.de-DE.xnb",
            "Strings/Strings.xnb",
        }));
        Assert.That(withLocales.Candidates.Count, Is.EqualTo(3));
        Assert.That(withLocales.Candidates.Single(c => c.RelativePath == "Strings/Strings.de-DE.xnb").Status,
            Is.EqualTo(FileDiffStatus.Different));

        ContentDiffReport ignored = ContentDiffService.Compare(
            pc,
            sw,
            new ContentDiffOptions { IgnoreLocaleVariants = true });

        Assert.That(ignored.Options.IgnoreLocaleVariants, Is.True);
        Assert.That(ignored.AddedFiles, Is.Empty);
        Assert.That(ignored.RemovedFiles, Is.Empty);
        Assert.That(ignored.CommonFiles, Is.EqualTo(new[]
        {
            "Data/Objects.xnb",
            "Strings/Strings.xnb",
        }));
        Assert.That(ignored.SameFiles, Is.EqualTo(new[]
        {
            "Data/Objects.xnb",
            "Strings/Strings.xnb",
        }));
        Assert.That(ignored.DifferentFiles, Is.Empty);
        Assert.That(ignored.Candidates.Count, Is.EqualTo(1));
        Assert.That(ignored.Candidates[0].RelativePath, Is.EqualTo("Strings/Strings.xnb"));
        Assert.That(ignored.Candidates[0].Status, Is.EqualTo(FileDiffStatus.Same));
        Assert.That(ignored.Candidates[0].IsChangedFromPc, Is.False);
        Assert.That(ignored.IgnoredLocaleFileCount, Is.EqualTo(3));
        Assert.That(ignored.TotalPcBytes, Is.EqualTo(7));
        Assert.That(ignored.TotalSwitchBytes, Is.EqualTo(7));
        Assert.That(ignored.Folders.Select(f => f.TopLevelFolder), Is.EqualTo(new[]
        {
            "Data",
            "Strings",
        }));
    }

    [Test]
    public void Compare_DetectsAllPathHeuristicCategories()
    {
        using var temp = new TempDirectory();
        string pc = temp.CreateDirectory("pc");
        string sw = temp.CreateDirectory("switch");

        temp.WriteText("pc/Mobile/OnlyPc.xnb", "pc-only-mobile");

        var expectedReasons = new Dictionary<string, string[]>
        {
            ["LooseSprites/Abigail.xnb"] = ["loose sprites"],
            ["Data/ControllerMaps.xnb"] = ["controller"],
            ["Data/Glyphs.xnb"] = ["glyph"],
            ["Misc/Cursors.png"] = ["cursor"],
            ["UI/Buttons.png"] = ["buttons"],
            ["Mobile/Controls.xnb"] = ["mobile"],
            ["Switch/Extra.xnb"] = ["switch"],
            ["Data/GamepadLayout.xnb"] = ["gamepad"],
            ["Strings/Strings.xnb"] = ["strings"],
        };

        foreach (string path in expectedReasons.Keys)
        {
            temp.WriteText($"switch/{path}", "x");
        }

        temp.WriteText("switch/Data/Objects.xnb", "x");
        temp.WriteText("switch/Maps/Farm.xnb", "x");

        ContentDiffReport report = ContentDiffService.Compare(pc, sw);
        var candidates = report.Candidates.ToDictionary(
            candidate => candidate.RelativePath,
            candidate => candidate.MatchReasons.ToArray(),
            StringComparer.Ordinal);

        Assert.That(candidates.Keys, Is.EquivalentTo(expectedReasons.Keys));
        foreach ((string path, string[] reasons) in expectedReasons)
        {
            Assert.That(candidates[path], Is.EqualTo(reasons), $"Reasons for {path}");
        }

        Assert.That(candidates.ContainsKey("Data/Objects.xnb"), Is.False);
        Assert.That(candidates.ContainsKey("Maps/Farm.xnb"), Is.False);
        Assert.That(candidates.ContainsKey("Mobile/OnlyPc.xnb"), Is.False,
            "PC-only files cannot be Switch overlay candidates.");
    }

    [TestCase("Strings/Strings.de-DE.xnb", true)]
    [TestCase("Strings/Strings.fr-FR.xnb", true)]
    [TestCase("Strings/Strings.ja-JP.xnb", true)]
    [TestCase("Strings/Strings.zh-CN.xnb", true)]
    [TestCase("Strings/Strings.pt-BR.xnb", true)]
    [TestCase("Strings/Strings.de.xnb", true)]
    [TestCase("Data/Objects.en-US.xnb", true)]
    [TestCase("Localization/ru-RU/UI.xnb", true)]
    [TestCase("Data/Objects.xnb", false)]
    [TestCase("LooseSprites/Cursors.xnb", false)]
    [TestCase("Data/v1.0.xnb", false)]
    [TestCase("Localization/UI/UI.xnb", false)]
    [TestCase("Data/Objects", false)]
    public void IsLocaleVariant_DetectsKnownLocalePatterns(string path, bool expected)
    {
        Assert.That(AssetPathHeuristics.IsLocaleVariant(path), Is.EqualTo(expected));
    }

    [Test]
    public void Compare_SameDirectory_HasNoDifferences()
    {
        using var temp = new TempDirectory();
        string content = temp.CreateDirectory("content");
        temp.WriteText("content/Data/Objects.xnb", "same");
        temp.WriteText("content/LooseSprites/Cursors.xnb", "cursor");

        ContentDiffReport report = ContentDiffService.Compare(content, content);

        Assert.That(report.AddedFiles, Is.Empty);
        Assert.That(report.RemovedFiles, Is.Empty);
        Assert.That(report.DifferentFiles, Is.Empty);
        Assert.That(report.SameFiles, Is.EqualTo(new[]
        {
            "Data/Objects.xnb",
            "LooseSprites/Cursors.xnb",
        }));
        Assert.That(report.Candidates.Count, Is.EqualTo(1));
        Assert.That(report.Candidates[0].Status, Is.EqualTo(FileDiffStatus.Same));
    }

    [Test]
    public void Compare_RootLevelFiles_AreGroupedUnderRootFolderLabel()
    {
        using var temp = new TempDirectory();
        string pc = temp.CreateDirectory("pc");
        string sw = temp.CreateDirectory("switch");
        temp.WriteText("pc/root.xnb", "pc");
        temp.WriteText("switch/root.xnb", "switch");

        ContentDiffReport report = ContentDiffService.Compare(pc, sw);

        Assert.That(report.DifferentFiles, Is.EqualTo(new[] { "root.xnb" }));
        Assert.That(report.Folders.Count, Is.EqualTo(1));
        Assert.That(report.Folders[0].TopLevelFolder, Is.EqualTo(ContentDiffReport.RootFolderName));
        Assert.That(report.Folders[0].DifferentFiles, Is.EqualTo(1));
    }

    [Test]
    public void Compare_MissingDirectory_ThrowsDirectoryNotFound()
    {
        using var temp = new TempDirectory();
        string existing = temp.CreateDirectory("content");

        Assert.Throws<DirectoryNotFoundException>(() =>
            ContentDiffService.Compare(temp.GetPath("missing"), existing));
        Assert.Throws<DirectoryNotFoundException>(() =>
            ContentDiffService.Compare(existing, temp.GetPath("missing")));
    }
}
