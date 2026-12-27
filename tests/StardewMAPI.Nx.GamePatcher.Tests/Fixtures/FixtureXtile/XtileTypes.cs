// Synthetic mirror of the xTile.dll types touched by xTile.Display.XnaDisplayDevice
// (minimal MonoGame value types / ContentManager / Texture2D, xTile Map / TileSheet / tile classes
// and the display device itself). Used by XtileDrawCachePassTests: the GamePatcher rewrites
// DrawTile/LoadTileSheet/DisposeTileSheet here and the test then executes the patched IL to verify
// bounds, texture cache, lazy loading, seasonal fallback, eviction helpers and single
// TileSheet/TileIndex reads.

using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Microsoft.Xna.Framework
{
    public struct Vector2
    {
        public float X;
        public float Y;

        public Vector2(float x, float y)
        {
            X = x;
            Y = y;
        }
    }

    public struct Rectangle
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;

        public Rectangle(int x, int y, int width, int height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }
    }
}

namespace Microsoft.Xna.Framework.Content
{
    /// <summary>Mirror of MonoGame's ContentManager.Load&lt;T&gt;(string): counts loads and fails configured asset names.</summary>
    public class ContentManager
    {
        public static int LoadCalls;
        public static List<string> Requested = new List<string>();
        public static HashSet<string> Missing = new HashSet<string>();

        public virtual T Load<T>(string assetName) where T : class
        {
            // Same trust-boundary contract as MonoGame's ContentManager.Load: null/empty names throw
            // ArgumentNullException before anything is opened (the lazy loader relies on the catch).
            if (string.IsNullOrEmpty(assetName))
            {
                throw new System.ArgumentNullException(nameof(assetName));
            }

            LoadCalls++;
            Requested.Add(assetName);
            if (Missing.Contains(assetName))
            {
                throw new System.Exception("missing asset: " + assetName);
            }

            return (T)(object)new Microsoft.Xna.Framework.Graphics.Texture2D(assetName);
        }

        public static void Reset()
        {
            LoadCalls = 0;
            Requested = new List<string>();
            Missing = new HashSet<string>();
        }
    }
}

namespace Microsoft.Xna.Framework.Graphics
{
    public class GraphicsResource
    {
        public bool IsDisposed { get; set; }
    }

    public class Texture2D : GraphicsResource
    {
        public Texture2D(string source)
        {
            Source = source;
        }

        public string Source { get; }
    }
}

namespace xTile.Dimensions
{
    public struct Location
    {
        public int X;
        public int Y;

        public Location(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    public struct Rectangle
    {
        public Rectangle(int x, int y, int width, int height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public int X { get; set; }

        public int Y { get; set; }

        public int Width { get; set; }

        public int Height { get; set; }
    }

    public struct Size
    {
        public int Width;
        public int Height;

        public Size(int width, int height)
        {
            Width = width;
            Height = height;
        }
    }
}

namespace xTile.Tiles
{
    using xTile.Dimensions;
    using xTile;

    public class TileSheet
    {
        private Size m_sheetSize;

        public TileSheet(string imageSource, int sheetWidth)
            : this(null, imageSource, sheetWidth)
        {
        }

        public TileSheet(Map map, string imageSource, int sheetWidth)
        {
            Map = map;
            ImageSource = imageSource;
            m_sheetSize = new Size(sheetWidth, 1);
        }

        public Map Map { get; }

        public string ImageSource { get; set; }

        public Size SheetSize
        {
            get => m_sheetSize;
            set => m_sheetSize = value;
        }

        public int SheetWidth
        {
            get => m_sheetSize.Width;
            set => m_sheetSize.Width = value;
        }

        public int SheetHeight
        {
            get => m_sheetSize.Height;
            set => m_sheetSize.Height = value;
        }

        public Rectangle GetTileImageBounds(int tileIndex)
        {
            return new Rectangle(16 * (tileIndex % m_sheetSize.Width), 16 * (tileIndex / m_sheetSize.Width), 16, 16);
        }
    }

    public abstract class Tile
    {
        public virtual TileSheet TileSheet => null;

        public virtual int TileIndex => 0;
    }

    public class StaticTile : Tile
    {
        private readonly TileSheet m_tileSheet;
        private readonly int m_tileIndex;

        public StaticTile(TileSheet tileSheet, int tileIndex)
        {
            m_tileSheet = tileSheet;
            m_tileIndex = tileIndex;
        }

        public override TileSheet TileSheet => m_tileSheet;

        public override int TileIndex => m_tileIndex;
    }

    /// <summary>Animated tile: TileSheet/TileIndex getters do the frame math (and count how often they are read).</summary>
    public class AnimatedTile : Tile
    {
        private readonly StaticTile[] m_tileFrames;
        private readonly long m_frameInterval;
        private readonly long m_animationInterval;

        public AnimatedTile(StaticTile[] tileFrames, long frameInterval)
        {
            m_tileFrames = tileFrames;
            m_frameInterval = frameInterval;
            m_animationInterval = frameInterval * tileFrames.Length;
        }

        public static long ElapsedTime;

        public int TileSheetReads { get; private set; }

        public int TileIndexReads { get; private set; }

        public override TileSheet TileSheet
        {
            get
            {
                TileSheetReads++;
                int frame = (int)(ElapsedTime % m_animationInterval / m_frameInterval);
                return m_tileFrames[frame].TileSheet;
            }
        }

        public override int TileIndex
        {
            get
            {
                TileIndexReads++;
                int frame = (int)(ElapsedTime % m_animationInterval / m_frameInterval);
                return m_tileFrames[frame].TileIndex;
            }
        }
    }
}

namespace xTile
{
    using xTile.Tiles;

    /// <summary>Mirror of the xTile.Map members the lazy tilesheet helpers use.</summary>
    public class Map
    {
        private readonly List<TileSheet> m_tileSheets = new List<TileSheet>();

        public ReadOnlyCollection<TileSheet> TileSheets => m_tileSheets.AsReadOnly();

        public void AddTileSheet(TileSheet tileSheet)
        {
            m_tileSheets.Add(tileSheet);
        }
    }
}

namespace xTile.Display
{
    using System.Collections.Generic;
    using Microsoft.Xna.Framework;
    using Microsoft.Xna.Framework.Content;
    using Microsoft.Xna.Framework.Graphics;
    using xTile.Dimensions;
    using xTile.Tiles;

    /// <summary>
    /// Synthetic mirror of xTile.Display.XnaDisplayDevice: same DrawTile/LoadTileSheet/DisposeTileSheet
    /// shape as xTile 1.0.0.0 (TileSheet/TileIndex getters, GetTileImageBounds, dictionary
    /// TryGetValue/LoadTileSheet/indexer, IsDisposed check, m_tilePosition/m_sourceRectangle stores,
    /// virtual DrawImpl call; LoadTileSheet loads through m_contentManager).
    /// </summary>
    public class XnaDisplayDevice
    {
        public static int LoadTileSheetCalls;
        public static int DisposeTileSheetCalls;
        public static Tile LastTile;
        public static Location LastLocation;
        public static float LastLayerDepth;
        public static Texture2D LastTexture;
        public static Microsoft.Xna.Framework.Rectangle LastSourceRectangle;
        public static Vector2 LastTilePosition;

        protected ContentManager m_contentManager;
        protected Dictionary<TileSheet, Texture2D> m_tileSheetTextures;
        protected Vector2 m_tilePosition;
        protected Microsoft.Xna.Framework.Rectangle m_sourceRectangle;

        public XnaDisplayDevice()
            : this(new ContentManager())
        {
        }

        public XnaDisplayDevice(ContentManager contentManager)
        {
            m_contentManager = contentManager;
            m_tileSheetTextures = new Dictionary<TileSheet, Texture2D>();
        }

        public virtual void LoadTileSheet(TileSheet tileSheet)
        {
            LoadTileSheetCalls++;
            m_tileSheetTextures[tileSheet] = m_contentManager.Load<Texture2D>(tileSheet.ImageSource);
        }

        public virtual void DisposeTileSheet(TileSheet tileSheet)
        {
            DisposeTileSheetCalls++;
            m_tileSheetTextures.Remove(tileSheet);
        }

        public virtual void DrawTile(Tile tile, Location location, float layerDepth)
        {
            if (tile != null)
            {
                xTile.Dimensions.Rectangle tileImageBounds = tile.TileSheet.GetTileImageBounds(tile.TileIndex);
                if (!m_tileSheetTextures.TryGetValue(tile.TileSheet, out var value))
                {
                    LoadTileSheet(tile.TileSheet);
                    value = m_tileSheetTextures[tile.TileSheet];
                }

                if (!value.IsDisposed)
                {
                    m_tilePosition.X = location.X;
                    m_tilePosition.Y = location.Y;
                    m_sourceRectangle.X = tileImageBounds.X;
                    m_sourceRectangle.Y = tileImageBounds.Y;
                    m_sourceRectangle.Width = tileImageBounds.Width;
                    m_sourceRectangle.Height = tileImageBounds.Height;
                    DrawImpl(tile, location, layerDepth, value);
                }
            }
        }

        protected virtual void DrawImpl(Tile tile, Location location, float layerDepth, Texture2D tileSheetTexture)
        {
            LastTile = tile;
            LastLocation = location;
            LastLayerDepth = layerDepth;
            LastTexture = tileSheetTexture;
            LastSourceRectangle = m_sourceRectangle;
            LastTilePosition = m_tilePosition;
        }
    }

    /// <summary>Mirror of the xTile.Display.IDisplayDevice members Layer.DrawNormal uses.</summary>
    public interface IDisplayDevice
    {
        void DrawTile(Tile tile, Location location, float layerDepth);
    }

    /// <summary>Recording display device for the Layer.DrawNormal row-depth hoist behaviour test.</summary>
    public class RecordingDisplayDevice : IDisplayDevice
    {
        public static readonly List<(int Index, int X, int Y, float Depth)> Calls = new List<(int, int, int, float)>();

        public static void Reset()
        {
            Calls.Clear();
        }

        public void DrawTile(Tile tile, Location location, float layerDepth)
        {
            Calls.Add((tile.TileIndex, location.X, location.Y, layerDepth));
        }
    }
}

namespace xTile.Layers
{
    using System;
    using System.Collections.Generic;
    using xTile.Dimensions;
    using xTile.Display;
    using xTile.Tiles;

    public class LayerEventArgs : EventArgs
    {
        public LayerEventArgs(Layer layer, Rectangle viewport)
        {
            Layer = layer;
            Viewport = viewport;
        }

        public Layer Layer { get; }

        public Rectangle Viewport { get; }
    }

    public delegate void LayerEventHandler(object sender, LayerEventArgs args);

    /// <summary>
    /// Mirror of xTile.Layers.Layer.Draw/DrawNormal (same algorithm and statement order as xTile 1.0.0.0)
    /// so the GamePatcher xtile-draw-cache pass can rewrite the per-tile layerDepth block into a per-row
    /// hoist and the patched IL can be executed by the fixture behaviour test.
    /// </summary>
    public class Layer
    {
        public static int zoom = 4;

        private Map m_map;

        private Size m_layerSize;

        public static Size m_tileSize;

        private Tile[,] m_tiles;

        protected HashSet<int> _dirtyRows;

        protected int[,] _skipMap;

        private bool m_visible;

        public event LayerEventHandler BeforeDraw;

        public event LayerEventHandler AfterDraw;

        public Layer(string id, Map map, Size layerSize, Size tileSize)
        {
            m_map = map;
            m_layerSize = layerSize;
            m_tileSize = tileSize;
            m_tiles = new Tile[layerSize.Width, layerSize.Height];
            m_visible = true;
            _dirtyRows = new HashSet<int>();
        }

        public Map Map => m_map;

        public Size LayerSize => m_layerSize;

        public int LayerWidth => m_layerSize.Width;

        public int LayerHeight => m_layerSize.Height;

        public bool Visible
        {
            get => m_visible;
            set => m_visible = value;
        }

        public Tile this[int x, int y]
        {
            get => m_tiles[x, y];
            set
            {
                m_tiles[x, y] = value;
                MarkRowDirty(y);
            }
        }

        public void MarkRowDirty(int y)
        {
            _dirtyRows.Add(y);
        }

        public void Draw(IDisplayDevice displayDevice, Rectangle mapViewport, Location displayOffset, bool wrapAround, int pixelZoom, float sort_offset = 0f)
        {
            zoom = pixelZoom;
            if (wrapAround)
            {
                return;
            }

            DrawNormal(displayDevice, mapViewport, displayOffset, pixelZoom, sort_offset);
        }

        private int Wrap(int value, int span)
        {
            value %= span;
            if (value < 0)
            {
                value += span;
            }
            return value;
        }

        protected void _RebakeRow(int y)
        {
            int num = -1;
            for (int num2 = LayerWidth - 1; num2 >= 0; num2--)
            {
                if (num >= 0)
                {
                    num++;
                }
                _skipMap[num2, y] = num;
                if (m_tiles[num2, y] != null)
                {
                    num = 0;
                }
            }
        }

        private void DrawNormal(IDisplayDevice displayDevice, Rectangle mapViewport, Location displayOffset, int pixelZoom, float sort_offset = 0f)
        {
            if (BeforeDraw != null)
            {
                BeforeDraw(this, new LayerEventArgs(this, mapViewport));
            }
            int num = pixelZoom * 16;
            int num2 = pixelZoom * 16;
            Location location = new Location(Wrap(mapViewport.X, num), Wrap(mapViewport.Y, num2));
            int num3 = ((mapViewport.X >= 0) ? (mapViewport.X / num) : ((mapViewport.X - num + 1) / num));
            int num4 = ((mapViewport.Y >= 0) ? (mapViewport.Y / num2) : ((mapViewport.Y - num2 + 1) / num2));
            if (num3 < 0)
            {
                displayOffset.X -= num3 * num;
                num3 = 0;
            }
            if (num4 < 0)
            {
                displayOffset.Y -= num4 * num2;
                num4 = 0;
            }
            int num5 = 1 + (mapViewport.Width - 1) / num;
            int num6 = 1 + (mapViewport.Height - 1) / num2;
            if (location.X != 0)
            {
                num5++;
            }
            if (location.Y != 0)
            {
                num6++;
            }
            int num7 = Math.Min(num3 + num5, m_layerSize.Width);
            int num8 = Math.Min(num4 + num6, m_layerSize.Height);
            Location location2 = new Location(displayOffset.X - location.X, displayOffset.Y - location.Y);
            if (_skipMap == null)
            {
                _dirtyRows.Clear();
                _skipMap = new int[LayerWidth, LayerHeight];
                for (int i = 0; i < LayerHeight; i++)
                {
                    _RebakeRow(i);
                }
            }
            else
            {
                foreach (int dirtyRow in _dirtyRows)
                {
                    _RebakeRow(dirtyRow);
                }
                _dirtyRows.Clear();
            }
            for (int j = num4; j < num8; j++)
            {
                location2.X = displayOffset.X - location.X;
                int num9;
                for (int k = num3; k < num7; k += num9)
                {
                    num9 = 1;
                    num9 = _skipMap[k, j];
                    Tile tile = m_tiles[k, j];
                    if (tile != null)
                    {
                        float layerDepth = 0f;
                        if (sort_offset >= 0f)
                        {
                            layerDepth = ((float)(j * (16 * pixelZoom) + 16 * pixelZoom) + sort_offset) / 10000f;
                        }
                        displayDevice.DrawTile(tile, location2, layerDepth);
                    }
                    location2.X += num * num9;
                    if (num9 == -1)
                    {
                        break;
                    }
                }
                location2.Y += num2;
            }
            if (AfterDraw != null)
            {
                AfterDraw(this, new LayerEventArgs(this, mapViewport));
            }
        }
    }
}
