using System;

namespace MatrixGame;

/// <summary>Synthetic game-like target class used by the M3 Harmony fixture target assembly.</summary>
public class FarmProbe
{
    private int bonus = 5;
    private int calls;

    public int Calls => this.calls;

    public int Bonus => this.bonus;

    public int Score(int baseValue)
    {
        this.calls++;
        return baseValue + this.bonus;
    }

    public int Skipped(int value)
    {
        this.calls++;
        return value * 2;
    }

    public int RefTarget(int value, out int doubled)
    {
        this.calls++;
        doubled = value * 2;
        return value + this.bonus;
    }

    public int Throwing(int value)
    {
        this.calls++;
        if (value >= 0)
        {
            throw new InvalidOperationException("orig:" + value);
        }

        return value;
    }

    public int Branch(int value)
    {
        this.calls++;
        if (value < 0)
        {
            return -1;
        }

        return value + this.bonus;
    }
}

public static class Outer
{
    public class Inner
    {
        public int X;
        public int Sum(int add) => this.X + add;
    }
}
