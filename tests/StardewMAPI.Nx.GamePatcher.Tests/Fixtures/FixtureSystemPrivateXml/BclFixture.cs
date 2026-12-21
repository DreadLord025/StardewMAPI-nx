using System.Reflection;

namespace System.Xml.Serialization
{
    /// <summary>Synthetic mirror of the MemberMapping fields used by ReflectionXmlSerializationWriter.WriteStructMethod and the reader tests.</summary>
    public sealed class MemberMapping
    {
        public string Name { get; set; } = string.Empty;

        public bool CheckShouldPersist { get; set; }

        public MethodInfo? CheckShouldPersistMethodInfo { get; set; }

        public MemberInfo? MemberInfo { get; set; }

        public TypeDesc TypeDesc { get; set; } = new TypeDesc();
    }

    /// <summary>Synthetic mirror of System.Xml.Serialization.TypeDesc (the Type property and the add-only property switch the reader reads).</summary>
    public sealed class TypeDesc
    {
        public Type Type { get; set; } = typeof(object);

        /// <summary>True for the reader's "read-only collection property resolved by Add" path (Stardew Farm.Animals shape).</summary>
        public bool AddPropertyLookup { get; set; }
    }

    /// <summary>Synthetic mirror of ReflectionXmlSerializationReader.CollectionMember (the parsed item list).</summary>
    public sealed class CollectionMember
    {
        public List<object?> List { get; } = new List<object?>();
    }

    /// <summary>Delegate shape of ReflectionXmlSerializationReaderHelper.SetMemberValueDelegate.</summary>
    public static class ReflectionXmlSerializationReaderHelper
    {
        public delegate void SetMemberValueDelegate(object o, object? value);
    }

    /// <summary>
    /// Synthetic mirror of the .NET 9 ReflectionXmlSerializationWriter.WriteStructMethod ShouldSerialize lookup:
    /// BindingFlags.Public | NonPublic | Instance | Static | DeclaredOnly (62) on the runtime type.
    /// </summary>
    public sealed class ReflectionXmlSerializationWriter
    {
        public static bool WriteStructMethod(object o, MemberMapping m)
        {
            bool shouldPersist = true;
            if (m.CheckShouldPersist)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                string methodInvoke = "ShouldSerialize" + m.Name;
                MethodInfo method = o.GetType().GetMethod(methodInvoke, flags)!;
                shouldPersist = (bool)method.Invoke(o, Array.Empty<object>())!;
            }

            return shouldPersist;
        }
    }

    /// <summary>
    /// Synthetic mirror of the .NET 9/10 ReflectionXmlSerializationReader methods that use dynamic reflection lookups:
    /// AddObjectsIntoTargetCollection (GetMethod("Add")), WriteLiteralStructMethod (GetMethod("Add") for get-only
    /// collection properties, and the collection materialization that assigns the member through its setter delegate).
    /// </summary>
    public sealed class ReflectionXmlSerializationReader
    {
        public sealed class Member
        {
            public MemberMapping Mapping = new MemberMapping();

            public CollectionMember Collection = new CollectionMember();
        }

        public static void AddObjectsIntoTargetCollection(object targetCollection, List<object?> sourceCollection, Type targetCollectionType)
        {
            MethodInfo? addMethod = targetCollectionType.GetMethod("Add");
            if (addMethod == null)
            {
                throw new InvalidOperationException("Internal error.");
            }

            object?[] arguments = new object?[1];
            foreach (object? item in sourceCollection)
            {
                arguments[0] = item;
                addMethod.Invoke(targetCollection, arguments);
            }
        }

        public static object? GetMemberValue(object o, MemberInfo memberInfo)
        {
            if (memberInfo is PropertyInfo property)
            {
                return property.GetValue(o);
            }

            if (memberInfo is FieldInfo field)
            {
                return field.GetValue(o);
            }

            throw new InvalidOperationException("Internal error.");
        }

        public static object ReflectionCreateObject(Type type)
        {
            if (type.IsArray)
            {
                return Array.CreateInstance(type.GetElementType()!, 1);
            }

            ConstructorInfo? constructor = type.IsValueType ? null : type.GetConstructor((BindingFlags)54, null, Type.EmptyTypes, null);
            if (constructor != null)
            {
                return constructor.Invoke(Array.Empty<object>());
            }

            return Activator.CreateInstance(type)!;
        }

        public static void SetCollectionObjectWithCollectionMember(ref object? collection, CollectionMember collectionMember, Type collectionType)
        {
            if (collectionType.IsArray)
            {
                Array array = Array.CreateInstance(collectionType.GetElementType()!, collectionMember.List.Count);
                for (int i = 0; i < collectionMember.List.Count; i++)
                {
                    array.SetValue(collectionMember.List[i], i);
                }

                collection = array;
                return;
            }

            if (collection == null)
            {
                collection = ReflectionCreateObject(collectionType);
            }

            AddObjectsIntoTargetCollection(collection, collectionMember.List, collectionType);
        }

        public static ReflectionXmlSerializationReaderHelper.SetMemberValueDelegate GetSetMemberValueDelegate(object o, string memberName)
        {
            MemberInfo memberInfo = o.GetType().GetMember(memberName)[0];
            if (memberInfo is PropertyInfo property)
            {
                MethodInfo? setMethod = property.SetMethod;
                if (setMethod is null || setMethod.IsPublic)
                {
                    return property.SetValue;
                }

                return property.SetValue;
            }

            if (memberInfo is FieldInfo field)
            {
                return field.SetValue;
            }

            throw new InvalidOperationException("Internal error.");
        }

        /// <summary>
        /// Minimal mirror of ReflectionXmlSerializationReader.WriteLiteralStructMethod: build the member map (including
        /// the read-only collection property lookup through Type.GetMethod("Add") when <paramref name="addPropertyLookup"/>
        /// selects that path), read one array-like member value into a CollectionMember, materialize the collection
        /// through SetCollectionObjectWithCollectionMember and assign the result through the member's setter delegate.
        /// </summary>
        public static void WriteLiteralStructMethod(object o, string memberName, object? item, bool addPropertyLookup = false)
        {
            Type runtimeType = o.GetType();
            MemberInfo memberInfo = runtimeType.GetMember(memberName)[0];
            Member member = new Member { Mapping = new MemberMapping { Name = memberName, MemberInfo = memberInfo } };
            member.Mapping.TypeDesc.Type = memberInfo is PropertyInfo declaredProperty ? declaredProperty.PropertyType : typeof(object);
            member.Mapping.TypeDesc.AddPropertyLookup = addPropertyLookup;
            if (member.Mapping.TypeDesc.AddPropertyLookup)
            {
                // Member-map setup for an "add-only" read-only collection property: mapping.TypeDesc.Type.GetMethod("Add").
                MethodInfo? addMethod = member.Mapping.TypeDesc.Type.GetMethod("Add");
                if (addMethod != null)
                {
                    addMethod.Invoke(GetMemberValue(o, memberInfo), new object?[] { item });
                }

                return;
            }

            member.Collection = new CollectionMember();
            member.Collection.List.Add(item);
            object? value = null;
            SetCollectionObjectWithCollectionMember(ref value, member.Collection, member.Mapping.TypeDesc.Type);
            ReflectionXmlSerializationReaderHelper.SetMemberValueDelegate setter = GetSetMemberValueDelegate(o, memberInfo.Name);
            setter(o, value);
        }

        /// <summary>References the reflection/collection methods the patch helpers use so the module contains their MethodRefs.</summary>
        public static string TouchReferences(List<object?> list, Type type, MethodInfo method, PropertyInfo property, ParameterInfo parameter, string left, string right)
        {
            int count = list.Count;
            object? first = list[0];
            MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance);
            bool assignable = typeof(object).IsAssignableFrom(type);
            string name = method.Name;
            ParameterInfo[] parameters = method.GetParameters();
            Type parameterType = parameter.ParameterType;
            bool unequal = left != right;
            Type? runtimeType = first?.GetType();
            bool valueType = type.IsValueType;
            bool isArray = type.IsArray;
            ConstructorInfo? defaultConstructor = type.GetConstructor((BindingFlags)54, null, Type.EmptyTypes, null);
            MethodInfo? setMethod = property.SetMethod;
            object? memberValue = GetMemberValue(new object(), method);
            return $"{count}:{methods.Length}:{assignable}:{name}:{parameters.Length}:{parameterType}:{unequal}:{runtimeType}:{valueType}:{isArray}:{defaultConstructor != null}:{setMethod != null}:{memberValue != null}";
        }
    }
}

namespace FixtureSystemPrivateXml
{
    /// <summary>Base type declaring the inherited public virtual ShouldSerializeValue method.</summary>
    public class SerializeBase
    {
        public virtual bool ShouldSerializeValue() => true;
    }

    /// <summary>Derived type that inherits ShouldSerializeValue without overriding it (Stardew Item shape).</summary>
    public sealed class SerializeDerived : SerializeBase
    {
    }

    /// <summary>Collection type with multiple public Add overloads (Stardew NetDictionary shape).</summary>
    public sealed class MultiAddCollection
    {
        public int IntAdds { get; private set; }

        public int StringAdds { get; private set; }

        public void Add(int value) => IntAdds++;

        public void Add(string value) => StringAdds++;
    }

    /// <summary>Item stored in the read-only collection fixtures.</summary>
    public sealed class CollectionEntry
    {
        public int Key { get; set; }

        public string Value { get; set; } = string.Empty;
    }

    /// <summary>Collection with a single public Add(CollectionEntry) and a default constructor (museumPieces shape).</summary>
    public sealed class SingleAddCollection
    {
        public List<CollectionEntry> Entries { get; } = new List<CollectionEntry>();

        public void Add(CollectionEntry entry) => Entries.Add(entry);
    }

    /// <summary>Array-like collection type without a parameterless constructor (Stardew OverlaidDictionary shape).</summary>
    public sealed class NoDefaultCtorCollection
    {
        private readonly List<CollectionEntry> _entries = new List<CollectionEntry>();

        public NoDefaultCtorCollection(object owner)
        {
            Owner = owner;
        }

        public object Owner { get; }

        public List<CollectionEntry> Entries => _entries;

        public void Add(CollectionEntry entry) => _entries.Add(entry);

        public void Add(int key, string value) => _entries.Add(new CollectionEntry { Key = key, Value = value });
    }

    /// <summary>Owner with a get-only property of a type that has overloaded Add methods (Stardew Farm.Animals shape).</summary>
    public sealed class AddOnlyOwner
    {
        public AddOnlyOwner()
        {
            Items = new MultiAddCollection();
        }

        public MultiAddCollection Items { get; }
    }

    /// <summary>
    /// Owner with get-only collection properties created by its constructor (Stardew GameLocation.objects /
    /// LibraryMuseum.museumPieces shape) and one ordinary settable collection property.
    /// </summary>
    public sealed class ReadOnlyCollectionOwner
    {
        public ReadOnlyCollectionOwner()
        {
            ReadOnlyItems = new SingleAddCollection();
            SealedItems = new NoDefaultCtorCollection(this);
        }

        public SingleAddCollection ReadOnlyItems { get; }

        public NoDefaultCtorCollection SealedItems { get; }

        public SingleAddCollection? WritableItems { get; set; }
    }
}
