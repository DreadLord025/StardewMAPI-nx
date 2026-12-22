namespace Microsoft.Xna.Framework
{
    /// <summary>Synthetic mirror of the MonoGame Rectangle fields/constructor used by the glyph pass.</summary>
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

namespace StardewValley
{
    /// <summary>Synthetic mirror of StardewValley.Utility.controllerMapSourceRect.</summary>
    public static class Utility
    {
        public static Microsoft.Xna.Framework.Rectangle controllerMapSourceRect(Microsoft.Xna.Framework.Rectangle xboxSourceRect)
        {
            return xboxSourceRect;
        }
    }
}

namespace StardewValley.Menus
{
    /// <summary>
    /// Synthetic mirror of TooManyFarmsMenu.draw's direct Game1.controllerMaps source rectangle
    /// (542, 260, 26, 26): a 260 local loaded into the Rectangle constructor at local address.
    /// </summary>
    public class TooManyFarmsMenu
    {
        public Microsoft.Xna.Framework.Rectangle draw()
        {
            int y = 260;
            Microsoft.Xna.Framework.Rectangle destination = new Microsoft.Xna.Framework.Rectangle(10, 20, 52, 52);
            Microsoft.Xna.Framework.Rectangle source = new Microsoft.Xna.Framework.Rectangle(542, y, 26, 26);
            if (destination.X < 0)
            {
                return destination;
            }

            return source;
        }
    }
}
