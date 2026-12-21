namespace ContractTarget;

/// <summary>Nested target types for the plan-contract tests (Cecil full names use '/', reflection uses '+').</summary>
public class Outer
{
    public int OuterAdd(int a, int b) => a + b;

    public int TakesInner(Inner inner) => inner is null ? 0 : 1;

    public class Inner
    {
        public int NestedAdd(int a, int b) => a + b;
    }

    public static class Deep
    {
        public class Deeper
        {
            public int DeepValue(int value) => value;
        }
    }
}
