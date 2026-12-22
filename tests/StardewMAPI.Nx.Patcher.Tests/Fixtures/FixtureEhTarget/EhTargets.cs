namespace FixtureEhTarget;

/// <summary>Synthetic targets with exception handlers for the EH-aware injector tests.</summary>
public class EhTargets
{
    private int finalized;
    private int bias = 1;

    public int CatchTarget(int value)
    {
        try
        {
            if (value == 0)
            {
                throw new InvalidOperationException("zero:" + value);
            }

            return value * 2;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    public int FinallyTarget(int value)
    {
        int sum = 0;
        try
        {
            for (int i = 0; i < value; i++)
            {
                sum += i;
            }
        }
        finally
        {
            finalized++;
        }

        return sum + bias;
    }

    public int NestedTarget(int value)
    {
        try
        {
            try
            {
                if (value < 0)
                {
                    throw new ArgumentException("neg");
                }

                return value + 10;
            }
            finally
            {
                finalized++;
            }
        }
        catch (ArgumentException)
        {
            return -5;
        }
    }

    public int BranchInTryTarget(int value)
    {
        try
        {
            if (value < 0)
            {
                return -1;
            }

            return value * 3;
        }
        finally
        {
            finalized++;
        }
    }

    public int LoopInTryTarget(int n)
    {
        int sum = 0;
        try
        {
            int i = 0;
            while (i < n)
            {
                sum += i;
                i++;
            }
        }
        finally
        {
            finalized++;
        }

        return sum;
    }

    public int PlainTwoTryTarget(int v)
    {
        int r = 0;
        try
        {
            r = v + 1;
        }
        finally
        {
            finalized++;
        }

        try
        {
            r += 10;
        }
        finally
        {
            finalized++;
        }

        return r;
    }

    public int ThrowTarget(int v)
    {
        try
        {
            if (v > 0)
            {
                throw new InvalidOperationException("x:" + v);
            }
        }
        finally
        {
            finalized++;
        }

        return 1;
    }

    public int FilterTarget(int v)
    {
        try
        {
            if (v == 0)
            {
                throw new InvalidOperationException("x");
            }

            return v;
        }
        catch (InvalidOperationException ex) when (ex.Message.Length > 0)
        {
            return -9;
        }
    }

    public int ComboTarget(int v)
    {
        try
        {
            if (v < 0)
            {
                throw new InvalidOperationException("neg");
            }

            return v * 2;
        }
        finally
        {
            finalized++;
        }
    }

    public int GetFinalized() => finalized;
}
