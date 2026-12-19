namespace StardewMAPI.Nx.GamePatcher;

/// <summary>One verified IL edit made to a single method.</summary>
/// <param name="Method">Display name of the edited method (<c>Type::Method(ParameterTypes)</c>).</param>
/// <param name="MetadataToken">CLR metadata token of the method in the input assembly (Cecil reassigns method tokens when writing the output assembly, so output verification matches methods by display name).</param>
/// <param name="Edit">Human-readable description of the edit.</param>
/// <param name="InstructionsBefore">Instruction count before the edit.</param>
/// <param name="InstructionsAfter">Instruction count after the edit.</param>
/// <param name="InstructionsChanged">Levenshtein distance between the before and after instruction text (inserted, removed or replaced instructions).</param>
/// <param name="Before">Compact summary of the method body before the edit.</param>
/// <param name="After">Compact summary of the method body after the edit.</param>
/// <param name="BeforeHash">SHA-256 of the canonical before instruction text.</param>
/// <param name="AfterHash">SHA-256 of the canonical after instruction text; compared again after the output is re-read.</param>
public sealed record GamePatchChange(
    string Method,
    int MetadataToken,
    string Edit,
    int InstructionsBefore,
    int InstructionsAfter,
    int InstructionsChanged,
    string Before,
    string After,
    string BeforeHash,
    string AfterHash);
