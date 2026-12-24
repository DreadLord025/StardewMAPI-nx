namespace FixtureM5Target;

public class AttrTargets
{
    public static int A1(int x) => x + 1;

    public static int B1() => 10;

    public static int B2(int x) => x + 20;

    public static int C1() => 5;
}

public class WrapperTargets
{
    public static int W1(int x) => x + 1;
}

public class PublicTargets
{
    public static int MethodA(int x) => x;
}

public class FieldTargets
{
    public static int FieldMethod(int x) => x;

    public int InstanceField(int x) => x;
}

public class GuardTargets
{
    public static int AndroidOnly(int x) => x;

    public static int Other(int x) => x;
}

public class FindTargets
{
    public int FindMe(int x) => x;

    public int NotMe(int x) => x;
}

public class LoopBase
{
    public virtual int Value() => 1;
}

public class LoopDerived : LoopBase
{
    public override int Value() => 2;
}

public class LoopUnrelated
{
    public int Value() => 3;
}

public class TupleTarget
{
    public int FindMe(int x) => x + 5;
}

public class ItemBase
{
    public int Stack;
}

public class RingItem : ItemBase
{
    public virtual RingItem Combine(RingItem other) => new RingItem { Stack = Stack + other.Stack };
}

public class ColorObject : ItemBase
{
}

public class ColorTarget
{
    public static ColorObject Create() => new ColorObject { Stack = 1 };
}

public class OutTargets
{
    public static bool TrySet(out ColorObject? colored)
    {
        colored = new ColorObject { Stack = 5 };
        return true;
    }
}
