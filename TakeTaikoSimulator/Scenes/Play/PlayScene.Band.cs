using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.UI;
using Screen = TakeTaikoSimulator.Graphics.Screen;

namespace TakeTaikoSimulator.Scenes;

// 仲良く演奏（ルームのみんなで演奏）の、ほかの人の表示（12/22 たけらい）
//   「4人まではノーツの画面表示、5人以上からは魂ゲージと良・可・不可・連打を人数分表示。名前はネームプレートで」
//   段の形（Wii U の4人演奏・ニジイロの2人演奏の画面を見て、見本で決めた）：
//     2人  自分は今の画面のまま。相手はその下（540〜）。水色のゲージは段の下に、上下逆に付く。どんちゃんも2人。下の背景は2P用
//     3人  全員が今の段と同じ大きさ＋大きいゲージ（1人 336px）。どんちゃん無し。すき間は段の色の柄（DrawBandGaps）
//     4人  いちばん上は赤い柄。自分は今の大きさ、ほかの人は 229px（ドン・カッの文字なし、ゲージは細い帯）。どんちゃん無し
//     5人〜 下半分にカード
//
//   ほかの人の段：譜面は自分の PC にもあるので、どの音符が良・可・不可だったか・どこを叩いたかだけをもらって（MatchDetail）、自分で流す。
//   譜面は自分と同じ位置で流す（12/22 たけらい「ほかの人たちの譜面違う」。前は届くのを待って 0.6秒遅らせていたので、ずれて見えた）
//     AUTO：先の結果まで先に届く（BotRunner）ので、ぴったり合う
//     人　：判定が届くまで 0.3〜0.5秒かかる。音符は通りすぎたら叩けたことにして先に消し、良・可・不可とコンボは届いてから出す
public partial class PlayScene
{
    // みんなのネームプレート（ルームに入った順の番号ごと。OnlineScene が渡す）
    internal Dictionary<int, NamePlateConfig>? Plates { get; init; }

    // ===== 自分の判定を送る =====
    private readonly List<int> hitLog = new();   // 新しい判定（MatchDetail の番号）。最後の Keep 個だけ

    private void LogHit(int index, int result)
    {
        if (Match == null) return;
        SendBatonHit(index, result);
        hitLog.Add(index * 4 + result);
        if (hitLog.Count > MatchDetail.Keep) hitLog.RemoveAt(0);
    }

    private readonly List<int> tapLog = new();   // 叩いた所（MatchDetail.Tap の番号）。最後の KeepTaps 個だけ
    private int tapCount;

    private void LogTap(DrumPart part, double chartMs)
    {
        if (Match == null) return;
        tapCount++;
        tapLog.Add(MatchDetail.Tap(chartMs, (int)part));
        if (tapLog.Count > MatchDetail.KeepTaps) tapLog.RemoveAt(0);
    }

    private MatchDetail CurrentMatchDetail() => dan != null ? DanDetail() : new(totalRollHits, branches.LastDecided, hitLog.ToArray())
    {
        MaxCombo = maxCombo, TapCount = tapCount, Taps = tapLog.ToArray(),
    };

    // ===== みんなの表示 =====
    private const int BandLanes = 4;             // この人数まで（自分も入れて）はレーン、それより多ければカード
    private const float BandTop = LaneY + LaneHeight, BandHeight = 1080 - BandTop;
    private const float BandGaugeWidth = 1195f;  // 魂ゲージの絵の幅（PlayHUD）

    private sealed class BandPlayer
    {
        public required string Name;
        public NamePlateConfig? Plate;           // null なら自分（いつものネームプレート）
        public Course? Course;
        public readonly PlayStats Stats = new();
        public readonly PlayHUD Hud = new();
        public readonly Dictionary<int, int> Judged = new();     // 音符の番号 → 判定（MatchDetail の 0〜3）
        public readonly Dictionary<int, int> Branches = new();   // 何番目の分岐か → 分岐
        public int LastBranch;
        public int[] Order = [];                                  // 叩く音符の番号（時刻の順）
        public int Next;                                          // まだ通りすぎていない、いちばん前の音符（Order の場所）
        public readonly HashSet<int> Gone = new();                // 叩けた（ことにした）ので、もう描かない音符
        public MatchStats Now;
        public int Roll;
        public bool Dropped;

        // 段の動き（ミニ太鼓・コンボ・レーンの光・判定の花火）
        public readonly PlayEffects Effects = new(JudgeX, NoteY);
        public readonly Queue<(double TimeMs, DrumPart Part)> Taps = new();   // まだ光らせていない叩き
        public int TapSeen;
        public int Shown = -1;                                    // いま出している判定（MatchDetail の 1〜3）
        public double ShownAt = double.NegativeInfinity;          // その音符の時刻
        public double ShownFrom;                                  // 判定の字を出し始めた時刻（遅れて届いたら、届いた時刻）
        public readonly PlayEnd End = new();                      // 演奏後の演出（クリア失敗・フルコンボなど）

        public void Set(MatchStats stats, int roll, bool dropped, float dt)
        {
            (Now, Roll, Dropped) = (stats, roll, dropped);
            if (Course == null) return;
            Stats.SetGauge(Now.Gauge);
            Hud.Update(dt, Now.Score);
        }

        public void ReceiveTaps(MatchDetail detail)
        {
            int fresh = Math.Min(detail.TapCount - TapSeen, detail.Taps.Length);
            for (int i = Math.Max(0, detail.Taps.Length - fresh); i < detail.Taps.Length; i++)
                Taps.Enqueue((detail.Taps[i] / 4 * 10.0, (DrumPart)(detail.Taps[i] % 4)));
            TapSeen = Math.Max(TapSeen, detail.TapCount);
        }

        public bool Passes(BranchType? branch, int index) =>
            branch == null || (int)branch == (Branches.TryGetValue(index, out int known) ? known : LastBranch);
    }

    private readonly Dictionary<int, BandPlayer> bandPlayers = new();   // ルームに入った順の番号ごと
    private readonly List<BandPlayer> bandOrder = new();
    private BandPlayer? bandSelf;
    private PlayChara? rivalChara;   // 2人のときの、下のどんちゃん（相手のキャラは分からないので、自分と同じキャラ）

    private BandPlayer NewBandPlayer(string name, int courseNumber, NamePlateConfig? plate)
    {
        var player = new BandPlayer { Name = name, Plate = plate, Course = chart?.Courses.Find(c => (int)c.Type == courseNumber) };
        if (player.Course is Course data)
        {
            player.Stats.Reset(data);
            player.Hud.Reset(data);
            player.Order = Enumerable.Range(0, data.Notes.Count).Where(i => !data.Notes[i].IsRoll && !data.Notes[i].IsBalloon)
                .OrderBy(i => data.Notes[i].TimeMs).ToArray();
        }
        player.Effects.SoulArrived += player.Hud.OnSoulArrival;   // 飛んだ音符が着いたら、魂が光る
        return player;
    }

    // 届いた様子を写す。答えは自分も入れた人数（ほかに参加している人がいなければ 0＝いつもの画面のまま）
    private int UpdateBand(double viewMs)
    {
        if (Match == null || online == null || course == null) return 0;
        var rivals = online.Rivals;
        if (rivals.Count == 0) return 0;
        float dt = AppWindow.GetFrameTime();
        int total = rivals.Count + 1;
        bool lanes = total <= BandLanes;
        bandOrder.Clear();
        foreach (MatchRival rival in rivals)
        {
            if (!bandPlayers.TryGetValue(rival.No, out BandPlayer? player))
                bandPlayers[rival.No] = player = NewBandPlayer(rival.Name, rival.CourseNo,
                    Plates != null && Plates.TryGetValue(rival.No, out var plate) ? plate : new NamePlateConfig { Name = rival.Name });
            foreach (int hit in rival.Detail.Hits) player.Judged[hit / 4] = hit % 4;
            player.LastBranch = rival.Detail.Branch % 4;
            player.Branches[rival.Detail.Branch / 4] = player.LastBranch;
            player.Set(rival.Stats, rival.Detail.Roll, rival.Dropped, dt);
            player.ReceiveTaps(rival.Detail);
            bandOrder.Add(player);
            if (!lanes) { player.Taps.Clear(); continue; }

            SetBandFlight(player.Effects, BandPlace(total, bandOrder.Count - 1), 60);
            player.Effects.Update(dt);   // 新しい打撃は、このあとに足す（足したフレームで進めない）
            while (player.Taps.TryPeek(out var tap) && tap.TimeMs <= viewMs)
            {
                if (viewMs - tap.TimeMs < 900)
                {
                    player.Effects.OnDrumHit(tap.Part);
                    // 連打は、1打ごとに音符が飛ぶ
                    if (KeyConfig.IsDon(tap.Part) && BandRoll(player, tap.TimeMs) is Note roll) player.Effects.StartFlyingNote(true, roll.IsBig);
                }
                player.Taps.Dequeue();
            }
            player.Effects.SetCombo(player.Now.Combo);
            UpdateBandEnd(player, dt);
            if (player.Course == null) continue;
            player.Effects.SetGoGo(player.Course.IsGoGoAt(viewMs, range => player.Passes(range.Branch, range.BranchIndex)));
            JudgeBand(player, player.Course, viewMs);
        }
        // 自分の音符も、3人・4人では画面の上にはみ出さないように低く飛ばす
        if (total is 3 or 4) effects.SetFlight(PlayEffects.SoulX, PlayEffects.SoulY, 100, 1);
        bandSelf ??= NewBandPlayer("", (int)course.Type, null);
        bandSelf.Set(CurrentMatchStats(), totalRollHits, false, dt);
        if (total == 2) UpdateRivalChara(bandOrder[0], viewMs, dt);
        return total;
    }

    // 演奏が終わったら、その人の結果の演出を始める（12/22 たけらい「終わった後にほかの人のクリアしっぱいとかがない」）
    //   自分の演出と同時に出す。最後の音符の判定がまだ届いていなければ、0.8秒まで待つ（決まり方は StartEnd と同じ）
    private void UpdateBandEnd(BandPlayer player, float dt)
    {
        player.End.Update(dt);
        if (player.End.Started || !end.Started || player.Dropped || player.Course == null || player.Next < player.Order.Length) return;
        MatchStats now = player.Now;
        if (now.Good + now.Ok + now.Bad < player.Order.Length && end.Elapsed < 0.8f) return;
        player.End.Start(!player.Stats.IsClear ? PlayResult.Failed
            : now.Bad > 0 ? PlayResult.Clear
            : now.Ok > 0 ? PlayResult.FullCombo
            : PlayResult.DondaFullCombo);
        if (player.End.Result == PlayResult.Failed) rivalChara?.OnFailed();
    }

    // ほかの人の、演奏後の演出。その人の段からはみ出した分は切る（4人のときは段が低いので、少し縮める）
    private void DrawBandEnds(int total)
    {
        const float low = 0.84f, centerX = 1206f;   // centerX：レーンの真ん中（PlayEnd）
        for (int i = 0; i < bandOrder.Count; i++)
        {
            if (!bandOrder[i].End.Started) continue;
            BandRow row = BandPlace(total, i);
            Screen.BeginScissorMode((int)LaneX, (int)row.Top, 1920 - (int)LaneX, (int)row.Height);
            BeginBandShift(row.Lane);
            if (row.Gauge == BandGauge.Strip)
            {
                Rlgl.Translatef(centerX, LaneY, 0);
                Rlgl.Scalef(low, low, 1);
                Rlgl.Translatef(-centerX, -LaneY, 0);
            }
            bandOrder[i].End.Draw();
            Rlgl.PopMatrix();
            Screen.EndScissorMode();
        }
    }

    // その時刻に叩ける連打
    private static Note? BandRoll(BandPlayer player, double timeMs) =>
        player.Course?.Notes.Find(n => n.IsRoll && timeMs >= n.TimeMs && timeMs <= n.EndTimeMs && player.Passes(n.Branch, n.BranchIndex));

    // 叩いた音符の飛び方（12/22 たけらい「打った時のノーツの動きとかはどうしよう」）：その人の段の中を低く飛んで、その人の魂に入る
    //   2人の下の人だけは、いつもの山なりを上下逆にして、下のゲージの魂へ
    private static void SetBandFlight(PlayEffects effects, BandRow row, float low)
    {
        switch (row.Gauge)
        {
            case BandGauge.Below: effects.SetFlight(PlayEffects.SoulX, 834 - row.Lane, null, 1); break;
            case BandGauge.Strip: effects.SetFlight(1834, row.Top + 22 - row.Lane, 40, 0.5f); break;
            default: effects.SetFlight(PlayEffects.SoulX, PlayEffects.SoulY, low, 1); break;
        }
    }

    // 通りすぎた音符を消して魂へ飛ばす。いちばん新しい判定を見つけて、花火を出す
    private void JudgeBand(BandPlayer player, Course data, double viewMs)
    {
        for (; player.Next < player.Order.Length && data.Notes[player.Order[player.Next]].TimeMs <= viewMs; player.Next++)
        {
            int index = player.Order[player.Next];
            Note passed = data.Notes[index];
            if (!player.Passes(passed.Branch, passed.BranchIndex)) continue;
            // 不可と分かっていれば、そのまま流す。まだ届いていなければ叩けたことにする（切断した人の分は流す）
            if (player.Judged.TryGetValue(index, out int known) ? known == MatchDetail.Bad : player.Dropped) continue;
            player.Gone.Add(index);
            if (viewMs - passed.TimeMs < 300)
                player.Effects.StartFlyingNote(passed.Type is NoteType.Don or NoteType.BigDon, passed.IsBig, (float)(viewMs - passed.TimeMs) / 1000f);
        }

        int found = -1;
        foreach (var (index, result) in player.Judged)
        {
            if (result == MatchDetail.Popped || index >= data.Notes.Count) continue;
            double time = data.Notes[index].TimeMs;
            if (time <= viewMs && time > (found < 0 ? player.ShownAt : data.Notes[found].TimeMs)) found = index;
        }
        if (found < 0) return;
        Note note = data.Notes[found];
        double late = viewMs - note.TimeMs;
        (player.Shown, player.ShownAt, player.ShownFrom) = (player.Judged[found], note.TimeMs, late < 60 ? note.TimeMs : viewMs);
        if (player.Shown != MatchDetail.Bad && late < 1200)
            player.Effects.OnNoteHit(player.Shown == MatchDetail.Good, note.IsBig);
        rivalChara?.OnJudge(player.Shown == MatchDetail.Bad, player.Now.Combo, note.IsGoGo, player.Stats.IsClear, player.Stats.IsMax);
    }

    private void UpdateRivalChara(BandPlayer player, double viewMs, float dt)
    {
        if (rivalChara == null)
        {
            rivalChara = new PlayChara { Second = true };
            rivalChara.Load();
            rivalChara.Reset(false, false);
        }
        bool goGo = player.Course?.IsGoGoAt(viewMs, range => player.Passes(range.Branch, range.BranchIndex)) ?? false;
        rivalChara.SetState(goGo, player.Stats.IsClear, player.Stats.IsMax, false);
        rivalChara.Update(dt, GetCurrentBpm(chart!, course!));
    }

    // ===== 段の置き場所 =====
    private enum BandGauge { Normal, Below, Strip }

    // どれも「いつもの演奏画面の場所から、縦に何 px ずらすか」。Top・Height はその人の段（ゲージも入れて）、Plate はネームプレートの y
    private readonly record struct BandRow(float Top, float Height, float Lane, float Score, float Symbol, float Taiko, float Plate, BandGauge Gauge);

    private const float BandCompact = 229f;   // 4人のときの、ほかの人の段の高さ（ゲージの横棒 29 ＋ レーン 200）

    private static float BandSelfShift(int total) => total switch { 3 => 144 - LaneY, 4 => 128 - LaneY, _ => 0 };

    private static BandRow BandPlace(int total, int index)
    {
        if (total == 2) return new(540, 540, 264, 456, 290, 264, 559, BandGauge.Below);   // ニジイロの2人プレイの画面を測った
        if (total == 3)
        {
            float shift = 144 + 336 * (index + 1) - LaneY;
            return new(LaneY + shift - 72, 336, shift, shift, shift, shift, 450 + shift, BandGauge.Normal);
        }
        float top = 128 + LaneHeight + BandCompact * index;
        return new(top, BandCompact, top + 17 - LaneY, top - 283, top - 293, top - 292, top + 149, BandGauge.Strip);
    }

    // PopMatrix は呼んだ側で
    private static void BeginBandShift(float shift)
    {
        Rlgl.PushMatrix();
        Rlgl.Translatef(0, shift, 0);
    }

    // レーンの上に出るもの（コンボの巻物・連打の扇子・風船など）を、上のせまい場所に入るように縮める
    private static void BeginBandPopup(float shift)
    {
        float scale = (LaneY + shift) / LaneY;
        Rlgl.PushMatrix();
        Rlgl.Translatef(JudgeX, LaneY, 0);
        Rlgl.Scalef(scale, scale, 1);
        Rlgl.Translatef(-JudgeX, -LaneY, 0);
    }

    // 曲名：3人・4人は、上のすき間に入るように少し小さく（右はしは 1888）
    private static void BeginBandTitle(int total)
    {
        float scale = total switch { 3 => 0.8f, 4 => 0.727f, _ => 1f }, top = total == 3 ? 10 : 4;
        Rlgl.PushMatrix();
        if (scale == 1f) return;
        Rlgl.Translatef(1888 - 1872 * scale, top - 36 * scale, 0);
        Rlgl.Scalef(scale, scale, 1);
    }

    // 3人のときの、段と段のすき間（12/22 たけらい「②もうほんの少しだけ暗くするか」）
    //   段位道場のパネルの柄（スキンの絵。横は 247px でくり返す）を、段の色にぬりかえて敷く。無いスキンはルームと同じ背景
    private const string GapImage = "Image/08.DanGame/MiniTaiko/Background.png";
    private const float GapTileWidth = 247f, GapTileTop = 12f, GapTileHeight = 240f;
    private static readonly Color[] GapColors = [new(154, 33, 21, 255), new(25, 105, 123, 255), new(154, 94, 12, 255), new(82, 134, 24, 255)];

    //   4人のときは、いちばん上（自分の段の上）だけ（12/22「final4の1pの上の背景はさっきのバックグラウンドのやつでいいよ」）。ほかの段の柄は DrawBandRow
    private static void DrawBandGaps(int total)
    {
        for (int i = 0; i < (total == 4 ? 1 : 3); i++)
        {
            if (DrawBandTile(GapColors[i], 0, i == 0 ? 0 : 72 + 336 * i, 1920, i == 0 ? 156 : 84)) continue;
            RoomPanel.DrawBackground(new Rectangle(0, 0, 1920, 1080), playing: true);
            return;
        }
    }

    // 柄を横に並べる。height は 240 まで。絵が無いスキンでは false
    private static bool DrawBandTile(Color color, float left, float top, float width, float height)
    {
        if (RecoloredBars.Get(GapImage, color) is not Texture2D image
            || image.Width < GapTileWidth || image.Height < GapTileTop + GapTileHeight) return false;
        for (float x = 0; x < width; x += GapTileWidth)
        {
            float w = Math.Min(GapTileWidth, width - x);
            Raylib.DrawTexturePro(image, new Rectangle(0, GapTileTop, w, height), new Rectangle(left + x, top, w, height), Vector2.Zero, 0f, Color.White);
        }
        return true;
    }

    // ===== 描く =====
    private void DrawBand(int total, double viewMs)
    {
        if (total > BandLanes)
        {
            Raylib.DrawRectangleRec(new(0, BandTop, 1920, BandHeight), Gui.BackgroundColor);
            int columns = total <= 6 ? 3 : 4;
            DrawBandCard(bandSelf!, BandCard(0, columns), true);
            for (int i = 0; i < bandOrder.Count && i < 7; i++) DrawBandCard(bandOrder[i], BandCard(i + 1, columns), false);
            return;
        }
        if (total == 2) rivalChara?.DrawNormal();
        for (int i = 0; i < bandOrder.Count; i++) DrawBandRow(bandOrder[i], BandPlace(total, i), i, viewMs);
    }

    // 自分の段を描いたあとで、いちばん上に重ねるもの（判定の花火・良可不可の字・切断）
    private void DrawBandFront(int total, double viewMs)
    {
        for (int i = 0; i < bandOrder.Count; i++)
        {
            BandPlayer player = bandOrder[i];
            BandRow row = BandPlace(total, i);
            BeginBandShift(row.Lane);
            player.Effects.DrawHitEffects();
            player.Effects.DrawFlyingNotes();
            float age = (float)(viewMs - player.ShownFrom) / 1000f;
            if (player.Shown >= 0 && age >= 0)
                DrawJudgeMark(player.Shown switch { MatchDetail.Good => Judge.Good, MatchDetail.Ok => Judge.Ok, _ => Judge.Bad },
                    age, NoteY - (row.Gauge == BandGauge.Strip ? 90 : 119));   // 帯のゲージには重ねない
            Rlgl.PopMatrix();
            if (player.Dropped) DrawBandDropped(new(0, row.Gauge == BandGauge.Below ? 540 : row.Top, 1920, row.Gauge == BandGauge.Below ? LaneHeight : row.Height));
        }
    }

    private static Rectangle BandCard(int index, int columns)
    {
        float width = (1888f - (columns - 1) * 12) / columns;
        return new(16 + index % columns * (width + 12), BandTop + 12 + index / columns * 262, width, 252);
    }

    private static void DrawBandPlate(BandPlayer player, float x, float y, float scale) =>
        NamePlate.Draw(player.Plate == null ? SongHistory.ActiveProfile : PlayerDataStore.GuestSlot, 0, x, y, scale, 1f, player.Plate);

    // 魂ゲージ（いつもの絵を縮めて使う）。left・top は縮めたあとの左上
    private static void DrawBandGauge(BandPlayer player, float left, float top, float scale)
    {
        if (player.Course == null) return;
        Rlgl.PushMatrix();
        Rlgl.Translatef(left, top, 0);
        Rlgl.Scalef(scale, scale, 1);
        Rlgl.Translatef(-PlayHUD.GaugeLeft, -PlayHUD.GaugeTop, 0);
        player.Hud.DrawGauge(player.Stats);
        Rlgl.PopMatrix();
    }

    // 5人以上：ネームプレート・難易度の札・魂ゲージ・良・可・不可・連打
    private static void DrawBandCard(BandPlayer player, Rectangle area, bool me)
    {
        SmoothShapes.Rectangle(area, 24, Gui.PanelColor);
        SmoothShapes.Border(area, 24, me ? 3f : 1.5f, me ? Gui.AccentColor : Gui.BorderColor);
        DrawBandPlate(player, area.X + 14, area.Y + 14, 0.85f);
        if (player.Course is Course c)
            SongSelectScene.DrawChip(c.Type, c.Level, new(area.X + area.Width - 148, area.Y + 15, 134, 65.5f), 1f);
        float gauge = Math.Min(0.6f, (area.Width - 28) / BandGaugeWidth);
        DrawBandGauge(player, area.X + (area.Width - BandGaugeWidth * gauge) / 2, area.Y + 122 - 42 * gauge, gauge);

        float width = (area.Width - 28 - 3 * 8) / 4;
        for (int i = 0; i < 4; i++)
        {
            var (label, value, color) = i switch
            {
                0 => ("良", player.Now.Good, BandGoodColor),
                1 => ("可", player.Now.Ok, Gui.TextColor),
                2 => ("不可", player.Now.Bad, BandBadColor),
                _ => ("連打", player.Roll, BandRollColor),
            };
            Rectangle box = new(area.X + 14 + i * (width + 8), area.Y + 160, width, 78);
            SmoothShapes.Rectangle(box, 14, Gui.BoxColor);
            Gui.DrawCentered(label, new(box.X, box.Y + 5, box.Width, 28), 20, color);
            Gui.DrawCentered(value.ToString(), new(box.X, box.Y + 32, box.Width, 42), 32, Gui.TextColor);
        }
        if (player.Dropped) DrawBandDropped(area);
    }

    private static readonly Color BandGoodColor = new(255, 200, 60, 255), BandBadColor = new(130, 150, 255, 255), BandRollColor = new(255, 165, 60, 255);

    private static void DrawBandDropped(Rectangle area)
    {
        SmoothShapes.Rectangle(area, 24, new Color(0, 0, 0, 170));
        Gui.DrawCentered("切断", area, 40, Color.White);
    }

    // パネルの色：2人目はスキンの水色（2P）、3人目・4人目は赤いパネルをぬりかえる
    private const string SecondPanelImage = "Image/04.EnsoGame/MiniTaiko/Background_2P.png";
    private static readonly Color[] PanelColors = [new(43, 160, 170, 255), new(226, 146, 24, 255), new(120, 200, 36, 255)];

    // ほかの人の1段。いつもの演奏画面と同じ座標で描いて、縦にずらして置く
    private void DrawBandRow(BandPlayer player, BandRow row, int index, double viewMs)
    {
        Screen.BeginScissorMode(0, (int)row.Top, 1920, (int)row.Height);
        BeginBandShift(row.Lane);
        DrawLane();
        player.Effects.DrawFireLayer();
        if (row.Gauge == BandGauge.Normal && player.Course != null)
        {
            Screen.EndScissorMode();   // 満タンのときの魂の炎は、段の上にはみ出してよい
            player.Hud.DrawGauge(player.Stats);
            Screen.BeginScissorMode(0, (int)row.Top, 1920, (int)row.Height);
        }
        player.Effects.DrawLaneLayer();
        DrawJudgeFrame();
        player.Effects.DrawBehindNotes();
        Rlgl.PopMatrix();
        if (player.Course != null)
        {
            if (row.Gauge == BandGauge.Below) player.Hud.DrawGauge(player.Stats, below: true);
            if (row.Gauge == BandGauge.Strip)
            {
                DrawBandTile(GapColors[Math.Min(index + 1, GapColors.Length - 1)], LaneX + 5, row.Top, PlayHUD.GaugeLeft - LaneX - 5, 17);   // ゲージの左
                player.Hud.DrawGaugeStrip(player.Stats, row.Top);
            }
            BeginBandShift(row.Lane);
            int face = noteFace;
            noteFace = 0;
            DrawBandNotes(player, player.Course, viewMs, words: row.Gauge != BandGauge.Strip);
            noteFace = face;
            Rlgl.PopMatrix();
        }

        // 左のパネル（判定枠を通りすぎた音符はこの下に隠れる）
        float panelTop = row.Gauge == BandGauge.Strip ? row.Top : row.Lane + LaneY;
        Rectangle panel = new(0, panelTop, LaneX + 5, row.Gauge == BandGauge.Strip ? row.Height : LaneHeight);
        Color color = PanelColors[Math.Min(index, PanelColors.Length - 1)];
        Texture2D? image = index == 0 ? SkinManager.GetTexture(SecondPanelImage) : null;
        if ((image ?? RecoloredBars.Get(PanelImage, color)) is Texture2D texture)
            Raylib.DrawTexturePro(texture, new(0, 0, texture.Width, texture.Height), panel, Vector2.Zero, 0f, Color.White);
        else Raylib.DrawRectangleRec(panel, color);
        if (player.Course != null) player.Hud.DrawRivalPanel(player.Course, row.Score, row.Symbol, row.Gauge == BandGauge.Below);
        BeginBandShift(row.Taiko);
        player.Effects.DrawPanel();   // ミニ太鼓とコンボ数
        Rlgl.PopMatrix();
        NamePlate.Draw(PlayerDataStore.GuestSlot, row.Gauge == BandGauge.Below ? 1 : 0, 0, row.Plate, .96f, 1f, player.Plate);
        if (row.Gauge == BandGauge.Strip) Raylib.DrawRectangleRec(new(0, row.Top, LaneX + 5, 3), Color.Black);   // 段のさかい目
        Screen.EndScissorMode();
    }

    private readonly List<(Note Note, float X, float EndX)> bandWords = new();

    private void DrawBandNotes(BandPlayer player, Course data, double viewMs, bool words)
    {
        foreach (BarLine bar in data.BarLines)
        {
            if (!bar.Visible || !player.Passes(bar.Branch, bar.BranchIndex)) continue;
            float x = GetX(bar.TimeMs, bar.Bpm, bar.Scroll, viewMs);
            if (x < LaneX || x > Screen.Width) continue;
            SmoothShapes.Line(new Vector2(x, LaneY + 12), new Vector2(x, LaneY + 212), 3, new Color(255, 255, 255, 200));
        }

        // 後ろの音符から描いて、手前の音符が上に重なるようにする
        bandWords.Clear();
        for (int i = data.Notes.Count - 1; i >= 0; i--)
        {
            if (player.Gone.Contains(i)) continue;
            Note note = data.Notes[i];
            if (!player.Passes(note.Branch, note.BranchIndex)) continue;
            bool passed = viewMs >= note.TimeMs;
            // 叩けた音符・割れた風船は消える。不可はそのまま流れていく
            if (passed && player.Judged.TryGetValue(i, out int result) && result != MatchDetail.Bad) continue;
            float x = GetX(note.TimeMs, note.Bpm, note.Scroll, viewMs);
            if (note.IsBalloon)
            {
                if (viewMs >= note.EndTimeMs) continue;
                if (passed) x = JudgeX;
            }
            float endX = note.IsRoll ? GetX(note.EndTimeMs, note.Bpm, note.Scroll, viewMs) : x;
            if (x - SeWidth > Screen.Width || endX + SeWidth < 0) continue;
            DrawNote(note, x, endX, heat: false);
            if (words) bandWords.Add((note, x, endX));
        }
        foreach (var (note, x, endX) in bandWords) DrawSeText(note, x, endX);
    }
}
