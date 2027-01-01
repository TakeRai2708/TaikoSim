using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// 特訓の「譜面の流れを見る」：小節を1行に4つずつ並べた一覧。ジャンプポイントもここで選ぶ
public partial class PlayScene
{
    private static readonly int[] FlowPerRow = { 2, 4, 8 };
    private static readonly float[] FlowRowHeights = { 190, 142, 104 }, FlowNoteScales = { .80f, .58f, .36f };
    private const float FlowLeft = 90, FlowWidth = 1740, FlowTop = 146, FlowBottom = 984, FlowLabel = 34;

    private bool trainingFlowOpen, trainingFlowPick, trainingFlowPlaying, trainingFlowAutoBefore;
    private int trainingFlowCursor, trainingFlowZoom = 1;
    private float trainingFlowScroll;   // 今の一番上（行。小数もある）

    private int FlowColumns => FlowPerRow[trainingFlowZoom];
    private float FlowRowHeight => FlowRowHeights[trainingFlowZoom];
    private float FlowVisibleRows => (FlowBottom - FlowTop) / FlowRowHeight;
    private static readonly string[] FlowButtons = { "縮小", "拡大", "再生", "閉じる Esc" };
    private static string FlowButtonText(int i) => Platform.MobileHost.Active ? FlowButtons[i].Split(' ')[0] : FlowButtons[i];
    private static Rectangle FlowButton(int i) => new(1130 + i * 178, 40, 166, 56);
    // 選ぶモードに切り替えるボタン（12/24 たけらい「ジャンプポイントもクリックして指定したい」）
    private static readonly Rectangle FlowPickButton = new(884, 40, 234, 56);

    // ジャンプポイントを外すボタン。決まっているときだけ出す（選んでいる途中は「選択をキャンセル」）
    private static readonly Rectangle FlowClearButton = new(744, 40, 128, 56);

    private void OpenTrainingFlow(bool pick)
    {
        trainingFlowOpen = true;
        trainingFlowPick = pick;
        trainingFlowCursor = TrainingMeasure;
        trainingFlowScroll = FlowScrollTarget();
        ClearTrainingInput();
    }

    private void CloseTrainingFlow()
    {
        if (trainingFlowPlaying) PauseTraining();
        if (trainingSection.PickingEnd) trainingSection.Clear();   // 開始だけ選んで閉じたら、無かったことにする
        trainingFlowOpen = false;
        MenuSounds.Ka();
        ClearTrainingInput();
    }

    // 譜面の流れの再生（オート）を終える。元のオート設定に戻す
    private void StopTrainingPreview()
    {
        if (!trainingFlowPlaying) return;
        trainingFlowPlaying = false;
        autoPlay = trainingFlowAutoBefore;
    }

    private void ToggleFlowPlay()
    {
        if (trainingFlowPlaying)
        {
            int stopped = TrainingMeasure;
            PauseTraining();
            SeekTraining(trainingTimeline![stopped], keepReview: false);   // オートの成績は残さない
            trainingScroll.Reset(nowMs);
            return;
        }
        SeekTraining(trainingTimeline![trainingFlowCursor], keepReview: false);
        trainingFlowAutoBefore = autoPlay;
        autoPlay = true;
        trainingFlowPlaying = true;
        StartTraining(leadIn: false);
    }

    // 今の行が見えるように、どこまでスクロールするか
    private float FlowScrollTarget()
    {
        int row = trainingFlowCursor / FlowColumns, rows = (trainingTimeline!.Count + FlowColumns - 1) / FlowColumns;
        float visible = FlowVisibleRows, scroll = trainingFlowScroll;
        if (row < scroll + .5f) scroll = row - 1;
        if (row + 1 > scroll + visible - .5f) scroll = row + 2 - visible;
        return Math.Clamp(scroll, 0, Math.Max(0, rows - visible));
    }

    // true：時計を止めておく。再生中だけ false（いつもの演奏の処理が進む）
    private bool UpdateTrainingFlow(float dt)
    {
        int count = trainingTimeline!.Count, before = trainingFlowCursor;
        float wheel = AppWindow.GetMouseWheelMove();
        bool ctrl = AppWindow.IsKeyDown(KeyboardKey.LeftControl) || AppWindow.IsKeyDown(KeyboardKey.RightControl);   // Ctrl＋ホイールは拡大・縮小
        if (trainingFlowPlaying) trainingFlowCursor = TrainingMeasure;
        else if (trainingPaused)
        {
            int move = (TrainingPressed(KeyboardKey.Right) ? 1 : 0) - (TrainingPressed(KeyboardKey.Left) ? 1 : 0)
                + ((TrainingPressed(KeyboardKey.Down) ? 1 : 0) - (TrainingPressed(KeyboardKey.Up) ? 1 : 0)) * FlowColumns;
            if (wheel != 0 && !ctrl) move -= Math.Sign(wheel) * FlowColumns;
            trainingFlowCursor = Math.Clamp(trainingFlowCursor + move, 0, count - 1);
            if (trainingFlowCursor != before) MenuSounds.Ka();
        }

        bool play = InputManager.IsSystemPressed(SystemAction.TrainingPause) || Gui.Clicked(FlowButton(2));
        int zoom = (KeyPresses.IsPressed(KeyboardKey.Z) || Gui.Clicked(FlowButton(0)) ? 1 : 0)
            - (KeyPresses.IsPressed(KeyboardKey.X) || Gui.Clicked(FlowButton(1)) ? 1 : 0);
        if (ctrl && wheel != 0) zoom = -Math.Sign(wheel);
        if (Gui.Clicked(FlowButton(3))) { CloseTrainingFlow(); return true; }
        if (TrainingClearKey || trainingSection.Ready && Gui.Clicked(FlowClearButton))
        {
            ClearTrainingSection();
            return true;
        }
        if (Gui.Clicked(FlowPickButton))
        {
            if (trainingFlowPlaying) ToggleFlowPlay();   // 再生中は小節を選べないので、止めてから
            trainingFlowPick = !trainingFlowPick;
            if (!trainingFlowPick && trainingSection.PickingEnd) trainingSection.Clear();   // 開始だけ選んでやめた
            MenuSounds.Ka();
            ClearTrainingInput();
            return true;
        }
        if (zoom != 0 && trainingFlowZoom + zoom is >= 0 and < 3)
        {
            trainingFlowZoom += zoom;
            trainingFlowScroll = trainingFlowCursor / FlowColumns - FlowVisibleRows / 2;
            trainingFlowScroll = FlowScrollTarget();
            MenuSounds.Ka();
        }
        else trainingFlowScroll += (FlowScrollTarget() - trainingFlowScroll) * Math.Min(1, dt * 12);

        if (play)
        {
            ToggleFlowPlay();
            return true;
        }
        if (trainingFlowPlaying) return false;

        if (InputManager.IsSystemPressed(SystemAction.TrainingBranch)) CycleTrainingBranch();

        bool decide = KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter);
        bool right = AppWindow.IsMouseButtonPressed(MouseButton.Right);
        for (int m = FirstFlowMeasure; m < count && FlowCell(m).Y < FlowBottom; m++)
        {
            if (FlowCell(m).Y < FlowTop - 1) continue;
            // 右クリック：いつでもジャンプポイント（1回目が開始、2回目が終わり）
            if (right && Gui.IsMouseOver(FlowCell(m)))
            {
                trainingFlowPick = decide = true;
                trainingFlowCursor = m;
                break;
            }
            if (!Gui.Clicked(FlowCell(m))) continue;
            // 移動のときは、1回目のクリックで選んで、同じ小節をもう1回で決定。ジャンプポイントは1回で決める
            decide = trainingFlowPick || trainingFlowCursor == m;
            if (!decide) MenuSounds.Ka();
            trainingFlowCursor = m;
        }
        if (decide)
        {
            MenuSounds.Don();
            if (trainingFlowPick)
            {
                trainingSection.Pick(trainingFlowCursor);
                if (trainingSection.Ready)   // 終わりまで決まったら、開始の小節に戻って待つ
                {
                    trainingFlowOpen = false;
                    MoveTraining(trainingSection.Start!.Value);
                    trainingNotice = $"区間演奏：{trainingSection.Start + 1}〜{trainingSection.End + 1} 小節。{TrainingStartName} でスタート";
                }
            }
            else
            {
                trainingFlowOpen = false;
                MoveTraining(trainingFlowCursor);
            }
        }
        ClearTrainingInput();
        return true;
    }

    private int FirstFlowMeasure => Math.Max(0, (int)trainingFlowScroll * FlowColumns);

    // m 小節目の場所（番号を書く所も入れた枠）
    private Rectangle FlowCell(int m)
    {
        float width = FlowWidth / FlowColumns;
        return new Rectangle(FlowLeft + m % FlowColumns * width, FlowTop + (m / FlowColumns - trainingFlowScroll) * FlowRowHeight, width, FlowRowHeight - 12);
    }

    private Rectangle FlowBar(int m)
    {
        Rectangle cell = FlowCell(m);
        return new Rectangle(cell.X, cell.Y + FlowLabel, cell.Width, cell.Height - FlowLabel);
    }

    // 「自動」のときは達人譜面を出す（どれになるかは成績で決まるので、一番むずかしい譜面）
    private BranchType FlowBranch => trainingBranch ?? BranchType.Master;

    private void DrawTrainingFlow()
    {
        if (!trainingFlowOpen || course == null || trainingTimeline == null) return;
        TrainingTimeline line = trainingTimeline;
        Raylib.DrawRectangle(0, 0, 1920, 1080, Gui.BackgroundColor);

        int first = FirstFlowMeasure, last = first;
        while (last < line.Count && FlowCell(last).Y < FlowBottom) last++;
        Screen.BeginScissorMode(0, (int)FlowTop, 1920, (int)(FlowBottom - FlowTop));
        for (int m = first; m < last; m++)
        {
            Rectangle bar = FlowBar(m);
            Raylib.DrawRectangleRec(bar, Gui.TrackColor);
            if (trainingSection.Contains(m) || trainingSection.PickingEnd && m >= Math.Min(trainingSection.Start!.Value, trainingFlowCursor)
                && m <= Math.Max(trainingSection.Start.Value, trainingFlowCursor))
                Raylib.DrawRectangleRec(FlowCell(m) with { Height = FlowLabel }, Gui.WithAlpha(Gui.SakuraColor, .28f));
        }
        // ゴーゴーの所は、小節の途中からでも色を付ける
        foreach (GoGoRange range in course.GoGoRanges)
            if (range.Branch == null || range.Branch == FlowBranch) FlowSpan(range.StartMs, range.EndMs, first, last, (bar, a, b, _, _) =>
                Raylib.DrawRectangleRec(new Rectangle(a, bar.Y, b - a, bar.Height), Gui.WithAlpha(Gui.AccentColor, .55f)));

        double bpm = 0;
        int nextBpm = 0;
        for (int m = first; m < last; m++)
        {
            Rectangle cell = FlowCell(m), bar = FlowBar(m);
            Raylib.DrawRectangleRec(new Rectangle(bar.X - 1, cell.Y + 4, 3, cell.Height - 4), Gui.TextColor);
            FontManager.Draw((m + 1).ToString(), cell.X + 10, cell.Y + 4, 26, Gui.TextColor);
            while (nextBpm < course.BarLines.Count && course.BarLines[nextBpm].TimeMs <= line[m] + 0.001)
            {
                BarLine item = course.BarLines[nextBpm++];
                if (item.Branch != null && item.Branch != FlowBranch) continue;
                bool changed = Math.Abs(item.Bpm - bpm) > 0.005;
                bpm = item.Bpm;
                if (changed && Math.Abs(item.TimeMs - line[m]) < 0.01)
                    FontManager.Draw($"BPM {bpm:0.##}", cell.X + 74, cell.Y + 7, 21, Gui.SakuraColor);
            }
            string mark = m == trainingSection.Start && m == trainingSection.End ? "開始・終了"
                : m == trainingSection.Start ? "開始" : m == trainingSection.End ? "終了" : "";
            if (mark.Length > 0)
            {
                float width = FontManager.Measure(mark, 21).X + 24;
                Rectangle badge = new(cell.X + cell.Width - width - 6, cell.Y + 3, width, 29);
                SmoothShapes.Rectangle(badge, 8, Gui.AccentColor);
                Gui.DrawCentered(mark, badge, 21, Gui.OnAccentColor);
            }
        }

        // 後ろの音符から描いて、手前の音符が上に重なるようにする（演奏画面と同じ）
        for (int i = course.Notes.Count - 1; i >= 0; i--)
        {
            Note note = course.Notes[i];
            if (note.Branch != null && note.Branch != FlowBranch) continue;
            int from = line.At(note.TimeMs), to = note.IsRoll || note.IsBalloon ? line.At(note.EndTimeMs) : from;
            if (from >= last || to < first) continue;
            DrawFlowNote(note, first, last);
        }

        for (int m = first; m < last && !trainingFlowPlaying; m++)   // マウスが乗っている小節
            if (FlowCell(m).Y >= FlowTop - 1 && Gui.IsMouseOver(FlowCell(m))) SmoothShapes.Border(FlowCell(m), 6, 3, Gui.SakuraColor);
        Rectangle selected = FlowCell(trainingFlowCursor);
        SmoothShapes.Border(selected, 6, 5, new Color(255, 214, 60, 255));
        if (trainingFlowPlaying)
        {
            (Rectangle bar, float x) = FlowPoint(line.PositionOf(viewClock.At(nowMs) - ViewAudioOffsetMs - ConfigManager.Game.EffectiveChartOffsetMs));
            Raylib.DrawRectangleRec(new Rectangle(x - 3, bar.Y - 6, 6, bar.Height + 12), new Color(255, 214, 60, 255));
        }
        Screen.EndScissorMode();

        // 上：題と、マウスで押すボタン
        string title = trainingFlowPick ? "ジャンプポイントの設定" : $"譜面の流れ（1行{FlowColumns}小節）";
        FontManager.Draw(title, FlowLeft, 26, 42, Gui.TextColor);
        string sub = trainingFlowPick
            ? trainingSection.PickingEnd ? $"開始：{trainingSection.Start + 1} 小節　→　終了の小節を選んでください" : "開始の小節を選んでください"
            : trainingSection.Ready ? $"ジャンプポイント：{trainingSection.Start + 1}〜{trainingSection.End + 1} 小節" : "ジャンプポイント：なし";
        if (course.HasBranch) sub += $"　　分岐：{TrainingBranchName(trainingBranch)}{(trainingBranch == null ? "（達人譜面を表示）" : "")}";
        float subWidth = FontManager.Measure(sub, 26).X, subRoom = (trainingSection.Ready ? FlowClearButton.X : FlowPickButton.X) - FlowLeft - 16;
        FontManager.Draw(sub, FlowLeft, 84, subWidth > subRoom ? 26 * subRoom / subWidth : 26, Gui.SakuraColor);
        if (trainingSection.Ready)
        {
            bool over = Gui.IsMouseOver(FlowClearButton);
            SmoothShapes.Rectangle(FlowClearButton, 14, over ? Gui.BoxHoverColor : Gui.BoxColor);
            SmoothShapes.Border(FlowClearButton, 14, 2, Gui.SakuraColor);
            Gui.DrawCentered("解除", FlowClearButton, 26, Gui.TextColor);
        }
        SmoothShapes.Rectangle(FlowPickButton, 14, trainingFlowPick ? Gui.SakuraColor : Gui.IsMouseOver(FlowPickButton) ? Gui.BoxHoverColor : Gui.BoxColor);
        SmoothShapes.Border(FlowPickButton, 14, 2, trainingFlowPick ? Gui.AccentColor : Gui.BorderColor);
        Gui.DrawCentered(trainingFlowPick ? "選択をキャンセル" : "ジャンプポイント", FlowPickButton, 26, trainingFlowPick ? Gui.BackgroundColor : Gui.TextColor);
        for (int i = 0; i < FlowButtons.Length; i++)
        {
            Rectangle area = FlowButton(i);
            bool hover = Gui.IsMouseOver(area);
            SmoothShapes.Rectangle(area, 14, i == 2 ? Gui.AccentColor : hover ? Gui.BoxHoverColor : Gui.BoxColor);
            SmoothShapes.Border(area, 14, 2, i == 2 ? Gui.SakuraColor : Gui.BorderColor);
            Gui.DrawCentered(i != 2 ? FlowButtonText(i) : trainingFlowPlaying ? "停止" : "再生", area, 26, i == 2 ? Gui.OnAccentColor : Gui.TextColor);
        }
        Raylib.DrawRectangleRec(new Rectangle(FlowLeft, FlowBottom + 8, FlowWidth, 2), Gui.BorderColor);
        string help = Platform.MobileHost.Active ? $"小節を押す：選択　{(trainingFlowPick ? "開始と終了の小節を順番に押してください" : "もう一度押す：この小節へ移動")}　なぞる：スクロール"
            : $"← → ↑ ↓：小節を選択　Enter：{(trainingFlowPick ? "決定" : "この小節へ移動")}　{TrainingKey(SystemAction.TrainingPause)}：再生／停止　右クリック：ジャンプポイント　Delete：解除　Ctrl＋ホイール：拡大・縮小"
            + (course.HasBranch ? $"　{TrainingKey(SystemAction.TrainingBranch)}：分岐" : "");
        Gui.DrawCentered(help, new Rectangle(FlowLeft, FlowBottom + 18, FlowWidth, 60), 26, Gui.SubTextColor);
    }

    // 譜面の位置（小節の数。2.5 なら3小節目の真ん中）を、画面の場所に直す
    private (Rectangle Bar, float X) FlowPoint(double position)
    {
        int m = Math.Clamp((int)position, 0, trainingTimeline!.Count - 1);
        Rectangle bar = FlowBar(m);
        return (bar, bar.X + (float)(position - m) * bar.Width);
    }

    private delegate void FlowSpanDraw(Rectangle bar, float from, float to, bool isStart, bool isEnd);

    // 時刻の範囲を、小節ごと（行をまたいだら次の行）に分けて描く
    private void FlowSpan(double startMs, double endMs, int first, int last, FlowSpanDraw draw)
    {
        double a = trainingTimeline!.PositionOf(startMs), b = trainingTimeline.PositionOf(endMs);
        for (int m = Math.Max(first, (int)a); m < last && m < b; m++)
        {
            Rectangle bar = FlowBar(m);
            float from = bar.X + (float)Math.Max(0, a - m) * bar.Width, to = bar.X + (float)Math.Min(1, b - m) * bar.Width;
            draw(bar, from, to, a >= m, b <= m + 1);
        }
    }

    // 小さい音符。絵は今のスキンの音符をそのまま縮めて使う
    private void DrawFlowNote(Note note, int first, int last)
    {
        float scale = FlowNoteScales[trainingFlowZoom], size = NoteSize * scale;
        void Sprite(Texture2D texture, float left, float centerY) =>
            Raylib.DrawTextureEx(texture, new Vector2(left, centerY - size / 2), 0, scale, Color.White);

        if (note.IsRoll)
        {
            bool big = note.IsBig;
            FlowSpan(note.TimeMs, note.EndTimeMs, first, last, (bar, a, b, _, isEnd) =>
            {
                float y = bar.Y + bar.Height / 2;
                if (GetNoteTexture(big ? 8 : 5) is Texture2D body)
                    Raylib.DrawTexturePro(body, new Rectangle(0, 0, body.Width, body.Height), new Rectangle(a, y - size / 2, b - a, size), Vector2.Zero, 0, Color.White);
                else Raylib.DrawRectangleRec(new Rectangle(a, y - (big ? 72 : 48) * scale, b - a, (big ? 144 : 96) * scale), RollColor);
                if (isEnd && GetNoteTexture(big ? 9 : 6) is Texture2D tail) Sprite(tail, b, y);
            });
        }
        (Rectangle at, float x) = FlowPoint(trainingTimeline!.PositionOf(note.TimeMs));
        float centerY = at.Y + at.Height / 2;
        int image = note.IsBalloon ? 10 : note.Type switch
        {
            NoteType.Ka => 1, NoteType.BigDon => 2, NoteType.BigKa => 3, NoteType.Roll => 4, NoteType.BigRoll => 7, _ => 0,
        };
        if (GetNoteTexture(image) is Texture2D head) Sprite(head, x - size / 2, centerY);
        else
        {
            Color color = note.IsRoll ? RollColor : note.IsBalloon ? new Color(240, 130, 40, 255)
                : note.Type is NoteType.Don or NoteType.BigDon ? DonColor : KaColor;
            float radius = (note.IsBig ? 72 : 48) * scale;
            SmoothShapes.Circle(new Vector2(x, centerY), radius + 3, Color.RayWhite);
            SmoothShapes.Circle(new Vector2(x, centerY), radius, color);
        }
    }
}
