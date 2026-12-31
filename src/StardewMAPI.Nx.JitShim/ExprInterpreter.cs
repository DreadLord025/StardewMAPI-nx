using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace StardewMAPI.Nx.JitShim;

/// <summary>
/// Evaluates a <see cref="LambdaExpression"/> with reflection (no IL generation). Covers member access,
/// assignment, calls, conversions, constants, conditionals, operators, object/collection initializers,
/// blocks, try/catch/finally, indexers and nested/quoted lambdas with C#-compatible numeric and nullable
/// semantics.
/// </summary>
internal static class ExprInterpreter
{
    private sealed class EvalContext
    {
        private readonly IReadOnlyDictionary<ParameterExpression, int> _parameters;

        internal EvalContext(object?[] args, IReadOnlyDictionary<ParameterExpression, int> parameters)
        {
            Args = args;
            _parameters = parameters;
        }

        internal IReadOnlyDictionary<ParameterExpression, int> Parameters => _parameters;

        internal object?[] Args { get; }

        internal Dictionary<ParameterExpression, object?> Locals { get; } = new();

        internal Exception? CurrentException { get; set; }
    }

    internal static Func<object?[], object?> Compile(LambdaExpression lambda)
    {
        ArgumentNullException.ThrowIfNull(lambda);

        Validate(lambda.Body);

        var parameterMap = new Dictionary<ParameterExpression, int>(lambda.Parameters.Count);
        for (int i = 0; i < lambda.Parameters.Count; i++)
        {
            parameterMap[lambda.Parameters[i]] = i;
        }

        return args => Eval(lambda.Body, new EvalContext(args ?? Array.Empty<object?>(), parameterMap));
    }

    private static void Validate(Expression? expression)
    {
        if (expression is null)
            return;

        switch (expression)
        {
            case ParameterExpression:
            case ConstantExpression:
            case DefaultExpression:
                return;
            case LambdaExpression lambda:
                Validate(lambda.Body);
                return;
            case MemberExpression member:
                Validate(member.Expression);
                return;
            case UnaryExpression unary:
                if (unary.NodeType is not (ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.Unbox
                    or ExpressionType.TypeAs or ExpressionType.Not or ExpressionType.Negate or ExpressionType.NegateChecked
                    or ExpressionType.ArrayLength or ExpressionType.Quote or ExpressionType.Throw))
                {
                    ThrowUnsupported(expression);
                }

                Validate(unary.Operand);
                return;
            case BinaryExpression binary:
                if (binary.NodeType is not (ExpressionType.Assign or ExpressionType.AddAssign or ExpressionType.SubtractAssign
                    or ExpressionType.MultiplyAssign or ExpressionType.DivideAssign or ExpressionType.ModuloAssign
                    or ExpressionType.AndAssign or ExpressionType.OrAssign or ExpressionType.ExclusiveOrAssign
                    or ExpressionType.AddAssignChecked or ExpressionType.SubtractAssignChecked or ExpressionType.MultiplyAssignChecked
                    or ExpressionType.AndAlso or ExpressionType.OrElse or ExpressionType.Coalesce or ExpressionType.ArrayIndex
                    or ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
                    or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual or ExpressionType.And or ExpressionType.Or
                    or ExpressionType.ExclusiveOr or ExpressionType.Add or ExpressionType.AddChecked or ExpressionType.Subtract
                    or ExpressionType.SubtractChecked or ExpressionType.Multiply or ExpressionType.MultiplyChecked
                    or ExpressionType.Divide or ExpressionType.Modulo or ExpressionType.LeftShift or ExpressionType.RightShift
                    or ExpressionType.Power))
                {
                    ThrowUnsupported(expression);
                }

                Validate(binary.Left);
                Validate(binary.Right);
                return;
            case ConditionalExpression conditional:
                Validate(conditional.Test);
                Validate(conditional.IfTrue);
                Validate(conditional.IfFalse);
                return;
            case MethodCallExpression call:
                Validate(call.Object);
                foreach (Expression argument in call.Arguments)
                    Validate(argument);
                return;
            case NewExpression newExpression:
                foreach (Expression argument in newExpression.Arguments)
                    Validate(argument);
                return;
            case NewArrayExpression newArray:
                foreach (Expression item in newArray.Expressions)
                    Validate(item);
                return;
            case TypeBinaryExpression typeBinary:
                Validate(typeBinary.Expression);
                return;
            case InvocationExpression invocation:
                Validate(invocation.Expression);
                foreach (Expression argument in invocation.Arguments)
                    Validate(argument);
                return;
            case MemberInitExpression memberInit:
                Validate(memberInit.NewExpression);
                foreach (MemberBinding binding in memberInit.Bindings)
                    ValidateBinding(binding);
                return;
            case ListInitExpression listInit:
                Validate(listInit.NewExpression);
                foreach (ElementInit initializer in listInit.Initializers)
                    ValidateInitializer(initializer);
                return;
            case IndexExpression index:
                Validate(index.Object);
                foreach (Expression argument in index.Arguments)
                    Validate(argument);
                return;
            case BlockExpression block:
                foreach (Expression item in block.Expressions)
                    Validate(item);
                return;
            case TryExpression tryExpression:
                Validate(tryExpression.Body);
                Validate(tryExpression.Finally);
                Validate(tryExpression.Fault);
                foreach (CatchBlock handler in tryExpression.Handlers)
                {
                    Validate(handler.Filter);
                    Validate(handler.Body);
                }

                return;
            default:
                ThrowUnsupported(expression);
                return;
        }
    }

    private static void ValidateBinding(MemberBinding binding)
    {
        switch (binding)
        {
            case MemberAssignment assignment:
                Validate(assignment.Expression);
                return;
            case MemberMemberBinding memberBinding:
                foreach (MemberBinding nested in memberBinding.Bindings)
                    ValidateBinding(nested);
                return;
            case MemberListBinding listBinding:
                foreach (ElementInit initializer in listBinding.Initializers)
                    ValidateInitializer(initializer);
                return;
            default:
                throw new NotSupportedException($"JitShim: member binding '{binding.BindingType}' is not evaluated.");
        }
    }

    private static void ValidateInitializer(ElementInit initializer)
    {
        foreach (Expression argument in initializer.Arguments)
            Validate(argument);
    }

    private static void ThrowUnsupported(Expression expression)
        => throw new NotSupportedException($"JitShim: expression node '{expression.NodeType}' ({expression.GetType().Name}) is not evaluated.");

    private static object? Eval(Expression? expression, EvalContext ctx)
    {
        if (expression is null)
            return null;

        switch (expression)
        {
            case ParameterExpression parameter:
            {
                if (ctx.Locals.TryGetValue(parameter, out object? local))
                    return local;
                if (ctx.Parameters.TryGetValue(parameter, out int parameterIndex))
                    return parameterIndex < ctx.Args.Length ? ctx.Args[parameterIndex] : null;
                throw new InvalidOperationException($"JitShim: unbound parameter '{parameter.Name}' in expression.");
            }
            case ConstantExpression constant:
                return constant.Value;
            case DefaultExpression defaultValue:
                return DefaultFor(defaultValue.Type);
            case MemberExpression member:
                return EvalMemberGet(member, ctx);
            case UnaryExpression unary:
                return EvalUnary(unary, ctx);
            case BinaryExpression binary:
                return EvalBinary(binary, ctx);
            case ConditionalExpression conditional:
                return IsTrue(Eval(conditional.Test, ctx)) ? Eval(conditional.IfTrue, ctx) : Eval(conditional.IfFalse, ctx);
            case MethodCallExpression call:
                return EvalCall(call, ctx);
            case NewExpression newExpression:
            {
                if (newExpression.Constructor is null)
                    return DefaultFor(newExpression.Type);
                object?[] arguments = EvalArguments(newExpression.Arguments, ctx);
                return Invoke(() => newExpression.Constructor.Invoke(arguments));
            }
            case NewArrayExpression newArray:
                return EvalNewArray(newArray, ctx);
            case TypeBinaryExpression typeBinary:
            {
                object? value = Eval(typeBinary.Expression, ctx);
                return typeBinary.NodeType == ExpressionType.TypeEqual
                    ? value is not null && value.GetType() == typeBinary.TypeOperand
                    : value is not null && typeBinary.TypeOperand.IsInstanceOfType(value);
            }
            case InvocationExpression invocation:
            {
                object?[] arguments = EvalArguments(invocation.Arguments, ctx);
                if (invocation.Expression is LambdaExpression inner)
                    return Compile(inner)(arguments);
                object? target = Eval(invocation.Expression, ctx);
                return target is Delegate del ? Invoke(() => del.DynamicInvoke(arguments)) : null;
            }
            case MemberInitExpression memberInit:
                return EvalMemberInit(memberInit, ctx);
            case ListInitExpression listInit:
                return EvalListInit(listInit, ctx);
            case IndexExpression index:
                return EvalIndexGet(index, ctx);
            case BlockExpression block:
                return EvalBlock(block, ctx);
            case TryExpression tryExpression:
                return EvalTry(tryExpression, ctx);
            case LambdaExpression lambda:
                return Compile(lambda);
            default:
                ThrowUnsupported(expression);
                return null;
        }
    }

    private static object? EvalMemberGet(MemberExpression member, EvalContext ctx)
    {
        object? instance = Eval(member.Expression, ctx);
        if (instance is ShimSlot slot)
            instance = slot.Get();

        return member.Member switch
        {
            FieldInfo field => field.GetValue(field.IsStatic ? null : instance),
            PropertyInfo property => property.GetValue(property.GetMethod?.IsStatic == true ? null : instance),
            _ => throw new NotSupportedException($"JitShim: expression member '{member.Member.MemberType}' is not evaluated."),
        };
    }

    private static object? ReadMember(object? instance, MemberInfo member)
    {
        if (instance is ShimSlot slot)
            instance = slot.Get();
        return member switch
        {
            FieldInfo field => field.GetValue(field.IsStatic ? null : instance),
            PropertyInfo property => property.GetValue(property.GetMethod?.IsStatic == true ? null : instance),
            _ => throw new NotSupportedException($"JitShim: expression member '{member.MemberType}' is not evaluated."),
        };
    }

    private static void WriteMember(object? instance, MemberInfo member, object? value)
    {
        if (instance is ShimSlot slot)
            instance = slot.Get();
        if (member is FieldInfo field)
            field.SetValue(field.IsStatic ? null : instance, ConvertValue(value, field.FieldType, checkedContext: false));
        else if (member is PropertyInfo property)
            property.SetValue(property.SetMethod?.IsStatic == true ? null : instance, ConvertValue(value, property.PropertyType, checkedContext: false));
        else
            throw new NotSupportedException($"JitShim: cannot assign expression member '{member.MemberType}'.");
    }

    private static object? EvalMemberInit(MemberInitExpression expression, EvalContext ctx)
    {
        object? instance = Eval(expression.NewExpression, ctx);
        foreach (MemberBinding binding in expression.Bindings)
            ApplyMemberBinding(instance, binding, ctx);
        return instance;
    }

    private static void ApplyMemberBinding(object? instance, MemberBinding binding, EvalContext ctx)
    {
        switch (binding)
        {
            case MemberAssignment assignment:
                WriteMember(instance, assignment.Member, Eval(assignment.Expression, ctx));
                break;
            case MemberMemberBinding memberBinding:
            {
                object? nested = ReadMember(instance, memberBinding.Member);
                foreach (MemberBinding child in memberBinding.Bindings)
                    ApplyMemberBinding(nested, child, ctx);
                break;
            }
            case MemberListBinding listBinding:
            {
                object? collection = ReadMember(instance, listBinding.Member);
                foreach (ElementInit initializer in listBinding.Initializers)
                    InvokeElementInit(collection, initializer, ctx);
                break;
            }
            default:
                throw new NotSupportedException($"JitShim: member binding '{binding.BindingType}' is not evaluated.");
        }
    }

    private static object? EvalListInit(ListInitExpression expression, EvalContext ctx)
    {
        object? collection = Eval(expression.NewExpression, ctx);
        foreach (ElementInit initializer in expression.Initializers)
            InvokeElementInit(collection, initializer, ctx);
        return collection;
    }

    private static void InvokeElementInit(object? collection, ElementInit initializer, EvalContext ctx)
    {
        object?[] arguments = EvalArguments(initializer.Arguments, ctx);
        MethodInfo add = initializer.AddMethod;
        if (!add.IsStatic && collection is null)
            throw new NullReferenceException("JitShim: collection initializer target is null.");
        Invoke(() => add.Invoke(add.IsStatic ? null : collection, arguments));
    }

    private static object? EvalIndexGet(IndexExpression index, EvalContext ctx)
    {
        object? instance = Eval(index.Object, ctx);
        if (instance is ShimSlot slot)
            instance = slot.Get();
        object?[] arguments = EvalArguments(index.Arguments, ctx);
        if (index.Indexer is not null)
            return Invoke(() => index.Indexer.GetValue(index.Indexer.GetMethod?.IsStatic == true ? null : instance, arguments));
        if (instance is Array array)
        {
            if (arguments.Length == 1)
                return array.GetValue((int)ToInt64(arguments[0]));
            var indices = new int[arguments.Length];
            for (int i = 0; i < arguments.Length; i++)
                indices[i] = (int)ToInt64(arguments[i]);
            return array.GetValue(indices);
        }

        throw new NotSupportedException("JitShim: index expression target is neither an indexer nor an array.");
    }

    private static object? EvalBlock(BlockExpression block, EvalContext ctx)
    {
        var saved = new List<(ParameterExpression Variable, bool Existed, object? Value)>(block.Variables.Count);
        foreach (ParameterExpression variable in block.Variables)
        {
            bool existed = ctx.Locals.TryGetValue(variable, out object? previous);
            saved.Add((variable, existed, previous));
            ctx.Locals[variable] = DefaultFor(variable.Type);
        }

        try
        {
            object? last = null;
            for (int i = 0; i < block.Expressions.Count; i++)
                last = Eval(block.Expressions[i], ctx);

            if (block.Type == typeof(void))
                return null;
            if (block.Expressions.Count == 0)
                return DefaultFor(block.Type);
            return last;
        }
        finally
        {
            for (int i = saved.Count - 1; i >= 0; i--)
            {
                (ParameterExpression variable, bool existed, object? value) = saved[i];
                if (existed)
                    ctx.Locals[variable] = value;
                else
                    ctx.Locals.Remove(variable);
            }
        }
    }

    private static object? EvalTry(TryExpression expression, EvalContext ctx)
    {
        try
        {
            try
            {
                return Eval(expression.Body, ctx);
            }
            catch (Exception ex)
            {
                foreach (CatchBlock handler in expression.Handlers)
                {
                    if (!handler.Test.IsInstanceOfType(ex))
                        continue;

                    if (handler.Filter is not null)
                    {
                        Exception? previousException = ctx.CurrentException;
                        ctx.CurrentException = ex;
                        bool matches;
                        try
                        {
                            matches = IsTrue(Eval(handler.Filter, ctx));
                        }
                        finally
                        {
                            ctx.CurrentException = previousException;
                        }

                        if (!matches)
                            continue;
                    }

                    bool hadVariable = false;
                    object? previousValue = null;
                    if (handler.Variable is not null)
                    {
                        hadVariable = ctx.Locals.TryGetValue(handler.Variable, out previousValue);
                        ctx.Locals[handler.Variable] = ex;
                    }

                    Exception? previous = ctx.CurrentException;
                    ctx.CurrentException = ex;
                    try
                    {
                        return Eval(handler.Body, ctx);
                    }
                    finally
                    {
                        ctx.CurrentException = previous;
                        if (handler.Variable is not null)
                        {
                            if (hadVariable)
                                ctx.Locals[handler.Variable] = previousValue;
                            else
                                ctx.Locals.Remove(handler.Variable);
                        }
                    }
                }

                if (expression.Fault is not null)
                    Eval(expression.Fault, ctx);

                ExceptionDispatchInfo.Capture(ex).Throw();
                throw;
            }
        }
        finally
        {
            if (expression.Finally is not null)
                Eval(expression.Finally, ctx);
        }
    }

    private static object? EvalUnary(UnaryExpression unary, EvalContext ctx)
    {
        if (unary.NodeType == ExpressionType.Quote)
            return unary.Operand;

        if (unary.NodeType == ExpressionType.Throw)
        {
            if (unary.Operand is null)
            {
                if (ctx.CurrentException is not null)
                {
                    ExceptionDispatchInfo.Capture(ctx.CurrentException).Throw();
                }

                throw new InvalidOperationException("JitShim: rethrow outside of a catch handler.");
            }

            object? thrown = Eval(unary.Operand, ctx);
            if (thrown is Exception exception)
            {
                ExceptionDispatchInfo.Capture(exception).Throw();
            }

            throw new InvalidOperationException("JitShim: throw expression did not evaluate to an exception.");
        }

        object? operand = Eval(unary.Operand, ctx);
        switch (unary.NodeType)
        {
            case ExpressionType.Convert:
            case ExpressionType.ConvertChecked:
            case ExpressionType.Unbox:
                if (unary.NodeType == ExpressionType.Unbox && operand is null && unary.Type.IsValueType && Nullable.GetUnderlyingType(unary.Type) is null)
                    throw new NullReferenceException($"JitShim: cannot unbox null to '{unary.Type.FullName}'.");
                if (unary.Method is not null)
                {
                    object?[] conversionArgs = [operand];
                    return Invoke(() => unary.Method.Invoke(unary.Method.IsStatic ? null : operand, conversionArgs));
                }

                return ConvertValue(operand, unary.Type, checkedContext: unary.NodeType == ExpressionType.ConvertChecked);
            case ExpressionType.TypeAs:
                return operand is not null && unary.Type.IsInstanceOfType(operand) ? operand : null;
            case ExpressionType.Not:
            {
                if (operand is null && (unary.Type == typeof(bool) || Nullable.GetUnderlyingType(unary.Type) is not null))
                    return null;
                if (operand is bool flag)
                    return !flag;
                if (unary.Type == typeof(bool) || Nullable.GetUnderlyingType(unary.Type) == typeof(bool))
                    return !IsTrue(operand);
                return BitwiseNot(operand, unary.Type);
            }
            case ExpressionType.Negate:
            case ExpressionType.NegateChecked:
            {
                if (operand is null && Nullable.GetUnderlyingType(unary.Type) is not null)
                    return null;
                return Negate(operand, unary.Type, unary.NodeType == ExpressionType.NegateChecked);
            }
            case ExpressionType.ArrayLength:
                return ((Array)operand!).Length;
            default:
                ThrowUnsupported(unary);
                return null;
        }
    }

    private static object? EvalBinary(BinaryExpression binary, EvalContext ctx)
    {
        switch (binary.NodeType)
        {
            case ExpressionType.Assign:
                return Assign(binary.Left, Eval(binary.Right, ctx), ctx);
            case ExpressionType.AddAssign or ExpressionType.SubtractAssign or ExpressionType.MultiplyAssign or ExpressionType.DivideAssign
                or ExpressionType.ModuloAssign or ExpressionType.AndAssign or ExpressionType.OrAssign or ExpressionType.ExclusiveOrAssign
                or ExpressionType.AddAssignChecked or ExpressionType.SubtractAssignChecked or ExpressionType.MultiplyAssignChecked:
            {
                object? current = Eval(binary.Left, ctx);
                object? right = Eval(binary.Right, ctx);
                ExpressionType arithmetic = binary.NodeType switch
                {
                    ExpressionType.AddAssign or ExpressionType.AddAssignChecked => ExpressionType.Add,
                    ExpressionType.SubtractAssign or ExpressionType.SubtractAssignChecked => ExpressionType.Subtract,
                    ExpressionType.MultiplyAssign or ExpressionType.MultiplyAssignChecked => ExpressionType.Multiply,
                    ExpressionType.DivideAssign => ExpressionType.Divide,
                    ExpressionType.ModuloAssign => ExpressionType.Modulo,
                    ExpressionType.AndAssign => ExpressionType.And,
                    ExpressionType.OrAssign => ExpressionType.Or,
                    _ => ExpressionType.ExclusiveOr,
                };
                object? updated = arithmetic switch
                {
                    ExpressionType.And or ExpressionType.Or or ExpressionType.ExclusiveOr => BitwiseBinary(arithmetic, current, right, binary.Type),
                    _ => BinaryArithmetic(arithmetic, binary.Method, current, right, binary.Type, binary.IsLifted, isChecked: binary.NodeType is ExpressionType.AddAssignChecked or ExpressionType.SubtractAssignChecked or ExpressionType.MultiplyAssignChecked),
                };
                return Assign(binary.Left, updated, ctx);
            }
            case ExpressionType.AndAlso:
                return IsTrue(Eval(binary.Left, ctx)) && IsTrue(Eval(binary.Right, ctx));
            case ExpressionType.OrElse:
                return IsTrue(Eval(binary.Left, ctx)) || IsTrue(Eval(binary.Right, ctx));
            case ExpressionType.Coalesce:
            {
                object? left = Eval(binary.Left, ctx);
                if (left is null)
                {
                    object? rightValue = Eval(binary.Right, ctx);
                    return rightValue is null || binary.Type.IsInstanceOfType(rightValue)
                        ? rightValue
                        : ConvertValue(rightValue, binary.Type, checkedContext: false);
                }

                if (binary.Conversion is not null)
                {
                    Func<object?[], object?> conversion = Compile(binary.Conversion);
                    object? converted = Invoke(() => conversion([left]));
                    return binary.Type.IsInstanceOfType(converted) || converted is null
                        ? converted
                        : ConvertValue(converted, binary.Type, checkedContext: false);
                }

                // C# coalesce implicitly lifts the left underlying value to the result type (int? ?? long/double).
                return binary.Type.IsInstanceOfType(left)
                    ? left
                    : ConvertValue(left, binary.Type, checkedContext: false);
            }
            case ExpressionType.ArrayIndex:
            {
                Array array = (Array)Eval(binary.Left, ctx)!;
                int index = (int)ToInt64(Eval(binary.Right, ctx));
                return array.GetValue(index);
            }
            case ExpressionType.Equal or ExpressionType.NotEqual:
            {
                object? left = Eval(binary.Left, ctx);
                object? right = Eval(binary.Right, ctx);
                if (binary.IsLiftedToNull && (left is null || right is null))
                    return null;
                bool equal = AreEqual(left, right);
                return binary.NodeType == ExpressionType.Equal ? equal : !equal;
            }
            case ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual:
            {
                object? left = Eval(binary.Left, ctx);
                object? right = Eval(binary.Right, ctx);
                if (left is null || right is null)
                    return binary.IsLiftedToNull ? null : false;
                int comparison = Compare(left, right);
                return binary.NodeType switch
                {
                    ExpressionType.LessThan => comparison < 0,
                    ExpressionType.LessThanOrEqual => comparison <= 0,
                    ExpressionType.GreaterThan => comparison > 0,
                    _ => comparison >= 0,
                };
            }
            case ExpressionType.And or ExpressionType.Or or ExpressionType.ExclusiveOr:
            {
                object? left = Eval(binary.Left, ctx);
                object? right = Eval(binary.Right, ctx);
                if (binary.Type == typeof(bool) || Nullable.GetUnderlyingType(binary.Type) == typeof(bool))
                {
                    if (left is null || right is null)
                        return binary.IsLiftedToNull ? null : false;
                    bool a = IsTrue(left);
                    bool b = IsTrue(right);
                    return binary.NodeType switch
                    {
                        ExpressionType.And => a & b,
                        ExpressionType.Or => a | b,
                        _ => a ^ b,
                    };
                }

                if (binary.IsLifted && (left is null || right is null))
                    return null;
                return BitwiseBinary(binary.NodeType, left, right, binary.Type);
            }
            case ExpressionType.LeftShift or ExpressionType.RightShift:
            {
                object? left = Eval(binary.Left, ctx);
                object? right = Eval(binary.Right, ctx);
                if (binary.IsLifted && (left is null || right is null))
                    return null;
                return Shift(left, right, binary.Type, binary.NodeType == ExpressionType.LeftShift);
            }
            case ExpressionType.Power:
            {
                object? left = Eval(binary.Left, ctx);
                object? right = Eval(binary.Right, ctx);
                if (binary.IsLifted && (left is null || right is null))
                    return null;
                Type target = Nullable.GetUnderlyingType(binary.Type) ?? binary.Type;
                double result = Math.Pow(ToDouble(left), ToDouble(right));
                if (target == typeof(float))
                    return (float)result;
                if (target == typeof(int))
                    return (int)result;
                if (target == typeof(long))
                    return (long)result;
                return result;
            }
            case ExpressionType.Add or ExpressionType.AddChecked or ExpressionType.Subtract or ExpressionType.SubtractChecked or
                 ExpressionType.Multiply or ExpressionType.MultiplyChecked or ExpressionType.Divide or ExpressionType.Modulo:
            {
                object? left = Eval(binary.Left, ctx);
                object? right = Eval(binary.Right, ctx);
                if (binary.NodeType is ExpressionType.Add or ExpressionType.AddChecked && (left is string || right is string || binary.Type == typeof(string)))
                {
                    return string.Concat(left, right);
                }

                return BinaryArithmetic(binary.NodeType, binary.Method, left, right, binary.Type, binary.IsLifted, isChecked: binary.NodeType is ExpressionType.AddChecked or ExpressionType.SubtractChecked or ExpressionType.MultiplyChecked);
            }
            default:
                ThrowUnsupported(binary);
                return null;
        }
    }

    private static object? BinaryArithmetic(ExpressionType nodeType, MethodInfo? method, object? left, object? right, Type resultType, bool lifted, bool isChecked)
    {
        Type? underlying = Nullable.GetUnderlyingType(resultType);
        if ((lifted || underlying is not null) && (left is null || right is null))
            return null;
        if (method is not null)
        {
            object?[] arguments = [left, right];
            return Invoke(() => method.Invoke(method.IsStatic ? null : left, arguments));
        }

        Type target = underlying ?? resultType;
        return ComputeArithmetic(NodeOperation(nodeType), left, right, target, isChecked);
    }

    private static ExpressionType NodeOperation(ExpressionType nodeType) => nodeType switch
    {
        ExpressionType.Add or ExpressionType.AddChecked => ExpressionType.Add,
        ExpressionType.Subtract or ExpressionType.SubtractChecked => ExpressionType.Subtract,
        ExpressionType.Multiply or ExpressionType.MultiplyChecked => ExpressionType.Multiply,
        _ => nodeType,
    };

    private static object? Assign(Expression left, object? value, EvalContext ctx)
    {
        switch (left)
        {
            case ParameterExpression parameter:
            {
                if (ctx.Parameters.TryGetValue(parameter, out int index) && !ctx.Locals.ContainsKey(parameter))
                {
                    if (index < ctx.Args.Length)
                        ctx.Args[index] = ConvertValue(value, parameter.Type, checkedContext: false);
                    return value;
                }

                if (ctx.Locals.ContainsKey(parameter) || ctx.Parameters.ContainsKey(parameter))
                {
                    ctx.Locals[parameter] = ConvertValue(value, parameter.Type, checkedContext: false);
                    return value;
                }

                throw new InvalidOperationException($"JitShim: unbound parameter '{parameter.Name}' in assignment.");
            }
            case MemberExpression member:
            {
                object? instance = Eval(member.Expression, ctx);
                if (instance is ShimSlot slot)
                    instance = slot.Get();
                if (member.Member is FieldInfo field)
                {
                    field.SetValue(field.IsStatic ? null : instance, ConvertValue(value, field.FieldType, checkedContext: false));
                }
                else if (member.Member is PropertyInfo property)
                {
                    property.SetValue(property.SetMethod?.IsStatic == true ? null : instance, ConvertValue(value, property.PropertyType, checkedContext: false));
                }
                else
                {
                    throw new NotSupportedException($"JitShim: cannot assign expression member '{member.Member.MemberType}'.");
                }

                return value;
            }
            case BinaryExpression { NodeType: ExpressionType.ArrayIndex } arrayIndex:
            {
                Array array = (Array)Eval(arrayIndex.Left, ctx)!;
                int index = (int)ToInt64(Eval(arrayIndex.Right, ctx));
                array.SetValue(ConvertValue(value, array.GetType().GetElementType()!, checkedContext: false), index);
                return value;
            }
            case IndexExpression index:
            {
                object? instance = Eval(index.Object, ctx);
                if (instance is ShimSlot slot)
                    instance = slot.Get();
                object?[] arguments = EvalArguments(index.Arguments, ctx);
                if (index.Indexer is not null)
                {
                    var all = new object?[arguments.Length + 1];
                    Array.Copy(arguments, all, arguments.Length);
                    all[^1] = ConvertValue(value, index.Type, checkedContext: false);
                    Invoke(() => { index.Indexer.SetValue(index.Indexer.SetMethod?.IsStatic == true ? null : instance, all); return (object?)null; });
                    return value;
                }

                if (instance is Array array)
                {
                    if (arguments.Length == 1)
                    {
                        array.SetValue(ConvertValue(value, array.GetType().GetElementType()!, checkedContext: false), (int)ToInt64(arguments[0]));
                    }
                    else
                    {
                        var indices = new int[arguments.Length];
                        for (int i = 0; i < arguments.Length; i++)
                            indices[i] = (int)ToInt64(arguments[i]);
                        array.SetValue(ConvertValue(value, array.GetType().GetElementType()!, checkedContext: false), indices);
                    }

                    return value;
                }

                throw new NotSupportedException("JitShim: index assignment target is neither an indexer nor an array.");
            }
            default:
                throw new NotSupportedException($"JitShim: cannot assign to expression node '{left.NodeType}'.");
        }
    }

    private static object? EvalCall(MethodCallExpression call, EvalContext ctx)
    {
        object? instance = call.Object is null ? null : Eval(call.Object, ctx);
        if (instance is ShimSlot slot)
            instance = slot.Get();

        ParameterInfo[] parameters = call.Method.GetParameters();
        object?[] arguments = new object?[call.Arguments.Count];
        var writebacks = new List<(Expression Expression, int Index)>();
        for (int i = 0; i < call.Arguments.Count; i++)
        {
            object? value = Eval(call.Arguments[i], ctx);
            if (value is ShimSlot valueSlot)
                value = valueSlot.Get();

            arguments[i] = value;
            if (i < parameters.Length && parameters[i].ParameterType.IsByRef)
                writebacks.Add((call.Arguments[i], i));
        }

        if (call.Method.DeclaringType == typeof(Type) && call.Method.Name == nameof(Type.GetTypeFromHandle) && arguments.Length == 1 && arguments[0] is Type direct)
            return direct;

        if (call.Method.ContainsGenericParameters)
            throw new NotSupportedException($"JitShim: cannot invoke open generic method '{call.Method}'.");

        object? result = Invoke(() => call.Method.Invoke(call.Method.IsStatic ? null : instance, arguments));
        foreach ((Expression argumentExpression, int index) in writebacks)
            Assign(argumentExpression, arguments[index], ctx);

        return call.Method.ReturnType == typeof(void) ? null : result;
    }

    private static object? EvalNewArray(NewArrayExpression expression, EvalContext ctx)
    {
        Type elementType = expression.Type.GetElementType()!;
        if (expression.NodeType == ExpressionType.NewArrayBounds)
        {
            int length = (int)ToInt64(Eval(expression.Expressions[0], ctx));
            return Array.CreateInstance(elementType, length);
        }

        Array array = Array.CreateInstance(elementType, expression.Expressions.Count);
        for (int i = 0; i < expression.Expressions.Count; i++)
            array.SetValue(ConvertValue(Eval(expression.Expressions[i], ctx), elementType, checkedContext: false), i);

        return array;
    }

    private static object?[] EvalArguments(IReadOnlyList<Expression> expressions, EvalContext ctx)
    {
        if (expressions.Count == 0)
            return Array.Empty<object?>();

        var values = new object?[expressions.Count];
        for (int i = 0; i < expressions.Count; i++)
        {
            object? value = Eval(expressions[i], ctx);
            values[i] = value is ShimSlot slot ? slot.Get() : value;
        }

        return values;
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

    private static object? Negate(object? value, Type type, bool isChecked)
    {
        Type target = Nullable.GetUnderlyingType(type) ?? type;
        if (target == typeof(double))
            return -ToDouble(value);
        if (target == typeof(float))
            return -(float)ToDouble(value);
        if (target == typeof(decimal))
            return -ToDecimal(value);
        if (target == typeof(long))
            return isChecked ? checked(-ToInt64(value)) : unchecked(-ToInt64(value));
        if (target == typeof(int))
            return isChecked ? checked(-unchecked((int)ToInt64(value))) : unchecked(-unchecked((int)ToInt64(value)));
        if (target == typeof(short))
            return isChecked ? checked((short)checked(-unchecked((int)ToInt64(value)))) : unchecked((short)-unchecked((int)ToInt64(value)));
        if (target == typeof(sbyte))
            return isChecked ? checked((sbyte)checked(-unchecked((int)ToInt64(value)))) : unchecked((sbyte)-unchecked((int)ToInt64(value)));
        if (target == typeof(uint))
            return isChecked ? checked(0u - unchecked((uint)ToUInt64(value))) : unchecked(0u - unchecked((uint)ToUInt64(value)));
        if (target == typeof(ulong))
            return isChecked ? checked(0UL - unchecked((ulong)ToUInt64(value))) : unchecked(0UL - unchecked((ulong)ToUInt64(value)));
        return unchecked(-(int)ToInt64(value));
    }

    private static object? BitwiseNot(object? value, Type type)
    {
        Type target = Nullable.GetUnderlyingType(type) ?? type;
        if (value is null)
            return null;
        if (target == typeof(ulong))
            return ~unchecked((ulong)ToUInt64(value));
        if (target == typeof(long))
            return ~ToInt64(value);
        if (target == typeof(uint))
            return ~unchecked((uint)ToUInt64(value));
        if (target == typeof(ushort))
            return unchecked((ushort)~(int)ToInt64(value));
        if (target == typeof(short))
            return unchecked((short)~(int)ToInt64(value));
        if (target == typeof(byte))
            return unchecked((byte)~(int)ToInt64(value));
        if (target == typeof(sbyte))
            return unchecked((sbyte)~(int)ToInt64(value));
        if (target == typeof(char))
            return unchecked((char)~(int)ToInt64(value));
        return ~unchecked((int)ToInt64(value));
    }

    private static object? BitwiseBinary(ExpressionType nodeType, object? left, object? right, Type resultType)
    {
        Type target = Nullable.GetUnderlyingType(resultType) ?? resultType;
        if (left is null || right is null)
            return null;
        if (target == typeof(ulong))
        {
            ulong a = unchecked((ulong)ToUInt64(left));
            ulong b = unchecked((ulong)ToUInt64(right));
            return nodeType switch { ExpressionType.And => a & b, ExpressionType.Or => a | b, _ => a ^ b };
        }
        if (target == typeof(long))
        {
            long a = ToInt64(left);
            long b = ToInt64(right);
            return nodeType switch { ExpressionType.And => a & b, ExpressionType.Or => a | b, _ => a ^ b };
        }
        if (target == typeof(uint))
        {
            uint a = unchecked((uint)ToUInt64(left));
            uint b = unchecked((uint)ToUInt64(right));
            return nodeType switch { ExpressionType.And => a & b, ExpressionType.Or => a | b, _ => a ^ b };
        }

        int x = unchecked((int)ToInt64(left));
        int y = unchecked((int)ToInt64(right));
        int result = nodeType switch { ExpressionType.And => x & y, ExpressionType.Or => x | y, _ => x ^ y };
        return ConvertIntegralResult(result, target, isChecked: false);
    }

    private static object? Shift(object? left, object? right, Type resultType, bool isLeftShift)
    {
        Type target = Nullable.GetUnderlyingType(resultType) ?? resultType;
        if (left is null || right is null)
            return null;
        if (target == typeof(ulong))
        {
            ulong a = unchecked((ulong)ToUInt64(left));
            int count = (int)ToInt64(right) & 0x3f;
            return isLeftShift ? a << count : a >> count;
        }
        if (target == typeof(long))
        {
            long a = ToInt64(left);
            int count = (int)ToInt64(right) & 0x3f;
            return isLeftShift ? a << count : a >> count;
        }
        if (target == typeof(uint))
        {
            uint a = unchecked((uint)ToUInt64(left));
            int count = (int)ToInt64(right) & 0x1f;
            return isLeftShift ? a << count : a >> count;
        }

        int b = unchecked((int)ToInt64(left));
        int c = (int)ToInt64(right) & 0x1f;
        return isLeftShift ? b << c : b >> c;
    }

    private static object ComputeArithmetic(ExpressionType op, object? left, object? right, Type target, bool isChecked)
    {
        if (target == typeof(double))
        {
            double a = ToDouble(left);
            double b = ToDouble(right);
            return op switch { ExpressionType.Add => a + b, ExpressionType.Subtract => a - b, ExpressionType.Multiply => a * b, ExpressionType.Divide => a / b, ExpressionType.Modulo => a % b, _ => throw new NotSupportedException($"JitShim: operator '{op}' is not evaluated.") };
        }
        if (target == typeof(float))
        {
            float a = (float)ToDouble(left);
            float b = (float)ToDouble(right);
            return op switch { ExpressionType.Add => a + b, ExpressionType.Subtract => a - b, ExpressionType.Multiply => a * b, ExpressionType.Divide => a / b, ExpressionType.Modulo => a % b, _ => throw new NotSupportedException($"JitShim: operator '{op}' is not evaluated.") };
        }
        if (target == typeof(decimal))
        {
            decimal a = ToDecimal(left);
            decimal b = ToDecimal(right);
            return op switch { ExpressionType.Add => a + b, ExpressionType.Subtract => a - b, ExpressionType.Multiply => a * b, ExpressionType.Divide => a / b, ExpressionType.Modulo => a % b, _ => throw new NotSupportedException($"JitShim: operator '{op}' is not evaluated.") };
        }

        bool unsigned = target == typeof(ulong) || target == typeof(uint) || target == typeof(ushort) || target == typeof(byte) || target == typeof(char);
        if (unsigned)
        {
            ulong a = ToUInt64(left);
            ulong b = ToUInt64(right);
            ulong result = op switch
            {
                ExpressionType.Add => isChecked ? checked(a + b) : unchecked(a + b),
                ExpressionType.Subtract => isChecked ? checked(a - b) : unchecked(a - b),
                ExpressionType.Multiply => isChecked ? checked(a * b) : unchecked(a * b),
                ExpressionType.Divide => a / b,
                ExpressionType.Modulo => a % b,
                _ => throw new NotSupportedException($"JitShim: operator '{op}' is not evaluated."),
            };
            return ConvertIntegralResultU(result, target, isChecked);
        }
        else
        {
            long a = ToInt64(left);
            long b = ToInt64(right);
            long result = op switch
            {
                ExpressionType.Add => isChecked ? checked(a + b) : unchecked(a + b),
                ExpressionType.Subtract => isChecked ? checked(a - b) : unchecked(a - b),
                ExpressionType.Multiply => isChecked ? checked(a * b) : unchecked(a * b),
                ExpressionType.Divide => a / b,
                ExpressionType.Modulo => a % b,
                _ => throw new NotSupportedException($"JitShim: operator '{op}' is not evaluated."),
            };
            return ConvertIntegralResult(result, target, isChecked);
        }
    }

    private static object ConvertIntegralResult(long result, Type target, bool isChecked)
    {
        if (target == typeof(long))
            return result;
        if (target == typeof(int))
            return isChecked ? checked((int)result) : unchecked((int)result);
        if (target == typeof(short))
            return isChecked ? checked((short)result) : unchecked((short)result);
        if (target == typeof(sbyte))
            return isChecked ? checked((sbyte)result) : unchecked((sbyte)result);
        return result;
    }

    private static object ConvertIntegralResultU(ulong result, Type target, bool isChecked)
    {
        if (target == typeof(ulong))
            return result;
        if (target == typeof(uint))
            return isChecked ? checked((uint)result) : unchecked((uint)result);
        if (target == typeof(ushort))
            return isChecked ? checked((ushort)result) : unchecked((ushort)result);
        if (target == typeof(byte))
            return isChecked ? checked((byte)result) : unchecked((byte)result);
        if (target == typeof(char))
            return isChecked ? checked((char)result) : unchecked((char)result);
        return result;
    }

    private static bool IsTrue(object? value)
    {
        return value switch
        {
            null => false,
            bool b => b,
            ShimSlot slot => IsTrue(slot.Get()),
            _ => IsNumeric(value) ? ToDecimal(value) != 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0,
        };
    }

    private static bool AreEqual(object? a, object? b)
    {
        if (a is ShimSlot sa)
            a = sa.Get();
        if (b is ShimSlot sb)
            b = sb.Get();
        if (a is null || b is null)
            return a is null && b is null;
        if (IsNumeric(a) && IsNumeric(b))
            return CompareNumeric(a, b) == 0;
        return a.Equals(b);
    }

    private static int Compare(object? a, object? b)
    {
        if (a is null && b is null)
            return 0;
        if (a is null || b is null)
            return a is null ? -1 : 1;
        if (IsNumeric(a) && IsNumeric(b))
            return CompareNumeric(a, b);
        return a is IComparable comparable ? comparable.CompareTo(b) : 0;
    }

    private static int CompareNumeric(object a, object b)
    {
        if (a is double or float || b is double or float)
            return ToDouble(a).CompareTo(ToDouble(b));
        decimal da = ToDecimal(a);
        decimal db = ToDecimal(b);
        return da.CompareTo(db);
    }

    private static bool IsNumeric(object? value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal or char;

    private static long ToInt64(object? value)
    {
        if (value is ShimSlot slot)
            value = slot.Get();
        return value switch
        {
            null => 0,
            long l => l,
            ulong ul => unchecked((long)ul),
            int i => i,
            uint ui => ui,
            short s => s,
            ushort us => us,
            byte b => b,
            sbyte sb => sb,
            char c => c,
            bool bo => bo ? 1 : 0,
            Enum e => Convert.ToInt64(Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
            double d => (long)d,
            float f => (long)f,
            decimal m => (long)m,
            _ => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        };
    }

    private static ulong ToUInt64(object? value)
    {
        if (value is ShimSlot slot)
            value = slot.Get();
        return value switch
        {
            null => 0,
            ulong ul => ul,
            long l => unchecked((ulong)l),
            uint ui => ui,
            int i => unchecked((uint)i),
            ushort us => us,
            short s => unchecked((uint)s),
            byte b => b,
            sbyte sb => unchecked((uint)sb),
            char c => c,
            bool bo => bo ? 1UL : 0UL,
            Enum e => Convert.ToUInt64(Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
            double d => d < 0 ? unchecked((ulong)(long)d) : (ulong)d,
            float f => f < 0 ? unchecked((ulong)(long)f) : (ulong)f,
            decimal m => m < 0 ? unchecked((ulong)(long)m) : (ulong)m,
            _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture),
        };
    }

    private static double ToDouble(object? value)
    {
        if (value is ShimSlot slot)
            value = slot.Get();
        return value switch
        {
            null => 0,
            double d => d,
            float f => f,
            ulong ul => ul,
            long l => l,
            decimal m => (double)m,
            Enum e => Convert.ToInt64(Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
            _ => Convert.ToDouble(value, CultureInfo.InvariantCulture),
        };
    }

    private static decimal ToDecimal(object? value)
    {
        if (value is ShimSlot slot)
            value = slot.Get();
        return value switch
        {
            null => 0,
            decimal m => m,
            double d => (decimal)d,
            float f => (decimal)f,
            _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        };
    }

    private static object? DefaultFor(Type type)
    {
        if (!type.IsValueType)
            return null;
        if (type.IsEnum)
            return Enum.ToObject(type, 0);
        return type.IsPrimitive ? Convert.ChangeType(0, type, CultureInfo.InvariantCulture) : Activator.CreateInstance(type);
    }

    private static object? ConvertValue(object? value, Type target, bool checkedContext)
    {
        if (value is ShimSlot slot)
            value = slot.Get();
        Type? nullable = Nullable.GetUnderlyingType(target);
        if (nullable is not null)
        {
            if (value is null)
                return null;
            return ConvertValue(value, nullable, checkedContext);
        }

        if (target == typeof(object))
            return value;
        if (value is null)
        {
            if (target.IsValueType)
                throw new NullReferenceException($"JitShim: cannot convert null to '{target.FullName}'.");
            return null;
        }

        if (target.IsInstanceOfType(value))
            return value;

        if (target == typeof(string))
            return Convert.ToString(value, CultureInfo.InvariantCulture);

        if (value.GetType().IsEnum)
            value = Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);

        if (target.IsEnum)
        {
            object numeric = checkedContext
                ? ConvertNumericChecked(value, Enum.GetUnderlyingType(target))
                : ConvertNumericUnchecked(value, Enum.GetUnderlyingType(target));
            return Enum.ToObject(target, numeric);
        }

        if (target == typeof(bool))
            return IsTrue(value);

        if (target.IsPrimitive || target == typeof(decimal))
        {
            return checkedContext ? ConvertNumericChecked(value, target) : ConvertNumericUnchecked(value, target);
        }

        return value;
    }

    private static object ConvertNumericUnchecked(object value, Type target)
    {
        if (target == typeof(double))
            return ToDouble(value);
        if (target == typeof(float))
            return (float)ToDouble(value);
        if (target == typeof(decimal))
            return ToDecimal(value);
        if (target == typeof(bool))
            return IsTrue(value);

        // Floating point -> integral conversions truncate toward zero (IL conv.* semantics), not round.
        if (value is double or float or decimal)
        {
            double d = ToDouble(value);
            if (target == typeof(ulong))
                return d < 0 ? unchecked((ulong)(long)d) : (ulong)d;
            long truncated = (long)Math.Truncate(d);
            return ConvertIntegralUncheckedFromLong(truncated, target);
        }

        if (target == typeof(ulong))
            return ToUInt64(value);
        if (target == typeof(long))
            return ToInt64(value);
        if (target == typeof(uint))
            return unchecked((uint)ToUInt64(value));
        if (target == typeof(int))
            return unchecked((int)ToInt64(value));
        if (target == typeof(ushort))
            return unchecked((ushort)ToUInt64(value));
        if (target == typeof(short))
            return unchecked((short)ToInt64(value));
        if (target == typeof(byte))
            return unchecked((byte)ToUInt64(value));
        if (target == typeof(sbyte))
            return unchecked((sbyte)ToInt64(value));
        if (target == typeof(char))
            return unchecked((char)ToUInt64(value));
        return Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
    }

    private static object ConvertIntegralUncheckedFromLong(long value, Type target)
    {
        if (target == typeof(ulong))
            return unchecked((ulong)value);
        if (target == typeof(long))
            return value;
        if (target == typeof(uint))
            return unchecked((uint)value);
        if (target == typeof(int))
            return unchecked((int)value);
        if (target == typeof(ushort))
            return unchecked((ushort)value);
        if (target == typeof(short))
            return unchecked((short)value);
        if (target == typeof(byte))
            return unchecked((byte)value);
        if (target == typeof(sbyte))
            return unchecked((sbyte)value);
        if (target == typeof(char))
            return unchecked((char)value);
        return unchecked((int)value);
    }

    private static object ConvertNumericChecked(object value, Type target)
    {
        if (target == typeof(double))
            return ToDouble(value);
        if (target == typeof(float))
            return (float)ToDouble(value);
        if (target == typeof(decimal))
            return ToDecimal(value);
        if (target == typeof(bool))
            return IsTrue(value);

        if (value is double or float)
        {
            double d = ToDouble(value);
            if (double.IsNaN(d) || double.IsInfinity(d))
                throw new OverflowException($"JitShim: cannot convert '{d}' to '{target.FullName}'.");
            decimal truncated = decimal.Truncate((decimal)d);
            return Convert.ChangeType(truncated, target, CultureInfo.InvariantCulture);
        }

        decimal source = ToDecimal(value);
        return Convert.ChangeType(source, target, CultureInfo.InvariantCulture);
    }
}
