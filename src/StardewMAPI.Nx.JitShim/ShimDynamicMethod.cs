using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;

namespace StardewMAPI.Nx.JitShim;

/// <summary>
/// AOT-safe replacement for <see cref="DynamicMethod"/> (the aot-jit-shim pass rewrites every
/// <c>new DynamicMethod(...)</c> / <c>GetILGenerator()</c> / <c>CreateDelegate()</c> call in a mod assembly to this
/// type). Emitted IL is recorded and interpreted with reflection, so no runtime code generation is needed.
/// Derives from <see cref="MethodInfo"/> so code that passes the dynamic method as a <c>MethodInfo</c> (for example
/// StardewUI's <c>SafeCreateDelegate</c> extension or Harmony postfix method descriptors) keeps working.
/// </summary>
public sealed class ShimDynamicMethod : MethodInfo
{
    private readonly string _name;
    private readonly Type _returnType;
    private readonly Type[] _parameterTypes;
    private readonly Type? _owner;
    private ShimILGenerator? _il;
    private readonly List<ShimParameter> _parameters = [];
    private ShimProgram? _program;
    private Func<object?[], object?>? _runner;
    private readonly object _gate = new();

    /// <summary>Creates a dynamic method stand-in.</summary>
    public ShimDynamicMethod(string name, Type? returnType, Type[]? parameterTypes)
        : this(name, returnType, parameterTypes, null, true)
    {
    }

    /// <summary>Creates a dynamic method stand-in.</summary>
    public ShimDynamicMethod(string name, Type? returnType, Type[]? parameterTypes, bool restrictedSkipVisibility)
        : this(name, returnType, parameterTypes, null, restrictedSkipVisibility)
    {
        _ = restrictedSkipVisibility;
    }

    /// <summary>Creates a dynamic method stand-in.</summary>
    public ShimDynamicMethod(string name, Type? returnType, Type[]? parameterTypes, Type? owner)
        : this(name, returnType, parameterTypes, owner, true)
    {
    }

    /// <summary>Creates a dynamic method stand-in.</summary>
    public ShimDynamicMethod(string name, Type? returnType, Type[]? parameterTypes, Type? owner, bool restrictedSkipVisibility)
    {
        _ = restrictedSkipVisibility;
        _name = name ?? throw new ArgumentNullException(nameof(name));
        _returnType = returnType ?? typeof(void);
        _parameterTypes = parameterTypes is null ? Type.EmptyTypes : (Type[])parameterTypes.Clone();
        _owner = owner;
    }

    /// <summary>Gets or returns the recording ILGenerator for this dynamic method.</summary>
    public ShimILGenerator GetILGenerator()
    {
        lock (_gate)
        {
            return _il ??= new ShimILGenerator();
        }
    }

    /// <summary>Gets or returns the recording ILGenerator for this dynamic method.</summary>
    public ShimILGenerator GetILGenerator(int streamSize)
    {
        _ = streamSize;
        return GetILGenerator();
    }

    /// <summary>Records a parameter definition (the interpreter reads parameter types from the constructor).</summary>
    public ShimParameter DefineParameter(int position, ParameterAttributes attributes, string? parameterName)
    {
        var parameter = new ShimParameter(position, attributes, parameterName);
        lock (_gate)
        {
            _parameters.Add(parameter);
        }

        return parameter;
    }

    /// <summary>Creates a delegate that invokes the recorded IL on this interpreter.</summary>
    public override Delegate CreateDelegate(Type delegateType)
    {
        ArgumentNullException.ThrowIfNull(delegateType);
        return Bindings.BindByType(this, delegateType);
    }

    /// <summary>Creates a delegate that invokes the recorded IL on this interpreter.</summary>
    public override Delegate CreateDelegate(Type delegateType, object? firstArgument)
    {
        if (firstArgument is not null)
        {
            throw new NotSupportedException("JitShim: DynamicMethod.CreateDelegate(Type, object) with a bound target is not supported.");
        }

        return CreateDelegate(delegateType);
    }

    /// <summary>Gets the cached interpreter runner for this dynamic method.</summary>
    internal Func<object?[], object?> GetRunner()
    {
        Func<object?[], object?>? runner = _runner;
        if (runner is not null)
        {
            return runner;
        }

        lock (_gate)
        {
            if (_runner is null)
            {
                ShimProgram program = _il?.BuildProgram(_returnType, _parameterTypes)
                    ?? new ShimProgram([], [], _returnType, _parameterTypes);
                _program = program;
                _runner = program.Execute;
            }

            return _runner;
        }
    }

    /// <summary>Gets the IL program (compiled lazily).</summary>
    internal ShimProgram GetProgram()
    {
        _ = GetRunner();
        return _program!;
    }

    /// <inheritdoc />
    public override string Name => _name;

    /// <inheritdoc />
    public override Type? DeclaringType => null;

    /// <inheritdoc />
    public override Type? ReflectedType => null;

    /// <inheritdoc />
    public override Module Module => typeof(ShimDynamicMethod).Module;

    /// <inheritdoc />
    public override MemberTypes MemberType => MemberTypes.Method;

    /// <inheritdoc />
    public override int MetadataToken => 0;

    /// <inheritdoc />
    public override RuntimeMethodHandle MethodHandle =>
        throw new NotSupportedException("JitShim: DynamicMethod.MethodHandle is not supported.");

    /// <inheritdoc />
    public override MethodAttributes Attributes => MethodAttributes.Public | MethodAttributes.Static;

    /// <inheritdoc />
    public override MethodImplAttributes GetMethodImplementationFlags() => MethodImplAttributes.IL;

    /// <inheritdoc />
    public override CallingConventions CallingConvention => CallingConventions.Standard;

    /// <inheritdoc />
    public override bool IsGenericMethod => false;

    /// <inheritdoc />
    public override bool IsGenericMethodDefinition => false;

    /// <inheritdoc />
    public override bool ContainsGenericParameters => false;

    /// <inheritdoc />
    public override Type ReturnType => _returnType;

    /// <inheritdoc />
    public override ICustomAttributeProvider ReturnTypeCustomAttributes =>
        throw new NotSupportedException("JitShim: DynamicMethod.ReturnTypeCustomAttributes is not supported.");

    /// <inheritdoc />
    public override ParameterInfo[] GetParameters()
    {
        if (_parameterTypes.Length == 0)
            return Array.Empty<ParameterInfo>();

        var result = new ParameterInfo[_parameterTypes.Length];
        lock (_gate)
        {
            for (int i = 0; i < _parameterTypes.Length; i++)
            {
                int oneBasedPosition = i + 1;
                ShimParameter? defined = null;
                for (int p = _parameters.Count - 1; p >= 0; p--)
                {
                    if (_parameters[p].Position == oneBasedPosition)
                    {
                        defined = _parameters[p];
                        break;
                    }
                }

                string? name = string.IsNullOrEmpty(defined?.Name) ? null : defined!.Name;
                result[i] = new ShimParameterInfo(this, i, _parameterTypes[i], defined?.Attributes ?? ParameterAttributes.None, name);
            }
        }

        return result;
    }

    /// <inheritdoc />
    public override MethodInfo GetBaseDefinition() => this;

    /// <inheritdoc />
    public override Type[] GetGenericArguments() => Type.EmptyTypes;

    /// <inheritdoc />
    public override MethodInfo GetGenericMethodDefinition() => this;

    /// <inheritdoc />
    public override object[] GetCustomAttributes(bool inherit) => [];

    /// <inheritdoc />
    public override object[] GetCustomAttributes(Type attributeType, bool inherit) => [];

    /// <inheritdoc />
    public override bool IsDefined(Type attributeType, bool inherit) => false;

    /// <inheritdoc />
    public override object? Invoke(object? obj, BindingFlags invokeAttr, Binder? binder, object?[]? parameters, CultureInfo? culture)
    {
        _ = obj;
        _ = invokeAttr;
        _ = binder;
        _ = culture;
        object?[] callArgs = new object?[_parameterTypes.Length];
        if (parameters is not null)
        {
            int count = Math.Min(parameters.Length, callArgs.Length);
            Array.Copy(parameters, callArgs, count);
        }

        Func<object?[], object?> runner = GetRunner();
        object? result = runner(callArgs);
        if (parameters is not null)
        {
            for (int i = 0; i < callArgs.Length && i < parameters.Length; i++)
            {
                if (_parameterTypes[i].IsByRef)
                {
                    parameters[i] = callArgs[i];
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public override string ToString() => $"ShimDynamicMethod {_name}";
}

/// <summary><see cref="ParameterInfo"/> view of a <see cref="ShimDynamicMethod"/> parameter (constructor types + <c>DefineParameter</c> metadata).</summary>
internal sealed class ShimParameterInfo : ParameterInfo
{
    private readonly MemberInfo _member;
    private readonly int _position;
    private readonly Type _parameterType;
    private readonly ParameterAttributes _attributes;
    private readonly string? _name;

    internal ShimParameterInfo(MemberInfo member, int position, Type parameterType, ParameterAttributes attributes, string? name)
    {
        _member = member;
        _position = position;
        _parameterType = parameterType;
        _attributes = attributes;
        _name = name;
    }

    public override Type ParameterType => _parameterType;

    public override ParameterAttributes Attributes => _attributes;

    public override string? Name => _name;

    public override int Position => _position;

    public override MemberInfo Member => _member;

    public override object[] GetCustomAttributes(bool inherit) => Array.Empty<object>();

    public override object[] GetCustomAttributes(Type attributeType, bool inherit) => Array.Empty<object>();

    public override bool IsDefined(Type attributeType, bool inherit) => false;

    public override string ToString() => $"{_parameterType.Name} {_name ?? $"arg{_position}"}";
}
