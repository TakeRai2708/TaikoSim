using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.UI;
using Screen = TakeTaikoSimulator.Graphics.Screen;

namespace TakeTaikoSimulator.Scenes;

// 仲良く演奏（ルームのみんなで演奏）の、下半分の表示（12/22 たけらい）
//   「4人まではノーツの画面表示、5人以上からは魂ゲージと良・可・不可・連打を人数分表示。名前はネームプレートで」
//   「それであとはいつも通りの演奏画面で」→ 上半分と自分のレーンは変えない。踊り子と下の背景は隠れてよい
//
//   ほかの人のレーン：譜面は自分の PC にもあるので、どの音符が良・可・不可だったかだけをもらって（MatchDetail）、自分で流す。
//   判定が届くまで少しかかるので、BandDelayMs だけ遅らせて流す（叩いた瞬間に音符が消えて見えるように）
public partial class PlayScene
{
    // みんなのネームプレート（ルームに入った順の番号ごと。OnlineScene が渡す）
    internal Dictionary<int, NamePlateConfig>? Plates { get; init; }

    // ===== 自分の判定を送る =====
    private readonly List<int> hitLog = new();   // 新しい判定（MatchDetail の番号）。最後の Keep 個だけ

    private void LogHit(int index, int result)
    {
        if (Match == null) return;
        hitLog.Add(index * 4 + result);
        if (hitLog.Count > MatchDetail.Keep) hitLog.RemoveAt(0);
    }

    private MatchDetail CurrentMatchDetail() => new(totalRollHits, branches.LastDecided, hitLog.ToArray());

    // ===== みんなの表示 =====
    private const double BandDelayMs = 600;      // 送る間隔 0.2秒 ＋ 受け取る間隔 0.2秒 ＋ 通信の遅れ
    private const int BandLanes = 4;             // この人数まで（自分も入れて）はレーン、それより多ければカード
    private const float BandTop = LaneY + LaneHeight, BandHeight = 1080 - BandTop;
    private const float BandNoteArea = 202f;     // レーンのうち、音符が流れるところの高さ（その下の文字は出さない）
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
        public MatchStats Now;
        public int Roll;
        public bool Dropped;

        public void Set(MatchStats stats, int roll, bool dropped, float dt)
        {
            (Now, Roll, Dropped) = (stats, roll, dropped);
            if (Course == null) return;
            Stats.SetGauge(stats.Gauge);
            Hud.Update(dt, stats.Score);
        }

        public bool Passes(BranchType? branch, int index) =>
            branch == null || (int)branch == (Branches.TryGetValue(index, out int known) ? known : LastBranch);
    }

    private readonly Dictionary<int, BandPlayer> bandPlayers = new();   // ルームに入った順の番号ごと
    private readonly List<BandPlayer> bandOrder = new();
    private BandPlayer? bandSelf;

    private BandPlayer NewBandPlayer(string name, int courseNumber, NamePlateConfig? plate)
    {
        var player = new BandPlayer { Name = name, Plate = plate, Course = chart?.Courses.Find(c => (int)c.Type == courseNumber) };
        if (player.Course != null) { player.Stats.Reset(player.Course); player.Hud.Reset(player.Course); }
        return player;
    }

    // 届いた様子を写す
    private void UpdateBand(IReadOnlyList<MatchRival> rivals)
    {
        float dt = Raylib.GetFrameTime();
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
            bandOrder.Add(player);
        }
        bandSelf ??= NewBandPlayer("", (int)course!.Type, null);
        bandSelf.Set(CurrentMatchStats(), totalRollHits, false, dt);
    }

    // 描いたら true。ほかに参加している人がいなければ何もしない（いつもの画面のまま）
    private bool DrawBand(double viewMs)
    {
        if (Match == null || online == null || course == null) return false;
        var rivals = online.Rivals;
        if (rivals.Count == 0) return false;
        UpdateBand(rivals);
        Raylib.DrawRectangleRec(new(0, BandTop, 1920, BandHeight), Gui.BackgroundColor);

        int total = bandOrder.Count + 1;
        if (total > BandLanes)
        {
            int columns = total <= 6 ? 3 : 4;
            DrawBandCard(bandSelf!, BandCard(0, columns), true);
            for (int i = 0; i < bandOrder.Count && i < 7; i++) DrawBandCard(bandOrder[i], BandCard(i + 1, columns), false);
            return true;
        }
        // 2人のときは、1本のレーンの下に、ふたりのカードも出す（1本だけ引きのばすと、間のびするので）
        float row = total == 2 ? BandHeight / 2 : BandHeight / bandOrder.Count;
        for (int i = 0; i < bandOrder.Count; i++)
            DrawBandLane(bandOrder[i], new(8, BandTop + i * row + 3, 1904, row - 6), viewMs - BandDelayMs);
        if (total == 2)
        {
            DrawBandCard(bandSelf!, new(16, BandTop + row + 6, 938, 252), true);
            DrawBandCard(bandOrder[0], new(966, BandTop + row + 6, 938, 252), false);
        }
        return true;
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

    // 4人まで：左にネームプレート・難易度の札・点数、右にコンボ・魂ゲージ・レーン
    private void DrawBandLane(BandPlayer player, Rectangle area, double viewMs)
    {
        float k = Math.Min(1.3f, area.Height / 172f);
        SmoothShapes.Rectangle(area, 16, Gui.PanelColor);
        SmoothShapes.Border(area, 16, 1.5f, Gui.BorderColor);
        DrawBandPlate(player, area.X + 14, area.Y + 10 * k, 0.86f * k);
        if (player.Course is Course c)
            SongSelectScene.DrawChip(c.Type, c.Level, new(area.X + 14, area.Y + 92 * k, 139 * k, 68 * k), 1f);
        FontManager.Draw($"{player.Now.Score:N0}", area.X + 14 + 154 * k, area.Y + 108 * k, 36 * k, Gui.TextColor);

        float left = area.X + 400 * k, width = area.X + area.Width - 8 - left;
        FontManager.Draw($"{player.Now.Combo} コンボ", left + 6, area.Y + 10 * k, 24 * k, Gui.SakuraColor);
        float gauge = 0.44f * k;
        DrawBandGauge(player, left + width - BandGaugeWidth * gauge, area.Y + 4 * k, gauge);

        float top = area.Y + 45 * k, height = area.Y + area.Height - 7 - top, scale = height / BandNoteArea;
        Rectangle lane = new(left, top, width, height);
        if (SkinManager.GetTexture(LaneImage) is Texture2D image)
            Raylib.DrawTexturePro(image, new(0, 0, image.Width, image.Height * BandNoteArea / LaneHeight), lane, Vector2.Zero, 0f, Color.White);
        else Raylib.DrawRectangleRec(lane, new Color(50, 50, 50, 255));
        if (player.Course != null)
        {
            // いつものレーンと同じ座標で描いて、縮めて置く
            Screen.BeginScissorMode((int)left, (int)top, (int)width, (int)height);
            Rlgl.PushMatrix();
            Rlgl.Translatef(left, top, 0);
            Rlgl.Scalef(scale, scale, 1);
            Rlgl.Translatef(-LaneX, -LaneY, 0);
            int face = noteFace;
            (noteFace, noteRight) = (0, LaneX + width / scale);
            DrawBandNotes(player, player.Course, viewMs);
            (noteFace, noteRight) = (face, Screen.Width);
            Rlgl.PopMatrix();
            Screen.EndScissorMode();
        }
        if (player.Dropped) DrawBandDropped(area);
    }

    private void DrawBandNotes(BandPlayer player, Course data, double viewMs)
    {
        DrawJudgeFrame();
        foreach (BarLine bar in data.BarLines)
        {
            if (!bar.Visible || !player.Passes(bar.Branch, bar.BranchIndex)) continue;
            float x = GetX(bar.TimeMs, bar.Bpm, bar.Scroll, viewMs);
            if (x < LaneX || x > noteRight) continue;
            SmoothShapes.Line(new Vector2(x, LaneY), new Vector2(x, LaneY + BandNoteArea), 3, new Color(255, 255, 255, 120));
        }

        // 後ろの音符から描いて、手前の音符が上に重なるようにする
        int shown = -1;
        double shownAt = double.NegativeInfinity;
        for (int i = data.Notes.Count - 1; i >= 0; i--)
        {
            Note note = data.Notes[i];
            if (!player.Passes(note.Branch, note.BranchIndex)) continue;
            bool passed = viewMs >= note.TimeMs;
            if (passed && player.Judged.TryGetValue(i, out int result))
            {
                if (result != MatchDetail.Popped && note.TimeMs > shownAt) (shown, shownAt) = (result, note.TimeMs);
                if (result != MatchDetail.Bad) continue;   // 叩けた音符・割れた風船は消える。不可はそのまま流れていく
            }
            float x = GetX(note.TimeMs, note.Bpm, note.Scroll, viewMs);
            if (note.IsBalloon)
            {
                if (viewMs >= note.EndTimeMs) continue;
                if (passed) x = JudgeX;
            }
            float endX = note.IsRoll ? GetX(note.EndTimeMs, note.Bpm, note.Scroll, viewMs) : x;
            DrawNote(note, x, endX, heat: false);
        }

        // いま叩いた音符の判定
        double age = viewMs - shownAt;
        if (shown < 0 || age > 300) return;
        var (text, color) = shown switch
        {
            MatchDetail.Good => ("良", BandGoodColor), MatchDetail.Ok => ("可", Color.White), _ => ("不可", BandBadColor),
        };
        MenuDraw.Outlined(text, new(JudgeX - 90, LaneY + 2 - 8 * (float)Math.Min(1, age / 80), 180, 56), 44, color, Color.Black);
    }
}
