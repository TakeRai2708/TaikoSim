using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// バトンタッチ演奏（12/22 たけらい。TaikøNauts のローテプレイの録画を見て作った）
//   レーン1本を交代で叩く。点数・ゲージ・コンボは、みんなで1つ。だれの番かは BatonPlan、通信は BatonLink
//   ・自分の番の音符だけ判定する。ほかの人の番に叩いても、何も起きない（音も鳴らない）
//   ・ほかの人の音符は、通りすぎたら叩けたことにして先に消す。良・可・不可と点数は、届いてから入れる（0.3〜0.5秒おくれる）
//   ・点数・ゲージ・コンボは、届いた順ではなく譜面の順に計算し直す（BatonScore）。だれの PC でも同じ結果になる
//   ・自己ベストには残さない
public partial class PlayScene
{
    internal int MyNo { get; init; }        // 自分の番号（ルームに入った順）
    internal bool HideNext { get; init; }   // 次の人を、交代の直前まで隠すか

    private BatonLink? Baton => Match?.Baton;
    private BatonPlan? batonPlan;
    private readonly SortedDictionary<int, int> batonWaiting = new();   // 届いたけど、まだその音符の時刻になっていない判定（音符の番号 → 判定）
    private readonly HashSet<int> batonGone = new();                    // ほかの人が叩いた（ことにした）ので、もう描かない音符
    private readonly Dictionary<int, BandPlayer> batonPlayers = new();  // ほかの人の、叩いた所（ミニ太鼓を光らせる）
    private int batonNext;                                              // まだ通りすぎていない、いちばん前の音符（hittable の場所）
    private bool batonRemote;                                           // ほかの人の判定を入れている途中か（自分の分として送らないように）
    private int batonTurn = -1;
    private float batonTurnAge = 99f;

    private bool BatonMine(int index) => batonPlan == null || batonPlan.OwnerAt(course!.Notes[index].TimeMs) == MyNo;
    private bool BatonOther(int index) => Baton != null && !BatonMine(index);

    // 今、叩いても自分の音符が無いか（番の少し前・少し後は、判定の幅に入る音符があるかもしれないので false）
    private bool BatonIdle(bool don, double gameMs) => Baton != null && batonPlan != null
        && batonPlan.OwnerAt(gameMs - BadRangeMs) != MyNo && batonPlan.OwnerAt(gameMs + BadRangeMs) != MyNo
        && FindActiveRoll(don, gameMs) < 0;

    // みんなで段位では、音符の番号は課題曲ぜんぶの通し番号（batonBase ＋ この曲の番号）で送る
    private void SendBatonHit(int index, int result) { if (!batonRemote && BatonMine(index)) Baton?.AddHit((batonBase + index) * 4 + result); }

    // 判定・入力の前に、毎フレーム呼ぶ
    private void UpdateBaton(float dt, double gameMs)
    {
        if (Baton is not { Rule: { } rule } link || course == null) return;
        if (!ReferenceEquals(batonPlan?.Rule, rule)) batonPlan = NewBatonPlan(rule);   // だれかが抜けると、決まりが変わる
        BatonPlan plan = batonPlan!;

        int turn = plan.TurnAt(gameMs);
        batonTurnAge = turn == batonTurn ? batonTurnAge + dt : batonTurn < 0 ? 99f : 0f;
        batonTurn = turn;

        bool late = false;
        while (link.TryTake(out int hit)) batonArrived.Add(hit);
        batonArrived.RemoveAll(hit =>
        {
            int index = hit / 4 - batonBase;
            if (index >= course.Notes.Count && dan is { IsLastSong: false }) return false;   // 次の課題曲の分は、その曲になるまで取っておく
            if (index < 0) late |= FileLateHit(hit);
            else if (index < course.Notes.Count && !BatonMine(index)) batonWaiting[index] = hit % 4;
            return true;
        });

        // 通りすぎた音符：不可と分かっているもの・抜けた人の分は流す。ほかは叩けたことにして、魂へ飛ばす
        for (; batonNext < hittable.Length && course.Notes[hittable[batonNext]].TimeMs <= gameMs; batonNext++)
        {
            int index = hittable[batonNext];
            Note note = course.Notes[index];
            if (BatonMine(index) || !branches.IsActive(note)) continue;
            if (batonWaiting.TryGetValue(index, out int known) ? known == MatchDetail.Bad : BatonDropped(plan.OwnerAt(note.TimeMs))) continue;
            batonGone.Add(index);
            if (gameMs - note.TimeMs < 300) StartFlyingNote(IsDonNote(note), note.IsBig, note.TimeMs);
        }

        bool changed = late;
        batonRemote = true;
        foreach (int index in batonWaiting.Keys.ToArray())
        {
            Note note = course.Notes[index];
            int result = batonWaiting[index];
            if (note.TimeMs > gameMs) continue;
            batonWaiting.Remove(index);
            if (result == MatchDetail.Popped)
            {
                if (index >= balloonPopped.Length || balloonPopped[index]) continue;
                balloonPopped[index] = true;
                poppedBalloon = index;
                popTimer = PopShowSeconds;
                StartFlyingNote(true, true, gameMs);
                continue;
            }
            if (judges[index] != null || !IsHittable(note)) continue;
            Judge judge = result switch { MatchDetail.Good => Judge.Good, MatchDetail.Ok => Judge.Ok, _ => Judge.Bad };
            SetJudge(index, judge, null);
            changed = true;
            if (gameMs - note.TimeMs > 1200) continue;
            if (judge != Judge.Bad)
            {
                effects.OnNoteHit(judge == Judge.Good, note.IsBig);
                (shownJudge, judgeTimer) = (judge, JudgeShowSeconds);
            }
        }
        batonRemote = false;

        foreach (var (number, count) in link.Rolls)
        {
            int index = number - batonBase;
            if (index < 0) { changed |= FileLateRoll(number, count); continue; }
            if (index >= rollHits.Length || BatonMine(index) || count <= rollHits[index] || course.Notes[index].TimeMs > gameMs) continue;
            if (rollShowTimer <= 0f || shownRoll != index) rollOpenElapsed = 0f;
            (shownRoll, rollShowTimer, rollBumpElapsed) = (index, RollShowSeconds, 0f);
            int more = count - rollHits[index];
            rollHits[index] = count;
            totalRollHits += more;
            changed = true;
            if (gameMs < course.Notes[index].EndTimeMs)
            {
                if (course.Notes[index].IsBalloon) chara.OnBalloonHit();
                effects.OnRollHit(course.Notes[index]);
            }
        }
        if (changed) SettleBaton();
        UpdateBatonTaps(dt, plan, gameMs);
    }

    private bool BatonDropped(int no) => batonPlan?.Rule.Drops.Any(d => d.No == no) == true;

    // 今の担当が叩いた所を、ミニ太鼓に出す（連打は、1打ごとに音符が飛ぶ）
    private void UpdateBatonTaps(float dt, BatonPlan plan, double gameMs)
    {
        foreach (MatchRival rival in online!.Rivals)
        {
            if (!batonPlayers.TryGetValue(rival.No, out BandPlayer? player)) batonPlayers[rival.No] = player = new BandPlayer { Name = rival.Name };
            player.ReceiveTaps(rival.Detail);
            while (player.Taps.TryPeek(out var tap) && tap.TimeMs <= gameMs)
            {
                player.Taps.Dequeue();
                if (gameMs - tap.TimeMs > 900 || plan.OwnerAt(tap.TimeMs) != rival.No) continue;
                effects.OnDrumHit(tap.Part);
                if (KeyConfig.IsDon(tap.Part) && course!.Notes.Exists(n => n.IsRoll && tap.TimeMs >= n.TimeMs && tap.TimeMs <= n.EndTimeMs && branches.IsActive(n)))
                    StartFlyingNote(true, false, tap.TimeMs);
            }
        }
    }

    // みんなで1つの成績を、譜面の順に計算し直す
    private void SettleBaton()
    {
        if (course == null) return;
        BatonScore total = BatonScore.Compute(course, i => judges[i] switch
        {
            Judge.Good => MatchDetail.Good, Judge.Ok => MatchDetail.Ok, Judge.Bad => MatchDetail.Bad, _ => null,
        }, totalRollHits, dan?.TotalNotes(), SettleBatonBefore());
        stats.SetScore(total.Score);
        stats.SetGauge(total.Gauge);
        (combo, maxCombo, goodCount, okCount, badCount) = (total.Combo, total.MaxCombo, total.Good, total.Ok, total.Bad);
        effects.SetCombo(combo);
    }

    // 演奏の終わり：ほかの人の最後の判定が届くまで、少し待つ（2.5秒たっても来なければ、不可にする）
    private bool WaitBatonEnd(double gameMs)
    {
        if (Baton == null || dan != null) return false;   // 段位は WaitDanOnline
        int[] missing = hittable.Where(i => judges[i] == null && branches.IsActive(course!.Notes[i])).ToArray();
        if (missing.Length > 0 && gameMs < GetChartEndMs() + 2500) return true;
        foreach (int index in missing) judges[index] = Judge.Bad;
        SettleBaton();
        return false;
    }

    private void ResetBaton()
    {
        batonWaiting.Clear();
        batonGone.Clear();
        batonPlayers.Clear();
        if (dan == null) (batonBase, batonTurnsBefore, batonShift) = (0, 0, 0);
        batonPlan = null;
        (batonNext, batonTurn, batonTurnAge) = (0, -1, 99f);
    }

    // ===== 描く =====
    // 上の板：録画（1920×1080）を測った。板は (499,101)〜(1420,198)、担当の名札は左、次の人の名札は右、真ん中に「あと 3 小節」
    private static readonly Rectangle BatonBoard = new(499, 101, 921, 97);
    private const float BatonPlateScale = 0.7f, BatonPlateY = 137f, BatonNowX = 524f, BatonNextX = 1160f, BatonSlideSeconds = 0.3f;

    private void DrawBatonPlate(int no, float x, float y, float scale, float alpha = 1f)
    {
        NamePlateConfig? plate = null;
        if (no != MyNo && Plates?.TryGetValue(no, out plate) != true)
            plate = new NamePlateConfig { Name = online?.Rivals.FirstOrDefault(r => r.No == no)?.Name ?? "" };
        NamePlate.Draw(no == MyNo ? SongHistory.ActiveProfile : PlayerDataStore.GuestSlot, 0, x, y, scale, alpha, plate);
    }

    private void DrawBatonBoard(double gameMs)
    {
        if (Baton == null || batonPlan is not { } plan || end.Started) return;
        // 段位では「魂ゲージ ○%以上」の札に重ならないように、板ごと少し上げる（12/24）
        Rlgl.PushMatrix();
        Rlgl.Translatef(0, dan != null ? -34 : 0, 0);
        DrawBatonBoardAt(plan, gameMs);
        Rlgl.PopMatrix();
    }

    private void DrawBatonBoardAt(BatonPlan plan, double gameMs)
    {
        int turn = plan.TurnAt(gameMs), left = plan.BarsLeft(gameMs), now = plan.Owner(turn);
        bool last = plan.IsLast(turn), mine = now == MyNo, nextMine = !last && plan.Owner(turn + 1) == MyNo;
        bool secret = HideNext && left > 1;
        SmoothShapes.Rectangle(BatonBoard, 10, mine ? new Color(120, 84, 0, 215) : new Color(0, 0, 0, 150));
        if (mine) SmoothShapes.Border(BatonBoard, 10, 5f, BatonTurnColor);

        void Label(string text, float centerX, Color color) =>
            MenuDraw.OutlinedAt(text, centerX - FontManager.MeasureSkinMain(text, 24).X / 2f, 110, 24, color, Color.Black);   // 枠と名札のまん中（12/23 スクショを測って 4px 下げた）
        Label(mine ? "あなたの番！" : "いまの担当", BatonNowX + 118, mine ? BatonTurnColor : Color.White);

        // 交代したら、次の人の名札が右から左へすべってくる
        float slide = Math.Clamp(batonTurnAge / BatonSlideSeconds, 0f, 1f);
        slide = 1f - (1f - slide) * (1f - slide);
        DrawBatonPlate(now, BatonNextX + (BatonNowX - BatonNextX) * slide, BatonPlateY, BatonPlateScale);

        string number = last ? "ラスト" : left.ToString();
        Color count = last || left == 1 ? BatonTurnColor : Color.White;
        void Middle(string text, float x, float y, float size, Color color) =>
            MenuDraw.OutlinedAt(text, x - FontManager.MeasureSkinMain(text, size).X / 2f, y, size, color, Color.Black);
        if (last) Middle(number, 960, 137, 36, count);   // 「あと 6 小節」と一緒に 3px 上げて、板のまん中へ
        else
        {
            Middle("あと", 896, 141, 30, Color.White);
            Middle(number, 959, 127, 48, count);
            Middle("小節", 1023, 141, 30, Color.White);
        }
        if (last || slide < 1f) return;
        Label(nextMine && !secret ? "つぎ、あなた！" : "つぎの担当", BatonNextX + 118, nextMine && !secret ? BatonTurnColor : Color.White);
        if (secret) Middle("？？？", BatonNextX + 118, 144, 36, Color.White);
        else DrawBatonPlate(plan.Owner(turn + 1), BatonNextX, BatonPlateY, BatonPlateScale);
    }

    private static readonly Color BatonTurnColor = new(255, 214, 10, 255);

    // 交代の場所：小節線を太い黄色にする（音符より後ろ）
    private void DrawBatonLines(double viewMs)
    {
        if (batonPlan is not { } plan) return;
        for (int i = 1; i < plan.Turns; i++)
        {
            if (!HideNext && plan.Owner(i) == plan.Owner(i - 1)) continue;   // 同じ人が続くとき（隠しているときは、ばれないように引いておく）
            BarLine bar = plan.Starts[i];
            float x = GetX(bar.TimeMs, bar.Bpm, bar.Scroll, viewMs);
            if (x < LaneX || x > Screen.Width) continue;
            SmoothShapes.Line(new Vector2(x, LaneY - 2), new Vector2(x, LaneY + 212), 8, BatonTurnColor);
        }
    }

    // 交代の小節線に、その番の人のネームプレートを付けて、小節線と一緒に流す（音符の上。12/23 たけらい「ネームプレートをノーツの上に持ってきて」「小節同じように動く」）
    //   左の端が小節線＝ここからこの人。自分の番は黄色いふちで囲む。「次の人を隠す」のときは、残り1小節まで「？？？」
    //   高さは魂ゲージのところ（12/23 たけらい「魂被っていいからそこらへんの高さに」）。上の板（〜y198）とレーンの間に入る大きさ
    private const float BatonFlagScale = 0.8f, BatonFlagY = 211, BatonFlagWidth = 340 * BatonFlagScale, BatonFlagHeight = 79 * BatonFlagScale;

    private void DrawBatonFlags(double viewMs, double gameMs)
    {
        if (Baton == null || batonPlan is not { } plan || end.Started) return;
        int turn = plan.TurnAt(gameMs);
        bool secret = HideNext && plan.BarsLeft(gameMs) > 1;
        Screen.BeginScissorMode((int)LaneX, 0, 1920 - (int)LaneX, (int)(LaneY + LaneHeight));   // 通りすぎた名札が、左のどんちゃんにかぶらないように
        for (int i = plan.Turns - 1; i >= 0; i--)   // 手前に来ているほうを上に描く
        {
            bool hidden = HideNext && (i > turn + 1 || i == turn + 1 && secret);
            if (!hidden && i > 0 && plan.Owner(i) == plan.Owner(i - 1)) continue;   // 同じ人が続くとき
            BarLine bar = plan.Starts[i];
            float x = GetX(bar.TimeMs, bar.Bpm, bar.Scroll, viewMs);
            if (x < LaneX - BatonFlagWidth - 10 || x > Screen.Width + 10) continue;
            Rectangle area = new(x, BatonFlagY, BatonFlagWidth, BatonFlagHeight);
            if (hidden)
            {
                SmoothShapes.Rectangle(area, BatonFlagHeight / 2, new Color(20, 20, 26, 235));
                const string text = "？？？";
                MenuDraw.OutlinedAt(text, x + (BatonFlagWidth - FontManager.MeasureSkinMain(text, 38).X) / 2f, BatonFlagY + 11, 38, Color.White, Color.Black);
                continue;
            }
            if (plan.Owner(i) == MyNo)
                SmoothShapes.Rectangle(new(area.X - 6, area.Y - 6, area.Width + 12, area.Height + 12), BatonFlagHeight / 2 + 6, BatonTurnColor);
            DrawBatonPlate(plan.Owner(i), x, BatonFlagY, BatonFlagScale);
        }
        AppWindow.EndScissorMode();
    }
}
