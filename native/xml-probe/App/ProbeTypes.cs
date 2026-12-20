// XmlSerializer probe types: a small type graph shaped like Stardew Valley's save types.
// Everything here is metadata-driven (attributes, public fields + properties, nested types,
// collections, dictionaries, enums, nullables) plus custom XmlSerializer / IXmlSerializable
// subclasses, covering the patterns listed in docs/research/xmlserializer-aot.md.

using System.Globalization;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;

namespace XmlProbe;

internal static class Check
{
    public static void That(bool condition, string what)
    {
        if (!condition)
            throw new InvalidOperationException("check failed: " + what);
    }
}

public enum Season
{
    Spring,
    Summer,
    Fall,
    Winter,
}

[XmlType("ItemStack")]
public sealed class ItemStack
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("name")]
    public string Name { get; set; } = string.Empty;

    [XmlElement("quality")]
    public int Quality;

    [XmlElement("price")]
    public float Price { get; set; }
}

[XmlType("TilePoint")]
public sealed class TilePoint
{
    [XmlAttribute("x")]
    public int X;

    [XmlAttribute("y")]
    public int Y;
}

[XmlType("Location")]
public sealed class Location
{
    [XmlAttribute("name")]
    public string Name { get; set; } = string.Empty;

    [XmlElement("tile")]
    public TilePoint Tile { get; set; } = new();

    [XmlArray("npcs")]
    [XmlArrayItem("npc")]
    public List<string> Npcs { get; set; } = new();
}

[XmlType("DisplaySetting")]
public sealed class DisplaySetting
{
    [XmlAttribute("index")]
    public int Index;

    [XmlAttribute("width")]
    public int Width;

    [XmlAttribute("height")]
    public int Height;

    [XmlElement("name")]
    public string Name = string.Empty;
}

[XmlRoot("options")]
public sealed class ProbeOptions
{
    [XmlAttribute("version")]
    public int Version { get; set; } = 1;

    [XmlElement("gamepadMode")]
    public int GamepadMode { get; set; } = 2;

    [XmlElement("musicVolume")]
    public float MusicVolume { get; set; } = 0.75f;

    [XmlElement("fullscreen")]
    public bool Fullscreen { get; set; } = true;

    [XmlElement("hardwareCursor")]
    public bool? HardwareCursor { get; set; }

    [XmlElement("zoomLevel")]
    public int? ZoomLevel { get; set; }

    [XmlArray("displays")]
    [XmlArrayItem("display")]
    public List<DisplaySetting> Displays { get; set; } = new();

    [XmlElement("lastFile")]
    public string? LastFile { get; set; }

    [XmlIgnore]
    public int NotSaved { get; set; } = 99;

    public static ProbeOptions CreateSample() => new()
    {
        Version = 1,
        GamepadMode = 2,
        MusicVolume = 0.75f,
        Fullscreen = true,
        HardwareCursor = null,
        ZoomLevel = 3,
        Displays = { new DisplaySetting { Index = 0, Width = 1920, Height = 1080, Name = "Primary" } },
        LastFile = "Farm_123",
        NotSaved = 42,
    };

    public void Validate(ProbeOptions expected)
    {
        Check.That(Version == expected.Version, "options.version");
        Check.That(GamepadMode == expected.GamepadMode, "options.gamepadMode");
        Check.That(Math.Abs(MusicVolume - expected.MusicVolume) < 1e-6f, "options.musicVolume");
        Check.That(Fullscreen == expected.Fullscreen, "options.fullscreen");
        Check.That(HardwareCursor == expected.HardwareCursor, "options.hardwareCursor");
        Check.That(ZoomLevel == expected.ZoomLevel, "options.zoomLevel");
        Check.That(Displays.Count == 1 && Displays[0].Name == "Primary" && Displays[0].Width == 1920 && Displays[0].Height == 1080, "options.displays");
        Check.That(LastFile == expected.LastFile, "options.lastFile");
        Check.That(NotSaved == 99, "options.notSaved (XmlIgnore member must reset to default)");
    }
}

[XmlRoot("SaveGame")]
public sealed class ProbeSave
{
    [XmlAttribute("version")]
    public int Version { get; set; } = 7;

    [XmlElement("playerName")]
    public string PlayerName { get; set; } = "Alex";

    [XmlElement("money")]
    public int Money;

    [XmlElement("day")]
    public int Day { get; set; }

    [XmlElement("season")]
    public Season Season { get; set; }

    [XmlElement("nextSeason")]
    public Season? NextSeason { get; set; }

    [XmlElement("luck")]
    public float Luck { get; set; }

    [XmlElement("hasPet")]
    public bool? HasPet { get; set; }

    [XmlElement("petName")]
    public string? PetName { get; set; }

    [XmlElement("cat")]
    public int? Cat;

    [XmlElement("ratio")]
    public double Ratio { get; set; }

    [XmlIgnore]
    public string Ignored { get; set; } = "IGNORED";

    [XmlArray("items")]
    [XmlArrayItem("item")]
    public List<ItemStack> Items { get; set; } = new();

    [XmlArray("flags")]
    [XmlArrayItem("flag")]
    public string[] Flags { get; set; } = Array.Empty<string>();

    [XmlElement("location")]
    public Location? Location { get; set; }

    [XmlElement("options")]
    public ProbeOptions? Options { get; set; }

    public static ProbeSave CreateSample() => new()
    {
        Version = 7,
        PlayerName = "Alex",
        Money = 123456,
        Day = 12,
        Season = Season.Fall,
        NextSeason = Season.Winter,
        Luck = 0.25f,
        HasPet = true,
        PetName = null,
        Cat = 3,
        Ratio = 1.5,
        Ignored = "IGNORED",
        Items =
        {
            new ItemStack { Id = 1, Name = "Stone", Quality = 0, Price = 2.5f },
            new ItemStack { Id = 2, Name = "Parsnip", Quality = 1, Price = 35.0f },
        },
        Flags = new[] { "a", "b", "c" },
        Location = new Location
        {
            Name = "Farm",
            Tile = new TilePoint { X = 4, Y = 5 },
            Npcs = { "Abigail", "Pierre" },
        },
        Options = ProbeOptions.CreateSample(),
    };

    public void Validate(ProbeSave expected)
    {
        Check.That(Version == 7 && PlayerName == expected.PlayerName && Money == expected.Money && Day == expected.Day, "save.header");
        Check.That(Season == Season.Fall && NextSeason == Season.Winter, "save.seasons");
        Check.That(Math.Abs(Luck - 0.25f) < 1e-6f && HasPet == true && PetName == null && Cat == 3, "save.valueTypes");
        Check.That(Math.Abs(Ratio - 1.5) < 1e-9, "save.ratio");
        Check.That(Ignored == "IGNORED", "save.ignoredDefault");
        Check.That(Items.Count == 2 && Items[0].Name == "Stone" && Items[0].Id == 1 && Items[1].Quality == 1 && Math.Abs(Items[1].Price - 35f) < 1e-6f, "save.items");
        Check.That(Flags.Length == 3 && Flags[0] == "a" && Flags[2] == "c", "save.flags");
        Check.That(Location != null && Location.Name == "Farm" && Location.Tile.X == 4 && Location.Tile.Y == 5 && Location.Npcs.Count == 2 && Location.Npcs[1] == "Pierre", "save.location");
        Check.That(Options != null, "save.options");
        Options!.Validate(expected.Options!);
    }
}

[XmlType("Entity")]
public class Entity
{
    [XmlAttribute("kind")]
    public string Kind { get; set; } = "entity";
}

[XmlType("Character")]
public sealed class Character : Entity
{
    [XmlElement("name")]
    public string Name { get; set; } = string.Empty;

    [XmlElement("friendship")]
    public int Friendship { get; set; }

    [XmlElement("birthday")]
    public Season Birthday { get; set; }
}

[XmlType("GameLocation")]
public sealed class GameLocation : Entity
{
    [XmlElement("name")]
    public string Name { get; set; } = string.Empty;

    [XmlArray("tiles")]
    [XmlArrayItem("tile")]
    public int[] Tiles { get; set; } = Array.Empty<int>();
}

[XmlType("Item")]
public class Item : Entity
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("stack")]
    public int Stack { get; set; }
}

[XmlType("Tool")]
public sealed class Tool : Item
{
    [XmlElement("upgradeLevel")]
    public int UpgradeLevel { get; set; }
}

[XmlType("Quest")]
public sealed class Quest : Entity
{
    [XmlElement("title")]
    public string Title { get; set; } = string.Empty;
}

[XmlType("TerrainFeature")]
public sealed class TerrainFeature : Entity
{
    [XmlElement("type")]
    public string Type { get; set; } = string.Empty;
}

[XmlRoot("worldState")]
public sealed class ProbeWorld
{
    [XmlAttribute("version")]
    public int Version { get; set; } = 1;

    [XmlElement("day")]
    public int Day { get; set; } = 12;

    [XmlArray("entities")]
    public List<Entity> Entities { get; set; } = new();

    public static ProbeWorld CreateSample() => new()
    {
        Version = 1,
        Day = 12,
        Entities =
        {
            new Character { Kind = "character", Name = "Abigail", Friendship = 500, Birthday = Season.Fall },
            new GameLocation { Kind = "location", Name = "Farm", Tiles = new[] { 1, 2, 3 } },
            new Item { Kind = "item", Id = 388, Stack = 5 },
            new Quest { Kind = "quest", Title = "Introductions" },
            new TerrainFeature { Kind = "terrain", Type = "HoeDirt" },
        },
    };

    public void Validate()
    {
        Check.That(Version == 1 && Day == 12, "world.header");
        Check.That(Entities.Count == 5, "world.entities.count");
        Check.That(Entities[0].GetType() == typeof(Character) && Entities[0] is Character c && c.Name == "Abigail" && c.Friendship == 500 && c.Birthday == Season.Fall, "world.entities[0] Character");
        Check.That(Entities[1].GetType() == typeof(GameLocation) && Entities[1] is GameLocation l && l.Name == "Farm" && l.Tiles.Length == 3 && l.Tiles[2] == 3, "world.entities[1] GameLocation");
        Check.That(Entities[2].GetType() == typeof(Item) && Entities[2] is Item i && i.Id == 388 && i.Stack == 5, "world.entities[2] Item");
        Check.That(Entities[3].GetType() == typeof(Quest) && Entities[3] is Quest q && q.Title == "Introductions", "world.entities[3] Quest");
        Check.That(Entities[4].GetType() == typeof(TerrainFeature) && Entities[4] is TerrainFeature t && t.Type == "HoeDirt", "world.entities[4] TerrainFeature");
    }
}

[XmlRoot("Farmer")]
public sealed class ProbeFarmer
{
    [XmlAttribute("version")]
    public int Version { get; set; } = 1;

    [XmlElement("name")]
    public string Name { get; set; } = "Alex";

    [XmlElement("money")]
    public int Money { get; set; }

    [XmlArray("items")]
    public List<Item> Items { get; set; } = new();

    [XmlElement("location")]
    public Location? Location { get; set; }

    public static ProbeFarmer CreateSample() => new()
    {
        Version = 1,
        Name = "Alex",
        Money = 500,
        Items =
        {
            new Item { Kind = "item", Id = 388, Stack = 5 },
            new Tool { Kind = "tool", Id = 378, Stack = 1, UpgradeLevel = 2 },
        },
        Location = new Location
        {
            Name = "Farm",
            Tile = new TilePoint { X = 1, Y = 2 },
            Npcs = { "Abigail" },
        },
    };

    public void Validate(ProbeFarmer expected)
    {
        Check.That(Name == expected.Name && Money == expected.Money, "farmer.header");
        Check.That(Items.Count == 2, "farmer.items.count");
        Check.That(Items[0].GetType() == typeof(Item) && Items[0].Id == 388, "farmer.items[0] Item");
        Check.That(Items[1].GetType() == typeof(Tool) && Items[1] is Tool tool && tool.UpgradeLevel == 2 && tool.Id == 378, "farmer.items[1] Tool");
        Check.That(Location != null && Location.Name == "Farm" && Location.Npcs.Count == 1, "farmer.location");
    }
}

public struct ProbeVector2
{
    public float X;
    public float Y;

    public ProbeVector2(float x, float y)
    {
        X = x;
        Y = y;
    }
}

// Mirrors StardewValley.SaveSerialization.Vector2Serializer: a subclass of XmlSerializer that
// calls base(typeof(T)) and supplies custom reader/writer implementations.
public sealed class ProbeVector2Serializer : XmlSerializer
{
    private readonly ProbeVector2Reader _reader = new();
    private readonly ProbeVector2Writer _writer = new();

    public ProbeVector2Serializer()
        : base(typeof(ProbeVector2))
    {
    }

    protected override XmlSerializationReader CreateReader() => _reader;

    protected override XmlSerializationWriter CreateWriter() => _writer;

    public override bool CanDeserialize(XmlReader xmlReader) => xmlReader.IsStartElement("Vector2");

    protected override void Serialize(object? o, XmlSerializationWriter writer)
    {
        ((ProbeVector2Writer)writer).WriteVector2((ProbeVector2)o!);
    }

    protected override object Deserialize(XmlSerializationReader reader)
    {
        return ((ProbeVector2Reader)reader).ReadVector2();
    }
}

public sealed class ProbeVector2Writer : XmlSerializationWriter
{
    protected override void InitCallbacks()
    {
    }

    public void WriteVector2(ProbeVector2 value)
    {
        WriteStartDocument();
        WriteStartElement("Vector2", string.Empty);
        WriteElementString("X", string.Empty, value.X.ToString("R", CultureInfo.InvariantCulture));
        WriteElementString("Y", string.Empty, value.Y.ToString("R", CultureInfo.InvariantCulture));
        WriteEndElement();
    }
}

public sealed class ProbeVector2Reader : XmlSerializationReader
{
    protected override void InitCallbacks()
    {
    }

    protected override void InitIDs()
    {
    }

    public ProbeVector2 ReadVector2()
    {
        Reader.MoveToContent();
        Check.That(Reader.NodeType == XmlNodeType.Element && Reader.LocalName == "Vector2", "vector2 root");
        Reader.ReadStartElement("Vector2", string.Empty);
        float x = 0;
        float y = 0;
        while (Reader.NodeType == XmlNodeType.Element)
        {
            if (Reader.LocalName == "X")
                x = float.Parse(Reader.ReadElementContentAsString(), CultureInfo.InvariantCulture);
            else if (Reader.LocalName == "Y")
                y = float.Parse(Reader.ReadElementContentAsString(), CultureInfo.InvariantCulture);
            else
                Reader.Skip();
        }
        Reader.ReadEndElement();
        return new ProbeVector2(x, y);
    }
}

// Mirrors Stardew's SerializableDictionary<TKey, TValue>: a Dictionary subclass that implements
// IXmlSerializable (Dictionary<string,T>/Dictionary<int,T> are not directly serializable by
// XmlSerializer; that is covered by the dictionary-direct-* probe patterns).
[XmlRoot("dict")]
public class SerializableDictionary<TKey, TValue> : Dictionary<TKey, TValue>, IXmlSerializable
    where TKey : notnull
{
    public XmlSchema? GetSchema() => null;

    public void WriteXml(XmlWriter writer)
    {
        foreach (KeyValuePair<TKey, TValue> pair in this)
        {
            writer.WriteStartElement("entry");
            writer.WriteAttributeString("key", Convert.ToString(pair.Key, CultureInfo.InvariantCulture) ?? string.Empty);
            writer.WriteString(Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? string.Empty);
            writer.WriteEndElement();
        }
    }

    public void ReadXml(XmlReader reader)
    {
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty)
            return;
        while (reader.NodeType == XmlNodeType.Element && reader.LocalName == "entry")
        {
            string key = reader.GetAttribute("key") ?? string.Empty;
            string value = reader.ReadElementContentAsString();
            Add(
                (TKey)Convert.ChangeType(key, typeof(TKey), CultureInfo.InvariantCulture)!,
                (TValue)Convert.ChangeType(value, typeof(TValue), CultureInfo.InvariantCulture)!);
        }
        reader.ReadEndElement();
    }
}

[XmlType("FlagEntry")]
public sealed class FlagEntry
{
    [XmlAttribute("name")]
    public string Name { get; set; } = string.Empty;

    [XmlAttribute("value")]
    public int Value { get; set; }
}

[XmlRoot("dictHolder")]
public sealed class ProbeDictionaryHolder
{
    [XmlElement("stats")]
    public SerializableDictionary<string, int> Stats { get; set; } = new();

    [XmlElement("objects")]
    public SerializableDictionary<int, string> Objects { get; set; } = new();

    [XmlIgnore]
    public Dictionary<string, int> IgnoredDict { get; set; } = new();

    [XmlArray("flags")]
    [XmlArrayItem("flag")]
    public List<FlagEntry> Flags { get; set; } = new();

    public static ProbeDictionaryHolder CreateSample() => new()
    {
        Stats = { ["daysPlayed"] = 12, ["money"] = 500, ["friendships"] = 3 },
        Objects = { [388] = "Stone", [378] = "Copper Axe" },
        IgnoredDict = { ["x"] = 1 },
        Flags =
        {
            new FlagEntry { Name = "ccDone", Value = 1 },
            new FlagEntry { Name = "joja", Value = 0 },
        },
    };

    public void Validate()
    {
        Check.That(Stats.Count == 3 && Stats["daysPlayed"] == 12 && Stats["friendships"] == 3, "dictHolder.stats");
        Check.That(Objects.Count == 2 && Objects[388] == "Stone" && Objects[378] == "Copper Axe", "dictHolder.objects");
        Check.That(IgnoredDict.Count == 0, "dictHolder.ignoredDict");
        Check.That(Flags.Count == 2 && Flags[1].Name == "joja" && Flags[1].Value == 0, "dictHolder.flags");
    }
}

public sealed class DirectDictionaryHolder
{
    [XmlElement("stringMap")]
    public Dictionary<string, int> StringMap { get; set; } = new() { ["a"] = 1, ["b"] = 2 };

    [XmlElement("intMap")]
    public Dictionary<int, string> IntMap { get; set; } = new() { [10] = "ten", [20] = "twenty" };
}
