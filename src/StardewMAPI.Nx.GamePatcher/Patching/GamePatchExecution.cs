using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>
/// Per-pass execution context: gives a pass the in-memory assembly and records verified method edits.
/// </summary>
public sealed class GamePatchExecution
{
    private readonly List<GamePatchChange> _changes = [];
    private readonly List<string> _details = [];

    internal GamePatchExecution(AssemblyDefinition assembly, GamePatchDefinition definition, ContentReadersReference? contentReaders = null, string? contentRoot = null, ModContentImagesReference? modContentImages = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(definition);
        Assembly = assembly;
        Module = assembly.MainModule;
        Definition = definition;
        ContentReaders = contentReaders;
        ContentRoot = contentRoot;
        ModContentImages = modContentImages;
    }

    /// <summary>Gets the assembly being patched (in memory; never the input file).</summary>
    public AssemblyDefinition Assembly { get; }

    /// <summary>Gets the main module of <see cref="Assembly"/>.</summary>
    public ModuleDefinition Module { get; }

    /// <summary>Gets the definition of the pass being executed.</summary>
    public GamePatchDefinition Definition { get; }

    /// <summary>Gets the verified <c>ContentReaders.dll</c> reference supplied through <see cref="GamePatcherApplyOptions.ContentReadersPath"/>, or <see langword="null"/> when none was supplied.</summary>
    public ContentReadersReference? ContentReaders { get; }

    /// <summary>Gets the NSP content root supplied through <see cref="GamePatcherApplyOptions.ContentRoot"/>, or <see langword="null"/> when none was supplied.</summary>
    public string? ContentRoot { get; }

    /// <summary>Gets the verified <c>StardewMAPI.Nx.ModContent.dll</c> reference supplied through <see cref="GamePatcherApplyOptions.ModContentImagesPath"/>, or <see langword="null"/> when none was supplied.</summary>
    public ModContentImagesReference? ModContentImages { get; }

    /// <summary>Gets the verified edits committed so far by this pass.</summary>
    public IReadOnlyList<GamePatchChange> Changes => _changes;

    /// <summary>Gets additional notes recorded by this pass.</summary>
    public IReadOnlyList<string> Details => _details;

    /// <summary>Records an informational note in the pass result.</summary>
    public void AddDetail(string detail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);
        _details.Add(detail);
    }

    /// <summary>
    /// Applies <paramref name="applyEdit"/> to <paramref name="method"/>, verifies the resulting IL and records
    /// the before/after summary as a <see cref="GamePatchChange"/>. A verification failure throws, which aborts
    /// the whole apply so no broken output is written.
    /// </summary>
    public void CommitEdit(MethodDefinition method, string edit, Action<MethodEditor> applyEdit)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(edit);
        ArgumentNullException.ThrowIfNull(applyEdit);
        if (!method.HasBody && !method.HasPInvokeInfo)
        {
            throw new InvalidOperationException($"Method '{IlFormatting.MethodDisplayName(method)}' has no IL body to edit.");
        }

        IReadOnlyList<string> beforeLines = method.HasBody
            ? IlFormatting.FormatBody(method)
            : FormatPInvokeDeclaration(method);
        string beforeHash = IlFormatting.HashLines(beforeLines);
        int metadataToken = method.MetadataToken.ToInt32();

        applyEdit(new MethodEditor(method));

        if (!method.HasBody)
        {
            throw new InvalidOperationException($"Edit '{edit}' for '{IlFormatting.MethodDisplayName(method)}' did not produce a method body.");
        }

        IReadOnlyList<string> afterLines = IlFormatting.FormatBody(method);
        string afterHash = IlFormatting.HashLines(afterLines);
        IReadOnlyList<string> verificationErrors = IlVerifier.Verify(method);
        if (verificationErrors.Count > 0)
        {
            throw new InvalidOperationException(
                $"IL verification failed for '{IlFormatting.MethodDisplayName(method)}' after edit '{edit}': {string.Join("; ", verificationErrors)}");
        }

        int changed = InstructionDiff.Distance(beforeLines, afterLines);
        _changes.Add(new GamePatchChange(
            Method: IlFormatting.MethodDisplayName(method),
            MetadataToken: metadataToken,
            Edit: edit,
            InstructionsBefore: beforeLines.Count,
            InstructionsAfter: afterLines.Count,
            InstructionsChanged: changed,
            Before: IlFormatting.Summarize(beforeLines),
            After: IlFormatting.Summarize(afterLines),
            BeforeHash: beforeHash,
            AfterHash: afterHash));
    }

    /// <summary>
    /// Adds <paramref name="method"/> to <paramref name="type"/>, verifies its IL and records the addition as a
    /// <see cref="GamePatchChange"/>. A verification failure throws before the method is attached, which aborts the
    /// whole apply so no broken output is written. The recorded metadata token is <c>0</c> because the input
    /// assembly has no token for a newly added method; output verification matches the method by display name.
    /// </summary>
    public void CommitMethodAddition(TypeDefinition type, MethodDefinition method, string edit)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(edit);
        if (!ReferenceEquals(type.Module, Module))
        {
            throw new InvalidOperationException($"Cannot add method '{method.Name}' to type '{type.FullName}': the type is not part of the assembly being patched.");
        }

        if (!method.HasBody)
        {
            throw new InvalidOperationException($"Cannot add method '{type.FullName}::{method.Name}': it has no IL body.");
        }

        if (type.Methods.Contains(method))
        {
            throw new InvalidOperationException($"Method '{type.FullName}::{method.Name}' is already part of the type.");
        }

        IReadOnlyList<string> afterLines = IlFormatting.FormatBody(method);
        IReadOnlyList<string> verificationErrors = IlVerifier.Verify(method);
        if (verificationErrors.Count > 0)
        {
            throw new InvalidOperationException(
                $"IL verification failed for added method '{type.FullName}::{method.Name}' with edit '{edit}': {string.Join("; ", verificationErrors)}");
        }

        type.Methods.Add(method);
        string afterHash = IlFormatting.HashLines(afterLines);
        _changes.Add(new GamePatchChange(
            Method: IlFormatting.MethodDisplayName(method),
            MetadataToken: 0,
            Edit: edit,
            InstructionsBefore: 0,
            InstructionsAfter: afterLines.Count,
            InstructionsChanged: afterLines.Count,
            Before: "(method not present)",
            After: IlFormatting.Summarize(afterLines),
            BeforeHash: string.Empty,
            AfterHash: afterHash));
    }

    /// <summary>Creates an <see cref="GamePatchStatus.Applied"/> result for this pass.</summary>
    public GamePatchResult Applied(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (_changes.Count == 0)
        {
            throw new InvalidOperationException($"Pass '{Definition.Id}' reported Applied without committing any edit.");
        }

        return CreateResult(GamePatchStatus.Applied, reason);
    }

    /// <summary>Creates a <see cref="GamePatchStatus.Skipped"/> result; fails if edits were already committed.</summary>
    public GamePatchResult Skipped(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        EnsureNoPartialEdits(GamePatchStatus.Skipped);
        return CreateResult(GamePatchStatus.Skipped, reason);
    }

    /// <summary>Creates a <see cref="GamePatchStatus.Unsupported"/> result; fails if edits were already committed.</summary>
    public GamePatchResult Unsupported(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        EnsureNoPartialEdits(GamePatchStatus.Unsupported);
        return CreateResult(GamePatchStatus.Unsupported, reason);
    }

    private static IReadOnlyList<string> FormatPInvokeDeclaration(MethodDefinition method)
    {
        string module = method.PInvokeInfo?.Module?.Name ?? "?";
        string entryPoint = method.PInvokeInfo?.EntryPoint ?? method.Name;
        return [$"pinvoke {module}::{entryPoint}"];
    }

    private void EnsureNoPartialEdits(GamePatchStatus status)
    {
        if (_changes.Count > 0)
        {
            throw new InvalidOperationException($"Pass '{Definition.Id}' cannot report {status} after committing edits; validate the target before editing.");
        }
    }

    private GamePatchResult CreateResult(GamePatchStatus status, string reason) => new(
        Definition.Id,
        Definition.Title,
        status,
        reason,
        _changes.ToArray(),
        _details.ToArray());
}
