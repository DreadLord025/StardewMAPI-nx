using System.Diagnostics;
using System.Security.Cryptography;
using Mono.Cecil;
using StardewMAPI.Nx.GamePatcher.Patching;
using StardewMAPI.Nx.GamePatcher.Patching.Passes;

namespace StardewMAPI.Nx.GamePatcher;

/// <summary>
/// Offline Mono.Cecil IL patcher for the desktop Stardew Valley game assembly (1.6.15.x) and its companion
/// target assemblies. Scans which patch passes apply to an exact assembly and applies them to copies in an
/// output directory; the input assembly and game directory are never modified.
/// </summary>
public static class GamePatcher
{
    /// <summary>File name of the desktop game assembly inside a Stardew Valley install directory.</summary>
    public const string DefaultGameAssemblyFileName = "Stardew Valley.dll";

    /// <summary>Simple assembly name of the main game assembly (<c>Stardew Valley</c>).</summary>
    public const string DefaultGameAssemblyName = "Stardew Valley";

    private const string ScanOperation = "scan";
    private const string ApplyOperation = "apply";

    private static readonly IGamePatchPass[] PassImplementations =
    [
        new DisableLocalMultiplayerInitPass(),
        new DisableDeepClonerPass(),
        new DisableKeyboardDispatcherPass(),
        new DisableProcessKillPass(),
        new StubSdkPass(),
        new DisableClipboardPass(),
        new SwitchControllerGlyphsPass(),
        new NoopScreenshotPass(),
        new DisableLz4CompressionPass(),
        new DisableNewtonsoftDynamicDelegatesPass(),
        new AddItemShouldSerializeOverridesPass(),
        new LoadingScreenPass(),
        new RegisterBakedContentReadersPass(),
        new NspContentRootPass(),
        new UseManagedModContentImagesPass(),
        new SmapiLazyTilesheetProbePass(),
        new CompressSavesZlibPass(),
        new JsonSavesPass(),
        new SaveTimingPass(),
        new FpsProfilePass(),
        new SwitchOskPass(),
        new XtileDrawCachePass(),
        new ContentCachePass(),
        new NpcUpdateLodPass(),
        new AotJitShimPass(),
    ];

    private static readonly TargetAssemblySlot[] TargetSlots = BuildTargetSlots();

    /// <summary>Gets the built-in pass definitions in the order they are applied.</summary>
    public static IReadOnlyList<GamePatchDefinition> Passes { get; } =
        Array.AsReadOnly(PassImplementations.Select(pass => pass.Definition).ToArray());

    /// <summary>
    /// Gets whether the pass is optional/conditional: opt-in diagnostic/feature passes and passes whose
    /// prerequisite (ContentReaders/ContentRoot/ModContent assembly) is supplied by the caller. A required
    /// default pass that reports <see cref="GamePatchStatus.Unsupported"/> or a non-"already patched"
    /// <see cref="GamePatchStatus.Skipped"/> means the target game version drifted and the patch pipeline
    /// must fail instead of shipping an unpatched assembly.
    /// </summary>
    public static bool IsOptionalPass(string passId) =>
        PassImplementations.Any(pass => string.Equals(pass.Definition.Id, passId, StringComparison.OrdinalIgnoreCase)
            && pass is IOptInPatchPass or IContentReadersPatchPass or IContentRootPatchPass or IModContentImagesPatchPass);

    /// <summary>
    /// Reports, for every built-in pass applicable to this single assembly, whether it is available on the exact
    /// assembly. Passes whose <see cref="GamePatchDefinition.TargetAssembly"/> names a different assembly are not
    /// evaluated, except that when the input assembly is itself a declared additional target (for example
    /// <c>Newtonsoft.Json.dll</c>) only that target's passes are evaluated. The assembly is read into memory only
    /// and is never written or modified.
    /// </summary>
    /// <param name="assemblyPath">Path to the assembly to inspect.</param>
    /// <param name="options">Optional pass selection/reference options; <see langword="null"/> scans with the default pass set.</param>
    /// <returns>A scan report; <see cref="GamePatchReport.Errors"/> is non-empty if the assembly could not be read.</returns>
    public static GamePatchReport Scan(string assemblyPath, GamePatcherApplyOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        string path = Path.GetFullPath(assemblyPath);
        var warnings = new List<string>();
        var errors = new List<string>();
        if (!File.Exists(path))
        {
            errors.Add($"Assembly not found: {path}");
            return new GamePatchReport(ScanOperation, null, [], warnings, errors, null);
        }

        options ??= new GamePatcherApplyOptions();
        bool contentReadersAvailable = !string.IsNullOrWhiteSpace(options.ContentReadersPath);
        bool modContentImagesAvailable = !string.IsNullOrWhiteSpace(options.ModContentImagesPath);
        string? contentRoot = NormalizeContentRoot(options.ContentRoot, errors);
        List<IGamePatchPass> selected = SelectPasses(options.PassIds, contentReadersAvailable, contentRoot is not null, modContentImagesAvailable, options, errors);
        ContentReadersReference? contentReaders = ResolveContentReadersReference(options.ContentReadersPath, errors);
        ModContentImagesReference? modContentImages = ResolveModContentImagesReference(options.ModContentImagesPath, errors);
        if (errors.Count > 0)
        {
            return new GamePatchReport(ScanOperation, null, [], warnings, errors, null);
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            using AssemblyDefinition assembly = AssemblyReader.Read(bytes, path, options.ReferenceDirectories);
            GameAssemblyInfo game = CreateAssemblyInfo(path, assembly, bytes.LongLength, ComputeSha256(bytes));
            IReadOnlyList<IGamePatchPass> passes = options.PassIds is null || options.PassIds.Count == 0
                ? SelectSingleAssemblyPasses(assembly.Name.Name, includeContentReadersPass: contentReaders is not null, includeContentRootPass: contentRoot is not null, includeModContentImagesPass: modContentImages is not null, options: options)
                : selected;
            contentRoot = ResolveSelectedContentRoot(passes, contentRoot);
            bool siblingXtilePatched = HasXtileDrawCacheHelpers(Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, GamePatchCatalog.XtileAssemblyName + ".dll"));
            List<GamePatchResult> results = ExecuteScanPasses(assembly, passes, warnings, contentReaders, contentRoot, modContentImages, siblingXtilePatched, Path.GetDirectoryName(path), null, options.ReferenceDirectories, options.SaveSerializationPath);
            return new GamePatchReport(ScanOperation, game, results, warnings, errors, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            errors.Add($"Failed to read assembly '{path}': {ex.Message}");
            return new GamePatchReport(ScanOperation, null, [], warnings, errors, null);
        }
    }

    /// <summary>
    /// Copies <paramref name="inputAssembly"/> to <paramref name="outputDirectory"/>, applies the selected passes
    /// (all passes applicable to the assembly by default) and verifies the written assembly. The patched assembly
    /// is written to a temporary file in the output directory, re-read with Cecil and only then moved over the final
    /// output path, so a failure never leaves a partial or broken output and never touches the input assembly.
    /// </summary>
    /// <param name="inputAssembly">Path to the input assembly (for example <c>Stardew Valley.dll</c> or <c>Newtonsoft.Json.dll</c>).</param>
    /// <param name="outputDirectory">Directory that receives the patched assembly; must differ from the input directory.</param>
    /// <param name="options">Optional pass selection; <see langword="null"/> applies every pass applicable to this assembly.</param>
    /// <returns>An apply report; when <see cref="GamePatchReport.Errors"/> is non-empty no output was written or replaced.</returns>
    public static GamePatchReport Apply(string inputAssembly, string outputDirectory, GamePatcherApplyOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputAssembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        options ??= GamePatcherApplyOptions.All;

        string inputPath = Path.GetFullPath(inputAssembly);
        string outputDir = Path.GetFullPath(outputDirectory);
        var warnings = new List<string>();
        var errors = new List<string>();
        var results = new List<GamePatchResult>();

        bool contentReadersAvailable = !string.IsNullOrWhiteSpace(options.ContentReadersPath);
        string? contentRoot = NormalizeContentRoot(options.ContentRoot, errors);
        bool modContentImagesAvailable = !string.IsNullOrWhiteSpace(options.ModContentImagesPath);
        List<IGamePatchPass> selected = SelectPasses(options.PassIds, contentReadersAvailable, contentRoot is not null, modContentImagesAvailable, options, errors);
        if (errors.Count > 0)
        {
            return new GamePatchReport(ApplyOperation, null, results, warnings, errors, null);
        }

        ContentReadersReference? contentReaders = ResolveContentReadersReference(options.ContentReadersPath, errors);
        ModContentImagesReference? modContentImages = ResolveModContentImagesReference(options.ModContentImagesPath, errors);
        if (errors.Count > 0)
        {
            return new GamePatchReport(ApplyOperation, null, results, warnings, errors, null);
        }

        contentRoot = ResolveSelectedContentRoot(selected, contentRoot);

        if (Directory.Exists(inputPath))
        {
            errors.Add($"Input assembly path '{inputPath}' is a directory; specify the assembly file.");
        }
        else if (!File.Exists(inputPath))
        {
            errors.Add($"Input assembly not found: {inputPath}");
        }

        string inputDirectory = Path.GetDirectoryName(inputPath) ?? string.Empty;
        if (PathsEqual(outputDir, inputDirectory))
        {
            errors.Add("Output directory must differ from the input assembly directory; the game/input directory is never modified.");
        }

        if (errors.Count > 0)
        {
            return new GamePatchReport(ApplyOperation, null, results, warnings, errors, null);
        }

        try
        {
            byte[] inputBytes = File.ReadAllBytes(inputPath);
            string inputSha256 = ComputeSha256(inputBytes);
            using AssemblyDefinition assembly = AssemblyReader.Read(inputBytes, inputPath, options.ReferenceDirectories);
            if (options.PassIds is null || options.PassIds.Count == 0)
            {
                selected = SelectSingleAssemblyPasses(assembly.Name.Name, includeContentReadersPass: contentReaders is not null, includeContentRootPass: contentRoot is not null, includeModContentImagesPass: modContentImages is not null, options: options).ToList();
                contentRoot = ResolveSelectedContentRoot(selected, contentRoot);
            }

            bool siblingXtilePatched = HasXtileDrawCacheHelpers(Path.Combine(inputDirectory, GamePatchCatalog.XtileAssemblyName + ".dll"));
            return RunAndWriteAssembly(inputPath, inputBytes, inputSha256, assembly, selected, contentReaders, contentRoot, modContentImages, options.ReferenceDirectories, outputDir, siblingXtilePatched, options.SaveSerializationPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or NotSupportedException)
        {
            errors.Add($"Apply failed: {ex.Message}");
            return new GamePatchReport(ApplyOperation, null, results, warnings, errors, null);
        }
    }

    /// <summary>
    /// Scans every target assembly slot in a game directory: the main game assembly (<c>Stardew Valley.dll</c>)
    /// plus every additional target assembly declared by a pass (for example <c>Newtonsoft.Json.dll</c>). The
    /// directory is only read; a target assembly that is not present is reported with its passes skipped.
    /// </summary>
    /// <param name="gameDirectory">Directory containing the game's managed assemblies.</param>
    /// <param name="options">Optional pass selection/reference options; <see langword="null"/> scans with the default pass set (main game assembly plus <c>Newtonsoft.Json.dll</c>).</param>
    /// <returns>A per-assembly and overall scan report; <see cref="GamePatchSetReport.Errors"/> is non-empty if the directory or a present assembly could not be read or its identity does not match.</returns>
    public static GamePatchSetReport ScanAssemblies(string gameDirectory, GamePatcherApplyOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        string gameDir = Path.GetFullPath(gameDirectory);
        var entries = new List<GameAssemblyPatchReport>();
        var setWarnings = new List<string>();
        var setErrors = new List<string>();
        if (!Directory.Exists(gameDir))
        {
            setErrors.Add($"Game directory not found: {gameDir}");
            return new GamePatchSetReport(ScanOperation, gameDir, null, entries, setWarnings, setErrors, new GamePatchSummary(0, 0, 0, 0, 0, 0, 0));
        }

        options ??= new GamePatcherApplyOptions();
        bool contentReadersAvailable = !string.IsNullOrWhiteSpace(options.ContentReadersPath);
        bool modContentImagesAvailable = !string.IsNullOrWhiteSpace(options.ModContentImagesPath);
        string? contentRoot = NormalizeContentRoot(options.ContentRoot, setErrors);
        List<IGamePatchPass> selected = SelectPasses(options.PassIds, contentReadersAvailable, contentRoot is not null, modContentImagesAvailable, options, setErrors);
        ContentReadersReference? contentReaders = ResolveContentReadersReference(options.ContentReadersPath, setErrors);
        ModContentImagesReference? modContentImages = ResolveModContentImagesReference(options.ModContentImagesPath, setErrors);
        if (setErrors.Count > 0)
        {
            return new GamePatchSetReport(ScanOperation, gameDir, null, entries, setWarnings, setErrors, new GamePatchSummary(0, 0, 0, 0, 0, 0, 0));
        }

        contentRoot = ResolveSelectedContentRoot(selected, contentRoot);
        var selectedSet = new HashSet<IGamePatchPass>(selected);
        bool siblingXtilePatched = HasXtileDrawCacheHelpers(Path.Combine(gameDir, GamePatchCatalog.XtileAssemblyName + ".dll"));
        var scanReportsBySlot = new Dictionary<TargetAssemblySlot, GameAssemblyPatchReport>();
        TargetAssemblySlot? xtileSlot = TargetSlots.FirstOrDefault(slot => string.Equals(slot.TargetAssembly, GamePatchCatalog.XtileAssemblyName, StringComparison.OrdinalIgnoreCase));
        // Non-main target slots are scanned first so the main assembly's content-cache pass knows whether
        // the xTile slot provides (or already contains) the xtile-draw-cache helpers it depends on.
        foreach (TargetAssemblySlot slot in TargetSlots.OrderBy(slot => slot.IsMain ? 1 : 0))
        {
            IGamePatchPass[] scanPasses = slot.Passes
                .Where(pass => selectedSet.Contains(pass) && pass is not (IContentReadersPatchPass or IContentRootPatchPass))
                .ToArray();
            if (scanPasses.Length == 0)
            {
                continue;
            }

            string? path = FindAssemblyFile(gameDir, slot.FileName);
            if (path is null)
            {
                GamePatchResult[] skipped = scanPasses
                    .Select(pass => CreateAbsentAssemblyResult(slot, pass, gameDir))
                    .ToArray();
                var entryErrors = new List<string>();
                if (slot.IsMain)
                {
                    entryErrors.Add($"Game assembly '{slot.FileName}' was not found in '{gameDir}'.");
                }

                var report = new GamePatchReport(ScanOperation, null, skipped, [], entryErrors, null);
                scanReportsBySlot[slot] = new GameAssemblyPatchReport(slot.TargetAssembly, null, false, report);
                setErrors.AddRange(entryErrors.Select(error => $"[{slot.TargetAssembly}] {error}"));
                continue;
            }

            bool xtileReady = siblingXtilePatched;
            if (slot.IsMain && xtileSlot is not null && scanReportsBySlot.TryGetValue(xtileSlot, out GameAssemblyPatchReport? xtileEntry))
            {
                xtileReady = XtileSlotProvidesDrawCache(xtileEntry, gameDir);
            }

            GamePatchReport assemblyReport = ScanAssemblySlot(path, slot, scanPasses, contentReaders, contentRoot, modContentImages, options.ReferenceDirectories, xtileReady, options.SaveSerializationPath);
            scanReportsBySlot[slot] = new GameAssemblyPatchReport(slot.TargetAssembly, path, true, assemblyReport);
            setWarnings.AddRange(assemblyReport.Warnings.Select(warning => $"[{slot.TargetAssembly}] {warning}"));
            setErrors.AddRange(assemblyReport.Errors.Select(error => $"[{slot.TargetAssembly}] {error}"));
        }

        foreach (TargetAssemblySlot slot in TargetSlots)
        {
            if (scanReportsBySlot.TryGetValue(slot, out GameAssemblyPatchReport? entry))
            {
                entries.Add(entry);
            }
        }

        return new GamePatchSetReport(ScanOperation, gameDir, null, entries, setWarnings, setErrors, CreateSummary(entries, writtenCount: 0));
    }

    /// <summary>
    /// Patches every target assembly slot relevant to the selected passes in <paramref name="inputDirectory"/>
    /// (by default the main game assembly plus every additional target assembly such as <c>Newtonsoft.Json.dll</c>)
    /// into <paramref name="outputDirectory"/>. Each present target assembly is copied and patched atomically and
    /// independently: it is written to a temporary file in the output directory, re-read and verified, then moved
    /// into place, so a failure on one assembly leaves existing output for it untouched and never modifies the input
    /// directory. A selected target assembly that is not present in the input directory is reported with its passes
    /// skipped (not an error).
    /// </summary>
    /// <param name="inputDirectory">Directory containing the game's managed assemblies; never modified.</param>
    /// <param name="outputDirectory">Directory that receives the patched target assemblies; must differ from the input directory.</param>
    /// <param name="options">Optional pass selection; <see langword="null"/> or an empty list selects every pass.</param>
    /// <returns>A per-assembly and overall apply report; when <see cref="GamePatchSetReport.Errors"/> is non-empty at least one assembly failed (other assemblies may still have been written atomically).</returns>
    public static GamePatchSetReport ApplyAssemblies(string inputDirectory, string outputDirectory, GamePatcherApplyOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        options ??= GamePatcherApplyOptions.All;
        string gameDir = Path.GetFullPath(inputDirectory);
        string outputDir = Path.GetFullPath(outputDirectory);
        var entries = new List<GameAssemblyPatchReport>();
        var setWarnings = new List<string>();
        var setErrors = new List<string>();

        bool contentReadersAvailable = !string.IsNullOrWhiteSpace(options.ContentReadersPath);
        string? contentRoot = NormalizeContentRoot(options.ContentRoot, setErrors);
        bool modContentImagesAvailable = !string.IsNullOrWhiteSpace(options.ModContentImagesPath);
        List<IGamePatchPass> selected = SelectPasses(options.PassIds, contentReadersAvailable, contentRoot is not null, modContentImagesAvailable, options, setErrors);
        if (setErrors.Count > 0)
        {
            return new GamePatchSetReport(ApplyOperation, gameDir, outputDir, entries, setWarnings, setErrors, new GamePatchSummary(0, 0, 0, 0, 0, 0, 0));
        }

        ContentReadersReference? contentReaders = ResolveContentReadersReference(options.ContentReadersPath, setErrors);
        ModContentImagesReference? modContentImages = ResolveModContentImagesReference(options.ModContentImagesPath, setErrors);
        if (setErrors.Count > 0)
        {
            return new GamePatchSetReport(ApplyOperation, gameDir, outputDir, entries, setWarnings, setErrors, new GamePatchSummary(0, 0, 0, 0, 0, 0, 0));
        }

        contentRoot = ResolveSelectedContentRoot(selected, contentRoot);

        if (!Directory.Exists(gameDir))
        {
            setErrors.Add($"Game directory not found: {gameDir}");
        }
        else if (PathsEqual(outputDir, gameDir))
        {
            setErrors.Add("Output directory must differ from the input assembly directory; the game/input directory is never modified.");
        }

        if (setErrors.Count > 0)
        {
            return new GamePatchSetReport(ApplyOperation, gameDir, outputDir, entries, setWarnings, setErrors, new GamePatchSummary(0, 0, 0, 0, 0, 0, 0));
        }

        var selectedSet = new HashSet<IGamePatchPass>(selected);
        bool siblingXtilePatched = HasXtileDrawCacheHelpers(Path.Combine(gameDir, GamePatchCatalog.XtileAssemblyName + ".dll"));
        var applyReportsBySlot = new Dictionary<TargetAssemblySlot, GameAssemblyPatchReport>();
        TargetAssemblySlot? xtileSlot = TargetSlots.FirstOrDefault(slot => string.Equals(slot.TargetAssembly, GamePatchCatalog.XtileAssemblyName, StringComparison.OrdinalIgnoreCase));
        // Non-main target slots (xTile, Newtonsoft) are patched first so the main assembly's content-cache
        // pass can require the xtile-draw-cache helpers from this run; reports keep the catalog slot order.
        foreach (TargetAssemblySlot slot in TargetSlots.OrderBy(slot => slot.IsMain ? 1 : 0))
        {
            List<IGamePatchPass> slotPasses = slot.Passes.Where(selectedSet.Contains).ToList();
            if (slotPasses.Count == 0)
            {
                continue;
            }

            string? path = FindAssemblyFile(gameDir, slot.FileName);
            if (path is null)
            {
                GamePatchResult[] skipped = slotPasses
                    .Select(pass => CreateAbsentAssemblyResult(slot, pass, gameDir))
                    .ToArray();
                var entryErrors = new List<string>();
                if (slot.IsMain)
                {
                    entryErrors.Add($"Game assembly '{slot.FileName}' was not found in '{gameDir}'.");
                }

                var report = new GamePatchReport(ApplyOperation, null, skipped, [], entryErrors, null);
                applyReportsBySlot[slot] = new GameAssemblyPatchReport(slot.TargetAssembly, null, false, report);
                setErrors.AddRange(entryErrors.Select(error => $"[{slot.TargetAssembly}] {error}"));
                continue;
            }

            bool xtileReady = siblingXtilePatched;
            if (slot.IsMain && xtileSlot is not null && applyReportsBySlot.TryGetValue(xtileSlot, out GameAssemblyPatchReport? xtileEntry))
            {
                xtileReady = XtileSlotProvidesDrawCache(xtileEntry, gameDir);
            }

            GamePatchReport assemblyReport = ApplyAssemblySlot(path, outputDir, slot, slotPasses, contentReaders, contentRoot, modContentImages, options.ReferenceDirectories, xtileReady, options.SaveSerializationPath);
            applyReportsBySlot[slot] = new GameAssemblyPatchReport(slot.TargetAssembly, path, true, assemblyReport);
            setWarnings.AddRange(assemblyReport.Warnings.Select(warning => $"[{slot.TargetAssembly}] {warning}"));
            setErrors.AddRange(assemblyReport.Errors.Select(error => $"[{slot.TargetAssembly}] {error}"));
        }

        foreach (TargetAssemblySlot slot in TargetSlots)
        {
            if (applyReportsBySlot.TryGetValue(slot, out GameAssemblyPatchReport? entry))
            {
                entries.Add(entry);
            }
        }

        return new GamePatchSetReport(
            ApplyOperation,
            gameDir,
            outputDir,
            entries,
            setWarnings,
            setErrors,
            CreateSummary(entries, entries.Count(entry => entry.Report.Output is not null)));
    }

    private static GamePatchReport ScanAssemblySlot(string path, TargetAssemblySlot slot, IReadOnlyList<IGamePatchPass> passes, ContentReadersReference? contentReaders, string? contentRoot, ModContentImagesReference? modContentImages, IReadOnlyList<string>? referenceDirectories, bool xtileDrawCachePatched = false, string? saveSerializationPath = null)
    {
        var warnings = new List<string>();
        var errors = new List<string>();
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            using AssemblyDefinition assembly = AssemblyReader.Read(bytes, path, referenceDirectories);
            GameAssemblyInfo game = CreateAssemblyInfo(path, assembly, bytes.LongLength, ComputeSha256(bytes));
            if (!slot.IsMain && !string.Equals(assembly.Name.Name, slot.TargetAssembly, StringComparison.OrdinalIgnoreCase))
            {
                GamePatchResult[] unsupported = passes
                    .Select(pass => CreateMismatchResult(pass, path, assembly.Name.Name, slot.TargetAssembly))
                    .ToArray();
                errors.Add($"Assembly name mismatch for target assembly '{slot.TargetAssembly}': '{path}' contains '{assembly.Name.Name}'.");
                return new GamePatchReport(ScanOperation, game, unsupported, warnings, errors, null);
            }

            List<GamePatchResult> results = ExecuteScanPasses(assembly, passes, warnings, contentReaders, contentRoot, modContentImages, xtileDrawCachePatched, Path.GetDirectoryName(path), null, referenceDirectories, saveSerializationPath);
            return new GamePatchReport(ScanOperation, game, results, warnings, errors, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            errors.Add($"Failed to read assembly '{path}': {ex.Message}");
            return new GamePatchReport(ScanOperation, null, [], warnings, errors, null);
        }
    }

    private static GamePatchReport ApplyAssemblySlot(string path, string outputDirectory, TargetAssemblySlot slot, IReadOnlyList<IGamePatchPass> passes, ContentReadersReference? contentReaders, string? contentRoot, ModContentImagesReference? modContentImages, IReadOnlyList<string>? referenceDirectories, bool xtileDrawCachePatched = false, string? saveSerializationPath = null)
    {
        var warnings = new List<string>();
        var errors = new List<string>();
        try
        {
            byte[] inputBytes = File.ReadAllBytes(path);
            string inputSha256 = ComputeSha256(inputBytes);
            using AssemblyDefinition assembly = AssemblyReader.Read(inputBytes, path, referenceDirectories);
            if (!slot.IsMain && !string.Equals(assembly.Name.Name, slot.TargetAssembly, StringComparison.OrdinalIgnoreCase))
            {
                GameAssemblyInfo mismatchInfo = CreateAssemblyInfo(path, assembly, inputBytes.LongLength, inputSha256);
                GamePatchResult[] unsupported = passes
                    .Select(pass => CreateMismatchResult(pass, path, assembly.Name.Name, slot.TargetAssembly))
                    .ToArray();
                errors.Add($"Assembly name mismatch for target assembly '{slot.TargetAssembly}': '{path}' contains '{assembly.Name.Name}'.");
                return new GamePatchReport(ApplyOperation, mismatchInfo, unsupported, warnings, errors, null);
            }

            return RunAndWriteAssembly(path, inputBytes, inputSha256, assembly, passes, contentReaders, contentRoot, modContentImages, referenceDirectories, outputDirectory, xtileDrawCachePatched, saveSerializationPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            errors.Add($"Failed to read assembly '{path}': {ex.Message}");
            return new GamePatchReport(ApplyOperation, null, [], warnings, errors, null);
        }
    }

    private static List<GamePatchResult> ExecuteScanPasses(AssemblyDefinition assembly, IReadOnlyList<IGamePatchPass> passes, List<string> warnings, ContentReadersReference? contentReaders = null, string? contentRoot = null, ModContentImagesReference? modContentImages = null, bool xtileDrawCachePatched = false, string? inputDirectory = null, string? outputDirectory = null, IReadOnlyList<string>? referenceDirectories = null, string? saveSerializationPath = null)
    {
        var results = new List<GamePatchResult>(passes.Count);
        foreach (IGamePatchPass pass in passes)
        {
            GamePatchResult result;
            try
            {
                result = pass.Execute(new GamePatchExecution(assembly, pass.Definition, contentReaders, contentRoot, modContentImages, xtileDrawCachePatched, inputDirectory, outputDirectory, referenceDirectories, saveSerializationPath));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                warnings.Add($"Pass '{pass.Definition.Id}' failed during scan: {ex.Message}");
                result = new GamePatchResult(
                    pass.Definition.Id,
                    pass.Definition.Title,
                    GamePatchStatus.Unsupported,
                    $"Pass failed during scan: {ex.Message}",
                    [],
                    []);
            }

            if (result.Status == GamePatchStatus.Applied)
            {
                result = result with { Status = GamePatchStatus.Available };
            }

            results.Add(result);
        }

        return results;
    }

    private static GamePatchReport RunAndWriteAssembly(
        string inputPath,
        byte[] inputBytes,
        string inputSha256,
        AssemblyDefinition assembly,
        IReadOnlyList<IGamePatchPass> selected,
        ContentReadersReference? contentReaders,
        string? contentRoot,
        ModContentImagesReference? modContentImages,
        IReadOnlyList<string>? referenceDirectories,
        string outputDir,
        bool xtileDrawCachePatched = false,
        string? saveSerializationPath = null)
    {
        AddReferenceDirectories(assembly, referenceDirectories);
        var warnings = new List<string>();
        var errors = new List<string>();
        var results = new List<GamePatchResult>();
        GameAssemblyInfo gameInfo = CreateAssemblyInfo(inputPath, assembly, inputBytes.LongLength, inputSha256);

        foreach (IGamePatchPass pass in selected)
        {
            GamePatchResult result;
            try
            {
                result = pass.Execute(new GamePatchExecution(assembly, pass.Definition, contentReaders, contentRoot, modContentImages, xtileDrawCachePatched, Path.GetDirectoryName(inputPath), outputDir, referenceDirectories, saveSerializationPath));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                errors.Add($"Pass '{pass.Definition.Id}' failed: {ex.Message}");
                results.Add(new GamePatchResult(
                    pass.Definition.Id,
                    pass.Definition.Title,
                    GamePatchStatus.Unsupported,
                    $"Pass failed: {ex.Message}",
                    [],
                    []));
                break;
            }

            if (result.Status != GamePatchStatus.Applied && result.Changes.Count > 0)
            {
                errors.Add($"Pass '{pass.Definition.Id}' reported {result.Status} after committing edits; aborting to avoid a partial patch.");
                results.Add(result);
                break;
            }

            if (result.Status == GamePatchStatus.Applied && result.Changes.Count == 0)
            {
                errors.Add($"Pass '{pass.Definition.Id}' reported Applied without any edits; aborting.");
                results.Add(result);
                break;
            }

            results.Add(result);
        }

        if (errors.Count > 0)
        {
            return new GamePatchReport(ApplyOperation, gameInfo, results, warnings, errors, null);
        }

        try
        {
            bool anyApplied = results.Any(result => result.Status == GamePatchStatus.Applied);
            string outputPath = Path.Combine(outputDir, Path.GetFileName(inputPath));
            Directory.CreateDirectory(outputDir);
            string tempPath = Path.Combine(outputDir, $".{Path.GetFileName(inputPath)}.{Guid.NewGuid():N}.tmp");
            bool tempExists = false;
            try
            {
                if (anyApplied)
                {
                    using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        assembly.Write(stream, new WriterParameters { WriteSymbols = false });
                    }
                }
                else
                {
                    using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(inputBytes);
                    }
                }

                tempExists = true;

                string? outputMvid = VerifyOutputAssembly(tempPath, results, errors, referenceDirectories);
                if (errors.Count > 0 || outputMvid is null)
                {
                    return new GamePatchReport(ApplyOperation, gameInfo, results, warnings, errors, null);
                }

                byte[] outputBytes = File.ReadAllBytes(tempPath);
                File.Move(tempPath, outputPath, overwrite: true);
                tempExists = false;

                var output = new GamePatchOutput(
                    AssemblyPath: outputPath,
                    FileSizeBytes: outputBytes.LongLength,
                    Sha256: ComputeSha256(outputBytes),
                    ModuleVersionId: outputMvid,
                    Verified: true);
                return new GamePatchReport(ApplyOperation, gameInfo, results, warnings, errors, output);
            }
            finally
            {
                if (tempExists)
                {
                    TryDeleteFile(tempPath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or NotSupportedException)
        {
            errors.Add($"Apply failed: {ex.Message}");
            return new GamePatchReport(ApplyOperation, gameInfo, results, warnings, errors, null);
        }
    }

    private static void AddReferenceDirectories(AssemblyDefinition assembly, IReadOnlyList<string>? referenceDirectories)
    {
        if (referenceDirectories is null || referenceDirectories.Count == 0)
        {
            return;
        }

        if (assembly.MainModule.AssemblyResolver is not BaseAssemblyResolver resolver)
        {
            return;
        }

        foreach (string directory in referenceDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(directory.Trim());
            if (Directory.Exists(fullPath))
            {
                resolver.AddSearchDirectory(fullPath);
            }
        }
    }

    private static List<IGamePatchPass> SelectPasses(IReadOnlyList<string>? passIds, bool contentReadersAvailable, bool contentRootAvailable, bool modContentImagesAvailable, GamePatcherApplyOptions options, List<string> errors)
    {
        if (options.JsonSaves && options.ZlibSaves)
        {
            errors.Add("The 'json-saves' and 'compress-saves-zlib' passes are mutually exclusive: the SJ01 JSON container compresses its own payload; enable only one of --json-saves / --zlib-saves.");
            return [];
        }

        if (passIds is null || passIds.Count == 0)
        {
            return PassImplementations
                .Where(pass => contentReadersAvailable || pass is not IContentReadersPatchPass)
                .Where(pass => contentRootAvailable || pass is not IContentRootPatchPass)
                .Where(pass => modContentImagesAvailable || pass is not IModContentImagesPatchPass)
                .Where(pass => pass is not IOptInPatchPass || IsOptInPassEnabled(pass, options))
                .ToList();
        }

        var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rawId in passIds)
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                errors.Add("Pass id must not be empty.");
                continue;
            }

            string id = rawId.Trim();
            IGamePatchPass? matched = PassImplementations.FirstOrDefault(pass => string.Equals(pass.Definition.Id, id, StringComparison.OrdinalIgnoreCase));
            if (matched is null)
            {
                errors.Add($"Unknown pass id '{rawId}'. Known passes: {string.Join(", ", PassImplementations.Select(pass => pass.Definition.Id))}.");
            }
            else if (matched is IContentReadersPatchPass && !contentReadersAvailable)
            {
                errors.Add($"Pass '{matched.Definition.Id}' requires --content-readers <path> to a compiled ContentReaders.dll.");
            }
            else if (matched is IModContentImagesPatchPass && !modContentImagesAvailable)
            {
                errors.Add($"Pass '{matched.Definition.Id}' requires --mod-content-images <path> to a compiled StardewMAPI.Nx.ModContent.dll.");
            }
            else
            {
                requested.Add(id);
            }
        }

        if (requested.Contains(GamePatchCatalog.CompressSavesZlibId) && requested.Contains(GamePatchCatalog.JsonSavesId))
        {
            errors.Add("Passes 'json-saves' and 'compress-saves-zlib' are mutually exclusive: the SJ01 JSON container compresses its own payload; request only one of them.");
        }

        if (errors.Count > 0)
        {
            return [];
        }

        return PassImplementations
            .Where(pass => requested.Contains(pass.Definition.Id))
            .ToList();
    }

    private static IReadOnlyList<IGamePatchPass> SelectSingleAssemblyPasses(string assemblySimpleName, bool includeContentReadersPass, bool includeContentRootPass, bool includeModContentImagesPass = false, GamePatcherApplyOptions? options = null)
    {
        bool isDeclaredTarget = PassImplementations.Any(pass => pass.Definition.TargetAssembly is not null
            && string.Equals(pass.Definition.TargetAssembly, assemblySimpleName, StringComparison.OrdinalIgnoreCase));
        if (isDeclaredTarget)
        {
            return PassImplementations
                .Where(pass => pass.Definition.TargetAssembly is not null
                    && string.Equals(pass.Definition.TargetAssembly, assemblySimpleName, StringComparison.OrdinalIgnoreCase)
                    && (includeContentReadersPass || pass is not IContentReadersPatchPass)
                    && (includeModContentImagesPass || pass is not IModContentImagesPatchPass)
                    && (pass is not IOptInPatchPass || (options is not null && IsOptInPassEnabled(pass, options))))
                .ToArray();
        }

        return PassImplementations
            .Where(pass => pass.Definition.TargetAssembly is null
                && (includeContentReadersPass || pass is not IContentReadersPatchPass)
                && (includeContentReadersPass || pass is not IContentReadersPatchPass)
                && (includeContentRootPass || pass is not IContentRootPatchPass)
                && (includeModContentImagesPass || pass is not IModContentImagesPatchPass)
                && (pass is not IOptInPatchPass || (options is not null && IsOptInPassEnabled(pass, options))))
            .ToArray();
    }

    /// <summary>Gets whether an opt-in pass is enabled by its own option (each opt-in pass has an independent switch).</summary>
    private static bool IsOptInPassEnabled(IGamePatchPass pass, GamePatcherApplyOptions options) => pass.Definition.Id switch
    {
        GamePatchCatalog.CompressSavesZlibId => options.ZlibSaves,
        GamePatchCatalog.JsonSavesId => options.JsonSaves,
        GamePatchCatalog.SaveTimingId => options.SaveTiming,
        GamePatchCatalog.FpsProfileId => options.FpsProfile,
        GamePatchCatalog.SwitchOskId => options.SwitchOsk,
        _ => false,
    };

    private static string? NormalizeContentRoot(string? value, List<string> errors)
    {
        if (value is null)
        {
            return null;
        }

        string trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            errors.Add("ContentRoot must not be empty; pass a content root such as 'romfs:/Content' or omit the option.");
            return null;
        }

        if (trimmed.Length > 255)
        {
            errors.Add($"ContentRoot is too long ({trimmed.Length} characters; maximum 255).");
            return null;
        }

        if (trimmed.Any(char.IsControl))
        {
            errors.Add("ContentRoot must not contain control characters.");
            return null;
        }

        return trimmed;
    }

    private static string? ResolveSelectedContentRoot(IReadOnlyList<IGamePatchPass> selected, string? contentRoot) =>
        contentRoot is null && selected.Any(pass => pass is IContentRootPatchPass)
            ? GamePatchCatalog.DefaultNspContentRoot
            : contentRoot;

    private static ContentReadersReference? ResolveContentReadersReference(string? path, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errors.Add($"Invalid ContentReaders path '{path}': {ex.Message}");
            return null;
        }

        if (!File.Exists(fullPath))
        {
            errors.Add($"ContentReaders assembly not found: {fullPath}");
            return null;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(fullPath);
            using AssemblyDefinition assembly = AssemblyReader.Read(bytes, fullPath);
            if (!string.Equals(assembly.Name.Name, GamePatchCatalog.ContentReadersAssemblyName, StringComparison.Ordinal))
            {
                errors.Add($"ContentReaders assembly '{fullPath}' contains assembly '{assembly.Name.Name}' but '{GamePatchCatalog.ContentReadersAssemblyName}' was expected.");
                return null;
            }

            TypeDefinition? registration = assembly.MainModule.GetType(GamePatchCatalog.ContentReaderRegistrationTypeName);
            MethodDefinition? register = registration is null
                ? null
                : CecilMatch.FindMethod(registration, "Register", static method => method.IsStatic && method.IsPublic && method.Parameters.Count == 0 && method.ReturnType.MetadataType == MetadataType.Void);
            if (register is null)
            {
                errors.Add($"ContentReaders assembly '{fullPath}' does not contain public static void {GamePatchCatalog.ContentReaderRegistrationTypeName}.Register().");
                return null;
            }

            return new ContentReadersReference
            {
                AssemblyPath = fullPath,
                AssemblyName = assembly.Name.Name,
                AssemblyVersion = assembly.Name.Version ?? new Version(0, 0, 0, 0),
                Sha256 = ComputeSha256(bytes),
                RegistrationTypeName = GamePatchCatalog.ContentReaderRegistrationTypeName,
                RegisterMethodName = "Register",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            errors.Add($"Failed to read ContentReaders assembly '{fullPath}': {ex.Message}");
            return null;
        }
    }

    private static ModContentImagesReference? ResolveModContentImagesReference(string? path, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errors.Add($"Invalid ModContentImages path '{path}': {ex.Message}");
            return null;
        }

        if (!File.Exists(fullPath))
        {
            errors.Add($"ModContentImages assembly not found: {fullPath}");
            return null;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(fullPath);
            using AssemblyDefinition assembly = AssemblyReader.Read(bytes, fullPath);
            if (!string.Equals(assembly.Name.Name, GamePatchCatalog.ModContentImagesAssemblyName, StringComparison.Ordinal))
            {
                errors.Add($"ModContentImages assembly '{fullPath}' contains assembly '{assembly.Name.Name}' but '{GamePatchCatalog.ModContentImagesAssemblyName}' was expected.");
                return null;
            }

            TypeDefinition? helper = assembly.MainModule.GetType(GamePatchCatalog.ModContentImagesTypeName);
            MethodDefinition? decode = helper is null
                ? null
                : CecilMatch.FindMethod(
                    helper,
                    "LoadRawImageData",
                    static method => method.IsStatic
                        && method.IsPublic
                        && method.Parameters.Count == 3
                        && method.Parameters[0].ParameterType.FullName == "System.IO.FileInfo"
                        && method.Parameters[1].ParameterType is ByReferenceType firstByRef && firstByRef.ElementType.MetadataType == MetadataType.Int32
                        && method.Parameters[2].ParameterType is ByReferenceType secondByRef && secondByRef.ElementType.MetadataType == MetadataType.Int32
                        && method.ReturnType is ArrayType resultArray && resultArray.ElementType.FullName == "Microsoft.Xna.Framework.Color");
            if (decode is null)
            {
                errors.Add($"ModContentImages assembly '{fullPath}' does not contain public static Microsoft.Xna.Framework.Color[] {GamePatchCatalog.ModContentImagesTypeName}.LoadRawImageData(System.IO.FileInfo, out int, out int).");
                return null;
            }

            return new ModContentImagesReference
            {
                AssemblyPath = fullPath,
                AssemblyName = assembly.Name.Name,
                AssemblyVersion = assembly.Name.Version ?? new Version(0, 0, 0, 0),
                Sha256 = ComputeSha256(bytes),
                TypeName = GamePatchCatalog.ModContentImagesTypeName,
                MethodName = "LoadRawImageData",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            errors.Add($"Failed to read ModContentImages assembly '{fullPath}': {ex.Message}");
            return null;
        }
    }

    private static TargetAssemblySlot[] BuildTargetSlots()
    {
        var slots = new List<TargetAssemblySlot>
        {
            new(
                DefaultGameAssemblyName,
                DefaultGameAssemblyFileName,
                IsMain: true,
                PassImplementations.Where(pass => pass.Definition.TargetAssembly is null).ToArray()),
        };

        IEnumerable<string> additionalTargets = PassImplementations
            .Where(pass => pass.Definition.TargetAssembly is not null)
            .Select(pass => pass.Definition.TargetAssembly!)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string target in additionalTargets)
        {
            slots.Add(new TargetAssemblySlot(
                target,
                target + ".dll",
                IsMain: false,
                PassImplementations
                    .Where(pass => pass.Definition.TargetAssembly is not null
                        && string.Equals(pass.Definition.TargetAssembly, target, StringComparison.OrdinalIgnoreCase))
                    .ToArray()));
        }

        return [.. slots];
    }

    private static bool HasXtileDrawCacheHelpers(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            using AssemblyDefinition xtile = AssemblyReader.Read(path);
            TypeDefinition? device = xtile.MainModule.GetType("xTile.Display.XnaDisplayDevice");
            if (device is null)
            {
                return false;
            }

            if (!XtileDrawCachePass.HasCompletePatchShape(device))
            {
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private static bool XtileSlotProvidesDrawCache(GameAssemblyPatchReport xtileEntry, string gameDir)
    {
        if (xtileEntry.Present)
        {
            GamePatchResult? pass = xtileEntry.Report.Passes.FirstOrDefault(static result => result.Id == GamePatchCatalog.XtileDrawCacheId);
            if (pass is not null && pass.Status is GamePatchStatus.Applied or GamePatchStatus.Available)
            {
                return true;
            }
        }

        return HasXtileDrawCacheHelpers(FindAssemblyFile(gameDir, GamePatchCatalog.XtileAssemblyName + ".dll"));
    }

    private static string? FindAssemblyFile(string directory, string fileName)
    {
        string exactPath = Path.Combine(directory, fileName);
        if (File.Exists(exactPath))
        {
            return exactPath;
        }

        try
        {
            foreach (string candidate in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(Path.GetFileName(candidate), fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The directory was validated before this call; treat an enumeration failure as "not found".
        }

        return null;
    }

    private static GamePatchResult CreateAbsentAssemblyResult(TargetAssemblySlot slot, IGamePatchPass pass, string gameDir)
    {
        string reason = slot.IsMain
            ? $"Game assembly '{slot.FileName}' was not found in '{gameDir}'."
            : $"Target assembly '{slot.TargetAssembly}' was not found in '{gameDir}'.";
        return new GamePatchResult(pass.Definition.Id, pass.Definition.Title, GamePatchStatus.Skipped, reason, [], []);
    }

    private static GamePatchResult CreateMismatchResult(IGamePatchPass pass, string path, string actualAssemblyName, string expectedTargetAssembly) =>
        new(
            pass.Definition.Id,
            pass.Definition.Title,
            GamePatchStatus.Unsupported,
            $"File '{path}' contains assembly '{actualAssemblyName}' but target assembly '{expectedTargetAssembly}' was expected.",
            [],
            []);

    private static GamePatchSummary CreateSummary(IReadOnlyList<GameAssemblyPatchReport> entries, int writtenCount)
    {
        int available = 0;
        int applied = 0;
        int skipped = 0;
        int unsupported = 0;
        foreach (GameAssemblyPatchReport entry in entries)
        {
            foreach (GamePatchResult result in entry.Report.Passes)
            {
                switch (result.Status)
                {
                    case GamePatchStatus.Available:
                        available++;
                        break;
                    case GamePatchStatus.Applied:
                        applied++;
                        break;
                    case GamePatchStatus.Skipped:
                        skipped++;
                        break;
                    case GamePatchStatus.Unsupported:
                        unsupported++;
                        break;
                }
            }
        }

        return new GamePatchSummary(
            AssembliesTargeted: entries.Count,
            AssembliesPresent: entries.Count(entry => entry.Present),
            AssembliesWritten: writtenCount,
            PassesAvailable: available,
            PassesApplied: applied,
            PassesSkipped: skipped,
            PassesUnsupported: unsupported);
    }

    private static GameAssemblyInfo CreateAssemblyInfo(string path, AssemblyDefinition assembly, long fileSizeBytes, string sha256)
    {
        string? fileVersion = null;
        try
        {
            FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(versionInfo.FileVersion))
            {
                fileVersion = versionInfo.FileVersion;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // File version is informational only; metadata already carries the assembly version.
        }

        return new GameAssemblyInfo(
            AssemblyPath: path,
            AssemblyName: assembly.Name.Name,
            AssemblyVersion: assembly.Name.Version?.ToString() ?? string.Empty,
            FileVersion: fileVersion,
            ModuleVersionId: assembly.MainModule.Mvid.ToString("D"),
            TargetFramework: ReadTargetFramework(assembly),
            FileSizeBytes: fileSizeBytes,
            Sha256: sha256);
    }

    private static string? ReadTargetFramework(AssemblyDefinition assembly)
    {
        foreach (CustomAttribute attribute in assembly.CustomAttributes)
        {
            if (attribute.AttributeType.FullName == "System.Runtime.Versioning.TargetFrameworkAttribute"
                && attribute.ConstructorArguments.Count == 1
                && attribute.ConstructorArguments[0].Value is string targetFramework)
            {
                return targetFramework;
            }
        }

        return null;
    }

    private static string? VerifyOutputAssembly(string tempPath, IReadOnlyList<GamePatchResult> results, List<string> errors, IReadOnlyList<string>? referenceDirectories)
    {
        try
        {
            using AssemblyDefinition written = AssemblyReader.Read(tempPath, referenceDirectories);
            var methodsByName = new Dictionary<string, MethodDefinition>(StringComparer.Ordinal);
            foreach (TypeDefinition type in written.MainModule.GetTypes())
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    if (method.HasBody)
                    {
                        methodsByName[IlFormatting.MethodDisplayName(method)] = method;
                    }
                }
            }

            // Two passes can edit the same method (for example disable-local-multiplayer-init and
            // nsp-content-root both edit GameRunner..ctor). Every edit was IL-verified when committed;
            // the re-read body must verify and match the final edit for that method.
            var finalChangesByMethod = new Dictionary<string, GamePatchChange>(StringComparer.Ordinal);
            foreach (GamePatchResult result in results)
            {
                if (result.Status != GamePatchStatus.Applied)
                {
                    continue;
                }

                foreach (GamePatchChange change in result.Changes)
                {
                    // Cecil rebuilds metadata tables when writing, so method tokens may be reassigned;
                    // the declaring type + method name + parameter types are stable across the rewrite.
                    finalChangesByMethod[change.Method] = change;
                }
            }

            foreach (GamePatchChange change in finalChangesByMethod.Values)
            {
                if (!methodsByName.TryGetValue(change.Method, out MethodDefinition? method))
                {
                    errors.Add($"Output verification failed: method '{change.Method}' was not found in the written assembly.");
                    continue;
                }

                foreach (string verificationError in IlVerifier.Verify(method))
                {
                    errors.Add($"Output verification failed for '{change.Method}': {verificationError}");
                }

                string persistedHash = IlFormatting.HashBody(method);
                if (!string.Equals(persistedHash, change.AfterHash, StringComparison.Ordinal))
                {
                    errors.Add($"Output verification failed for '{change.Method}': re-read IL does not match the verified edit. Expected: {change.After} | Actual: {IlFormatting.Summarize(IlFormatting.FormatBody(method), 8)}");
                }
            }

            return written.MainModule.Mvid.ToString("D");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or NotSupportedException)
        {
            errors.Add($"Output verification failed: the written assembly could not be re-read: {ex.Message}");
            return null;
        }
    }

    private static string ComputeSha256(byte[] bytes)
    {
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    private static bool PathsEqual(string left, string right)
    {
        string a = CanonicalizeDirectoryPath(left);
        string b = CanonicalizeDirectoryPath(right);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(a, b, comparison);
    }

    /// <summary>
    /// Canonicalizes a directory path for containment/equality checks: resolves junctions/symlinks at every
    /// existing path component and expands Windows 8.3 short names so an alias cannot disguise the input directory.
    /// </summary>
    public static string CanonicalizeDirectoryPath(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string root = Path.GetPathRoot(full) ?? string.Empty;
        string remainder = full[root.Length..];
        string current = root;
        foreach (string part in remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            current = ExpandLongPath(current);
            if (Directory.Exists(current) || File.Exists(current))
            {
                try
                {
                    FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                    FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is not null)
                    {
                        current = ExpandLongPath(Path.GetFullPath(target.FullName));
                    }
                }
                catch (IOException)
                {
                    // Nonexistent/inaccessible link target: keep the lexical component.
                }
                catch (UnauthorizedAccessException)
                {
                    // Inaccessible link target: keep the lexical component.
                }
            }
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    private static string ExpandLongPath(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        try
        {
            var buffer = new System.Text.StringBuilder(Math.Max(260, path.Length + 1));
            uint length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
            if (length == 0)
            {
                return path;
            }

            if (length >= buffer.Capacity)
            {
                buffer.EnsureCapacity((int)length + 1);
                length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
                if (length == 0)
                {
                    return path;
                }
            }

            return buffer.ToString(0, (int)length);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return path;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string lpszShortPath, System.Text.StringBuilder lpszLongPath, uint cchBuffer);

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temporary output file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the temporary output file.
        }
    }

    private sealed record TargetAssemblySlot(string TargetAssembly, string FileName, bool IsMain, IGamePatchPass[] Passes);
}
