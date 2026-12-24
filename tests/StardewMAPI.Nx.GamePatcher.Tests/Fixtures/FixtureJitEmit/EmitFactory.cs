using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;

namespace FixtureJitEmit;

/// <summary>Target type with private fields and methods for the JIT-conduit fixture.</summary>
public class Holder
{
    private static int s_staticInt = 41;
    private static string s_staticText = "seed";
    private int _privateInt = 7;
    private string _privateText = "initial";

    public int PublicValue;

    public int Add(int a, int b) => a + b + _privateInt;

    public static int StaticAdd(int a, int b) => a + b;
}

/// <summary>Value type used for struct-owner / value-type-argument delegate tests.</summary>
public struct Counter
{
    public int Value;

    public int Bump(int delta)
    {
        Value += delta;
        return Value;
    }
}

/// <summary>
/// Mirrors the reflection-emit / compiled-expression factories used by real mods (BetterCrafting
/// ReflectionHelper, StardewUI GraphicsState / ExpressionFieldDescriptor / SafeCreateDelegate).
/// </summary>
public static class EmitFactory
{
    /// <summary>Instance field getter: ldarg.0; ldfld; ret + CreateDelegate(typeof(Func&lt;TOwner,TValue&gt;)).</summary>
    public static Func<TOwner, TValue> CreateGetter<TOwner, TValue>(FieldInfo field)
    {
        var dm = new DynamicMethod("Get_" + field.Name, typeof(TValue), [typeof(TOwner)], restrictedSkipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        return (Func<TOwner, TValue>)dm.CreateDelegate(typeof(Func<TOwner, TValue>));
    }

    /// <summary>Instance field setter: ldarg.0; ldarg.1; stfld; ret + CreateDelegate(typeof(Action&lt;TOwner,TValue&gt;)).</summary>
    public static Action<TOwner, TValue> CreateSetter<TOwner, TValue>(FieldInfo field)
    {
        var dm = new DynamicMethod("Set_" + field.Name, null, [typeof(TOwner), typeof(TValue)], restrictedSkipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stfld, field);
        il.Emit(OpCodes.Ret);
        return (Action<TOwner, TValue>)dm.CreateDelegate(typeof(Action<TOwner, TValue>));
    }

    /// <summary>Static field getter: ldsfld; ret + CreateDelegate&lt;Func&lt;TValue&gt;&gt;().</summary>
    public static Func<TValue> CreateStaticGetter<TValue>(FieldInfo field)
    {
        var dm = new DynamicMethod("GetStatic_" + field.Name, typeof(TValue), Type.EmptyTypes, restrictedSkipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldsfld, field);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<Func<TValue>>();
    }

    /// <summary>Static field setter: ldarg.0; stsfld; ret + CreateDelegate&lt;Action&lt;TValue&gt;&gt;().</summary>
    public static Action<TValue> CreateStaticSetter<TValue>(FieldInfo field)
    {
        var dm = new DynamicMethod("SetStatic_" + field.Name, null, [typeof(TValue)], restrictedSkipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Stsfld, field);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<Action<TValue>>();
    }

    /// <summary>
    /// Dynamic-delegate-type method caller (BetterCrafting CreateFuncInner shape): delegate type comes from
    /// Expression.GetFuncType at run time; struct owner uses ldarga.s 0.
    /// </summary>
    public static Delegate CreateFunc(MethodInfo method, Type ownerType, Type resultType, params Type[] argumentTypes)
    {
        var methodParameters = method.GetParameters();
        var dmParameters = new Type[1 + argumentTypes.Length];
        dmParameters[0] = ownerType;
        Array.Copy(argumentTypes, 0, dmParameters, 1, argumentTypes.Length);
        var funcArguments = new Type[2 + argumentTypes.Length];
        Array.Copy(dmParameters, funcArguments, dmParameters.Length);
        funcArguments[^1] = resultType;
        Type funcType = Expression.GetFuncType(funcArguments);
        var dm = new DynamicMethod("Call_" + method.Name, resultType, dmParameters, restrictedSkipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        if (ownerType.IsValueType)
        {
            il.Emit(OpCodes.Ldarga_S, (byte)0);
        }
        else
        {
            il.Emit(OpCodes.Ldarg_0);
        }

        for (byte index = 1; index <= methodParameters.Length; index++)
        {
            il.Emit(OpCodes.Ldarg_S, index);
        }

        il.Emit(method.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, method);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate(funcType);
    }

    /// <summary>Adds <paramref name="by"/> to a byref counter and returns the new value.</summary>
    public static int AddCap(ref int value, int by)
    {
        value += by;
        return value;
    }

    /// <summary>
    /// Branch/local interpreter check: returns the larger of two ints using a local and branches
    /// (if a > b return a else return b).
    /// </summary>
    public static Func<int, int, int> CreateMax()
    {
        var dm = new DynamicMethod("Max", typeof(int), [typeof(int), typeof(int)], restrictedSkipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder local = il.DeclareLocal(typeof(int));
        Label useB = il.DefineLabel();
        Label done = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ble_S, useB);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Stloc_S, local);
        il.Emit(OpCodes.Br_S, done);
        il.MarkLabel(useB);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stloc_S, local);
        il.MarkLabel(done);
        il.Emit(OpCodes.Ldloc_S, local);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<Func<int, int, int>>();
    }

    /// <summary>Expression field getter (StardewUI ExpressionFieldDescriptor.BuildGetter shape).</summary>
    public static Func<T, TValue> ExpressionGetter<T, TValue>(FieldInfo field)
    {
        ParameterExpression parameter = Expression.Parameter(typeof(T));
        return Expression.Lambda<Func<T, TValue>>(Expression.Field(parameter, field), parameter).Compile();
    }

    /// <summary>Expression field setter (StardewUI ExpressionFieldDescriptor.BuildSetter shape).</summary>
    public static Action<T, TValue> ExpressionSetter<T, TValue>(FieldInfo field)
    {
        ParameterExpression target = Expression.Parameter(typeof(T));
        ParameterExpression value = Expression.Parameter(typeof(TValue));
        return Expression.Lambda<Action<T, TValue>>(Expression.Assign(Expression.Field(target, field), value), target, value).Compile();
    }

    /// <summary>Expression call on a struct owner (StardewUI SafeCreateDelegate value-type shape).</summary>
    public static Func<Counter, int, int> ExpressionStructCall()
    {
        MethodInfo bump = typeof(Counter).GetMethod(nameof(Counter.Bump))!;
        ParameterExpression instance = Expression.Parameter(typeof(Counter));
        ParameterExpression delta = Expression.Parameter(typeof(int));
        return Expression.Lambda<Func<Counter, int, int>>(Expression.Call(instance, bump, delta), instance, delta).Compile();
    }

    /// <summary>Expression arithmetic (Add).</summary>
    public static Func<int, int> ExpressionAdd(int amount)
    {
        ParameterExpression value = Expression.Parameter(typeof(int));
        return Expression.Lambda<Func<int, int>>(Expression.Add(value, Expression.Constant(amount)), value).Compile();
    }
}
