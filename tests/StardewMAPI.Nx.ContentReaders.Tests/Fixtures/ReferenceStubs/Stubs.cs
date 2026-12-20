// Public reference stubs used only to validate the ContentReaders generator against Mono.Cecil metadata.
// They mirror the shapes (base types, visibility, constructors, value-type kinds) of the real reference assemblies.

namespace Microsoft.Xna.Framework
{
    public struct Point
    {
    }

    public struct Rectangle
    {
    }

    public struct Vector3
    {
    }
}

namespace Microsoft.Xna.Framework.Content
{
    public abstract class ContentTypeReader
    {
    }

    public abstract class ContentTypeReader<T> : ContentTypeReader
    {
        protected internal virtual T Read(ContentReader input, T existingInstance) => default!;
    }

    public class ContentReader
    {
    }
}

namespace StardewValley
{
    public enum Season
    {
        Spring,
    }

    public enum Gender
    {
        Male,
    }
}

namespace StardewValley.GameData
{
    public class WeddingData
    {
    }

    public class NoDefaultCtorData
    {
        public NoDefaultCtorData(int value)
        {
            Value = value;
        }

        public int Value { get; }
    }

    public struct StructData
    {
        public int Value { get; set; }
    }

    public enum PlantableResult
    {
        None,
    }

    public class QuantityModifier
    {
        public enum ModificationType
        {
            Add,
        }

        public enum QuantityModifierMode
        {
            Stack,
        }
    }

    public class NestedHolder
    {
        public class NestedData
        {
        }
    }
}

namespace xTile
{
    public class Map
    {
    }
}

namespace xTile.Pipeline
{
    public class TideReader : Microsoft.Xna.Framework.Content.ContentTypeReader<xTile.Map>
    {
    }
}

namespace BmFont
{
    public class XmlSource
    {
    }

    public class XmlSourceReader : Microsoft.Xna.Framework.Content.ContentTypeReader<XmlSource>
    {
    }
}

namespace Fixture
{
    public class NotAReader
    {
    }

    public class ReaderWithoutDefaultConstructor : Microsoft.Xna.Framework.Content.ContentTypeReader<string>
    {
        public ReaderWithoutDefaultConstructor(int value)
        {
            Value = value;
        }

        public int Value { get; }
    }

    public class ValidGenericReader<T> : Microsoft.Xna.Framework.Content.ContentTypeReader<T>
    {
    }

    internal class InternalReader : Microsoft.Xna.Framework.Content.ContentTypeReader<string>
    {
    }
}
