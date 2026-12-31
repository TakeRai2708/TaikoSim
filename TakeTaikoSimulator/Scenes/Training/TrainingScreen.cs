using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// 特訓の画面。レーンから上は通常演奏そのもの（スキンの絵）。下半分だけ、UI のテーマの色で描く（どのスキンでも同じ）
//   左の列：小節・はやさ・たたけた率・良可不可・連打数　／　レーンの下：進み具合　／　その下：操作の案内とボタン
public partial class PlayScene
{
    private const float TrainingTop = LaneY + LaneHeight, TrainingBarX = LaneX + 14, TrainingBarWidth = 1920 - TrainingBarX - 24;
    private static readonly Color TrainingGold = new(255, 197, 78, 255);
    // スマホは、横の黒い所と下の大きいボタンを使う（TrainingTouch.cs）ので、PC のボタンは画面の外へ
    private static Rectangle TrainingButton(int i) => Platform.MobileHost.Active ? new(-9999, 0, 1, 1) : new(1490, 704 + i * 104, 406, 84);

    private static Rectangle TrainingClearButton => Platform.MobileHost.Active ? new(-9999, 0, 1, 1) : new(TrainingBarX + TrainingBarWidth - 108, 638, 100, 44);   // 案内の1行の右はし

    private void DrawTraining()
    {
        double logicalTime = nowMs;
        if (trainingPaused) nowMs = trainingScroll.Position;
        try { DrawPlayScreen(); }
        finally { nowMs = logicalTime; }
        if (course == null || chart == null || trainingTimeline == null) return;   // 読めなかったときの文は DrawPlayScreen が出す

        Raylib.DrawRectangle(0, (int)TrainingTop, 1920, 540, Gui.BackgroundColor);
        DrawTrainingStats();
        DrawTrainingProgress();
        if (Platform.MobileHost.Active) DrawTrainingTouch(); else DrawTrainingGuide();
        DrawTrainingMenu();
        DrawTrainingFlow();
        if (trainingOptions.IsOpen) trainingOptions.Draw(active: !Game.IsSettingsOpen);
    }

    private static void TrainingText(string text, float x, float y, float size, Color color, float maxWidth = 1800, bool right = false)
    {
        float width = FontManager.Measure(text, size).X;
        if (width > maxWidth) { size *= maxWidth / width; width = maxWidth; }
        FontManager.Draw(text, right ? x - width : x, y, size, color);
    }

    private static string TrainingPercent(int value, int total) => total == 0 ? "0%" : $"{Math.Round(100.0 * value / total):0}%";

    private void DrawTrainingStats()
    {
        Raylib.DrawRectangle(0, (int)TrainingTop, (int)LaneX, 540, Gui.PanelColor);
        Raylib.DrawRectangle((int)LaneX - 2, (int)TrainingTop, 2, 540, Gui.BorderColor);
        int total = goodCount + okCount + badCount;
        // 見出しは固定、数字だけ変わる
        void Row(string label, string value, float y, Color color)
        {
            TrainingText(label, 34, y, 32, Gui.TextColor);
            TrainingText(value, LaneX - 34, y - 2, 36, color, 260, right: true);
        }
        Row("小節", $"{TrainingMeasure + 1} / {trainingTimeline!.Count}", 558, Gui.TextColor);
        Row("曲のはやさ", $"×{PlaybackRate:0.0}", 610, Gui.TextColor);
        Row("たたけた率", TrainingPercent(goodCount + okCount, total), 662, TrainingGold);

        (string Label, int Count, Color Color)[] rows =
        {
            ("良", goodCount, TrainingGold), ("可", okCount, Gui.TextColor), ("不可", badCount, Gui.SubTextColor), ("連打数", totalRollHits, Gui.SakuraColor),
        };
        for (int i = 0; i < rows.Length; i++)
        {
            Rectangle plate = new(26, 728 + i * 82, LaneX - 54, 64);
            SmoothShapes.Rectangle(plate, 30, Gui.BoxColor);
            SmoothShapes.Border(plate, 30, 2, Gui.BorderColor);
            if (i == 1)
            {
                // 可の行：左に早い可（−可）、真ん中に可、右に遅い可（+可）（12/24 たけらい「いつも通り表示させよう」）
                TrainingText($"−可 {trainingEarlyOk}", plate.X + 24, plate.Y + 15, 27, Gui.SakuraColor, 118);
                Gui.DrawCentered($"可 {okCount}  {TrainingPercent(okCount, total)}", new Rectangle(plate.X + 142, plate.Y, plate.Width - 284, plate.Height), 27, Gui.TextColor);
                TrainingText($"+可 {trainingLateOk}", plate.X + plate.Width - 24, plate.Y + 15, 27, new Color(255, 168, 130, 255), 118, right: true);
                continue;
            }
            TrainingText(rows[i].Label, plate.X + 28, plate.Y + 12, 32, rows[i].Color);
            TrainingText(rows[i].Count.ToString(), plate.X + 278, plate.Y + 10, 36, Gui.TextColor, 130, right: true);
            if (i < 3) TrainingText(TrainingPercent(rows[i].Count, total), plate.X + plate.Width - 28, plate.Y + 14, 30, Gui.SubTextColor, 100, right: true);
        }
    }

    private void DrawTrainingProgress()
    {
        TrainingTimeline line = trainingTimeline!;
        float X(double position) => TrainingBarX + (float)(position / line.Count) * TrainingBarWidth;
        const float top = TrainingTop + 14, height = 18;
        Raylib.DrawRectangleRec(new Rectangle(TrainingBarX, top, TrainingBarWidth, height), Gui.TrackColor);
        foreach (GoGoRange range in course!.GoGoRanges)
        {
            float a = X(line.PositionOf(range.StartMs)), b = X(line.PositionOf(range.EndMs));
            Raylib.DrawRectangleRec(new Rectangle(a, top, Math.Max(2, b - a), height), Gui.WithAlpha(TrainingGold, .75f));
        }
        double view = (trainingPaused ? trainingScroll.Position : nowMs) - AudioOffsetMs;
        float now = X(line.PositionOf(view));
        Raylib.DrawRectangleRec(new Rectangle(TrainingBarX, top, now - TrainingBarX, height), Gui.WithAlpha(Gui.AccentColor, .8f));

        // Q・E で動く5つの区間
        int measure = line.At(view);
        for (int i = 0; i < TrainingSection.Divisions; i++)
        {
            int from = TrainingSection.DivisionStart(i, line.Count);
            int to = i + 1 < TrainingSection.Divisions ? TrainingSection.DivisionStart(i + 1, line.Count) : line.Count;
            if (to <= from) continue;   // 5小節より短い譜面
            Rectangle box = new(X(from), top + height + 4, X(to) - X(from) - 4, 48);
            bool here = measure >= from && measure < to;
            SmoothShapes.Rectangle(box, 8, here ? Gui.BoxHoverColor : Gui.BoxColor);
            SmoothShapes.Border(box, 8, here ? 3 : 2, here ? Gui.SakuraColor : Gui.BorderColor);
            Gui.DrawCentered($"{from + 1}〜{to}", box, 24, here ? Gui.TextColor : Gui.SubTextColor);
        }
        // ジャンプポイント（開始〜終わり）
        if (trainingSection.Start is int start)
        {
            float a = X(start), b = X(trainingSection.End + 1 ?? start);
            Color color = trainingSection.Enabled ? Gui.SakuraColor : Gui.WithAlpha(Gui.SakuraColor, .45f);
            Raylib.DrawRectangleRec(new Rectangle(a, top - 6, Math.Max(4, b - a), 5), color);
            TrainingFlag(a, color);
            if (trainingSection.End != null) TrainingFlag(b, color);
        }
        // 今の位置
        SmoothShapes.Triangle(new Vector2(now - 14, top - 12), new Vector2(now, top + 12), new Vector2(now + 14, top - 12), Gui.TextColor);

        static void TrainingFlag(float x, Color color) => Raylib.DrawRectangleRec(new Rectangle(x - 2, top - 6, 4, height + 12), color);
    }

    private void DrawTrainingGuide()
    {
        // 案内の1行：今どうなっているか
        Rectangle bubble = new(TrainingBarX, 632, TrainingBarWidth, 56);
        SmoothShapes.Rectangle(bubble, 14, Gui.BoxColor);
        SmoothShapes.Border(bubble, 14, 2, Gui.SakuraColor);
        string start = TrainingKey(SystemAction.TrainingPause);
        string text = trainingNotice.Length > 0 ? trainingNotice
            : trainingPaused ? $"小節を選んで、{start} でスタート" : "練習中（成績は保存されません）";
        TrainingText(text, bubble.X + 24, bubble.Y + 13, 27, Gui.TextColor, trainingPaused && trainingSection.Start != null ? 790 : 900);
        string state = (trainingSection.Ready ? $"区間演奏 {(trainingSection.Enabled ? "オン" : "オフ")}（{trainingSection.Start + 1}〜{trainingSection.End + 1}）" : "")
            + (course!.HasBranch ? $"　分岐 {TrainingBranchName(trainingBranch)}" : "") + (autoPlay ? "　オート" : "");
        bool clear = trainingPaused && trainingSection.Start != null;   // 止めている間は、ここでジャンプポイントを外せる
        if (clear)
        {
            bool over = Gui.IsMouseOver(TrainingClearButton) && !trainingMenuOpen && !trainingFlowOpen;
            SmoothShapes.Rectangle(TrainingClearButton, 10, over ? Gui.AccentColor : Gui.PanelColor);
            SmoothShapes.Border(TrainingClearButton, 10, 2, over ? Gui.SakuraColor : Gui.BorderColor);
            Gui.DrawCentered("解除", TrainingClearButton, 25, over ? Gui.OnAccentColor : Gui.TextColor);
        }
        TrainingText(state, clear ? TrainingClearButton.X - 16 : bubble.X + bubble.Width - 24, bubble.Y + 15, 25, Gui.SakuraColor, 440, right: true);

        // 操作の案内。押しているキーは光る。止めているときだけ使えるキーは、演奏中はうすくする
        Rectangle panel = new(TrainingBarX, 704, 960, 356);
        SmoothShapes.Rectangle(panel, 20, Gui.PanelColor);
        SmoothShapes.Border(panel, 20, 2, Gui.BorderColor);
        (SystemAction Action, string Text, bool PausedOnly)[] keys =
        {
            (SystemAction.TrainingPreviousSection, "1区間戻る", true), (SystemAction.TrainingNextSection, "1区間進む", true),
            (SystemAction.TrainingPreviousBar, "1小節戻る", true), (SystemAction.TrainingNextBar, "1小節進む", true),
            (SystemAction.TrainingFaster, "曲を速くする", false), (SystemAction.TrainingSlower, "曲を遅くする", false),
            (SystemAction.TrainingAuto, "オートを切り替える", true), (SystemAction.TrainingBranch, "譜面分岐を切り替える", true),
        };
        for (int i = 0; i < keys.Length; i++)
        {
            float x = panel.X + 28 + i % 2 * 462, y = panel.Y + 24 + i / 2 * 70;
            bool usable = (trainingPaused || !keys[i].PausedOnly) && (keys[i].Action != SystemAction.TrainingBranch || course.HasBranch);
            bool held = usable && !trainingMenuOpen && !trainingFlowOpen && TrainingHeld(keys[i].Action);
            Rectangle cap = new(x, y, 92, 54);
            SmoothShapes.Rectangle(cap, 10, held ? Gui.AccentColor : Gui.BoxColor);
            SmoothShapes.Border(cap, 10, 2, held ? Gui.SakuraColor : Gui.BorderColor);
            Color color = usable ? Gui.TextColor : Gui.MutedTextColor;
            string key = TrainingKey(keys[i].Action);
            Gui.DrawCentered(key, cap, key.Length > 3 ? 20 : 30, held ? Gui.OnAccentColor : color);
            TrainingText(keys[i].Text, x + 110, y + 11, 28, held ? Gui.SakuraColor : color, 330);
        }
        bool warn = audioMessage.Length > 0;   // 曲が読めなかったときの注意
        TrainingText(warn ? audioMessage : "区間・小節・オート・分岐は、一時停止中に変更できます。曲を遅くすると、音も低くなります。",
            panel.X + 28, panel.Y + 312, 22, warn ? Color.Orange : Gui.SubTextColor, 900);

        (string Key, string Text)[] buttons =
        {
            (start, trainingPaused ? "演奏する" : "止める"), (TrainingKey(SystemAction.TrainingMenu), "メニュー"), ("Esc", "長押しで終了"),
        };
        for (int i = 0; i < buttons.Length; i++)
        {
            Rectangle area = TrainingButton(i);
            bool main = i == 0, hover = Gui.IsMouseOver(area) && !trainingMenuOpen && !trainingFlowOpen;
            SmoothShapes.Rectangle(area, 22, main ? Gui.AccentColor : hover ? Gui.BoxHoverColor : Gui.BoxColor);
            if (i == 2 && trainingExitHold > 0)   // 押している間、左からたまる
            {
                float width = area.Width * Math.Min(1, trainingExitHold / TrainingExitSeconds);
                Screen.BeginScissorMode((int)area.X, (int)area.Y, (int)width, (int)area.Height);
                SmoothShapes.Rectangle(area, 22, Gui.AccentColor);
                Screen.EndScissorMode();
            }
            SmoothShapes.Border(area, 22, main || hover ? 4 : 2, main || hover ? Gui.SakuraColor : Gui.BorderColor);
            Rectangle cap = new(area.X + 20, area.Y + 16, 112, 52);
            SmoothShapes.Rectangle(cap, 10, Gui.BackgroundColor);
            Gui.DrawCentered(buttons[i].Key, cap, buttons[i].Key.Length > 5 ? 20 : 26, Gui.TextColor);
            TrainingText(buttons[i].Text, area.X + 154, area.Y + 24, 32, main ? Gui.OnAccentColor : Gui.TextColor, 236);
        }
    }
}
