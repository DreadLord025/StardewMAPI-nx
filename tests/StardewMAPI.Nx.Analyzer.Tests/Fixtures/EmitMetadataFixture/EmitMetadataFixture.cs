using System.Reflection.Emit;
using StardewModdingAPI;

namespace EmitMetadataFixture;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        _ = helper;
    }

    // Mirrors transpiler bodies that only consume opcode/label metadata types.
    public static string Describe(OpCode opcode) => opcode.Name ?? string.Empty;

    public static bool IsNop(OpCode opcode) => opcode == OpCodes.Nop;

    public static bool SameLabel(Label left, Label right) => left.Equals(right);
}
