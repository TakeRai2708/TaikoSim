using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// 選曲は共通、画面は特訓専用。音符と判定は通常演奏と同じ処理を使う。
public sealed class TrainingScene : PlayScene
{
    public TrainingScene(string path, CourseType? course = null)
        : base(path, course, returnToSelect: true, training: true) { }
}

public partial class PlayScene
{
    private readonly bool isTraining;
    private TrainingTimeline? trainingTimeline;
    private bool trainingPaused;
    private float trainingCountdown;
    private readonly TrainingScrollMotion trainingScroll = new();
    private Judge?[] trainingHistory = Array.Empty<Judge?>();
    private double?[] trainingDeltas = Array.Empty<double?>();
    private int trainingEarlyOk, trainingLateOk;
    private string trainingNotice = "";
    // 再開時に選択した小節より前の音符を描画・判定しないための開始時刻。
    // 通常の特訓開始時や一時停止中の小節移動では制限しない。
    private double trainingNoteStartMs = double.NegativeInfinity;
    // 区間演奏のとき、終わりの小節より後の音符も流さない・判定しない。
    private double trainingNoteEndMs = double.PositiveInfinity;
    private bool IsOutsideTraining(Note note) => isTraining
        && (note.TimeMs + 0.001 < trainingNoteStartMs || note.TimeMs + 0.001 >= trainingNoteEndMs);

    private TrainingSection trainingSection = new();
    private BranchType? trainingBranch;          // null は「自動」（成績で決まる）
    private readonly PlayOptionsPanel trainingOptions = new();
    private bool trainingOptionsWasOpen;
    private float trainingExitHold = -1f;        // Esc を押し続けている秒（-1 は押していない）
    private const float TrainingExitSeconds = 0.8f;
    private const float TrainingSectionTailMs = 300f;   // 区間の最後の音符を遅めに叩いても判定できるように、少し待つ

    private double PlaybackRate => isTraining ? trainingTimeline?.Rate ?? 1.0 : playSpeed * replayRate;

    private static bool IsTrainingKey(KeyboardKey key) => ConfigManager.Key.SystemKeys
        .Any(pair => pair.Key >= SystemAction.TrainingPause && pair.Value == key);   // 特訓のキーは SystemAction の一番後ろに並んでいる

    private static string TrainingKey(SystemAction action) => ConfigManager.Key.SystemKeys
        .GetValueOrDefault(action, KeyboardKey.Null) switch
    {
        KeyboardKey.Left => "←", KeyboardKey.Right => "→", KeyboardKey.Up => "↑", KeyboardKey.Down => "↓",
        KeyboardKey key => key.ToString(),
    };

    private void EnterTraining(Course loaded)
    {
        trainingTimeline = new TrainingTimeline(loaded);
        trainingSection = new TrainingSection();
        OptionBadges.AutoOverride = autoPlay;
    }

    private void ExitTraining()
    {
        trainingOptions.CloseNow();
        OptionBadges.AutoOverride = null;
    }

    private int TrainingMeasure => trainingTimeline?.At(nowMs - AudioOffsetMs) ?? 0;

    // 一時停止中の入力を再開後の打鍵にしない。小節移動と速度変更でも時刻の基準を切り直す。
    private void ClearTrainingInput()
    {
        while (KeyPresses.Next() != 0) { }
        windowsInput.Reset();
        inputScheduler.Reset();
    }

    private void PauseTraining()
    {
        StopTrainingPreview();
        song?.Stop();
        songStarted = false;
        trainingPaused = true;
        trainingScroll.Reset(nowMs);
        trainingCountdown = 0;
        donSound?.Stop();
        kaSound?.Stop();
        balloonSound?.Stop();
        // 止めたときの音（A-Style の Sound/EnsoGame/Pause.ogg。OpenTaiko も特訓で止めたときに Pause.ogg を鳴らす。
        //   TaikøNauts も一時停止メニューを開いたときに鳴っていた：11/9 の録画 2026-11-09 02-25-14.mp4 の 64.7秒）
        MenuVoice.PlaySe("Sound/EnsoGame/Pause.ogg");
        foreach (var voice in comboVoices.Values) voice.Stop();
        ClearTrainingInput();
    }

    private bool UpdateTrainingControls(float dt)
    {
        if (course == null || trainingTimeline == null) return false;
        if (!AppWindow.IsWindowFocused())
        {
            if (!trainingPaused) PauseTraining();
            ClearTrainingInput();
            return true;
        }

        // クリックを受け取る準備。これが無くて、特訓のボタン・メニュー・小節のクリックが全部効かなかった（12/24 たけらい）
        Gui.BeginFrame();
        Gui.ResetClip();
        trainingScroll.Update(dt);
        if (UpdateTrainingExit(dt)) return true;
        // 演奏オプションの板・メニュー・譜面の流れが出ている間は、キーはそちらで使う
        if (UpdateTrainingOptions(dt)) return true;
        if (trainingFlowOpen) return UpdateTrainingFlow(dt);
        if (trainingMenuOpen) { UpdateTrainingMenu(); ClearTrainingInput(); return true; }
        if (InputManager.IsSystemPressed(SystemAction.TrainingMenu) || Gui.Clicked(TrainingButton(1))) { OpenTrainingMenu(); return true; }

        TouchButton touch = TrainingTouched();   // スマホの大きいボタン
        if (touch == TouchButton.Menu) { OpenTrainingMenu(); return true; }
        bool space = InputManager.IsSystemPressed(SystemAction.TrainingPause) || Gui.Clicked(TrainingButton(0))
            || trainingPaused && (KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter));
        int direction = (TrainingHeld(SystemAction.TrainingNextBar) ? 1 : 0)
            - (TrainingHeld(SystemAction.TrainingPreviousBar) ? 1 : 0);
        int move = trainingPaused ? trainingScroll.Repeat(direction, dt) : 0;
        if (touch == TouchButton.NextBar) move = 1;
        else if (touch == TouchButton.PreviousBar) move = -1;
        int speed = (InputManager.IsSystemPressed(SystemAction.TrainingFaster) || touch == TouchButton.Faster ? 1 : 0)
            - (InputManager.IsSystemPressed(SystemAction.TrainingSlower) || touch == TouchButton.Slower ? 1 : 0);

        if (speed != 0)
        {
            int wanted = Math.Clamp(trainingTimeline.SpeedTenths + speed, 5, 10);
            if (wanted != trainingTimeline.SpeedTenths)
            {
                // 曲の時刻はそのままにして、次のフレームから新しい速度で鳴らし直す。
                song?.Stop();
                songStarted = false;
                if (song == null || song.SetPlaybackRate(wanted / 10.0))
                {
                    trainingTimeline.SetSpeed(wanted);
                    trainingNotice = "";
                }
                else trainingNotice = "曲の速さを変更できませんでした。元の速さのまま再生します。";
                ClearTrainingInput();
                return true;
            }
        }

        if (space)
        {
            if (trainingPaused) StartTraining();
            else PauseTraining();
            return true;
        }

        if (trainingPaused)
        {
            if (TrainingClearKey || trainingSection.Start != null && Gui.Clicked(TrainingClearButton)) ClearTrainingSection();
            else if (move != 0) MoveTraining(TrainingMeasure + move);
            else if (InputManager.IsSystemPressed(SystemAction.TrainingPreviousSection) || touch == TouchButton.PreviousSection)
                MoveTraining(TrainingSection.MoveDivision(TrainingMeasure, trainingTimeline.Count, -1));
            else if (InputManager.IsSystemPressed(SystemAction.TrainingNextSection) || touch == TouchButton.NextSection)
                MoveTraining(TrainingSection.MoveDivision(TrainingMeasure, trainingTimeline.Count, +1));
            else if (InputManager.IsSystemPressed(SystemAction.TrainingAuto) || touch == TouchButton.Auto) ToggleTrainingAuto();
            else if (InputManager.IsSystemPressed(SystemAction.TrainingBranch) || touch == TouchButton.Branch) CycleTrainingBranch();
            ClearTrainingInput();
            return true;
        }
        if (trainingCountdown > 0)
        {
            trainingCountdown = Math.Max(0, trainingCountdown - dt);
            ClearTrainingInput();
            return true;
        }
        return false;
    }

    // ジャンプポイントを外す（12/31 たけらい「解除方法いまいちわからん」：前は譜面の流れの Delete だけだった）
    private void ClearTrainingSection()
    {
        if (trainingSection.Start == null) return;
        if (trainingFlowPlaying) ToggleFlowPlay();
        else if (!trainingPaused) PauseTraining();
        trainingSection.Clear();
        MenuSounds.Ka();
        double shown = trainingScroll.Position;
        SeekTraining(trainingTimeline![TrainingMeasure]);   // 消えていた、区間より後ろの音符も見えるようにする
        trainingScroll.MoveFrom(shown, nowMs);
        trainingNotice = "ジャンプポイントを解除しました";
    }

    private static bool TrainingClearKey => KeyPresses.IsPressed(KeyboardKey.Delete) || KeyPresses.IsPressed(KeyboardKey.Backspace);

    // 止まっているときに、その小節へなめらかに動く
    private void MoveTraining(int measure)
    {
        if (trainingTimeline == null) return;
        measure = Math.Clamp(measure, 0, trainingTimeline.Count - 1);
        double shown = trainingScroll.Position;
        SeekTraining(trainingTimeline[measure]);
        trainingScroll.MoveFrom(shown, nowMs);
    }

    // 選んでいる小節から演奏する。leadIn：2小節前から助走するか（譜面の流れの再生では、その小節からすぐ始める）
    private void StartTraining(bool leadIn = true)
    {
        if (trainingTimeline == null) return;
        int measure = trainingSection.StartFrom(TrainingMeasure);
        double targetMs = trainingTimeline[measure];
        if (measure == 0 && leadIn) Restart(); // 先頭は従来の開始前の余白を使う
        else
        {
            // 判定・連打・オートは選択小節を開始点として準備し、時計だけ2小節前に戻す。
            SeekTraining(targetMs, keepReview: false);
            nowMs = (leadIn ? trainingTimeline.LeadInStart(measure) : targetMs) + AudioOffsetMs;
        }
        trainingNoteStartMs = targetMs;
        if (trainingSection.Enabled) LimitTrainingEnd(trainingTimeline.EndOf(trainingSection.End!.Value));
        trainingScroll.Reset(nowMs);
        trainingPaused = false;
        trainingNotice = trainingSection.Enabled ? $"区間演奏：{trainingSection.Start + 1}〜{trainingSection.End + 1} 小節"
            : measure == 0 ? "曲の最初から再生しています"
            : $"{Math.Min(2, measure)}小節前から再生しています（選択小節より前の音符は流れません）";
        ClearTrainingInput();
    }

    // 区間の終わりから後ろの音符は、採点の数に入れないで、済んだことにする（表示は IsOutsideTraining で消える）
    private void LimitTrainingEnd(double endMs)
    {
        trainingNoteEndMs = endMs;
        for (int i = 0; i < course!.Notes.Count; i++)
        {
            Note note = course.Notes[i];
            if (note.TimeMs + 0.001 < endMs) continue;
            if (IsHittable(note)) judges[i] = Judge.Bad;
            if (note.IsRoll || note.IsBalloon) balloonPopped[i] = true;
        }
    }

    private void ToggleTrainingAuto()
    {
        autoPlay = !autoPlay;   // この特訓の間だけ。設定の「オートプレイ」は変えない
        OptionBadges.AutoOverride = autoPlay;
        MenuSounds.Ka();
        trainingNotice = autoPlay ? "オート：オン（次の再生から）" : "オート：オフ";
    }

    private static string TrainingBranchName(BranchType? branch) => branch switch
    {
        BranchType.Normal => "普通譜面", BranchType.Expert => "玄人譜面", BranchType.Master => "達人譜面", _ => "自動",
    };

    private void CycleTrainingBranch()
    {
        MenuSounds.Ka();
        if (course?.HasBranch != true)
        {
            trainingNotice = "この譜面には分岐がありません";
            return;
        }
        trainingBranch = trainingBranch switch
        {
            null => BranchType.Normal, BranchType.Normal => BranchType.Expert, BranchType.Expert => BranchType.Master, _ => null,
        };
        double shown = trainingScroll.Position;
        SeekTraining(trainingTimeline![TrainingMeasure]);   // 見えている音符とレーンの色を、選んだ分岐にする
        trainingScroll.MoveFrom(shown, nowMs);
        trainingNotice = $"譜面分岐：{TrainingBranchName(trainingBranch)}";
    }

    // Esc：開いている板を閉じる → 演奏中なら止める。押し続けると選曲へ（UpdateTrainingExit）
    private void TrainingBack()
    {
        if (trainingOptions.IsOpen) trainingOptions.Close();
        else if (trainingFlowOpen) CloseTrainingFlow();
        else if (trainingMenuOpen) { trainingMenuOpen = false; MenuSounds.Ka(); }
        else
        {
            if (!trainingPaused) PauseTraining();
            // ここから押し続けたら終わる。Esc を押したコマは、本体（Game.Update）が「戻る」に使って Update を呼ばないので、
            //   UpdateTrainingExit では「押された」を見つけられない（12/24 たけらい「長押しで終わるができない」）
            trainingExitHold = 0f;
        }
    }

    private bool UpdateTrainingExit(float dt)
    {
        bool open = trainingOptions.IsOpen || trainingFlowOpen || trainingMenuOpen;
        bool mouse = Gui.IsMouseOver(TrainingButton(2));   // ボタンをマウスで長押ししてもよい
        bool down = AppWindow.IsKeyDown(KeyConfig.BackKey) || mouse && AppWindow.IsMouseButtonDown(MouseButton.Left);
        if (open || !down) trainingExitHold = -1f;
        else if (KeyPresses.IsPressed(KeyConfig.BackKey) || mouse && AppWindow.IsMouseButtonPressed(MouseButton.Left)) trainingExitHold = 0f;
        else if (trainingExitHold >= 0f) trainingExitHold += dt;
        if (trainingExitHold < TrainingExitSeconds) return false;
        trainingExitHold = -1f;
        QuitPlay();
        return true;
    }

    // 演奏オプションの板。閉じたら、変えた設定で譜面を読み直す（あべこべ・ランダム・音色など）
    private bool UpdateTrainingOptions(float dt)
    {
        if (trainingOptions.IsOpen)
        {
            trainingOptions.Update(dt);
            trainingOptionsWasOpen = true;
            if (trainingOptions.IsOpen) return true;
        }
        if (!trainingOptionsWasOpen) return false;
        trainingOptionsWasOpen = false;
        int measure = TrainingMeasure;
        autoPlay = ConfigManager.Game.AutoPlay;
        OptionBadges.AutoOverride = autoPlay;
        autoRollPerSecond = ConfigManager.Game.AutoRollPerSecond;
        hiSpeed = ConfigManager.Game.HiSpeed > 0f ? ConfigManager.Game.HiSpeed : 1f;
        LoadChart();
        if (course == null || trainingTimeline == null) return true;
        donSound?.Dispose();
        kaSound?.Dispose();
        (donSound, kaSound) = HitSounds.LoadPair(ConfigManager.Game.HitSound);
        PrepareJudge();
        SeekTraining(trainingTimeline[measure], keepReview: false);
        trainingScroll.Reset(nowMs);
        trainingNotice = "演奏オプションを変更しました";
        ClearTrainingInput();
        return true;
    }

    private void SeekTraining(double chartMs, bool keepReview = true)
    {
        if (course == null) return;
        var history = trainingHistory;
        var deltas = trainingDeltas;
        int early = trainingEarlyOk, late = trainingLateOk;
        int good = goodCount, ok = okCount, bad = badCount, roll = totalRollHits;
        int previousCombo = combo, previousMaxCombo = maxCombo;
        double gauge = stats.Gauge;
        long score = stats.Score;
        // 履歴を見ているだけでクリア背景が最初に戻ったり、通常背景へ戻ったりしないようにする。
        Restart(keepBackground: keepReview, preserveTrainingVisuals: keepReview);
        if (keepReview)
        {
            trainingHistory = history;
            trainingDeltas = deltas;
            trainingEarlyOk = early; trainingLateOk = late;
            goodCount = good; okCount = ok; badCount = bad; totalRollHits = roll;
            combo = previousCombo; maxCombo = previousMaxCombo;
            stats.SetGauge(gauge);
            stats.SetScore(score);
        }
        nowMs = chartMs + AudioOffsetMs;
        trainingPaused = true;
        trainingCountdown = 0;

        // 飛ばした音符は採点しない。戻ったときは判定・連打・風船・演出を作り直す。
        for (int i = 0; i < course.Notes.Count; i++)
        {
            Note note = course.Notes[i];
            if (IsHittable(note) && note.TimeMs < chartMs) judges[i] = Judge.Bad;
            if ((note.IsRoll || note.IsBalloon) && note.EndTimeMs <= chartMs) balloonPopped[i] = true;
        }
        while (nextHittable < hittable.Length && course.Notes[hittable[nextHittable]].TimeMs < chartMs) nextHittable++;
        // 過去の分岐は成績0で再評価。先の分岐は、ここからの練習の成績で決める。
        branches.Advance(chartMs);
        while (autoHits.TryPeek(out _, out double time) && time < chartMs) autoHits.Dequeue();
        if (autoPlay && autoRollPerSecond > 0)
        {
            foreach (int i in rolls)
            {
                Note note = course.Notes[i];
                if (note.TimeMs >= chartMs || note.EndTimeMs <= chartMs) continue;
                int tick = (int)Math.Ceiling((chartMs - note.TimeMs) * autoRollPerSecond / 1000.0);
                double at = note.TimeMs + tick * 1000.0 / autoRollPerSecond;
                if (at < note.EndTimeMs) autoHits.Enqueue((i, tick), at);
            }
        }
        trainingNotice = "一時停止中は判定の履歴を確認できます。再開すると集計がリセットされます";
        ClearTrainingInput();
    }

    private void UpdateTrainingEnd()
    {
        if (course == null || trainingTimeline == null) return;
        double gameMs = nowMs - AudioOffsetMs;
        bool section = trainingSection.Enabled && !double.IsPositiveInfinity(trainingNoteEndMs);
        if (gameMs < (section ? trainingNoteEndMs + TrainingSectionTailMs : trainingTimeline.EndMs + 1000)) return;
        bool preview = trainingFlowPlaying;
        double shown = nowMs;
        PauseTraining();
        if (section)
        {
            // 区間の終わり：止めて、開始の小節へ戻る（12/24 たけらい「終わったら止めて最初のところに戻る」）。成績は見えたまま
            SeekTraining(trainingTimeline[trainingSection.Start!.Value], keepReview: !preview);
            trainingScroll.MoveFrom(shown, nowMs);
            trainingNotice = $"区間の終わりです。{TrainingStartName} でもう一度";
        }
        else
        {
            if (preview) SeekTraining(trainingTimeline[trainingTimeline.Count - 1], keepReview: false);   // オートの成績は残さない
            trainingNotice = "曲の終わりです。前の小節に戻って練習を続けられます";
        }
        if (preview) trainingFlowCursor = TrainingMeasure;   // 譜面の流れの枠も、止まった小節へ
    }

    private static bool TrainingHeld(SystemAction action) =>
        ConfigManager.Key.SystemKeys.TryGetValue(action, out KeyboardKey key) && AppWindow.IsKeyDown(key);

    private void ResetTrainingReview()
    {
        if (!isTraining) return;
        trainingHistory = new Judge?[course?.Notes.Count ?? 0];
        trainingDeltas = new double?[trainingHistory.Length];
        trainingEarlyOk = trainingLateOk = 0;
    }

    private void RecordTrainingJudge(int index, Judge judge, double? delta)
    {
        if (!isTraining || index < 0 || index >= trainingHistory.Length || delta == null) return;
        trainingHistory[index] = judge;
        trainingDeltas[index] = delta;
        if (judge == Judge.Ok)
        {
            if (delta < 0) trainingEarlyOk++;
            else trainingLateOk++;
        }
    }

    // ノーツの上端からすぐ上。判定枠の150px画像とは別に、小さい文字を置く。
    private void DrawTrainingReview(double viewMs)
    {
        if (!isTraining || !trainingPaused || course == null) return;
        for (int i = 0; i < trainingHistory.Length && i < course.Notes.Count; i++)
        {
            if (trainingHistory[i] is not Judge judge) continue;
            Note note = course.Notes[i];
            if (IsOutsideTraining(note)) continue;
            float x = GetX(note.TimeMs, note.Bpm, note.Scroll, viewMs);
            if (x < LaneX + 30 || x > Screen.Width - 30) continue;
            string text = judge == Judge.Good ? "良" : judge == Judge.Bad ? "不可"
                : trainingDeltas[i] < 0 ? "−可" : "+可";
            Color color = judge == Judge.Good ? new Color(255, 197, 78, 255)
                : judge == Judge.Bad ? Gui.SubTextColor
                : trainingDeltas[i] < 0 ? Gui.SakuraColor : new Color(255, 168, 130, 255);
            const float size = 26;
            float width = FontManager.Measure(text, size).X;
            FontManager.DrawOutlined(text, x - width / 2, NoteY - NoteHalf - size - 3,
                size, color, Color.Black, 2);
        }
    }

}
