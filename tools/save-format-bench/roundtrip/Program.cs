using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using StardewMAPI.Nx.SaveSerialization;
using StardewValley;
using StardewValley.SaveSerialization;

internal static class Program
{
    private const string SavesRoot = @"C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\saves";
    private const string OfficialDir = @"C:\Users\DreadLord\AppData\Local\Temp\opencode\perf-hw1\save";
    private static int s_bench = int.TryParse(Environment.GetEnvironmentVariable("RT_BENCH"), out int b) ? b : 5;

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "...";
    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b))[..16];

    private static string Describe(Exception ex)
    {
        var sb = new StringBuilder();
        int depth = 0;
        for (Exception? e = ex; e != null; e = e.InnerException, depth++)
        {
            sb.AppendLine($"  [{depth}] {e.GetType().FullName}: {Trunc(e.Message, 400)}");
            if (depth <= 4) sb.AppendLine(Trunc(e.StackTrace ?? "(no stack)", 900));
        }
        return sb.ToString();
    }

    private static void SeedGameContent()
    {
        StardewValley.Game1.buildingData = new Dictionary<string, StardewValley.GameData.Buildings.BuildingData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.petData = new Dictionary<string, StardewValley.GameData.Pets.PetData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.objectData = new Dictionary<string, StardewValley.GameData.Objects.ObjectData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.bigCraftableData = new Dictionary<string, StardewValley.GameData.BigCraftables.BigCraftableData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.weaponData = new Dictionary<string, StardewValley.GameData.Weapons.WeaponData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.toolData = new Dictionary<string, StardewValley.GameData.Tools.ToolData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.farmAnimalData = new Dictionary<string, StardewValley.GameData.FarmAnimals.FarmAnimalData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.cropData = new Dictionary<string, StardewValley.GameData.Crops.CropData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.characterData = new Dictionary<string, StardewValley.GameData.Characters.CharacterData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.locationData = new Dictionary<string, StardewValley.GameData.Locations.LocationData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.fruitTreeData = new Dictionary<string, StardewValley.GameData.FruitTrees.FruitTreeData>(StringComparer.OrdinalIgnoreCase);
        StardewValley.Game1.floorPathData = new Dictionary<string, StardewValley.GameData.FloorsAndPaths.FloorPathData>(StringComparer.OrdinalIgnoreCase);
        Type itemRegistry = typeof(ItemRegistry);
        itemRegistry.GetMethod("RegisterItemTypes", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
        var player = (Farmer)RuntimeHelpers.GetUninitializedObject(typeof(Farmer));
        player.stats = new Stats();
        typeof(Game1).GetField("_player", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, player);
        Game1.netWorldState = new Netcode.NetRoot<StardewValley.Network.NetWorldState>(new StardewValley.Network.NetWorldState());
        object worldState = Game1.netWorldState.Value;
        const BindingFlags wsFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        object netBundleData = typeof(StardewValley.Network.NetWorldState).GetField("netBundleData", wsFlags)!.GetValue(worldState)!;
        netBundleData.GetType().GetMethod("Add", new[] { typeof(string), typeof(string) })!.Invoke(netBundleData, new object[] { "probe", "probe" });
        typeof(StardewValley.Network.NetWorldState).GetField("_bundleData", wsFlags)!.SetValue(worldState, new Dictionary<string, string>());
        typeof(StardewValley.Network.NetWorldState).GetField("_bundleDataDirty", wsFlags)!.SetValue(worldState, false);
    }

    private static void PrepareForSerialize(SaveGame g)
    {
        typeof(Game1).GetField("_player", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, g.player);
        int n = 0;
        var log = typeof(Farmer).GetField("questLog", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(g.player);
        if (log is System.Collections.IEnumerable e)
        {
            foreach (object q in e)
            {
                if (q is null) continue;
                n++;
                for (Type? t = q.GetType(); t is not null && t != typeof(object); t = t.BaseType)
                {
                    foreach (string fname in new[] { "_loadedTitle", "_loadedDescription" })
                    {
                        FieldInfo? fi = t.GetField(fname, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                        fi?.SetValue(q, true);
                    }
                }
            }
        }
    }

    private static byte[] SerializeXml(XmlSerializer serializer, object obj, out long ms)
    {
        var settings = new XmlWriterSettings { CloseOutput = false };
        var ms1 = new MemoryStream();
        var sw = Stopwatch.StartNew();
        using (var xw = XmlWriter.Create(ms1, settings))
        {
            xw.WriteStartDocument();
            serializer.Serialize(xw, obj);
            xw.WriteEndDocument();
            xw.Flush();
        }
        ms = sw.ElapsedMilliseconds;
        return ms1.ToArray();
    }

    private static void FirstDiff(byte[] a, byte[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        int i = 0;
        while (i < n && a[i] == b[i]) i++;
        int s = Math.Max(0, i - 120);
        Console.WriteLine($"  DIFF at byte {i} (lenA={a.Length}, lenB={b.Length})");
        Console.WriteLine($"    A: {Encoding.UTF8.GetString(a, s, Math.Min(360, a.Length - s)).Replace("\n", " ")}");
        Console.WriteLine($"    B: {Encoding.UTF8.GetString(b, s, Math.Min(360, b.Length - s)).Replace("\n", " ")}");
    }

    private static void RunSave(string name, byte[] xmlBytes, byte[] zlibFileBytes)
    {
        Console.WriteLine($"=== {name} (xml {xmlBytes.Length} B) ===");
        var t0 = Stopwatch.StartNew();
        SaveGame g = SaveSerializer.Deserialize<SaveGame>(new MemoryStream(xmlBytes, writable: false));
        Console.WriteLine($"  XML deserialize (perf BCL): {t0.ElapsedMilliseconds} ms; locs={g.locations?.Count} player={g.player?.Name}");
        PrepareForSerialize(g);
        byte[] xmlBase = SerializeXml(SaveGame.serializer, g, out long xmlSerMs);
        Console.WriteLine($"  XML serialize baseline: {xmlSerMs} ms, {xmlBase.Length} B, sha={Sha(xmlBase)}");

        // --- JSON round-trip (uncompressed + zlib container) ---
        try
        {
            byte[] json = SaveJsonCodec.Serialize(g, compress: false);
            byte[] zjson = SaveJsonCodec.Serialize(g, compress: true);
            Console.WriteLine($"  JSON serialize: raw={json.Length} B (sha={Sha(json)}), zlib-container={zjson.Length} B, magic={Convert.ToHexString(zjson, 0, 5)}");
            File.WriteAllBytes(Path.Combine(SavesRoot, name + ".json.sj"), json);

            SaveGame g2 = SaveJsonCodec.Deserialize(json);
            PrepareForSerialize(g2);
            byte[] xml2 = SerializeXml(SaveGame.serializer, g2, out long s2);
            bool same = xml2.AsSpan().SequenceEqual(xmlBase);
            Console.WriteLine($"  JSON->object: locs={g2.locations?.Count} player={g2.player?.Name} year={g2.year} day={g2.dayOfMonth} -> XML reserialize {s2} ms, {xml2.Length} B sha={Sha(xml2)} identicalToBaseline={same}");
            File.WriteAllBytes(Path.Combine(SavesRoot, name + ".base.xml"), xmlBase);
            File.WriteAllBytes(Path.Combine(SavesRoot, name + ".roundtrip.xml"), xml2);
            if (!same) FirstDiff(xmlBase, xml2);

            SaveGame g3 = SaveJsonCodec.Deserialize(zjson);
            PrepareForSerialize(g3);
            byte[] xml3 = SerializeXml(SaveGame.serializer, g3, out _);
            Console.WriteLine($"  zlib JSON->object: XML reserialize sha={Sha(xml3)} identicalToBaseline={xml3.AsSpan().SequenceEqual(xmlBase)}");

            // --- Legacy fallback: plain XML and official zlib file through the codec ---
            SaveGame gLegacy = SaveJsonCodec.Deserialize(xmlBytes);
            PrepareForSerialize(gLegacy);
            byte[] xmlLeg = SerializeXml(SaveGame.serializer, gLegacy, out _);
            Console.WriteLine($"  legacy plain-XML fallback: locs={gLegacy.locations?.Count} XML reserialize identical={xmlLeg.AsSpan().SequenceEqual(xmlBase)}");

            if (zlibFileBytes.Length > 0 && zlibFileBytes[0] == 0x78)
            {
                using var z = new System.IO.Compression.ZLibStream(new MemoryStream(zlibFileBytes, false), System.IO.Compression.CompressionMode.Decompress);
                SaveGame gZ = SaveJsonCodec.Deserialize(z);
                PrepareForSerialize(gZ);
                byte[] xmlZ = SerializeXml(SaveGame.serializer, gZ, out _);
                Console.WriteLine($"  legacy zlib-XML fallback: locs={gZ.locations?.Count} XML reserialize identical={xmlZ.AsSpan().SequenceEqual(xmlBase)}");
            }

            // --- robustness: extra unknown member, missing member, unknown $type, corrupt payload ---
            string js = Encoding.UTF8.GetString(json);
            int firstBrace = js.IndexOf('{');
            string withExtra = js[..(firstBrace + 1)] + "\"__unknownField\":{\"a\":[1,2,3],\"b\":\"x\"}," + js[(firstBrace + 1)..];
            SaveGame gExtra = SaveJsonCodec.Deserialize(Encoding.UTF8.GetBytes(withExtra));
            Console.WriteLine($"  extra unknown JSON member: parsed locs={gExtra.locations?.Count} (expected {g.locations?.Count})");

            string unknownType = js.Replace("\"$type\":\"StardewValley.Farm\"", "\"$type\":\"BakedMod.MissingLocation\"", StringComparison.Ordinal);
            SaveGame gUnknown = SaveJsonCodec.Deserialize(Encoding.UTF8.GetBytes(unknownType));
            Console.WriteLine($"  unknown $type (missing mod class): parsed locs={gUnknown.locations?.Count} (original {g.locations?.Count}); no exception");

            string missingMember = js.Replace("\"year\":1,", "", StringComparison.Ordinal);
            SaveGame gMissing = SaveJsonCodec.Deserialize(Encoding.UTF8.GetBytes(missingMember));
            Console.WriteLine($"  missing member (year removed): parsed year={gMissing.year} (original {g.year})");

            byte[] corrupt = json.AsSpan(0, json.Length / 2).ToArray();
            try
            {
                SaveJsonCodec.Deserialize(corrupt);
                Console.WriteLine("  corrupt JSON: UNEXPECTED success");
            }
            catch (Exception ex) when (ex is SaveJsonFormatException or IndexOutOfRangeException or ArgumentException or InvalidOperationException)
            {
                Console.WriteLine($"  corrupt JSON: rejected with {ex.GetType().Name}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  JSON_FAIL: {Describe(ex)}");
            return;
        }

        // --- benchmark (median of s_bench after warmup) ---
        if (s_bench <= 0) return;
        static long Median(List<long> v) { v.Sort(); return v[v.Count / 2]; }
        byte[] jsonWarm = SaveJsonCodec.Serialize(g, false);
        var tXmlDeser = new List<long>();
        var tXmlSer = new List<long>();
        var tJsonSer = new List<long>();
        var tJsonDeser = new List<long>();
        var tZSer = new List<long>();
        var tZDeser = new List<long>();
        byte[] zWarm = SaveJsonCodec.Serialize(g, true);
        for (int i = 0; i < s_bench; i++)
        {
            var sw = Stopwatch.StartNew();
            SaveGame a = SaveSerializer.Deserialize<SaveGame>(new MemoryStream(xmlBytes, writable: false));
            tXmlDeser.Add(sw.ElapsedMilliseconds);
            GC.KeepAlive(a);
            sw.Restart();
            _ = SerializeXml(SaveGame.serializer, g, out _);
            tXmlSer.Add(sw.ElapsedMilliseconds);
            sw.Restart();
            byte[] j = SaveJsonCodec.Serialize(g, false);
            tJsonSer.Add(sw.ElapsedMilliseconds);
            sw.Restart();
            SaveGame b = SaveJsonCodec.Deserialize(jsonWarm);
            tJsonDeser.Add(sw.ElapsedMilliseconds);
            GC.KeepAlive(b);
            sw.Restart();
            _ = SaveJsonCodec.Serialize(g, true);
            tZSer.Add(sw.ElapsedMilliseconds);
            sw.Restart();
            SaveGame c = SaveJsonCodec.Deserialize(zWarm);
            tZDeser.Add(sw.ElapsedMilliseconds);
            GC.KeepAlive(c);
        }
        Console.WriteLine($"  BENCH n={s_bench} (median ms): xml-reflect-deser={Median(tXmlDeser)} xml-reflect-ser={Median(tXmlSer)} | json-ser={Median(tJsonSer)} json-deser={Median(tJsonDeser)} | json+zlib-ser={Median(tZSer)} json+zlib-deser={Median(tZDeser)}");
        Console.WriteLine($"        raw ranges: xml-deser={string.Join(",", tXmlDeser)} json-deser={string.Join(",", tJsonDeser)} json+zlib-ser={string.Join(",", tZSer)}");
    }

    private static void Main()
    {
        AppContext.SetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", false);
        Console.WriteLine($"RT_INFO runtime={Environment.Version} IsDynamicCodeSupported={RuntimeFeature.IsDynamicCodeSupported}");
        SeedGameContent();

        string officialMain = Path.Combine(OfficialDir, "Deepland_457105222");
        byte[] officialZlib = File.ReadAllBytes(officialMain);
        byte[] officialXml = officialZlib;
        if (officialZlib.Length > 0 && officialZlib[0] == 0x78)
        {
            using var z = new System.IO.Compression.ZLibStream(new MemoryStream(officialZlib, false), System.IO.Compression.CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            z.CopyTo(outMs);
            officialXml = outMs.ToArray();
        }
        else
        {
            officialZlib = Array.Empty<byte>();
            byte[] zfile = File.ReadAllBytes(Path.Combine(SavesRoot, "official-save", "Deepland_457105222"));
            if (zfile.Length > 0 && zfile[0] == 0x78) officialZlib = zfile;
        }
        RunSave("official-save", officialXml, officialZlib);

        byte[] newXml = File.ReadAllBytes(Path.Combine(SavesRoot, "new-save", "sdfghjkl_457467913"));
        RunSave("new-save", newXml, Array.Empty<byte>());
        Console.WriteLine("RT_DONE");
    }
}
