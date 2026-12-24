namespace StardewMAPI.Nx.JitShim;

// Typed invoker classes bridge a boxed Func<object?[], object?> runner to a typed delegate. They are
// created by Bindings.BindAction/BindFunc/ExprShim.Compile* inside generic code so Mono AOT compiles
// every instantiation statically referenced from the rewritten mod assembly.

internal sealed class Act0
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Act0(global::System.Func<object?[], object?> run) => _run = run;

    internal void Invoke()
    {
        var args = global::System.Array.Empty<object?>();
        _run(args);
    }
}

internal sealed class Act1<T0>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Act1(global::System.Func<object?[], object?> run) => _run = run;

    internal void Invoke(T0 a0)
    {
        var args = new object?[1];
        args[0] = a0;
        _run(args);
    }
}

internal sealed class Act2<T0, T1>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Act2(global::System.Func<object?[], object?> run) => _run = run;

    internal void Invoke(T0 a0, T1 a1)
    {
        var args = new object?[2];
        args[0] = a0;
        args[1] = a1;
        _run(args);
    }
}

internal sealed class Act3<T0, T1, T2>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Act3(global::System.Func<object?[], object?> run) => _run = run;

    internal void Invoke(T0 a0, T1 a1, T2 a2)
    {
        var args = new object?[3];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        _run(args);
    }
}

internal sealed class Act4<T0, T1, T2, T3>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Act4(global::System.Func<object?[], object?> run) => _run = run;

    internal void Invoke(T0 a0, T1 a1, T2 a2, T3 a3)
    {
        var args = new object?[4];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        _run(args);
    }
}

internal sealed class Act5<T0, T1, T2, T3, T4>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Act5(global::System.Func<object?[], object?> run) => _run = run;

    internal void Invoke(T0 a0, T1 a1, T2 a2, T3 a3, T4 a4)
    {
        var args = new object?[5];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        args[4] = a4;
        _run(args);
    }
}

internal sealed class Act6<T0, T1, T2, T3, T4, T5>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Act6(global::System.Func<object?[], object?> run) => _run = run;

    internal void Invoke(T0 a0, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5)
    {
        var args = new object?[6];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        args[4] = a4;
        args[5] = a5;
        _run(args);
    }
}

internal sealed class Act7<T0, T1, T2, T3, T4, T5, T6>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Act7(global::System.Func<object?[], object?> run) => _run = run;

    internal void Invoke(T0 a0, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6)
    {
        var args = new object?[7];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        args[4] = a4;
        args[5] = a5;
        args[6] = a6;
        _run(args);
    }
}

internal sealed class Act8<T0, T1, T2, T3, T4, T5, T6, T7>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Act8(global::System.Func<object?[], object?> run) => _run = run;

    internal void Invoke(T0 a0, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7)
    {
        var args = new object?[8];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        args[4] = a4;
        args[5] = a5;
        args[6] = a6;
        args[7] = a7;
        _run(args);
    }
}

internal sealed class Fn0<TR>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Fn0(global::System.Func<object?[], object?> run) => _run = run;

    internal TR Invoke()
    {
        var args = global::System.Array.Empty<object?>();
        return (TR)_run(args)!;
    }
}

internal sealed class Fn1<T0, TR>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Fn1(global::System.Func<object?[], object?> run) => _run = run;

    internal TR Invoke(T0 a0)
    {
        var args = new object?[1];
        args[0] = a0;
        return (TR)_run(args)!;
    }
}

internal sealed class Fn2<T0, T1, TR>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Fn2(global::System.Func<object?[], object?> run) => _run = run;

    internal TR Invoke(T0 a0, T1 a1)
    {
        var args = new object?[2];
        args[0] = a0;
        args[1] = a1;
        return (TR)_run(args)!;
    }
}

internal sealed class Fn3<T0, T1, T2, TR>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Fn3(global::System.Func<object?[], object?> run) => _run = run;

    internal TR Invoke(T0 a0, T1 a1, T2 a2)
    {
        var args = new object?[3];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        return (TR)_run(args)!;
    }
}

internal sealed class Fn4<T0, T1, T2, T3, TR>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Fn4(global::System.Func<object?[], object?> run) => _run = run;

    internal TR Invoke(T0 a0, T1 a1, T2 a2, T3 a3)
    {
        var args = new object?[4];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        return (TR)_run(args)!;
    }
}

internal sealed class Fn5<T0, T1, T2, T3, T4, TR>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Fn5(global::System.Func<object?[], object?> run) => _run = run;

    internal TR Invoke(T0 a0, T1 a1, T2 a2, T3 a3, T4 a4)
    {
        var args = new object?[5];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        args[4] = a4;
        return (TR)_run(args)!;
    }
}

internal sealed class Fn6<T0, T1, T2, T3, T4, T5, TR>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Fn6(global::System.Func<object?[], object?> run) => _run = run;

    internal TR Invoke(T0 a0, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5)
    {
        var args = new object?[6];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        args[4] = a4;
        args[5] = a5;
        return (TR)_run(args)!;
    }
}

internal sealed class Fn7<T0, T1, T2, T3, T4, T5, T6, TR>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Fn7(global::System.Func<object?[], object?> run) => _run = run;

    internal TR Invoke(T0 a0, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6)
    {
        var args = new object?[7];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        args[4] = a4;
        args[5] = a5;
        args[6] = a6;
        return (TR)_run(args)!;
    }
}

internal sealed class Fn8<T0, T1, T2, T3, T4, T5, T6, T7, TR>
{
    private readonly global::System.Func<object?[], object?> _run;

    internal Fn8(global::System.Func<object?[], object?> run) => _run = run;

    internal TR Invoke(T0 a0, T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7)
    {
        var args = new object?[8];
        args[0] = a0;
        args[1] = a1;
        args[2] = a2;
        args[3] = a3;
        args[4] = a4;
        args[5] = a5;
        args[6] = a6;
        args[7] = a7;
        return (TR)_run(args)!;
    }
}
