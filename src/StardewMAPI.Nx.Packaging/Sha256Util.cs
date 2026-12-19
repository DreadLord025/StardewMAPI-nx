using System.Security.Cryptography;
using System.Text;

namespace StardewMAPI.Nx.Packaging;

/// <summary>SHA-256 helpers producing lowercase hexadecimal digests.</summary>
public static class Sha256Util
{
    /// <summary>Compute the lowercase hexadecimal SHA-256 digest of a file.</summary>
    public static string ComputeFileHash(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Compute the lowercase hexadecimal SHA-256 digest of a byte span.</summary>
    public static string ComputeHash(ReadOnlySpan<byte> data) =>
        Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Compute the lowercase hexadecimal SHA-256 digest of a UTF-8 string.</summary>
    public static string ComputeStringHash(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return ComputeHash(Encoding.UTF8.GetBytes(value));
    }
}
