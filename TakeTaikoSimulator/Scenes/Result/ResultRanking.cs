using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// リザルトの右側：みんなの順位（ルームの演奏だけ。12/22 たけらい「ここまだ昔のまま」）
//   前は 12/16 の黒い箱（ほかの人だけ）と、曲名にかぶる札だった。ルームの画面と同じ見た目で、自分も入れて順位順に並べる。
//   行を押しても、カッと同じようにその人の結果に切り替わる。魂ゲージ・良・可・不可・連打も出す
public sealed partial class ResultScene
{
    private const float RankingLeft = 1010f, RankingWidth = 850f, RankingTop = 214f, RankingHead = 62f, RankingSlide = 0.3f;

    // View：0 = 自分、1〜 = own.Rivals の順。Place：0 なら順位なし（切断）
    private readonly record struct RankingRow(int View, int Place, NamePlateConfig? Plate, CourseType Type, int Level, long Score, int Good, int Ok, int Bad, int Roll, double Gauge, bool Done, bool Dropped);

    private List<RankingRow> RankingRows()
    {
        var rows = new List<RankingRow> { new(0, 0, null, own.Course, own.Level, own.Stats.Score, own.Good, own.Ok, own.Bad, own.RollHits, own.Stats.Gauge, true, false) };
        for (int i = 0; i < own.Rivals!.Count; i++)
        {
            ResultRival rival = own.Rivals[i];
            if (Online!.Rivals.FirstOrDefault(r => r.No == rival.No) is not { } now) continue;
            rows.Add(new(i + 1, 0, rival.Plate, (CourseType)Math.Max(0, now.CourseNo), rival.Course?.Level ?? 0,
                now.Stats.Score, now.Stats.Good, now.Stats.Ok, now.Stats.Bad, now.Detail.Roll, now.Stats.Gauge, now.Done, now.Dropped));
        }
        // 切断した人は、いちばん下で順位なし。同じ点数は同じ順位（ルームの順位の決め方と同じ）
        return rows.OrderBy(r => r.Dropped).ThenByDescending(r => r.Score)
            .Select(r => r with { Place = r.Dropped ? 0 : 1 + rows.Count(o => !o.Dropped && o.Score > r.Score) }).ToList();
    }

    private static float RankingRowHeight(int count) => count <= 4 ? 118f : 82f;

    private static Rectangle RankingRowArea(int index, int count)
    {
        float height = RankingRowHeight(count);
        return new(RankingLeft + 18, RankingTop + RankingHead + index * height, RankingWidth - 36, height - 8);
    }

    // 押された行の人（押されていなければ null）
    private int? RankingClicked()
    {
        if (!Raylib.IsMouseButtonPressed(MouseButton.Left)) return null;
        List<RankingRow> rows = RankingRows();
        Vector2 mouse = Screen.GetMousePosition();
        for (int i = 0; i < rows.Count; i++)
            if (Raylib.CheckCollisionPointRec(mouse, RankingRowArea(i, rows.Count))) return rows[i].View;
        return null;
    }

    private void DrawRanking()
    {
        if (elapsed < RevealTime) return;
        List<RankingRow> rows = RankingRows();
        // スコアの数字と同時に、右から入ってくる
        float left = 1f - Math.Clamp((elapsed - RevealTime) / RankingSlide, 0f, 1f);
        Rlgl.PushMatrix();
        Rlgl.Translatef(920f * left * left * left, 0, 0);

        Rectangle panel = new(RankingLeft, RankingTop, RankingWidth, RankingHead + rows.Count * RankingRowHeight(rows.Count) + 8);
        UiTheme.FillPanel(panel, 30, 0.95f);
        SmoothShapes.Border(panel, 30, 1.5f, Gui.AccentColor);
        FontManager.Draw("みんなの結果", panel.X + 32, panel.Y + 14, 30, Gui.TextColor);
        if (rows.Any(r => !r.Done))
        {
            string wait = Online!.Status;
            float width = FontManager.Measure(wait, 22).X, room = panel.Width - 300, size = width > room ? 22 * room / width : 22;
            FontManager.Draw(wait, panel.X + panel.Width - 30 - Math.Min(width, room), panel.Y + 20, size, Gui.SakuraColor);
        }
        for (int i = 0; i < rows.Count; i++) DrawRankingRow(rows[i], RankingRowArea(i, rows.Count), rows.Count <= 4);
        Rlgl.PopMatrix();
    }

    private void DrawRankingRow(RankingRow row, Rectangle area, bool tall)
    {
        bool shown = row.View == viewing;   // いま左に出している人
        SmoothShapes.Rectangle(area, 20, shown ? Gui.BoxHoverColor : Gui.BoxColor);
        SmoothShapes.Border(area, 20, shown ? 3f : 1.5f, shown ? Gui.AccentColor : Gui.BorderColor);

        Color place = row.Place switch { 1 => new Color(255, 205, 70, 255), 2 => new Color(205, 215, 230, 255), 3 => new Color(225, 150, 95, 255), _ => Gui.SubTextColor };
        Gui.DrawCentered(row.Place == 0 ? "－" : $"{row.Place}位", new(area.X + 6, area.Y, 100, area.Height), tall ? 40 : 32, place);

        // 上の段：ネームプレート（自分は、いつものもの）・難易度・点数
        float scale = tall ? 0.76f : 0.56f, left = area.X + 112, right = area.X + area.Width - 26;
        NamePlate.Draw(row.Plate == null ? SongHistory.ActiveProfile : PlayerDataStore.GuestSlot, 0, left - 4, area.Y + (tall ? 5 : 2), scale, 1f, row.Plate);
        Rectangle chip = tall ? new(area.X + 386, area.Y + 11, 108.5f, 53) : new(area.X + 314, area.Y + 6, 78, 38);
        SongSelectScene.DrawChip(row.Type, row.Level, chip, 1f);
        void Right(string text, float y, float size, Color color) => FontManager.Draw(text, right - FontManager.Measure(text, size).X, y, size, color);
        if (row.Dropped) Right("切断", area.Y + (tall ? 16 : 8), tall ? 32 : 24, Gui.MutedTextColor);
        else
        {
            string score = $"{row.Score:N0}";
            float size = tall ? 42 : 32;
            Right(score, area.Y + (tall ? 8 : 2), size, Gui.TextColor);
            if (!row.Done)
            {
                float small = tall ? 20 : 16;
                FontManager.Draw("演奏中", right - FontManager.Measure(score, size).X - FontManager.Measure("演奏中", small).X - 14, area.Y + (tall ? 28 : 16), small, Gui.SakuraColor);
            }
        }

        // 下の段：魂ゲージと、良・可・不可・連打（12/22 たけらい「魂ゲージと連打数も表示してほしい」）
        float lower = area.Y + (tall ? 76 : 50), high = tall ? 18 : 13, text = tall ? 20 : 16;
        DrawRankingGauge(new(left, lower, tall ? 262 : 230, high), row.Gauge, PlayStats.NormaOf(row.Type, row.Level));
        FontManager.Draw($"{(int)row.Gauge}%", left + (tall ? 274 : 240), lower + high / 2 - text * 0.68f, text, Gui.TextColor);
        string counts = $"良 {row.Good}　可 {row.Ok}　不可 {row.Bad}　連打 {row.Roll}";
        float room = right - (left + (tall ? 336 : 290)), wide = FontManager.Measure(counts, text).X;
        if (wide > room) text *= room / wide;
        Right(counts, lower + high / 2 - text * 0.68f, text, Gui.SubTextColor);
    }

    // 魂ゲージの棒：クリアまでは赤、クリアしたら金色、満タンは虹色。線はクリアの位置（難易度で変わる）
    private void DrawRankingGauge(Rectangle area, double gauge, int norma)
    {
        float radius = area.Height / 2, part = (float)Math.Clamp(gauge / 100, 0, 1), border = area.X + area.Width * norma / 100f;
        SmoothShapes.Rectangle(area, radius, Gui.TrackColor);
        if (part > 0)
        {
            Rectangle fill = new(area.X, area.Y, Math.Max(area.Height, area.Width * part), area.Height);
            Color color = gauge >= 100 ? Raylib.ColorFromHSV(elapsed * 120f % 360f, 0.55f, 1f)
                : gauge >= norma ? new Color(255, 205, 50, 255) : new Color(255, 70, 40, 255);
            SmoothShapes.Rectangle(fill, radius, color);
        }
        SmoothShapes.Rectangle(new(border - 1, area.Y - 4, 3, area.Height + 8), 0f, Gui.TextColor);
    }
}
