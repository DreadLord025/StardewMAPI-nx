namespace FixtureTarget;

/// <summary>Synthetic target methods for patcher v2 features (__state, finalizers, ref args).</summary>
public class Probe
{
    public int StateTarget(int value) => value * 10;

    public int StateSkipTarget(int value) => value * 10;

    public int MismatchTarget(int value) => value;

    public int RefArgTarget(int value) => value * 2;

    public int RefParamTarget(ref int value)
    {
        value *= 2;
        return value;
    }

    public int MultipleAttributeTarget(int value) => value + 1;

    public int FinalizerThrow(int value)
    {
        throw new InvalidOperationException("boom:" + value);
    }

    public int FinalizerReplace(int value)
    {
        throw new InvalidOperationException("original:" + value);
    }

    public int FinalizerVoid(int value)
    {
        throw new InvalidOperationException("void:" + value);
    }

    public int FinalizerStateTarget(int value)
    {
        throw new InvalidOperationException("state-orig:" + value);
    }

    public int FinalizerSuccess(int value) => value;

    public int FinalizerPassthrough(int value)
    {
        throw new InvalidOperationException("pass:" + value);
    }

    public int FinalizerRefExceptionTarget(int value)
    {
        throw new InvalidOperationException("ref:" + value);
    }

    public int FinalizerChainTarget(int value)
    {
        throw new InvalidOperationException("chain:" + value);
    }

    public int FinalizerOnBranchTarget(int value)
    {
        if (value < 0)
        {
            return -1;
        }

        return value * 2;
    }

    public int EhTarget(int value)
    {
        try
        {
            return value + 1;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }
}
