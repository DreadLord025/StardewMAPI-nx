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


