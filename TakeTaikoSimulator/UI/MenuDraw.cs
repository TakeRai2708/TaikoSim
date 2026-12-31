using System.Numerics;
using Raylib_cs;
using Layout = TakeTaikoSimulator.UI.LayoutAdjustments.FreePlay;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.UI
{
    // モード選択・選曲画面で使う、描く道具
    //   文字はスキンの太字フォント(Simple なら Font/default.otf の Noto Sans CJK JP Bold)で描く
    //   スキンにフォントが無いときは、システム用のフォントで描く
    public static class MenuDraw
    {
        // ===== 選択カーソルの光の点滅 =====
        //   11/19 TaikøNauts の録画(2026-11-19_01-02-29.mp4)を1コマずつ測った：
        //   難易度のカード・曲のバーとも、枠の外の「光」だけが 1.2 秒で 0 → 最大 → 0（ほぼまっすぐ増えて、まっすぐ減る）。
        //   黄色い枠そのものは変わらない。「どちらの太鼓」のカーソルは光が止まったまま（点滅しない）
        public const float CursorPulseSeconds = 1.2f;
        public static float CursorPulse
        {
            get
            {
                float phase = (float)(AppWindow.GetTime() / CursorPulseSeconds % 1.0);
                return 1f - MathF.Abs(phase * 2f - 1f);
            }
        }

        // ===== 文字 =====

        public static void Text(string text, float x, float y, float size, Color color) =>
            FontManager.DrawSkinMain(text, x, y, size, color);

        public static Vector2 Measure(string text, float size) => FontManager.MeasureSkinMain(text, size);

        // フリープレイはメニュー見出しの太い縁を流用しない。文字の位置も実際の字形で揃える。
        public static void FreePlay()
        {
            const string text = "フリープレイ";
            const float size = Layout.Size, outline = Layout.Outline;
            Rectangle ink = FontManager.MeasureSkinMainInk(text, size);
            FontManager.DrawSkinMainOutlined(text, Layout.Center.X - ink.X - ink.Width / 2, Layout.Center.Y - ink.Y - ink.Height / 2,
                size, Color.White, Color.Black, outline);
        }

        // 左から、はみ出さない大きさで書く
        public static void TextFit(string text, float x, float y, float maxWidth, float size, Color color)
        {
            if (text.Length == 0) return;
            float width = Measure(text, size).X;
            if (width > maxWidth && width > 0) size *= maxWidth / width;
            Text(text, x, y, size, color);
        }

        // 札（白い細長い板）の文字：行の高さではなく、文字の見えている所のまんなかを center に合わせる。outline があれば縁つき
        //   （12/31 たけらい「まだ文字ずれてね？」：フォントの行の高さでまんなかにすると、3px 上に寄っていた）
        public static void CenteredInk(string text, Vector2 center, float maxWidth, float size, Color color, Color? outline = null)
        {
            if (text.Length == 0) return;
            float limit = maxWidth - (outline != null ? OutlineWidth(size) * 2 : 0f), width = Measure(text, size).X;
            if (width > limit && width > 0) size *= limit / width;
            Rectangle ink = FontManager.MeasureSkinMainInk(text, size);
            float x = center.X - ink.X - ink.Width / 2f, y = center.Y - ink.Y - ink.Height / 2f;
            if (outline is Color edge) OutlinedAt(text, x, y, size, color, edge);
            else Text(text, x, y, size, color);
        }

        // 四角の真ん中に、はみ出さない大きさで書く
        public static void Centered(string text, Rectangle area, float size, Color color)
        {
            if (text.Length == 0) return;
            Vector2 measured = Measure(text, size);
            if (measured.X > area.Width && measured.X > 0)
            {
                size *= area.Width / measured.X;
                measured = Measure(text, size);
            }
            Text(text, area.X + (area.Width - measured.X) / 2f, area.Y + (area.Height - measured.Y) / 2f, size, color);
        }

        // 縁の太さ = 文字の大きさ × この割合(どの大きさでも同じ見た目の太さになるように。28px なら約4.5px、60px なら約9.6px)
        //   10/30 に 0.11 → 0.16：TaikøNauts の動画(10/29 A.mp4 の難易度の板)で、サブタイトル「かめりあ」の縁が TakeTaikoSimulator の約1.5倍あった
        //   (縁が細いと、白い字がうすく・灰色っぽく見える)
        public const float OutlineRatio = 0.16f;

        // 段位道場の画面の縁（ふだんより細い）
        //   11/5 たけらい「太すぎ」。本家の六段の動画（2026-11-05_09-32-24.mp4）を、白い字から黒い縁の外がわまでの距離で測りなおした：
        //     条件「346 未満」(300秒) … 字の高さ50px に縁3px → 文字の大きさの約0.06倍
        //     バーの数字 … 高さ110px に縁8px → 約0.055倍
        //     レーンの曲名「MATSURI D/A」(154.5秒) … 大文字の高さ50px に縁6.3px → 約0.095倍（DanTitleOutlineRatio）
        //   （前に 0.22 にしたのは測りまちがい。縁のまわりのうすい影まで数えていた）
        public const float DanOutlineRatio = 0.08f;
        public const float DanTitleOutlineRatio = 0.1f;   // 曲と曲の間に、ふすまの上に出す曲名・作曲者

        // 今使っている割合(ふだんは OutlineRatio。段位の画面を描いている間だけ UseOutlineRatio で変える)
        public static float CurrentOutlineRatio { get; private set; } = OutlineRatio;

        /// <summary>using の間だけ縁の割合を変える(抜けたら元に戻る)。例：using var _ = MenuDraw.UseOutlineRatio(MenuDraw.DanOutlineRatio);</summary>
        public static OutlineRatioScope UseOutlineRatio(float ratio)
        {
            OutlineRatioScope scope = new(CurrentOutlineRatio, true);
            CurrentOutlineRatio = ratio;
            return scope;
        }

        public readonly struct OutlineRatioScope : IDisposable
        {
            private readonly float previous;
            private readonly bool active;
            internal OutlineRatioScope(float previous, bool active) { this.previous = previous; this.active = active; }
            public void Dispose() { if (active) CurrentOutlineRatio = previous; }
        }

        // 縁の太さ(文字の大きさから決める。小さい字でも 2px はつける。フォントに持っている距離より太くはしない)
        //   11/14 たけらい「文字の縁が大きい気がする。1.5px 小さくして」：ふだんの割合（OutlineRatio）のときだけ 1.5px 引く
        //   （段位など、録画で測って割合を決めてある画面は UseOutlineRatio で別の割合なので、そのまま）
        public const float OutlineTrim = 1.5f;
        public static float OutlineWidth(float size) => Math.Min(Math.Max(2f, size * CurrentOutlineRatio - (CurrentOutlineRatio == OutlineRatio ? OutlineTrim : 0f)), DynamicFont.MaxOutline(size));

        // 縁取りした文字を、四角の真ん中にはみ出さない大きさで書く
        //   縁は、まわりにぐるっと(円の上に)ずらした文字を描いて作る。8方向だとななめだけ飛び出してトゲトゲになるので、細かく回す
        public static void Outlined(string text, Rectangle area, float size, Color fill, Color outline)
        {
            if (text.Length == 0) return;
            Vector2 measured = Measure(text, size);
            float limit = area.Width - OutlineWidth(size) * 2;
            if (measured.X > limit && measured.X > 0)
            {
                size *= limit / measured.X;
                measured = Measure(text, size);
            }
            float x = area.X + (area.Width - measured.X) / 2f, y = area.Y + (area.Height - measured.Y) / 2f;
            OutlinedAt(text, x, y, size, fill, outline);
        }

        // 縁取りした文字を (x, y) から書く
        //   SDF フォント(DynamicFont)で、文字を太らせた縁 → 文字 の2回で描く(角は丸くなる)
        //   前は、まわりにずらして 25回描いていた(重いうえに、にじんだ文字を重ねるのでボヤけた)
        public static void OutlinedAt(string text, float x, float y, float size, Color fill, Color outline)
        {
            if (text.Length == 0) return;
            FontManager.DrawSkinMainOutlined(text, x, y, size, fill, outline, OutlineWidth(size));
        }

        // ===== 細かい字のフォント（スキンの Default2.ttf。曲名の大きい表示・サブタイトル） =====
        //   11/13 たけらい「曲タイトルの文字の縁の色、太さが違う気がする。ロードの時も」：
        //   TaikøNauts の録画で見ると、演奏画面・読み込み画面・難易度をえらぶ画面の曲名とサブタイトルは、
        //   ボタンの丸い字（Default.ttf）ではなく、細かい字のフォント（Default2.ttf）に黒い太い縁だった

        /// <summary>細かい字のフォントで、縁取りした文字を四角の真ん中に（はみ出すなら縮める）。outline は縁の太さ（px）</summary>
        public static void OutlinedDetail(string text, Rectangle area, float size, Color fill, Color outline, float thickness)
        {
            if (text.Length == 0) return;
            Vector2 measured = FontManager.MeasureDetail(text, size);
            float limit = area.Width - thickness * 2;
            if (measured.X > limit && measured.X > 0)
            {
                float k = limit / measured.X;
                size *= k; thickness *= k;
                measured = FontManager.MeasureDetail(text, size);
            }
            thickness = Math.Min(thickness, DynamicFont.MaxOutline(size));
            float x = area.X + (area.Width - measured.X) / 2f, y = area.Y + (area.Height - measured.Y) / 2f;
            FontManager.DrawDetailOutlined(text, x, y, size, fill, outline, thickness);
        }

        /// <summary>細かい字のフォントで、縁なしの文字を四角の真ん中に（はみ出すなら縮める）</summary>
        public static void CenteredDetail(string text, Rectangle area, float size, Color color)
        {
            if (text.Length == 0) return;
            Vector2 measured = FontManager.MeasureDetail(text, size);
            if (measured.X > area.Width && measured.X > 0) { size *= area.Width / measured.X; measured = FontManager.MeasureDetail(text, size); }
            FontManager.DrawDetail(text, area.X + (area.Width - measured.X) / 2f, area.Y + (area.Height - measured.Y) / 2f, size, color);
        }

        // ===== 色・形 =====

        // 角の丸さ(半径 px)を、DrawRectangleRounded の roundness(短い辺に対する割合)に直す
        public static float Roundness(Rectangle area, float radius)
        {
            float shorter = Math.Min(area.Width, area.Height);
            return shorter <= 0 ? 0f : Math.Clamp(radius * 2f / shorter, 0f, 1f);
        }

        // 白に近づけた色(amount 0 そのまま → 1 白)
        public static Color Tint(Color color, float amount) => new Color(
            (byte)(color.R + (255 - color.R) * amount), (byte)(color.G + (255 - color.G) * amount),
            (byte)(color.B + (255 - color.B) * amount), color.A);

        // 透明度をかける
        public static Color Fade(Color color, float alpha) => new Color(color.R, color.G, color.B, (byte)(color.A * Math.Clamp(alpha, 0f, 1f)));

        public static float EaseOut(float t) => 1f - (1f - t) * (1f - t);
    }
}
