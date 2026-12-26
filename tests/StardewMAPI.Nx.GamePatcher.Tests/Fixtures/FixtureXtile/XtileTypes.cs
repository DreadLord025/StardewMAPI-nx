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
}

namespace xTile.Tiles
{
    using xTile.Dimensions;
    using xTile;

    public class TileSheet
    {
        public TileSheet(string imageSource, int sheetWidth)
            : this(null, imageSource, sheetWidth)
        {
        }

        public TileSheet(Map map, string imageSource, int sheetWidth)
        {
            Map = map;
            ImageSource = imageSource;
            SheetWidth = sheetWidth;
        }

        public Map Map { get; }

        public string ImageSource { get; set; }

        public int SheetWidth { get; }

        public Rectangle GetTileImageBounds(int tileIndex)
        {
            return new Rectangle(16 * (tileIndex % SheetWidth), 16 * (tileIndex / SheetWidth), 16, 16);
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
}
