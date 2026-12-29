using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Diagnostics;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// リプレイ：演奏を残す・残した演奏を流す（12/29 たけらい）
//
//   残す：ふつうの1人の演奏だけ（オート・段位・オンライン・2人プレイ・特訓は残さない）。最後まで演奏したら保存する
//   流す：手で叩いたときと同じ判定（Hit・AdvanceTo）に、残した打を同じ順で入れる。判定の作りは1つだけ
//   動かす所を変える：最初から音も絵も出さずに計算し直して、そこから続ける（判定は前の打に左右されるため）
public partial class PlayScene
{
    /// <summary>流しているリプレイ（ふつうの演奏では null）</summary>
    internal ReplayData? Replay { get; private init; }
    public bool IsReplay => Replay != null;

    /// <summary>リプレイを流す演奏画面</summary>
    internal static PlayScene ForReplay(ReplayData replay, string path, bool returnToSelect, bool fromList = false) =>
        new(path, replay.Course, returnToSelect) { Replay = replay, fromReplayList = fromList };
    private bool fromReplayList;   // 終わったら、リプレイの一覧へ戻る

    // ===== 残す =====

    private readonly List<ReplayHit> recordedHits = new();
    private double advancedMs = double.NegativeInfinity;   // 見逃しと分岐を、どこまで進めたか
    private byte[] chartHash = [];
    private bool[] noteColors = [];
    private bool doron;
    private bool abekobe;
    private NoteRandom noteOption;
    private SongBestRecord bestBefore;

    private bool RecordsReplay => !IsReplay && !autoPlay && !isTraining && !localPlay && !IsOnline && dan == null;

    // 譜面を読んだとき：演奏オプションの入れかえと、残すもの
    private void ApplyNoteOptions(Course loaded)
    {
        abekobe = Replay?.Abekobe ?? ConfigManager.Game.Abekobe;
        noteOption = Replay?.Random ?? ConfigManager.Game.Random;
        if (Replay == null) NoteOptions.Apply(loaded, abekobe, noteOption, noteRandom);
        else if (!ReplayData.HashOf(path).AsSpan().SequenceEqual(Replay.ChartHash) || !Replay.ApplyColors(loaded))
        {
            course = null;
            error = "演奏したあとに譜面が変更されているため、このリプレイは再生できません";
            return;
        }
        if (!RecordsReplay) return;
        chartHash = ReplayData.HashOf(path);
        noteColors = ReplayData.NoteColors(loaded);
    }

    private void RecordReplayHit(DrumPart part, double judgeMs)
    {
        if (RecordsReplay) recordedHits.Add(new ReplayHit(part, judgeMs, Math.Max(judgeMs, advancedMs)));
    }

    private ReplayData? FinishReplayRecord(PlayResultData result)
    {
        if (IsReplay) return Replay;
        if (!RecordsReplay || chart == null || course == null) return null;
        var data = new ReplayData
        {
            Title = result.Title, Key = SongHistory.KeyFor(path), ChartHash = chartHash, Course = course.Type, Level = course.Level,
            PlayedAt = DateTime.Now, Profile = SongHistory.ActiveProfile, Player = PlayerDataStore.NamePlate(SongHistory.ActiveProfile).Name ?? "",
            Score = stats.Score, Good = goodCount, Ok = okCount, Bad = badCount, Roll = totalRollHits, MaxCombo = maxCombo,
            Result = end.Result, NotSaved = result.AutoPlayed, Before = bestBefore,
            PlaySpeed = playSpeed, HiSpeed = hiSpeed, Doron = doron, Abekobe = abekobe, Random = noteOption,
            IsKa = noteColors, Hits = recordedHits.ToList(),
        };
        // ゲストは記録を残さないので、ファイルにもしない（リザルトからは見られる）
        if (!SongHistory.IsGuest) ReplayStore.SaveInBackground(data);
        return data;
    }

    // ===== 流す =====

    private static readonly double[] ReplayRates = { 0.5, 0.75, 1.0 };
    private const double ReplayJumpMs = 5000;

    private int replayCursor;
    private double replayRate = 1.0;
    private bool replayPaused;
    private bool replaySilent;       // 音も絵も出さずに計算しているところ
    private double? replaySeek;      // 次の Update で動く先
    private readonly List<(double TimeMs, bool Bad)> replayMarks = new();   // 可・不可の場所

    private void AddReplayMark(double timeMs, bool bad) { if (collectMarks) replayMarks.Add((timeMs, bad)); }
    private bool collectMarks;

    // 残した打を、gameMs まで入れる
    private void ProcessReplay(double gameMs)
    {
        List<ReplayHit> hits = Replay!.Hits;
        while (replayCursor < hits.Count && hits[replayCursor].AdvanceMs <= gameMs)
        {
            ReplayHit hit = hits[replayCursor++];
            AdvanceTo(hit.AdvanceMs);
            Hit(hit.Part, KeyboardKey.Null, hit.JudgeMs);
        }
        AdvanceTo(gameMs);
    }

    // 最初から gameMs まで、音も絵も出さずに計算する
    private void ComputeReplay(double gameMs)
    {
        Restart(keepBackground: true);
        var (don, ka, balloon) = (donSound, kaSound, balloonSound);
        donSound = kaSound = balloonSound = null;
        stats.ScoreAdded -= hud.OnScoreAdded;
        replaySilent = true;
        try { ProcessReplay(gameMs); }
        finally
        {
            replaySilent = false;
            stats.ScoreAdded += hud.OnScoreAdded;
            (donSound, kaSound, balloonSound) = (don, ka, balloon);
        }
        // 計算の途中で出た演出は捨てて、今の状態だけにする
        effects.Reset();
        if (combo > 0) effects.SetCombo(combo, carryOver: true);
        hud.SkipTo(stats.Score);
        scoreRank.SkipTo(stats);
        branchLane.Reset(course?.HasBranch ?? false, branches.Current);
        chara.Reset(stats.IsClear, stats.IsMax);
        shownJudge = null;
        judgeTimer = rollShowTimer = popTimer = 0f;
        shownRoll = poppedBalloon = charaBalloon = -1;
        puchiReactionMs = double.NegativeInfinity;
        inputLog.Clear();
    }

    // 始める前に、一度最後まで計算する：可・不可の場所を集めて、演奏したときと同じ結果になるかも確かめる
    private void PrepareReplay()
    {
        if (Replay == null || course == null) return;
        replayMarks.Clear();
        collectMarks = true;
        ComputeReplay(double.MaxValue);
        collectMarks = false;
        bool same = stats.Score == Replay.Score && goodCount == Replay.Good && okCount == Replay.Ok && badCount == Replay.Bad
            && totalRollHits == Replay.Roll && maxCombo == Replay.MaxCombo;
        replayMarks.Sort();
        DebugLog.Event("リプレイ", $"{Replay.Title}　{(same ? "結果が一致" : "結果が違う")}：" +
            $"演奏 {Replay.Score}（良{Replay.Good} 可{Replay.Ok} 不可{Replay.Bad} 連打{Replay.Roll} 最大{Replay.MaxCombo}）　" +
            $"再生 {stats.Score}（良{goodCount} 可{okCount} 不可{badCount} 連打{totalRollHits} 最大{maxCombo}）");
        ReplayMatches = same;
        replayNotice = same ? 0f : Gui.NoticeSeconds;
        Restart();
    }
    /// <summary>計算し直した結果が、演奏したときと同じだったか</summary>
    internal bool ReplayMatches { get; private set; }
    private float replayNotice;

    private void SeekReplay(double toMs)
    {
        if (course == null) return;
        double start = Math.Min(0, course.BarLines.Count > 0 ? course.BarLines[0].TimeMs : 0) - 3000;
        toMs = Math.Clamp(toMs, start, course.EndTimeMs);
        ComputeReplay(toMs - AudioOffsetMs);
        nowMs = toMs;   // 曲は UpdateSongSync が、この位置から鳴らし直す
        ApplyMusicVolume(1f);
    }

    private void SetReplayRate(double rate)
    {
        if (rate == replayRate) return;
        song?.Stop();
        songStarted = false;
        if (song == null || song.SetPlaybackRate(playSpeed * rate)) replayRate = rate;
        else song.SetPlaybackRate(playSpeed * replayRate);
    }

    private void ToggleReplayPause()
    {
        replayPaused = !replayPaused;
        song?.Stop();
        songStarted = false;
        MenuSounds.Ka();
    }

    // 次の可・不可の少し前へ
    private const double ReplayMarkLeadMs = 1000;
    private void NextReplayMark()
    {
        foreach (var (timeMs, _) in replayMarks)
            if (timeMs - ReplayMarkLeadMs > nowMs + 1) { replaySeek = timeMs - ReplayMarkLeadMs; return; }
    }

    // 止まっている間は true（時計と判定を進めない）
    private bool UpdateReplay(float dt)
    {
        if (Replay == null) return false;
        if (replayNotice > 0f) replayNotice -= dt;
        replayBarTimer = Math.Max(0f, replayBarTimer - dt);
        replayBarShown = Math.Clamp(replayBarShown + (replayPaused || replayBarTimer > 0f || replayDrag != null ? dt : -dt) / 0.18f, 0f, 1f);
        if (AppWindow.GetMouseDelta() != Vector2.Zero || AppWindow.IsMouseButtonDown(MouseButton.Left)) replayBarTimer = ReplayBarSeconds;

        int rate = Array.IndexOf(ReplayRates, replayRate);
        bool used = true;
        if (KeyPresses.IsPressed(KeyboardKey.Space)) ToggleReplayPause();
        else if (KeyPresses.IsPressed(KeyboardKey.Left)) replaySeek = nowMs - ReplayJumpMs;
        else if (KeyPresses.IsPressed(KeyboardKey.Right)) replaySeek = nowMs + ReplayJumpMs;
        else if (KeyPresses.IsPressed(KeyboardKey.Up)) SetReplayRate(ReplayRates[Math.Min(rate + 1, ReplayRates.Length - 1)]);
        else if (KeyPresses.IsPressed(KeyboardKey.Down)) SetReplayRate(ReplayRates[Math.Max(rate - 1, 0)]);
        else if (KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter)) NextReplayMark();
        else used = false;
        if (used) replayBarTimer = ReplayBarSeconds;

        if (replaySeek is double to)
        {
            replaySeek = null;
            SeekReplay(to);
        }
        if (!replayPaused) return false;
        hud.Update(dt, stats.Score);
        effects.Update(dt);
        branchLane.Update(dt);
        UpdatePlayAmbience(dt);
        ClearTrainingInput();
        return true;
    }

    // ===== 操作バー（画面の下。さわらなければ3秒で下へ消える） =====

    private const float ReplayBarSeconds = 3f;
    private float replayBarTimer = ReplayBarSeconds;
    private float replayBarShown;
    private double? replayDrag;   // つまみを動かしている間の場所

    private static string ReplayClock(double ms)
    {
        int seconds = (int)Math.Max(0, ms / 1000);
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    private void DrawReplay()
    {
        if (Replay == null || course == null) return;
        if (replayNotice > 0f) Gui.Notice("このバージョンでは、演奏したときと結果が一致しません", replayNotice);
        if (replayBarShown <= 0f) return;
        Gui.BeginFrame();

        float ease = 1f - MathF.Pow(1f - replayBarShown, 3f);
        bool phone = Platform.MobileHost.Active;   // スマホは、指で押しやすい大きさに
        Rectangle panel = phone ? new(40f, 1080f - 284f * ease, 1840f, 256f) : new(40f, 1080f - 236f * ease, 1840f, 200f);
        UiTheme.FillPanel(panel, 22f, 0.96f);
        SmoothShapes.Border(panel, 22f, 1.5f, Gui.BorderColor);

        // 時間と、可・不可の印
        double length = Math.Max(1, course.EndTimeMs);
        double shown = Math.Clamp(replayDrag ?? nowMs, 0, length);
        Rectangle track = new(panel.X + (phone ? 150f : 128f), panel.Y + (phone ? 56f : 44f), panel.Width - (phone ? 300f : 256f), 12f);
        Gui.DrawCentered(ReplayClock(shown), new Rectangle(panel.X + 20f, track.Y - 14f, phone ? 110f : 96f, 40f), phone ? 36 : 26, Gui.TextColor);
        Gui.DrawCentered(ReplayClock(length), new Rectangle(panel.X + panel.Width - (phone ? 130f : 116f), track.Y - 14f, phone ? 110f : 96f, 40f), phone ? 36 : 26, Gui.TextColor);
        SmoothShapes.Rectangle(track, 6f, Gui.TrackColor);
        float x = track.X + track.Width * (float)(shown / length);
        if (x - track.X > 6f) SmoothShapes.Rectangle(new Rectangle(track.X, track.Y, x - track.X, track.Height), 6f, Gui.AccentColor);
        foreach (var (timeMs, bad) in replayMarks)
        {
            float mark = track.X + track.Width * (float)Math.Clamp(timeMs / length, 0, 1);
            if (bad) SmoothShapes.Rectangle(new Rectangle(mark - 3f, track.Y - 11f, 6f, 34f), 3f, ReplayBadColor);
            else SmoothShapes.Rectangle(new Rectangle(mark - 2f, track.Y - 6f, 4f, 24f), 2f, Gui.TextColor);
        }
        SmoothShapes.Circle(new Vector2(x, track.Y + 6f), phone ? 20f : 14f, Gui.TextColor);

        bool ready = replayBarShown >= 1f;
        Rectangle grab = phone ? new(track.X - 24f, track.Y - 44f, track.Width + 48f, 96f) : new(track.X - 14f, track.Y - 20f, track.Width + 28f, 52f);
        if (ready && replayDrag == null && Gui.Clicked(grab)) replayDrag = shown;
        if (replayDrag != null)
        {
            replayDrag = Math.Clamp((Screen.GetMousePosition().X - track.X) / track.Width, 0f, 1f) * length;
            if (!AppWindow.IsMouseButtonDown(MouseButton.Left)) { replaySeek = replayDrag; replayDrag = null; }
        }

        // ボタン
        float left = panel.X + 32f, y = panel.Y + (phone ? 126f : 86f), tall = phone ? 100f : 60f, text = phone ? 34f : 24f;
        Rectangle Next(float width) { Rectangle r = new(left, y, width, tall); left += width + 14f; return r; }
        bool back = Gui.Button(Next(phone ? 240f : 150f), "5秒戻る", text);
        bool toggle = Gui.PrimaryButton(Next(phone ? 270f : 170f), replayPaused ? "再生" : "一時停止", phone ? 38 : 26);
        bool forward = Gui.Button(Next(phone ? 240f : 150f), "5秒進む", text);
        bool next = Gui.Button(Next(phone ? 330f : 220f), "次の可・不可へ", text);
        left += 16f;
        int rate = Array.IndexOf(ReplayRates, replayRate);
        int picked = Gui.Segmented("replayRate", Next(phone ? 460f : 330f), new[] { "0.5倍", "0.75倍", "1倍" }, rate);
        bool close = Gui.Button(new Rectangle(panel.X + panel.Width - 182f, y, 150f, tall), "終わる", text);
        if (!phone) Gui.DrawCentered($"リプレイ　{Replay.PlayedAt:M月d日 H:mm}", new Rectangle(left, y, panel.X + panel.Width - 200f - left, 60f), 24, Gui.SubTextColor);
        if (!phone) Gui.DrawCentered("Space：再生・一時停止　　← →：5秒　　↑ ↓：速さ　　Enter：次の可・不可　　Esc：終わる",
            new Rectangle(panel.X, panel.Y + 154f, panel.Width, 32f), 20, Gui.SubTextColor);
        if (!ready) return;
        if (back) replaySeek = nowMs - ReplayJumpMs;
        else if (forward) replaySeek = nowMs + ReplayJumpMs;
        else if (toggle) ToggleReplayPause();
        else if (next) NextReplayMark();
        else if (picked != rate) SetReplayRate(ReplayRates[picked]);
        else if (close) QuitPlay();
    }
    private static readonly Color ReplayBadColor = new(110, 160, 255, 255);
}
