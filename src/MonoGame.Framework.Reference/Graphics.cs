namespace Microsoft.Xna.Framework
{
    /// <summary>Reference-only mirror of the MonoGame <c>Rectangle</c> layout used by the loading screen helper.</summary>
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

    /// <summary>Reference-only stub of <c>Game.Services</c> (no service resolution in fallback builds).</summary>
    public class GameServiceContainer
    {
        public object? GetService(Type serviceType) => null;
    }

    /// <summary>Reference-only stub of MonoGame <c>Game</c> for the legacy loading-screen overload.</summary>
    public class Game
    {
        public GameServiceContainer Services { get; } = new();

        public Graphics.GraphicsDevice GraphicsDevice => null!;
    }
}

namespace Microsoft.Xna.Framework.Graphics
{
    public struct Viewport
    {
        public int Width { get; set; }

        public int Height { get; set; }
    }

    public interface IGraphicsDeviceService
    {
        GraphicsDevice GraphicsDevice { get; }
    }

    public class GraphicsDevice
    {
        public Viewport Viewport { get; set; }

        public void Present()
        {
        }
    }

    public class Texture2D : IDisposable
    {
        public Texture2D(GraphicsDevice device, int width, int height)
        {
        }

        public bool IsDisposed { get; private set; }

        public void SetData(Color[] data)
        {
        }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }

    public class SpriteBatch : IDisposable
    {
        public SpriteBatch(GraphicsDevice device)
        {
        }

        public bool IsDisposed { get; private set; }

        public void Begin()
        {
        }

        public void Draw(Texture2D texture, Rectangle destinationRectangle, Color color)
        {
        }

        public void End()
        {
        }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }
}
