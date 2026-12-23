namespace FixtureTarget;

/// <summary>Targets for the M4 dynamic-Harmony evaluator tests.</summary>
public class DynamicTargets
{
    public static int Compute(int a, int b) => a + b;

    public static int Throw(int value) => throw new InvalidOperationException("boom:" + value);

    public static int Double(int value) => value * 2;

    public static int FieldTarget(int value) => value + 1;

    public static int HelperTarget(int value) => value + 2;

    public static int MixedTarget(int value) => value * 3;

    public static int ProcessorTarget(int value) => value + 5;

    public static int PriorityTarget(int value) => value + 6;
}
