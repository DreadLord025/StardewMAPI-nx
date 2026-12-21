using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using StardewMAPI.Nx.SaveSerialization;
using StardewValley;
using StardewValley.Characters;
using StardewValley.SaveSerialization;

internal static class Program
{
    private const string SavesDir = @"C:\Users\DreadLord\AppData\Local\Temp\opencode\perf-hw1\save";

    private static void SeedGameContent()
    {
        Game1.buildingData = new Dictionary<string, StardewValley.GameData.Buildings.BuildingData>(StringComparer.OrdinalIgnoreCase);
        Game1.petData = new Dictionary<string, StardewValley.GameData.Pets.PetData>(StringComparer.OrdinalIgnoreCase);
        Game1.objectData = new Dictionary<string, StardewValley.GameData.Objects.ObjectData>(StringComparer.OrdinalIgnoreCase);
        Game1.bigCraftableData = new Dictionary<string, StardewValley.GameData.BigCraftables.BigCraftableData>(StringComparer.OrdinalIgnoreCase);
        Game1.weaponData = new Dictionary<string, StardewValley.GameData.Weapons.WeaponData>(StringComparer.OrdinalIgnoreCase);
        Game1.toolData = new Dictionary<string, StardewValley.GameData.Tools.ToolData>(StringComparer.OrdinalIgnoreCase);
        Game1.farmAnimalData = new Dictionary<string, StardewValley.GameData.FarmAnimals.FarmAnimalData>(StringComparer.OrdinalIgnoreCase);
        Game1.cropData = new Dictionary<string, StardewValley.GameData.Crops.CropData>(StringComparer.OrdinalIgnoreCase);
        Game1.characterData = new Dictionary<string, StardewValley.GameData.Characters.CharacterData>(StringComparer.OrdinalIgnoreCase);
        Game1.locationData = new Dictionary<string, StardewValley.GameData.Locations.LocationData>(StringComparer.OrdinalIgnoreCase);
        Game1.fruitTreeData = new Dictionary<string, StardewValley.GameData.FruitTrees.FruitTreeData>(StringComparer.OrdinalIgnoreCase);
        Game1.floorPathData = new Dictionary<string, StardewValley.GameData.FloorsAndPaths.FloorPathData>(StringComparer.OrdinalIgnoreCase);
        typeof(ItemRegistry).GetMethod("RegisterItemTypes", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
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
        var log = typeof(Farmer).GetField("questLog", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(g.player);
        if (log is System.Collections.IEnumerable e)
        {
            foreach (object q in e)
            {
                if (q is null) continue;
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

    private static string PetInfo(SaveGame g)
    {
        var farm = g.locations?.OfType<Farm>().FirstOrDefault();
        var displayField = typeof(Character).GetField("_displayName", BindingFlags.Instance | BindingFlags.NonPublic);
        if (farm?.characters is null) return "no farm";
        foreach (NPC npc in farm.characters)
        {
            if (npc is Pet pet)
            {
                string disp = pet.displayName;
                return $"pet.name=[{pet.name?.Value}] petType=[{pet.petType?.Value}] breed=[{pet.whichBreed?.Value}] displayName=[{disp}] _displayName=[{displayField?.GetValue(pet)}]";
            }
        }

        return "no pet on farm";
    }

    private static string Sha(byte[] b) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(b))[..16];

    private static void Main(string[] args)
    {
        AppContext.SetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", false);
        SeedGameContent();
        int rounds = args.Length > 0 && int.TryParse(args[0], out int r) ? r : 5;

        string xmlPath = Path.Combine(SavesDir, "Deepland_457105222");
        byte[] xmlBytes = File.ReadAllBytes(xmlPath);
        Console.WriteLine($"runtime={Environment.Version} xml={xmlBytes.Length} B official-deepland");

        // Baseline XML deserialize (needed to build the SaveGame object graph once).
        var sw = Stopwatch.StartNew();
        SaveGame g = SaveSerializer.Deserialize<SaveGame>(new MemoryStream(xmlBytes, writable: false));
        Console.WriteLine($"XML deserialize (cold): {sw.ElapsedMilliseconds} ms; locs={g.locations?.Count} | {PetInfo(g)}");
        PrepareForSerialize(g);

        // Serialize to JSON container (SJ01+zlib) and raw JSON.
        byte[] container = SaveJsonCodec.Serialize(g, compress: true);
        byte[] raw = SaveJsonCodec.Serialize(g, compress: false);
        byte[] payload = raw.AsSpan(5).ToArray();
        byte[] compressed = container.AsSpan(5).ToArray();
        Console.WriteLine($"JSON raw={payload.Length} B sha={Sha(payload)}; container={container.Length} B sha={Sha(container)}; compressedPayload={compressed.Length} B; payloadHash={Sha(compressed)}");

        // Stats on the raw JSON text (cheap scan).
        int typeCount = 0, enumLike = 0;
        for (int i = 0; i + 8 < payload.Length; i++)
        {
            if (payload[i] == (byte)'"')
            {
                if (payload[i + 1] == (byte)'$' && payload[i + 2] == (byte)'t' && payload[i + 3] == (byte)'y' && payload[i + 4] == (byte)'p' && payload[i + 5] == (byte)'e') typeCount++;
            }
        }
        Console.WriteLine($"objects(approx $type count)={typeCount}");
        File.WriteAllBytes(Path.Combine(@"C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\json-fixes", "deepland.json"), payload); File.WriteAllBytes(Path.Combine(@"C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\json-fixes", "deepland.sj"), container);

        // Prepare reflection access to the internal generated reader/writer for component timings.
        Assembly genAsm = typeof(SaveJsonCodec).Assembly;
        Type genType = genAsm.GetType("StardewMAPI.Nx.SaveSerialization.Generated.SaveJsonGenerated")!;
        MethodInfo readMethod = genType.GetMethod("Read", BindingFlags.Public | BindingFlags.Static)!;
        Console.WriteLine($"generated type: {genType.FullName} read={readMethod != null}");

        // Baselines: XML deserialize and JSON serialize timings.
        sw.Restart();
        SaveGame? gx = SaveSerializer.Deserialize<SaveGame>(new MemoryStream(xmlBytes, writable: false));
        Console.WriteLine($"XML deserialize (warm): {sw.ElapsedMilliseconds} ms");
        GC.KeepAlive(gx);

        // Verify JSON round trip.
        int failures = 0;
        SaveGame g2 = SaveJsonCodec.Deserialize(container);
        string jsonPet = PetInfo(g2);
        Console.WriteLine($"JSON->object locs={g2.locations?.Count} | {jsonPet}");
        if (jsonPet.Contains("displayName=[Dog]")) { failures++; Console.WriteLine("ASSERT FAIL: JSON path pet displayName is still the stale constructor name Dog"); }
        SaveGame g3 = SaveJsonCodec.Deserialize(xmlBytes);
        string legacyPet = PetInfo(g3);
        Console.WriteLine($"legacy XML->object locs={g3.locations?.Count} | {legacyPet}");
        if (legacyPet.Contains("displayName=[Dog]")) { failures++; Console.WriteLine("ASSERT FAIL: legacy XML path pet displayName is still 'Dog'"); }
        if (!jsonPet.Contains("petType=[Cat]") || !jsonPet.Contains("breed=[3]") || !legacyPet.Contains("petType=[Cat]") || !legacyPet.Contains("breed=[3]")) { failures++; Console.WriteLine("ASSERT FAIL: pet species/breed not preserved"); }

        // Hardware JSON save (werty, old-format JSON with enum names) through the new codec.
        string wertyPath = @"C:\Users\DreadLord\AppData\Local\Temp\opencode\json-hw1\saves\werty_457568966";
        if (File.Exists(wertyPath))
        {
            byte[] werty = File.ReadAllBytes(wertyPath);
            try
            {
                SaveGame gw = SaveJsonCodec.Deserialize(werty);
                Console.WriteLine($"werty (old-format SJ01 {werty.Length} B) -> object locs={gw.locations?.Count} name={gw.player?.Name} farm={gw.locations?.OfType<Farm>().FirstOrDefault()?.name?.Value}");
                if (gw.player?.Name != "asdfg") { failures++; Console.WriteLine("ASSERT FAIL: old-format SJ01 save did not load correctly"); }
            }
            catch (Exception ex) { failures++; Console.WriteLine("werty FAIL: " + ex.GetType().Name + ": " + ex.Message); }
        }

        // XML round-trip comparison: baseline XML (from the XML-deserialized object) vs XML from the JSON round-trip.
        static byte[] SerXml(SaveGame obj)
        {
            var ms = new MemoryStream();
            var settings = new System.Xml.XmlWriterSettings { CloseOutput = false };
            using (var xw = System.Xml.XmlWriter.Create(ms, settings))
            {
                xw.WriteStartDocument();
                SaveGame.serializer.Serialize(xw, obj);
                xw.WriteEndDocument();
                xw.Flush();
            }
            return ms.ToArray();
        }
        {
            PrepareForSerialize(g2);
            byte[] xa = SerXml(g);
            byte[] xb = SerXml(g2);
            bool eq = xa.AsSpan().SequenceEqual(xb);
            Console.WriteLine($"XML reserialize: baseline={xa.Length} B, json-roundtrip={xb.Length} B, byteEqual={eq}");
            if (!eq) { failures++; Console.WriteLine("ASSERT FAIL: JSON round-trip XML differs from baseline"); }
            File.WriteAllBytes(@"C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\json-fixes\xml-baseline.xml", xa);
            File.WriteAllBytes(@"C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\json-fixes\xml-jsonrt.xml", xb);
        }

        // Component benchmark.
        static long Median(List<long> v) { v.Sort(); return v[v.Count / 2]; }
        var tInflate = new List<long>();
        var tParseOnly = new List<long>();
        var tFull = new List<long>();
        var tSerJson = new List<long>();
        var tSerZlib = new List<long>();
        long allocParse = 0, allocFull = 0, allocInflate = 0;

        // Warm-up.
        _ = Ionic.Zlib.ZlibStream.UncompressBuffer(compressed);
        {
            var r0 = new JsonIn(payload, 0, payload.Length);
            _ = readMethod.Invoke(null, new object?[] { r0 });
        }
        _ = SaveJsonCodec.Deserialize(container);

        for (int i = 0; i < rounds; i++)
        {
            sw.Restart();
            byte[] inflated = Ionic.Zlib.ZlibStream.UncompressBuffer(compressed);
            tInflate.Add(sw.ElapsedMilliseconds);
            if (i == 0) Console.WriteLine($"  inflate cold-out bytes={inflated.Length} sha={Sha(inflated)}");

            long a0 = GC.GetAllocatedBytesForCurrentThread();
            sw.Restart();
            var jr = new JsonIn(payload, 0, payload.Length);
            object? o = readMethod.Invoke(null, new object?[] { jr });
            tParseOnly.Add(sw.ElapsedMilliseconds);
            allocParse = GC.GetAllocatedBytesForCurrentThread() - a0;
            GC.KeepAlive(o);

            a0 = GC.GetAllocatedBytesForCurrentThread();
            sw.Restart();
            SaveGame f = SaveJsonCodec.Deserialize(container);
            tFull.Add(sw.ElapsedMilliseconds);
            allocFull = GC.GetAllocatedBytesForCurrentThread() - a0;
            GC.KeepAlive(f);

            sw.Restart();
            byte[] j = SaveJsonCodec.Serialize(g, compress: false);
            tSerJson.Add(sw.ElapsedMilliseconds);
            GC.KeepAlive(j);
            sw.Restart();
            byte[] z = SaveJsonCodec.Serialize(g, compress: true);
            tSerZlib.Add(sw.ElapsedMilliseconds);
            GC.KeepAlive(z);
        }

        Console.WriteLine($"BENCH n={rounds} median ms: inflate={Median(tInflate)} | parse-only={Median(tParseOnly)} (ranges {string.Join(",", tParseOnly)}) | full-deser={Median(tFull)} (ranges {string.Join(",", tFull)}) | json-ser={Median(tSerJson)} | json+zlib-ser={Median(tSerZlib)}");
        Console.WriteLine($"ALLOC: parse-only={allocParse / 1024.0 / 1024.0:F1} MiB; full-deser={allocFull / 1024.0 / 1024.0:F1} MiB; payload={payload.Length / 1024.0 / 1024.0:F2} MiB");
        Console.WriteLine(failures == 0 ? "LOADBENCH_DONE (all assertions passed)" : $"LOADBENCH_DONE (FAILURES: {failures})");
        Environment.ExitCode = failures == 0 ? 0 : 1;
    }
}

