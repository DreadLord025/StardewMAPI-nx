using System.Globalization;
using System.Text.Json;
using NUnit.Framework;
using StardewMAPI.Nx.SwitchAssets.Cli;

namespace StardewMAPI.Nx.SwitchAssets.Tests;

[TestFixture]
public sealed class CliAppTests
{
    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApp.Run(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static (TempDirectory Temp, string Pc, string Switch) CreateContentFixture()
    {
        var temp = new TempDirectory();
        string pc = temp.CreateDirectory("pc");
        string sw = temp.CreateDirectory("switch");

        temp.WriteText("pc/LooseSprites/Cursors.xnb", "pc-cursor");
        temp.WriteText("pc/Data/Objects.xnb", "same-objects");

        temp.WriteText("switch/LooseSprites/Cursors.xnb", "switch-cursor");
        temp.WriteText("switch/LooseSprites/ControllerGlyphs.xnb", "glyphs-bytes");
        temp.WriteText("switch/Data/Objects.xnb", "same-objects");
        temp.WriteText("switch/Data/Other.xnb", "other-switch");
        return (temp, pc, sw);
    }

    [Test]
    public void Diff_WithJsonAndCandidates_WritesReportAndPrintsSummary()
    {
        (TempDirectory temp, string pc, string sw) = CreateContentFixture();
        using (temp)
        {
            string jsonPath = temp.CombinePath("out/diff.json");

            (int exitCode, string stdout, string stderr) = RunCli(
                "diff", "--pc", pc, "--switch", sw, "--json", jsonPath, "--candidates");

            Assert.That(exitCode, Is.EqualTo(0), stderr);
            Assert.That(stderr, Is.Empty);
            Assert.That(stdout, Does.Contain("Candidates: 2 switch-specific path candidate(s)"));
            Assert.That(stdout, Does.Contain("LooseSprites/ControllerGlyphs.xnb"));
            Assert.That(stdout, Does.Contain("loose sprites, controller, glyph"));
            Assert.That(stdout, Does.Contain("LooseSprites/Cursors.xnb"));
            Assert.That(stdout, Does.Contain("JSON report:"));
            Assert.That(File.Exists(jsonPath), Is.True);

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(jsonPath));
            JsonElement root = document.RootElement;
            Assert.That(root.GetProperty("addedFiles").EnumerateArray().Select(e => e.GetString()),
                Is.EquivalentTo(new[] { "Data/Other.xnb", "LooseSprites/ControllerGlyphs.xnb" }));
            Assert.That(root.GetProperty("differentFiles").EnumerateArray().Select(e => e.GetString()),
                Is.EqualTo(new[] { "LooseSprites/Cursors.xnb" }));
            Assert.That(root.GetProperty("candidates").GetArrayLength(), Is.EqualTo(2));
            Assert.That(root.GetProperty("folders").GetArrayLength(), Is.EqualTo(2));
        }
    }

    [Test]
    public void Diff_WithoutCandidatesFlag_DoesNotListCandidateDetails()
    {
        (TempDirectory temp, string pc, string sw) = CreateContentFixture();
        using (temp)
        {
            (int exitCode, string stdout, string stderr) = RunCli("diff", "--pc", pc, "--switch", sw);

            Assert.That(exitCode, Is.EqualTo(0), stderr);
            Assert.That(stdout, Does.Contain("Candidates: 2"));
            Assert.That(stdout, Does.Contain("Use --candidates to list candidate files."));
            Assert.That(stdout, Does.Not.Contain("[Added]"));
        }
    }

    [Test]
    public void Plan_DefaultMode_CopiesSwitchCandidatesAndWritesManifest()
    {
        (TempDirectory temp, string pc, string sw) = CreateContentFixture();
        using (temp)
        {
            string output = temp.CombinePath("payload");

            (int exitCode, string stdout, string stderr) = RunCli(
                "plan", "--pc", pc, "--switch", sw, "--output", output);

            Assert.That(exitCode, Is.EqualTo(0), stderr);
            Assert.That(stdout, Does.Contain("Mode: SwitchAssetsOnly"));
            Assert.That(stdout, Does.Contain("Overlay: copied 2 file(s)"));

            string cursorsPath = Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "LooseSprites", "Cursors.xnb");
            string glyphsPath = Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "LooseSprites", "ControllerGlyphs.xnb");
            Assert.That(File.ReadAllText(cursorsPath), Is.EqualTo("switch-cursor"));
            Assert.That(File.ReadAllText(glyphsPath), Is.EqualTo("glyphs-bytes"));
            Assert.That(File.Exists(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "Data", "Other.xnb")), Is.False);

            string manifestPath = Path.Combine(output, "overlay-manifest.json");
            Assert.That(File.Exists(manifestPath), Is.True);
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            Assert.That(document.RootElement.GetProperty("mode").GetString(), Is.EqualTo("SwitchAssetsOnly"));
            Assert.That(document.RootElement.GetProperty("files").GetArrayLength(), Is.EqualTo(2));
        }
    }

    [Test]
    public void Plan_AllSwitchOverrides_CopiesAllAddedAndDifferentFiles()
    {
        (TempDirectory temp, string pc, string sw) = CreateContentFixture();
        using (temp)
        {
            string output = temp.CombinePath("payload");

            (int exitCode, string stdout, string stderr) = RunCli(
                "plan", "--pc", pc, "--switch", sw, "--output", output, "--mode", "AllSwitchOverrides");

            Assert.That(exitCode, Is.EqualTo(0), stderr);
            Assert.That(stdout, Does.Contain("Mode: AllSwitchOverrides"));
            Assert.That(stdout, Does.Contain("Overlay: copied 3 file(s)"));
            Assert.That(File.ReadAllText(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "Data", "Other.xnb")),
                Is.EqualTo("other-switch"));
            Assert.That(File.Exists(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "Data", "Objects.xnb")), Is.False,
                "Identical files are not copied in AllSwitchOverrides mode.");
        }
    }

    [Test]
    public void Plan_ExplicitList_RequiresExplicitOptionAndCopiesOnlyRequestedFile()
    {
        (TempDirectory temp, string pc, string sw) = CreateContentFixture();
        using (temp)
        {
            string output = temp.CombinePath("payload");

            (int missingExit, _, string missingErr) = RunCli(
                "plan", "--pc", pc, "--switch", sw, "--output", output, "--mode", "ExplicitList");
            Assert.That(missingExit, Is.EqualTo(2));
            Assert.That(missingErr, Does.Contain("--explicit"));

            (int exitCode, string stdout, string stderr) = RunCli(
                "plan", "--pc", pc, "--switch", sw, "--output", output,
                "--mode", "ExplicitList", "--explicit", "Data/Other.xnb");

            Assert.That(exitCode, Is.EqualTo(0), stderr);
            Assert.That(stdout, Does.Contain("Mode: ExplicitList"));
            Assert.That(stdout, Does.Contain("Overlay: copied 1 file(s)"));
            Assert.That(File.ReadAllText(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "Data", "Other.xnb")),
                Is.EqualTo("other-switch"));
            Assert.That(File.Exists(Path.Combine(output, "switch", "StardewMAPI-nx", "Content", "LooseSprites", "Cursors.xnb")), Is.False);
        }
    }

    [Test]
    public void Plan_InvalidOptions_ReturnUsageErrors()
    {
        (TempDirectory temp, string pc, string sw) = CreateContentFixture();
        using (temp)
        {
            (int badModeExit, _, string badModeErr) = RunCli(
                "plan", "--pc", pc, "--switch", sw, "--output", temp.CombinePath("out"), "--mode", "Nope");
            Assert.That(badModeExit, Is.EqualTo(2));
            Assert.That(badModeErr, Does.Contain("Unknown overlay mode"));

            (int explicitExit, _, string explicitErr) = RunCli(
                "plan", "--pc", pc, "--switch", sw, "--output", temp.CombinePath("out"),
                "--mode", "SwitchAssetsOnly", "--explicit", "Data/Other.xnb");
            Assert.That(explicitExit, Is.EqualTo(2));
            Assert.That(explicitErr, Does.Contain("--explicit"));

            (int unknownOptionExit, _, _) = RunCli("diff", "--pc", pc, "--switch", sw, "--bogus");
            Assert.That(unknownOptionExit, Is.EqualTo(2));
        }
    }

    [Test]
    public void XnbInspect_PrintsHeaderFieldsAndReturnsFailureForInvalidFile()
    {
        using var temp = new TempDirectory();
        string validPath = temp.WriteBytes(
            "Content/LooseSprites/Cursors.xnb",
            TestData.CreateXnb('S', version: 5, flags: 0x81, declaredSize: 50, decompressedSize: 400, actualLength: 50));
        string invalidPath = temp.WriteText("Content/Bad.xnb", "not-an-xnb-file");

        (int validExit, string validOut, string validErr) = RunCli("xnb", "inspect", validPath);

        Assert.That(validExit, Is.EqualTo(0), validErr);
        Assert.That(validErr, Is.Empty);
        Assert.That(validOut, Does.Contain("Platform: S (Nintendo Switch)"));
        Assert.That(validOut, Does.Contain("Compression: Lzx"));
        Assert.That(validOut, Does.Contain("CompressedSize: 50"));
        Assert.That(validOut, Does.Contain("DecompressedSize: 400"));
        Assert.That(validOut, Does.Contain("SizeMatches: yes"));
        Assert.That(validOut, Does.Contain("never decompresses payloads"));

        (int mixedExit, string mixedOut, string mixedErr) = RunCli("xnb", "inspect", validPath, invalidPath);

        Assert.That(mixedExit, Is.EqualTo(1));
        Assert.That(mixedOut, Does.Contain("Nintendo Switch"));
        Assert.That(mixedErr, Does.Contain("error:"));

        (int usageExit, _, string usageErr) = RunCli("xnb", "inspect");
        Assert.That(usageExit, Is.EqualTo(2));
        Assert.That(usageErr, Does.Contain("at least one XNB file"));
    }

    [Test]
    public void NspList_PrintsEntriesAndExtractHelpDocumentsExternalTools()
    {
        using var temp = new TempDirectory();
        byte[] container = TestData.CreatePfs0(
        [
            ("0100d870045b60000000000000000001.nca", new byte[] { 1, 2, 3, 4, 5 }),
            ("0100d870045b60000000000000000003.tik", new byte[] { 9, 8 }),
        ]);
        string nspPath = temp.WriteBytes("sample.nsp", container);

        (int listExit, string listOut, string listErr) = RunCli("nsp", "list", nspPath);

        Assert.That(listExit, Is.EqualTo(0), listErr);
        Assert.That(listOut, Does.Contain("Container: PFS0"));
        Assert.That(listOut, Does.Contain("Files: 2 (NCAs: 1)"));
        Assert.That(listOut, Does.Contain("0100d870045b60000000000000000001.nca"));
        Assert.That(listOut, Does.Contain("0100d870045b60000000000000000003.tik"));
        Assert.That(listOut, Does.Contain("extract-help"));

        (int guideExit, string guideOut, string guideErr) = RunCli("nsp", "extract-help");

        Assert.That(guideExit, Is.EqualTo(0), guideErr);
        Assert.That(guideOut, Does.Contain("hactool"));
        Assert.That(guideOut, Does.Contain("nxdt"));
        Assert.That(guideOut, Does.Contain("not bundled"));
        Assert.That(guideOut, Does.Contain("--romfsdir"));

        (int missingExit, _, string missingErr) = RunCli("nsp", "list", temp.GetPath("missing.nsp"));
        Assert.That(missingExit, Is.EqualTo(1));
        Assert.That(missingErr, Does.Contain("error:"));
    }

    [Test]
    public void Glyphs_BuildsUserContentOverlayAndHandlesUsageErrors()
    {
        using var temp = new TempDirectory();
        string content = temp.CreateDirectory("content");
        temp.WriteBytes("content/LooseSprites/ControllerMaps.xnb", CreateControllerMapsFixture());
        temp.WriteText("content/ContentHashes.json", "{\"LooseSprites/ControllerMaps.xnb\":\"00000000000000000000000000000000\"}");
        string output = temp.CombinePath("glyph-overlay");

        (int exitCode, string stdout, string stderr) = RunCli("glyphs", "--content", content, "--output", output);

        Assert.That(exitCode, Is.EqualTo(0), stderr);
        Assert.That(stderr, Is.Empty);
        Assert.That(stdout, Does.Contain("Layout: switch-band-logical-ab-swap"));
        Assert.That(stdout, Does.Contain("ControllerMaps sheets: 1"));
        Assert.That(stdout, Does.Contain("ContentHashes.json: 1 entries"));
        Assert.That(File.Exists(Path.Combine(output, "LooseSprites", "ControllerMaps.xnb")), Is.True);
        Assert.That(File.Exists(Path.Combine(output, "ContentHashes.json")), Is.True);
        Assert.That(File.Exists(output + ".controller-glyphs.json"), Is.True);

        (int conflictExit, _, string conflictErr) = RunCli("glyphs", "--content", content, "--output", output);
        Assert.That(conflictExit, Is.EqualTo(1));
        Assert.That(conflictErr, Does.Contain("--force"));

        (int forceExit, _, string forceErr) = RunCli("glyphs", "--content", content, "--output", output, "--force");
        Assert.That(forceExit, Is.EqualTo(0), forceErr);

        (int missingExit, _, string missingErr) = RunCli("glyphs", "--content", content);
        Assert.That(missingExit, Is.EqualTo(2));
        Assert.That(missingErr, Does.Contain("--output"));

        (int helpExit, string helpOut, _) = RunCli("glyphs", "--help");
        Assert.That(helpExit, Is.EqualTo(0));
        Assert.That(helpOut, Does.Contain("--switch-content"));
    }

    private static byte[] CreateControllerMapsFixture()
    {
        const int width = 841;
        const int height = 1152;
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(i / 4 / width / 288);
            pixels[i + 3] = 255;
        }

        const string reader = "Microsoft.Xna.Framework.Content.Texture2DReader, MonoGame.Framework, Version=3.8.0.1641, Culture=neutral, PublicKeyToken=null";
        byte[] readerBytes = System.Text.Encoding.UTF8.GetBytes(reader);
        using var payload = new MemoryStream();
        payload.WriteByte(1);
        payload.WriteByte((byte)readerBytes.Length);
        payload.Write(readerBytes, 0, readerBytes.Length);
        WriteInt32(payload, 0);
        payload.WriteByte(0);
        payload.WriteByte(1);
        WriteInt32(payload, 0);
        WriteInt32(payload, width);
        WriteInt32(payload, height);
        WriteInt32(payload, 1);
        WriteInt32(payload, pixels.Length);
        payload.Write(pixels, 0, pixels.Length);
        byte[] payloadBytes = payload.ToArray();

        byte[] xnb = new byte[10 + payloadBytes.Length];
        xnb[0] = (byte)'X';
        xnb[1] = (byte)'N';
        xnb[2] = (byte)'B';
        xnb[3] = (byte)'w';
        xnb[4] = 5;
        xnb[5] = 0x01;
        BitConverter.TryWriteBytes(xnb.AsSpan(6, 4), (uint)xnb.Length);
        payloadBytes.CopyTo(xnb, 10);
        return xnb;

        static void WriteInt32(Stream stream, int value)
        {
            Span<byte> buffer = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
            stream.Write(buffer);
        }
    }

    [Test]
    public void HelpAndUnknownCommands_ReturnExpectedExitCodes()
    {
        (int noArgsExit, _, string noArgsErr) = RunCli();
        Assert.That(noArgsExit, Is.EqualTo(2));
        Assert.That(noArgsErr, Does.Contain("Usage:"));

        (int helpExit, string helpOut, _) = RunCli("--help");
        Assert.That(helpExit, Is.EqualTo(0));
        Assert.That(helpOut, Does.Contain("diff --pc"));
        Assert.That(helpOut, Does.Contain("nsp extract-help"));
        Assert.That(helpOut, Does.Contain("glyphs --content"));

        (int unknownExit, _, string unknownErr) = RunCli("bogus-command");
        Assert.That(unknownExit, Is.EqualTo(2));
        Assert.That(unknownErr, Does.Contain("Unknown command"));
    }
}
