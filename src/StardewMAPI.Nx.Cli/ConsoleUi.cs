using System.Globalization;
using System.Text;

namespace StardewMAPI.Nx.Cli;

/// <summary>Small ANSI/table helper without external console dependencies.</summary>
internal sealed class ConsoleUi
{
    private readonly TextWriter _out;
    private readonly TextWriter _error;
    private readonly bool _color;

    public ConsoleUi(bool noColor, TextWriter? stdout = null, TextWriter? stderr = null)
    {
        _out = stdout ?? Console.Out;
        _error = stderr ?? Console.Error;
        var term = Environment.GetEnvironmentVariable("TERM");
        _color = !noColor &&
                 stdout is null &&
                 !Console.IsOutputRedirected &&
                 string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")) &&
                 !string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase);
    }

    public bool ColorEnabled => _color;

    public void Write(string text) => _out.Write(text);

    public void Line() => _out.WriteLine();

    public void Blank() => _out.WriteLine();

    public void Line(string text) => _out.WriteLine(text);

    public void WriteJson(string json) => _out.WriteLine(json);

    public string Style(string text, string? code) =>
        string.IsNullOrEmpty(code) || !_color ? text : $"\u001b[{code}m{text}\u001b[0m";

    public string Bold(string text) => Style(text, "1");

    public string Dim(string text) => Style(text, "2");

    public string Cyan(string text) => Style(text, "36");

    public string Green(string text) => Style(text, "32");

    public string Yellow(string text) => Style(text, "33");

    public string Red(string text) => Style(text, "31");

    public string Magenta(string text) => Style(text, "35");

    public string Gray(string text) => Style(text, "90");

    public string BoldCyan(string text) => Style(text, "1;36");

    public void Title(string title, string? subtitle = null)
    {
        _out.WriteLine(BoldCyan(title));
        if (!string.IsNullOrEmpty(subtitle))
        {
            _out.WriteLine(Dim(subtitle));
        }
    }

    public void Section(string title)
    {
        _out.WriteLine();
        _out.WriteLine(BoldCyan($"\u25b8 {title}"));
    }

    public void Info(string message) => _out.WriteLine($"{Cyan("info:")} {message}");

    public void Success(string message) => _out.WriteLine($"{Green("ok:")} {message}");

    public void Warning(string message) => _out.WriteLine($"{Yellow("warning:")} {message}");

    public void Error(string message) => _error.WriteLine($"{Red("error:")} {message}");

    public void Bullet(string text) => _out.WriteLine($"  {Dim("\u2022")} {text}");

    public void KeyValues(IReadOnlyList<(string Key, string? Value)> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        var width = items.Max(static item => item.Key.Length);
        foreach (var (key, value) in items)
        {
            KeyValue(key, value, width);
        }
    }

    public void KeyValue(string key, string? value, int keyWidth = 0)
    {
        var paddedKey = keyWidth > 0 ? key.PadRight(keyWidth) : key;
        var rendered = string.IsNullOrEmpty(value) ? Dim("<none>") : value;
        _out.WriteLine($"  {Dim(paddedKey)} : {rendered}");
    }

    public void Table(
        IReadOnlyList<string> headers,
        IReadOnlyList<string[]> rows,
        IReadOnlyList<int>? maxWidths = null,
        Func<int, int, string?>? styleForCell = null)
    {
        if (headers.Count == 0)
        {
            return;
        }

        var columnCount = headers.Count;
        var widths = new int[columnCount];
        for (var column = 0; column < columnCount; column++)
        {
            var width = SanitizeCell(headers[column]).Length;
            foreach (var row in rows)
            {
                if (column >= row.Length)
                {
                    continue;
                }

                var cellWidth = SanitizeCell(row[column] ?? string.Empty)
                    .Split('\n')
                    .Max(static line => line.Length);
                if (cellWidth > width)
                {
                    width = cellWidth;
                }
            }

            if (maxWidths is not null && column < maxWidths.Count && maxWidths[column] > 0)
            {
                width = Math.Min(width, maxWidths[column]);
            }

            widths[column] = Math.Max(width, 1);
        }

        var borderStyle = _color ? "90" : null;

        string BuildBorder(char left, char middle, char right)
        {
            var segments = new string[columnCount];
            for (var column = 0; column < columnCount; column++)
            {
                segments[column] = new string('\u2500', widths[column] + 2);
            }

            return Style(left + string.Join(middle, segments) + right, borderStyle);
        }

        _out.WriteLine(BuildBorder('\u250c', '\u252c', '\u2510'));
        WriteTableRow(headers, widths, null, -1, isHeader: true);
        if (rows.Count > 0)
        {
            _out.WriteLine(BuildBorder('\u251c', '\u253c', '\u2524'));
            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                WriteTableRow(rows[rowIndex], widths, styleForCell, rowIndex, isHeader: false);
            }
        }

        _out.WriteLine(BuildBorder('\u2514', '\u2534', '\u2518'));
    }

    public static string? StatusStyle(string? status) =>
        status?.Trim().ToLowerInvariant() switch
        {
            "ok" or "ready" or "present" or "present (ok)" or "pass" or "success" or "valid" or "found" => "32",
            "warn" or "warning" or "degraded" or "skipped" or "skip" or "optional" or "info" => "33",
            "fail" or "error" or "unavailable" or "invalid" or "missing" or "absent" => "31",
            _ => null,
        };

    public static string FormatBytes(long? bytes)
    {
        if (bytes is null)
        {
            return string.Empty;
        }

        var value = bytes.Value;
        if (value < 1024)
        {
            return $"{value.ToString(CultureInfo.InvariantCulture)} B";
        }

        if (value < 1024 * 1024)
        {
            return (value / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KiB";
        }

        return (value / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MiB";
    }

    private void WriteTableRow(
        IReadOnlyList<string> cells,
        int[] widths,
        Func<int, int, string?>? styleForCell,
        int rowIndex,
        bool isHeader)
    {
        var columnLines = new List<string>[widths.Length];
        var height = 1;
        for (var column = 0; column < widths.Length; column++)
        {
            var text = column < cells.Count ? cells[column] ?? string.Empty : string.Empty;
            var lines = WrapText(SanitizeCell(text), widths[column]);
            columnLines[column] = lines;
            if (lines.Count > height)
            {
                height = lines.Count;
            }
        }

        var border = Style("\u2502", _color ? "90" : null);
        for (var lineIndex = 0; lineIndex < height; lineIndex++)
        {
            _out.Write(border);
            for (var column = 0; column < widths.Length; column++)
            {
                var lines = columnLines[column];
                var text = lineIndex < lines.Count ? lines[lineIndex] : string.Empty;
                var padded = text.PadRight(widths[column]);
                var style = isHeader ? "1" : styleForCell?.Invoke(rowIndex, column);
                _out.Write(' ');
                _out.Write(Style(padded, style));
                _out.Write(' ');
                _out.Write(border);
            }

            _out.WriteLine();
        }
    }

    private static string SanitizeCell(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (character == '\r')
            {
                continue;
            }

            if (character == '\n')
            {
                builder.Append('\n');
                continue;
            }

            if (character == '\t')
            {
                builder.Append(' ');
                continue;
            }

            if (!char.IsControl(character))
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static List<string> WrapText(string text, int width)
    {
        var result = new List<string>();
        foreach (var rawLine in text.Split('\n'))
        {
            if (rawLine.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }

            var remaining = rawLine;
            while (remaining.Length > width)
            {
                var searchStart = Math.Min(width, remaining.Length - 1);
                var breakAt = remaining.LastIndexOf(' ', searchStart);
                if (breakAt <= 0)
                {
                    breakAt = width;
                }

                var part = remaining[..breakAt].TrimEnd();
                if (part.Length == 0)
                {
                    part = remaining[..width];
                }

                result.Add(part);
                remaining = remaining[breakAt..].TrimStart();
            }

            if (remaining.Length > 0)
            {
                result.Add(remaining);
            }
        }

        if (result.Count == 0)
        {
            result.Add(string.Empty);
        }

        return result;
    }
}
