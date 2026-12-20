using System.Text.Json;
using StardewMAPI.Nx.Xnb;

namespace StardewMAPI.Nx.ContentReaders;

/// <summary>Loads XNB reader-table data either by scanning a content directory or from a saved <c>xnb-scan</c> JSON report.</summary>
public static class ContentReadersInput
{
    /// <summary>Deserializes an XNB content report written by <c>StardewMAPI.Nx.Xnb.Cli scan --json</c>.</summary>
    /// <param name="reportPath">Path to the scan report JSON file.</param>
    /// <returns>The scan report, or a failure result when the file cannot be read or parsed.</returns>
    public static Result<XnbContentReport> ReadScanReport(string reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath))
        {
            return Result<XnbContentReport>.Fail("Scan report path is required.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(reportPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result<XnbContentReport>.Fail($"Invalid scan report path '{reportPath}': {ex.Message}");
        }

        if (!File.Exists(fullPath))
        {
            return Result<XnbContentReport>.Fail($"Scan report not found: {fullPath}");
        }

        try
        {
            string json = File.ReadAllText(fullPath);
            XnbContentReport? report = JsonSerializer.Deserialize(json, XnbJsonContext.Default.XnbContentReport);
            return report is null
                ? Result<XnbContentReport>.Fail($"Scan report '{fullPath}' deserialized to null.")
                : Result<XnbContentReport>.Ok(report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return Result<XnbContentReport>.Fail($"Failed to read scan report '{fullPath}': {ex.Message}");
        }
    }

    /// <summary>Scans a content directory with <see cref="XnbContentScanner"/> and returns its reader-string inventory.</summary>
    /// <param name="contentDirectory">Directory containing the XNB files (typically the game's <c>Content</c> folder).</param>
    /// <returns>The scan report, or a failure result when the directory does not exist or cannot be scanned.</returns>
    public static Result<XnbContentReport> ScanContentDirectory(string contentDirectory)
    {
        if (string.IsNullOrWhiteSpace(contentDirectory))
        {
            return Result<XnbContentReport>.Fail("Content directory is required.");
        }

        try
        {
            return XnbContentScanner.Scan(contentDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Result<XnbContentReport>.Fail($"Failed to scan content directory '{contentDirectory}': {ex.Message}");
        }
    }
}
