using System.Buffers.Binary;
using System.Text;
using NUnit.Framework;

namespace StardewMAPI.Nx.SwitchAssets.Tests;

[TestFixture]
public sealed class NspPfs0ReaderTests
{
    [Test]
    public void Read_ValidPfs0_ListsEntriesWithOffsetsAndSizes()
    {
        using var temp = new TempDirectory();
        byte[] nca1 = [0xDE, 0xAD, 0xBE, 0xEF, 0x01];
        byte[] nca2 = [0x10, 0x20, 0x30, 0x40, 0x50, 0x60];
        byte[] tik = [0xAA, 0xBB];
        byte[] cert = [];
        (string Name, byte[] Data)[] files =
        [
            ("0100d870045b60000000000000000001.nca", nca1),
            ("0100d870045b60000000000000000002.cnmt.nca", nca2),
            ("0100d870045b60000000000000000003.tik", tik),
            ("0100d870045b60000000000000000004.cert", cert),
        ];

        byte[] container = TestData.CreatePfs0(files);
        string path = temp.WriteBytes("sample.nsp", container);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsSuccess, Is.True, result.Error);
        NspInfo info = result.Value;
        int expectedStringTableSize = files.Sum(file => Encoding.UTF8.GetByteCount(file.Name) + 1);
        ulong expectedDataOffset = (ulong)(16 + (files.Length * 24) + expectedStringTableSize);

        Assert.That(info.FilePath, Is.EqualTo(Path.GetFullPath(path)));
        Assert.That(info.FileSize, Is.EqualTo(container.Length));
        Assert.That(info.FileCount, Is.EqualTo(4));
        Assert.That(info.Files.Count, Is.EqualTo(4));
        Assert.That(info.NcaCount, Is.EqualTo(2));
        Assert.That(info.StringTableSize, Is.EqualTo((uint)expectedStringTableSize));
        Assert.That(info.Reserved, Is.EqualTo(0u));
        Assert.That(info.DataOffset, Is.EqualTo(expectedDataOffset));

        ulong expectedOffset = 0;
        for (int i = 0; i < files.Length; i++)
        {
            NspFileEntry entry = info.Files[i];
            Assert.That(entry.Name, Is.EqualTo(files[i].Name));
            Assert.That(entry.Offset, Is.EqualTo(expectedOffset));
            Assert.That(entry.Size, Is.EqualTo((ulong)files[i].Data.Length));
            Assert.That(entry.DataOffset, Is.EqualTo(expectedDataOffset + expectedOffset));
            Assert.That(entry.IsNca, Is.EqualTo(files[i].Name.EndsWith(".nca", StringComparison.Ordinal)));

            byte[] actualData = container.AsSpan((int)entry.DataOffset, (int)entry.Size).ToArray();
            Assert.That(actualData, Is.EqualTo(files[i].Data));
            expectedOffset += (ulong)files[i].Data.Length;
        }
    }

    [Test]
    public void Read_Pfs0WithReservedField_PreservesReservedValue()
    {
        using var temp = new TempDirectory();
        byte[] container = TestData.CreatePfs0([("data.bin", [1, 2, 3])], reserved: 0x12345678);
        string path = temp.WriteBytes("reserved.nsp", container);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsSuccess, Is.True, result.Error);
        Assert.That(result.Value.Reserved, Is.EqualTo(0x12345678u));
        Assert.That(result.Value.Files.Single().Name, Is.EqualTo("data.bin"));
        Assert.That(result.Value.NcaCount, Is.EqualTo(0));
    }

    [Test]
    public void Read_EmptyPfs0_Succeeds()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteBytes("empty.nsp", TestData.CreatePfs0([]));

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsSuccess, Is.True, result.Error);
        Assert.That(result.Value.FileCount, Is.EqualTo(0));
        Assert.That(result.Value.Files, Is.Empty);
        Assert.That(result.Value.DataOffset, Is.EqualTo(16UL));
        Assert.That(result.Value.FileSize, Is.EqualTo(16));
    }

    [Test]
    public void Read_NonPfs0Magic_ReturnsFailure()
    {
        using var temp = new TempDirectory();
        byte[] bytes = new byte[64];
        Encoding.ASCII.GetBytes("NOTP").CopyTo(bytes, 0);
        string path = temp.WriteBytes("not.nsp", bytes);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error, Does.Contain("PFS0"));
    }

    [Test]
    public void Read_FileTooSmall_ReturnsFailure()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteBytes("small.nsp", [1, 2, 3, 4]);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error, Does.Contain("too small"));
    }

    [Test]
    public void Read_TruncatedEntryTable_ReturnsFailure()
    {
        using var temp = new TempDirectory();
        byte[] container = BuildHeaderOnly(fileCount: 2, stringTableSize: 0, totalLength: 16 + 24);
        string path = temp.WriteBytes("truncated-entries.nsp", container);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error, Does.Contain("entry table"));
    }

    [Test]
    public void Read_StringTableOutOfBounds_ReturnsFailure()
    {
        using var temp = new TempDirectory();
        byte[] container = BuildHeaderOnly(fileCount: 0, stringTableSize: 100, totalLength: 16);
        string path = temp.WriteBytes("truncated-strings.nsp", container);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error, Does.Contain("string table"));
    }

    [Test]
    public void Read_HugeFileCount_IsRejectedSafely()
    {
        using var temp = new TempDirectory();
        byte[] container = BuildHeaderOnly(fileCount: uint.MaxValue, stringTableSize: 0, totalLength: 16);
        string path = temp.WriteBytes("huge-count.nsp", container);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error, Does.Contain("file count"));
    }

    [Test]
    public void Read_EntryDataOutOfBounds_ReturnsFailureWithoutOverflow()
    {
        using var temp = new TempDirectory();

        byte[] hugeSize = TestData.CreatePfs0([("file.bin", [1, 2, 3])]);
        BinaryPrimitives.WriteUInt64LittleEndian(hugeSize.AsSpan(16 + 8, 8), ulong.MaxValue);
        string sizePath = temp.WriteBytes("huge-size.nsp", hugeSize);

        Result<NspInfo> sizeResult = NspPfs0Reader.Read(sizePath);
        Assert.That(sizeResult.IsFailure, Is.True);
        Assert.That(sizeResult.Error, Does.Contain("extends past"));

        byte[] hugeOffset = TestData.CreatePfs0([("file.bin", [1, 2, 3])]);
        BinaryPrimitives.WriteUInt64LittleEndian(hugeOffset.AsSpan(16, 8), ulong.MaxValue);
        string offsetPath = temp.WriteBytes("huge-offset.nsp", hugeOffset);

        Result<NspInfo> offsetResult = NspPfs0Reader.Read(offsetPath);
        Assert.That(offsetResult.IsFailure, Is.True);
        Assert.That(offsetResult.Error, Does.Contain("data offset"));
    }

    [Test]
    public void Read_EntryWithOffsetAndSizeOverflow_ReturnsFailure()
    {
        using var temp = new TempDirectory();
        byte[] container = TestData.CreatePfs0([("file.bin", [1, 2, 3])]);
        BinaryPrimitives.WriteUInt64LittleEndian(container.AsSpan(16, 8), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(container.AsSpan(16 + 8, 8), ulong.MaxValue - 1);
        string path = temp.WriteBytes("overflow.nsp", container);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error, Does.Contain("extends past"));
    }

    [Test]
    public void Read_NameOffsetOutOfBounds_ReturnsFailure()
    {
        using var temp = new TempDirectory();
        byte[] container = TestData.CreatePfs0([("file.bin", [1, 2, 3])]);
        BinaryPrimitives.WriteUInt32LittleEndian(container.AsSpan(16 + 16, 4), 9999);
        string path = temp.WriteBytes("bad-name-offset.nsp", container);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error, Does.Contain("name offset"));
    }

    [Test]
    public void Read_EmptyName_ReturnsFailure()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteBytes("empty-name.nsp", TestData.CreatePfs0([("", [1, 2, 3])]));

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error, Does.Contain("empty"));
    }

    [Test]
    public void Read_InvalidUtf8Name_ReturnsFailure()
    {
        using var temp = new TempDirectory();
        byte[] container = TestData.CreatePfs0([("file.bin", [1, 2, 3])]);
        int stringTableStart = 16 + 24;
        container[stringTableStart] = 0xFF;
        string path = temp.WriteBytes("bad-utf8.nsp", container);

        Result<NspInfo> result = NspPfs0Reader.Read(path);

        Assert.That(result.IsFailure, Is.True);
        Assert.That(result.Error, Does.Contain("UTF-8"));
    }

    [Test]
    public void Read_MissingOrBlankPath_ReturnsFailure()
    {
        using var temp = new TempDirectory();

        Assert.That(NspPfs0Reader.Read(temp.GetPath("missing.nsp")).IsFailure, Is.True);
        Assert.That(NspPfs0Reader.Read("   ").IsFailure, Is.True);
    }

    private static byte[] BuildHeaderOnly(uint fileCount, uint stringTableSize, int totalLength)
    {
        byte[] bytes = new byte[totalLength];
        bytes[0] = (byte)'P';
        bytes[1] = (byte)'F';
        bytes[2] = (byte)'S';
        bytes[3] = (byte)'0';
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), fileCount);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8, 4), stringTableSize);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12, 4), 0);
        return bytes;
    }
}
