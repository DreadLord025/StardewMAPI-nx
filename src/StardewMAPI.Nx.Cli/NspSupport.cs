using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace StardewMAPI.Nx.Cli;

/// <summary>Extra read-only or read-write bind mount added to a Docker-wrapped stage.</summary>
internal sealed record DockerMount(string HostPath, string ContainerPath, bool ReadOnly);

/// <summary>Resolved NSP stage arguments, Docker mounts and metadata (shared by <c>nsp</c> and <c>build --nsp</c>).</summary>
internal sealed record NspStageBuild(
    string[] Arguments,
    IReadOnlyList<DockerMount> Mounts,
    string? KeysPath,
    string? KeysSource,
    string ContentDir,
    bool NoContent,
    string TitleId,
    string? Title,
    string? Author);

/// <summary>NSP-specific path resolution, validation, argument building and zip helpers.</summary>
internal static class NspSupport
{
    public const string DefaultTitleId = "0100535444570000";

    public const string ProdKeysEnvironmentVariable = "STARDEWMAPI_NX_PROD_KEYS";

    public const string KeysEnvironmentVariable = "STARDEWMAPI_NX_KEYS";

    public const string OutDirEnvironmentVariable = "STARDEWMAPI_NX_OUT_DIR";

    public const string AllowOutInRepoEnvironmentVariable = "STARDEWMAPI_NX_ALLOW_OUT_IN_REPO";

    public const string HacbrewpackEnvironmentVariable = "STARDEWMAPI_NX_HACBREWPACK";

    public const string HactoolEnvironmentVariable = "STARDEWMAPI_NX_HACTOOL";

    public const int ExpectedContentFiles = 3561;

    public const int DefaultKeyGeneration = 1;

    public static string SafeVersion(string version) =>
        string.Concat(version.Select(static character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' ? character : '_'));

    public static bool AllowOutInRepo =>
        string.Equals(Environment.GetEnvironmentVariable(AllowOutInRepoEnvironmentVariable), "1", StringComparison.Ordinal);

    /// <summary>Output directory used by the NSP stage: <c>--output</c> → <c>$STARDEWMAPI_NX_OUT_DIR</c> → <c>&lt;workdir&gt;/dist</c>.</summary>
    public static string ResolveOutputDir(string? optionValue, string workdir)
    {
        if (!string.IsNullOrWhiteSpace(optionValue))
        {
            return FullPath(optionValue);
        }

        var environmentValue = Environment.GetEnvironmentVariable(OutDirEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentValue))
        {
            return FullPath(environmentValue);
        }

        return Path.GetFullPath(Path.Combine(workdir, "dist"));
    }

    /// <summary>Resolves prod.keys from <c>--keys</c> → <c>$STARDEWMAPI_NX_PROD_KEYS</c> → <c>$STARDEWMAPI_NX_KEYS</c> → <c>~/.switch/prod.keys</c>.</summary>
    public static string? ResolveKeysPath(string? optionValue, out string? source) =>
        ResolveKeysPathCore(
            optionValue,
            Environment.GetEnvironmentVariable(ProdKeysEnvironmentVariable),
            Environment.GetEnvironmentVariable(KeysEnvironmentVariable),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            out source);

    internal static string? ResolveKeysPathCore(
        string? optionValue,
        string? envProdKeys,
        string? envKeys,
        string? homeDirectory,
        out string? source)
    {
        if (!string.IsNullOrWhiteSpace(optionValue))
        {
            source = "--keys";
            return FullPath(optionValue);
        }

        if (!string.IsNullOrWhiteSpace(envProdKeys))
        {
            source = $"env {ProdKeysEnvironmentVariable}";
            return FullPath(envProdKeys);
        }

        if (!string.IsNullOrWhiteSpace(envKeys))
        {
            source = $"env {KeysEnvironmentVariable}";
            return FullPath(envKeys);
        }

        if (!string.IsNullOrWhiteSpace(homeDirectory))
        {
            var defaultPath = Path.Combine(homeDirectory, ".switch", "prod.keys");
            if (File.Exists(defaultPath))
            {
                source = "default ~/.switch/prod.keys";
                return Path.GetFullPath(defaultPath);
            }
        }

        source = null;
        return null;
    }

    internal static string? ResolveToolPath(string? optionValue, string optionName, string envName, out string? source)
    {
        if (!string.IsNullOrWhiteSpace(optionValue))
        {
            source = optionName;
            return FullPath(optionValue);
        }

        var environmentValue = Environment.GetEnvironmentVariable(envName);
        if (!string.IsNullOrWhiteSpace(environmentValue))
        {
            source = $"env {envName}";
            return FullPath(environmentValue);
        }

        source = null;
        return null;
    }

    public static bool IsInsideRepo(string path, string? repositoryRoot) =>
        !string.IsNullOrWhiteSpace(repositoryRoot) &&
        (PathsEqual(path, repositoryRoot) || IsUnder(path, repositoryRoot));

    internal static bool TryIsInsideRepo(string path, string? repositoryRoot)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            return false;
        }

        try
        {
            return IsInsideRepo(path, repositoryRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return false;
        }
    }

    internal static bool PathsEqual(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            comparison);
    }

    internal static bool IsUnder(string path, string root)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullPath = Path.GetFullPath(path);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(fullRoot, comparison);
    }

    public static bool IsValidTitleId(string value) =>
        value.Length == 16 &&
        value[0] == '0' &&
        value[1] == '1' &&
        value.All(static character => character is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>
    /// Resolves NSP inputs, validates them, and builds the <c>stage_nsp.sh</c> arguments plus any Docker mounts.
    /// Key material is never read here: only the key path is resolved and passed through.
    /// </summary>
    public static NspStageBuild BuildStage(
        CommandOptions options,
        string workdir,
        string outputDir,
        string version,
        string? repositoryRoot,
        string defaultContentDir,
        bool useDocker,
        bool validate,
        Action<string, string, int> addError,
        Action<string>? addWarning,
        bool contentWillBePrepared = false)
    {
        void Problem(string code, string message, int exitCode)
        {
            if (validate)
            {
                addError(code, message, exitCode);
            }
            else
            {
                addWarning?.Invoke($"[{code}] {message}");
            }
        }

        var keysPath = ResolveKeysPath(options.KeysPath, out var keysSource);
        var noContent = options.NoContent;
        var contentExplicit = !string.IsNullOrWhiteSpace(options.ContentDir);
        var contentDir = contentExplicit ? FullPath(options.ContentDir!) : defaultContentDir;
        var iconExplicit = !string.IsNullOrWhiteSpace(options.IconPath);
        string? iconPath = iconExplicit
            ? FullPath(options.IconPath!)
            : repositoryRoot is null ? null : Path.Combine(repositoryRoot, "scripts", "nsp", "icon-256.jpg");
        var linkDir = string.IsNullOrWhiteSpace(options.LinkDir) ? null : FullPath(options.LinkDir!);
        var userContent = options.UserContentDirs.Select(FullPath).ToArray();
        var hacbrewpack = ResolveToolPath(options.HacbrewpackPath, "--hacbrewpack", HacbrewpackEnvironmentVariable, out var hacbrewpackSource);
        var hactool = ResolveToolPath(options.HactoolPath, "--hactool", HactoolEnvironmentVariable, out var hactoolSource);

        // Title id (normalized the same way stage_nsp.sh does: lower-case, strip 0x, ^01[0-9a-f]{14}$).
        var titleIdRaw = string.IsNullOrWhiteSpace(options.TitleId) ? DefaultTitleId : options.TitleId.Trim();
        var titleId = titleIdRaw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? titleIdRaw[2..] : titleIdRaw;
        titleId = titleId.ToLowerInvariant();
        if (!IsValidTitleId(titleId))
        {
            Problem("NSP_TITLE_ID_INVALID", $"--title-id must be 16 hex digits in 0100000000000000..01ffffffffffffff (got: {titleIdRaw})", 1);
        }

        // Key generation.
        var keyGenText = string.IsNullOrWhiteSpace(options.KeyGeneration)
            ? DefaultKeyGeneration.ToString(CultureInfo.InvariantCulture)
            : options.KeyGeneration.Trim();
        var keyGenValid = int.TryParse(keyGenText, NumberStyles.None, CultureInfo.InvariantCulture, out var keyGen) && keyGen is >= 1 and <= 32;
        if (!keyGenValid)
        {
            Problem("NSP_KEY_GENERATION_INVALID", $"--key-generation must be an integer 1..32 (got: {keyGenText})", 1);
        }

        if (keysPath is null)
        {
            Problem(
                "NSP_KEYS_NOT_FOUND",
                $"prod.keys not found: pass --keys PATH or set {ProdKeysEnvironmentVariable}. Use a read-only copy of your console prod.keys; it is never copied into the workdir or repository and key values are never printed.",
                1);
        }
        else if (IsInsideRepo(keysPath, repositoryRoot))
        {
            Problem(
                "NSP_KEYS_IN_REPO",
                $"prod.keys must not live inside the repository ({keysPath}); keep it outside the repo and pass --keys PATH read-only.",
                1);
        }
        else if (!File.Exists(keysPath))
        {
            Problem(
                "NSP_KEYS_NOT_FOUND",
                $"prod.keys not found or not readable: {keysPath} (from {keysSource ?? "discovery"}). Provide your console prod.keys read-only via --keys PATH or {ProdKeysEnvironmentVariable}; it is never copied or printed.",
                1);
        }

        if (!noContent && !(contentExplicit is false && contentWillBePrepared))
        {
            if (!Directory.Exists(contentDir))
            {
                Problem(
                    "NSP_CONTENT_NOT_FOUND",
                    $"Content directory not found: {contentDir}. Pass --content-dir PATH, run scripts/stage_prepare.sh first, or pass --no-content for a structure-only NSP.",
                    1);
            }
            else if (!File.Exists(Path.Combine(contentDir, "ContentHashes.json")))
            {
                Problem(
                    "NSP_CONTENT_INVALID",
                    $"Content/ContentHashes.json missing in {contentDir}; a complete Content directory is required (or pass --no-content).",
                    1);
            }
        }

        if (iconExplicit)
        {
            if (!File.Exists(iconPath!))
            {
                Problem("NSP_ICON_NOT_FOUND", $"icon file not found: {iconPath}", 1);
            }
        }
        else if (iconPath is null)
        {
            Problem("NSP_ICON_NOT_FOUND", "default NSP icon could not be located (expected <repo>/scripts/nsp/icon-256.jpg; pass --icon PATH).", 1);
        }
        else if (!File.Exists(iconPath))
        {
            Problem("NSP_ICON_NOT_FOUND", $"default NSP icon missing (expected {iconPath}; pass --icon PATH).", 1);
        }

        if (linkDir is not null && !Directory.Exists(linkDir))
        {
            Problem("NSP_LINK_DIR_NOT_FOUND", $"link stage directory not found: {linkDir}; run scripts/stage_link.sh first or omit --link-dir.", 1);
        }

        for (var index = 0; index < userContent.Length; index++)
        {
            if (!Directory.Exists(userContent[index]))
            {
                Problem("NSP_USER_CONTENT_NOT_FOUND", $"user content directory not found: {userContent[index]}", 1);
            }
        }

        if (hacbrewpack is not null && !File.Exists(hacbrewpack))
        {
            Problem("NSP_HACBREWPACK_NOT_FOUND", $"explicit hacbrewpack not found: {hacbrewpack} (from {hacbrewpackSource ?? "discovery"})", 1);
        }

        if (hactool is not null && !File.Exists(hactool))
        {
            Problem("NSP_HACTOOL_NOT_FOUND", $"explicit hactool not found: {hactool} (from {hactoolSource ?? "discovery"})", 1);
        }

        if (IsInsideRepo(outputDir, repositoryRoot) && !AllowOutInRepo)
        {
            Problem(
                "NSP_OUTPUT_IN_REPO",
                $"NSP output directory is inside the repository ({outputDir}); choose --output outside the repo or set {AllowOutInRepoEnvironmentVariable}=1 intentionally.",
                1);
        }

        var arguments = new List<string>();
        var mounts = new List<DockerMount>();
        var usedMountContainers = new HashSet<string>(StringComparer.Ordinal);

        void AddPathArgument(string flag, string hostPath, string containerPath, bool readOnly)
        {
            arguments.Add(flag);
            arguments.Add(hostPath);
            if (!useDocker)
            {
                return;
            }

            // Paths under the repository or the workdir are already covered by the /repo:ro and /workdir mounts.
            if (IsInsideRepo(hostPath, repositoryRoot) || IsInsideRepo(hostPath, workdir))
            {
                return;
            }

            if (usedMountContainers.Add(containerPath))
            {
                mounts.Add(new DockerMount(hostPath, containerPath, readOnly));
            }
        }

        arguments.AddRange(["--workdir", workdir]);
        AddPathArgument("--out-dir", outputDir, "/nsp-out", readOnly: false);
        arguments.AddRange(["--version", version]);

        if (keysPath is not null)
        {
            AddPathArgument("--keys", keysPath, "/keys/prod.keys", readOnly: true);
        }

        if (noContent)
        {
            arguments.Add("--no-content");
        }
        else if (contentExplicit)
        {
            AddPathArgument("--content-dir", contentDir, "/nsp-input/content", readOnly: true);
        }

        if (linkDir is not null)
        {
            AddPathArgument("--link-dir", linkDir, "/nsp-input/link", readOnly: true);
        }

        for (var index = 0; index < userContent.Length; index++)
        {
            AddPathArgument("--user-content", userContent[index], $"/nsp-input/user-content-{index}", readOnly: true);
        }

        if (iconExplicit)
        {
            AddPathArgument("--icon", iconPath!, "/nsp-input/icon" + Path.GetExtension(iconPath!), readOnly: true);
        }

        if (!string.IsNullOrWhiteSpace(options.Title))
        {
            arguments.AddRange(["--title", options.Title.Trim()]);
        }

        if (!string.IsNullOrWhiteSpace(options.Author))
        {
            arguments.AddRange(["--author", options.Author.Trim()]);
        }

        arguments.AddRange(["--title-id", titleId]);
        arguments.AddRange(["--key-generation", keyGenValid ? keyGen.ToString(CultureInfo.InvariantCulture) : keyGenText]);

        if (hacbrewpack is not null)
        {
            AddPathArgument("--hacbrewpack", hacbrewpack, "/nsp-input/hacbrewpack", readOnly: true);
        }

        if (hactool is not null)
        {
            AddPathArgument("--hactool", hactool, "/nsp-input/hactool", readOnly: true);
        }

        if (options.NoModData)
        {
            arguments.Add("--no-mod-data");
        }

        return new NspStageBuild(
            [.. arguments],
            mounts,
            keysPath,
            keysSource,
            noContent ? string.Empty : contentDir,
            noContent,
            titleId,
            string.IsNullOrWhiteSpace(options.Title) ? null : options.Title.Trim(),
            string.IsNullOrWhiteSpace(options.Author) ? null : options.Author.Trim());
    }

    /// <summary>Creates <c>StardewMAPI-nx-&lt;version&gt;-nsp.zip</c> containing the NSP (and nsp-manifest.json when present).</summary>
    public static (string? Path, string? Error) CreateNspZip(string nspPath, string? manifestPath, string version, string outputDir)
    {
        var zipPath = Path.Combine(outputDir, $"StardewMAPI-nx-{SafeVersion(version)}-nsp.zip");
        try
        {
            Directory.CreateDirectory(outputDir);
            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }

            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            archive.CreateEntryFromFile(nspPath, Path.GetFileName(nspPath), CompressionLevel.Fastest);
            if (manifestPath is not null && File.Exists(manifestPath))
            {
                archive.CreateEntryFromFile(manifestPath, Path.GetFileName(manifestPath), CompressionLevel.Optimal);
            }

            return (zipPath, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return (null, $"{zipPath}: {ex.Message}");
        }
    }

    public static BuildArtifactDto? TryCreateArtifact(string name, string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            var info = new FileInfo(path);
            return new BuildArtifactDto
            {
                Name = name,
                Path = Path.GetFullPath(path),
                Bytes = info.Length,
                Sha256 = BuildOrchestrator.ComputeSha256(path),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public static BuildArtifactDto[] CollectNspArtifacts(string outputDir, string version, string? nspPath = null)
    {
        var safeVersion = SafeVersion(version);
        var candidates = new (string Name, string Path)[]
        {
            ("nsp", nspPath ?? Path.Combine(outputDir, $"StardewMAPI-nx-{safeVersion}.nsp")),
            ("nsp-manifest", Path.Combine(outputDir, "nsp-manifest.json")),
            ("nsp-zip", Path.Combine(outputDir, $"StardewMAPI-nx-{safeVersion}-nsp.zip")),
        };
        var artifacts = new List<BuildArtifactDto>(candidates.Length);
        foreach (var (name, path) in candidates)
        {
            var artifact = TryCreateArtifact(name, path);
            if (artifact is not null)
            {
                artifacts.Add(artifact);
            }
        }

        return [.. artifacts];
    }

    /// <summary>Locates the published NSP in <paramref name="outputDir"/> (nsp-manifest.json <c>nsp.fileName</c> first, then the expected name).</summary>
    public static string? FindNspFile(string outputDir, string version)
    {
        var manifestPath = Path.Combine(outputDir, "nsp-manifest.json");
        var fileName = ReadManifestNspFileName(manifestPath);
        if (fileName is not null)
        {
            var fromManifest = Path.Combine(outputDir, fileName);
            if (File.Exists(fromManifest))
            {
                return fromManifest;
            }
        }

        var expected = Path.Combine(outputDir, $"StardewMAPI-nx-{SafeVersion(version)}.nsp");
        return File.Exists(expected) ? expected : null;
    }

    private static string? ReadManifestNspFileName(string manifestPath)
    {
        try
        {
            if (!File.Exists(manifestPath))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("nsp", out var nsp) &&
                nsp.ValueKind == JsonValueKind.Object &&
                nsp.TryGetProperty("fileName", out var fileNameElement) &&
                fileNameElement.ValueKind == JsonValueKind.String)
            {
                var name = fileNameElement.GetString();
                if (!string.IsNullOrWhiteSpace(name) &&
                    name != "." &&
                    name != ".." &&
                    !name.Contains('/') &&
                    !name.Contains('\\'))
                {
                    return name;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // Fall back to the expected file name.
        }

        return null;
    }

    private static string FullPath(string value) => RepoLocator.TryGetFullPath(value) ?? value.Trim();
}
