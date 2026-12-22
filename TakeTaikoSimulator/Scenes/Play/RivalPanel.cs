using Raylib_cs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Online;

namespace TakeTaikoSimulator.Scenes;

// オンラインの相手の様子（12/16 たけらい C「相手のゲージ・コンボも見せる」）
//   画面の右下に、1人1行：名前（難易度）・点数・ゲージの棒・コンボ。点数の高い順
//   演奏画面では今の様子、結果画面では最後の結果（final = true のとき見出しを「結果」にする）
internal static class RivalPanel
{
    private const int Left = 1490, Top = 560, Width = 410, Row = 58, MaxRows = 7;
    private static readonly Color Back = new(15, 23, 44, 215);
    private static readonly Color GaugeBack = new(60, 70, 90, 255);
    private static readonly Color GaugeColor = new(240, 90, 60, 255);
    private static readonly Color GaugeClear = new(250, 200, 60, 255);

    public static void Draw(IReadOnlyList<MatchRival> rivals, bool final = false, int? selected = null)
    {
        if (rivals.Count == 0) return;
        var rows = rivals.OrderByDescending(r => r.Stats.Score).Take(MaxRows).ToArray();
        int height = 40 + rows.Length * Row;
        Raylib.DrawRectangle(Left, Top, Width, height, Back);
        Raylib.DrawRectangle(Left, Top + 37, Width, 2, Color.SkyBlue);
        FontManager.Draw(final ? "結果" : "ほかの人", Left + 14, Top + 6, 24, Color.White);

        for (int i = 0; i < rows.Length; i++)
        {
            MatchRival rival = rows[i];
            int y = Top + 44 + i * Row;
            if (rival.No == selected) Raylib.DrawRectangle(Left, y - 4, Width, Row, new Color(90, 150, 230, 90));   // リザルトで見ている人
            string name = rival.Course.Length > 0 ? $"{rival.Name}（{rival.Course}）" : rival.Name;
            Color nameColor = rival.Dropped ? Color.Gray : Color.White;
            FontManager.Draw(Fit(name, 22, 250), Left + 14, y, 22, nameColor);
            string score = rival.Dropped ? "切断" : $"{rival.Stats.Score:N0}";
            float scoreWidth = FontManager.Measure(score, 22).X;
            FontManager.Draw(score, Left + Width - 14 - scoreWidth, y, 22, rival.Done ? Color.Gold : Color.White);

            // ゲージ（0〜100）とコンボ
            int barY = y + 30, barWidth = 260;
            Raylib.DrawRectangle(Left + 14, barY, barWidth, 12, GaugeBack);
            int filled = barWidth * Math.Clamp(rival.Stats.Gauge, 0, 100) / 100;
            Raylib.DrawRectangle(Left + 14, barY, filled, 12, rival.Stats.Gauge >= 80 ? GaugeClear : GaugeColor);
            Raylib.DrawRectangle(Left + 14 + barWidth * 80 / 100, barY - 2, 2, 16, Color.White);   // クリアの目安（80%）
            string combo = $"{rival.Stats.Combo} コンボ";
            FontManager.Draw(combo, Left + Width - 14 - FontManager.Measure(combo, 18).X, barY - 4, 18, Color.LightGray);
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
