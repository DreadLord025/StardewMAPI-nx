using System.Security.Cryptography;
using System.Text;
using System.Buffers.Binary;

namespace StardewMAPI.Nx.SwitchAssets.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        RootPath = Path.Combine(
            Path.GetTempPath(),
            "StardewMAPI.Nx.SwitchAssets.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(RootPath);
    }

    public string RootPath { get; }

    public string GetPath(string relativePath) =>
        Path.Combine(RootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public string CombinePath(string relativePath) => GetPath(relativePath);

    public string CreateDirectory(string relativePath)
    {
        string path = GetPath(relativePath);
        Directory.CreateDirectory(path);
        return path;
    }

    public string WriteText(string relativePath, string content)
    {
        string path = GetPath(relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    public string WriteBytes(string relativePath, byte[] bytes)
    {
        string path = GetPath(relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(RootPath, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup only.
        }
    }
}

internal static class TestData
{
    public static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Sha256Hex(string text) => Sha256Hex(Encoding.UTF8.GetBytes(text));

    public static byte[] CreateXnb(
        char platform,
        byte version,
        byte flags,
        uint declaredSize,
        uint? decompressedSize = null,
        int? actualLength = null)
    {
        bool compressed = (flags & 0xC0) != 0;
        int headerLength = compressed ? 14 : 10;
        int length = actualLength ?? Math.Max(headerLength, (int)Math.Min(declaredSize, 1_000_000));
        byte[] bytes = new byte[length];

        if (length >= 3)
        {
            bytes[0] = (byte)'X';
            bytes[1] = (byte)'N';
            bytes[2] = (byte)'B';
        }

        if (length >= 5)
        {
            bytes[3] = (byte)platform;
            bytes[4] = version;
        }

        if (length >= 6)
        {
            bytes[5] = flags;
        }

        if (length >= 10)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(6, 4), declaredSize);
        }

        if (compressed && length >= 14)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(10, 4), decompressedSize ?? declaredSize);
        }

        for (int i = headerLength; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(0xA5 ^ (i & 0xFF));
        }

        return bytes;
    }

    public static byte[] CreatePfs0((string Name, byte[] Data)[] files, uint reserved = 0)
    {
        var stringTable = new MemoryStream();
        var nameOffsets = new List<uint>();
        foreach ((string name, _) in files)
        {
            nameOffsets.Add((uint)stringTable.Length);
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            stringTable.Write(nameBytes);
            stringTable.WriteByte(0);
        }

        byte[] strings = stringTable.ToArray();
        int dataStart = 16 + (files.Length * 24) + strings.Length;
        int dataLength = files.Sum(file => file.Data.Length);
        byte[] result = new byte[dataStart + dataLength];

        result[0] = (byte)'P';
        result[1] = (byte)'F';
        result[2] = (byte)'S';
        result[3] = (byte)'0';
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), (uint)files.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), (uint)strings.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12, 4), reserved);

        int dataOffset = 0;
        for (int i = 0; i < files.Length; i++)
        {
            int entryOffset = 16 + (i * 24);
            BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(entryOffset, 8), (ulong)dataOffset);
            BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(entryOffset + 8, 8), (ulong)files[i].Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(entryOffset + 16, 4), nameOffsets[i]);
            files[i].Data.CopyTo(result, dataStart + dataOffset);
            dataOffset += files[i].Data.Length;
        }

        strings.CopyTo(result, 16 + (files.Length * 24));
        return result;
    }
}
