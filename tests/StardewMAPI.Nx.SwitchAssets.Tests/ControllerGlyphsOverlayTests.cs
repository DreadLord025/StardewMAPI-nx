using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using StardewMAPI.Nx.Xnb;

namespace StardewMAPI.Nx.SwitchAssets.Tests;

[TestFixture]
public sealed class ControllerGlyphsOverlayTests
{
    private const int Width = 841;
    private const int Height = 1152;
    private const string TextureReader = "Microsoft.Xna.Framework.Content.Texture2DReader, MonoGame.Framework, Version=3.8.0.1641, Culture=neutral, PublicKeyToken=null";

    private static byte[] BuildSheetPixels(byte marker)
    {
        byte[] pixels = new byte[Width * Height * 4];
        for (int band = 0; band < 4; band++)
        {
            for (int y = 0; y < 288; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int i = ((band * 288) + y) * Width * 4 + (x * 4);
                    pixels[i] = (byte)(marker + band);
                    pixels[i + 1] = (byte)(x & 0xFF);
                    pixels[i + 2] = (byte)(y & 0xFF);
                    pixels[i + 3] = 255;
                }
            }
        }

        return pixels;
    }

    private static byte[] BuildSheetXnb(byte marker, char platform = 'w')
    {
        byte[] pixels = BuildSheetPixels(marker);
        using var payload = new MemoryStream();
        Write7Bit(payload, 1);
        byte[] readerBytes = Encoding.UTF8.GetBytes(TextureReader);
        Write7Bit(payload, readerBytes.Length);
        payload.Write(readerBytes, 0, readerBytes.Length);
        WriteInt32(payload, 0);
        Write7Bit(payload, 0);
        Write7Bit(payload, 1);
        WriteInt32(payload, 0);
        WriteInt32(payload, Width);
        WriteInt32(payload, Height);
        WriteInt32(payload, 1);
        WriteInt32(payload, pixels.Length);
        payload.Write(pixels, 0, pixels.Length);
        byte[] payloadBytes = payload.ToArray();

        byte[] xnb = new byte[10 + payloadBytes.Length];
        xnb[0] = (byte)'X';
        xnb[1] = (byte)'N';
        xnb[2] = (byte)'B';
        xnb[3] = (byte)platform;
        xnb[4] = 5;
        xnb[5] = 0x01;
        BinaryPrimitives.WriteUInt32LittleEndian(xnb.AsSpan(6, 4), (uint)xnb.Length);
        payloadBytes.CopyTo(xnb, 10);
        return xnb;
    }

    private static void Write7Bit(Stream stream, int value)
    {
        uint v = (uint)value;
        while (v >= 0x80)
        {
            stream.WriteByte((byte)(v | 0x80));
            v >>= 7;
        }

        stream.WriteByte((byte)v);
    }

    private static void WriteInt32(Stream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static (TempDirectory Temp, string Content, string SwitchContent) CreateFixture()
    {
        var temp = new TempDirectory();
        string content = temp.CreateDirectory("content");
        string switchContent = temp.CreateDirectory("switch-content");
        temp.WriteBytes("content/LooseSprites/ControllerMaps.xnb", BuildSheetXnb(0x10));
        temp.WriteBytes("content/LooseSprites/ControllerMaps.de-DE.xnb", BuildSheetXnb(0x20));
        temp.WriteBytes("content/Data/Objects.xnb", new byte[] { 1, 2, 3 });
        temp.WriteText(
            "content/ContentHashes.json",
            "{\"Data/Objects.xnb\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\",\"LooseSprites/ControllerMaps.xnb\":\"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB\",\"LooseSprites/ControllerMaps.de-DE.xnb\":\"CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC\"}");
        return (temp, content, switchContent);
    }

    private static XnbTexture2D ReadOutput(TempDirectory temp, string relativePath) =>
        XnbTexture2D.Read(temp.GetPath(relativePath)).Value;

    private static byte[] PixelAt(XnbTexture2D texture, int x, int y)
    {
        int i = (y * texture.Width + x) * 4;
        return [texture.Pixels[i], texture.Pixels[i + 1], texture.Pixels[i + 2], texture.Pixels[i + 3]];
    }

    [Test]
    public void Create_DesktopOnly_RemapsBand0LogicalSlots_KeepsBand2Physical_AndUpdatesHashes()
    {
        (TempDirectory temp, string content, _) = CreateFixture();
        using (temp)
        {
            string output = temp.CombinePath("glyph-overlay");
            ControllerGlyphsReport report = ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = content,
                OutputDirectory = output,
            });

            Assert.That(report.Layout, Is.EqualTo(ControllerGlyphsOverlay.LayoutName));
            Assert.That(report.SheetWidth, Is.EqualTo(841));
            Assert.That(report.SheetHeight, Is.EqualTo(1152));
            Assert.That(report.SwitchBandY, Is.EqualTo(576));
            Assert.That(report.GlyphRowY, Is.EqualTo(260));
            Assert.That(report.Files.Select(file => file.RelativePath), Is.EqualTo(new[]
            {
                "LooseSprites/ControllerMaps.xnb",
                "LooseSprites/ControllerMaps.de-DE.xnb",
            }));
            Assert.That(report.Files.All(file => file.Source == "desktop-switch-band" && !file.Band2FromSwitchContent), Is.True);
            Assert.That(report.Warnings, Is.Empty);
            Assert.That(report.ContentHashesEntryCount, Is.EqualTo(3));

            XnbTexture2D baseOut = ReadOutput(temp, "glyph-overlay/LooseSprites/ControllerMaps.xnb");
            XnbTexture2D baseDesktop = XnbTexture2D.Read(temp.GetPath("content/LooseSprites/ControllerMaps.xnb")).Value;
            Assert.That(baseOut.Header.Compression, Is.EqualTo(StardewMAPI.Nx.Xnb.XnbCompression.None));
            Assert.That(baseOut.Header.PlatformIdentifier, Is.EqualTo("w"));
            Assert.That(baseOut.Header.Version, Is.EqualTo(5));
            Assert.That(baseOut.Header.Flags, Is.EqualTo(0x01));
            Assert.That(baseOut.Width, Is.EqualTo(Width));
            Assert.That(baseOut.Height, Is.EqualTo(Height));

            Assert.That(PixelAt(baseOut, 100, 100), Is.EqualTo(PixelAt(baseDesktop, 100, 576 + 100)));
            Assert.That(PixelAt(baseOut, 541, 260), Is.EqualTo(PixelAt(baseDesktop, 569, 576 + 260)));
            Assert.That(PixelAt(baseOut, 569, 260), Is.EqualTo(PixelAt(baseDesktop, 541, 576 + 260)));
            Assert.That(PixelAt(baseOut, 540, 260), Is.EqualTo(PixelAt(baseDesktop, 540, 576 + 260)));
            Assert.That(PixelAt(baseOut, 597, 260), Is.EqualTo(PixelAt(baseDesktop, 597, 576 + 260)));
            Assert.That(PixelAt(baseOut, 541, 259), Is.EqualTo(PixelAt(baseDesktop, 541, 576 + 259)));
            Assert.That(PixelAt(baseOut, 541, 286), Is.EqualTo(PixelAt(baseDesktop, 541, 576 + 286)));

            Assert.That(PixelAt(baseOut, 541, 576 + 260), Is.EqualTo(PixelAt(baseDesktop, 541, 576 + 260)));
            Assert.That(PixelAt(baseOut, 569, 576 + 260), Is.EqualTo(PixelAt(baseDesktop, 569, 576 + 260)));
            Assert.That(PixelAt(baseOut, 541, 576 + 260), Is.Not.EqualTo(PixelAt(baseOut, 541, 260)));

            Assert.That(PixelAt(baseOut, 100, 288 + 100), Is.EqualTo(PixelAt(baseDesktop, 100, 288 + 100)));
            Assert.That(PixelAt(baseOut, 100, 864 + 100), Is.EqualTo(PixelAt(baseDesktop, 100, 864 + 100)));

            XnbTexture2D localeOut = ReadOutput(temp, "glyph-overlay/LooseSprites/ControllerMaps.de-DE.xnb");
            XnbTexture2D localeDesktop = XnbTexture2D.Read(temp.GetPath("content/LooseSprites/ControllerMaps.de-DE.xnb")).Value;
            Assert.That(PixelAt(localeOut, 541, 260), Is.EqualTo(PixelAt(localeDesktop, 569, 576 + 260)));
            Assert.That(PixelAt(localeOut, 100, 100)[0], Is.EqualTo(0x22));

            string hashesPath = Path.Combine(output, "ContentHashes.json");
            Dictionary<string, string> hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(hashesPath))!;
            Assert.That(hashes.Count, Is.EqualTo(3));
            Assert.That(hashes["Data/Objects.xnb"], Is.EqualTo("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));
            foreach (string relative in new[] { "LooseSprites/ControllerMaps.xnb", "LooseSprites/ControllerMaps.de-DE.xnb" })
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(output, relative.Replace('/', Path.DirectorySeparatorChar)));
                Assert.That(hashes[relative], Is.EqualTo(Convert.ToHexString(MD5.HashData(bytes))));
                Assert.That(hashes[relative], Is.Not.EqualTo("BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"));
                Assert.That(hashes[relative], Is.Not.EqualTo("CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC"));
            }

            Assert.That(report.ContentHashesSha256, Is.EqualTo(TestData.Sha256Hex(File.ReadAllBytes(hashesPath))));

            string[] overlayFiles = Directory.GetFiles(output, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(output, path).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            Assert.That(overlayFiles, Is.EqualTo(new[]
            {
                "ContentHashes.json",
                "LooseSprites/ControllerMaps.de-DE.xnb",
                "LooseSprites/ControllerMaps.xnb",
            }));
            string reportPath = ControllerGlyphsOverlay.DefaultReportPath(output);
            Assert.That(File.Exists(reportPath), Is.True);
            using JsonDocument reportJson = JsonDocument.Parse(File.ReadAllText(reportPath));
            Assert.That(reportJson.RootElement.GetProperty("layout").GetString(), Is.EqualTo(ControllerGlyphsOverlay.LayoutName));
            Assert.That(reportJson.RootElement.GetProperty("files").GetArrayLength(), Is.EqualTo(2));
            Assert.That(reportJson.RootElement.GetProperty("slotRemap").GetArrayLength(), Is.EqualTo(4));
        }
    }

    [Test]
    public void Create_WithUserSwitchContent_UsesItsBand2ForBothBands_AndWarnsForMissingLocales()
    {
        (TempDirectory temp, string content, string switchContent) = CreateFixture();
        using (temp)
        {
            byte[] switchSheet = BuildSheetXnb(0x80, platform: 'S');
            temp.WriteBytes("switch-content/LooseSprites/ControllerMaps.xnb", switchSheet);
            string output = temp.CombinePath("glyph-overlay");

            ControllerGlyphsReport report = ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = content,
                SwitchContentDirectory = switchContent,
                OutputDirectory = output,
            });

            ControllerGlyphsFileEntry baseEntry = report.Files.Single(file => file.RelativePath == "LooseSprites/ControllerMaps.xnb");
            ControllerGlyphsFileEntry localeEntry = report.Files.Single(file => file.RelativePath == "LooseSprites/ControllerMaps.de-DE.xnb");
            Assert.That(baseEntry.Source, Is.EqualTo("switch-content-band"));
            Assert.That(baseEntry.Band2FromSwitchContent, Is.True);
            Assert.That(localeEntry.Source, Is.EqualTo("desktop-switch-band"));
            Assert.That(localeEntry.Band2FromSwitchContent, Is.False);
            Assert.That(report.Warnings, Has.Count.EqualTo(1));
            Assert.That(report.Warnings[0], Does.Contain("ControllerMaps.de-DE.xnb"));

            XnbTexture2D outputSheet = ReadOutput(temp, "glyph-overlay/LooseSprites/ControllerMaps.xnb");
            XnbTexture2D switchDecoded = XnbTexture2D.Read(temp.GetPath("switch-content/LooseSprites/ControllerMaps.xnb")).Value;

            Assert.That(PixelAt(outputSheet, 100, 100)[0], Is.EqualTo(0x82));
            Assert.That(PixelAt(outputSheet, 541, 260), Is.EqualTo(PixelAt(switchDecoded, 569, 576 + 260)));
            Assert.That(PixelAt(outputSheet, 569, 260), Is.EqualTo(PixelAt(switchDecoded, 541, 576 + 260)));

            Assert.That(PixelAt(outputSheet, 100, 576 + 100), Is.EqualTo(PixelAt(switchDecoded, 100, 576 + 100)));
            Assert.That(PixelAt(outputSheet, 541, 576 + 260), Is.EqualTo(PixelAt(switchDecoded, 541, 576 + 260)));
            Assert.That(PixelAt(outputSheet, 569, 576 + 260), Is.EqualTo(PixelAt(switchDecoded, 569, 576 + 260)));

            XnbTexture2D desktop = XnbTexture2D.Read(temp.GetPath("content/LooseSprites/ControllerMaps.xnb")).Value;
            Assert.That(PixelAt(outputSheet, 100, 288 + 100), Is.EqualTo(PixelAt(desktop, 100, 288 + 100)));
            Assert.That(PixelAt(outputSheet, 100, 864 + 100), Is.EqualTo(PixelAt(desktop, 100, 864 + 100)));
        }
    }

    [Test]
    public void Create_ValidationErrors_DoNotWritePartialOverlay()
    {
        (TempDirectory temp, string content, _) = CreateFixture();
        using (temp)
        {
            string output = temp.CombinePath("glyph-overlay");
            temp.WriteText("glyph-overlay/stale.txt", "old");
            Assert.Throws<InvalidOperationException>(() => ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = content,
                OutputDirectory = output,
            }));
            Assert.That(File.Exists(Path.Combine(output, "stale.txt")), Is.True);

            ControllerGlyphsReport forced = ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = content,
                OutputDirectory = output,
                Force = true,
            });
            Assert.That(forced.Files, Has.Count.EqualTo(2));
            Assert.That(File.Exists(Path.Combine(output, "stale.txt")), Is.False);

            Assert.Throws<InvalidOperationException>(() => ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = content,
                OutputDirectory = temp.CombinePath("glyph-overlay-2"),
                ReportPath = temp.CombinePath("glyph-overlay-2/report.json"),
            }));

            temp.WriteText("bad-content/ContentHashes.json.missing", "x");
            temp.WriteBytes("bad-content/LooseSprites/ControllerMaps.xnb", BuildSheetXnb(0x10));
            Assert.Throws<FileNotFoundException>(() => ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = temp.CombinePath("bad-content"),
                OutputDirectory = temp.CombinePath("glyph-overlay-3"),
            }));

            temp.WriteBytes(
                "bad-sheet/LooseSprites/ControllerMaps.xnb",
                TestData.CreateXnb('w', 5, 0x01, declaredSize: 20, actualLength: 20));
            temp.WriteText("bad-sheet/ContentHashes.json", "{}");
            Assert.Throws<InvalidDataException>(() => ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = temp.CombinePath("bad-sheet"),
                OutputDirectory = temp.CombinePath("glyph-overlay-4"),
            }));

            temp.WriteBytes("bad-switch/LooseSprites/ControllerMaps.xnb", new byte[] { 1, 2, 3 });
            Assert.Throws<InvalidDataException>(() => ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = content,
                SwitchContentDirectory = temp.CombinePath("bad-switch"),
                OutputDirectory = temp.CombinePath("glyph-overlay-5"),
            }));

            temp.CreateDirectory("repo/.git");
            InvalidOperationException? repoError = Assert.Throws<InvalidOperationException>(() => ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = content,
                OutputDirectory = temp.CombinePath("repo/glyph-overlay"),
            }));
            Assert.That(repoError!.Message, Does.Contain("git work tree"));
        }
    }

    [Test]
    public void Create_OutputAtGitWorkTreeRoot_WithForce_RefusesAndPreservesRepository()
    {
        (TempDirectory temp, string content, _) = CreateFixture();
        using (temp)
        {
            string repo = temp.CreateDirectory("repo");
            temp.CreateDirectory("repo/.git");
            temp.WriteText("repo/.git/HEAD", "ref: refs/heads/main\n");
            temp.WriteText("repo/sentinel.txt", "keep");

            InvalidOperationException? error = Assert.Throws<InvalidOperationException>(() => ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = content,
                OutputDirectory = repo,
                Force = true,
            }));

            Assert.That(error!.Message, Does.Contain("git work tree"));
            Assert.That(File.Exists(Path.Combine(repo, "sentinel.txt")), Is.True);
            Assert.That(Directory.Exists(Path.Combine(repo, ".git")), Is.True);
        }
    }
}
