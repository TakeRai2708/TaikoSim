using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;
using static TakeTaikoSimulator.UI.MenuDraw;

namespace TakeTaikoSimulator.Scenes
{
    // 「ランダムにえらぶ」：虹色の板の中で曲がパラパラ変わって、1曲に決まる
    //   12/22 たけらい「ランダム選曲こんな感じにしたい」。もらった録画（本家）を 1/60秒ずつ測った：
    //   ・閉じた板と、開いてすぐは、横にならんだ虹（7色）。決定すると、縦にならんだ虹になって下へ流れる（1周 380px・1秒に 282px）
    //   ・0.07秒後から曲が出て、ほぼ 1/15秒ごとに変わる。約24曲（1.6秒）で止まり、板がその曲のジャンルの色になる
    //   ・まわりの板は動かない
    //   録画はそこで終わっていた。止まったあと 0.5秒見せて、そのまま難易度へ進む（たけらい「A」）
    //   音（12/24 たけらい「A」。録画は無音だったので、本家の音は分からない）：曲が変わるたびに小さいカッ
    //   （スキンに Sound/SongSelect/Random.ogg があればその音）、決まった瞬間にドン
    //   スキンに RandomRoll.ogg があれば、カッの代わりに、回り始めから決まるまで続く1本の音。RandomStop.ogg があれば、決まった瞬間はドンの代わりにその音（12/25）
    //   （シンプルスキンに自作の音。A-Style・R-Style には無いので、自作の音を本体の Assets/SkinSounds に入れてある）
    //   12/24 ドンフェスの録画で間隔だけ測った：1/15秒ごと・約1.66秒後に決まった音。今の時間割と同じ
    //   Esc でやめる。ふだんは、ドンを押しても最後まで回る
    //   ドパガキ仕様（12/23 たけらい「それはドパガキ仕様に入れて」。オンラインでは無効）：
    //     「ランダム選曲をドンで止める」ON：ドンを押したとき見えていた曲に決まる。移行アニメーション省略も ON なら、止まったらすぐ難易度へ
    //     OFF で、移行アニメーション省略が ON：回さずに、すぐ難易度へ
    public partial class SongSelectScene
    {
        private const float RollFirst = 0.07f, RollStep = 1f / 15f, RollHold = 0.5f, RollDebounce = 0.15f;
        private const int RollCount = 24;
        private const float RollEnd = RollFirst + RollCount * RollStep;

        private sealed class Roll
        {
            public required List<Item> Items;     // 決めたときの一覧（まわりの板）
            public required int Position;         // 「ランダムにえらぶ」の場所
            public required List<Item> Songs;     // 回っている間に見せる曲
            public required Item Final;           // 決まる曲（ドンで止めたら、そのとき見えていた曲に変わる）
            public required Action<Item> Commit;        // 決まった曲へカーソルを動かして、難易度を開く
            public float Time;
            public bool Committed, OpenedDifficulty;
            public float AfterCommit, SinceDon;   // SinceDon：回し始めてからの秒数

            public bool Settled => Time >= RollEnd;
            // 何曲目を出しているか（まだなら -1、決まったら RollCount）
            public int Step => Settled ? RollCount : Time < RollFirst ? -1 : Math.Clamp((int)((Time - RollFirst) / RollStep), 0, RollCount - 1);
            public int HeardStep = -1;            // 音を鳴らしたところ
            // いま板に出す曲（まだなら null ＝「ランダムにえらぶ」のまま）
            public Item? Shown => Settled ? Final
                : Step < 0 ? null : Songs[Step];
        }

        private Roll? roll;
        private static bool CanStopRoll => ConfigManager.Game.EnabledFast?.RandomStop == true;
        private bool rainbowRolling;   // いま描いている板が、回っている途中の板か

        private void StartRoll(Item final, Func<Item> any, Action<Item> commit)
        {
            if (SceneManager.SkipTransitions && !CanStopRoll) { commit(final); return; }
            var shown = new List<Item>(RollCount);
            for (int i = 0; i < RollCount; i++)
            {
                // 同じ曲が続くと止まって見えるので、前の曲とちがうものを選ぶ（最後は決まる曲とも。曲が少ないときはあきらめる）
                Item next = any();
                for (int retry = 0; retry < 8 && (i > 0 && next.Song == shown[i - 1].Song || i == RollCount - 1 && next.Song == final.Song); retry++) next = any();
                shown.Add(next);
            }
            roll = new Roll { Items = CurrentList.ToList(), Position = CurrentPos, Songs = shown, Final = final, Commit = commit };
            MenuSounds.RandomRollStart();
            list.OpenNow();
        }

        // 回っている間は true（ほかの操作を受け付けない）
        private bool UpdateRoll(float dt)
        {
            if (roll == null) return false;
            if (roll.Committed)
            {
                // 一覧が消えたら、まわりの板をふつうの一覧に戻す。難易度を開かずに画面が変わるときは、変わるまでそのまま
                roll.AfterCommit += dt;
                if (diffOpen ? diffTime >= ListFadeEnd : roll.OpenedDifficulty || roll.AfterCommit > 1f) roll = null;
                return false;
            }
            roll.Time += dt;
            roll.SinceDon += dt;
            bool don = InputManager.IsDonPressed() || KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter);
            if (don && CanStopRoll && !roll.Settled && roll.SinceDon >= RollDebounce)   // 回し始めたドンの2打目（両手で叩いたとき）では止めない
            {
                roll.Final = roll.Shown ?? roll.Final;   // 見えていた曲に決める
                MenuSounds.RandomRollStop();
                roll.Time = RollEnd;
            }
            if (roll.Step != roll.HeardStep)
            {
                roll.HeardStep = roll.Step;
                if (roll.Settled) MenuSounds.RandomDecided();
                else MenuSounds.RandomTick();
            }
            if (roll.Time < RollEnd + (SceneManager.SkipTransitions ? 0f : RollHold)) return true;
            roll.Committed = true;
            roll.Commit(roll.Final);
            roll.OpenedDifficulty = diffOpen;
            return true;
        }

        // ===== 虹色の板 =====
        private static readonly Color RainbowInk = new(70, 34, 14, 255);   // 「ランダムにえらぶ」の字の縁（こげ茶）
        private const float RainbowPeriod = 380f, RainbowSpeed = 282f, RainbowStart = -13f;

        // 横の虹（閉じた板）：板の幅に対する場所と色。となりの色とは、少しだけなじむ
        private static readonly (float At, Color Color)[] RainbowAcross =
        {
            (0.000f, new(135, 252, 57, 255)), (0.075f, new(145, 250, 55, 255)), (0.150f, new(250, 236, 17, 255)), (0.255f, new(249, 228, 16, 255)),
            (0.310f, new(247, 162, 41, 255)), (0.425f, new(247, 152, 38, 255)), (0.480f, new(242, 89, 54, 255)), (0.565f, new(240, 91, 55, 255)),
            (0.620f, new(248, 128, 220, 255)), (0.715f, new(246, 130, 230, 255)), (0.770f, new(192, 98, 236, 255)), (0.860f, new(184, 108, 242, 255)),
            (0.920f, new(110, 187, 249, 255)), (1.000f, new(110, 194, 250, 255)),
        };

        // 縦の虹（回っている間）：1周 380px の中の場所と色
        private static readonly (float At, Color Color)[] RainbowDown =
        {
            (0f, new(246, 238, 52, 255)), (48f, new(203, 243, 98, 255)), (80f, new(149, 247, 158, 255)), (112f, new(108, 242, 200, 255)),
            (144f, new(144, 205, 222, 255)), (192f, new(162, 158, 248, 255)), (224f, new(188, 120, 240, 255)), (256f, new(228, 86, 220, 255)),
            (290f, new(243, 74, 200, 255)), (320f, new(246, 110, 155, 255)), (345f, new(246, 160, 104, 255)), (365f, new(249, 205, 65, 255)),
            (380f, new(246, 238, 52, 255)),
        };

        private static Color RainbowColor((float At, Color Color)[] stops, float at)
        {
            for (int i = 1; i < stops.Length; i++)
                if (at <= stops[i].At)
                {
                    float t = Math.Clamp((at - stops[i - 1].At) / (stops[i].At - stops[i - 1].At), 0f, 1f);
                    Color a = stops[i - 1].Color, b = stops[i].Color;
                    return new Color((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t), (byte)255);
                }
            return stops[^1].Color;
        }

        // 虹色の板を描いて、文字を書く場所を返す。plate なら、上に白くすける板を重ねる（曲を出すとき）
        //   A-Style など（Bar/Overlay.png があるスキン）：黒いふち 7px・白い細い線・虹。角の丸みは、ほかの板（Bar/1.png）と同じ 30px
        //   シンプル：ほかの板と同じ、紺のふち 6px・暗い帯 12px・虹（12/22 たけらい「ちゃんとシンプルスキンもすすめてる～？」）
        private Rectangle DrawRainbowBar(Rectangle area, float alpha, bool plate)
        {
            bool simple = !MenuSkin.Has(Tn + "Bar/Overlay.png");
            float radius = simple ? 24f : 30f, ink = simple ? 6f : 7f, padding = simple ? 20f : 22f;
            Color edge = simple ? new Color(24, 24, 32, 255) : new Color(5, 3, 5, 255);
            SmoothShapes.Rectangle(new(area.X + 3, area.Y + 5, area.Width, area.Height), radius, Fade(new Color(0, 0, 0, 80), alpha));
            SmoothShapes.Rectangle(area, radius, Fade(edge, alpha));
            if (simple)
            {
                DrawRainbow(area, 4f, radius, 0.72f, alpha);
                DrawRainbow(area, 18f, 36f, 1f, alpha);
                SmoothShapes.Border(area, radius, ink, Fade(edge, alpha));   // 帯の角のぎざぎざを隠す
            }
            else
            {
                DrawRainbow(area, 9f, radius, 1f, alpha);
                SmoothShapes.Border(new(area.X + ink, area.Y + ink, area.Width - ink * 2, area.Height - ink * 2), radius - ink, 4f, Fade(new Color(255, 253, 235, 255), alpha));
            }

            Rectangle inner = new(area.X + 70, area.Y + padding, area.Width - 140, area.Height - padding * 2);
            if (plate && !MenuSkin.NPatch(Tn + "Bar/Overlay.png", new Rectangle(area.X, area.Y - 1, area.Width + 6, area.Height + 9), 40, MenuSkin.White(alpha)))
                SmoothShapes.Rectangle(inner, 8, Fade(new Color(255, 255, 255, 153), alpha));   // シンプルの Bar_Overlay.png の中の板と同じ濃さ
            return inner;
        }

        // 虹を、板の外から inset だけ内側に描く。細い帯をならべて、角の所は帯を短くする。light は明るさ
        private void DrawRainbow(Rectangle area, float inset, float radius, float light, float alpha)
        {
            Rectangle box = new(area.X + inset, area.Y + inset, area.Width - inset * 2, area.Height - inset * 2);
            float round = Math.Min(radius - inset, Math.Min(box.Width, box.Height) / 2f);
            bool down = rainbowRolling;
            float length = down ? box.Height : box.Width, whole = down ? area.Height : area.Width;
            float shift = RainbowStart + (roll?.Time ?? 0f) * RainbowSpeed;
            for (float p = 0f; p < length;)
            {
                float edge = Math.Min(p, length - p);
                float size = Math.Min(edge < round || length - p <= round + 4f ? 1f : 3f, length - p);
                float middle = p + size / 2f, near = Math.Min(middle, length - middle);
                float cut = near < round ? round - MathF.Sqrt(Math.Max(0f, round * round - (round - near) * (round - near))) : 0f;
                float at = (inset + middle - shift) % RainbowPeriod;
                if (at < 0f) at += RainbowPeriod;
                Color c = down ? RainbowColor(RainbowDown, at) : RainbowColor(RainbowAcross, (inset + middle) / whole);
                c = Fade(new Color((byte)(c.R * light), (byte)(c.G * light), (byte)(c.B * light), (byte)255), alpha);
                if (down) Raylib.DrawRectangleRec(new(box.X + cut, box.Y + p, box.Width - cut * 2, size), c);
                else Raylib.DrawRectangleRec(new(box.X + p, box.Y + cut, size, box.Height - cut * 2), c);
                p += size;
            }
        }
    }
}
