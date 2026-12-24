using System.Reflection;

namespace StardewMAPI.Nx.JitShim;

/// <summary>
/// Creates typed delegates that run a <see cref="ShimDynamicMethod"/> through the IL interpreter. The
/// aot-jit-shim pass rewrites <c>DynamicMethod.CreateDelegate&lt;T&gt;()</c> and
/// <c>CreateDelegate(typeof(Func&lt;...&gt;))</c> call sites to these typed generic methods so the required
/// delegate instantiation is compiled by Mono AOT together with the mod's own generic code.
/// </summary>
public static class Bindings
{
    private static readonly object s_gate = new();
    private static MethodInfo?[]? s_actionBinders;
    private static MethodInfo?[]? s_funcBinders;

    /// <summary>Binds an Action delegate.</summary>
    public static Action BindAction(ShimDynamicMethod method) => RunAction(method.GetRunner());

    /// <summary>Binds an Action&lt;T0&gt; delegate.</summary>
    public static Action<T0> BindAction<T0>(ShimDynamicMethod method) => RunAction<T0>(method.GetRunner());

    /// <summary>Binds an Action&lt;T0, T1&gt; delegate.</summary>
    public static Action<T0, T1> BindAction<T0, T1>(ShimDynamicMethod method) => RunAction<T0, T1>(method.GetRunner());

    /// <summary>Binds an Action&lt;T0, T1, T2&gt; delegate.</summary>
    public static Action<T0, T1, T2> BindAction<T0, T1, T2>(ShimDynamicMethod method) => RunAction<T0, T1, T2>(method.GetRunner());

    /// <summary>Binds an Action&lt;T0, T1, T2, T3&gt; delegate.</summary>
    public static Action<T0, T1, T2, T3> BindAction<T0, T1, T2, T3>(ShimDynamicMethod method) => RunAction<T0, T1, T2, T3>(method.GetRunner());

    /// <summary>Binds an Action&lt;T0, T1, T2, T3, T4&gt; delegate.</summary>
    public static Action<T0, T1, T2, T3, T4> BindAction<T0, T1, T2, T3, T4>(ShimDynamicMethod method) => RunAction<T0, T1, T2, T3, T4>(method.GetRunner());

    /// <summary>Binds an Action&lt;T0, T1, T2, T3, T4, T5&gt; delegate.</summary>
    public static Action<T0, T1, T2, T3, T4, T5> BindAction<T0, T1, T2, T3, T4, T5>(ShimDynamicMethod method) => RunAction<T0, T1, T2, T3, T4, T5>(method.GetRunner());

    /// <summary>Binds an Action&lt;T0, T1, T2, T3, T4, T5, T6&gt; delegate.</summary>
    public static Action<T0, T1, T2, T3, T4, T5, T6> BindAction<T0, T1, T2, T3, T4, T5, T6>(ShimDynamicMethod method) => RunAction<T0, T1, T2, T3, T4, T5, T6>(method.GetRunner());

    /// <summary>Binds an Action&lt;T0, T1, T2, T3, T4, T5, T6, T7&gt; delegate.</summary>
    public static Action<T0, T1, T2, T3, T4, T5, T6, T7> BindAction<T0, T1, T2, T3, T4, T5, T6, T7>(ShimDynamicMethod method) => RunAction<T0, T1, T2, T3, T4, T5, T6, T7>(method.GetRunner());

    /// <summary>Binds a Func&lt;TResult&gt; delegate.</summary>
    public static Func<TResult> BindFunc<TResult>(ShimDynamicMethod method) => RunFunc<TResult>(method.GetRunner());

    /// <summary>Binds a Func&lt;T0, TResult&gt; delegate.</summary>
    public static Func<T0, TResult> BindFunc<T0, TResult>(ShimDynamicMethod method) => RunFunc<T0, TResult>(method.GetRunner());

    /// <summary>Binds a Func&lt;T0, T1, TResult&gt; delegate.</summary>
    public static Func<T0, T1, TResult> BindFunc<T0, T1, TResult>(ShimDynamicMethod method) => RunFunc<T0, T1, TResult>(method.GetRunner());

    /// <summary>Binds a Func&lt;T0, T1, T2, TResult&gt; delegate.</summary>
    public static Func<T0, T1, T2, TResult> BindFunc<T0, T1, T2, TResult>(ShimDynamicMethod method) => RunFunc<T0, T1, T2, TResult>(method.GetRunner());

    /// <summary>Binds a Func&lt;T0, T1, T2, T3, TResult&gt; delegate.</summary>
    public static Func<T0, T1, T2, T3, TResult> BindFunc<T0, T1, T2, T3, TResult>(ShimDynamicMethod method) => RunFunc<T0, T1, T2, T3, TResult>(method.GetRunner());

    /// <summary>Binds a Func&lt;T0, T1, T2, T3, T4, TResult&gt; delegate.</summary>
    public static Func<T0, T1, T2, T3, T4, TResult> BindFunc<T0, T1, T2, T3, T4, TResult>(ShimDynamicMethod method) => RunFunc<T0, T1, T2, T3, T4, TResult>(method.GetRunner());

    /// <summary>Binds a Func&lt;T0, T1, T2, T3, T4, T5, TResult&gt; delegate.</summary>
    public static Func<T0, T1, T2, T3, T4, T5, TResult> BindFunc<T0, T1, T2, T3, T4, T5, TResult>(ShimDynamicMethod method) => RunFunc<T0, T1, T2, T3, T4, T5, TResult>(method.GetRunner());

    /// <summary>Binds a Func&lt;T0, T1, T2, T3, T4, T5, T6, TResult&gt; delegate.</summary>
    public static Func<T0, T1, T2, T3, T4, T5, T6, TResult> BindFunc<T0, T1, T2, T3, T4, T5, T6, TResult>(ShimDynamicMethod method) => RunFunc<T0, T1, T2, T3, T4, T5, T6, TResult>(method.GetRunner());

    /// <summary>Binds a Func&lt;T0, T1, T2, T3, T4, T5, T6, T7, TResult&gt; delegate.</summary>
    public static Func<T0, T1, T2, T3, T4, T5, T6, T7, TResult> BindFunc<T0, T1, T2, T3, T4, T5, T6, T7, TResult>(ShimDynamicMethod method) => RunFunc<T0, T1, T2, T3, T4, T5, T6, T7, TResult>(method.GetRunner());

    internal static Action RunAction(global::System.Func<object?[], object?> run) => new(new Act0(run).Invoke);

    internal static Action<T0> RunAction<T0>(global::System.Func<object?[], object?> run) => new(new Act1<T0>(run).Invoke);

    internal static Action<T0, T1> RunAction<T0, T1>(global::System.Func<object?[], object?> run) => new(new Act2<T0, T1>(run).Invoke);

    internal static Action<T0, T1, T2> RunAction<T0, T1, T2>(global::System.Func<object?[], object?> run) => new(new Act3<T0, T1, T2>(run).Invoke);

    internal static Action<T0, T1, T2, T3> RunAction<T0, T1, T2, T3>(global::System.Func<object?[], object?> run) => new(new Act4<T0, T1, T2, T3>(run).Invoke);

    internal static Action<T0, T1, T2, T3, T4> RunAction<T0, T1, T2, T3, T4>(global::System.Func<object?[], object?> run) => new(new Act5<T0, T1, T2, T3, T4>(run).Invoke);

    internal static Action<T0, T1, T2, T3, T4, T5> RunAction<T0, T1, T2, T3, T4, T5>(global::System.Func<object?[], object?> run) => new(new Act6<T0, T1, T2, T3, T4, T5>(run).Invoke);

    internal static Action<T0, T1, T2, T3, T4, T5, T6> RunAction<T0, T1, T2, T3, T4, T5, T6>(global::System.Func<object?[], object?> run) => new(new Act7<T0, T1, T2, T3, T4, T5, T6>(run).Invoke);

    internal static Action<T0, T1, T2, T3, T4, T5, T6, T7> RunAction<T0, T1, T2, T3, T4, T5, T6, T7>(global::System.Func<object?[], object?> run) => new(new Act8<T0, T1, T2, T3, T4, T5, T6, T7>(run).Invoke);

    internal static Func<TResult> RunFunc<TResult>(global::System.Func<object?[], object?> run) => new(new Fn0<TResult>(run).Invoke);

    internal static Func<T0, TResult> RunFunc<T0, TResult>(global::System.Func<object?[], object?> run) => new(new Fn1<T0, TResult>(run).Invoke);

    internal static Func<T0, T1, TResult> RunFunc<T0, T1, TResult>(global::System.Func<object?[], object?> run) => new(new Fn2<T0, T1, TResult>(run).Invoke);

    internal static Func<T0, T1, T2, TResult> RunFunc<T0, T1, T2, TResult>(global::System.Func<object?[], object?> run) => new(new Fn3<T0, T1, T2, TResult>(run).Invoke);

    internal static Func<T0, T1, T2, T3, TResult> RunFunc<T0, T1, T2, T3, TResult>(global::System.Func<object?[], object?> run) => new(new Fn4<T0, T1, T2, T3, TResult>(run).Invoke);

    internal static Func<T0, T1, T2, T3, T4, TResult> RunFunc<T0, T1, T2, T3, T4, TResult>(global::System.Func<object?[], object?> run) => new(new Fn5<T0, T1, T2, T3, T4, TResult>(run).Invoke);

    internal static Func<T0, T1, T2, T3, T4, T5, TResult> RunFunc<T0, T1, T2, T3, T4, T5, TResult>(global::System.Func<object?[], object?> run) => new(new Fn6<T0, T1, T2, T3, T4, T5, TResult>(run).Invoke);

    internal static Func<T0, T1, T2, T3, T4, T5, T6, TResult> RunFunc<T0, T1, T2, T3, T4, T5, T6, TResult>(global::System.Func<object?[], object?> run) => new(new Fn7<T0, T1, T2, T3, T4, T5, T6, TResult>(run).Invoke);

    internal static Func<T0, T1, T2, T3, T4, T5, T6, T7, TResult> RunFunc<T0, T1, T2, T3, T4, T5, T6, T7, TResult>(global::System.Func<object?[], object?> run) => new(new Fn8<T0, T1, T2, T3, T4, T5, T6, T7, TResult>(run).Invoke);

    /// <summary>Binds an arbitrary delegate type at run time by inspecting its Invoke signature (Func/Action shapes).</summary>
    public static Delegate BindDelegate(ShimDynamicMethod method, Type delegateType) => BindByType(method, delegateType);

    /// <summary>Binds a generic delegate parameter at run time (Func/Action shapes).</summary>
    public static TDelegate BindDelegate<TDelegate>(ShimDynamicMethod method) where TDelegate : Delegate =>
        (TDelegate)BindByType(method, typeof(TDelegate));

    internal static Delegate BindByType(ShimDynamicMethod method, Type delegateType)
    {
        ArgumentNullException.ThrowIfNull(method);
        return BindRunner(method.GetRunner(), delegateType);
    }

    internal static Delegate BindRunner(global::System.Func<object?[], object?> run, Type delegateType)
    {
        // ponytail: a delegate type known only as a System.Type (Expression.GetFuncType-style) is bound through
        // MakeGenericMethod over the typed Run* binders. Mono AOT needs the instantiation (and Mono's gsharedvt
        // helper for value-type arguments) in the image; statically rewritten CreateDelegate<T>() call sites do
        // not depend on this path. Custom (non-Func/Action) delegate types are unsupported and throw clearly.
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(delegateType);
        if (!typeof(Delegate).IsAssignableFrom(delegateType))
        {
            throw new ArgumentException($"Type '{delegateType.FullName}' is not a delegate type.", nameof(delegateType));
        }

        MethodInfo invoke = delegateType.GetMethod("Invoke")
            ?? throw new ArgumentException($"Delegate type '{delegateType.FullName}' has no Invoke method.", nameof(delegateType));
        ParameterInfo[] parameters = invoke.GetParameters();
        if (invoke.ReturnType.IsByRef || invoke.ReturnType.IsPointer || invoke.ReturnType.IsByRefLike)
        {
            throw new NotSupportedException($"JitShim: delegate type '{delegateType.FullName}' has an unsupported byref/pointer return.");
        }

        var parameterTypes = new Type[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            Type parameterType = parameters[i].ParameterType;
            if (parameterType.IsByRef || parameterType.IsPointer || parameterType.IsByRefLike)
            {
                throw new NotSupportedException($"JitShim: delegate type '{delegateType.FullName}' has a byref/pointer parameter; only Func/Action delegates are supported.");
            }

            parameterTypes[i] = parameterType;
        }

        bool returnsVoid = invoke.ReturnType == typeof(void);
        if (!IsFuncOrAction(delegateType, returnsVoid, parameterTypes.Length))
        {
            throw new NotSupportedException($"JitShim: delegate type '{delegateType.FullName}' is not a Func/Action delegate; the AOT delegate conduit supports Func/Action shapes.");
        }

        if (parameterTypes.Length > 8)
        {
            throw new NotSupportedException($"JitShim: delegate type '{delegateType.FullName}' has more than 8 parameters.");
        }

        MethodInfo binder = ResolveBinder(returnsVoid, parameterTypes.Length);
        Type[] genericArguments = returnsVoid ? parameterTypes : [.. parameterTypes, invoke.ReturnType];
        if (genericArguments.Length > 0)
        {
            binder = binder.MakeGenericMethod(genericArguments);
        }

        try
        {
            return (Delegate)binder.Invoke(null, [run])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw new InvalidOperationException($"JitShim: failed to bind delegate type '{delegateType.FullName}': {ex.InnerException.Message}", ex.InnerException);
        }
    }

    private static bool IsFuncOrAction(Type delegateType, bool returnsVoid, int parameterCount)
    {
        Type? definition = delegateType.IsGenericType ? delegateType.GetGenericTypeDefinition() : null;
        if (returnsVoid)
        {
            if (parameterCount == 0 && delegateType == typeof(Action))
            {
                return true;
            }

            return definition == typeof(Action<>) || definition == typeof(Action<,>) || definition == typeof(Action<,,>) ||
                definition == typeof(Action<,,,>) || definition == typeof(Action<,,,,>) || definition == typeof(Action<,,,,,>) ||
                definition == typeof(Action<,,,,,,>) || definition == typeof(Action<,,,,,,,>);
        }

        return definition == typeof(Func<>) || definition == typeof(Func<,>) || definition == typeof(Func<,,>) ||
            definition == typeof(Func<,,,>) || definition == typeof(Func<,,,,>) || definition == typeof(Func<,,,,,>) ||
            definition == typeof(Func<,,,,,,>) || definition == typeof(Func<,,,,,,,>) || definition == typeof(Func<,,,,,,,,>);
    }

    private static MethodInfo ResolveBinder(bool returnsVoid, int parameterCount)
    {
        lock (s_gate)
        {
            if (returnsVoid)
            {
                s_actionBinders ??= BuildBinders("RunAction", 8);
                return s_actionBinders[parameterCount] ?? throw new NotSupportedException($"JitShim: no Action binder for {parameterCount} parameters.");
            }

            s_funcBinders ??= BuildBinders("RunFunc", 9);
            return s_funcBinders[parameterCount] ?? throw new NotSupportedException($"JitShim: no Func binder for {parameterCount} parameters.");
        }
    }

    private static MethodInfo?[] BuildBinders(string name, int maxArity)
    {
        var binders = new MethodInfo?[maxArity];
        foreach (MethodInfo candidate in typeof(Bindings).GetMethods(BindingFlags.NonPublic | BindingFlags.Static))
        {
            if (candidate.Name != name)
            {
                continue;
            }

            int genericCount = candidate.IsGenericMethodDefinition ? candidate.GetGenericArguments().Length : 0;
            int parameterCount = name == "RunFunc" ? genericCount - 1 : genericCount;
            if (parameterCount >= 0 && parameterCount < binders.Length && binders[parameterCount] is null)
            {
                binders[parameterCount] = candidate;
            }
        }

        return binders;
    }
}