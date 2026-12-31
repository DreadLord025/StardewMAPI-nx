#nullable enable
// Generic runtime codec for:
//  * polymorphic `object` members (DescriptionElement.substitutions and similar dynamic slots), and
//  * reachable types the typed generator cannot name in C# (non-public game/mod types, e.g. a mod class
//    deriving from a game save type) or whose members are non-public types.
// The generated assembly registers typed-dispatch hooks (exact-type -> generated W_/R_ body) and plans for
// non-public derived types; everything else goes through reflection over public members (the same member rules
// as the generated typed serializer: public fields + public getter properties, [XmlIgnore] filtered,
// ShouldSerialize* honored). Only reference-type reflection is used (no Reflection.Emit, no Expression.Compile).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace StardewMAPI.Nx.SaveSerialization
{
    /// <summary>Preserved raw JSON for a value whose <c>$type</c> could not be resolved on read (e.g. removed mod).</summary>
    public sealed class SaveJsonRaw
    {
        public string Json;

        public SaveJsonRaw(string json)
        {
            Json = json;
        }
    }

    /// <summary>Type descriptor emitted by the generator (used for plan members and reflective members).</summary>
    public sealed class SaveJsonTypeSpec
    {
        public readonly byte Kind;
        public readonly string FullName;
        public readonly string AssemblyName;
        public readonly SaveJsonTypeSpec? Element;
        public readonly int Rank;
        public readonly SaveJsonTypeSpec[]? Arguments;
        private Type? _resolved;
        private bool _failed;

        /// <summary>Named (non-generic) type.</summary>
        public SaveJsonTypeSpec(string fullName, string assemblyName)
        {
            Kind = 0;
            FullName = fullName;
            AssemblyName = assemblyName;
            Rank = 1;
        }

        /// <summary>Array type.</summary>
        public SaveJsonTypeSpec(SaveJsonTypeSpec element, int rank)
        {
            Kind = 1;
            FullName = string.Empty;
            AssemblyName = string.Empty;
            Element = element;
            Rank = rank < 1 ? 1 : rank;
        }

        /// <summary>Constructed generic type (open definition name + argument specs).</summary>
        public SaveJsonTypeSpec(string genericDefFullName, string assemblyName, SaveJsonTypeSpec[] arguments)
        {
            Kind = 2;
            FullName = genericDefFullName;
            AssemblyName = assemblyName;
            Arguments = arguments;
            Rank = 1;
        }

        public Type? Resolve()
        {
            if (_resolved != null)
            {
                return _resolved;
            }

            if (_failed)
            {
                return null;
            }

            try
            {
                Type? t;
                if (Kind == 1)
                {
                    Type? elem = Element?.Resolve();
                    if (elem == null)
                    {
                        _failed = true;
                        return null;
                    }

                    t = Rank <= 1 ? elem.MakeArrayType() : elem.MakeArrayType(Rank);
                }
                else if (Kind == 2)
                {
                    Type? def = SaveJsonDynamic.ResolveNamed(FullName, AssemblyName);
                    if (def == null || Arguments == null)
                    {
                        _failed = true;
                        return null;
                    }

                    var args = new Type[Arguments.Length];
                    for (int i = 0; i < args.Length; i++)
                    {
                        Type? a = Arguments[i].Resolve();
                        if (a == null)
                        {
                            _failed = true;
                            return null;
                        }

                        args[i] = a;
                    }

                    t = def.IsGenericTypeDefinition ? def.MakeGenericType(args) : def;
                }
                else
                {
                    t = SaveJsonDynamic.ResolveNamed(FullName, AssemblyName);
                }

                if (t == null)
                {
                    _failed = true;
                    return null;
                }

                _resolved = t;
                return t;
            }
            catch
            {
                _failed = true;
                return null;
            }
        }
    }

    /// <summary>One serialized member of a <see cref="SaveJsonTypePlan"/>.</summary>
    public sealed class SaveJsonMemberSpec
    {
        public readonly string Name;
        public readonly bool IsField;
        public readonly SaveJsonTypeSpec DeclaringType;
        public readonly SaveJsonTypeSpec? DeclaredType;
        public readonly bool CanSet;
        public readonly string? ShouldSerialize;

        public SaveJsonMemberSpec(string name, bool isField, SaveJsonTypeSpec declaringType, SaveJsonTypeSpec? declaredType, bool canSet, string? shouldSerialize)
        {
            Name = name;
            IsField = isField;
            DeclaringType = declaringType;
            DeclaredType = declaredType;
            CanSet = canSet;
            ShouldSerialize = shouldSerialize;
        }
    }

    /// <summary>Serialization plan for a type the generated code cannot name (full name + member list).</summary>
    public sealed class SaveJsonTypePlan
    {
        public readonly string FullName;
        public readonly string ClrFullName;
        public readonly string AssemblyName;
        public readonly bool IsValueType;
        public readonly SaveJsonMemberSpec[] Members;
        private readonly Dictionary<string, SaveJsonMemberSpec> _byName;

        public SaveJsonTypePlan(string wireFullName, string clrFullName, string assemblyName, bool isValueType, SaveJsonMemberSpec[] members)
        {
            FullName = wireFullName;
            ClrFullName = clrFullName;
            AssemblyName = assemblyName;
            IsValueType = isValueType;
            Members = members;
            _byName = new Dictionary<string, SaveJsonMemberSpec>(members.Length, StringComparer.Ordinal);
            foreach (SaveJsonMemberSpec m in members)
            {
                _byName[m.Name] = m;
            }
        }

        public SaveJsonMemberSpec? FindMember(string name) => _byName.TryGetValue(name, out SaveJsonMemberSpec? m) ? m : null;

        public Type? ResolveType()
        {
            Type? t = SaveJsonDynamic.ResolveNamed(ClrFullName, AssemblyName);
            if (t != null)
            {
                return t;
            }

            t = SaveJsonDynamic.ResolveNamed(FullName, AssemblyName);
            return t ?? SaveJsonDynamic.ResolveNamed(FullName, null);
        }
    }

    public delegate bool SaveJsonTypedWriter(JsonOut w, object o);

    public delegate bool SaveJsonTypedReader(JsonIn r, Type t, out object? value);

    public delegate Type? SaveJsonWireTypeResolver(string wireName);

    /// <summary>Runtime reflection/dynamic value codec with generated typed-dispatch hooks.</summary>
    public static class SaveJsonDynamic
    {
        public static SaveJsonTypedWriter? TryWriteTyped;
        public static SaveJsonTypedReader? TryReadTyped;
        public static SaveJsonWireTypeResolver? WireTypeResolver;

        public static void SetHooks(SaveJsonTypedWriter writeTyped, SaveJsonTypedReader readTyped)
        {
            TryWriteTyped = writeTyped;
            TryReadTyped = readTyped;
        }

        /// <summary>Registers the generated wire-name ("$type") to runtime Type resolver (closed generics included).</summary>
        public static void SetWireTypeResolver(SaveJsonWireTypeResolver resolver)
        {
            WireTypeResolver = resolver;
        }

        private static readonly object Sync = new object();
        private static readonly Dictionary<string, SaveJsonTypePlan> PlansByWire = new Dictionary<string, SaveJsonTypePlan>(StringComparer.Ordinal);
        private static readonly Dictionary<string, SaveJsonTypePlan> PlansByClr = new Dictionary<string, SaveJsonTypePlan>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Type?> TypeCache = new Dictionary<string, Type?>(StringComparer.Ordinal);
        private static readonly Dictionary<string, MemberInfo?> MemberCache = new Dictionary<string, MemberInfo?>(StringComparer.Ordinal);
        private static readonly Dictionary<Type, RuntimeTypeInfo> RuntimeMembers = new Dictionary<Type, RuntimeTypeInfo>();
        private static readonly Dictionary<Type, Type?> CollectionElementCache = new Dictionary<Type, Type?>();
        private static readonly Dictionary<Type, Dictionary<string, MethodInfo>> AddMethodCache = new Dictionary<Type, Dictionary<string, MethodInfo>>();
        private static readonly Dictionary<Type, PropertyInfo?> IndexerCache = new Dictionary<Type, PropertyInfo?>();

        private sealed class RuntimeMember
        {
            public MemberInfo Member = null!;
            public bool IsField;
            public Type Type = null!;
            public bool CanSet;
            public string? ShouldSerialize;
        }

        private sealed class RuntimeTypeInfo
        {
            public RuntimeMember[] Members = Array.Empty<RuntimeMember>();
            public Dictionary<string, RuntimeMember> ByName = new Dictionary<string, RuntimeMember>(StringComparer.Ordinal);
        }

        // --- type registry ---------------------------------------------------------------------------------

        public static void RegisterPlan(SaveJsonTypePlan plan)
        {
            lock (Sync)
            {
                PlansByWire[plan.FullName] = plan;
                if (!string.IsNullOrEmpty(plan.ClrFullName))
                {
                    PlansByClr[plan.ClrFullName] = plan;
                }

                PlansByClr[plan.FullName] = plan;
            }
        }

        private static SaveJsonTypePlan? FindPlan(string? wireName, Type? resolvedType)
        {
            lock (Sync)
            {
                if (wireName != null)
                {
                    if (PlansByWire.TryGetValue(wireName, out SaveJsonTypePlan? p))
                    {
                        return p;
                    }

                    if (PlansByClr.TryGetValue(wireName, out p))
                    {
                        return p;
                    }
                }

                if (resolvedType != null)
                {
                    string full = resolvedType.FullName ?? resolvedType.Name;
                    if (PlansByClr.TryGetValue(full, out SaveJsonTypePlan? p))
                    {
                        return p;
                    }

                    string dotted = full.Replace('+', '.');
                    if (PlansByClr.TryGetValue(dotted, out p))
                    {
                        return p;
                    }
                }

                return null;
            }
        }

        private static SaveJsonTypePlan? FindPlanByType(Type type)
        {
            string full = type.FullName ?? type.Name;
            lock (Sync)
            {
                if (PlansByClr.TryGetValue(full, out SaveJsonTypePlan? p))
                {
                    return p;
                }

                return PlansByClr.TryGetValue(full.Replace('+', '.'), out p) ? p : null;
            }
        }

        private const int MaxNegativeTypeCache = 256;
        private static int s_NegativeTypeCache;

        public static Type? ResolveNamed(string fullName, string? assemblyName)
        {
            string key = fullName + "|" + (assemblyName ?? string.Empty);
            lock (Sync)
            {
                if (TypeCache.TryGetValue(key, out Type? cached))
                {
                    return cached;
                }
            }

            Type? t = ResolveNamedCore(fullName, assemblyName);
            lock (Sync)
            {
                if (t != null)
                {
                    TypeCache[key] = t;
                    TypeCache[t.FullName + "|" + (assemblyName ?? string.Empty)] = t;
                }
                else if (s_NegativeTypeCache < MaxNegativeTypeCache)
                {
                    // Bound the negative cache: unknown wire names in untrusted saves must not grow it without limit.
                    TypeCache[key] = null;
                    s_NegativeTypeCache++;
                }
            }

            return t;
        }

        private static Type? ResolveNamedCore(string fullName, string? assemblyName)
        {
            if (string.IsNullOrEmpty(fullName))
            {
                return null;
            }

            SaveJsonWireTypeResolver? resolver = WireTypeResolver;
            if (resolver != null && assemblyName == null)
            {
                try
                {
                    Type? hookType = resolver(fullName);
                    if (hookType != null)
                    {
                        return hookType;
                    }
                }
                catch
                {
                    // fall through to reflection lookup
                }
            }

            if (!string.IsNullOrEmpty(assemblyName))
            {
                try
                {
                    Type? t = Type.GetType(fullName + ", " + assemblyName, false);
                    if (t != null)
                    {
                        return t;
                    }
                }
                catch
                {
                    // fall through to the assembly scans
                }
            }

            try
            {
                Type? t = Type.GetType(fullName, false);
                if (t != null)
                {
                    return t;
                }
            }
            catch
            {
                // fall through
            }

            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            if (!string.IsNullOrEmpty(assemblyName))
            {
                foreach (Assembly a in loaded)
                {
                    string? name = a.GetName().Name;
                    if (string.Equals(name, assemblyName, StringComparison.OrdinalIgnoreCase))
                    {
                        Type? t = GetTypeSafe(a, fullName);
                        if (t != null)
                        {
                            return t;
                        }
                    }
                }
            }

            foreach (Assembly a in loaded)
            {
                Type? t = GetTypeSafe(a, fullName);
                if (t != null)
                {
                    return t;
                }
            }

            // Never call Assembly.GetTypes() per unknown wire name (a small save with thousands of unique unknown
            // $type values would force full assembly scans). Nested types written with '.' separators are resolved by
            // probing the bounded set of '+' variants via Assembly.GetType (cheap, no full type enumeration).
            string[] dotted = fullName.Split('.');
            for (int nested = 1; nested < dotted.Length; nested++)
            {
                string variant = string.Join(".", dotted, 0, dotted.Length - nested) + "+" + string.Join("+", dotted, dotted.Length - nested, nested);
                foreach (Assembly a in loaded)
                {
                    Type? t = GetTypeSafe(a, variant);
                    if (t != null)
                    {
                        return t;
                    }
                }
            }

            return null;
        }

        private static Type? GetTypeSafe(Assembly a, string fullName)
        {
            try
            {
                return a.GetType(fullName, false);
            }
            catch
            {
                return null;
            }
        }

        private static Type? ResolveWireType(string name, Type? declaredType)
        {
            if (declaredType != null)
            {
                Type? u = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
                string? fn = u.FullName;
                if (fn != null && (fn == name || fn.Replace('+', '.') == name))
                {
                    return u;
                }
            }

            SaveJsonWireTypeResolver? resolver = WireTypeResolver;
            if (resolver != null)
            {
                try
                {
                    Type? hookType = resolver(name);
                    if (hookType != null)
                    {
                        return hookType;
                    }
                }
                catch
                {
                    // fall through to reflection lookup
                }
            }

            return ResolveNamed(name, null);
        }

        private static Type? ResolveAqn(string? aqn)
        {
            if (string.IsNullOrEmpty(aqn))
            {
                return null;
            }

            try
            {
                Type? t = Type.GetType(aqn, false);
                if (t != null)
                {
                    return t;
                }
            }
            catch
            {
                // fall through
            }

            int comma = aqn!.IndexOf(',');
            if (comma > 0)
            {
                return ResolveNamed(aqn.Substring(0, comma).Trim(), aqn.Substring(comma + 1).Trim());
            }

            return ResolveNamed(aqn, null);
        }

        // --- public entry points --------------------------------------------------------------------------

        public static void WriteDynamicValue(JsonOut w, object? o) => WriteValue(w, o, null);

        public static object? ReadDynamicValue(JsonIn r) => ReadValue(r, null);

        /// <summary>Writes a value whose declared type is only known at runtime through a type spec (reflective members/elements).</summary>
        public static void WriteTypedValue(JsonOut w, object? value, SaveJsonTypeSpec declaredType) => WriteValue(w, value, declaredType.Resolve());

        /// <summary>Reads a value whose declared type is only known at runtime through a type spec (reflective members/elements).</summary>
        public static object? ReadTypedValue(JsonIn r, SaveJsonTypeSpec declaredType) => ReadValue(r, declaredType.Resolve());

        /// <summary>Writes the object with its registered plan if its runtime type has one; returns false otherwise.</summary>
        public static bool WritePlannedValue(JsonOut w, object? o)
        {
            if (o == null)
            {
                return false;
            }

            SaveJsonTypePlan? plan = FindPlanByType(o.GetType());
            if (plan == null)
            {
                return false;
            }

            WritePlanBody(w, o, plan);
            return true;
        }

        /// <summary>Reads the body of a registered plan object (reader is positioned after the <c>$type</c> member).</summary>
        public static object? ReadPlannedBody(JsonIn r, string wireFullName)
        {
            SaveJsonTypePlan? plan = FindPlan(wireFullName, null);
            if (plan == null)
            {
                // Preserve the raw JSON instead of consuming and discarding it (callers decide whether to drop it).
                return new SaveJsonRaw(r.CaptureRawObject());
            }

            return ReadPlanBody(r, plan);
        }

        /// <summary>
        /// Best-effort warmup for collection/dictionary/wrapper types referenced by registered reflective plans: runs
        /// their static constructors on the caller thread before parallel location parsing starts.
        /// </summary>
        public static void WarmupDynamicTypes()
        {
            SaveJsonTypePlan[] plans;
            lock (Sync)
            {
                if (PlansByWire.Count == 0) return;
                plans = new SaveJsonTypePlan[PlansByWire.Count];
                PlansByWire.Values.CopyTo(plans, 0);
            }

            foreach (SaveJsonTypePlan plan in plans)
            {
                foreach (SaveJsonMemberSpec ms in plan.Members)
                {
                    Type? t = ms.DeclaredType?.Resolve();
                    if (t == null) continue;
                    try
                    {
                        if (IsWrapperType(t))
                        {
                            Type? inner = GetWrapperValueType(t);
                            RuntimeHelpers.RunClassConstructor(t.TypeHandle);
                            if (inner != null) RuntimeHelpers.RunClassConstructor(inner.TypeHandle);
                        }
                        else if (TryGetDictionaryTypes(t, out _, out _) || GetCollectionElementType(t) != null)
                        {
                            RuntimeHelpers.RunClassConstructor(t.TypeHandle);
                        }
                    }
                    catch
                    {
                        // best effort: a failing cctor surfaces again on the actual member read
                    }
                }
            }
        }

        // --- generated reflective member access (typed model with a non-public member type) ---------------

        public static void WriteReflectiveMember(JsonOut w, object o, SaveJsonTypeSpec declaringType, string name, bool isField, string? shouldSerialize, SaveJsonTypeSpec declaredType)
        {
            Type? dt = declaringType.Resolve();
            if (shouldSerialize != null && !InvokeShouldSerialize(o, dt, shouldSerialize))
            {
                return;
            }

            MemberInfo mi = ResolveMember(dt, name, isField);
            object? value = GetMemberValue(o, mi);
            w.Key(name);
            WriteValue(w, value, declaredType.Resolve());
        }

        public static void ReadReflectiveMember(JsonIn r, object o, SaveJsonTypeSpec declaringType, string name, bool isField, SaveJsonTypeSpec declaredType)
        {
            Type? declared = declaredType.Resolve();
            object? value = ReadValue(r, declared);
            MemberInfo mi = ResolveMember(declaringType.Resolve(), name, isField);
            SetMemberValue(o, mi, name, value);
        }

        // --- value writer ---------------------------------------------------------------------------------

        private static void WritePlanBody(JsonOut w, object o, SaveJsonTypePlan plan)
        {
            w.BeginObj();
            w.Key("$type");
            w.Str(plan.FullName);
            foreach (SaveJsonMemberSpec ms in plan.Members)
            {
                if (ms.ShouldSerialize != null && !InvokeShouldSerialize(o, ms.DeclaringType.Resolve(), ms.ShouldSerialize))
                {
                    continue;
                }

                MemberInfo mi = ResolveMember(ms.DeclaringType.Resolve(), ms.Name, ms.IsField);
                object? value = GetMemberValue(o, mi);
                w.Key(ms.Name);
                WriteValue(w, value, ms.DeclaredType?.Resolve());
            }

            w.EndObj();
        }

        private static void WriteValue(JsonOut w, object? o, Type? declaredType)
        {
            if (o == null)
            {
                w.Null();
                return;
            }

            if (o is SaveJsonRaw raw)
            {
                w.RawJson(raw.Json);
                return;
            }

            if (declaredType == typeof(object))
            {
                declaredType = null;
            }

            if (declaredType != null)
            {
                Type? nullable = Nullable.GetUnderlyingType(declaredType);
                if (nullable != null)
                {
                    declaredType = nullable;
                }

                if (declaredType.IsEnum)
                {
                    WriteScalarValue(w, o, declaredType);
                    return;
                }

                if (IsDeclaredScalarType(declaredType))
                {
                    WriteScalarValue(w, o, declaredType);
                    return;
                }

                if (IsWrapperType(declaredType))
                {
                    object? inner = GetWrapperValue(o);
                    WriteValue(w, inner, GetWrapperValueType(declaredType));
                    return;
                }

                if (declaredType.IsArray && declaredType.GetArrayRank() > 1)
                {
                    WriteMultiDimArray(w, (Array)o);
                    return;
                }

                if (TryGetDictionaryTypes(declaredType, out Type? keyType, out Type? valType))
                {
                    WriteDictionary(w, o, keyType!, valType!);
                    return;
                }

                if (declaredType.IsArray || GetCollectionElementType(declaredType) != null)
                {
                    WriteCollection(w, o, declaredType);
                    return;
                }
            }

            Type t = o.GetType();
            // Native JSON scalars: compatible with the existing wire format (and old saves).
            // double is tagged ($type/$v) so an integral double (2.0, written as "2") keeps its runtime type.
            if (t == typeof(string)) { w.Str((string)o); return; }
            if (t == typeof(bool)) { w.Bool((bool)o); return; }
            if (t == typeof(int)) { w.Int64((int)o); return; }

            if (t.IsEnum || IsDeclaredScalarType(t))
            {
                WriteTaggedScalar(w, o, t);
                return;
            }

            if (TryWriteTyped != null && TryWriteTyped(w, o))
            {
                return;
            }

            if (o is Delegate || o is Type || o is MemberInfo || o is System.Threading.Thread
                || t.IsPointer || t == typeof(IntPtr) || t == typeof(UIntPtr)
                || t == typeof(Type) || t.IsByRef || t.IsGenericTypeDefinition)
            {
                // Degrade a non-serializable runtime object to JSON null instead of aborting the whole save
                // (a single captured Delegate/Type/Thread value must not poison every later save).
                w.Null();
                return;
            }

            if (IsWrapperType(t))
            {
                w.BeginObj();
                w.Key("$type");
                w.Str("$wrap");
                w.Key("$t");
                w.Str(t.AssemblyQualifiedName ?? t.FullName ?? t.Name);
                w.Key("$v");
                WriteValue(w, GetWrapperValue(o), GetWrapperValueType(t));
                w.EndObj();
                return;
            }

            if (TryGetDictionaryTypes(t, out Type? kt, out Type? vt))
            {
                WriteTaggedDictionary(w, o, kt ?? typeof(object), vt ?? typeof(object));
                return;
            }

            if (t.IsArray && t.GetArrayRank() > 1)
            {
                WriteMultiDimArray(w, (Array)o);
                return;
            }

            if (t.IsArray || o is IEnumerable)
            {
                WriteTaggedCollection(w, o, t);
                return;
            }

            SaveJsonTypePlan? plan = FindPlanByType(t);
            if (plan != null)
            {
                WritePlanBody(w, o, plan);
                return;
            }

            WriteUnplannedObject(w, o, t);
        }

        private static void WriteScalarValue(JsonOut w, object o, Type t)
        {
            if (t.IsEnum)
            {
                Type u = Enum.GetUnderlyingType(t);
                bool unsigned = u == typeof(ulong) || u == typeof(uint) || u == typeof(ushort) || u == typeof(byte);
                if (unsigned)
                {
                    w.UInt64(Convert.ToUInt64(o, CultureInfo.InvariantCulture));
                }
                else
                {
                    w.Int64(Convert.ToInt64(o, CultureInfo.InvariantCulture));
                }

                return;
            }

            if (t == typeof(string)) { w.Str(Convert.ToString(o, CultureInfo.InvariantCulture)); return; }
            if (t == typeof(bool)) { w.Bool((bool)o); return; }
            if (t == typeof(char)) { w.Str(((char)o).ToString()); return; }
            if (t == typeof(decimal)) { w.Str(((decimal)o).ToString(CultureInfo.InvariantCulture)); return; }
            if (t == typeof(Guid)) { w.Guid((Guid)o); return; }
            if (t == typeof(DateTime)) { w.Str(((DateTime)o).ToString("O", CultureInfo.InvariantCulture)); return; }
            if (t == typeof(TimeSpan)) { w.Str(((TimeSpan)o).ToString(null, CultureInfo.InvariantCulture)); return; }
            if (t == typeof(DateTimeOffset)) { w.Str(((DateTimeOffset)o).ToString("O", CultureInfo.InvariantCulture)); return; }
            if (t == typeof(DateOnly)) { w.Str(((DateOnly)o).ToString("O", CultureInfo.InvariantCulture)); return; }
            if (t == typeof(TimeOnly)) { w.Str(((TimeOnly)o).ToString("O", CultureInfo.InvariantCulture)); return; }
            if (t == typeof(Half)) { w.Float((float)(Half)o); return; }
            if (t == typeof(Int128)) { w.Str(((Int128)o).ToString(CultureInfo.InvariantCulture)); return; }
            if (t == typeof(UInt128)) { w.Str(((UInt128)o).ToString(CultureInfo.InvariantCulture)); return; }
            if (t == typeof(float)) { w.Float(Convert.ToSingle(o, CultureInfo.InvariantCulture)); return; }
            if (t == typeof(double)) { w.Double(Convert.ToDouble(o, CultureInfo.InvariantCulture)); return; }
            if (t == typeof(sbyte) || t == typeof(short) || t == typeof(int) || t == typeof(long))
            {
                w.Int64(Convert.ToInt64(o, CultureInfo.InvariantCulture));
                return;
            }

            if (t == typeof(byte) || t == typeof(ushort) || t == typeof(uint) || t == typeof(ulong))
            {
                w.UInt64(Convert.ToUInt64(o, CultureInfo.InvariantCulture));
                return;
            }

            throw new SaveJsonFormatException("Unsupported scalar type '" + (t.FullName ?? t.Name) + "'.");
        }

        private static void WriteTaggedScalar(JsonOut w, object o, Type t)
        {
            w.BeginObj();
            w.Key("$type");
            w.Str(t.FullName ?? t.Name);
            w.Key("$v");
            WriteScalarValue(w, o, t);
            w.EndObj();
        }

        private static void WriteCollection(JsonOut w, object o, Type declaredType)
        {
            Type? elem = declaredType.IsArray ? declaredType.GetElementType() : GetCollectionElementType(declaredType);
            w.BeginArr();
            if (o is IEnumerable enumerable)
            {
                if (IsStackType(declaredType))
                {
                    // Stack<T> enumerates top -> bottom; write bottom -> top so pushing in order rebuilds the same stack.
                    var stackItems = new List<object?>();
                    foreach (object? item in enumerable)
                    {
                        stackItems.Add(item);
                    }

                    for (int i = stackItems.Count - 1; i >= 0; i--)
                    {
                        WriteValue(w, stackItems[i], elem);
                    }
                }
                else
                {
                    foreach (object? item in enumerable)
                    {
                        WriteValue(w, item, elem);
                    }
                }
            }

            w.EndArr();
        }

        private static bool IsStackType(Type t)
        {
            for (Type? cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                if (cur.IsGenericType && cur.GetGenericTypeDefinition().FullName == "System.Collections.Generic.Stack`1")
                {
                    return true;
                }
            }

            return false;
        }

        private static string CollectionTag(Type t)
        {
            if (t.IsArray)
            {
                return "$array";
            }

            string? def = t.IsGenericType ? t.GetGenericTypeDefinition().FullName : null;
            return def switch
            {
                "System.Collections.Generic.HashSet`1" => "$hashset",
                "System.Collections.Generic.Queue`1" => "$queue",
                "System.Collections.Generic.Stack`1" => "$stack",
                "System.Collections.Generic.LinkedList`1" => "$linkedlist",
                "System.Collections.Generic.SortedSet`1" => "$sortedset",
                "System.Collections.ObjectModel.Collection`1" => "$collection",
                "System.Collections.ObjectModel.ObservableCollection`1" => "$observable",
                _ => "$list",
            };
        }

        private static bool IsCollectionTag(string tag) =>
            tag is "$array" or "$list" or "$hashset" or "$queue" or "$stack" or "$linkedlist" or "$sortedset" or "$collection" or "$observable";

        private static void WriteMultiDimArray(JsonOut w, Array arr)
        {
            Type? elem = arr.GetType().GetElementType();
            int rank = arr.Rank;
            w.BeginObj();
            w.Key("$type");
            w.Str("$array");
            w.Key("$elem");
            w.Str(elem == null || elem == typeof(object) ? string.Empty : (elem.AssemblyQualifiedName ?? string.Empty));
            w.Key("$rank");
            w.Int64(rank);
            w.Key("$dims");
            w.BeginArr();
            for (int d = 0; d < rank; d++)
            {
                w.Int64(arr.GetLength(d));
            }

            w.EndArr();
            w.Key("$v");
            w.BeginArr();
            foreach (object? item in arr)
            {
                WriteValue(w, item, elem);
            }

            w.EndArr();
            w.EndObj();
        }

        private static void WriteTaggedCollection(JsonOut w, object o, Type t)
        {
            string tag = CollectionTag(t);
            Type? elem = t.IsArray ? t.GetElementType() : GetCollectionElementType(t);
            w.BeginObj();
            w.Key("$type");
            w.Str(tag);
            w.Key("$elem");
            w.Str(elem == null || elem == typeof(object) ? string.Empty : (elem.AssemblyQualifiedName ?? string.Empty));
            w.Key("$v");
            w.BeginArr();
            if (o is IEnumerable enumerable)
            {
                if (tag == "$stack")
                {
                    var stackItems = new List<object?>();
                    foreach (object? item in enumerable)
                    {
                        stackItems.Add(item);
                    }

                    for (int i = stackItems.Count - 1; i >= 0; i--)
                    {
                        WriteValue(w, stackItems[i], elem);
                    }
                }
                else
                {
                    foreach (object? item in enumerable)
                    {
                        WriteValue(w, item, elem);
                    }
                }
            }

            w.EndArr();
            w.EndObj();
        }

        private static void WriteDictionary(JsonOut w, object o, Type keyType, Type valType)
        {
            bool stringKey = keyType == typeof(string);
            if (stringKey)
            {
                w.BeginObj();
            }
            else
            {
                w.BeginArr();
            }

            foreach ((object? key, object? val) in EnumerateDictionary(o))
            {
                if (stringKey)
                {
                    w.Key(Convert.ToString(key, CultureInfo.InvariantCulture) ?? string.Empty);
                    WriteValue(w, val, valType);
                }
                else
                {
                    w.BeginArr();
                    WriteValue(w, key, keyType);
                    WriteValue(w, val, valType);
                    w.EndArr();
                }
            }

            if (stringKey)
            {
                w.EndObj();
            }
            else
            {
                w.EndArr();
            }
        }

        private static void WriteTaggedDictionary(JsonOut w, object o, Type keyType, Type valType)
        {
            w.BeginObj();
            w.Key("$type");
            w.Str("$dict");
            w.Key("$k");
            w.Str(keyType == typeof(object) ? string.Empty : (keyType.AssemblyQualifiedName ?? string.Empty));
            w.Key("$va");
            w.Str(valType == typeof(object) ? string.Empty : (valType.AssemblyQualifiedName ?? string.Empty));
            w.Key("$v");
            w.BeginArr();
            foreach ((object? key, object? val) in EnumerateDictionary(o))
            {
                w.BeginArr();
                WriteValue(w, key, keyType);
                WriteValue(w, val, valType);
                w.EndArr();
            }

            w.EndArr();
            w.EndObj();
        }

        private static IEnumerable<(object? Key, object? Value)> EnumerateDictionary(object o)
        {
            if (o is IDictionary nd)
            {
                foreach (DictionaryEntry e in nd)
                {
                    yield return (e.Key, e.Value);
                }

                yield break;
            }

            if (o is IEnumerable enumerable)
            {
                foreach (object? item in enumerable)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    Type it = item.GetType();
                    PropertyInfo? kp = it.GetProperty("Key", BindingFlags.Public | BindingFlags.Instance);
                    PropertyInfo? vp = it.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
                    if (kp != null && vp != null)
                    {
                        yield return (kp.GetValue(item), vp.GetValue(item));
                    }
                    else if (item is IEnumerable batch && !(item is string))
                    {
                        // NetDictionary-family enumerators yield serializableDictionary batches of entries.
                        foreach (object? nested in batch)
                        {
                            if (nested == null) continue;
                            Type nt = nested.GetType();
                            PropertyInfo? nkp = nt.GetProperty("Key", BindingFlags.Public | BindingFlags.Instance);
                            PropertyInfo? nvp = nt.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
                            if (nkp != null && nvp != null)
                            {
                                yield return (nkp.GetValue(nested), nvp.GetValue(nested));
                            }
                        }
                    }
                }
            }
        }

        private static void WriteUnplannedObject(JsonOut w, object o, Type t)
        {
            RuntimeTypeInfo info = GetRuntimeTypeInfo(t);
            w.BeginObj();
            w.Key("$type");
            w.Str(t.FullName ?? t.Name);
            foreach (RuntimeMember rm in info.Members)
            {
                if (rm.ShouldSerialize != null && !InvokeShouldSerialize(o, rm.Member.DeclaringType, rm.ShouldSerialize))
                {
                    continue;
                }

                object? value = GetMemberValue(o, rm.Member);
                w.Key(rm.Member.Name);
                WriteValue(w, value, rm.Type);
            }

            w.EndObj();
        }

        // --- value reader ---------------------------------------------------------------------------------

        private static object? ReadValue(JsonIn r, Type? declaredType)
        {
            if (r.TryNull())
            {
                return null;
            }

            if (declaredType == typeof(object))
            {
                declaredType = null;
            }

            if (declaredType != null)
            {
                Type? nullable = Nullable.GetUnderlyingType(declaredType);
                if (nullable != null)
                {
                    declaredType = nullable;
                }

                if (IsWrapperType(declaredType))
                {
                    return ReadWrapper(r, declaredType);
                }

                if (declaredType.IsEnum || IsDeclaredScalarType(declaredType))
                {
                    return ReadScalarValue(r, declaredType);
                }

                if (TryGetDictionaryTypes(declaredType, out Type? dictKey, out Type? dictVal))
                {
                    return ReadDictionary(r, declaredType, dictKey!, dictVal!);
                }
            }

            char k = r.PeekKind();
            if (k == '"')
            {
                return r.ReadString();
            }

            if (k == 't' || k == 'f')
            {
                return r.ReadBool();
            }

            if (k == '[')
            {
                return ReadArrayOrCollection(r, declaredType);
            }

            if (k == '{')
            {
                return ReadObject(r, declaredType);
            }

            if (declaredType == null)
            {
                return r.ReadDynamicNumber();
            }

            return ReadScalarValue(r, declaredType);
        }

        private static object? ReadScalarValue(JsonIn r, Type t)
        {
            if (t.IsEnum)
            {
                Type u = Enum.GetUnderlyingType(t);
                bool unsigned = u == typeof(ulong) || u == typeof(uint) || u == typeof(ushort) || u == typeof(byte);
                object raw = unsigned ? (object)r.ReadUInt64() : r.ReadInt64();
                return Enum.ToObject(t, raw);
            }

            if (t == typeof(string)) { return r.ReadString(); }
            if (t == typeof(bool)) { return r.ReadBool(); }
            if (t == typeof(char))
            {
                if (r.PeekKind() == '"')
                {
                    string? s = r.ReadString();
                    return s != null && s.Length > 0 ? s[0] : '\0';
                }

                return (char)r.ReadInt64();
            }

            if (t == typeof(decimal))
            {
                if (r.PeekKind() == '"')
                {
                    return decimal.Parse(r.ReadString() ?? "0", NumberStyles.Number, CultureInfo.InvariantCulture);
                }

                return (decimal)r.ReadDouble();
            }

            if (t == typeof(Guid)) { return r.ReadGuid(); }
            if (t == typeof(DateTime))
            {
                return DateTime.Parse(r.ReadString() ?? DateTime.MinValue.ToString("O", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            }

            if (t == typeof(TimeSpan))
            {
                return TimeSpan.Parse(r.ReadString() ?? "00:00:00", CultureInfo.InvariantCulture);
            }

            if (t == typeof(DateTimeOffset))
            {
                string? s = r.ReadString();
                return string.IsNullOrEmpty(s) ? default(DateTimeOffset) : DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            }

            if (t == typeof(DateOnly))
            {
                string? s = r.ReadString();
                return string.IsNullOrEmpty(s) ? default(DateOnly) : DateOnly.Parse(s, CultureInfo.InvariantCulture);
            }

            if (t == typeof(TimeOnly))
            {
                string? s = r.ReadString();
                return string.IsNullOrEmpty(s) ? default(TimeOnly) : TimeOnly.Parse(s, CultureInfo.InvariantCulture);
            }

            if (t == typeof(Half)) { return (Half)r.ReadSingle(); }
            if (t == typeof(Int128)) { return Int128.Parse(r.ReadString() ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture); }
            if (t == typeof(UInt128)) { return UInt128.Parse(r.ReadString() ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture); }

            if (t == typeof(float)) { return r.ReadSingle(); }
            if (t == typeof(double)) { return r.ReadDouble(); }
            if (t == typeof(int)) { return (int)r.ReadInt64(); }
            if (t == typeof(long)) { return r.ReadInt64(); }
            if (t == typeof(short)) { return (short)r.ReadInt64(); }
            if (t == typeof(sbyte)) { return (sbyte)r.ReadInt64(); }
            if (t == typeof(uint)) { return (uint)r.ReadUInt64(); }
            if (t == typeof(ulong)) { return r.ReadUInt64(); }
            if (t == typeof(ushort)) { return (ushort)r.ReadUInt64(); }
            if (t == typeof(byte)) { return (byte)r.ReadUInt64(); }
            throw new SaveJsonFormatException("Unsupported scalar type '" + (t.FullName ?? t.Name) + "'.");
        }

        private static object? ReadTaggedScalarBody(JsonIn r, Type t)
        {
            object? value = null;
            string? key;
            while ((key = r.NextKey()) != null)
            {
                if (key == "$v")
                {
                    value = ReadValue(r, t);
                }
                else
                {
                    r.SkipValue();
                }
            }

            return value;
        }

        private static object? ReadObject(JsonIn r, Type? declaredType)
        {
            int hash = r.BeginTypedObj();
            if (hash == JsonIn.TypeNull)
            {
                return null;
            }

            string? typeName = r.LastTypeName();
            if (typeName != null)
            {
                if (IsCollectionTag(typeName))
                {
                    return ReadDynamicList(r, typeName, declaredType);
                }

                if (typeName == "$dict")
                {
                    return ReadDynamicDictionary(r);
                }

                if (typeName == "$wrap")
                {
                    return ReadDynamicWrapper(r);
                }

                SaveJsonTypePlan? wirePlan = FindPlan(typeName, null);
                if (wirePlan != null)
                {
                    Type? pt = wirePlan.ResolveType();
                    if (pt != null && TryReadTyped != null && TryReadTyped(r, pt, out object? ptyped))
                    {
                        return ptyped;
                    }

                    return ReadPlanBody(r, wirePlan);
                }

                Type? resolved = ResolveWireType(typeName, declaredType);
                if (resolved != null)
                {
                    if (IsForbiddenDynamicType(resolved))
                    {
                        // Arbitrary runtime types (abstract/interface/Type/MemberInfo/Delegate/Thread) must not be
                        // instantiated from save data; preserve raw in an object slot, drop in a typed slot.
                        if (declaredType == null)
                        {
                            return new SaveJsonRaw(r.CaptureRawObject());
                        }

                        r.SkipObjectBody();
                        r.LastDropped = true;
                        return null;
                    }

                    if (declaredType != null)
                    {
                        Type? target = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
                        if (!target.IsAssignableFrom(resolved))
                        {
                            r.SkipObjectBody();
                            r.LastDropped = true;
                            return null;
                        }
                    }

                    if (resolved.IsEnum || IsDeclaredScalarType(resolved))
                    {
                        return ReadTaggedScalarBody(r, resolved);
                    }

                    if (TryReadTyped != null && TryReadTyped(r, resolved, out object? typed))
                    {
                        return typed;
                    }

                    SaveJsonTypePlan? plan = FindPlan(typeName, resolved);
                    if (plan != null)
                    {
                        return ReadPlanBody(r, plan);
                    }

                    return ReadUnplannedObjectBody(r, resolved);
                }

                if (declaredType == null)
                {
                    // Unknown type (e.g. a removed mod): preserve the raw JSON instead of silently returning null.
                    return new SaveJsonRaw(r.CaptureRawObject());
                }

                // Typed slot: skip an object of an unknown (removed) type; collection readers drop it (LastDropped).
                r.SkipObjectBody();
                r.LastDropped = true;
                return null;
            }

            // Object without a $type member.
            if (declaredType != null)
            {
                Type? nullable = Nullable.GetUnderlyingType(declaredType);
                Type dt = nullable ?? declaredType;
                if (dt.IsEnum || IsDeclaredScalarType(dt))
                {
                    return ReadScalarValue(r, dt);
                }

                if (TryReadTyped != null && TryReadTyped(r, dt, out object? typed))
                {
                    return typed;
                }

                SaveJsonTypePlan? plan = FindPlan(null, dt);
                if (plan != null)
                {
                    return ReadPlanBody(r, plan);
                }

                return ReadUnplannedObjectBody(r, dt);
            }

            return new SaveJsonRaw(r.CaptureRawObject());
        }

        private static object? ReadPlanBody(JsonIn r, SaveJsonTypePlan plan)
        {
            Type? type = plan.ResolveType();
            if (type == null)
            {
                return new SaveJsonRaw(r.CaptureRawObject());
            }

            object instance = CreateInstance(type);
            string? key;
            while ((key = r.NextKey()) != null)
            {
                SaveJsonMemberSpec? ms = plan.FindMember(key);
                if (ms == null)
                {
                    r.SkipValue();
                    continue;
                }

                Type? declared = ms.DeclaredType?.Resolve();
                MemberInfo mi = ResolveMember(ms.DeclaringType.Resolve() ?? type, ms.Name, ms.IsField);
                ReadMemberTolerant(r, instance, mi, ms.Name, declared);
            }

            return instance;
        }

        private static object? ReadUnplannedObjectBody(JsonIn r, Type type)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
            {
                return ReadKeyValuePairBody(r, type);
            }

            RuntimeTypeInfo info = GetRuntimeTypeInfo(type);
            object instance = CreateInstance(type);
            string? key;
            while ((key = r.NextKey()) != null)
            {
                if (!info.ByName.TryGetValue(key, out RuntimeMember? rm))
                {
                    r.SkipValue();
                    continue;
                }

                ReadMemberTolerant(r, instance, rm.Member, rm.Member.Name, rm.Type);
            }

            return instance;
        }

        private static object ReadKeyValuePairBody(JsonIn r, Type type)
        {
            // KeyValuePair<TKey,TValue> is immutable (get-only properties without settable backing fields): read
            // Key/Value and construct it through its public constructor instead of the generic property setter path.
            Type[] args = type.GetGenericArguments();
            object? key = null;
            object? value = null;
            string? member;
            while ((member = r.NextKey()) != null)
            {
                int index = member == "Key" ? 0 : member == "Value" ? 1 : -1;
                if (index < 0)
                {
                    r.SkipValue();
                    continue;
                }

                JsonIn.Mark mark = r.Save();
                try
                {
                    object? read = ReadValue(r, args[index]);
                    if (index == 0) key = read;
                    else value = read;
                }
                catch (Exception ex) when (JsonIn.IsRecoverableValueError(ex))
                {
                    r.Restore(mark);
                    r.SkipValue();
                }
            }

            if (key == null && args[0].IsValueType && Nullable.GetUnderlyingType(args[0]) == null) key = Activator.CreateInstance(args[0]);
            if (value == null && args[1].IsValueType && Nullable.GetUnderlyingType(args[1]) == null) value = Activator.CreateInstance(args[1]);
            return Activator.CreateInstance(type, key, value)!;
        }

        private static Type MemberType(MemberInfo mi) => mi is FieldInfo fi ? fi.FieldType : ((PropertyInfo)mi).PropertyType;

        /// <summary>
        /// Reads one member value and assigns it; a single incompatible value (wrong JSON kind, unparsable scalar,
        /// unknown enum name, null for a non-nullable value member) is rewound/skipped and leaves the member default.
        /// </summary>
        private static void ReadMemberTolerant(JsonIn r, object instance, MemberInfo mi, string name, Type? declared)
        {
            JsonIn.Mark mark = r.Save();
            r.LastDropped = false;
            try
            {
                object? value = ReadValue(r, declared);
                if (value is SaveJsonRaw && MemberType(mi) != typeof(object))
                {
                    // Unknown $type in a typed slot: drop the value and keep the member default.
                    r.Restore(mark);
                    r.SkipValue();
                    return;
                }

                Type mt = MemberType(mi);
                if (value == null && mt.IsValueType && Nullable.GetUnderlyingType(mt) == null)
                {
                    return;
                }

                SetMemberValue(instance, mi, name, value);
            }
            catch (Exception ex) when (JsonIn.IsRecoverableValueError(ex))
            {
                r.Restore(mark);
                r.SkipValue();
            }
        }

        private static object? ReadWrapper(JsonIn r, Type wrapperType)
        {
            Type? innerType = GetWrapperValueType(wrapperType);
            object? inner = ReadValue(r, innerType);
            object box = CreateInstance(wrapperType);
            SetWrapperValue(box, wrapperType, inner);
            return box;
        }

        private static object? ReadDynamicWrapper(JsonIn r)
        {
            string? typeName = null;
            Type? wrapperType = null;
            bool invalidWrapper = false;
            object? value = null;
            string? key;
            while ((key = r.NextKey()) != null)
            {
                if (key == "$t")
                {
                    typeName = r.ReadString();
                    wrapperType = ResolveAqn(typeName);
                    if (wrapperType != null && !IsWrapperType(wrapperType))
                    {
                        // $wrap may only target real wrapper types, never arbitrary loaded types.
                        invalidWrapper = true;
                        wrapperType = null;
                    }
                }
                else if (key == "$v")
                {
                    Type? inner = wrapperType != null ? GetWrapperValueType(wrapperType) : null;
                    value = ReadValue(r, inner);
                }
                else
                {
                    r.SkipValue();
                }
            }

            if (invalidWrapper)
            {
                throw new SaveJsonFormatException("$wrap target '" + typeName + "' is not a supported wrapper type.");
            }

            if (wrapperType == null)
            {
                return value;
            }

            object box = CreateInstance(wrapperType);
            SetWrapperValue(box, wrapperType, value);
            return box;
        }

        private static object? ReadDynamicList(JsonIn r, string tag, Type? declaredType)
        {
            Type? elemType = null;
            List<object?>? items = null;
            int rank = 0;
            int[]? dims = null;
            string? key;
            while ((key = r.NextKey()) != null)
            {
                if (key == "$elem")
                {
                    elemType = ResolveAqn(r.ReadString());
                }
                else if (key == "$rank")
                {
                    rank = (int)r.ReadInt64();
                }
                else if (key == "$dims")
                {
                    var dl = new List<int>();
                    if (r.BeginArr())
                    {
                        do
                        {
                            int len = (int)r.ReadInt64();
                            if (len < 0 || len > 1_000_000) throw new SaveJsonFormatException("Invalid array dimension.");
                            dl.Add(len);
                        }
                        while (r.NextItem());
                    }

                    dims = dl.ToArray();
                }
                else if (key == "$v")
                {
                    items = new List<object?>();
                    if (r.BeginArr())
                    {
                        do
                        {
                            r.LastDropped = false;
                            object? item = ReadValue(r, elemType);
                            if (item != null || !r.LastDropped)
                            {
                                items.Add(item);
                            }
                        }
                        while (r.NextItem());
                    }
                }
                else
                {
                    r.SkipValue();
                }
            }

            items ??= new List<object?>();
            Type element = elemType ?? typeof(object);
            if (tag == "$array")
            {
                if (dims != null && dims.Length > 0)
                {
                    int rk = rank > 0 ? rank : dims.Length;
                    if (rk != dims.Length)
                    {
                        throw new SaveJsonFormatException("Invalid array rank/dimensions.");
                    }

                    Array md = Array.CreateInstance(element, dims);
                    int[] idx = new int[rk];
                    int count = Math.Min(items.Count, md.Length);
                    for (int i = 0; i < count; i++)
                    {
                        int rem = i;
                        for (int d = rk - 1; d >= 0; d--)
                        {
                            idx[d] = rem % dims[d];
                            rem /= dims[d];
                        }

                        md.SetValue(items[i], idx);
                    }

                    return md;
                }

                Array arr = Array.CreateInstance(element, items.Count);
                for (int i = 0; i < items.Count; i++)
                {
                    arr.SetValue(items[i], i);
                }

                return arr;
            }

            return CreateDynamicCollection(tag, element, items);
        }

        private static object CreateDynamicCollection(string tag, Type element, List<object?> items)
        {
            if (element == typeof(object))
            {
                switch (tag)
                {
                    case "$hashset": return FillCollection(new HashSet<object?>(), element, items);
                    case "$queue": return FillCollection(new Queue<object?>(), element, items);
                    case "$stack": return FillCollection(new Stack<object?>(), element, items);
                    case "$linkedlist": return FillCollection(new LinkedList<object?>(), element, items);
                    case "$sortedset": return FillCollection(new SortedSet<object?>(), element, items);
                    case "$collection": return FillCollection(new System.Collections.ObjectModel.Collection<object?>(), element, items);
                    case "$observable": return FillCollection(new System.Collections.ObjectModel.ObservableCollection<object?>(), element, items);
                    default: return new List<object?>(items);
                }
            }

            Type open = tag switch
            {
                "$hashset" => typeof(HashSet<>),
                "$queue" => typeof(Queue<>),
                "$stack" => typeof(Stack<>),
                "$linkedlist" => typeof(LinkedList<>),
                "$sortedset" => typeof(SortedSet<>),
                "$collection" => typeof(System.Collections.ObjectModel.Collection<>),
                "$observable" => typeof(System.Collections.ObjectModel.ObservableCollection<>),
                _ => typeof(List<>),
            };
            object target = CreateGenericInstance(open, element);
            return FillCollection(target, element, items);
        }

        private static object FillCollection(object target, Type element, List<object?> items)
        {
            if (target is IList list)
            {
                foreach (object? item in items)
                {
                    list.Add(item);
                }

                return target;
            }

            foreach (object? item in items)
            {
                AddToCollection(target, element, item);
            }

            return target;
        }

        private static object CreateGenericInstance(Type openDefinition, params Type[] arguments)
        {
            try
            {
                return Activator.CreateInstance(openDefinition.MakeGenericType(arguments))!;
            }
            catch (Exception ex) when (IsGenericConstructionFailure(ex))
            {
                // Full AOT may not have the closed instantiation compiled: fail as a load error (member readers
                // rewind/skip it) instead of leaking an ExecutionEngineException past the save codec.
                throw new SaveJsonFormatException("Cannot construct '" + openDefinition.Name + "' for dynamic element types: " + ex.Message);
            }
        }

        private static bool IsGenericConstructionFailure(Exception ex) =>
            ex is NotSupportedException or TypeLoadException or ArgumentException or MemberAccessException
            || ex.GetType().FullName == "System.ExecutionEngineException";

        private static object? ReadDynamicDictionary(JsonIn r)
        {
            Type keyType = typeof(object);
            Type valType = typeof(object);
            List<(object? Key, object? Value)>? entries = null;
            string? key;
            while ((key = r.NextKey()) != null)
            {
                if (key == "$k")
                {
                    keyType = ResolveAqn(r.ReadString()) ?? typeof(object);
                }
                else if (key == "$va")
                {
                    valType = ResolveAqn(r.ReadString()) ?? typeof(object);
                }
                else if (key == "$v")
                {
                    entries = new List<(object?, object?)>();
                    if (r.BeginArr())
                    {
                        do
                        {
                            r.BeginArr();
                            object? k = ReadValue(r, keyType);
                            r.NextItem();
                            object? v = ReadValue(r, valType);
                            r.EndArr();
                            entries.Add((k, v));
                        }
                        while (r.NextItem());
                    }
                }
                else
                {
                    r.SkipValue();
                }
            }

            if (keyType == typeof(object) && valType == typeof(object))
            {
                var loose = new Dictionary<object, object?>();
                if (entries != null)
                {
                    foreach ((object? k, object? v) in entries)
                    {
                        if (k != null) loose[k] = v;
                    }
                }

                return loose;
            }

            object dict = CreateGenericInstance(typeof(Dictionary<,>), keyType, valType);
            if (entries != null)
            {
                foreach ((object? k, object? v) in entries)
                {
                    if (k != null) AddToDictionary(dict, keyType, k, v);
                }
            }

            return dict;
        }

        private static object? ReadDictionary(JsonIn r, Type declaredType, Type keyType, Type valType)
        {
            bool stringKey = keyType == typeof(string);
            object dict;
            try
            {
                dict = CreateInstance(declaredType);
            }
            catch
            {
                dict = CreateGenericInstance(typeof(Dictionary<,>), keyType, valType);
            }

            if (stringKey)
            {
                if (r.PeekKind() == '{' && r.TryBeginObj())
                {
                    string? key;
                    while ((key = r.NextKey()) != null)
                    {
                        object? val = ReadValue(r, valType);
                        AddToDictionary(dict, keyType, key, val);
                    }
                }
                else
                {
                    r.SkipValue();
                }

                return dict;
            }

            if (r.PeekKind() == '[' && r.BeginArr())
            {
                do
                {
                    r.BeginArr();
                    object? key = ReadValue(r, keyType);
                    r.NextItem();
                    object? val = ReadValue(r, valType);
                    r.EndArr();
                    AddToDictionary(dict, keyType, key, val);
                }
                while (r.NextItem());
            }
            else
            {
                r.SkipValue();
            }

            return dict;
        }

        private static object? ReadArrayOrCollection(JsonIn r, Type? declaredType)
        {
            Type? elemType = null;
            bool isArray = false;
            if (declaredType != null)
            {
                if (declaredType.IsArray)
                {
                    elemType = declaredType.GetElementType();
                    isArray = true;
                }
                else
                {
                    elemType = GetCollectionElementType(declaredType);
                }
            }

            if (declaredType == null || declaredType == typeof(object))
            {
                var loose = new List<object?>();
                if (r.BeginArr())
                {
                    do
                    {
                        r.LastDropped = false;
                        object? item = ReadValue(r, null);
                        if (item != null || !r.LastDropped)
                        {
                            loose.Add(item);
                        }
                    }
                    while (r.NextItem());
                }

                return loose;
            }

            if (isArray && declaredType != null)
            {
                if (declaredType.GetArrayRank() != 1)
                {
                    throw new SaveJsonFormatException("Multi-dimensional arrays are not supported: '" + declaredType.FullName + "'.");
                }

                Type e = elemType ?? typeof(object);
                var items = new List<object?>();
                if (r.BeginArr())
                {
                    do
                    {
                        r.LastDropped = false;
                        object? item = ReadValue(r, e);
                        if (item != null || !r.LastDropped)
                        {
                            items.Add(item);
                        }
                    }
                    while (r.NextItem());
                }

                Array arr = Array.CreateInstance(e, items.Count);
                for (int i = 0; i < items.Count; i++)
                {
                    arr.SetValue(items[i], i);
                }

                return arr;
            }

            Type elementType = elemType ?? typeof(object);
            object target;
            try
            {
                target = CreateInstance(declaredType!);
            }
            catch
            {
                Type? declaredDef = declaredType!.IsGenericType ? declaredType.GetGenericTypeDefinition() : null;
                target = declaredDef == typeof(ISet<>)
                    ? CreateGenericInstance(typeof(HashSet<>), elementType)
                    : CreateGenericInstance(typeof(List<>), elementType);
            }

            if (r.BeginArr())
            {
                do
                {
                    r.LastDropped = false;
                    object? item = ReadValue(r, elementType);
                    if (item == null && r.LastDropped)
                    {
                        continue;
                    }

                    AddToCollection(target, elementType, item);
                }
                while (r.NextItem());
            }

            return target;
        }

        // --- member helpers -------------------------------------------------------------------------------

        private static bool IsDeclaredScalarType(Type t) =>
            t == typeof(string) || t == typeof(bool) || t == typeof(char) || t == typeof(decimal) || t == typeof(Guid)
            || t == typeof(DateTime) || t == typeof(TimeSpan)
            || t == typeof(DateTimeOffset) || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(Half)
            || t == typeof(Int128) || t == typeof(UInt128)
            || t == typeof(sbyte) || t == typeof(byte) || t == typeof(short) || t == typeof(ushort) || t == typeof(int)
            || t == typeof(uint) || t == typeof(long) || t == typeof(ulong) || t == typeof(float) || t == typeof(double);

        private static bool IsWrapperType(Type t)
        {
            if (t.IsPrimitive || t.IsEnum || t == typeof(string) || t.IsArray)
            {
                return false;
            }

            for (Type? cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                string? fn = cur.FullName;
                if (fn == null)
                {
                    continue;
                }

                if (fn.StartsWith("Netcode.NetRefBase`", StringComparison.Ordinal)
                    || fn.StartsWith("Netcode.NetField`", StringComparison.Ordinal)
                    || fn.StartsWith("Netcode.NetFieldBase`", StringComparison.Ordinal)
                    || fn.StartsWith("Netcode.NetExtendableRef`", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            // Game "collection-like facades" the typed generator emits as ScalarWrapper: IEnumerable<T> without
            // ICollection<T>/Add(T), carrying a public Value member (e.g. serialization facades).
            if (typeof(IEnumerable).IsAssignableFrom(t) && !typeof(ICollection).IsAssignableFrom(t))
            {
                bool hasCollectionInterface = false;
                foreach (Type i in t.GetInterfaces())
                {
                    if (i.IsGenericType)
                    {
                        Type def = i.GetGenericTypeDefinition();
                        if (def == typeof(ICollection<>) || def == typeof(IList<>) || def == typeof(IDictionary<,>))
                        {
                            hasCollectionInterface = true;
                            break;
                        }
                    }
                }

                if (!hasCollectionInterface && !ImplementsAdd(t))
                {
                    return t.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance) != null
                        && t.FullName != null
                        && (t.FullName.StartsWith("Netcode.", StringComparison.Ordinal) || t.FullName.StartsWith("StardewValley.", StringComparison.Ordinal));
                }
            }

            return false;
        }

        private static bool ImplementsAdd(Type t)
        {
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (m.Name == "Add" && m.GetParameters().Length == 1)
                {
                    return true;
                }
            }

            return false;
        }

        private static PropertyInfo? FindValueProperty(Type t)
        {
            for (Type? cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                PropertyInfo? p = cur.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null)
                {
                    return p;
                }
            }

            return t.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
        }

        private static object? GetWrapperValue(object o)
        {
            PropertyInfo? p = FindValueProperty(o.GetType());
            if (p != null)
            {
                return p.GetValue(o);
            }

            FieldInfo? f = o.GetType().GetField("Value", BindingFlags.Public | BindingFlags.Instance);
            return f?.GetValue(o);
        }

        private static Type? GetWrapperValueType(Type t)
        {
            PropertyInfo? p = FindValueProperty(t);
            if (p != null)
            {
                return p.PropertyType;
            }

            FieldInfo? f = t.GetField("Value", BindingFlags.Public | BindingFlags.Instance);
            return f?.FieldType;
        }

        private static void SetWrapperValue(object box, Type wrapperType, object? value)
        {
            PropertyInfo? p = FindValueProperty(wrapperType);
            if (p != null && p.SetMethod != null)
            {
                try { p.SetValue(box, value); return; } catch { /* fall through to backing field */ }
            }

            for (Type? cur = wrapperType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                FieldInfo? f = cur.GetField("<Value>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    ?? cur.GetField("Value", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (f != null)
                {
                    f.SetValue(box, value);
                    return;
                }
            }

            if (p != null)
            {
                p.SetValue(box, value);
            }
        }

        private static bool TryGetDictionaryTypes(Type t, out Type? keyType, out Type? valType)
        {
            keyType = null;
            valType = null;
            if (t == typeof(string) || t.IsArray)
            {
                return false;
            }

            Type? found = null;
            if (t.IsInterface && t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IDictionary<,>))
            {
                found = t;
            }

            if (found == null)
            {
                foreach (Type i in t.GetInterfaces())
                {
                    if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>))
                    {
                        found = i;
                        break;
                    }
                }
            }

            if (found != null)
            {
                Type[] args = found.GetGenericArguments();
                keyType = args[0];
                valType = args[1];
                return true;
            }

            if (typeof(IDictionary).IsAssignableFrom(t))
            {
                keyType = typeof(object);
                valType = typeof(object);
                return true;
            }

            // Stardew NetDictionary-family / custom dictionaries: public single-parameter indexer + KeyValuePair enumeration.
            PropertyInfo? indexer = FindIndexer(t);
            if (indexer != null && indexer.GetMethod != null)
            {
                ParameterInfo[] ip = indexer.GetIndexParameters();
                string? typeName = t.FullName;
                bool looksLikeDictionary = (typeName != null && typeName.Contains("Dictionary", StringComparison.Ordinal)) || HasKeyValuePairInterface(t);
                if (ip.Length == 1 && looksLikeDictionary)
                {
                    keyType = ip[0].ParameterType;
                    valType = indexer.PropertyType;
                    return true;
                }
            }

            return false;
        }

        private static bool HasKeyValuePairInterface(Type t)
        {
            foreach (Type i in t.GetInterfaces())
            {
                if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                {
                    Type arg = i.GetGenericArguments()[0];
                    if (arg.IsGenericType && arg.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static PropertyInfo? FindIndexer(Type t)
        {
            lock (Sync)
            {
                if (IndexerCache.TryGetValue(t, out PropertyInfo? cached))
                {
                    return cached;
                }
            }

            PropertyInfo? found = null;
            for (Type? cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                foreach (PropertyInfo p in cur.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (p.GetIndexParameters().Length == 1 && p.GetMethod != null)
                    {
                        found = p;
                        break;
                    }
                }

                if (found != null)
                {
                    break;
                }
            }

            lock (Sync)
            {
                IndexerCache[t] = found;
            }

            return found;
        }

        private static Type? GetCollectionElementType(Type t)
        {
            if (t == typeof(string) || t.IsArray)
            {
                return null;
            }

            lock (Sync)
            {
                if (CollectionElementCache.TryGetValue(t, out Type? cached))
                {
                    return cached;
                }
            }

            Type? elem = null;
            if (t.IsInterface && t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                elem = t.GetGenericArguments()[0];
            }

            if (elem == null)
            {
                foreach (Type i in t.GetInterfaces())
                {
                    if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>))
                    {
                        elem = i.GetGenericArguments()[0];
                        break;
                    }
                }
            }

            if (elem == null)
            {
                foreach (Type i in t.GetInterfaces())
                {
                    if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    {
                        elem = i.GetGenericArguments()[0];
                        break;
                    }
                }
            }

            lock (Sync)
            {
                CollectionElementCache[t] = elem;
            }

            return elem;
        }

        private static void AddToCollection(object target, Type elemType, object? item)
        {
            if (target is IList list)
            {
                list.Add(item);
                return;
            }

            MethodInfo? add = FindAddMethod(target.GetType(), elemType);
            if (add == null)
            {
                throw new SaveJsonFormatException("Collection type '" + target.GetType().FullName + "' has no usable Add method.");
            }

            add.Invoke(target, new[] { item });
        }

        private static MethodInfo? FindAddMethod(Type t, Type elemType)
        {
            string key = elemType.AssemblyQualifiedName ?? elemType.FullName ?? elemType.Name;
            lock (Sync)
            {
                if (!AddMethodCache.TryGetValue(t, out Dictionary<string, MethodInfo>? map))
                {
                    map = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);
                    AddMethodCache[t] = map;
                }

                if (map.TryGetValue(key, out MethodInfo? cached))
                {
                    return cached;
                }

                MethodInfo? found = null;
                foreach (Type i in t.GetInterfaces())
                {
                    if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>)
                        && i.GetGenericArguments()[0] == elemType)
                    {
                        found = i.GetMethod("Add");
                        break;
                    }
                }

                if (found == null)
                {
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (m.GetParameters().Length != 1) continue;
                        if (m.Name is not ("Add" or "Enqueue" or "Push" or "AddLast")) continue;
                        if (!m.GetParameters()[0].ParameterType.IsAssignableFrom(elemType)) continue;
                        found = m;
                        break;
                    }
                }

                if (found != null)
                {
                    map[key] = found;
                }

                return found;
            }
        }

        private static void AddToDictionary(object dict, Type keyType, object? key, object? value)
        {
            if (dict is IDictionary nd)
            {
                nd[key!] = value;
                return;
            }

            PropertyInfo? indexer = FindIndexer(dict.GetType());
            if (indexer != null && indexer.SetMethod != null)
            {
                indexer.SetValue(dict, value, new[] { key });
                return;
            }

            MethodInfo? add = FindAddMethod(dict.GetType(), keyType);
            if (add != null)
            {
                add.Invoke(dict, new[] { key, value });
                return;
            }

            throw new SaveJsonFormatException("Dictionary type '" + dict.GetType().FullName + "' has no usable indexer or Add method.");
        }

        private static object CreateInstance(Type t)
        {
            if (IsForbiddenDynamicType(t))
            {
                throw new SaveJsonFormatException("Cannot instantiate type '" + (t.FullName ?? t.Name) + "'.");
            }

            if (t.IsValueType)
            {
                return Activator.CreateInstance(t)!;
            }

            ConstructorInfo? ctor = t.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (ctor != null)
            {
                try
                {
                    return ctor.Invoke(null);
                }
                catch (Exception ex) when (!IsTypeInitializationFailure(ex))
                {
                    // fall back to an uninitialized instance (custom ctor side effects unavailable under AOT)
                }
            }

            return RuntimeHelpers.GetUninitializedObject(t);
        }

        private static bool IsForbiddenDynamicType(Type t)
        {
            if (t.IsAbstract || t.IsInterface || t.IsGenericTypeDefinition || t.ContainsGenericParameters || t.IsPointer || t.IsByRef)
            {
                return true;
            }

            if (typeof(Delegate).IsAssignableFrom(t) || typeof(Type).IsAssignableFrom(t) || typeof(MemberInfo).IsAssignableFrom(t))
            {
                return true;
            }

            return typeof(System.Threading.Thread).IsAssignableFrom(t) || t == typeof(IntPtr) || t == typeof(UIntPtr);
        }

        /// <summary>
        /// Reads the body of a typed-slot object whose <c>$type</c> was not handled by the generated dispatch (unknown
        /// derived runtime type / closed generic instance / removed mod). Uses the generated wire resolver, plan
        /// registry and exact-type typed hook, never the generic GetTypes() scan.
        /// </summary>
        public static object? ReadDynamicObjectBody(JsonIn r, Type? expectedBase)
        {
            string? typeName = r.LastTypeName();
            object? value;
            if (typeName == null)
            {
                value = ReadObjectAfterType(r, expectedBase);
            }
            else
            {
                SaveJsonTypePlan? plan = FindPlan(typeName, null);
                if (plan != null)
                {
                    Type? pt = plan.ResolveType();
                    if (pt != null && TryReadTyped != null && TryReadTyped(r, pt, out object? ptyped))
                    {
                        value = ptyped;
                    }
                    else
                    {
                        value = ReadPlanBody(r, plan);
                    }
                }
                else
                {
                    Type? resolved = ResolveWireType(typeName, expectedBase);
                    if (resolved == null || IsForbiddenDynamicType(resolved))
                    {
                        r.SkipObjectBody();
                        return null;
                    }

                    if (TryReadTyped != null && TryReadTyped(r, resolved, out object? typed))
                    {
                        value = typed;
                    }
                    else
                    {
                        SaveJsonTypePlan? p2 = FindPlan(typeName, resolved);
                        if (p2 != null)
                        {
                            value = ReadPlanBody(r, p2);
                        }
                        else
                        {
                            value = ReadUnplannedObjectBody(r, resolved);
                        }
                    }
                }
            }

            if (value == null)
            {
                return null;
            }

            if (expectedBase != null && !expectedBase.IsAssignableFrom(value.GetType()))
            {
                return null;
            }

            return value;
        }

        private static object? ReadObjectAfterType(JsonIn r, Type? declaredType)
        {
            if (declaredType != null)
            {
                Type dt = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
                if (IsForbiddenDynamicType(dt))
                {
                    r.SkipObjectBody();
                    return null;
                }

                if (dt.IsEnum || IsDeclaredScalarType(dt))
                {
                    return ReadScalarValue(r, dt);
                }

                if (TryReadTyped != null && TryReadTyped(r, dt, out object? typed))
                {
                    return typed;
                }

                SaveJsonTypePlan? plan = FindPlan(null, dt);
                if (plan != null)
                {
                    return ReadPlanBody(r, plan);
                }

                return ReadUnplannedObjectBody(r, dt);
            }

            return new SaveJsonRaw(r.CaptureRawObject());
        }

        private static bool IsTypeInitializationFailure(Exception ex)
        {
            for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is TypeInitializationException or TypeLoadException)
                {
                    return true;
                }
            }

            return false;
        }

        private static MemberInfo ResolveMember(Type? declaredType, string name, bool isField)
        {
            if (declaredType == null)
            {
                throw new SaveJsonFormatException("Cannot resolve member '" + name + "': declaring type is unavailable.");
            }

            string key = (declaredType.FullName ?? declaredType.Name) + "|" + name + "|" + (isField ? "f" : "p");
            lock (Sync)
            {
                if (MemberCache.TryGetValue(key, out MemberInfo? cached) && cached != null)
                {
                    return cached;
                }
            }

            MemberInfo? found = null;
            for (Type? cur = declaredType; cur != null && cur != typeof(object) && found == null; cur = cur.BaseType)
            {
                if (isField)
                {
                    found = cur.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                }
                else
                {
                    found = cur.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                }
            }

            if (found == null)
            {
                throw new SaveJsonFormatException("Member '" + name + "' was not found on type '" + declaredType.FullName + "'.");
            }

            lock (Sync)
            {
                MemberCache[key] = found;
            }

            return found;
        }

        private static object? GetMemberValue(object o, MemberInfo mi)
        {
            if (mi is FieldInfo fi)
            {
                return fi.GetValue(o);
            }

            return ((PropertyInfo)mi).GetValue(o);
        }

        private static void SetMemberValue(object instance, MemberInfo mi, string name, object? value)
        {
            if (mi is FieldInfo fi)
            {
                try
                {
                    fi.SetValue(instance, value);
                    return;
                }
                catch (Exception ex)
                {
                    throw new SaveJsonFormatException("Could not set field '" + name + "': " + ex.Message);
                }
            }

            var pi = (PropertyInfo)mi;
            if (pi.SetMethod != null)
            {
                try
                {
                    pi.SetValue(instance, value);
                    return;
                }
                catch (Exception ex)
                {
                    throw new SaveJsonFormatException("Could not set property '" + name + "': " + ex.Message);
                }
            }

            // Get-only auto-property: set the compiler-generated backing field.
            FieldInfo? backing = FindBackingField(pi.DeclaringType, name);
            if (backing != null)
            {
                backing.SetValue(instance, value);
                return;
            }

            // Get-only collection property: fill the existing collection in place.
            object? existing = pi.GetValue(instance);
            if (existing != null && value is IEnumerable source && !(value is string))
            {
                if (existing is IList list && !list.IsReadOnly && !list.IsFixedSize)
                {
                    try { list.Clear(); } catch { /* fixed-size or custom list */ }
                    foreach (object? item in source)
                    {
                        list.Add(item);
                    }

                    return;
                }

                Type elem = GetCollectionElementType(existing.GetType()) ?? typeof(object);
                foreach (object? item in source)
                {
                    AddToCollection(existing, elem, item);
                }

                return;
            }

            // Get-only scalar without a backing field: nothing we can assign.
        }

        private static FieldInfo? FindBackingField(Type? declaringType, string propertyName)
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            string backingName = "<" + propertyName + ">k__BackingField";
            for (Type? cur = declaringType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                FieldInfo? f = cur.GetField(backingName, flags);
                if (f != null)
                {
                    return f;
                }
            }

            return null;
        }

        private static bool InvokeShouldSerialize(object o, Type? declaringType, string methodName)
        {
            if (declaringType == null)
            {
                return true;
            }

            for (Type? cur = declaringType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                MethodInfo? m = cur.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (m != null)
                {
                    object? result = m.Invoke(o, null);
                    return result is bool b && b;
                }
            }

            return true;
        }

        private static bool HasXmlIgnore(MemberInfo mi)
        {
            try
            {
                foreach (CustomAttributeData cad in mi.GetCustomAttributesData())
                {
                    if (cad.AttributeType.FullName == "System.Xml.Serialization.XmlIgnoreAttribute")
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // best effort
            }

            return false;
        }

        private static RuntimeTypeInfo GetRuntimeTypeInfo(Type type)
        {
            lock (Sync)
            {
                if (RuntimeMembers.TryGetValue(type, out RuntimeTypeInfo? cached))
                {
                    return cached;
                }
            }

            var chain = new List<Type>();
            for (Type? cur = type; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                chain.Add(cur);
            }

            chain.Reverse();
            var map = new Dictionary<string, RuntimeMember>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (Type level in chain)
            {
                foreach (FieldInfo f in level.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (f.IsStatic || f.IsLiteral || f.Name.Contains('<') || HasXmlIgnore(f))
                    {
                        continue;
                    }

                    AddRuntimeMember(map, order, new RuntimeMember
                    {
                        Member = f,
                        IsField = true,
                        Type = f.FieldType,
                        CanSet = !f.IsInitOnly,
                        ShouldSerialize = FindShouldSerializeMethod(type, f.Name),
                    });
                }

                foreach (PropertyInfo p in level.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    MethodInfo? get = p.GetGetMethod(false);
                    if (get == null || get.IsStatic || p.GetIndexParameters().Length != 0 || p.Name.Contains('<') || HasXmlIgnore(p))
                    {
                        continue;
                    }

                    if (p.PropertyType.FullName != null && p.PropertyType.FullName.StartsWith("System.Xml.Xml", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    AddRuntimeMember(map, order, new RuntimeMember
                    {
                        Member = p,
                        IsField = false,
                        Type = p.PropertyType,
                        CanSet = p.SetMethod != null,
                        ShouldSerialize = FindShouldSerializeMethod(type, p.Name),
                    });
                }
            }

            var members = new RuntimeMember[order.Count];
            for (int i = 0; i < order.Count; i++)
            {
                members[i] = map[order[i]];
            }

            var info = new RuntimeTypeInfo { Members = members, ByName = map };
            lock (Sync)
            {
                RuntimeMembers[type] = info;
            }

            return info;
        }

        private static void AddRuntimeMember(Dictionary<string, RuntimeMember> map, List<string> order, RuntimeMember rm)
        {
            if (!map.ContainsKey(rm.Member.Name))
            {
                order.Add(rm.Member.Name);
            }

            map[rm.Member.Name] = rm;
        }

        private static string? FindShouldSerializeMethod(Type type, string memberName)
        {
            string wanted = "ShouldSerialize" + memberName;
            for (Type? cur = type; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                MethodInfo? m = cur.GetMethod(wanted, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (m != null && m.ReturnType == typeof(bool))
                {
                    return wanted;
                }
            }

            return null;
        }
    }
}
