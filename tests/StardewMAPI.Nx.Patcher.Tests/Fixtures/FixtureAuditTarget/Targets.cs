namespace FixtureAuditTarget;

public interface IWidget
{
    int Value { get; set; }
}

public interface IResult
{
}

public sealed class Result : IResult
{
}

public class Widget : IWidget
{
    public int Value { get; set; }

    public int Get() => Value;

    public Result Run() => new();
}

public class Base
{
    public int Foo(int x) => x + 1;
}

public class Derived : Base
{
    public int Foo(string s) => s.Length;

    public int Baz() => 1;
}

public class VoidFinalizerTarget
{
    public int Thrower() => throw new InvalidOperationException("boom");
}

public class MultiCtor
{
    public MultiCtor()
    {
    }

    public MultiCtor(int x)
    {
        _ = x;
    }
}

public class OneParamCtor
{
    public OneParamCtor(int x)
    {
        _ = x;
    }
}

public class Overloaded
{
    public int Bar() => 1;

    public int Bar(int x) => x + 1;
}


