using Raylib_cs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.Scenes;

internal static class DuelBanner
{
    public static void Draw(string label)
    {
        const int size = 28;
        int width = (int)FontManager.Measure(label, size).X + 48;
        int left = 960 - width / 2;
        Raylib.DrawRectangle(left, 14, width, 54, new Color(15, 23, 44, 235));
        Raylib.DrawRectangle(left, 65, width, 3, Color.SkyBlue);
        FontManager.Draw(label, left + 24, 25, size, Color.White);
    }
}
