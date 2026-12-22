using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Xna.Framework.Content;
using StardewMAPI.Nx.ContentReaders;
using StardewValley.GameData.Characters;
using StardewValley.GameData.Locations;
using xTile;
using xTile.Tiles;

// Host harness for docs/research/asset-load-perf.md: models the content loads of Game1.loadForNewGame ->
// AddLocations (location maps + tilesheets) and SaveGame.loadDataToLocations -> characters (NPC sprites and
// portraits) using the real desktop Content folder, the compat MonoGame.Framework.dll and the generated
// ContentReaders.dll. No GraphicsDevice is needed: maps are loaded through xTile's TideReader, textures are
// decoded at the XNB payload level (decompress + payload copy; GPU texture create/upload is only on hardware).
//
//   dotnet run -c Release -- analyze        inventory: maps, tilesheets, character textures, sizes, decode costs
//   dotnet run -c Release -- verify         Tbin tilesheet scan vs real Map; payload equality vs LzxDecoderStream
//   dotnet run -c Release -- bench          prefetch (enabled) or baseline (STARDEWMAPI_XNB_PREFETCH=0) map loads
//   dotnet run -c Release -- decode-bench   decode throughput: reference stream path vs XnbPrefetch decoder
//   dotnet run -c Release -- stats          print the XnbPrefetch counters of this process

internal sealed class DummyServices : IServiceProvider
{
    public object? GetService(Type serviceType) => null;
}

internal sealed class ProbeContentManager : ContentManager
{
    private readonly string root;
    public readonly List<(string Name, double Ms)> Loads = new();
    public ProbeContentManager(string root) : base(new DummyServices(), root) { this.root = root; }

    protected override Stream OpenStream(string assetName)
    {
        string path = Path.Combine(root, assetName.Replace('\\', Path.DirectorySeparatorChar) + ".xnb");
        return File.OpenRead(path);
    }

    public new T Load<T>(string assetName)
    {
        long t0 = Stopwatch.GetTimestamp();
        T r = base.Load<T>(assetName);
        Loads.Add((assetName, (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency));
        return r;
    }
}

internal static class Program
{
    private const string DefaultContentRoot = @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Content";

    private static readonly string ContentRoot = Environment.GetEnvironmentVariable("ASSET_BENCH_CONTENT") is { Length: > 0 } envRoot
        ? envRoot
        : DefaultContentRoot;

    private static readonly Assembly MgAssembly = typeof(ContentManager).Assembly;
    private static readonly Type PrefetchType = MgAssembly.GetType("Microsoft.Xna.Framework.Content.XnbPrefetch", throwOnError: true)!;
    private static readonly MethodInfo DecodeXnbMethod = PrefetchType.GetMethod("DecodeXnbPayload", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo TryReadTilesheetsMethod = PrefetchType.GetMethod("TryReadMapTilesheets", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly Type LzxType = MgAssembly.GetType("Microsoft.Xna.Framework.Content.LzxDecoder", throwOnError: true)!;

    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "analyze";
        ContentReaderRegistration.Register();
        switch (mode)
        {
            case "analyze": return RunAnalyze();
            case "verify": return RunVerify();
            case "bench": return RunBench(args.Length > 1 ? args[1] : null);
            case "decode-bench": return RunDecodeBench();
            case "stats": Console.WriteLine(XnbPrefetch.GetStatsLine()); return 0;
            default:
                Console.WriteLine("modes: analyze | verify | bench [out.txt] | decode-bench | stats");
                return 2;
        }
    }

    // ---------------------------------------------------------------- helpers

    private static string XnbPath(string asset) => Path.Combine(ContentRoot, asset.Replace('\\', '/') + ".xnb");

    private static (long FileBytes, long DecompressedBytes, bool Compressed) HeaderStats(byte[] file)
    {
        bool compressed = file.Length >= 14 && (file[5] & 0xC0) != 0;
        int xnbLength = file.Length >= 10 ? BitConverter.ToInt32(file, 6) : file.Length;
        long decompressed = compressed && file.Length >= 14 ? BitConverter.ToInt32(file, 10) : xnbLength - 10;
        return (file.Length, decompressed, compressed);
    }

    private static List<string> BuildMapList(IDictionary<string, LocationData> locs)
    {
        var maps = new List<string> { "Maps\\Farm", "Maps\\Farm_Fishing", "Maps\\Farm_Foraging", "Maps\\Farm_Mining", "Maps\\Farm_Combat", "Maps\\Farm_FourCorners", "Maps\\Farm_Island" };
        foreach (var kv in locs)
        {
            string? mp = kv.Value.CreateOnLoad?.MapPath;
            if (!string.IsNullOrEmpty(mp) && !maps.Contains(mp)) maps.Add(mp);
        }
        return maps;
    }

    private static List<string> BuildExtraList(IDictionary<string, CharacterData> chars)
    {
        var extras = new List<string>();
        foreach (var kv in chars)
        {
            string tex = string.IsNullOrEmpty(kv.Value.TextureName) ? kv.Key : kv.Value.TextureName;
            foreach (string a in new[] { "Characters\\" + tex, "Portraits\\" + tex })
                if (!extras.Contains(a)) extras.Add(a);
        }
        return extras;
    }

    private static string StructuralHash(Map map)
    {
        var sb = new StringBuilder();
        sb.Append(map.DisplayWidth).Append('x').Append(map.DisplayHeight).Append('|');
        foreach (TileSheet ts in map.TileSheets)
            sb.Append(ts.Id).Append('=').Append(ts.ImageSource).Append('@').Append(ts.SheetSize.Width).Append('x').Append(ts.SheetSize.Height).Append(';');
        sb.Append('|');
        foreach (var layer in map.Layers)
            sb.Append(layer.Id).Append(':').Append(layer.LayerWidth).Append('x').Append(layer.LayerHeight).Append(';');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).Substring(0, 16);
    }

    // Decodes the compressed payload the way MonoGame's LzxDecoderStream does (chunk framing + LzxDecoder into
    // MemoryStream) through reflection, so the harness needs no reference to internals.
    private static byte[] RefDecodeXnb(byte[] file)
    {
        if (file.Length < 14 || file[0] != 'X' || file[1] != 'N' || file[2] != 'B') throw new InvalidDataException();
        int flags = file[5];
        int xnbLength = BitConverter.ToInt32(file, 6);
        if ((flags & 0x80) == 0)
            return file.AsSpan(10, xnbLength - 10).ToArray();
        int decompressedSize = BitConverter.ToInt32(file, 10);
        int compressedSize = xnbLength - 14;
        object dec = Activator.CreateInstance(LzxType, new object[] { 16 })!;
        var decompress = LzxType.GetMethod("Decompress")!;
        var output = new MemoryStream(decompressedSize);
        using var stream = new MemoryStream(file, 14, compressedSize, writable: false);
        long startPos = stream.Position, pos = startPos;
        while (pos - startPos < compressedSize)
        {
            int hi = stream.ReadByte(), lo = stream.ReadByte();
            int blockSize = (hi << 8) | lo;
            int frameSize = 0x8000;
            if (hi == 0xFF)
            {
                hi = lo; lo = stream.ReadByte();
                frameSize = (hi << 8) | lo;
                hi = stream.ReadByte(); lo = stream.ReadByte();
                blockSize = (hi << 8) | lo;
                pos += 5;
            }
            else pos += 2;
            if (blockSize == 0 || frameSize == 0) break;
            int rc = (int)decompress.Invoke(dec, new object[] { stream, blockSize, output, frameSize })!;
            if (rc != 0) throw new InvalidOperationException("lzx rc=" + rc);
            pos += blockSize;
            stream.Seek(pos, SeekOrigin.Begin);
        }
        if (output.Length != decompressedSize) throw new InvalidOperationException("length mismatch");
        return output.GetBuffer();
    }

    private static byte[]? PrefetchDecode(byte[] file) => (byte[]?)DecodeXnbMethod.Invoke(null, new object[] { file });

    private static (bool ok, List<string>? sheets) TryReadTilesheets(byte[] payload)
    {
        object?[] invokeArgs = { payload, null };
        bool ok = (bool)TryReadTilesheetsMethod.Invoke(null, invokeArgs)!;
        return (ok, (List<string>?)invokeArgs[1]);
    }

    // ---------------------------------------------------------------- analyze

    private static int RunAnalyze()
    {
        var cm = new ProbeContentManager(ContentRoot);
        var locs = cm.Load<Dictionary<string, LocationData>>("Data\\Locations");
        var chars = cm.Load<Dictionary<string, CharacterData>>("Data\\Characters");
        var maps = BuildMapList(locs);
        var extras = BuildExtraList(chars);

        // Maps: real xTile load with a fresh ContentManager per map (xTileContent is recreated on every load).
        double mapLoad1 = 0, mapLoad2 = 0;
        long mapFileBytes = 0, mapDecBytes = 0, mapCompressed = 0;
        var sheetCalls = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var mapBytes = new List<(string Map, byte[] File)>();
        for (int round = 1; round <= 2; round++)
        {
            foreach (string mp in maps)
            {
                string path = XnbPath(mp);
                if (!File.Exists(path)) continue;
                var xt = new ProbeContentManager(ContentRoot);
                Map map = xt.Load<Map>(mp);
                if (round == 1)
                {
                    mapLoad1 += xt.Loads[0].Ms;
                    byte[] file = File.ReadAllBytes(path);
                    var hs = HeaderStats(file);
                    mapFileBytes += hs.FileBytes; mapDecBytes += hs.DecompressedBytes; if (hs.Compressed) mapCompressed++;
                    mapBytes.Add((mp, file));
                    foreach (TileSheet ts in map.TileSheets)
                        sheetCalls[ts.ImageSource] = sheetCalls.GetValueOrDefault(ts.ImageSource) + 1;
                }
                else mapLoad2 += xt.Loads[0].Ms;
            }
        }

        // LZX-only decode time for the maps (pure decode, no Tbin parse / object allocation).
        foreach (var (_, file) in mapBytes.Take(8)) { if ((file[5] & 0xC0) != 0) RefDecodeXnb(file); }
        long t0 = Stopwatch.GetTimestamp();
        foreach (var (_, file) in mapBytes) { if ((file[5] & 0xC0) != 0) RefDecodeXnb(file); }
        double mapLzxMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;

        // Tilesheets / character textures: header stats + LZX decode time.
        double DecodeSet(IEnumerable<string> assets, out long fileBytes, out long decBytes, out int count, out int calls, out long compressedCount)
        {
            var files = new List<byte[]>();
            fileBytes = 0; decBytes = 0; count = 0; calls = 0; compressedCount = 0;
            foreach (string a in assets.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string path = XnbPath(a);
                if (!File.Exists(path)) continue;
                byte[] f = File.ReadAllBytes(path);
                var hs = HeaderStats(f);
                fileBytes += hs.FileBytes; decBytes += hs.DecompressedBytes; count++; calls += sheetCalls.TryGetValue(a, out int c) ? c : 0;
                if (hs.Compressed) { compressedCount++; files.Add(f); }
            }
            foreach (var f in files.Take(6)) RefDecodeXnb(f);
            long s = Stopwatch.GetTimestamp();
            foreach (var f in files) RefDecodeXnb(f);
            return (Stopwatch.GetTimestamp() - s) * 1000.0 / Stopwatch.Frequency;
        }

        double sheetLzxMs = DecodeSet(sheetCalls.Keys, out long sheetFile, out long sheetDec, out int sheetCount, out int sheetTotalCalls, out long sheetComp);
        double charLzxMs = DecodeSet(extras, out long charFile, out long charDec, out int charCount, out _, out long charComp);

        Console.WriteLine($"content root: {ContentRoot}");
        Console.WriteLine($"Data/Locations: {locs.Count} entries; locations created by loadForNewGame: {maps.Count} (79 CreateOnLoad + 7 built-in farm maps); Data/Characters: {chars.Count} entries");
        Console.WriteLine($"maps:       {maps.Count} assets, file={mapFileBytes:N0} B, compressed={mapCompressed}, decompressed={mapDecBytes:N0} B; host Load<Map> r1={mapLoad1:F1} ms r2={mapLoad2:F1} ms (LZX only {mapLzxMs:F1} ms => Tbin parse+alloc ~{mapLoad2 - mapLzxMs:F1} ms)");
        Console.WriteLine($"tilesheets: {sheetCount} distinct assets, {sheetTotalCalls} LoadTileSheet calls ({sheetTotalCalls - sheetCount} cache hits), file={sheetFile:N0} B, compressed={sheetComp}, decompressed={sheetDec:N0} B; host LZX {sheetLzxMs:F1} ms");
        Console.WriteLine($"characters: {charCount} distinct sprite/portrait assets (all Data/Characters entries present on disk), file={charFile:N0} B, compressed={charComp}, decompressed={charDec:N0} B; host LZX {charLzxMs:F1} ms");
        long totalDec = mapDecBytes + sheetDec + charDec;
        Console.WriteLine($"total decompressed XNB payload bytes requested by AddLocations + characters: {totalDec:N0} B ({totalDec / 1048576.0:F1} MiB); maps are re-decoded on every load, textures only on the first load");
        var top = sheetCalls.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key}={kv.Value}");
        Console.WriteLine("most requested tilesheets: " + string.Join(", ", top));
        return 0;
    }

    // ---------------------------------------------------------------- verify

    private static int RunVerify()
    {
        var cm = new ProbeContentManager(ContentRoot);
        var locs = cm.Load<Dictionary<string, LocationData>>("Data\\Locations");
        var chars = cm.Load<Dictionary<string, CharacterData>>("Data\\Characters");
        var maps = BuildMapList(locs);
        var extras = BuildExtraList(chars);

        // Tilesheet names discovered by the prefetch Tbin scan vs the real xTile TideReader load.
        var expectedSheets = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var scanSheets = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        int mapScanFailures = 0, mapSheetMismatch = 0;
        foreach (string mp in maps)
        {
            byte[] file = File.ReadAllBytes(XnbPath(mp));
            byte[]? payload = PrefetchDecode(file);
            if (payload == null) { mapScanFailures++; continue; }
            var (ok, sheets) = TryReadTilesheets(payload);
            if (!ok || sheets == null) { mapScanFailures++; continue; }
            string dir = mp.Contains('\\') ? mp.Substring(0, mp.LastIndexOf('\\')) : "";
            var scanned = new HashSet<string>(sheets.Select(s => (dir.Length == 0 ? "" : dir + "\\") + s.Replace('/', '\\')), StringComparer.OrdinalIgnoreCase);
            var xt = new ProbeContentManager(ContentRoot);
            Map map = xt.Load<Map>(mp);
            var actual = new HashSet<string>(map.TileSheets.Select(t => t.ImageSource), StringComparer.OrdinalIgnoreCase);
            if (!scanned.SetEquals(actual)) { mapSheetMismatch++; Console.WriteLine($"  sheet mismatch {mp}: scan=[{string.Join(",", scanned)}] actual=[{string.Join(",", actual)}]"); }
            foreach (string s in actual) expectedSheets.Add(s);
            foreach (string s in scanned) scanSheets.Add(s);
        }
        Console.WriteLine($"maps={maps.Count} scanFailures={mapScanFailures} sheetMismatch={mapSheetMismatch} sheetsFromScan={scanSheets.Count} sheetsFromLoad={expectedSheets.Count}");

        // Payload byte equality: prefetch decoder vs reference LzxDecoderStream-style decode.
        var allAssets = new List<string>(maps);
        allAssets.AddRange(expectedSheets);
        allAssets.AddRange(extras);
        foreach (string s in expectedSheets.Concat(extras).ToList())
        {
            foreach (string suffix in new[] { ".ru-RU", "_international", ".de-DE", ".ja-JP" })
            {
                string candidate = s + suffix;
                if (File.Exists(XnbPath(candidate))) allAssets.Add(candidate);
            }
        }

        int equal = 0, missing = 0, mismatches = 0, uncompressed = 0;
        long bytesOut = 0;
        foreach (string asset in allAssets.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string path = XnbPath(asset);
            if (!File.Exists(path)) { missing++; continue; }
            byte[] file = File.ReadAllBytes(path);
            byte[]? payload = PrefetchDecode(file);
            if ((file[5] & 0xC0) == 0)
            {
                uncompressed++;
                if (payload != null) { Console.WriteLine($"  unexpected payload for uncompressed {asset}"); mismatches++; }
                continue;
            }
            byte[] reference = RefDecodeXnb(file);
            if (payload == null || payload.Length != reference.Length || !payload.AsSpan().SequenceEqual(reference))
            {
                mismatches++;
                Console.WriteLine($"  payload mismatch {asset} (payload={(payload?.Length.ToString() ?? "null")} ref={reference.Length})");
            }
            else { equal++; bytesOut += payload.Length; }
        }
        Console.WriteLine($"payloadCompare: assets={allAssets.Distinct(StringComparer.OrdinalIgnoreCase).Count()} equal={equal} uncompressed={uncompressed} missing={missing} mismatches={mismatches} bytesOut={bytesOut}");
        bool pass = mapScanFailures == 0 && mapSheetMismatch == 0 && mismatches == 0;
        Console.WriteLine($"RESULT: {(pass ? "PASS" : "FAIL")}");
        return pass ? 0 : 1;
    }

    // ---------------------------------------------------------------- bench

    private static int RunBench(string? outFile)
    {
        var cm = new ProbeContentManager(ContentRoot);
        var locs = cm.Load<Dictionary<string, LocationData>>("Data\\Locations");
        var chars = cm.Load<Dictionary<string, CharacterData>>("Data\\Characters");
        var maps = BuildMapList(locs);
        var extras = BuildExtraList(chars);

        Console.WriteLine($"prefetch enabled: {XnbPrefetch.IsEnabled}");
        double prefetchWallMs = 0;
        if (XnbPrefetch.IsEnabled)
        {
            long t0 = Stopwatch.GetTimestamp();
            bool started = XnbPrefetch.ScheduleContentLoad(ContentRoot, maps.ToArray(), extras.ToArray(), null);
            bool idle = XnbPrefetch.WaitIdle(120000);
            prefetchWallMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            Console.WriteLine($"prefetch: started={started} idle={idle} wall={prefetchWallMs:F1}ms");
            Console.WriteLine(XnbPrefetch.GetStatsLine());
        }

        // Simulated load: fresh ContentManager per map (xTileContent is recreated on every load), three rounds.
        double r1 = 0, r2 = 0, r3 = 0;
        var hashes = new List<string>();
        for (int round = 1; round <= 3; round++)
        {
            double total = 0;
            foreach (string mp in maps)
            {
                var xt = new ProbeContentManager(ContentRoot);
                Map map = xt.Load<Map>(mp);
                total += xt.Loads[0].Ms;
                if (round == 1) hashes.Add(StructuralHash(map));
            }
            if (round == 1) r1 = total; else if (round == 2) r2 = total; else r3 = total;
        }
        string allHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", hashes)))).Substring(0, 16);
        Console.WriteLine($"maps={maps.Count} load r1={r1:F1}ms r2={r2:F1}ms r3={r3:F1}ms structuralHash={allHash}");
        Console.WriteLine(XnbPrefetch.GetStatsLine());
        outFile ??= Environment.GetEnvironmentVariable("ASSET_BENCH_OUT");
        if (!string.IsNullOrEmpty(outFile))
            File.WriteAllText(outFile, $"enabled={XnbPrefetch.IsEnabled} prefetchMs={prefetchWallMs:F1} r1={r1:F1} r2={r2:F1} r3={r3:F1} hash={allHash}\n{XnbPrefetch.GetStatsLine()}\n");
        return 0;
    }

    // ---------------------------------------------------------------- decode-bench

    private static int RunDecodeBench()
    {
        var cm = new ProbeContentManager(ContentRoot);
        var locs = cm.Load<Dictionary<string, LocationData>>("Data\\Locations");
        var chars = cm.Load<Dictionary<string, CharacterData>>("Data\\Characters");
        var maps = BuildMapList(locs);
        var extras = BuildExtraList(chars);
        var assets = new List<string>(maps);
        var sheetSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string mp in maps)
        {
            byte[] file = File.ReadAllBytes(XnbPath(mp));
            byte[]? payload = PrefetchDecode(file);
            if (payload == null) continue;
            var (ok, sheets) = TryReadTilesheets(payload);
            if (!ok || sheets == null) continue;
            string dir = mp.Contains('\\') ? mp.Substring(0, mp.LastIndexOf('\\')) : "";
            foreach (string s in sheets)
                sheetSet.Add((dir.Length == 0 ? "" : dir + "\\") + s.Replace('/', '\\'));
        }
        assets.AddRange(sheetSet);
        assets.AddRange(extras);
        var files = assets.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(a => XnbPath(a))
            .Where(File.Exists)
            .Select(path => File.ReadAllBytes(path))
            .Where(f => (f[5] & 0xC0) != 0)
            .ToList();

        foreach (var f in files.Take(8)) { RefDecodeXnb(f); PrefetchDecode(f); }
        double bestRef = double.MaxValue, bestPrefetch = double.MaxValue;
        long outBytes = 0;
        for (int round = 0; round < 4; round++)
        {
            long t0 = Stopwatch.GetTimestamp();
            long bytes1 = 0;
            foreach (var f in files) bytes1 += RefDecodeXnb(f).Length;
            double refMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            t0 = Stopwatch.GetTimestamp();
            long bytes2 = 0;
            foreach (var f in files) bytes2 += PrefetchDecode(f)!.Length;
            double pfMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (bytes1 != bytes2) { Console.WriteLine("byte mismatch"); return 1; }
            if (refMs < bestRef) bestRef = refMs;
            if (pfMs < bestPrefetch) { bestPrefetch = pfMs; outBytes = bytes2; }
        }
        Console.WriteLine($"decode-bench: assets={files.Count} compressed, bytesOut={outBytes} B; reference LzxDecoderStream path={bestRef:F1} ms, XnbPrefetch decoder={bestPrefetch:F1} ms (host; both run the same LZX decoder)");
        return 0;
    }
}
