using System.Globalization;
using System.Reflection;
using System.Text;

namespace StardewMAPI.Nx.Packaging;

/// <summary>
/// Builds the deterministic SD-card payload layout for the StardewMAPI-nx NRO.
/// Never downloads game files: content and optional Switch assets are copied from
/// locations the user supplies.
/// </summary>
public static class SdPayloadBuilder
{
    public const string NativeNroRelativePath = "switch/StardewMAPI-nx.nro";
    public const string ContentRelativeDir = "switch/StardewMAPI-nx/Content";
    public const string OverlayRelativeDir = "switch/StardewMAPI-nx/overlay";
    public const string ModsManifestRelativePath = "switch/StardewMAPI-nx/mods-builtin.json";
    public const string VersionMetadataRelativePath = "switch/StardewMAPI-nx/version.json";
    public const string SavesKeepRelativePath = "switch/StardewMAPI-nx/saves/.keep";
    public const string BuildReportRelativePath = "BUILD-REPORT.md";

    /// <summary>Expected Nintendo Switch NRO magic (<c>NRO0</c>) at <see cref="NroMagicOffset"/>.</summary>
    public const string NroMagic = "NRO0";

    /// <summary>Offset of the <c>NRO0</c> magic in an NRO file (after the 16-byte NroStart/HOMEBREW header written by <c>elf2nro</c>).</summary>
    public const int NroMagicOffset = 0x10;

    private const int NroMagicLength = 4;
    private const int NroHeaderProbeLength = NroMagicOffset + NroMagicLength;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Validate inputs and create the SD payload (or only plan it when
    /// <see cref="PayloadBuildOptions.DryRun"/> is set).
    /// </summary>
    public static async Task<PayloadBuildResult> BuildAsync(
        PayloadBuildOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var errors = new List<string>();
        var warnings = new List<string>();
        var timestamp = TruncateToSeconds(options.BuildTimestamp ?? DateTimeOffset.UtcNow);

        var outputDir = ResolveFullPath(options.OutputDir);
        if (outputDir is null)
        {
            errors.Add("Output directory is required.");
        }

        var gamePath = ResolveFullPath(options.GamePath);
        if (gamePath is null)
        {
            errors.Add("Game path is required.");
        }
        else if (!Directory.Exists(gamePath))
        {
            errors.Add($"Game directory not found: {gamePath}");
        }

        string? contentSource;
        if (!string.IsNullOrWhiteSpace(options.ContentSourceDir))
        {
            contentSource = ResolveFullPath(options.ContentSourceDir);
            if (contentSource is null || !Directory.Exists(contentSource))
            {
                errors.Add($"Content source directory not found: {contentSource ?? options.ContentSourceDir}");
            }
        }
        else if (gamePath is not null && Directory.Exists(gamePath))
        {
            var defaultContent = Path.GetFullPath(Path.Combine(gamePath, "Content"));
            contentSource = Directory.Exists(defaultContent) ? defaultContent : null;
            if (contentSource is null)
            {
                errors.Add($"Game Content directory not found: {defaultContent}");
            }
        }
        else
        {
            contentSource = null;
        }

        string? overlayDir = null;
        if (!string.IsNullOrWhiteSpace(options.SwitchOverlayDir))
        {
            overlayDir = ResolveFullPath(options.SwitchOverlayDir);
            if (overlayDir is null || !Directory.Exists(overlayDir))
            {
                errors.Add($"Switch overlay directory not found: {overlayDir ?? options.SwitchOverlayDir}");
            }
        }

        var userContentDirs = new List<string>();
        foreach (var rawUserContent in options.UserContentDirs ?? [])
        {
            string? resolvedUserContent = ResolveFullPath(rawUserContent);
            if (resolvedUserContent is null || !Directory.Exists(resolvedUserContent))
            {
                errors.Add($"User content directory not found: {resolvedUserContent ?? rawUserContent}");
                continue;
            }

            userContentDirs.Add(resolvedUserContent);
        }

        string? nroPath = null;
        if (!string.IsNullOrWhiteSpace(options.NativeNroPath))
        {
            nroPath = ResolveFullPath(options.NativeNroPath);
            if (nroPath is null || !File.Exists(nroPath))
            {
                errors.Add($"Native NRO not found: {nroPath ?? options.NativeNroPath}");
            }
            else
            {
                var magicError = await ValidateNroMagicAsync(nroPath, options.NativeNroPath, cancellationToken)
                    .ConfigureAwait(false);
                if (magicError is not null)
                {
                    errors.Add(magicError);
                }
            }
        }
        else
        {
            warnings.Add($"Native NRO was not supplied; payload will not include {NativeNroRelativePath}.");
        }

        var manifests = options.ModManifest ?? [];
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < manifests.Count; i++)
        {
            var manifest = manifests[i];
            if (string.IsNullOrWhiteSpace(manifest.Id))
            {
                errors.Add($"Mod manifest entry at index {i} has an empty id.");
            }
            else if (!seenIds.Add(manifest.Id))
            {
                errors.Add($"Duplicate mod id '{manifest.Id}' in mod manifest.");
            }
        }

        var orderedManifests = manifests
            .Select((manifest, index) => (
                Manifest: manifest,
                Index: index,
                SortKey: manifest.OrderIndex >= 0 ? manifest.OrderIndex : index))
            .OrderBy(item => item.SortKey)
            .ThenBy(item => item.Index)
            .Select(item => item.Manifest)
            .ToList();

        if (outputDir is not null && contentSource is not null)
        {
            var contentDestination = Path.Combine(outputDir, "switch", "StardewMAPI-nx", "Content");
            if (IsSameOrUnder(contentDestination, contentSource))
            {
                errors.Add(
                    $"Output content directory '{contentDestination}' must not be inside the content source '{contentSource}'.");
            }

            foreach (var userContentDir in userContentDirs)
            {
                if (IsSameOrUnder(contentDestination, userContentDir) || IsSameOrUnder(userContentDir, contentDestination))
                {
                    errors.Add(
                        $"User content directory '{userContentDir}' must not overlap the output content directory '{contentDestination}'.");
                }
            }
        }

        var failed = errors.Count > 0;
        var bakedMods = new List<BakedMod>(orderedManifests.Count);
        if (!failed)
        {
            for (var i = 0; i < orderedManifests.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var manifest = orderedManifests[i];
                var resolvedDll = ResolveDllPath(manifest.Dll, gamePath);
                string? dllHash = null;

                if (resolvedDll is not null)
                {
                    if (File.Exists(resolvedDll))
                    {
                        dllHash = Sha256Util.ComputeFileHash(resolvedDll);
                    }
                    else
                    {
                        warnings.Add(
                            $"Entry DLL not found for mod '{manifest.Id}': {resolvedDll}; SHA-256 hash omitted.");
                    }
                }
                else if (!manifest.ContentPack)
                {
                    warnings.Add($"Mod '{manifest.Id}' has no entry DLL.");
                }

                bakedMods.Add(new BakedMod
                {
                    UniqueId = manifest.Id,
                    Name = manifest.Name,
                    Version = manifest.Version,
                    EntryDll = manifest.Dll,
                    EntryDllSha256 = dllHash,
                    OrderIndex = i,
                    Flags = (manifest.Flags ?? []).ToArray(),
                    ContentPack = manifest.ContentPack,
                    ContentPackFor = manifest.ContentPackFor,
                    ContentPacks = (manifest.ContentPacks ?? []).ToArray(),
                });
            }
        }

        var plannedMods = orderedManifests
            .Select(manifest => new PlannedMod
            {
                Id = manifest.Id,
                Name = manifest.Name,
                Version = manifest.Version,
                Dll = manifest.Dll,
                ContentPack = manifest.ContentPack,
            })
            .ToArray();

        var toolVersion = string.IsNullOrWhiteSpace(options.ToolVersion)
            ? GetDefaultToolVersion()
            : options.ToolVersion.Trim();
        var gameVersion = string.IsNullOrWhiteSpace(options.GameVersion)
            ? "unknown"
            : options.GameVersion.Trim();
        var monoVersion = string.IsNullOrWhiteSpace(options.MonoVersion) ? "unknown" : options.MonoVersion.Trim();
        var smapiVersion = string.IsNullOrWhiteSpace(options.SmapiVersion) ? "unknown" : options.SmapiVersion.Trim();

        var stages = BuildStages(
            failed,
            options.DryRun,
            gamePath,
            contentSource,
            overlayDir,
            nroPath,
            orderedManifests.Select(manifest => manifest.Id).ToArray(),
            userContentDirs);

        var plan = new BuildPlan
        {
            SchemaVersion = 1,
            CreatedAt = timestamp,
            ToolVersion = toolVersion,
            Game = new GameInfo
            {
                Path = gamePath ?? options.GamePath ?? "",
                Version = gameVersion,
            },
            Renderer = options.Renderer,
            ModRoots = BuildModRoots(options.ModRoots, orderedManifests, gamePath),
            Mods = plannedMods,
            SelectedPlugins = (options.SelectedPlugins ?? []).ToArray(),
            Stages = stages,
            Warnings = warnings.ToArray(),
            Errors = errors.ToArray(),
            OutputDir = outputDir ?? options.OutputDir ?? "",
        };

        var planHash = PlanHash.Compute(plan);

        if (failed)
        {
            return new PayloadBuildResult
            {
                DryRun = options.DryRun,
                OutputDir = outputDir ?? "",
                PlanHash = planHash,
                Files = [],
                TotalBytes = 0,
                Warnings = warnings.ToArray(),
                Errors = errors.ToArray(),
                Plan = plan,
            };
        }

        var bakeManifest = new ModBakeManifest
        {
            SchemaVersion = 1,
            Mods = bakedMods.ToArray(),
        };
        var versionMetadata = new VersionMetadata
        {
            ToolVersion = toolVersion,
            GameVersion = gameVersion,
            Renderer = options.Renderer,
            MonoVersion = monoVersion,
            SmapiVersion = smapiVersion,
            BuildTimestamp = timestamp,
            PlanHash = planHash,
        };

        var outputRoot = outputDir!;
        var contentRoot = contentSource!;
        var entries = new List<PlannedEntry>();

        var contentFiles = EnumerateSourceFiles(contentRoot, cancellationToken);
        var contentEntries = new Dictionary<string, PlannedEntry>(StringComparer.FromComparison(PathComparison));
        foreach (var source in contentFiles)
        {
            contentEntries[source.RelativePath] = new PlannedEntry(
                $"{ContentRelativeDir}/{source.RelativePath}",
                TargetPath(outputRoot, $"{ContentRelativeDir}/{source.RelativePath}"),
                source.FullPath,
                null,
                source.SizeBytes);
        }

        // User Content overlays are merged after the base Content tree; later directories win per relative path.
        foreach (var userContentDir in userContentDirs)
        {
            foreach (var source in EnumerateSourceFiles(userContentDir, cancellationToken))
            {
                contentEntries[source.RelativePath] = new PlannedEntry(
                    $"{ContentRelativeDir}/{source.RelativePath}",
                    TargetPath(outputRoot, $"{ContentRelativeDir}/{source.RelativePath}"),
                    source.FullPath,
                    null,
                    source.SizeBytes);
            }
        }

        long contentBytes = 0;
        foreach (var entry in contentEntries.Values.OrderBy(item => item.RelativePath, StringComparer.Ordinal))
        {
            entries.Add(entry);
            contentBytes += entry.SizeBytes;
        }

        int contentFileCount = contentEntries.Count;

        var overlayFiles = overlayDir is null
            ? []
            : EnumerateSourceFiles(overlayDir, cancellationToken);
        long overlayBytes = 0;
        foreach (var source in overlayFiles)
        {
            overlayBytes += source.SizeBytes;
            entries.Add(new PlannedEntry(
                $"{OverlayRelativeDir}/{source.RelativePath}",
                TargetPath(outputRoot, $"{OverlayRelativeDir}/{source.RelativePath}"),
                source.FullPath,
                null,
                source.SizeBytes));
        }

        long nroBytes = 0;
        if (nroPath is not null)
        {
            nroBytes = new FileInfo(nroPath).Length;
            entries.Add(new PlannedEntry(
                NativeNroRelativePath,
                TargetPath(outputRoot, NativeNroRelativePath),
                nroPath,
                null,
                nroBytes));
        }

        var manifestBytes = Encoding.UTF8.GetBytes(PackagingJson.Serialize(bakeManifest) + "\n");
        entries.Add(new PlannedEntry(
            ModsManifestRelativePath,
            TargetPath(outputRoot, ModsManifestRelativePath),
            null,
            manifestBytes,
            manifestBytes.LongLength));

        var versionBytes = Encoding.UTF8.GetBytes(PackagingJson.Serialize(versionMetadata) + "\n");
        entries.Add(new PlannedEntry(
            VersionMetadataRelativePath,
            TargetPath(outputRoot, VersionMetadataRelativePath),
            null,
            versionBytes,
            versionBytes.LongLength));

        entries.Add(new PlannedEntry(
            SavesKeepRelativePath,
            TargetPath(outputRoot, SavesKeepRelativePath),
            null,
            [],
            0));

        var report = GenerateBuildReport(
            plan,
            bakeManifest,
            versionMetadata,
            contentRoot,
            overlayDir,
            nroPath,
            contentFileCount,
            contentBytes,
            overlayFiles.Count,
            overlayBytes,
            nroBytes,
            userContentDirs);
        var reportBytes = Encoding.UTF8.GetBytes(report);
        entries.Add(new PlannedEntry(
            BuildReportRelativePath,
            TargetPath(outputRoot, BuildReportRelativePath),
            null,
            reportBytes,
            reportBytes.LongLength));

        entries.Sort((left, right) => string.CompareOrdinal(left.RelativePath, right.RelativePath));

        var resultFiles = new List<PayloadFile>(entries.Count);
        long totalBytes = 0;

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!options.DryRun)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(entry.FullPath)!);
                if (entry.SourcePath is not null)
                {
                    await CopyFileAsync(entry.SourcePath, entry.FullPath, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await File.WriteAllBytesAsync(entry.FullPath, entry.ContentBytes ?? [], cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            resultFiles.Add(new PayloadFile
            {
                RelativePath = entry.RelativePath,
                FullPath = entry.FullPath,
                SizeBytes = entry.SizeBytes,
                SourcePath = entry.SourcePath,
                Written = !options.DryRun,
            });
            totalBytes += entry.SizeBytes;
        }

        return new PayloadBuildResult
        {
            DryRun = options.DryRun,
            OutputDir = outputRoot,
            PlanHash = planHash,
            Files = resultFiles,
            TotalBytes = totalBytes,
            Warnings = warnings.ToArray(),
            Errors = [],
            Plan = plan,
        };
    }

    private static BuildStage[] BuildStages(
        bool failed,
        bool dryRun,
        string? gamePath,
        string? contentSource,
        string? overlayDir,
        string? nroPath,
        IReadOnlyList<string> modIds,
        IReadOnlyList<string> userContentDirs)
    {
        var writeStatus = failed
            ? BuildStageStatus.Skipped
            : dryRun
                ? BuildStageStatus.Pending
                : BuildStageStatus.Done;

        var validationInputs = new List<string>();
        if (gamePath is not null)
        {
            validationInputs.Add(gamePath);
        }

        if (contentSource is not null)
        {
            validationInputs.Add(contentSource);
        }

        validationInputs.AddRange(userContentDirs);

        if (overlayDir is not null)
        {
            validationInputs.Add(overlayDir);
        }

        if (nroPath is not null)
        {
            validationInputs.Add(nroPath);
        }

        return
        [
            new BuildStage
            {
                Id = "validate",
                Name = "Validate inputs",
                Description = "Validate the game directory, Content, optional NRO/overlay and mod manifests.",
                Status = failed ? BuildStageStatus.Failed : BuildStageStatus.Done,
                Inputs = validationInputs.ToArray(),
                Outputs = [],
                Command = "StardewMAPI.Nx.Packaging.Cli package",
            },
            new BuildStage
            {
                Id = "stage-content",
                Name = "Stage game content",
                Description = "Copy the user's desktop Content directory to switch/StardewMAPI-nx/Content.",
                Status = contentSource is null ? BuildStageStatus.Skipped : writeStatus,
                Inputs = contentSource is null ? [] : [contentSource],
                Outputs = contentSource is null ? [] : [ContentRelativeDir],
                ScriptHint = "recursive-copy",
            },
            ..BuildUserContentStage(userContentDirs, writeStatus),
            new BuildStage
            {
                Id = "stage-overlay",
                Name = "Stage Switch overlay",
                Description = "Copy optional extracted Switch assets to switch/StardewMAPI-nx/overlay.",
                Status = overlayDir is null ? BuildStageStatus.Skipped : writeStatus,
                Inputs = overlayDir is null ? [] : [overlayDir],
                Outputs = overlayDir is null ? [] : [OverlayRelativeDir],
                ScriptHint = "recursive-copy",
            },
            new BuildStage
            {
                Id = "stage-native",
                Name = "Stage native NRO",
                Description = "Copy the built native NRO to switch/StardewMAPI-nx.nro.",
                Status = nroPath is null ? BuildStageStatus.Skipped : writeStatus,
                Inputs = nroPath is null ? [] : [nroPath],
                Outputs = nroPath is null ? [] : [NativeNroRelativePath],
                Command = "copy",
            },
            new BuildStage
            {
                Id = "prepare-saves",
                Name = "Prepare saves directory",
                Description = "Create the switch/StardewMAPI-nx/saves placeholder directory.",
                Status = writeStatus,
                Inputs = [],
                Outputs = [SavesKeepRelativePath],
            },
            new BuildStage
            {
                Id = "emit-metadata",
                Name = "Emit bake manifest and version metadata",
                Description = "Write switch/StardewMAPI-nx/mods-builtin.json and switch/StardewMAPI-nx/version.json.",
                Status = writeStatus,
                Inputs = modIds,
                Outputs = [ModsManifestRelativePath, VersionMetadataRelativePath],
                ScriptHint = "json-source-gen",
            },
            new BuildStage
            {
                Id = "write-report",
                Name = "Write build report",
                Description = "Write the human-readable BUILD-REPORT.md summary.",
                Status = writeStatus,
                Inputs = [ModsManifestRelativePath, VersionMetadataRelativePath],
                Outputs = [BuildReportRelativePath],
            },
        ];
    }

    private static BuildStage[] BuildUserContentStage(IReadOnlyList<string> userContentDirs, BuildStageStatus status) =>
        userContentDirs.Count == 0
            ? []
            :
            [
                new BuildStage
                {
                    Id = "stage-user-content",
                    Name = "Stage user Content overlay",
                    Description = "Overlay user-supplied Content directories (later directories win) onto switch/StardewMAPI-nx/Content.",
                    Status = status,
                    Inputs = userContentDirs.ToArray(),
                    Outputs = [ContentRelativeDir],
                    ScriptHint = "recursive-copy",
                },
            ];

    private static string[] BuildModRoots(
        IReadOnlyList<string>? optionModRoots,
        IReadOnlyList<ModManifest> orderedManifests,
        string? gamePath)
    {
        if (optionModRoots is { Count: > 0 })
        {
            return optionModRoots.ToArray();
        }

        var roots = new List<string>();
        foreach (var manifest in orderedManifests)
        {
            var dllPath = ResolveDllPath(manifest.Dll, gamePath);
            if (dllPath is null)
            {
                continue;
            }

            var directory = Path.GetDirectoryName(dllPath);
            if (!string.IsNullOrEmpty(directory))
            {
                roots.Add(directory);
            }
        }

        return roots
            .Distinct(StringComparer.Ordinal)
            .OrderBy(root => root, StringComparer.Ordinal)
            .ToArray();
    }

    private static async Task<string?> ValidateNroMagicAsync(
        string nroPath,
        string displayPath,
        CancellationToken cancellationToken)
    {
        var header = new byte[NroHeaderProbeLength];
        int read;
        await using (var stream = new FileStream(
                         nroPath,
                         FileMode.Open,
                         FileAccess.Read,
                         FileShare.Read,
                         bufferSize: NroHeaderProbeLength,
                         FileOptions.Asynchronous))
        {
            read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken)
                .ConfigureAwait(false);
        }

        if (read == header.Length && header.AsSpan(NroMagicOffset, NroMagicLength).SequenceEqual("NRO0"u8))
        {
            return null;
        }

        string found;
        if (read < NroHeaderProbeLength)
        {
            found = $"file is only {read} byte(s) long (need at least {NroHeaderProbeLength} for a {NroMagic} header)";
        }
        else
        {
            found = FormatHeaderBytes(header.AsSpan(NroMagicOffset, NroMagicLength));
        }

        return $"Invalid NRO header magic in '{displayPath}': expected '{NroMagic}' at offset 0x{NroMagicOffset:X} (0x{NroMagicOffset:X2}), found {found}.";
    }

    private static string FormatHeaderBytes(ReadOnlySpan<byte> bytes)
    {
        var printable = true;
        foreach (var b in bytes)
        {
            if (b is < 0x20 or > 0x7E)
            {
                printable = false;
                break;
            }
        }

        return printable
            ? $"'{Encoding.ASCII.GetString(bytes)}'"
            : $"0x{Convert.ToHexString(bytes)}";
    }

    private static string? ResolveDllPath(string? dll, string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(dll))
        {
            return null;
        }

        var trimmed = dll.Trim();
        if (Path.IsPathRooted(trimmed))
        {
            return Path.GetFullPath(trimmed);
        }

        if (gamePath is null)
        {
            return null;
        }

        return Path.GetFullPath(Path.Combine(gamePath, trimmed));
    }

    private static List<SourceFile> EnumerateSourceFiles(string root, CancellationToken cancellationToken)
    {
        var files = new List<SourceFile>();
        foreach (var fullPath in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = ToForwardSlash(Path.GetRelativePath(root, fullPath));
            files.Add(new SourceFile(fullPath, relativePath, new FileInfo(fullPath).Length));
        }

        files.Sort((left, right) => string.CompareOrdinal(left.RelativePath, right.RelativePath));
        return files;
    }

    private static async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destination = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous);
        await source.CopyToAsync(destination, 81920, cancellationToken).ConfigureAwait(false);
    }

    private static string GenerateBuildReport(
        BuildPlan plan,
        ModBakeManifest manifest,
        VersionMetadata metadata,
        string contentSource,
        string? overlayDir,
        string? nroPath,
        int contentFileCount,
        long contentBytes,
        int overlayFileCount,
        long overlayBytes,
        long nroBytes,
        IReadOnlyList<string> userContentDirs)
    {
        var sb = new StringBuilder();
        sb.Append("# StardewMAPI-nx SD Payload Build Report\n\n");
        sb.Append("- Status: success\n");
        sb.Append("- Tool version: ").Append(metadata.ToolVersion).Append('\n');
        sb.Append("- Game version: ").Append(metadata.GameVersion).Append('\n');
        sb.Append("- Renderer: ").Append(RendererNames.ToWire(metadata.Renderer)).Append('\n');
        sb.Append("- Mono version: ").Append(metadata.MonoVersion).Append('\n');
        sb.Append("- SMAPI version: ").Append(metadata.SmapiVersion).Append('\n');
        sb.Append("- Build timestamp (UTC): ")
            .Append(metadata.BuildTimestamp.ToUniversalTime()
                .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
            .Append('\n');
        sb.Append("- Plan hash: `").Append(metadata.PlanHash).Append("`\n");
        sb.Append("- Game path: `").Append(plan.Game.Path).Append("`\n");
        sb.Append("- Content source: `").Append(contentSource).Append("`\n");
        if (userContentDirs.Count > 0)
        {
            sb.Append("- User Content overlays (merged last, later wins): ")
                .Append(string.Join(", ", userContentDirs.Select(dir => $"`{dir}`"))).Append('\n');
        }

        sb.Append("- Output directory: `").Append(plan.OutputDir).Append("`\n\n");

        sb.Append("## Payload layout\n\n");
        sb.Append("| Path | Kind | Files |\n");
        sb.Append("|---|---|---:|\n");
        sb.Append("| `").Append(ContentRelativeDir).Append("/` | Desktop game Content (user-supplied) | ")
            .Append(contentFileCount.ToString(CultureInfo.InvariantCulture)).Append(" |\n");
        sb.Append("| `").Append(OverlayRelativeDir).Append("/` | ")
            .Append(overlayDir is null ? "Not supplied" : "Switch overlay assets (user-supplied)").Append(" | ")
            .Append(overlayDir is null ? "0" : overlayFileCount.ToString(CultureInfo.InvariantCulture)).Append(" |\n");
        sb.Append("| `").Append(NativeNroRelativePath).Append("` | ")
            .Append(nroPath is null ? "Not supplied" : "Native NRO").Append(" | ")
            .Append(nroPath is null ? "0" : "1").Append(" |\n");
        sb.Append("| `").Append(ModsManifestRelativePath).Append("` | Bake manifest | 1 |\n");
        sb.Append("| `").Append(VersionMetadataRelativePath).Append("` | Version metadata | 1 |\n");
        sb.Append("| `").Append(SavesKeepRelativePath).Append("` | Saves directory placeholder | 1 |\n");
        sb.Append("| `").Append(BuildReportRelativePath).Append("` | This report | 1 |\n\n");

        sb.Append("## Byte summary\n\n");
        sb.Append("- Content: ")
            .Append(contentFileCount.ToString(CultureInfo.InvariantCulture)).Append(" file(s), ")
            .Append(contentBytes.ToString(CultureInfo.InvariantCulture)).Append(" byte(s)\n");
        sb.Append("- Overlay: ")
            .Append(overlayDir is null ? "not supplied" : $"{overlayFileCount.ToString(CultureInfo.InvariantCulture)} file(s), {overlayBytes.ToString(CultureInfo.InvariantCulture)} byte(s)")
            .Append('\n');
        sb.Append("- Native NRO: ")
            .Append(nroPath is null ? "not supplied" : $"{nroBytes.ToString(CultureInfo.InvariantCulture)} byte(s)")
            .Append("\n\n");

        sb.Append("## Baked mods (").Append(manifest.Mods.Count.ToString(CultureInfo.InvariantCulture)).Append(")\n\n");
        if (manifest.Mods.Count == 0)
        {
            sb.Append("_No mods were supplied._\n\n");
        }
        else
        {
            sb.Append("| Order | Unique ID | Name | Version | Content pack | Flags | Content packs | Entry DLL SHA-256 |\n");
            sb.Append("|---:|---|---|---|---|---|---|---|\n");
            foreach (var mod in manifest.Mods)
            {
                var flags = mod.Flags.Count == 0 ? "-" : string.Join(", ", mod.Flags);
                var contentPacks = mod.ContentPacks.Count == 0
                    ? "-"
                    : string.Join(", ", mod.ContentPacks.Select(pack => pack.UniqueId));
                sb.Append("| ").Append(mod.OrderIndex.ToString(CultureInfo.InvariantCulture))
                    .Append(" | ").Append(MarkdownCell(mod.UniqueId))
                    .Append(" | ").Append(MarkdownCell(mod.Name))
                    .Append(" | ").Append(MarkdownCell(mod.Version))
                    .Append(" | ").Append(mod.ContentPack ? "yes" : "no")
                    .Append(" | ").Append(MarkdownCell(flags))
                    .Append(" | ").Append(MarkdownCell(contentPacks))
                    .Append(" | ").Append(mod.EntryDllSha256 is null ? "not available" : $"`{mod.EntryDllSha256}`")
                    .Append(" |\n");
            }

            sb.Append('\n');
        }

        if (plan.Warnings.Count > 0)
        {
            sb.Append("## Warnings (").Append(plan.Warnings.Count.ToString(CultureInfo.InvariantCulture)).Append(")\n\n");
            foreach (var warning in plan.Warnings)
            {
                sb.Append("- ").Append(warning).Append('\n');
            }

            sb.Append('\n');
        }

        sb.Append("> Game files are copied from the user's own local installation. Never commit them to source control or redistribute them.\n");
        return sb.ToString();
    }

    private static string MarkdownCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        return value.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
    }

    private static string TargetPath(string outputRoot, string relativePath) =>
        Path.Combine(outputRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string ToForwardSlash(string path) => path.Replace('\\', '/');

    private static string? ResolveFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsSameOrUnder(string candidate, string parent)
    {
        var c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        if (string.Equals(c, p, PathComparison))
        {
            return true;
        }

        var prefix = p.EndsWith(Path.DirectorySeparatorChar) ? p : p + Path.DirectorySeparatorChar;
        return c.StartsWith(prefix, PathComparison);
    }

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
    }

    private static string GetDefaultToolVersion()
    {
        var assembly = typeof(SdPayloadBuilder).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }

        return assembly.GetName().Version?.ToString() ?? "0.0.0";
    }

    private sealed record SourceFile(string FullPath, string RelativePath, long SizeBytes);

    private sealed record PlannedEntry(
        string RelativePath,
        string FullPath,
        string? SourcePath,
        byte[]? ContentBytes,
        long SizeBytes);
}
