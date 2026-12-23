namespace FixtureM1Target;

/// <summary>Synthetic targets for the Harmony M1 semantics tests (conventions, pass-through, __args, ...).</summary>
public class M1Targets
{
    public int ConventionTarget(int value) => value * 2;

    public int ConventionFinalizerTarget(int value) => throw new InvalidOperationException("conv:" + value);

    public int PassThroughTarget(int value) => value + 1;

    public int PassThroughAndVoidTarget(int value) => value + 1;

    public int RunOriginalTarget(int value) => value + 1;

    public int ArgsTarget(int a, int b, string s) => a + b + s.Length;

    public int RefArgsTarget(ref int value)
    {
        value += 5;
        return value;
    }

    public int OriginalMethodTarget(int value) => value + 1;

    public int ArgumentTarget(int first, string second) => first + second.Length;

    public int ArgumentNamedTarget(int first, string second) => first + second.Length;

    public int OrderTarget(int value) => value;

    public static int StaticTarget(int value) => value * 2;

    public int MemberTarget(int value) => value;

    public int StringMethodTarget(int value) => value + 2;
}

public struct StructTarget
{
    public int Value;

    public int Compute(int delta) => Value + delta;

    public int Mutate(int delta) => Value + delta;
}

public class FieldIndexTarget
{
    private int alpha = 3;
    private int beta = 4;

    public int Read() => alpha;

    public int ReadBeta() => beta;
}
