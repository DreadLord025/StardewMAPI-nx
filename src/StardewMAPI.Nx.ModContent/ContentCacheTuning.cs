using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using xTile.Display;
using xTile.Tiles;

namespace StardewMAPI.Nx.ModContent;

/// <summary>
/// Generic content-cache tuning hooked into <c>Game1.Update</c> by the GamePatcher <c>content-cache</c>
/// pass: lazy tilesheet eviction on location changes plus a pressure-triggered sweep of idle,
/// unreferenced <see cref="Texture2D"/> assets from the game content cache.
/// </summary>
/// <remarks>
/// <para>
/// Tilesheet textures are loaded lazily by the patched xTile <c>XnaDisplayDevice</c> (first draw of a
/// sheet instead of at <c>GameLocation.loadMap</c>), so creating the world no longer uploads the
/// tilesheets of every location. When <c>Game1.currentLocation</c>'s map changes, this helper drops the
/// display device's references to tilesheets that do not belong to the current map and remembers their
/// asset names. Nothing is disposed here: the content cache still holds the textures, so revisiting a
/// location is a plain cache hit.
/// </para>
/// <para>
/// When newlib memory pressure is high (launcher probe <c>stmapi_mem_newlib_used_mb</c>/<c>_total_mb</c>,
/// default threshold 78 % of the libnx heap) or enough sheets were released since the last sweep, a sweep
/// asks the content manager to select idle cache entries (<see cref="ContentManager.SelectIdleAssets"/>,
/// in a first call whose frame holds cache values) and then evict the unreferenced ones in a separate call
/// (<see cref="ContentManager.EvictUnreferencedAssets"/>): every candidate is removed from the cache and
/// tested through a weak reference after a GC; entries still referenced by game state, mods or the current map
/// are restored untouched, unreferenced ones stay removed and reload through the normal SMAPI/Content
/// Patcher pipeline on the next load. Sweeps only run while the game is in the playing mode, with a
/// cooldown and exponential backoff, and are disabled by <c>STARDEWMAPI_CONTENT_CACHE=0</c>.
/// </para>
/// </remarks>
public static class ContentCacheTuning
{
    private const int PlayingGameMode = 3;
    private const int DefaultPressurePct = 78;
    private const int DefaultMaxCandidates = 24;
    private const int DefaultReleaseTrigger = 24;
    private const int DefaultBaseIntervalMs = 6000;
    private const int MaxSweepIntervalMs = 120000;
    private const int MaxPendingReleasedNames = 512;

    private static bool _initialized;
    private static bool _enabled;
    private static bool _log = true;
    private static int _pressurePct = DefaultPressurePct;
    private static int _maxCandidates = DefaultMaxCandidates;
    private static int _releaseTrigger = DefaultReleaseTrigger;
    private static int _baseIntervalMs = DefaultBaseIntervalMs;
    private static int _sweepIntervalMs = DefaultBaseIntervalMs;

    private static xTile.Map? _lastMap;
    private static long _nextSweepAt;
    private static int _probeState;
    private static int _lastUsedMb;
    private static int _lastTotalMb;

    private static readonly HashSet<TileSheet> KeepSheets = new();
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> ReleasedNames = new();
    private static readonly HashSet<string> ReleasedSet = new(StringComparer.OrdinalIgnoreCase);

    private static long _mapsChanged;
    private static long _sheetsReleased;
    private static long _sweeps;
    private static long _evicted;

    /// <summary>
    /// Per-frame entry point called from <c>Game1.Update</c> (via the GamePatcher-emitted
    /// <c>StardewMAPI.Nx.Diagnostics.ContentCacheHook.Tick()</c>). Never throws.
    /// </summary>
    /// <param name="currentMap">The current location's map (<c>Game1.currentLocation.map</c>); may be <see langword="null"/>.</param>
    /// <param name="device">The game display device (<c>Game1.mapDisplayDevice</c>).</param>
    /// <param name="content">The game content manager (<c>Game1.content</c>).</param>
    /// <param name="gameMode">The game mode value (<c>Game1.gameMode</c>); sweeps only run in the playing mode.</param>
    public static void Tick(xTile.Map? currentMap, IDisplayDevice? device, ContentManager? content, int gameMode)
    {
        try
        {
            // Drain textures whose GC finalizer ran (deferred disposal on this thread).
            ContentEviction.Pump();
            if (currentMap == null || content == null)
            {
                // Title screen / between locations: forget the previous map so the next location re-runs the
                // map-change eviction/preload even when it is the same Map instance as before, and drop the
                // per-session release/backoff state so a new save does not inherit it.
                _lastMap = null;
                if (_initialized)
                    ResetSessionState();
                return;
            }

            if (!_initialized)
                Initialize();
            if (!_enabled)
                return;

            if (!ReferenceEquals(currentMap, _lastMap))
            {
                try
                {
                    OnMapChanged(currentMap, device);
                    _lastMap = currentMap;
                }
                catch (Exception ex)
                {
                    // Do not latch _lastMap: retry the release/preload on the next frame.
                    _lastMap = null;
                    if (_log)
                        Log($"content-cache: map-change failed: {ex.GetType().Name}: {ex.Message}");
                    return;
                }
            }

            if (gameMode != PlayingGameMode)
                return;

            long now = Environment.TickCount64;
            if (now < _nextSweepAt)
                return;

            bool pressure = IsUnderPressure();
            bool releasedDue = ReleasedNames.Count >= _releaseTrigger;
            if (!pressure && !releasedDue)
                return;

            Sweep(currentMap, content, pressure, now);
        }
        catch (Exception ex)
        {
            // Content-cache tuning must never disturb the game loop, but failures should be visible.
            _lastMap = null;
            if (_log)
            {
                try { Log($"content-cache: tick failed: {ex.GetType().Name}: {ex.Message}"); }
                catch { }
            }
        }
    }

    private static void ResetSessionState()
    {
        _lastMap = null;
        KeepSheets.Clear();
        ProtectedNames.Clear();
        ReleasedNames.Clear();
        ReleasedSet.Clear();
        _sweepIntervalMs = _baseIntervalMs;
        _nextSweepAt = Environment.TickCount64 + _baseIntervalMs;
    }

    private static void Initialize()
    {
        _initialized = true;
        _enabled = ReadFlag("STARDEWMAPI_CONTENT_CACHE", true);
        _log = ReadFlag("STARDEWMAPI_CONTENT_CACHE_LOG", true);
        _pressurePct = ReadInt("STARDEWMAPI_CONTENT_CACHE_PCT", DefaultPressurePct, 1, 100);
        _maxCandidates = ReadInt("STARDEWMAPI_CONTENT_CACHE_MAX", DefaultMaxCandidates, 1, 512);
        _releaseTrigger = ReadInt("STARDEWMAPI_CONTENT_CACHE_RELEASE", DefaultReleaseTrigger, 1, 512);
        _baseIntervalMs = ReadInt("STARDEWMAPI_CONTENT_CACHE_INTERVAL_MS", DefaultBaseIntervalMs, 100, 600000);
        _sweepIntervalMs = _baseIntervalMs;
        _nextSweepAt = Environment.TickCount64 + _baseIntervalMs;
    }

    /// <summary>Drops the display device's references to tilesheets of every map except the current one, then binds the current map's sheets.</summary>
    private static void OnMapChanged(xTile.Map currentMap, IDisplayDevice? device)
    {
        _mapsChanged++;
        if (device is not XnaDisplayDevice xdev)
            return;

        KeepSheets.Clear();
        ProtectedNames.Clear();
        foreach (TileSheet sheet in currentMap.TileSheets)
        {
            KeepSheets.Add(sheet);
            string? source = sheet.ImageSource;
            if (!string.IsNullOrEmpty(source))
                ProtectedNames.Add(Normalize(source));
        }

        TileSheet[]? loaded = xdev.GetLoadedTileSheets();
        int removed = 0;
        int newCandidates = 0;
        if (loaded != null)
        {
            foreach (TileSheet sheet in loaded)
            {
                if (KeepSheets.Contains(sheet))
                    continue;

                xdev.DisposeTileSheet(sheet);
                removed++;

                string? source = sheet.ImageSource;
                if (string.IsNullOrEmpty(source))
                    continue;
                string name = Normalize(source);
                if (ProtectedNames.Contains(name))
                    continue;
                if (ReleasedNames.Count >= MaxPendingReleasedNames)
                {
                    if (_log)
                        Log($"content-cache: released-name queue full ({MaxPendingReleasedNames}); dropping '{name}'");
                    continue;
                }
                if (ReleasedSet.Add(name))
                {
                    newCandidates++;
                    ReleasedNames.Add(name);
                }
            }
        }

        // Bind the current location's tilesheets now (called from Draw entry, before any SpriteBatch work),
        // so the first drawn tile of the new map is a plain cache hit instead of a load inside DrawWorld.
        xdev.PreloadTileSheets(currentMap);

        if (removed > 0)
        {
            _sheetsReleased += removed;
            if (_log && newCandidates > 0)
                Log($"content-cache: map-change releasedSheets={removed} newCandidates={newCandidates} pending={ReleasedNames.Count} totalReleased={_sheetsReleased} maps={_mapsChanged}");
        }
    }

    private static bool IsUnderPressure()
    {
        if (_probeState < 0)
            return false;

        try
        {
            int used = stmapi_mem_newlib_used_mb();
            int total = stmapi_mem_newlib_total_mb();
            _probeState = 1;
            _lastUsedMb = used;
            _lastTotalMb = total;
            if (used < 0 || total <= 0)
                return false;
            return (long)used * 100 >= (long)total * _pressurePct;
        }
        catch (Exception)
        {
            // Desktop host / emulator: the launcher symbol does not exist; the release-count trigger still works.
            _probeState = -1;
            return false;
        }
    }

    private static void Sweep(xTile.Map currentMap, ContentManager content, bool pressure, long now)
    {
        // The current map's tilesheets are protected even before their lazy first draw loads them.
        ProtectedNames.Clear();
        foreach (TileSheet sheet in currentMap.TileSheets)
        {
            string? source = sheet.ImageSource;
            if (!string.IsNullOrEmpty(source))
                ProtectedNames.Add(Normalize(source));
        }

        long start = Environment.TickCount64;
        // Selection and weak-reference eviction are separate calls: SelectIdleAssets' frame (which reads cache
        // values) is gone before EvictUnreferencedAssets runs its GC, so only real external references keep a
        // candidate alive (no stale stack slot of the selection loop can pin a texture).
        // Only a bounded slice of the released names is offered per sweep: SelectIdleAssets enforces the
        // combined maxCandidates cap too, and any names not offered here stay queued for the next sweep.
        List<string> offered = new();
        for (int i = 0; i < ReleasedNames.Count && offered.Count < _maxCandidates; i++)
            offered.Add(ReleasedNames[i]);
        int evictedNow = 0;
        int scanned = 0;
        try
        {
            List<string> candidates = content.SelectIdleAssets(typeof(Texture2D), ProtectedNames, offered, _maxCandidates, out scanned);
            evictedNow = candidates.Count == 0 ? 0 : content.EvictUnreferencedAssets(candidates, typeof(Texture2D));
            for (int i = 0; i < offered.Count; i++)
            {
                ReleasedNames.Remove(offered[i]);
                ReleasedSet.Remove(offered[i]);
            }
        }
        catch (Exception ex)
        {
            if (_log)
                Log($"content-cache: sweep failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (ReleasedNames.Count == 0)
                ReleasedSet.Clear();
            long elapsedMs = Environment.TickCount64 - start;
            _sweeps++;
            _evicted += evictedNow;

            if (evictedNow > 0)
                _sweepIntervalMs = _baseIntervalMs;
            else
                _sweepIntervalMs = Math.Min(_sweepIntervalMs * 2, MaxSweepIntervalMs);
            _nextSweepAt = now + _sweepIntervalMs;

            if (_log)
            {
                int usedPct = _lastTotalMb > 0 ? (int)((long)_lastUsedMb * 100 / _lastTotalMb) : 0;
                string probe = _probeState > 0 ? $"{_lastUsedMb}/{_lastTotalMb}MB ({usedPct}%)" : "n/a";
                Log($"content-cache: sweep trigger={(pressure ? "pressure" : "released")} newlib={probe} threshold={_pressurePct}% evicted={evictedNow} scanned={scanned} cached={content.LoadedAssetCount} ms={elapsedMs} nextMs={_sweepIntervalMs} totalEvicted={_evicted}");
            }
        }
    }

    private static string Normalize(string assetName) => assetName.Replace('\\', '/');

    private static bool ReadFlag(string name, bool defaultValue)
    {
        try
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(value))
                return defaultValue;
            value = value.Trim();
            return !(value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase) || value.Equals("off", StringComparison.OrdinalIgnoreCase) || value.Equals("no", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return defaultValue;
        }
    }

    private static int ReadInt(string name, int defaultValue, int min, int max)
    {
        try
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(value) || !int.TryParse(value.Trim(), out int parsed))
                return defaultValue;
            if (parsed < min)
                return min;
            if (parsed > max)
                return max;
            return parsed;
        }
        catch
        {
            return defaultValue;
        }
    }

    private static void Log(string message)
    {
        try
        {
            Console.Error.WriteLine(message);
        }
        catch
        {
            // Logging must never break the game loop.
        }
    }

    [DllImport("mgruntime", EntryPoint = "stmapi_mem_newlib_used_mb", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int stmapi_mem_newlib_used_mb();

    [DllImport("mgruntime", EntryPoint = "stmapi_mem_newlib_total_mb", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int stmapi_mem_newlib_total_mb();
}
