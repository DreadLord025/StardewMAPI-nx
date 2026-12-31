using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using StardewMAPI.Nx.JitShim;
using Xunit;

namespace StardewMAPI.Nx.JitShim.Tests;

public sealed class ExprShimTests
{
    public sealed class Options
    {
        public bool Enabled { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    [Fact]
    public void Convert_TruncatesLikeCSharpAndCheckedThrows()
    {
        Expression<Func<double, int>> convert = x => (int)x;
        Func<double, int> convertFunc = ExprShim.CompileFunc<double, int>(convert);
        Assert.Equal(3, convertFunc(3.7));
        Assert.Equal(-3, convertFunc(-3.7));

        ParameterExpression x = Expression.Parameter(typeof(double), "x");
        Expression<Func<double, int>> checkedExpression = Expression.Lambda<Func<double, int>>(
            Expression.ConvertChecked(x, typeof(int)),
            x);
        Func<double, int> checkedFunc = ExprShim.CompileFunc<double, int>(checkedExpression);
        Assert.Equal(3, checkedFunc(3.7));
        Assert.Throws<OverflowException>(() => checkedFunc(1e20));
    }

    [Fact]
    public void LiftedNullableComparisonAndArithmetic_MatchCSharp()
    {
        Expression<Func<int?, bool>> lessOrEqual = n => n <= 5;
        Func<int?, bool> compare = ExprShim.CompileFunc<int?, bool>(lessOrEqual);
        Assert.False(compare(null));
        Assert.True(compare(5));
        Assert.False(compare(6));

        Expression<Func<int?, int?>> add = n => n + 1;
        Func<int?, int?> addFunc = ExprShim.CompileFunc<int?, int?>(add);
        Assert.Null(addFunc(null));
        Assert.Equal(3, addFunc(2));

        Expression<Func<int?, bool>> equals = n => n == 5;
        Func<int?, bool> equalsFunc = ExprShim.CompileFunc<int?, bool>(equals);
        Assert.False(equalsFunc(null));
        Assert.True(equalsFunc(5));
    }

    [Fact]
    public void SmallIntegerArithmeticAndBooleanXor_ReturnDeclaredTypes()
    {
        Expression<Func<short, short>> increment = s => (short)(s + 1);
        Func<short, short> incrementFunc = ExprShim.CompileFunc<short, short>(increment);
        Assert.Equal((short)3, incrementFunc(2));
        Assert.Equal(short.MinValue, incrementFunc(short.MaxValue));

        Expression<Func<uint, uint>> doubleUInt = x => x + x;
        Func<uint, uint> uintFunc = ExprShim.CompileFunc<uint, uint>(doubleUInt);
        Assert.Equal(10u, uintFunc(5u));

        Expression<Func<bool, bool, bool>> xor = (a, b) => a ^ b;
        Func<bool, bool, bool> xorFunc = ExprShim.CompileFunc<bool, bool, bool>(xor);
        Assert.True(xorFunc(true, false));
        Assert.False(xorFunc(true, true));

        Expression<Func<int, int>> shift = x => (x << 2) >> 1;
        Func<int, int> shiftFunc = ExprShim.CompileFunc<int, int>(shift);
        Assert.Equal(6, shiftFunc(3));
    }

    [Fact]
    public void NestedQuotedLambda_IsEvaluatedWithoutRealCompile()
    {
        ParameterExpression x = Expression.Parameter(typeof(int), "x");
        Expression<Func<int, int>> inner = Expression.Lambda<Func<int, int>>(
            Expression.Add(x, Expression.Constant(1)),
            x);
        ParameterExpression z = Expression.Parameter(typeof(int), "z");
        var outer = Expression.Lambda<Func<int, int>>(
            Expression.Invoke(inner, z),
            z);

        Func<int, int> compiled = ExprShim.CompileFunc<int, int>(outer);
        Assert.Equal(8, compiled(7));
    }

    [Fact]
    public void MemberInitAndListInit_AreEvaluated()
    {
        Expression<Func<Options>> create = () => new Options { Enabled = true, Name = "ok" };
        Options options = ExprShim.CompileFunc<Options>(create)();
        Assert.True(options.Enabled);
        Assert.Equal("ok", options.Name);

        Expression<Func<List<int>>> list = () => new List<int> { 1, 2, 3 };
        List<int> values = ExprShim.CompileFunc<List<int>>(list)();
        Assert.Equal([1, 2, 3], values);
    }

    [Fact]
    public void BlockAndIndexerAndTryCatch_AreEvaluated()
    {
        ParameterExpression p = Expression.Parameter(typeof(int), "p");
        ParameterExpression y = Expression.Variable(typeof(int), "y");
        var block = Expression.Lambda<Func<int, int>>(
            Expression.Block([y], Expression.Assign(y, Expression.Add(p, Expression.Constant(1))), Expression.Multiply(y, Expression.Constant(2))),
            p);
        Assert.Equal(6, ExprShim.CompileFunc<int, int>(block)(2));

        ParameterExpression list = Expression.Parameter(typeof(List<int>), "list");
        var indexer = Expression.Lambda<Func<List<int>, int>>(
            Expression.Property(list, "Item", Expression.Constant(1)),
            list);
        Assert.Equal(20, ExprShim.CompileFunc<List<int>, int>(indexer)([10, 20]));

        var tryCatch = Expression.Lambda<Func<int>>(
            Expression.TryCatch(
                Expression.Block(
                    Expression.Throw(Expression.New(typeof(DivideByZeroException).GetConstructor(Type.EmptyTypes)!)),
                    Expression.Constant(0)),
                Expression.Catch(typeof(DivideByZeroException), Expression.Constant(-1))));
        Assert.Equal(-1, ExprShim.CompileFunc<int>(tryCatch)());
    }

    [Fact]
    public void UnsupportedNode_FailsAtCompileTimeNotFirstInvoke()
    {
        var loop = Expression.Lambda<Action>(Expression.Loop(Expression.Empty()));
        Assert.Throws<NotSupportedException>(() => ExprShim.CompileAction(loop));
    }

    [Fact]
    public void ShimDynamicMethod_GetParameters_ReflectsSignatureAndDefineParameter()
    {
        var method = new ShimDynamicMethod("Set", typeof(void), [typeof(int), typeof(string)]);
        method.DefineParameter(1, ParameterAttributes.None, "value");
        method.DefineParameter(2, ParameterAttributes.None, "label");
        ShimILGenerator il = method.GetILGenerator();
        il.Emit(OpCodes.Ret);

        ParameterInfo[] parameters = method.GetParameters();
        Assert.Equal(2, parameters.Length);
        Assert.Equal(typeof(int), parameters[0].ParameterType);
        Assert.Equal("value", parameters[0].Name);
        Assert.Equal(0, parameters[0].Position);
        Assert.Equal(typeof(string), parameters[1].ParameterType);
        Assert.Equal("label", parameters[1].Name);
        Assert.Equal(1, parameters[1].Position);
        Assert.Same(method, parameters[0].Member);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ShimDynamicMethod_ArithmeticAndBitwise_Preserve64BitAndUnsignedTypes(int variant)
    {
        if (variant == 0)
        {
            var and = new ShimDynamicMethod("And", typeof(long), [typeof(long), typeof(long)]);
            ShimILGenerator il = and.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ret);
            var andFunc = (Func<long, long, long>)and.CreateDelegate(typeof(Func<long, long, long>));
            Assert.Equal(0x00FF00FF00FF00FFL & 0x0F0F0F0F0F0F0F0FL, andFunc(0x00FF00FF00FF00FFL, 0x0F0F0F0F0F0F0F0FL));
            Assert.Equal(-1L, andFunc(-1L, -1L));

            var shift = new ShimDynamicMethod("Shift", typeof(long), [typeof(long), typeof(int)]);
            ShimILGenerator shiftIl = shift.GetILGenerator();
            shiftIl.Emit(OpCodes.Ldarg_0);
            shiftIl.Emit(OpCodes.Ldarg_1);
            shiftIl.Emit(OpCodes.Shl);
            shiftIl.Emit(OpCodes.Ret);
            var shiftFunc = (Func<long, int, long>)shift.CreateDelegate(typeof(Func<long, int, long>));
            Assert.Equal(1L << 40, shiftFunc(1, 40));

            var shr = new ShimDynamicMethod("ShrUn", typeof(ulong), [typeof(ulong), typeof(int)]);
            ShimILGenerator shrIl = shr.GetILGenerator();
            shrIl.Emit(OpCodes.Ldarg_0);
            shrIl.Emit(OpCodes.Ldarg_1);
            shrIl.Emit(OpCodes.Shr_Un);
            shrIl.Emit(OpCodes.Ret);
            var shrFunc = (Func<ulong, int, ulong>)shr.CreateDelegate(typeof(Func<ulong, int, ulong>));
            Assert.Equal(0x4000000000000000UL, shrFunc(0x8000000000000000UL, 1));
        }
        else
        {
            var add = new ShimDynamicMethod("Inc", typeof(uint), [typeof(uint), typeof(uint)]);
            ShimILGenerator il = add.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);
            var addFunc = (Func<uint, uint, uint>)add.CreateDelegate(typeof(Func<uint, uint, uint>));
            Assert.Equal(12u, addFunc(5u, 7u));
            Assert.Equal(0u, addFunc(uint.MaxValue, 1u));

            var shortAdd = new ShimDynamicMethod("ShortAdd", typeof(short), [typeof(short), typeof(short)]);
            ShimILGenerator shortIl = shortAdd.GetILGenerator();
            shortIl.Emit(OpCodes.Ldarg_0);
            shortIl.Emit(OpCodes.Ldarg_1);
            shortIl.Emit(OpCodes.Add);
            shortIl.Emit(OpCodes.Ret);
            var shortFunc = (Func<short, short, short>)shortAdd.CreateDelegate(typeof(Func<short, short, short>));
            Assert.Equal((short)5, shortFunc(2, 3));
        }
    }

    [Fact]
    public void ShimDynamicMethod_LdftnAndThrow_Work()
    {
        MethodInfo target = typeof(ExprShimTests).GetMethod(nameof(FortyTwo), BindingFlags.Public | BindingFlags.Static)!;
        ConstructorInfo funcCtor = typeof(Func<int>).GetConstructor([typeof(object), typeof(IntPtr)])!;
        var factory = new ShimDynamicMethod("MakeCaller", typeof(Func<int>), Type.EmptyTypes);
        ShimILGenerator il = factory.GetILGenerator();
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ldftn, target);
        il.Emit(OpCodes.Newobj, funcCtor);
        il.Emit(OpCodes.Ret);
        var factoryFunc = (Func<Func<int>>)factory.CreateDelegate(typeof(Func<Func<int>>));
        Assert.Equal(42, factoryFunc()());

        var thrower = new ShimDynamicMethod("Thrower", typeof(void), Type.EmptyTypes);
        ShimILGenerator throwIl = thrower.GetILGenerator();
        throwIl.Emit(OpCodes.Ldstr, "boom");
        throwIl.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
        throwIl.Emit(OpCodes.Throw);
        var action = (Action)thrower.CreateDelegate(typeof(Action));
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(action);
        Assert.Equal("boom", ex.Message);
    }

    [Fact]
    public void ShimDynamicMethod_BrtrueTreatsEmptyStringAsNonNull()
    {
        var method = new ShimDynamicMethod("NullCheck", typeof(string), [typeof(string)]);
        ShimILGenerator il = method.GetILGenerator();
        ShimLabel use = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brtrue_S, use);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldstr, "default");
        il.MarkLabel(use);
        il.Emit(OpCodes.Ret);

        var func = (Func<string?, string>)method.CreateDelegate(typeof(Func<string?, string>));
        Assert.Equal(string.Empty, func(string.Empty));
        Assert.Equal("x", func("x"));
        Assert.Equal("default", func(null));
    }

    [Fact]
    public void ShimDynamicMethod_CeqAndBeqCompareReferencesByIdentity()
    {
        var ceqMethod = new ShimDynamicMethod("Ceq", typeof(bool), [typeof(string), typeof(string)]);
        ShimILGenerator ceil = ceqMethod.GetILGenerator();
        ceil.Emit(OpCodes.Ldarg_0);
        ceil.Emit(OpCodes.Ldarg_1);
        ceil.Emit(OpCodes.Ceq);
        ceil.Emit(OpCodes.Ret);
        var ceq = (Func<string, string, bool>)ceqMethod.CreateDelegate(typeof(Func<string, string, bool>));

        string first = new('a', 1);
        string second = new('a', 1);
        Assert.Equal(first, second);
        Assert.False(ceq(first, second));
        Assert.True(ceq(first, first));

        var versionA = new Version(1, 0);
        var versionB = new Version(1, 0);
        var ceqVersionMethod = new ShimDynamicMethod("CeqObj", typeof(bool), [typeof(object), typeof(object)]);
        ShimILGenerator oil = ceqVersionMethod.GetILGenerator();
        oil.Emit(OpCodes.Ldarg_0);
        oil.Emit(OpCodes.Ldarg_1);
        oil.Emit(OpCodes.Ceq);
        oil.Emit(OpCodes.Ret);
        var ceqObject = (Func<object, object, bool>)ceqVersionMethod.CreateDelegate(typeof(Func<object, object, bool>));
        Assert.False(ceqObject(versionA, versionB));
        Assert.True(ceqObject(versionA, versionA));

        var beqMethod = new ShimDynamicMethod("Beq", typeof(bool), [typeof(string), typeof(string)]);
        ShimILGenerator bil = beqMethod.GetILGenerator();
        ShimLabel trueLabel = bil.DefineLabel();
        bil.Emit(OpCodes.Ldarg_0);
        bil.Emit(OpCodes.Ldarg_1);
        bil.Emit(OpCodes.Beq_S, trueLabel);
        bil.Emit(OpCodes.Ldc_I4_0);
        bil.Emit(OpCodes.Ret);
        bil.MarkLabel(trueLabel);
        bil.Emit(OpCodes.Ldc_I4_1);
        bil.Emit(OpCodes.Ret);
        var beq = (Func<string, string, bool>)beqMethod.CreateDelegate(typeof(Func<string, string, bool>));
        Assert.False(beq(first, second));
        Assert.True(beq(first, first));
    }

    [Fact]
    public void Coalesce_AppliesImplicitNumericAndExplicitConversions()
    {
        Expression<Func<int?, long, long>> coalesceLong = (x, y) => x ?? y;
        Func<int?, long, long> longFunc = ExprShim.CompileFunc<int?, long, long>(coalesceLong);
        Assert.Equal(5L, longFunc(5, 99L));
        Assert.Equal(99L, longFunc(null, 99L));

        Expression<Func<int?, double>> coalesceDouble = x => x ?? 0.0;
        Func<int?, double> doubleFunc = ExprShim.CompileFunc<int?, double>(coalesceDouble);
        Assert.Equal(5.0, doubleFunc(5));
        Assert.Equal(0.0, doubleFunc(null));

        ParameterExpression nullable = Expression.Parameter(typeof(int?), "x");
        ParameterExpression value = Expression.Parameter(typeof(int), "v");
        LambdaExpression conversion = Expression.Lambda<Func<int, long>>(Expression.Convert(value, typeof(long)), value);
        var explicitCoalesce = Expression.Lambda<Func<int?, long>>(
            Expression.Coalesce(nullable, Expression.Constant(10L), conversion),
            nullable);
        Func<int?, long> explicitFunc = ExprShim.CompileFunc<int?, long>(explicitCoalesce);
        Assert.Equal(7L, explicitFunc(7));
        Assert.Equal(10L, explicitFunc(null));
    }

    public static int FortyTwo() => 42;
}
