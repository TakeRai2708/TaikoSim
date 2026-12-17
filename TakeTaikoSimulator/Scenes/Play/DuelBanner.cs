using Raylib_cs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

internal static class DuelBanner
{
    public static void Draw(string label)
    {
        const int size = 28;
        int width = (int)FontManager.Measure(label, size).X + 48;
        int left = 960 - width / 2;
        Rectangle area = new(left, 14, width, 54);
        UiTheme.FillPanel(area, 14, 0.94f);
        SmoothShapes.Border(area, 14, 1.5f, Gui.AccentColor);
        FontManager.Draw(label, left + 24, 25, size, Gui.TextColor);
    }
}
