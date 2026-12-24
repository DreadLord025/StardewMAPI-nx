// Synthetic stand-in for Stardew's Netcode.NetFieldBase<T, TSelf> wrapper hierarchy (used by SaveJsonDynamicTests).
namespace Netcode;

public abstract class NetFieldBase<T, TSelf>
{
    public T Value { get; set; } = default!;
}

public sealed class FakeNetString : NetFieldBase<string, FakeNetString>
{
    public FakeNetString()
    {
        Value = string.Empty;
    }
}
