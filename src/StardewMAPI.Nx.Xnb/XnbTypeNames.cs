using System.Buffers.Binary;
using System.Text;

namespace StardewMAPI.Nx.Xnb;

/// <summary>Helpers for XNB reader type-name strings (which may be assembly qualified).</summary>
public static class XnbTypeNames
{
    /// <summary>
    /// Returns the type name portion of a reader string, stopping at the first top-level comma.
    /// Commas nested inside generic arguments (brackets) are ignored.
    /// </summary>
    public static string GetTypeName(string readerName)
    {
        ArgumentNullException.ThrowIfNull(readerName);
        int depth = 0;
        for (int i = 0; i < readerName.Length; i++)
        {
            char c = readerName[i];
            if (c == '[')
            {
                depth++;
            }
            else if (c == ']')
            {
                if (depth > 0)
                {
                    depth--;
                }
            }
            else if (c == ',' && depth == 0)
            {
                return readerName[..i].Trim();
            }
        }

        return readerName.Trim();
    }

    /// <summary>
    /// Returns the assembly qualification following the first top-level comma, or
    /// <see langword="null"/> when the reader string is not assembly qualified.
    /// </summary>
    public static string? GetAssemblyQualification(string readerName)
    {
        ArgumentNullException.ThrowIfNull(readerName);
        int depth = 0;
        for (int i = 0; i < readerName.Length; i++)
        {
            char c = readerName[i];
            if (c == '[')
            {
                depth++;
            }
            else if (c == ']')
            {
                if (depth > 0)
                {
                    depth--;
                }
            }
            else if (c == ',' && depth == 0)
            {
                string suffix = readerName[(i + 1)..].Trim();
                return suffix.Length == 0 ? null : suffix;
            }
        }

        return null;
    }

    /// <summary>
    /// Extracts the <c>Version=...</c> token from an assembly qualification, when present.
    /// </summary>
    public static string? GetAssemblyVersion(string readerName)
    {
        string? qualification = GetAssemblyQualification(readerName);
        if (qualification is null)
        {
            return null;
        }

        foreach (string part in qualification.Split(','))
        {
            string trimmed = part.Trim();
            if (trimmed.StartsWith("Version=", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed["Version=".Length..];
            }
        }

        return null;
    }
}

/// <summary>Sequential reader over a decompressed XNB payload (little-endian, .NET BinaryReader conventions).</summary>
internal ref struct XnbPayloadReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _position;

    public XnbPayloadReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _position = 0;
    }

    public readonly int Remaining => _data.Length - _position;

    public bool TryReadByte(out byte value)
    {
        if (_position >= _data.Length)
        {
            value = 0;
            return false;
        }

        value = _data[_position++];
        return true;
    }

    public bool TryReadInt32(out int value)
    {
        if (_data.Length - _position < 4)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadInt32LittleEndian(_data.Slice(_position, 4));
        _position += 4;
        return true;
    }

    public bool TryReadUInt32(out uint value)
    {
        if (_data.Length - _position < 4)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(_data.Slice(_position, 4));
        _position += 4;
        return true;
    }

    public bool TryReadBytes(int count, out ReadOnlySpan<byte> value)
    {
        if (count < 0 || _data.Length - _position < count)
        {
            value = default;
            return false;
        }

        value = _data.Slice(_position, count);
        _position += count;
        return true;
    }

    /// <summary>Reads a .NET 7-bit encoded int (the same encoding BinaryReader.Read7BitEncodedInt uses).</summary>
    public bool TryRead7BitEncodedInt(out int value)
    {
        uint result = 0;
        int shift = 0;
        while (true)
        {
            if (_position >= _data.Length)
            {
                value = 0;
                return false;
            }

            byte b = _data[_position++];
            if (shift == 28 && b > 0x0F)
            {
                value = 0;
                return false;
            }

            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                break;
            }

            shift += 7;
            if (shift > 28)
            {
                value = 0;
                return false;
            }
        }

        value = (int)result;
        return true;
    }

    /// <summary>Reads a BinaryReader string: a 7-bit encoded byte length followed by UTF-8 bytes.</summary>
    public bool TryReadString(out string value)
    {
        if (!TryRead7BitEncodedInt(out int length) || length < 0)
        {
            value = string.Empty;
            return false;
        }

        if (_data.Length - _position < length)
        {
            value = string.Empty;
            return false;
        }

        value = Encoding.UTF8.GetString(_data.Slice(_position, length));
        _position += length;
        return true;
    }
}
