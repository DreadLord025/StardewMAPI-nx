// Synthetic mirror of the xTile.dll types touched by xTile.Display.XnaDisplayDevice.DrawTile
// (minimal MonoGame value types, tile sheet / tile classes and the display device itself).
// Used by XtileDrawCachePassTests: the GamePatcher rewrites DrawTile here and the test then
// executes the patched DrawTile to verify bounds, texture cache, cache invalidation and
// single TileSheet/TileIndex reads.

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

    public class TileSheet
    {
        public TileSheet(string imageSource, int sheetWidth)
        {
            ImageSource = imageSource;
            SheetWidth = sheetWidth;
        }

        public string ImageSource { get; }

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

namespace xTile.Display
{
    using System.Collections.Generic;
    using Microsoft.Xna.Framework;
    using Microsoft.Xna.Framework.Graphics;
    using xTile.Dimensions;
    using xTile.Tiles;

    /// <summary>
    /// Synthetic mirror of xTile.Display.XnaDisplayDevice: same DrawTile shape as xTile 1.0.0.0
    /// (TileSheet/TileIndex getters, GetTileImageBounds, dictionary TryGetValue/LoadTileSheet/indexer,
    /// IsDisposed check, m_tilePosition/m_sourceRectangle assignments, virtual DrawImpl call).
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

        protected Dictionary<TileSheet, Texture2D> m_tileSheetTextures;
        protected Vector2 m_tilePosition;
        protected Microsoft.Xna.Framework.Rectangle m_sourceRectangle;

        public XnaDisplayDevice()
        {
            m_tileSheetTextures = new Dictionary<TileSheet, Texture2D>();
        }

        public virtual void LoadTileSheet(TileSheet tileSheet)
        {
            LoadTileSheetCalls++;
            m_tileSheetTextures[tileSheet] = new Texture2D(tileSheet.ImageSource);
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
