using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Newtonsoft.Json.Utilities;

namespace Newtonsoft.Json.Utilities
{
    public delegate object ObjectConstructor<T>(params object[] args);

    public delegate object MethodCall<T, TResult>(T target, params object[] args);

    /// <summary>Synthetic mirror of Newtonsoft.Json.Utilities.ReflectionDelegateFactory.</summary>
    public abstract class ReflectionDelegateFactory
    {
        public abstract ObjectConstructor<object> CreateParameterizedConstructor(MethodBase method);

        public abstract MethodCall<T, object> CreateMethodCall<T>(MethodBase method);

        public abstract Func<T, object> CreateGet<T>(MemberInfo memberInfo);

        public abstract Action<T, object> CreateSet<T>(MemberInfo memberInfo);

        public abstract ObjectConstructor<object> CreateDefaultConstructor(Type type);
    }

    /// <summary>
    /// Synthetic mirror of the late-bound reflection factory (no expression compilation, no Reflection.Emit).
    /// </summary>
    public class LateBoundReflectionDelegateFactory : ReflectionDelegateFactory
    {
        private static readonly LateBoundReflectionDelegateFactory _instance = new LateBoundReflectionDelegateFactory();

        public static int CreateCalls;
        public static int GetCalls;
        public static int SetCalls;

        internal static ReflectionDelegateFactory Instance => _instance;

        public override ObjectConstructor<object> CreateParameterizedConstructor(MethodBase method)
        {
            CreateCalls++;
            ConstructorInfo constructor = method as ConstructorInfo;
            if (constructor != null)
            {
                return args => constructor.Invoke(args);
            }

            return args => method.Invoke(null, args);
        }

        public override MethodCall<T, object> CreateMethodCall<T>(MethodBase method)
        {
            CreateCalls++;
            return (target, args) => method.Invoke(target, args);
        }

        public override Func<T, object> CreateGet<T>(MemberInfo memberInfo)
        {
            CreateCalls++;
            GetCalls++;
            if (memberInfo is PropertyInfo property)
            {
                return target => property.GetValue(target);
            }

            if (memberInfo is FieldInfo field)
            {
                return target => field.GetValue(target);
            }

            throw new ArgumentException("Unsupported member type.", nameof(memberInfo));
        }

        public override Action<T, object> CreateSet<T>(MemberInfo memberInfo)
        {
            CreateCalls++;
            SetCalls++;
            if (memberInfo is PropertyInfo property)
            {
                return (target, value) => property.SetValue(target, value);
            }

            if (memberInfo is FieldInfo field)
            {
                return (target, value) => field.SetValue(target, value);
            }

            throw new ArgumentException("Unsupported member type.", nameof(memberInfo));
        }

        public override ObjectConstructor<object> CreateDefaultConstructor(Type type)
        {
            CreateCalls++;
            ConstructorInfo constructor = type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (constructor != null)
            {
                return args => constructor.Invoke(null);
            }

            return args => Activator.CreateInstance(type, nonPublic: true);
        }
    }

    /// <summary>
    /// Synthetic mirror of ExpressionReflectionDelegateFactory: builds expression trees and calls
    /// LambdaExpression.Compile (the dynamic-code path that must become unreachable after patching).
    /// </summary>
    public class ExpressionReflectionDelegateFactory : ReflectionDelegateFactory
    {
        private static readonly ExpressionReflectionDelegateFactory _instance = new ExpressionReflectionDelegateFactory();

        public static int CompileCalls;

        internal static ReflectionDelegateFactory Instance => _instance;

        public override ObjectConstructor<object> CreateParameterizedConstructor(MethodBase method)
        {
            ConstructorInfo constructor = (ConstructorInfo)method;
            ParameterExpression argsParameter = Expression.Parameter(typeof(object[]), "args");
            ParameterInfo[] parameters = constructor.GetParameters();
            Expression[] arguments = new Expression[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                arguments[i] = Expression.Convert(Expression.ArrayIndex(argsParameter, Expression.Constant(i)), parameters[i].ParameterType);
            }

            Expression body = Expression.Convert(Expression.New(constructor, arguments), typeof(object));
            var lambda = Expression.Lambda<ObjectConstructor<object>>(body, argsParameter);
            CompileCalls++;
            return lambda.Compile();
        }

        public override MethodCall<T, object> CreateMethodCall<T>(MethodBase method)
        {
            ParameterExpression targetParameter = Expression.Parameter(typeof(T), "target");
            ParameterExpression argsParameter = Expression.Parameter(typeof(object[]), "args");
            ParameterInfo[] parameters = method.GetParameters();
            Expression instance = method.IsStatic ? null : Expression.Convert(targetParameter, method.DeclaringType);
            Expression[] arguments = new Expression[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                arguments[i] = Expression.Convert(Expression.ArrayIndex(argsParameter, Expression.Constant(i)), parameters[i].ParameterType);
            }

            Expression body = Expression.Convert(Expression.Call(instance, (MethodInfo)method, arguments), typeof(object));
            var lambda = Expression.Lambda<MethodCall<T, object>>(body, targetParameter, argsParameter);
            CompileCalls++;
            return lambda.Compile();
        }

        public override Func<T, object> CreateGet<T>(MemberInfo memberInfo)
        {
            ParameterExpression targetParameter = Expression.Parameter(typeof(T), "target");
            Expression access = memberInfo switch
            {
                PropertyInfo property => Expression.Property(Expression.Convert(targetParameter, property.DeclaringType), property),
                FieldInfo field => Expression.Field(Expression.Convert(targetParameter, field.DeclaringType), field),
                _ => throw new ArgumentException("Unsupported member type.", nameof(memberInfo)),
            };
            var lambda = Expression.Lambda<Func<T, object>>(Expression.Convert(access, typeof(object)), targetParameter);
            CompileCalls++;
            return lambda.Compile();
        }

        public override Action<T, object> CreateSet<T>(MemberInfo memberInfo)
        {
            ParameterExpression targetParameter = Expression.Parameter(typeof(T), "target");
            ParameterExpression valueParameter = Expression.Parameter(typeof(object), "value");
            if (memberInfo is PropertyInfo property)
            {
                Expression propertyExpression = Expression.Property(Expression.Convert(targetParameter, property.DeclaringType), property);
                Expression assign = Expression.Assign(propertyExpression, Expression.Convert(valueParameter, property.PropertyType));
                var lambda = Expression.Lambda<Action<T, object>>(assign, targetParameter, valueParameter);
                CompileCalls++;
                return lambda.Compile();
            }

            if (memberInfo is FieldInfo field)
            {
                Expression fieldExpression = Expression.Field(Expression.Convert(targetParameter, field.DeclaringType), field);
                Expression assign = Expression.Assign(fieldExpression, Expression.Convert(valueParameter, field.FieldType));
                var lambda = Expression.Lambda<Action<T, object>>(assign, targetParameter, valueParameter);
                CompileCalls++;
                return lambda.Compile();
            }

            throw new ArgumentException("Unsupported member type.", nameof(memberInfo));
        }

        public override ObjectConstructor<object> CreateDefaultConstructor(Type type)
        {
            ParameterExpression argsParameter = Expression.Parameter(typeof(object[]), "args");
            Expression body = Expression.Convert(Expression.New(type), typeof(object));
            var lambda = Expression.Lambda<ObjectConstructor<object>>(body, argsParameter);
            CompileCalls++;
            return lambda.Compile();
        }
    }

    /// <summary>
    /// Synthetic mirror of DynamicReflectionDelegateFactory. The real type emits DynamicMethods; this fixture
    /// stand-in forwards to the expression factory so the selected factory type can be observed on any host.
    /// </summary>
    public class DynamicReflectionDelegateFactory : ReflectionDelegateFactory
    {
        private static readonly DynamicReflectionDelegateFactory _instance = new DynamicReflectionDelegateFactory();

        public static int CreateCalls;

        internal static ReflectionDelegateFactory Instance => _instance;

        public override ObjectConstructor<object> CreateParameterizedConstructor(MethodBase method)
        {
            CreateCalls++;
            return ExpressionReflectionDelegateFactory.Instance.CreateParameterizedConstructor(method);
        }

        public override MethodCall<T, object> CreateMethodCall<T>(MethodBase method)
        {
            CreateCalls++;
            return ExpressionReflectionDelegateFactory.Instance.CreateMethodCall<T>(method);
        }

        public override Func<T, object> CreateGet<T>(MemberInfo memberInfo)
        {
            CreateCalls++;
            return ExpressionReflectionDelegateFactory.Instance.CreateGet<T>(memberInfo);
        }

        public override Action<T, object> CreateSet<T>(MemberInfo memberInfo)
        {
            CreateCalls++;
            return ExpressionReflectionDelegateFactory.Instance.CreateSet<T>(memberInfo);
        }

        public override ObjectConstructor<object> CreateDefaultConstructor(Type type)
        {
            CreateCalls++;
            return ExpressionReflectionDelegateFactory.Instance.CreateDefaultConstructor(type);
        }
    }
}

namespace Newtonsoft.Json.Serialization
{
    /// <summary>Synthetic mirror of Newtonsoft.Json.Serialization.JsonTypeReflector (13.0.4 net6.0 shape).</summary>
    public static class JsonTypeReflector
    {
        private static bool? _dynamicCodeGeneration;

        public static bool DynamicCodeGeneration
        {
            get
            {
                if (!_dynamicCodeGeneration.HasValue)
                {
                    _dynamicCodeGeneration = RuntimeFeature.IsDynamicCodeCompiled;
                }

                return _dynamicCodeGeneration.GetValueOrDefault();
            }
        }

        public static ReflectionDelegateFactory ReflectionDelegateFactory =>
            DynamicCodeGeneration
                ? DynamicReflectionDelegateFactory.Instance
                : LateBoundReflectionDelegateFactory.Instance;
    }

    public interface IValueProvider
    {
        object GetValue(object target);

        void SetValue(object target, object value);
    }

    public class ReflectionValueProvider : IValueProvider
    {
        private readonly MemberInfo _memberInfo;

        public ReflectionValueProvider(MemberInfo memberInfo)
        {
            _memberInfo = memberInfo;
        }

        public object GetValue(object target)
        {
            if (_memberInfo is PropertyInfo property)
            {
                return property.GetValue(target);
            }

            if (_memberInfo is FieldInfo field)
            {
                return field.GetValue(target);
            }

            throw new ArgumentException("Unsupported member type.");
        }

        public void SetValue(object target, object value)
        {
            if (_memberInfo is PropertyInfo property)
            {
                property.SetValue(target, value);
                return;
            }

            if (_memberInfo is FieldInfo field)
            {
                field.SetValue(target, value);
                return;
            }

            throw new ArgumentException("Unsupported member type.");
        }
    }

    public class ExpressionValueProvider : IValueProvider
    {
        public static int CreateCalls;
        private readonly MemberInfo _memberInfo;
        private Func<object, object> _getter;
        private Action<object, object> _setter;

        public ExpressionValueProvider(MemberInfo memberInfo)
        {
            _memberInfo = memberInfo;
        }

        public object GetValue(object target)
        {
            if (_getter == null)
            {
                CreateCalls++;
                _getter = ExpressionReflectionDelegateFactory.Instance.CreateGet<object>(_memberInfo);
            }

            return _getter(target);
        }

        public void SetValue(object target, object value)
        {
            if (_setter == null)
            {
                CreateCalls++;
                _setter = ExpressionReflectionDelegateFactory.Instance.CreateSet<object>(_memberInfo);
            }

            _setter(target, value);
        }
    }

    public class DynamicValueProvider : IValueProvider
    {
        public static int CreateCalls;
        private readonly MemberInfo _memberInfo;
        private Func<object, object> _getter;
        private Action<object, object> _setter;

        public DynamicValueProvider(MemberInfo memberInfo)
        {
            _memberInfo = memberInfo;
        }

        public object GetValue(object target)
        {
            if (_getter == null)
            {
                CreateCalls++;
                _getter = DynamicReflectionDelegateFactory.Instance.CreateGet<object>(_memberInfo);
            }

            return _getter(target);
        }

        public void SetValue(object target, object value)
        {
            if (_setter == null)
            {
                CreateCalls++;
                _setter = DynamicReflectionDelegateFactory.Instance.CreateSet<object>(_memberInfo);
            }

            _setter(target, value);
        }
    }

    /// <summary>Synthetic mirror of DefaultContractResolver (member value provider selection).</summary>
    public class DefaultContractResolver
    {
        public bool DynamicCodeGeneration => JsonTypeReflector.DynamicCodeGeneration;

        protected virtual IValueProvider CreateMemberValueProvider(MemberInfo memberInfo)
        {
            IValueProvider valueProvider;
            if (DynamicCodeGeneration)
            {
                valueProvider = new DynamicValueProvider(memberInfo);
            }
            else
            {
                valueProvider = new ReflectionValueProvider(memberInfo);
            }

            return valueProvider;
        }

        public IValueProvider GetValueProvider(MemberInfo memberInfo) => CreateMemberValueProvider(memberInfo);
    }
}

namespace Newtonsoft.Json
{
    /// <summary>Test model used for the JSON round-trip behaviour test.</summary>
    public sealed class SampleConfig
    {
        public string Name { get; set; }

        public int Count { get; set; }

        public bool Enabled { get; set; }
    }

    /// <summary>
    /// Minimal JSON object serializer that resolves property access through JsonTypeReflector.ReflectionDelegateFactory
    /// and DefaultContractResolver value providers, mirroring the Json.NET code paths the pass patches.
    /// </summary>
    public sealed class TinySerializer
    {
        private readonly Serialization.DefaultContractResolver _resolver = new Serialization.DefaultContractResolver();

        public static int SerializeCalls;
        public static int DeserializeCalls;

        public string Serialize(object value)
        {
            SerializeCalls++;
            Type type = value.GetType();
            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0)
                .ToArray();
            var builder = new StringBuilder();
            builder.Append('{');
            for (int i = 0; i < properties.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                var provider = _resolver.GetValueProvider(properties[i]);
                object propertyValue = provider.GetValue(value);
                builder.Append('"').Append(properties[i].Name).Append("\":");
                AppendValue(builder, propertyValue);
            }

            builder.Append('}');
            return builder.ToString();
        }

        public T Deserialize<T>(string json)
            where T : class
        {
            DeserializeCalls++;
            ObjectConstructor<object> constructor = Serialization.JsonTypeReflector.ReflectionDelegateFactory.CreateDefaultConstructor(typeof(T));
            object instance = constructor(Array.Empty<object>());
            string body = json.Trim();
            if (body.Length < 2 || body[0] != '{' || body[^1] != '}')
            {
                throw new FormatException("Expected a JSON object.");
            }

            body = body[1..^1];
            if (body.Length == 0)
            {
                return (T)instance;
            }

            Type type = typeof(T);
            foreach (string entry in body.Split(','))
            {
                int separator = entry.IndexOf(':');
                if (separator < 0)
                {
                    throw new FormatException("Expected a name/value pair.");
                }

                string name = Unescape(entry[1..(separator - 1)].Trim());
                string rawValue = entry[(separator + 1)..].Trim();
                PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
                    ?? throw new FormatException($"Unknown property '{name}'.");
                object converted = ConvertValue(rawValue, property.PropertyType);
                var provider = _resolver.GetValueProvider(property);
                provider.SetValue(instance, converted);
            }

            return (T)instance;
        }

        private static void AppendValue(StringBuilder builder, object value)
        {
            switch (value)
            {
                case null:
                    builder.Append("null");
                    break;
                case string text:
                    builder.Append('"').Append(Escape(text)).Append('"');
                    break;
                case bool flag:
                    builder.Append(flag ? "true" : "false");
                    break;
                case int number:
                    builder.Append(number.ToString(CultureInfo.InvariantCulture));
                    break;
                default:
                    throw new NotSupportedException($"Unsupported value type '{value.GetType().FullName}'.");
            }
        }

        private static object ConvertValue(string rawValue, Type targetType)
        {
            if (targetType == typeof(string))
            {
                return rawValue.Length >= 2 && rawValue[0] == '"' && rawValue[^1] == '"' ? Unescape(rawValue[1..^1]) : rawValue;
            }

            if (targetType == typeof(int))
            {
                return int.Parse(rawValue, CultureInfo.InvariantCulture);
            }

            if (targetType == typeof(bool))
            {
                return bool.Parse(rawValue);
            }

            throw new NotSupportedException($"Unsupported target type '{targetType.FullName}'.");
        }

        private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

        private static string Unescape(string text) => text.Replace("\\\"", "\"").Replace("\\\\", "\\");
    }
}
