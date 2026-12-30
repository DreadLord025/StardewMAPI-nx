using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework.Content;
using StardewMAPI.Nx.ModContent;
using xTile.Display;
using xTile.Tiles;
using Xunit;

namespace StardewMAPI.Nx.ModContent.Tests;

public sealed class ContentCacheTuningTests
{
    private static object? _heldObject;
    private static FakeDisposable? _heldDisposable;

    [Fact]
    public void EvictUnreferencedAssets_EvictsOnlyUnreferencedEntries_AndRestoresReferencedOnes()
    {
        var cm = new TestContentManager();
        PopulateCandidates(cm);

        // Asset names are normalized like ContentManager.Load (backslashes -> slashes, case-insensitive keys).
        int evicted = cm.EvictUnreferencedAssets(
            ["gone/one", "gone/two", "gone\\disposable", "kept/static", "KEPT\\DISPOSABLE", "missing/key"],
            typeof(object));

        Assert.Equal(3, evicted);
        Assert.NotNull(cm.Get("kept/static"));
        Assert.NotNull(cm.Get("kept/disposable"));
        Assert.Null(cm.Get("gone/one"));
        Assert.Null(cm.Get("gone/two"));
        Assert.Null(cm.Get("gone/disposable"));
        Assert.Same(_heldObject, cm.Get("kept/static"));
        Assert.Same(_heldDisposable, cm.Get("kept/disposable"));

        // Non-IDisposable/dropped objects are only removed from the cache: no explicit Dispose happens here
        // (Texture2D native resources are released by their finalizer pump, see ContentEviction).
        Assert.Equal(0, _heldDisposable!.DisposeCalls);

        _heldObject = null;
        _heldDisposable = null;
    }

    [Fact]
    public void EvictUnreferencedAssets_FiltersByAssetType()
    {
        var cm = new TestContentManager();
        PopulateTyped(cm);

        Assert.Equal(1, cm.EvictUnreferencedAssets(["type/a", "type/b"], typeof(FakeTypeA)));
        Assert.Null(cm.Get("type/a"));
        Assert.NotNull(cm.Get("type/b"));

        Assert.Equal(1, cm.EvictUnreferencedAssets(["type/b"], typeof(FakeTypeB)));
        Assert.Null(cm.Get("type/b"));
    }

    [Fact]
    public void SweepIdleAssets_FirstSweepOnlyObserves_LaterSweepsEvictIdleUnreferencedEntries()
    {
        var cm = new TestContentManager();
        PopulateSweepCandidates(cm);
        var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "protected/idle" };

        // Selection and eviction are separate calls (so the selection frame holds no asset values while the
        // weak-reference GC runs). The first sweep only records which keys are cached.
        List<string> firstKeys = cm.SelectIdleAssets(typeof(object), protectedNames, extraCandidates: null, maxCandidates: 16, out int scanned);
        Assert.Empty(firstKeys);
        Assert.Equal(0, cm.EvictUnreferencedAssets(firstKeys, typeof(object)));
        Assert.Equal(4, scanned);
        Assert.NotNull(cm.Get("idle/unreferenced"));
        Assert.NotNull(cm.Get("idle/referenced"));

        List<string> secondKeys = cm.SelectIdleAssets(typeof(object), protectedNames, extraCandidates: null, maxCandidates: 16, out scanned);
        Assert.Equal(3, secondKeys.Count); // idle/unreferenced, idle/referenced, idle/text (protected/idle is never selected)
        Assert.Equal(1, cm.EvictUnreferencedAssets(secondKeys, typeof(object)));
        Assert.Equal(4, scanned);
        Assert.Null(cm.Get("idle/unreferenced"));
        Assert.NotNull(cm.Get("idle/referenced"));       // still referenced outside the cache
        Assert.NotNull(cm.Get("idle/text"));             // interned string literal stays rooted
        Assert.NotNull(cm.Get("protected/idle"));        // protected name is never considered

        // Extra candidates are tested immediately, even on the first sweep for a new key.
        PutFreshObject(cm, "extra/one");
        List<string> extraKeys = cm.SelectIdleAssets(typeof(object), protectedNames, extraCandidates: ["extra/one", "protected/idle"], maxCandidates: 16, out _);
        Assert.Equal("extra/one", extraKeys[0]); // extra candidates are tested first
        Assert.DoesNotContain("protected/idle", extraKeys);
        Assert.Equal(1, cm.EvictUnreferencedAssets(["extra/one"], typeof(object)));
        Assert.Null(cm.Get("extra/one"));
        Assert.NotNull(cm.Get("protected/idle"));

        // maxCandidates bounds how many entries are tested per sweep; alive entries stay cached and are tested
        // again, so the loop needs a few sweeps to drain the 5 unreferenced bulk entries two at a time.
        PopulateBulk(cm, 5);
        cm.EvictUnreferencedAssets(cm.SelectIdleAssets(typeof(object), protectedNames, null, maxCandidates: 16, out _), typeof(object)); // observe sweep
        int bulkEvicted = 0;
        for (int i = 0; i < 12 && bulkEvicted < 5; i++)
        {
            List<string> keys = cm.SelectIdleAssets(typeof(object), protectedNames, null, maxCandidates: 2, out _);
            Assert.True(keys.Count <= 2);
            bulkEvicted += cm.EvictUnreferencedAssets(keys, typeof(object));
        }

        Assert.Equal(5, bulkEvicted);
        Assert.DoesNotContain(cm.SelectIdleAssets(typeof(object), protectedNames, null, maxCandidates: 16, out _), k => k.StartsWith("bulk/", StringComparison.Ordinal));

        _heldObject = null;
        _heldDisposable = null;
    }

    [Fact]
    public void ContentEviction_QueuesFinalizedResources_AndPumpsThemOnTheCallingThread()
    {
        int pumped = ContentEviction.Pump(); // drain anything queued by earlier tests
        Assert.True(pumped >= 0);

        var a = new FakeDisposable();
        var b = new FakeDisposable();
        int mainThread = Environment.CurrentManagedThreadId;
        var enqueueThread = new Thread(() =>
        {
            ContentEviction.EnqueueFinalized(a);
            ContentEviction.EnqueueFinalized(b);
        });
        enqueueThread.Start();
        enqueueThread.Join();

        Assert.True(ContentEviction.HasPendingDisposals);
        Assert.Equal(2, ContentEviction.Pump());
        Assert.Equal(1, a.DisposeCalls);
        Assert.Equal(1, b.DisposeCalls);
        Assert.Equal(mainThread, a.DisposedOnThread);
        Assert.Equal(mainThread, b.DisposedOnThread);
        Assert.False(ContentEviction.HasPendingDisposals);
        Assert.Equal(0, ContentEviction.Pump());
    }

    [Fact]
    public void Tick_OnMapChange_ReleasesOtherMapsTilesheets_PreloadsCurrentMap_AndSweepsAfterReleaseTrigger()
    {
        // Configure the helper before its first Tick (static initialization reads the environment once).
        Environment.SetEnvironmentVariable("STARDEWMAPI_CONTENT_CACHE_INTERVAL_MS", "100");
        Environment.SetEnvironmentVariable("STARDEWMAPI_CONTENT_CACHE_RELEASE", "3");
        Environment.SetEnvironmentVariable("STARDEWMAPI_CONTENT_CACHE_MAX", "8");
        Environment.SetEnvironmentVariable("STARDEWMAPI_CONTENT_CACHE_PCT", "100"); // 100% = never pressure-triggered

        // Null inputs are ignored (title screen / before LoadContent) and must never throw.
        ContentCacheTuning.Tick(null, null, null, 3);

        var oldMap = new xTile.Map();
        TileSheet oldA = AddSheet(oldMap, "Maps/old_a");
        TileSheet oldB = AddSheet(oldMap, "Maps/old_b");
        TileSheet oldShared = AddSheet(oldMap, "Maps/shared");
        var currentMap = new xTile.Map();
        TileSheet curShared = AddSheet(currentMap, "Maps/shared");
        TileSheet curC = AddSheet(currentMap, "Maps/cur_c");

        var device = new XnaDisplayDevice();
        device.LoadTileSheet(oldA);
        device.LoadTileSheet(oldB);
        device.LoadTileSheet(oldShared);

        var content = new TestContentManager();
        content.Put("Maps/old_a", "cached-a");
        content.Put("Maps/cur_c", "cached-c");

        Thread.Sleep(150); // let the 100 ms first-sweep cooldown elapse

        string log = CaptureError(() => ContentCacheTuning.Tick(currentMap, device, content, 3));

        // Old map's sheets are different TileSheet instances than the current map's sheets, so all three are
        // released from the display device; the current map's sheets are preloaded; names used by the current
        // map stay protected (only old_a and old_b become eviction candidates).
        Assert.Equal(3, device.DisposeCalls);
        Assert.Equal(1, device.PreloadCalls);
        Assert.Equal(2, device.PreloadSheetLoads); // curShared + curC were not bound yet
        Assert.Contains("content-cache: map-change releasedSheets=3 newCandidates=2 pending=2", log, StringComparison.Ordinal);

        // 2 new candidates < release trigger 3 -> no sweep yet.
        Assert.DoesNotContain("content-cache: sweep", log, StringComparison.Ordinal);

        // Switch to a one-sheet map: 2 more released candidates push the pending count to >= 3 -> the sweep runs
        // (no Texture2D entries in this test cache, so nothing is evicted, but the sweep path and log are exercised).
        var nextMap = new xTile.Map();
        AddSheet(nextMap, "Maps/cur_c");
        Thread.Sleep(150);
        string secondLog = CaptureError(() => ContentCacheTuning.Tick(nextMap, device, content, 3));
        Assert.Contains("content-cache: sweep trigger=released newlib=n/a threshold=100% evicted=0 scanned=2 cached=2", secondLog, StringComparison.Ordinal);

        // gameMode != playing: map changes are still handled, sweeps are not.
        var quietMap = new xTile.Map();
        AddSheet(quietMap, "Maps/quiet");
        Thread.Sleep(150);
        string loadingLog = CaptureError(() => ContentCacheTuning.Tick(quietMap, device, content, 6));
        Assert.DoesNotContain("content-cache: sweep", loadingLog, StringComparison.Ordinal);

        // Kill switch: once disabled nothing is released or logged.
        ContentCacheTuning.Tick(null, null, null, 0); // no-op, already initialized
    }

    [Fact]
    public void EvictUnreferencedAssets_RestoredDisposable_RemainsRegisteredForUnload()
    {
        var cm = new TestContentManager();
        var held = new FakeDisposable();
        cm.Put("kept/disposable", held);
        typeof(ContentManager)
            .GetMethod("RecordDisposable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(cm, [held]);

        int evicted = cm.EvictUnreferencedAssets(["kept/disposable"], typeof(object));

        Assert.Equal(0, evicted);
        Assert.Same(held, cm.Get("kept/disposable"));
        Assert.Equal(0, held.DisposeCalls);

        cm.Unload();
        Assert.Equal(1, held.DisposeCalls);
        Assert.Null(cm.Get("kept/disposable"));
    }

    [Fact]
    public void ContentEviction_ConcurrentEnqueueAndPump_DisposesEveryResource()
    {
        ContentEviction.Pump();
        const int count = 4000;
        var resources = new FakeDisposable[count];
        for (int i = 0; i < count; i++)
            resources[i] = new FakeDisposable();

        var producer = new Thread(() =>
        {
            for (int i = 0; i < count; i++)
                ContentEviction.EnqueueFinalized(resources[i]);
        });
        producer.Start();
        while (producer.IsAlive)
            ContentEviction.Pump();
        producer.Join();
        ContentEviction.Pump();

        Assert.False(ContentEviction.HasPendingDisposals);
        Assert.All(resources, r => Assert.Equal(1, r.DisposeCalls));
    }

    [Fact]
    public void SelectIdleAssets_CapsExtraCandidates_ProtectsLocalizedKeys_AndExpandsReleasedNames()
    {
        var cm = new TestContentManager();
        cm.Put("Maps/spring_town", "base");
        cm.Put("Maps/spring_town.ru-RU", "ru");
        cm.Put("Maps/spring_town.de-DE", "de");
        var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Maps/spring_town" };

        cm.SelectIdleAssets(typeof(string), protectedNames, null, 16, out _); // observe sweep
        List<string> protectedKeys = cm.SelectIdleAssets(typeof(string), protectedNames, null, 16, out _);
        Assert.DoesNotContain("Maps/spring_town", protectedKeys);
        Assert.DoesNotContain("Maps/spring_town.ru-RU", protectedKeys);
        Assert.DoesNotContain("Maps/spring_town.de-DE", protectedKeys);

        // Released base name matches localized cache keys; extras obey maxCandidates.
        var localized = new TestContentManager();
        localized.Put("Maps/spring_town.ru-RU", "ru");
        localized.Put("Maps/spring_town.de-DE", "de");
        localized.Put("Maps/other", "other");
        List<string> expanded = localized.SelectIdleAssets(typeof(string), null, ["Maps/spring_town"], 1, out _);
        Assert.Single(expanded);
        Assert.StartsWith("Maps/spring_town.", expanded[0], StringComparison.OrdinalIgnoreCase);

        // 10 extra candidates with maxCandidates = 2 -> at most 2 candidates in one sweep.
        var cap = new TestContentManager();
        var extras = new List<string>();
        for (int i = 0; i < 10; i++)
        {
            string key = "extra/" + i;
            cap.Put(key, "v" + i);
            extras.Add(key);
        }
        List<string> capped = cap.SelectIdleAssets(typeof(string), null, extras, 2, out _);
        Assert.True(capped.Count <= 2, $"expected <= 2 candidates, got {capped.Count}");
        Assert.Equal(2, capped.Count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PopulateCandidates(TestContentManager cm)
    {
        cm.Put("gone/one", new object());
        cm.Put("gone/two", new object());
        cm.Put("gone/disposable", new FakeDisposable());
        _heldObject = new object();
        _heldDisposable = new FakeDisposable();
        cm.Put("kept/static", _heldObject);
        cm.Put("kept/disposable", _heldDisposable);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PopulateTyped(TestContentManager cm)
    {
        cm.Put("type/a", new FakeTypeA());
        cm.Put("type/b", new FakeTypeB());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PopulateSweepCandidates(TestContentManager cm)
    {
        cm.Put("idle/unreferenced", new object());
        cm.Put("protected/idle", new object());
        _heldObject = new object();
        cm.Put("idle/referenced", _heldObject);
        cm.Put("idle/text", "a string asset");
        _heldDisposable = null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PutFreshObject(TestContentManager cm, string key)
    {
        // The object is created in this frame so no test-method stack slot can keep it alive during the GC.
        cm.Put(key, new object());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PopulateBulk(TestContentManager cm, int count)
    {
        for (int i = 0; i < count; i++)
        {
            cm.Put("bulk/" + i, new object());
        }
    }

    private static TileSheet AddSheet(xTile.Map map, string source)
    {
        var sheet = new TileSheet(source);
        map.AddTileSheet(sheet);
        return sheet;
    }

    private static string CaptureError(Action action)
    {
        TextWriter original = Console.Error;
        using var writer = new StringWriter();
        Console.SetError(writer);
        try
        {
            action();
        }
        finally
        {
            Console.SetError(original);
        }

        return writer.ToString();
    }

    private sealed class FakeTypeA
    {
    }

    private sealed class FakeTypeB
    {
    }

    private sealed class FakeDisposable : IDisposable
    {
        public int DisposeCalls { get; private set; }

        public int DisposedOnThread { get; private set; }

        public void Dispose()
        {
            DisposeCalls++;
            DisposedOnThread = Environment.CurrentManagedThreadId;
        }
    }

    /// <summary>Minimal ContentManager subclass exposing LoadedAssets for cache tests (no XNB I/O, no GPU).</summary>
    private sealed class TestContentManager : ContentManager
    {
        public TestContentManager()
            : base(new EmptyServices())
        {
        }

        public void Put(string key, object value)
        {
            LoadedAssets[key] = value;
        }

        public object? Get(string key)
        {
            return LoadedAssets.TryGetValue(key, out object? value) ? value : null;
        }

        private sealed class EmptyServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
