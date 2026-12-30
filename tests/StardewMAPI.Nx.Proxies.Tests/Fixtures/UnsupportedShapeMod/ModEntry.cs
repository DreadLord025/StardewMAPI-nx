using StardewModdingAPI;

namespace FixtureUnsupportedShapeMod;

/// <summary>An interface with a pointer parameter: no reflection-forwarding proxy can express it.</summary>
public unsafe interface IUnsafePointerApi
{
    void Copy(byte* source, byte* destination);
}

/// <summary>An interface with a ref-returning member: the proxy emits a throwing member and a warning.</summary>
public interface IRefReturnApi
{
    ref int GetSlot();

    ref int Counter { get; }

    ref int this[int index] { get; }

    int Count { get; }
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        IUnsafePointerApi? pointerApi = helper.ModRegistry.GetApi<IUnsafePointerApi>("fixture.pointer");
        IRefReturnApi? refApi = helper.ModRegistry.GetApi<IRefReturnApi>("fixture.refreturn");
        _ = (pointerApi, refApi);
    }
}
