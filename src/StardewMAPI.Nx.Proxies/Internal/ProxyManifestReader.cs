using System.Text;

namespace StardewMAPI.Nx.Proxies.Internal;

/// <summary>
/// Bounded manifest reader shared by the proxy scanner: rejects symbolic links/reparse points, directories
/// and oversized files before reading, and never reads more than <see cref="MaxManifestBytes"/> bytes.
/// </summary>
internal static class ProxyManifestReader
{
    public const int MaxManifestBytes = 1024 * 1024;

    public static string ReadText(string path)
    {
        FileAttributes attributes;
        long length;
        try
        {
            attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).LinkTarget is not null)
                throw new IOException($"Manifest '{path}' is a symbolic link or reparse point and cannot be read.");
            if ((attributes & FileAttributes.Directory) != 0)
                throw new IOException($"Manifest '{path}' is a directory, not a regular file.");
            length = new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new IOException(ex.Message, ex);
        }

        if (length > MaxManifestBytes)
            throw new IOException($"Manifest '{path}' is {length} bytes, which exceeds the {MaxManifestBytes}-byte manifest size limit.");
        if (length == 0)
            return string.Empty;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        if (stream.Length > MaxManifestBytes)
            throw new IOException($"Manifest '{path}' is {stream.Length} bytes, which exceeds the {MaxManifestBytes}-byte manifest size limit.");

        using var buffer = new MemoryStream(4096);
        byte[] chunk = new byte[8192];
        long total = 0;
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            total += read;
            if (total > MaxManifestBytes)
                throw new IOException($"Manifest '{path}' exceeds the {MaxManifestBytes}-byte manifest size limit.");
            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
