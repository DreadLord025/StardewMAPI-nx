using System.Collections.Generic;

namespace FixtureTargetTranspiler;

/// <summary>Synthetic target type used by the offline transpiler tests (net8.0, loadable by the worker).</summary>
public class TranspilerTargets
{
    private int bias = 1;
    private int calls;

    public int Add(int a, int b)
    {
        calls++;
        return a + b + bias;
    }

    public int AddWithBranch(int a, int b)
    {
        if (a < 0)
        {
            return -1;
        }

        return a + b;
    }

    public int Scale(int value) => value * 3;

    public int AddBonus(int value) => value + 1;

    public int UseHelper(int value) => value + 1;

    public int CountOf(List<int> items) => items.Count;

    public int Chain(int value) => value + 1;

    public float IntTimesFloat(int value, float scale) => value * scale;

    public float FloatTimesInt(float scale, int value) => scale * value;

    public int CallWithFloats(float a, float b, float c, float d) => 0;

    public int NullTranspilerTarget(int value) => value + 5;

    public int ThrowMe(int value) => value;

    public int BadParameterTarget(int value) => value;

    public int MalformedBlockTarget(int value) => value;

    public int UndefinedLabelTarget(int value) => value;

    public int ClosureTarget(int value) => value * 2;

    public int HangTarget(int value) => value;

    public int WithTryFinally(int n)
    {
        int sum = 0;
        try
        {
            for (int i = 0; i < n; i++)
            {
                sum += i;
            }
        }
        finally
        {
            calls++;
        }

        return sum + bias;
    }

    public string Switch(int value)
    {
        switch (value)
        {
            case 0:
                return "zero";
            case 1:
                return "one";
            case 2:
                return "two";
            case 3:
                return "three";
            default:
                return "many";
        }
    }
}

/// <summary>Helper members referenced by transpiler-emitted operands.</summary>
public static class TranspilerHelpers
{
    public static int Bonus = 5;

    public static int Twice(int value) => value * 2;

    public static int Sum4(int a, int b, int c, int d) => a + b + c + d;
}
