using System.Security.Cryptography;

namespace StardewMAPI.Nx.SwitchAssets;

internal static class FileHashing
{
    /// <summary>Computes the size and lowercase hex SHA-256 of a file in one pass.</summary>
    public static (long SizeBytes, string Sha256) Compute(string fullPath)
    {
        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81_920,
            FileOptions.SequentialScan);

        long sizeBytes = stream.Length;
        byte[] hash = SHA256.HashData(stream);
        return (sizeBytes, Convert.ToHexStringLower(hash));
    }
}
