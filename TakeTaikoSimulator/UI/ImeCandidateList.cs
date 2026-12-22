using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;

namespace TakeTaikoSimulator.UI;

// 日本語入力の候補の一覧を、ゲームの中に描く（12/22 たけらい「フルスクリーンで変換候補が見えない」）
//   画面いっぱいのときだけ（WindowsIme.Candidates が入る）。ウィンドウのときは Windows の候補の窓をそのまま使う。
//   Game が画面のいちばん上に描くので、曲の検索・名前・フィードバック・オンラインのどの入力欄でも出る
internal static class ImeCandidateList
{
    const float TextSize = 28f, Row = 42f, Margin = 12f, NumberWidth = 40f, MaxText = 700f, Footer = 32f;

    public static void Draw()
    {
        if (!WindowsIme.TextInputAllowed || WindowsIme.Candidates is not { } page) return;

        float textWidth = 120f;
        foreach (string item in page.Items) textWidth = Math.Max(textWidth, FontManager.Measure(item, TextSize).X);
        textWidth = Math.Min(textWidth, MaxText);
        float width = Margin * 2 + NumberWidth + textWidth + 20, height = Margin * 2 + page.Items.Length * Row + Footer;

        // 入力欄の下。下に入らなければ上に出す
        Rectangle area = WindowsIme.InputArea;
        float x = Math.Clamp(WindowsIme.InputCaret.X - NumberWidth - Margin, 10f, Screen.Width - width - 10f);
        float y = area.Y + area.Height + 10f;
        if (y + height > Screen.Height - 10f) y = Math.Max(10f, area.Y - height - 10f);

        Rectangle panel = new(x, y, width, height);
        SmoothShapes.Rectangle(new(x, y + 6, width, height), 16, new Color(0, 0, 0, 110));   // 影
        SmoothShapes.Rectangle(panel, 16, Gui.BackgroundColor);
        SmoothShapes.Border(panel, 16, 1.5f, Gui.AccentColor);
        for (int i = 0; i < page.Items.Length; i++)
        {
            Rectangle row = new(x + Margin, y + Margin + i * Row, width - Margin * 2, Row);
            bool selected = i == page.Selected;
            if (selected) SmoothShapes.Rectangle(row, 10, Gui.AccentColor);
            Color color = selected ? Gui.OnAccentColor : Gui.TextColor;
            FontManager.Draw((i + 1).ToString(), row.X + 12, row.Y + 9, 20, selected ? Gui.OnAccentColor : Gui.MutedTextColor);
            float w = FontManager.Measure(page.Items[i], TextSize).X, size = w > textWidth ? TextSize * textWidth / w : TextSize;
            FontManager.Draw(page.Items[i], row.X + NumberWidth, row.Y + (Row - size * 1.35f) / 2, size, color);
        }
        string count = $"{page.Number} / {page.Total}";
        Vector2 measured = FontManager.Measure(count, 20);
        FontManager.Draw(count, x + width - Margin - 8 - measured.X, y + height - Footer - 2, 20, Gui.MutedTextColor);
    }
}
