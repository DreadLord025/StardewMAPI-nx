namespace StardewMAPI.Nx.Gui.Core;

/// <summary>Result of checking key names in a prod.keys file. Values are never returned or stored.</summary>
public sealed record KeysInspection(IReadOnlyList<string> PresentNames, IReadOnlyList<string> MissingNames)
{
    public bool IsValid => MissingNames.Count == 0;
}

/// <summary>Checks only the key NAMES present in prod.keys (values are never surfaced).</summary>
public static class KeysFileInspector
{
    /// <summary>Literal key names used by stage_nsp.sh defaults (key generation 1); each also has a derivation alternative.</summary>
    public static readonly IReadOnlyList<string> RequiredNames = ["header_key", "key_area_key_application_00"];

    private static readonly string[] HeaderDerivation = ["header_kek_source", "header_key_source"];
    private static readonly string[] KeyAreaDerivation = ["key_area_key_application_source", "aes_kek_generation_source", "aes_key_generation_source"];

    public static KeysInspection Inspect(string? content)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(content))
        {
            foreach (var rawLine in content.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                // Mirror stage_nsp.sh: only `name = value` lines count; comments and bare names without '=' are ignored.
                var separator = line.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                var name = line[..separator].Trim().ToLowerInvariant();
                if (name.Length > 0 && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                {
                    names.Add(name);
                }
            }
        }

        var present = new List<string>();
        var missing = new List<string>();

        if (names.Contains("header_key"))
        {
            present.Add("header_key");
        }
        else if (HeaderDerivation.All(names.Contains))
        {
            present.AddRange(HeaderDerivation);
        }
        else
        {
            missing.Add("header_key");
        }

        if (names.Contains("key_area_key_application_00"))
        {
            present.Add("key_area_key_application_00");
        }
        else if (KeyAreaDerivation.All(names.Contains))
        {
            present.AddRange(KeyAreaDerivation);
        }
        else
        {
            missing.Add("key_area_key_application_00");
        }

        return new KeysInspection(present, missing);
    }
}

/// <summary>Minimal JPEG SOF parser for icon validation (256x256 JPEG required by stage_nsp.sh).</summary>
public static class JpegInspector
{
    public static (int Width, int Height)? TryGetDimensions(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            return null;
        }

        var index = 2;
        while (index + 1 < data.Length)
        {
            if (data[index] != 0xFF)
            {
                index++;
                continue;
            }

            while (index < data.Length && data[index] == 0xFF)
            {
                index++;
            }

            if (index >= data.Length)
            {
                return null;
            }

            var marker = data[index];
            index++;
            if (marker is 0xD8 or 0xD9 or 0x01 || marker is >= 0xD0 and <= 0xD7)
            {
                continue;
            }

            if (index + 1 >= data.Length)
            {
                return null;
            }

            var length = (data[index] << 8) | data[index + 1];
            if (length < 2 || index + length > data.Length)
            {
                return null;
            }

            if (IsStartOfFrame(marker))
            {
                if (length < 7)
                {
                    return null;
                }

                var height = (data[index + 3] << 8) | data[index + 4];
                var width = (data[index + 5] << 8) | data[index + 6];
                return (width, height);
            }

            index += length;
        }

        return null;
    }

    private static bool IsStartOfFrame(byte marker) =>
        marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;
}
