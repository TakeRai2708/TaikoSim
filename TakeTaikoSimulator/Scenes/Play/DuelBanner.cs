using Raylib_cs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// オンラインの状態の帯（真ん中）。top は帯の上端
//   12/20：演奏画面では PlayTop（レーンの下）に出す。上（y 14）だと、コンボの巻物（50・100コンボごと。x 432〜972・y 13〜243）や
//   連打の扇子と重なるため。選曲・結果の画面は今までどおり上
internal static class DuelBanner
{
    public const int Top = 14;
    // レーン（y 276〜488）とその下の文字（〜530）の下。右下の「ほかの人」の表（x 1490〜）とは重ならない
    public const int PlayTop = 548;

    public static void Draw(string label, int top = Top)
    {
        const int size = 28;
        int width = (int)FontManager.Measure(label, size).X + 48;
        int left = 960 - width / 2;
        Rectangle area = new(left, top, width, 54);
        UiTheme.FillPanel(area, 14, 0.94f);
        SmoothShapes.Border(area, 14, 1.5f, Gui.AccentColor);
        FontManager.Draw(label, left + 24, top + 11, size, Gui.TextColor);
    }
}
