using System.Linq.Expressions;

namespace StardewMAPI.Nx.JitShim;

/// <summary>
/// AOT-safe replacement for <c>LambdaExpression.Compile()</c> / <c>Expression&lt;TDelegate&gt;.Compile()</c>.
/// The aot-jit-shim pass rewrites compile call sites to these methods; the expression tree is evaluated
/// by <see cref="ExprInterpreter"/> instead of being compiled to IL. Parameters are typed as
/// <see cref="LambdaExpression"/> so rewritten member references never nest method generic parameters
/// inside another signature type.
/// </summary>
public static class ExprShim
{
    /// <summary>Compiles an Action expression into a delegate.</summary>
    public static Action CompileAction(LambdaExpression expression) =>
        Bindings.RunAction(ExprInterpreter.Compile(expression));

    /// <summary>Compiles an Action&lt;T0&gt; expression into a delegate.</summary>
    public static Action<T0> CompileAction<T0>(LambdaExpression expression) =>
        Bindings.RunAction<T0>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles an Action&lt;T0, T1&gt; expression into a delegate.</summary>
    public static Action<T0, T1> CompileAction<T0, T1>(LambdaExpression expression) =>
        Bindings.RunAction<T0, T1>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles an Action&lt;T0, T1, T2&gt; expression into a delegate.</summary>
    public static Action<T0, T1, T2> CompileAction<T0, T1, T2>(LambdaExpression expression) =>
        Bindings.RunAction<T0, T1, T2>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles an Action&lt;T0, T1, T2, T3&gt; expression into a delegate.</summary>
    public static Action<T0, T1, T2, T3> CompileAction<T0, T1, T2, T3>(LambdaExpression expression) =>
        Bindings.RunAction<T0, T1, T2, T3>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles an Action&lt;T0, T1, T2, T3, T4&gt; expression into a delegate.</summary>
    public static Action<T0, T1, T2, T3, T4> CompileAction<T0, T1, T2, T3, T4>(LambdaExpression expression) =>
        Bindings.RunAction<T0, T1, T2, T3, T4>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles an Action&lt;T0, T1, T2, T3, T4, T5&gt; expression into a delegate.</summary>
    public static Action<T0, T1, T2, T3, T4, T5> CompileAction<T0, T1, T2, T3, T4, T5>(LambdaExpression expression) =>
        Bindings.RunAction<T0, T1, T2, T3, T4, T5>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles an Action&lt;T0, T1, T2, T3, T4, T5, T6&gt; expression into a delegate.</summary>
    public static Action<T0, T1, T2, T3, T4, T5, T6> CompileAction<T0, T1, T2, T3, T4, T5, T6>(LambdaExpression expression) =>
        Bindings.RunAction<T0, T1, T2, T3, T4, T5, T6>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles an Action&lt;T0, T1, T2, T3, T4, T5, T6, T7&gt; expression into a delegate.</summary>
    public static Action<T0, T1, T2, T3, T4, T5, T6, T7> CompileAction<T0, T1, T2, T3, T4, T5, T6, T7>(LambdaExpression expression) =>
        Bindings.RunAction<T0, T1, T2, T3, T4, T5, T6, T7>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a Func&lt;TResult&gt; expression into a delegate.</summary>
    public static Func<TResult> CompileFunc<TResult>(LambdaExpression expression) =>
        Bindings.RunFunc<TResult>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a Func&lt;T0, TResult&gt; expression into a delegate.</summary>
    public static Func<T0, TResult> CompileFunc<T0, TResult>(LambdaExpression expression) =>
        Bindings.RunFunc<T0, TResult>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a Func&lt;T0, T1, TResult&gt; expression into a delegate.</summary>
    public static Func<T0, T1, TResult> CompileFunc<T0, T1, TResult>(LambdaExpression expression) =>
        Bindings.RunFunc<T0, T1, TResult>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a Func&lt;T0, T1, T2, TResult&gt; expression into a delegate.</summary>
    public static Func<T0, T1, T2, TResult> CompileFunc<T0, T1, T2, TResult>(LambdaExpression expression) =>
        Bindings.RunFunc<T0, T1, T2, TResult>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a Func&lt;T0, T1, T2, T3, TResult&gt; expression into a delegate.</summary>
    public static Func<T0, T1, T2, T3, TResult> CompileFunc<T0, T1, T2, T3, TResult>(LambdaExpression expression) =>
        Bindings.RunFunc<T0, T1, T2, T3, TResult>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a Func&lt;T0, T1, T2, T3, T4, TResult&gt; expression into a delegate.</summary>
    public static Func<T0, T1, T2, T3, T4, TResult> CompileFunc<T0, T1, T2, T3, T4, TResult>(LambdaExpression expression) =>
        Bindings.RunFunc<T0, T1, T2, T3, T4, TResult>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a Func&lt;T0, T1, T2, T3, T4, T5, TResult&gt; expression into a delegate.</summary>
    public static Func<T0, T1, T2, T3, T4, T5, TResult> CompileFunc<T0, T1, T2, T3, T4, T5, TResult>(LambdaExpression expression) =>
        Bindings.RunFunc<T0, T1, T2, T3, T4, T5, TResult>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a Func&lt;T0, T1, T2, T3, T4, T5, T6, TResult&gt; expression into a delegate.</summary>
    public static Func<T0, T1, T2, T3, T4, T5, T6, TResult> CompileFunc<T0, T1, T2, T3, T4, T5, T6, TResult>(LambdaExpression expression) =>
        Bindings.RunFunc<T0, T1, T2, T3, T4, T5, T6, TResult>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a Func&lt;T0, T1, T2, T3, T4, T5, T6, T7, TResult&gt; expression into a delegate.</summary>
    public static Func<T0, T1, T2, T3, T4, T5, T6, T7, TResult> CompileFunc<T0, T1, T2, T3, T4, T5, T6, T7, TResult>(LambdaExpression expression) =>
        Bindings.RunFunc<T0, T1, T2, T3, T4, T5, T6, T7, TResult>(ExprInterpreter.Compile(expression));

    /// <summary>Compiles a typed expression whose delegate type is a generic parameter.</summary>
    public static TDelegate Compile<TDelegate>(LambdaExpression expression) where TDelegate : Delegate =>
        (TDelegate)CompileUntyped(expression);

    /// <summary>Compiles a typed expression whose delegate type is a generic parameter.</summary>
    public static TDelegate Compile<TDelegate>(LambdaExpression expression, bool preferInterpretation) where TDelegate : Delegate =>
        (TDelegate)CompileUntyped(expression);

    /// <summary>Compiles any lambda expression (whose delegate type is known only at run time).</summary>
    public static Delegate CompileUntyped(LambdaExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return Bindings.BindRunner(ExprInterpreter.Compile(expression), expression.Type);
    }

    /// <summary>Compiles any lambda expression (whose delegate type is known only at run time).</summary>
    public static Delegate CompileUntyped(LambdaExpression expression, bool preferInterpretation)
    {
        _ = preferInterpretation;
        return CompileUntyped(expression);
    }
}