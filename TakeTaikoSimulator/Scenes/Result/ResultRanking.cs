using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// リザルトの右側：みんなの順位（ルームの演奏だけ。12/22 たけらい「ここまだ昔のまま」）
//   前は 12/16 の黒い箱（ほかの人だけ）と、曲名にかぶる札だった。ルームの画面と同じ見た目で、自分も入れて順位順に並べる。
//   行を押しても、カッと同じようにその人の結果に切り替わる
public sealed partial class ResultScene
{
    private const float RankingLeft = 1010f, RankingWidth = 850f, RankingTop = 214f, RankingHead = 64f, RankingSlide = 0.3f;

    // View：0 = 自分、1〜 = own.Rivals の順。Place：0 なら順位なし（切断）
    private readonly record struct RankingRow(int View, int Place, NamePlateConfig? Plate, CourseType Type, int Level, long Score, int Good, int Ok, int Bad, bool Done, bool Dropped);

    private List<RankingRow> RankingRows()
    {
        var rows = new List<RankingRow> { new(0, 0, null, own.Course, own.Level, own.Stats.Score, own.Good, own.Ok, own.Bad, true, false) };
        for (int i = 0; i < own.Rivals!.Count; i++)
        {
            ResultRival rival = own.Rivals[i];
            if (Online!.Rivals.FirstOrDefault(r => r.No == rival.No) is not { } now) continue;
            rows.Add(new(i + 1, 0, rival.Plate, (CourseType)Math.Max(0, now.CourseNo), rival.Course?.Level ?? 0,
                now.Stats.Score, now.Stats.Good, now.Stats.Ok, now.Stats.Bad, now.Done, now.Dropped));
        }
        // 切断した人は、いちばん下で順位なし。同じ点数は同じ順位（ルームの順位の決め方と同じ）
        return rows.OrderBy(r => r.Dropped).ThenByDescending(r => r.Score)
            .Select(r => r with { Place = r.Dropped ? 0 : 1 + rows.Count(o => !o.Dropped && o.Score > r.Score) }).ToList();
    }

    private static float RankingRowHeight(int count) => count <= 4 ? 112f : 78f;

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

        Rectangle panel = new(RankingLeft, RankingTop, RankingWidth, RankingHead + rows.Count * RankingRowHeight(rows.Count) + 10);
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

        float middle = area.Y + area.Height / 2, scale = tall ? 0.9f : 0.78f;
        Color place = row.Place switch { 1 => new Color(255, 205, 70, 255), 2 => new Color(205, 215, 230, 255), 3 => new Color(225, 150, 95, 255), _ => Gui.SubTextColor };
        Gui.DrawCentered(row.Place == 0 ? "－" : $"{row.Place}位", new(area.X + 8, area.Y, 100, area.Height), tall ? 40 : 32, place);
        // 自分は、いつものネームプレート
        NamePlate.Draw(row.Plate == null ? SongHistory.ActiveProfile : PlayerDataStore.GuestSlot, 0, area.X + 112, middle - 40 * scale, scale, 1f, row.Plate);
        Rectangle chip = tall ? new(area.X + 432, middle - 31, 127, 62) : new(area.X + 392, middle - 27, 110.5f, 54);
        SongSelectScene.DrawChip(row.Type, row.Level, chip, 1f);

        float right = area.X + area.Width - 26;
        void Right(string text, float y, float size, Color color) => FontManager.Draw(text, right - FontManager.Measure(text, size).X, y, size, color);
        if (row.Dropped) { Right("切断", middle - 22, 32, Gui.MutedTextColor); return; }
        string score = $"{row.Score:N0}";
        if (!tall)
        {
            Right(score, middle - (row.Done ? 24 : 31), 36, Gui.TextColor);
            if (!row.Done) Right("演奏中", middle + 12, 16, Gui.SakuraColor);
            return;
        }
        Right(score, middle - 46, 42, Gui.TextColor);
        Right((row.Done ? "" : "演奏中　") + $"良 {row.Good}　可 {row.Ok}　不可 {row.Bad}", middle + 16, 20, row.Done ? Gui.SubTextColor : Gui.SakuraColor);
    }
}
