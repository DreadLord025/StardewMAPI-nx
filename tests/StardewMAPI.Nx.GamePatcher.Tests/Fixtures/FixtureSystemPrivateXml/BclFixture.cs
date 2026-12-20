using System.Reflection;

namespace System.Xml.Serialization
{
    /// <summary>Synthetic mirror of the MemberMapping fields used by ReflectionXmlSerializationWriter.WriteStructMethod.</summary>
    public sealed class MemberMapping
    {
        public string Name { get; set; } = string.Empty;

        public bool CheckShouldPersist { get; set; }

        public MethodInfo? CheckShouldPersistMethodInfo { get; set; }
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
    /// Synthetic mirror of the .NET 9 ReflectionXmlSerializationReader.AddObjectsIntoTargetCollection
    /// targetCollectionType.GetMethod("Add") lookup.
    /// </summary>
    public sealed class ReflectionXmlSerializationReader
    {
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

        /// <summary>References the reflection/collection methods ResolveAddMethod uses so the module contains their MethodRefs.</summary>
        public static string TouchReferences(List<object?> list, Type type, MethodInfo method, ParameterInfo parameter, string left, string right)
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
            return $"{count}:{methods.Length}:{assignable}:{name}:{parameters.Length}:{parameterType}:{unequal}:{runtimeType}";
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
}
