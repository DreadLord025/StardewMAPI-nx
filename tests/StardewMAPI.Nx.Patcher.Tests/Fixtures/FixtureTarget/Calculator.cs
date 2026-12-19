namespace FixtureTarget;

/// <summary>Synthetic game-like target type used by the patcher tests.</summary>
public class Calculator
{
    private int offset = 5;
    private int total;
    private static int s_calls;

    public int Total
    {
        get => total;
        set => total = value;
    }

    public int Add(int a, int b)
    {
        s_calls++;
        return a + b + offset;
    }

    public int Compute(int value) => value * 2;

    public int Compute(int a, int b, int c) => a + b + c;

    public static int Multiply(int a, int b) => a * b;

    public int AddWithBranch(int a, int b)
    {
        if (a < 0)
        {
            return -1;
        }

        return a + b;
    }

    public void Reset()
    {
        s_calls = 0;
    }

    public int Subtract(int a, int b) => a - b;

    public int Ordered(int value) => value;

    public int Negate(int value) => -value;

    public int Untouched(int a, int b) => a + b;

    public int MethodLevelTarget(int value) => value + 1;

    public void Notify(int value)
    {
        s_calls += value;
    }
}
