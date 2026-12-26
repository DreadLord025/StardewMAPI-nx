// Build-time stub of the xTile 1.0.0.0 API surface used by StardewMAPI.Nx.ModContent.ContentCacheTuning.
// See xTile.Reference.csproj; the real (patched) xTile.dll is linked at AOT/runtime. The methods are
// functional so ModContent.Tests can drive ContentCacheTuning.Tick without the real xTile assembly.

using System.Collections.ObjectModel;

namespace xTile
{
    using xTile.Tiles;

    /// <summary>Minimal <c>xTile.Map</c> stand-in holding a tilesheet list.</summary>
    public class Map
    {
        private readonly List<TileSheet> _tileSheets = new();

        public ReadOnlyCollection<TileSheet> TileSheets => _tileSheets.AsReadOnly();

        public void AddTileSheet(TileSheet tileSheet) => _tileSheets.Add(tileSheet);
    }
}

namespace xTile.Tiles
{
    /// <summary>Minimal <c>xTile.Tiles.TileSheet</c> stand-in.</summary>
    public class TileSheet
    {
        public TileSheet(string imageSource)
        {
            ImageSource = imageSource;
        }

        public string ImageSource { get; set; }
    }
}

namespace xTile.Display
{
    using xTile.Tiles;

    /// <summary>Stub of <c>xTile.Display.IDisplayDevice</c>.</summary>
    public interface IDisplayDevice
    {
        void LoadTileSheet(TileSheet tileSheet);

        void DisposeTileSheet(TileSheet tileSheet);
    }

    /// <summary>
    /// Stub of <c>xTile.Display.XnaDisplayDevice</c> with the GamePatcher-added helpers
    /// (<c>GetLoadedTileSheets()</c>, <c>PreloadTileSheets(Map)</c>): a loaded-sheet set that tracks which
    /// sheets are bound and counts dispose/preload calls.
    /// </summary>
    public class XnaDisplayDevice : IDisplayDevice
    {
        private readonly List<TileSheet> _loaded = new();

        public int DisposeCalls { get; private set; }

        public int PreloadCalls { get; private set; }

        public int PreloadSheetLoads { get; private set; }

        public void LoadTileSheet(TileSheet tileSheet)
        {
            if (!_loaded.Contains(tileSheet))
                _loaded.Add(tileSheet);
        }

        public void DisposeTileSheet(TileSheet tileSheet)
        {
            DisposeCalls++;
            _loaded.Remove(tileSheet);
        }

        public TileSheet[] GetLoadedTileSheets() => _loaded.ToArray();

        public void PreloadTileSheets(Map map)
        {
            PreloadCalls++;
            foreach (TileSheet sheet in map.TileSheets)
            {
                if (!_loaded.Contains(sheet))
                {
                    PreloadSheetLoads++;
                    _loaded.Add(sheet);
                }
            }
        }
    }
}
