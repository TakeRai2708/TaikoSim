using Raylib_cs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// 1対1対戦の相手の様子（12/16 たけらい C「相手のゲージ・コンボも見せる」。12/22 にルームの画面と同じ見た目へ）
//   画面の右下に、1人1行：名前（難易度）・点数・ゲージの棒・コンボ。点数の高い順
//   演奏画面では今の様子、結果画面では最後の結果（final = true のとき見出しを「結果」にする）
//   ルームのみんなで演奏では使わない（演奏中は PlayScene.Band.cs、リザルトは ResultRanking.cs）
internal static class RivalPanel
{
    private const float Left = 1480, Top = 560, Width = 420, Row = 66;
    private const int MaxRows = 7;

    public static void Draw(IReadOnlyList<MatchRival> rivals, bool final = false)
    {
        if (rivals.Count == 0) return;
        var rows = rivals.OrderByDescending(r => r.Stats.Score).Take(MaxRows).ToArray();
        Rectangle panel = new(Left, Top, Width, 56 + rows.Length * Row);
        UiTheme.FillPanel(panel, 24, 0.94f);
        SmoothShapes.Border(panel, 24, 1.5f, Gui.AccentColor);
        FontManager.Draw(final ? "結果" : "ほかの人", Left + 24, Top + 12, 24, Gui.SakuraColor);

        for (int i = 0; i < rows.Length; i++)
        {
            MatchRival rival = rows[i];
            float y = Top + 52 + i * Row;
            string name = rival.Course.Length > 0 ? $"{rival.Name}（{rival.Course}）" : rival.Name;
            FontManager.Draw(Fit(name, 22, 240), Left + 24, y, 22, rival.Dropped ? Gui.MutedTextColor : Gui.TextColor);
            string score = rival.Dropped ? "切断" : $"{rival.Stats.Score:N0}";
            FontManager.Draw(score, Left + Width - 24 - FontManager.Measure(score, 24).X, y - 1, 24, rival.Dropped ? Gui.MutedTextColor : Gui.TextColor);

            // ゲージ（0〜100）とコンボ
            Rectangle bar = new(Left + 24, y + 35, 250, 10);
            SmoothShapes.Rectangle(bar, 5, Gui.TrackColor);
            float filled = bar.Width * Math.Clamp(rival.Stats.Gauge, 0, 100) / 100f;
            if (filled > 0) SmoothShapes.Rectangle(new(bar.X, bar.Y, Math.Max(bar.Height, filled), bar.Height), 5, rival.Stats.Gauge >= 80 ? new Color(250, 200, 60, 255) : Gui.AccentColor);
            SmoothShapes.Rectangle(new(bar.X + bar.Width * 0.8f, bar.Y - 3, 2, 16), 0, Gui.TextColor);   // クリアの目安（80%）
            string combo = $"{rival.Stats.Combo} コンボ";
            FontManager.Draw(combo, Left + Width - 24 - FontManager.Measure(combo, 18).X, bar.Y - 9, 18, Gui.SubTextColor);
        }
    }

    // 幅に収まらない名前は後ろを … にする
    private static string Fit(string text, int size, float width)
    {
        if (FontManager.Measure(text, size).X <= width) return text;
        for (int length = text.Length - 1; length > 0; length--)
        {
            string cut = text[..length] + "…";
            if (FontManager.Measure(cut, size).X <= width) return cut;
        }
        return "…";
    }
}
