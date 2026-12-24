using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace StardewMAPI.Nx.JitShim;

/// <summary>
/// Evaluates a <see cref="LambdaExpression"/> with reflection (no IL generation). Covers the member access,
/// assignment, call, conversion, constant, conditional and operator nodes used by mod binding/descriptor code.
/// </summary>
internal static class ExprInterpreter
{
    internal static Func<object?[], object?> Compile(LambdaExpression lambda)
    {
        ArgumentNullException.ThrowIfNull(lambda);
        var parameters = lambda.Parameters;
        var map = new Dictionary<ParameterExpression, int>(parameters.Count);
        for (int i = 0; i < parameters.Count; i++)
        {
            map[parameters[i]] = i;
        }

        Expression body = lambda.Body;
        ParameterExpression[] keys = [];
        int[] indexes = [];
        if (map.Count > 0)
        {
            keys = new ParameterExpression[map.Count];
            indexes = new int[map.Count];
            int k = 0;
            foreach (KeyValuePair<ParameterExpression, int> pair in map)
            {
                keys[k] = pair.Key;
                indexes[k] = pair.Value;
                k++;
            }
        }

        int ParamIndex(ParameterExpression p)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (ReferenceEquals(keys[i], p))
                {
                    return indexes[i];
                }
            }

            throw new InvalidOperationException($"JitShim: unbound parameter '{p.Name}' in expression.");
        }

        object? Eval(Expression? expression, object?[] args)
        {
            if (expression is null)
            {
                return null;
            }

            switch (expression)
            {
                case ParameterExpression parameter:
                {
                    int index = ParamIndex(parameter);
                    return index < args.Length ? args[index] : null;
                }
                case ConstantExpression constant:
                    return constant.Value;
                case DefaultExpression defaultValue:
                    return DefaultFor(defaultValue.Type);
                case MemberExpression member:
                {
                    object? instance = Eval(member.Expression, args);
                    if (instance is ShimSlot slot)
                    {
                        instance = slot.Get();
                    }

                    return member.Member switch
                    {
                        FieldInfo field => field.GetValue(field.IsStatic ? null : instance),
                        PropertyInfo property => property.GetValue(property.GetMethod?.IsStatic == true ? null : instance),
                        _ => throw new NotSupportedException($"JitShim: expression member '{member.Member.MemberType}' is not evaluated."),
                    };
                }
                case UnaryExpression unary:
                    return EvalUnary(unary, args);
                case BinaryExpression binary:
                    return EvalBinary(binary, args);
                case ConditionalExpression conditional:
                    return IsTrue(Eval(conditional.Test, args)) ? Eval(conditional.IfTrue, args) : Eval(conditional.IfFalse, args);
                case MethodCallExpression call:
                    return EvalCall(call, args);
                case NewExpression newExpression:
                {
                    if (newExpression.Constructor is null)
                    {
                        return DefaultFor(newExpression.Type);
                    }

                    object?[] arguments = EvalArguments(newExpression.Arguments, args);
                    return Invoke(() => newExpression.Constructor.Invoke(arguments));
                }
                case NewArrayExpression newArray:
                    return EvalNewArray(newArray, args);
                case TypeBinaryExpression typeBinary:
                {
                    object? value = Eval(typeBinary.Expression, args);
                    return typeBinary.NodeType == ExpressionType.TypeEqual
                        ? value is not null && value.GetType() == typeBinary.TypeOperand
                        : value is not null && typeBinary.TypeOperand.IsInstanceOfType(value);
                }
                case InvocationExpression invocation:
                {
                    object?[] arguments = EvalArguments(invocation.Arguments, args);
                    if (invocation.Expression is LambdaExpression inner)
                    {
                        return inner.Compile().DynamicInvoke(arguments);
                    }

                    object? target = Eval(invocation.Expression, args);
                    return target is Delegate del ? del.DynamicInvoke(arguments) : null;
                }
                default:
                    throw new NotSupportedException($"JitShim: expression node '{expression.NodeType}' ({expression.GetType().Name}) is not evaluated.");
            }
        }

        object? EvalUnary(UnaryExpression unary, object?[] args)
        {
            object? operand = Eval(unary.Operand, args);
            return unary.NodeType switch
            {
                ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.Unbox => Coerce(operand, unary.Type),
                ExpressionType.TypeAs => operand is not null && unary.Type.IsInstanceOfType(operand) ? operand : null,
                ExpressionType.Not => operand is bool flag ? !flag : ~(int)Convert.ToInt64(operand, CultureInfo.InvariantCulture),
                ExpressionType.Negate or ExpressionType.NegateChecked => Negate(operand, unary.Type),
                ExpressionType.ArrayLength => ((Array)operand!).Length,
                ExpressionType.Quote => operand,
                _ => throw new NotSupportedException($"JitShim: unary expression '{unary.NodeType}' is not evaluated."),
            };
        }

        object? EvalBinary(BinaryExpression binary, object?[] args)
        {
            switch (binary.NodeType)
            {
                case ExpressionType.Assign:
                    return Assign(binary.Left, Eval(binary.Right, args), args);
                case ExpressionType.AddAssign or ExpressionType.SubtractAssign or ExpressionType.MultiplyAssign or ExpressionType.DivideAssign:
                {
                    object? current = Eval(binary.Left, args);
                    object? right = Eval(binary.Right, args);
                    ExpressionType arithmetic = binary.NodeType switch
                    {
                        ExpressionType.AddAssign => ExpressionType.Add,
                        ExpressionType.SubtractAssign => ExpressionType.Subtract,
                        ExpressionType.MultiplyAssign => ExpressionType.Multiply,
                        _ => ExpressionType.Divide,
                    };
                    return Assign(binary.Left, NumericBinary(arithmetic, current, right, binary.Type), args);
                }
                case ExpressionType.AndAlso:
                    return IsTrue(Eval(binary.Left, args)) && IsTrue(Eval(binary.Right, args));
                case ExpressionType.OrElse:
                    return IsTrue(Eval(binary.Left, args)) || IsTrue(Eval(binary.Right, args));
                case ExpressionType.Coalesce:
                {
                    object? left = Eval(binary.Left, args);
                    return left ?? Eval(binary.Right, args);
                }
                case ExpressionType.ArrayIndex:
                {
                    Array array = (Array)Eval(binary.Left, args)!;
                    int index = (int)Convert.ToInt64(Eval(binary.Right, args), CultureInfo.InvariantCulture);
                    return array.GetValue(index);
                }
                case ExpressionType.Equal or ExpressionType.NotEqual:
                {
                    bool equal = AreEqual(Eval(binary.Left, args), Eval(binary.Right, args));
                    return binary.NodeType == ExpressionType.Equal ? equal : !equal;
                }
                case ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual:
                {
                    object? left = Eval(binary.Left, args);
                    object? right = Eval(binary.Right, args);
                    int comparison = Compare(left, right, binary.IsLiftedToNull && (left is null || right is null));
                    return binary.NodeType switch
                    {
                        ExpressionType.LessThan => comparison < 0,
                        ExpressionType.LessThanOrEqual => comparison <= 0,
                        ExpressionType.GreaterThan => comparison > 0,
                        _ => comparison >= 0,
                    };
                }
                case ExpressionType.And:
                    if (binary.Type == typeof(bool))
                    {
                        return IsTrue(Eval(binary.Left, args)) & IsTrue(Eval(binary.Right, args));
                    }

                    return Convert.ToInt64(Eval(binary.Left, args), CultureInfo.InvariantCulture) & Convert.ToInt64(Eval(binary.Right, args), CultureInfo.InvariantCulture);
                case ExpressionType.Or:
                    if (binary.Type == typeof(bool))
                    {
                        return IsTrue(Eval(binary.Left, args)) | IsTrue(Eval(binary.Right, args));
                    }

                    return Convert.ToInt64(Eval(binary.Left, args), CultureInfo.InvariantCulture) | Convert.ToInt64(Eval(binary.Right, args), CultureInfo.InvariantCulture);
                case ExpressionType.ExclusiveOr:
                    return Convert.ToInt64(Eval(binary.Left, args), CultureInfo.InvariantCulture) ^ Convert.ToInt64(Eval(binary.Right, args), CultureInfo.InvariantCulture);
                case ExpressionType.Add or ExpressionType.AddChecked or ExpressionType.Subtract or ExpressionType.SubtractChecked or
                     ExpressionType.Multiply or ExpressionType.MultiplyChecked or ExpressionType.Divide or ExpressionType.Modulo:
                {
                    object? left = Eval(binary.Left, args);
                    object? right = Eval(binary.Right, args);
                    if (binary.NodeType is ExpressionType.Add or ExpressionType.AddChecked && (left is string || right is string || binary.Type == typeof(string)))
                    {
                        return string.Concat(left, right);
                    }

                    return NumericBinary(binary.NodeType, left, right, binary.Type);
                }
                default:
                    throw new NotSupportedException($"JitShim: binary expression '{binary.NodeType}' is not evaluated.");
            }
        }

        object? Assign(Expression left, object? value, object?[] args)
        {
            switch (left)
            {
                case ParameterExpression parameter:
                {
                    int index = ParamIndex(parameter);
                    if (index < args.Length)
                    {
                        args[index] = Coerce(value, parameter.Type);
                    }

                    return value;
                }
                case MemberExpression member:
                {
                    object? instance = Eval(member.Expression, args);
                    if (instance is ShimSlot slot)
                    {
                        instance = slot.Get();
                    }

                    if (member.Member is FieldInfo field)
                    {
                        field.SetValue(field.IsStatic ? null : instance, Coerce(value, field.FieldType));
                    }
                    else if (member.Member is PropertyInfo property)
                    {
                        property.SetValue(property.SetMethod?.IsStatic == true ? null : instance, Coerce(value, property.PropertyType));
                    }
                    else
                    {
                        throw new NotSupportedException($"JitShim: cannot assign expression member '{member.Member.MemberType}'.");
                    }

                    return value;
                }
                case BinaryExpression { NodeType: ExpressionType.ArrayIndex } arrayIndex:
                {
                    Array array = (Array)Eval(arrayIndex.Left, args)!;
                    int index = (int)Convert.ToInt64(Eval(arrayIndex.Right, args), CultureInfo.InvariantCulture);
                    array.SetValue(Coerce(value, array.GetType().GetElementType()!), index);
                    return value;
                }
                default:
                    throw new NotSupportedException($"JitShim: cannot assign to expression node '{left.NodeType}'.");
            }
        }

        object? EvalCall(MethodCallExpression call, object?[] args)
        {
            object? instance = call.Object is null ? null : Eval(call.Object, args);
            if (instance is ShimSlot slot)
            {
                instance = slot.Get();
            }

            ParameterInfo[] parameters = call.Method.GetParameters();
            object?[] arguments = new object?[call.Arguments.Count];
            var writebacks = new List<(Expression Expression, int Index)>();
            for (int i = 0; i < call.Arguments.Count; i++)
            {
                object? value = Eval(call.Arguments[i], args);
                if (value is ShimSlot valueSlot)
                {
                    value = valueSlot.Get();
                }

                arguments[i] = value;
                if (i < parameters.Length && parameters[i].ParameterType.IsByRef)
                {
                    writebacks.Add((call.Arguments[i], i));
                }
            }

            if (call.Method.DeclaringType == typeof(Type) && call.Method.Name == nameof(Type.GetTypeFromHandle) && arguments.Length == 1 && arguments[0] is Type direct)
            {
                return direct;
            }

            if (call.Method.ContainsGenericParameters)
            {
                throw new NotSupportedException($"JitShim: cannot invoke open generic method '{call.Method}'.");
            }

            object? result = Invoke(() => call.Method.Invoke(call.Method.IsStatic ? null : instance, arguments));
            foreach ((Expression argumentExpression, int index) in writebacks)
            {
                Assign(argumentExpression, arguments[index], args);
            }

            return call.Method.ReturnType == typeof(void) ? null : result;
        }

        object? EvalNewArray(NewArrayExpression expression, object?[] args)
        {
            Type elementType = expression.Type.GetElementType()!;
            if (expression.NodeType == ExpressionType.NewArrayBounds)
            {
                int length = (int)Convert.ToInt64(Eval(expression.Expressions[0], args), CultureInfo.InvariantCulture);
                return Array.CreateInstance(elementType, length);
            }

            Array array = Array.CreateInstance(elementType, expression.Expressions.Count);
            for (int i = 0; i < expression.Expressions.Count; i++)
            {
                array.SetValue(Coerce(Eval(expression.Expressions[i], args), elementType), i);
            }

            return array;
        }

        object?[] EvalArguments(IReadOnlyList<Expression> expressions, object?[] args)
        {
            if (expressions.Count == 0)
            {
                return Array.Empty<object?>();
            }

            var values = new object?[expressions.Count];
            for (int i = 0; i < expressions.Count; i++)
            {
                object? value = Eval(expressions[i], args);
                values[i] = value is ShimSlot slot ? slot.Get() : value;
            }

            return values;
        }

        return args => Eval(body, args);
    }

    private static object? Invoke(Func<object?> action)
    {
        try
        {
            return action();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static object? Negate(object? value, Type type)
    {
        if (type == typeof(double))
        {
            return -(double)Convert.ChangeType(value, typeof(double), CultureInfo.InvariantCulture)!;
        }

        if (type == typeof(float))
        {
            return -(float)Convert.ChangeType(value, typeof(float), CultureInfo.InvariantCulture)!;
        }

        if (type == typeof(long))
        {
            return -Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        return -(int)Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static object? NumericBinary(ExpressionType nodeType, object? left, object? right, Type resultType)
    {
        switch (nodeType)
        {
            case ExpressionType.Add:
            case ExpressionType.AddChecked:
            case ExpressionType.AddAssign:
                return Compute(left, right, resultType, static (a, b) => a + b, static (a, b) => a + b, static (a, b) => (long)a + (long)b, static (a, b) => (int)a + (int)b);
            case ExpressionType.Subtract:
            case ExpressionType.SubtractChecked:
            case ExpressionType.SubtractAssign:
                return Compute(left, right, resultType, static (a, b) => a - b, static (a, b) => a - b, static (a, b) => (long)a - (long)b, static (a, b) => (int)a - (int)b);
            case ExpressionType.Multiply:
            case ExpressionType.MultiplyChecked:
            case ExpressionType.MultiplyAssign:
                return Compute(left, right, resultType, static (a, b) => a * b, static (a, b) => a * b, static (a, b) => (long)a * (long)b, static (a, b) => (int)a * (int)b);
            case ExpressionType.Divide:
            case ExpressionType.DivideAssign:
                return Compute(left, right, resultType, static (a, b) => a / b, static (a, b) => a / b, static (a, b) => (long)a / (long)b, static (a, b) => (int)a / (int)b);
            case ExpressionType.Modulo:
                return Compute(left, right, resultType, static (a, b) => a % b, static (a, b) => a % b, static (a, b) => (long)a % (long)b, static (a, b) => (int)a % (int)b);
            default:
                throw new NotSupportedException($"JitShim: numeric expression '{nodeType}' is not evaluated.");
        }
    }

    private static object Compute(object? left, object? right, Type resultType, Func<double, double, double> d, Func<float, float, float> f, Func<long, long, long> l, Func<int, int, int> i)
    {
        if (resultType == typeof(double))
        {
            return d(Convert.ToDouble(left, CultureInfo.InvariantCulture), Convert.ToDouble(right, CultureInfo.InvariantCulture));
        }

        if (resultType == typeof(float))
        {
            return f(Convert.ToSingle(left, CultureInfo.InvariantCulture), Convert.ToSingle(right, CultureInfo.InvariantCulture));
        }

        if (resultType == typeof(long) || resultType == typeof(ulong))
        {
            return l(Convert.ToInt64(left, CultureInfo.InvariantCulture), Convert.ToInt64(right, CultureInfo.InvariantCulture));
        }

        return i((int)Convert.ToInt64(left, CultureInfo.InvariantCulture), (int)Convert.ToInt64(right, CultureInfo.InvariantCulture));
    }

    private static bool IsTrue(object? value)
    {
        return value switch
        {
            null => false,
            bool b => b,
            _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0,
        };
    }

    private static bool AreEqual(object? a, object? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        if (IsNumeric(a) && IsNumeric(b))
        {
            return Convert.ToDouble(a, CultureInfo.InvariantCulture) == Convert.ToDouble(b, CultureInfo.InvariantCulture);
        }

        return a.Equals(b);
    }

    private static int Compare(object? a, object? b, bool lifted)
    {
        if (a is null && b is null)
        {
            return 0;
        }

        if (a is null || b is null)
        {
            return lifted ? 0 : (a is null ? -1 : 1);
        }

        if (IsNumeric(a) && IsNumeric(b))
        {
            return Convert.ToDouble(a, CultureInfo.InvariantCulture).CompareTo(Convert.ToDouble(b, CultureInfo.InvariantCulture));
        }

        return a is IComparable comparable ? comparable.CompareTo(b) : 0;
    }

    private static bool IsNumeric(object? value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private static object? DefaultFor(Type type)
    {
        if (!type.IsValueType)
        {
            return null;
        }

        if (type.IsEnum)
        {
            return Enum.ToObject(type, 0);
        }

        return type.IsPrimitive ? Convert.ChangeType(0, type, CultureInfo.InvariantCulture) : Activator.CreateInstance(type);
    }

    private static object? Coerce(object? value, Type target)
    {
        if (target == typeof(object) || value is null)
        {
            return value;
        }

        if (target.IsInstanceOfType(value))
        {
            return value;
        }

        if (target.IsEnum)
        {
            Type underlying = Enum.GetUnderlyingType(target);
            object numeric = Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
            return Enum.ToObject(target, numeric!);
        }

        if (value.GetType().IsEnum)
        {
            value = Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);
            if (target.IsInstanceOfType(value))
            {
                return value;
            }
        }

        if (value is IConvertible && (target.IsPrimitive || target == typeof(decimal)))
        {
            return Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
        }

        return value;
    }
}
