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
    private readonly record struct RankingRow(int View, int Place, NamePlateConfig? Plate, PlayResultData Data, PlayHUD Hud, bool Done, bool Dropped)
    {
        public long Score => Data.Stats.Score;
    }

    private List<RankingRow> RankingRows()
    {
        var rows = new List<RankingRow> { new(0, 0, null, own, ownHud, true, false) };
        for (int i = 0; i < own.Rivals!.Count; i++)
        {
            RivalView view = ViewOf(own.Rivals[i]);
            if (view.From is { } now) rows.Add(new(i + 1, 0, own.Rivals[i].Plate, view.Data, view.Hud, now.Done, now.Dropped));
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
        if (!AppWindow.IsMouseButtonPressed(MouseButton.Left)) return null;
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
        float scale = tall ? 0.70f : 0.56f, left = area.X + 112, right = area.X + area.Width - 26;
        NamePlate.Draw(row.Plate == null ? SongHistory.ActiveProfile : PlayerDataStore.GuestSlot, 0, left - 4, area.Y + (tall ? 5 : 2), scale, 1f, row.Plate);
        Rectangle chip = tall ? new(area.X + 350, area.Y + 11, 98, 48) : new(area.X + 306, area.Y + 6, 74, 36);
        SongSelectScene.DrawChip(row.Data.Course, row.Data.Level, chip, 1f);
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

        // 下の段：いつもの魂ゲージ（演奏画面の絵を縮めたもの）と、良・可・不可・連打
        //   12/22 たけらい「魂ゲージと連打数も表示してほしい」「魂ゲージはいつもの奴使って」
        //   満タンの魂の炎も出す（「炎も出そうぜ」）。A-Style の炎は、ゲージの絵の (1052,−108)〜(1233,101) まで広がるので、
        //   難易度の札を左へ寄せて、炎の上には何も置かない
        float gauge = tall ? 0.325f : 0.26f, lower = area.Y + (tall ? 74 : 46), high = GaugeHeight * gauge, text = tall ? 20 : 16;
        Rlgl.PushMatrix();
        Rlgl.Translatef(left - PlayHUD.GaugeLeft * gauge, lower - PlayHUD.GaugeTop * gauge, 0);
        Rlgl.Scalef(gauge, gauge, 1);
        row.Hud.DrawGauge(row.Data.Stats, result: true);
        Rlgl.PopMatrix();
        string counts = $"良 {row.Data.Good}　可 {row.Data.Ok}　不可 {row.Data.Bad}　連打 {row.Data.RollHits}";
        float room = right - (left + FlameRight * gauge + 10), wide = FontManager.Measure(counts, text).X;
        if (wide > room) text *= room / wide;
        Right(counts, lower + high * 0.62f - text * 0.68f, text, Gui.SubTextColor);
    }

    private const float GaugeHeight = 84f, FlameRight = 1233f;   // 魂ゲージの絵の高さと、炎の右はし（PlayHUD.DrawGauge）
}
