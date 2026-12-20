// XmlSerializer probe for mono-nx full AOT.
//
// Emulates the Stardew Valley save/net XmlSerializer usage patterns (new XmlSerializer(typeof(T)),
// new XmlSerializer(typeof(T), extraTypes), SaveSerializer.GetSerializer(Type), a custom
// XmlSerializer subclass, IXmlSerializable dictionary wrappers, background-thread initialization)
// and logs one XMLPROBE_OK / XMLPROBE_FAIL line per pattern, then XMLPROBE_DONE.
//
// Build variants:
//   default                          natural runtime behaviour
//   -p:DefineConstants=XMLPROBE_FORCE_REFLECTION   sets the AppContext switch
//                                    System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported=false
//                                    before RuntimeFeature is first read (workaround experiment W2).

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using System.Xml.Serialization;

namespace XmlProbe;

internal static class SaveSerializer
{
    // Mirrors StardewValley.SaveSerialization.SaveSerializer.GetSerializer(Type).
    private static readonly Dictionary<Type, XmlSerializer> s_lookup = new();

    public static XmlSerializer GetSerializer(Type type)
    {
        lock (s_lookup)
        {
            if (!s_lookup.TryGetValue(type, out XmlSerializer? value))
            {
                value = new XmlSerializer(type);
                s_lookup.Add(type, value);
            }
            return value;
        }
    }
}

internal static class Program
{
    private static int s_pass;
    private static int s_fail;

    private static int Main()
    {
        Console.WriteLine("XMLPROBE_BEGIN");
        bool isSwitch = OperatingSystem.IsOSPlatform("libnx");
        Console.WriteLine($"XMLPROBE_INFO runtime={Environment.Version} os={(isSwitch ? "libnx" : "desktop")}");

#if XMLPROBE_FORCE_REFLECTION
        AppContext.SetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", false);
        Console.WriteLine("XMLPROBE_INFO applied AppContext switch IsDynamicCodeSupported=false (XMLPROBE_FORCE_REFLECTION)");
#endif

        bool dynSupported = RuntimeFeature.IsDynamicCodeSupported;
        bool dynCompiled = RuntimeFeature.IsDynamicCodeCompiled;
        bool hasSwitch = AppContext.TryGetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", out bool switchValue);
        Console.WriteLine($"XMLPROBE_INFO IsDynamicCodeSupported={dynSupported} IsDynamicCodeCompiled={dynCompiled} appContextSwitchDefined={hasSwitch} appContextSwitchValue={(hasSwitch ? switchValue.ToString() : "unset")}");

        Run("simple-attributes", SimpleAttributes);
        Run("extra-types", ExtraTypes);
        Run("getserializer-type-variable", GetSerializerTypeVariable);
        Run("getserializer-cached-repeat", CachedRepeat);
        Run("vector2-subclass", Vector2Subclass);
        Run("dictionary-wrapper", DictionaryWrapper);
        Run("dictionary-direct-root", DictionaryDirectRoot);
        Run("dictionary-direct-member", DictionaryDirectMember);
        Run("farmer-extra-types", FarmerExtraTypes);
        Run("background-thread", BackgroundThread);

        Console.WriteLine($"XMLPROBE_SUMMARY pass={s_pass} fail={s_fail}");
        Console.WriteLine("XMLPROBE_DONE");
        return s_fail == 0 ? 0 : 1;
    }

    private static void Run(string pattern, Func<string> body)
    {
        long started = Environment.TickCount64;
        try
        {
            string detail = body();
            long ms = Environment.TickCount64 - started;
            s_pass++;
            Console.WriteLine($"XMLPROBE_OK pattern={pattern} ms={ms} {detail}");
        }
        catch (Exception ex)
        {
            long ms = Environment.TickCount64 - started;
            s_fail++;
            Console.WriteLine($"XMLPROBE_FAIL pattern={pattern} ms={ms} {DescribeException(ex)}");
        }
    }

    // Pattern 1: new XmlSerializer(typeof(T)) over an attribute-rich graph with fields, properties,
    // nested types, List<T>, arrays, enums, nullable value types and XmlIgnore.
    private static string SimpleAttributes()
    {
        var serializer = new XmlSerializer(typeof(ProbeSave));
        ProbeSave original = ProbeSave.CreateSample();
        string xml = SerializeToString(serializer, original);
        Check.That(xml.Contains("<SaveGame", StringComparison.Ordinal), "xml has <SaveGame> root: " + Head(xml));
        Check.That(xml.Contains("version=\"7\"", StringComparison.Ordinal), "xml has version attribute");
        Check.That(!xml.Contains("IGNORED", StringComparison.Ordinal), "XmlIgnore member leaked into xml");
        Check.That(xml.Contains("<items>", StringComparison.Ordinal) && xml.Contains("<item ", StringComparison.Ordinal), "xml has items array");
        Check.That(xml.Contains("<flags>", StringComparison.Ordinal) && xml.Contains("<flag>", StringComparison.Ordinal), "xml has flags array");
        ProbeSave copy = (ProbeSave)DeserializeFromString(serializer, xml);
        copy.Validate(original);
        return $"xmlLen={xml.Length} hash={XmlHash(xml)} root={RootName(xml)}";
    }

    // Pattern 2: new XmlSerializer(typeof(Root), extraTypes[]) mirroring SaveGame..cctor.
    private static string ExtraTypes()
    {
        var serializer = new XmlSerializer(
            typeof(ProbeWorld),
            new[] { typeof(Character), typeof(GameLocation), typeof(Item), typeof(Quest), typeof(TerrainFeature) });
        ProbeWorld original = ProbeWorld.CreateSample();
        string xml = SerializeToString(serializer, original);
        Check.That(xml.Contains("<worldState", StringComparison.Ordinal), "xml has <worldState> root: " + Head(xml));
        Check.That(xml.Contains("Character", StringComparison.Ordinal) && xml.Contains("GameLocation", StringComparison.Ordinal), "xml mentions derived types");
        ProbeWorld copy = (ProbeWorld)DeserializeFromString(serializer, xml);
        copy.Validate();
        return $"xmlLen={xml.Length} hash={XmlHash(xml)} root={RootName(xml)}";
    }

    // Pattern 3: SaveSerializer.GetSerializer(Type) with a Type variable (mirrors Options..ctor).
    private static string GetSerializerTypeVariable()
    {
        var typeMap = new Dictionary<string, Type> { ["ProbeOptions"] = typeof(ProbeOptions) };
        Type type = typeMap["ProbeOptions"];
        XmlSerializer serializer = SaveSerializer.GetSerializer(type);
        ProbeOptions original = ProbeOptions.CreateSample();
        string xml = SerializeToString(serializer, original);
        Check.That(xml.Contains("<options", StringComparison.Ordinal), "xml has <options> root: " + Head(xml));
        ProbeOptions copy = (ProbeOptions)DeserializeFromString(serializer, xml);
        copy.Validate(original);
        return $"type={type.Name} xmlLen={xml.Length} hash={XmlHash(xml)} root={RootName(xml)}";
    }

    // Pattern 4: repeated invocations / cache paths (SaveSerializer cache + XmlSerializer.s_cache).
    private static string CachedRepeat()
    {
        XmlSerializer first = SaveSerializer.GetSerializer(typeof(ProbeOptions));
        ProbeOptions original = ProbeOptions.CreateSample();
        string xml1 = SerializeToString(first, original);
        ProbeOptions copy1 = (ProbeOptions)DeserializeFromString(first, xml1);
        copy1.Validate(original);

        XmlSerializer second = SaveSerializer.GetSerializer(typeof(ProbeOptions));
        Check.That(ReferenceEquals(first, second), "GetSerializer cache hit");

        string xml2 = SerializeToString(second, original);
        ProbeOptions copy2 = (ProbeOptions)DeserializeFromString(second, xml2);
        copy2.Validate(original);
        Check.That(xml1 == xml2, "repeat serialization is deterministic");

        var fresh1 = new XmlSerializer(typeof(Location));
        var fresh2 = new XmlSerializer(typeof(Location));
        var location = new Location { Name = "Beach", Tile = new TilePoint { X = 7, Y = 8 }, Npcs = { "Elliott" } };
        string locXml = SerializeToString(fresh1, location);
        Location locCopy = (Location)DeserializeFromString(fresh2, locXml);
        Check.That(locCopy.Name == "Beach" && locCopy.Tile.X == 7 && locCopy.Tile.Y == 8 && locCopy.Npcs.Count == 1, "fresh Location roundtrip");
        return $"optionsXmlLen={xml1.Length} optionsHash={XmlHash(xml1)} locXmlLen={locXml.Length} locHash={XmlHash(locXml)}";
    }

    // Pattern 5: Vector2Serializer-style XmlSerializer subclass (custom reader/writer).
    private static string Vector2Subclass()
    {
        var serializer = new ProbeVector2Serializer();
        using (XmlReader probeReader = XmlReader.Create(new StringReader("<Vector2 />")))
        {
            Check.That(serializer.CanDeserialize(probeReader), "CanDeserialize(<Vector2 />)");
        }
        var original = new ProbeVector2(3.5f, -2.25f);
        string xml = SerializeToString(serializer, original);
        var copy = (ProbeVector2)DeserializeFromString(serializer, xml);
        Check.That(Math.Abs(copy.X - 3.5f) < 1e-6f && Math.Abs(copy.Y + 2.25f) < 1e-6f, $"vector roundtrip X={copy.X} Y={copy.Y}");
        return $"xmlLen={xml.Length} hash={XmlHash(xml)} head={Head(xml, 80)}";
    }

    // Pattern 6: IXmlSerializable dictionary wrapper (SerializableDictionary<TKey,TValue> shape).
    private static string DictionaryWrapper()
    {
        var serializer = new XmlSerializer(typeof(ProbeDictionaryHolder));
        ProbeDictionaryHolder original = ProbeDictionaryHolder.CreateSample();
        string xml = SerializeToString(serializer, original);
        Check.That(xml.Contains("<dictHolder", StringComparison.Ordinal), "xml has <dictHolder> root: " + Head(xml));
        Check.That(xml.Contains("<stats>", StringComparison.Ordinal) && xml.Contains("key=\"daysPlayed\"", StringComparison.Ordinal), "xml has stats entries");
        Check.That(!xml.Contains("key=\"x\"", StringComparison.Ordinal), "XmlIgnore dictionary leaked into xml");
        ProbeDictionaryHolder copy = (ProbeDictionaryHolder)DeserializeFromString(serializer, xml);
        copy.Validate();

        var rootSerializer = new XmlSerializer(typeof(SerializableDictionary<string, int>));
        var stats = new SerializableDictionary<string, int> { ["one"] = 1, ["two"] = 2 };
        string rootXml = SerializeToString(rootSerializer, stats);
        var rootCopy = (SerializableDictionary<string, int>)DeserializeFromString(rootSerializer, rootXml);
        Check.That(rootCopy.Count == 2 && rootCopy["one"] == 1 && rootCopy["two"] == 2, "wrapper root roundtrip");
        return $"xmlLen={xml.Length} hash={XmlHash(xml)} rootXmlLen={rootXml.Length} rootHash={XmlHash(rootXml)}";
    }

    // Pattern 7: XmlSerializer(typeof(Dictionary<string,int>)) as root (not used by Stardew directly;
    // baseline check of whether the BCL serializer supports Dictionary at all).
    private static string DictionaryDirectRoot()
    {
        var serializer = new XmlSerializer(typeof(Dictionary<string, int>));
        var original = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        string xml = SerializeToString(serializer, original);
        var copy = (Dictionary<string, int>)DeserializeFromString(serializer, xml);
        Check.That(copy.Count == 2 && copy["a"] == 1 && copy["b"] == 2, "dictionary root roundtrip");
        return $"xmlLen={xml.Length}";
    }

    // Pattern 8: Dictionary<string,T>/Dictionary<int,T> as members (baseline check).
    private static string DictionaryDirectMember()
    {
        var serializer = new XmlSerializer(typeof(DirectDictionaryHolder));
        var original = new DirectDictionaryHolder();
        string xml = SerializeToString(serializer, original);
        var copy = (DirectDictionaryHolder)DeserializeFromString(serializer, xml);
        Check.That(copy.StringMap.Count == 2 && copy.StringMap["b"] == 2 && copy.IntMap.Count == 2 && copy.IntMap[20] == "twenty", "dictionary member roundtrip");
        return $"xmlLen={xml.Length}";
    }

    // Pattern 9: new XmlSerializer(typeof(Farmer), new[]{ Item }) mirroring SaveGame.farmerSerializer.
    private static string FarmerExtraTypes()
    {
        var serializer = new XmlSerializer(typeof(ProbeFarmer), new[] { typeof(Item), typeof(Tool) });
        ProbeFarmer original = ProbeFarmer.CreateSample();
        string xml = SerializeToString(serializer, original);
        Check.That(xml.Contains("<Farmer", StringComparison.Ordinal), "xml has <Farmer> root: " + Head(xml));
        ProbeFarmer copy = (ProbeFarmer)DeserializeFromString(serializer, xml);
        copy.Validate(original);
        return $"xmlLen={xml.Length} hash={XmlHash(xml)} root={RootName(xml)}";
    }

    // Pattern 10: serializer creation + round-trip on a background thread (mirrors
    // Game1.InitializeSerializers via DoThreadedInitTask) while the main thread serializes too.
    private static string BackgroundThread()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                XmlSerializer serializer = SaveSerializer.GetSerializer(typeof(ProbeOptions));
                ProbeOptions original = ProbeOptions.CreateSample();
                string xml = SerializeToString(serializer, original);
                ProbeOptions copy = (ProbeOptions)DeserializeFromString(serializer, xml);
                copy.Validate(original);
                Check.That(xml.Contains("<options", StringComparison.Ordinal), "thread xml root");
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
        });
        thread.IsBackground = true;
        thread.Start();

        var mainSerializer = new XmlSerializer(typeof(ProbeSave));
        ProbeSave mainOriginal = ProbeSave.CreateSample();
        string mainXml = SerializeToString(mainSerializer, mainOriginal);
        ProbeSave mainCopy = (ProbeSave)DeserializeFromString(mainSerializer, mainXml);
        mainCopy.Validate(mainOriginal);

        if (!thread.Join(20000))
            throw new TimeoutException("background serializer thread did not finish within 20s");
        if (threadError != null)
            throw new InvalidOperationException("background thread failed: " + DescribeException(threadError), threadError);
        return $"mainXmlLen={mainXml.Length} mainHash={XmlHash(mainXml)}";
    }

    private static string SerializeToString(XmlSerializer serializer, object value)
    {
        var sb = new StringBuilder();
        using (var writer = new StringWriter(sb, CultureInfo.InvariantCulture))
        {
            serializer.Serialize(writer, value);
        }
        return sb.ToString();
    }

    private static object DeserializeFromString(XmlSerializer serializer, string xml)
    {
        using var reader = new StringReader(xml);
        return serializer.Deserialize(reader) ?? throw new InvalidOperationException("Deserialize returned null");
    }

    private static string DescribeException(Exception ex)
    {
        var sb = new StringBuilder();
        int depth = 0;
        for (Exception? current = ex; current != null && depth < 6; current = current.InnerException, depth++)
        {
            if (depth > 0)
                sb.Append(" <- ");
            sb.Append(current.GetType().FullName).Append(": ").Append(Head(current.Message, 350));
            string? stack = current.StackTrace;
            if (!string.IsNullOrEmpty(stack))
            {
                string[] frames = stack.Replace("\r", string.Empty, StringComparison.Ordinal)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                int count = Math.Min(frames.Length, 3);
                sb.Append(" [stack:");
                for (int i = 0; i < count; i++)
                    sb.Append(' ').Append(frames[i]);
                sb.Append(']');
            }
        }
        return sb.ToString();
    }

    // FNV-1a 64-bit over UTF-16 code units: lets runs on different runtimes be compared
    // for byte-identical XML output (same hash => same characters).
    private static string XmlHash(string xml)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in xml)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    private static string RootName(string xml)
    {
        int index = 0;
        while (true)
        {
            int start = xml.IndexOf('<', index);
            if (start < 0)
                return "?";
            if (start + 1 < xml.Length && (xml[start + 1] == '?' || xml[start + 1] == '!'))
            {
                int end = xml.IndexOf('>', start);
                if (end < 0)
                    return "?";
                index = end + 1;
                continue;
            }
            int stop = start + 1;
            while (stop < xml.Length && (char.IsLetterOrDigit(xml[stop]) || xml[stop] == ':' || xml[stop] == '_' || xml[stop] == '-' || xml[stop] == '.'))
                stop++;
            return xml.Substring(start + 1, stop - start - 1);
        }
    }

    private static string Head(string text, int maxLength = 220)
    {
        string flat = text.Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\t", " ", StringComparison.Ordinal)
            .Trim();
        return flat.Length <= maxLength ? flat : flat.Substring(0, maxLength) + "...";
    }
}
