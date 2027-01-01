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

    /// <summary>リプレイの一覧へ行くキー（リザルトから見たときだけ。一覧から見たときは「終わる」で戻る）</summary>
    internal const KeyboardKey ReplayListKey = KeyboardKey.F7;
    private bool CanOpenReplayList => Replay != null && !fromReplayList;
    private void OpenReplayList()
    {
        StopSong();
        SceneManager.Simple(ReplayListScene.FromPlay(Replay!, returnToSelect));
    }

    /// <summary>動画にしたときの、演奏画面のだいたいの長さ（秒）。譜面を読めていなければ null。Enter のあとに呼ぶ</summary>
    internal double? VideoSeconds => course == null ? null
        : Math.Max(0, course.EndTimeMs + EndAfterChartEndMs - nowMs) / 1000 / PlaybackRate + EndFadeSeconds + EndBlackSeconds;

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
        Video.VideoAudio? video = replaySilent ? null : Video.VideoClock.Audio;
        while (replayCursor < hits.Count && hits[replayCursor].AdvanceMs <= gameMs)
        {
            ReplayHit hit = hits[replayCursor++];
            AdvanceTo(hit.AdvanceMs);
            if (video != null) video.LateSeconds = (gameMs - hit.JudgeMs) / 1000 / PlaybackRate;   // 動画の音は、叩いた時刻ちょうどに入れる
            Hit(hit.Part, KeyboardKey.Null, hit.JudgeMs);
        }
        if (video != null) video.LateSeconds = 0;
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

        if (CanOpenReplayList && KeyPresses.IsPressed(ReplayListKey)) { OpenReplayList(); return true; }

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
            replayHeadSeen = true;   // 動いた先が見えるようにする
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

    // バーの拡大（12/31 たけらい「コントロール押しながらマウスのスクロールしたらズームの倍率変えれるように」）
    //   Ctrl＋ホイール：マウスの所を中心に拡大・縮小　ホイールだけ：拡大しているとき、左右に動かす
    private const double ReplayZoomStep = 1.25, ReplayMinSpanMs = 4000;   // いちばん大きくして、バー全体で4秒
    private double replayZoom = 1, replayZoomTo = 1;
    private double replayViewStart;                       // バーの左はしの時間
    private double replayZoomAt;                          // 拡大の中心の時間（replayZoomX の所に置いたままにする）
    private double replayZoomX;
    private bool replayHeadSeen = true;                   // 再生している所が、見えている範囲に入っているか

    // 見えている範囲（はじめの時間と長さ）を決める。shown：つまみの時間
    private (double Start, double Span) ReplayView(double length, double shown, float dt)
    {
        double most = Math.Max(1, length / ReplayMinSpanMs);
        replayZoomTo = Math.Clamp(replayZoomTo, 1, most);
        bool moving = Math.Abs(replayZoomTo / replayZoom - 1) > 0.002;
        replayZoom = moving ? replayZoom * Math.Pow(replayZoomTo / replayZoom, 1 - Math.Exp(-18 * dt)) : replayZoomTo;
        double span = length / replayZoom;
        if (moving) replayViewStart = replayZoomAt - replayZoomX * span;
        // 再生している所が右へ出ていくときは、いっしょに動く。ほかの所を見ているときは、動かさない
        else if (replayHeadSeen && replayDrag == null && shown > replayViewStart + span * 0.9) replayViewStart = shown - span * 0.9;
        else if (replayHeadSeen && replayDrag == null && shown < replayViewStart) replayViewStart = shown - span * 0.1;
        replayViewStart = Math.Clamp(replayViewStart, 0, length - span);
        replayHeadSeen = shown >= replayViewStart - 1 && shown <= replayViewStart + span + 1;
        return (replayViewStart, span);
    }

    // マウスホイール（at：バーの中の場所 0〜1）
    private void WheelReplay(float wheel, double at, double length)
    {
        double span = length / replayZoom;
        if (AppWindow.IsKeyDown(KeyboardKey.LeftControl) || AppWindow.IsKeyDown(KeyboardKey.RightControl))
        {
            (replayZoomAt, replayZoomX) = (replayViewStart + at * span, at);
            replayZoomTo *= Math.Pow(ReplayZoomStep, wheel);
        }
        else if (replayZoom > 1) replayViewStart = Math.Clamp(replayViewStart - wheel * span * 0.12, 0, length - span);
        // 自分で動かして見えなくなったら、追いかけない
        replayHeadSeen = nowMs >= replayViewStart && nowMs <= replayViewStart + span;
        replayBarTimer = ReplayBarSeconds;
    }

    private static string ReplayClock(double ms)
    {
        int seconds = (int)Math.Max(0, ms / 1000);
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    private void DrawReplay()
    {
        if (Replay == null || course == null || Video.VideoClock.Active) return;   // 動画には、操作の板を入れない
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
        float dt = Math.Min(AppWindow.GetFrameTime(), 1f / 30f);
        var (viewStart, span) = ReplayView(length, shown, dt);
        float XOf(double ms) => track.X + track.Width * (float)((ms - viewStart) / span);
        float x = XOf(shown), filled = Math.Clamp(x, track.X, track.X + track.Width) - track.X;
        if (filled > 6f) SmoothShapes.Rectangle(track with { Width = filled }, 6f, Gui.AccentColor);
        for (int i = 0; i < replayMarks.Count; i++)
        {
            var (timeMs, bad) = replayMarks[i];
            double at = Math.Clamp(timeMs, 0, length);
            if (at < viewStart || at > viewStart + span) continue;
            float mark = XOf(at);
            // 拡大して間が空いたら、線を「可」「不可」の文字に変える
            float size = Math.Min(MarkRoom(i, i - 1, track.Width / span), MarkRoom(i, i + 1, track.Width / span));
            if (replayZoom >= 1.5 && size >= 0.6f) { DrawReplayMark(new Vector2(mark, track.Y + 6f), bad, Math.Min(1f, size)); continue; }
            if (bad) SmoothShapes.Rectangle(new Rectangle(mark - 3f, track.Y - 11f, 6f, 34f), 3f, ReplayBadColor);
            else SmoothShapes.Rectangle(new Rectangle(mark - 2f, track.Y - 6f, 4f, 24f), 2f, Gui.TextColor);
        }
        if (x >= track.X - 1f && x <= track.X + track.Width + 1f) SmoothShapes.Circle(new Vector2(x, track.Y + 6f), phone ? 20f : 14f, Gui.TextColor);
        if (replayZoom > 1.01)
        {
            // 拡大中：倍率と、曲全体のどこを見ているか
            Gui.DrawCentered($"{replayZoom:0.0}倍　{ReplayClock(viewStart)} 〜 {ReplayClock(viewStart + span)}", new Rectangle(track.X, panel.Y + 6f, track.Width, 24f), 18, Gui.SubTextColor);
            Rectangle whole = new(track.X, track.Y + 30f, track.Width, 4f);
            SmoothShapes.Rectangle(whole, 2f, Gui.TrackColor);
            SmoothShapes.Rectangle(new Rectangle(whole.X + whole.Width * (float)(viewStart / length), whole.Y, Math.Max(8f, whole.Width * (float)(span / length)), 4f), 2f, Gui.SubTextColor);
        }

        bool ready = replayBarShown >= 1f;
        Rectangle grab = phone ? new(track.X - 24f, track.Y - 44f, track.Width + 48f, 96f) : new(track.X - 14f, track.Y - 20f, track.Width + 28f, 52f);
        if (ready && replayDrag == null && Gui.Clicked(grab)) replayDrag = shown;
        if (replayDrag != null)
        {
            float at = (Screen.GetMousePosition().X - track.X) / track.Width;
            // 拡大中に、はしより外まで動かしたら、その方へ進める
            if (at is < 0f or > 1f) replayViewStart = Math.Clamp(replayViewStart + Math.Clamp(at < 0f ? at : at - 1f, -0.1f, 0.1f) * 10f * span * dt, 0, length - span);
            replayDrag = replayViewStart + Math.Clamp(at, 0f, 1f) * span;
            replayHeadSeen = true;
            if (!AppWindow.IsMouseButtonDown(MouseButton.Left)) { replaySeek = replayDrag; replayDrag = null; }
        }

        float wheel = AppWindow.GetMouseWheelMove();
        if (ready && wheel != 0f && Gui.IsMouseOver(panel))
            WheelReplay(wheel, Math.Clamp((Screen.GetMousePosition().X - track.X) / track.Width, 0f, 1f), length);

        // ボタン
        float left = panel.X + 32f, y = panel.Y + (phone ? 126f : 86f), tall = phone ? 100f : 60f, text = phone ? 34f : 24f;
        Rectangle Next(float width) { Rectangle r = new(left, y, width, tall); left += width + 14f; return r; }
        bool canList = CanOpenReplayList, tight = phone && canList;   // スマホは、ボタンが1つ増える分だけ細くする
        bool back = Gui.Button(Next(tight ? 200f : phone ? 240f : 150f), "5秒戻る", text);
        bool toggle = Gui.PrimaryButton(Next(tight ? 240f : phone ? 270f : 170f), replayPaused ? "再生" : "一時停止", phone ? 38 : 26);
        bool forward = Gui.Button(Next(tight ? 200f : phone ? 240f : 150f), "5秒進む", text);
        bool next = Gui.Button(Next(tight ? 290f : phone ? 330f : 220f), "次の可・不可へ", text);
        left += 16f;
        int rate = Array.IndexOf(ReplayRates, replayRate);
        int picked = Gui.Segmented("replayRate", Next(tight ? 400f : phone ? 460f : 330f), new[] { "0.5倍", "0.75倍", "1倍" }, rate);
        bool close = Gui.Button(new Rectangle(panel.X + panel.Width - 182f, y, 150f, tall), "終わる", text);
        float right = panel.X + panel.Width - 182f;
        bool list = false;
        if (canList)
        {
            float width = phone ? 180f : 200f;
            right -= width + 14f;
            list = Gui.Button(new Rectangle(right, y, width, tall), phone ? "一覧" : "リプレイ一覧", text);
        }
        if (!phone) Gui.DrawCentered($"リプレイ　{Replay.PlayedAt:M月d日 H:mm}", new Rectangle(left, y, right - 18f - left, 60f), 24, Gui.SubTextColor);
        if (!phone) Gui.DrawCentered("Space：再生・一時停止　　← →：5秒　　↑ ↓：速さ　　Enter：次の可・不可　　Ctrl＋ホイール：バーを拡大　　" + (canList ? "F7：リプレイ一覧　　" : "") + "Esc：終わる",
            new Rectangle(panel.X, panel.Y + 154f, panel.Width, 32f), 20, Gui.SubTextColor);
        if (!ready) return;
        if (back) replaySeek = nowMs - ReplayJumpMs;
        else if (forward) replaySeek = nowMs + ReplayJumpMs;
        else if (toggle) ToggleReplayPause();
        else if (next) NextReplayMark();
        else if (picked != rate) SetReplayRate(ReplayRates[picked]);
        else if (list) OpenReplayList();
        else if (close) QuitPlay();
    }
    // 印の文字の幅の半分（スキンの Judge.png の文字の大きさに合わせてある）
    private static float MarkHalf(bool bad) => bad ? 34f : 20f;

    // となりの印と重ならない大きさ（1 が、いちばん大きいとき）
    private float MarkRoom(int i, int other, double perMs)
    {
        if (other < 0 || other >= replayMarks.Count) return 1f;
        return (float)(Math.Abs(replayMarks[other].TimeMs - replayMarks[i].TimeMs) * perMs) / (MarkHalf(replayMarks[i].Bad) + MarkHalf(replayMarks[other].Bad));
    }

    // バーの上の「可」「不可」。演奏中に出る判定の文字と同じ画像を使う
    private static void DrawReplayMark(Vector2 center, bool bad, float size)
    {
        if (SkinManager.GetTexture(JudgeImage) is Texture2D image)
        {
            Rectangle source = new(0f, (bad ? 2 : 1) * JudgeImageSize, JudgeImageSize, JudgeImageSize);
            float side = 78f * size;
            Raylib.DrawTexturePro(image, source, new Rectangle(center.X - side / 2f, center.Y - side / 2f, side, side), Vector2.Zero, 0f, Color.White);
            return;
        }
        Gui.DrawCentered(bad ? "不可" : "可", new Rectangle(center.X - 40f, center.Y - 20f, 80f, 40f), 32f * size, bad ? ReplayBadColor : Gui.TextColor);
    }
    private static readonly Color ReplayBadColor = new(110, 160, 255, 255);
}
