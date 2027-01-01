using System.Globalization;
using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes
{
    // A-Style の得点・難易度・魂ゲージ。画像の位置は1920×1080基準。
    public sealed class PlayHUD
    {
        private const string Dir = "Image/04.EnsoGame/";
        private const string GaugeBase = Dir + "Gauge/Gauge_Base.png";
        private const string GaugeLight = Dir + "Gauge/Gauge_Light.png";
        private const string ClearText = Dir + "Gauge/Gauge_Clear_Text.png";
        private const string Rainbow = Dir + "Gauge/Rainbow.png";
        private const string SoulAnime = Dir + "Gauge/Soul_Anime.png";
        private const string SoulText = Dir + "Gauge/Soul_Text.png";
        private const string ScoreBackground = Dir + "MiniTaiko/Background_Score.png";
        private const string ScoreNumber = Dir + "MiniTaiko/Score.png";
        private const string CourseSymbol = Dir + "MiniTaiko/CourseSymbol.png";

        // ゲージの画像は横1195、1段84px。上から1Pの80/70/60%、2P、目盛り。
        private const float GaugeX = 725f, GaugeY = 204f;
        // ゲージの左上(リザルト画面で小さくして描くときに使う)
        public const float GaugeLeft = GaugeX, GaugeTop = GaugeY;
        private const float BelowFlip = 1080f;   // 下の人のゲージ：いつもの y を 1080 − y にする（204〜288 → 792〜876）
        private const float CellWidth = 21f;
        private const int Cells = 50;
        private const float ScoreBounceSeconds = 0.15f;
        private const float RainbowFrameSeconds = 1f / 12f;
        private const float GaugeMarkAlpha = 0.28f;
        private float elapsed;
        private float gaugeFlashElapsed;

        // 魂ゲージの光り方。ゲーセンの録画（11/6 たけらい、2026-11-06_09-19-28.mp4）を1コマずつ測った値
        //   ① クリア後に赤い区間ぜんぶが黄色く光る：0.5秒ごと（クリアした瞬間から数える）。
        //      1回の中で 0.27秒までは光らない → 0.06秒で黄色に → 0.17秒かけて戻る。
        //      38回の間隔が 0.501秒（曲の拍とは関係なかった。小節は 0.983秒）。
        //      OpenTaiko は 532ms ごと（365ms まで消えて、83ms で明るく、83ms で戻る）で、TakeTaikoSimulator も前はそれだった
        //   ② 赤いマスが増えたとき：増えたマスだけオレンジに光る（35回の真ん中の値）。
        //      0.05秒で ふつうの赤 (248,54,12) とオレンジ (255,140,34) の半分の色 (251,98,23) になって、
        //      0.12秒までそのまま → 0.48秒にかけて同じ速さで赤に戻る。となりのマスやマスの外は光らない
        //   ③ 黄色いマス（ボーダーより先）は、増えても光らない
        //   ④ いちばん先のマスにずっと光が乗っていることはない（前は 10/20 にスキンの光を乗せていた。11/6 に外した）
        private const float ClearFlashPeriod = 0.5f, ClearFlashRiseAt = 0.27f, ClearFlashPeakAt = 0.33f;
        private const float NewCellRise = 0.05f, NewCellHold = 0.12f, NewCellEnd = 0.48f, NewCellPeakAlpha = 0.5f;
        private static readonly Color NewCellColor = new(255, 140, 34, 255);
        private readonly float[] cellAge = CreateCellAges();
        private int lastFilled;
        private bool wasClear;
        private static Texture2D cellMask;       // 赤いマスの形だけを白くしたもの（オレンジを重ねるのに使う。全部の演奏で1枚）
        // 元の絵の番号と、スキンの読み直し回数。番号は、読み直すと別の絵に使い回されるので、番号だけでは前のスキンの絵が残る（12/28）
        private static (uint Id, int Generation) cellMaskSource;
        // 目盛り（Gauge_Base の 7〜9段目）の半透明のふちを捨てた絵。全部の演奏で1枚
        //   12/3 たけらい「魂ゲージのマス目の境目がおかしい」：TaikøNauts のスクショでは仕切りがくっきり6px で、
        //   右どなりの列は元の色のまま。こちらは目盛りの画像の右はしの半透明の列（α125）まで重ねていて、
        //   仕切りの右に薄い影が1列できていた。α128 以上を不透明、それ未満を透明にして描く。
        private static Texture2D crispMarks;
        private static (uint Id, int Generation) crispMarksSource;
        private const int MarkRowTop = 6 * 84;
        // 光るマス（Gauge_Light）を1マスずつ切り出した絵。全部の演奏で共有
        //   12/3：Gauge_Light は赤いマスの右どなりに水色（2P）のマスが並んだ1枚の絵。そのまま描くと、なめらかな補間で
        //   マスの右はしの1列に水色が最大4割まざり（ゲーム内スクショで (107,91,76)）、黄色のときは緑っぽく見えていた。
        //   1マスずつ別の絵にして、はしは同じマスの色だけを使う（TaikøNauts のスクショと同じくっきりした仕切り）
        private static readonly Dictionary<(int X, int Y, int W, int H), Texture2D> lightCells = new();
        private static (uint Id, int Generation) lightCellsSource;
        private float scoreBounceElapsed = ScoreBounceSeconds;
        private long shownScore = -1;
        private string scoreText = "0", courseText = "";
        private sealed class ScorePopup
        {
            public string Text = "";
            public float Age;
        }
        // 加算スコア：TaikøNauts の動画(60fps)で測った値
        //   ① 少し右(100px)から、0.08秒でふわっと(だんだん濃く)すべり込んで止まる
        //   ② 0.27秒から0.06秒かけて、全体が少し(6px)上がる
        //   ③ 0.33秒から、一の位・十の位…の順に1桁ずつ(17msおき)上に飛んで消える(1桁0.05秒)
        private const float ScorePopupSlideSeconds = 0.08f;
        private const float ScorePopupSlidePixels = 100f;
        private const float ScorePopupLiftStart = 0.27f, ScorePopupLiftSeconds = 0.06f, ScorePopupLiftPixels = 6f;
        private const float ScorePopupHoldSeconds = 0.33f;
        private const float ScorePopupDigitDelay = 0.017f;
        private const float ScorePopupRiseSeconds = 0.05f;
        private const float ScorePopupRisePixels = 24f;
        private const int MaxScorePopups = 32;
        private readonly List<ScorePopup> scorePopups = new(MaxScorePopups);
        // 11/25 TaikøNauts の録画(R-Style)で測った数字の間隔：0 と 0 の中心が 30px(前は 34px で広かった。右端はそのまま)
        private const float ScoreDigitStep = 30f;
        private static readonly string[] ScoreDigitText = { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
        private float soulFlashAge = 1f;
        private const float SongTitleRight = 1872f, SongTitleY = 36f;   // 11/25：TaikøNauts の録画で縁こみ y34〜94。うちは y39〜102 で、札とのすき間が無かった → 8px 上げて少し小さく
        // 曲名は「曲数の札(1曲目 / 3曲)」の真ん中にそろえる。長くて右へはみ出すときだけ、右はしを SongTitleRight にそろえる
        //   11/19 TaikøNauts の録画：「スマイル」は真ん中 約1745・「エイリアンエイリアン」は右はし 約1865
        //   (前は全部右そろえだった。たけらい「今だと右揃え。曲名は大体曲数の真ん中ぐらい」)
        //   1/2 たけらい「文字数少ないと違和感ある」：札は x1586〜1882 で真ん中は 1734。11px 右にずれていた
        private const float SongTitleCenterX = 1734f;
        // 大きさ：本家「スマイル」は縁込みの高さ 約55px・上はし y 45、うちの 48px だと高さ 46px・上はし 41 で小さかった → 58px・y 44・縁 6px
        // 演奏オプションのバッジ(AUTO・×1.5 など)は、左のパネルの難易度マークの右に原寸で出す。
        //   TaikøNauts の動画（10/31 の段位道場、AUTO を付けた演奏）で測った：AUTO の 40×40 の左上が (170, 353)。
        //   前は推測で曲名の下に置いていた
        private const float OptionBadgeX = 170f, OptionBadgeY = 353f, OptionBadgeScale = 1f;
        private const float SongTitleMaxWidth = 1000f, SongTitleFontSize = 55f, SongTitleOutline = 6f; // 輪郭は 4px(3px だと細いフォントで目立たなかった)
        private string songTitle = "";
        private float songTitleX, songTitleSize;
        private int songTitleSkinGeneration = -1;

        public void Reset(Course course, string title = "")
        {
            elapsed = 0;
            gaugeFlashElapsed = 0;
            Array.Fill(cellAge, NewCellEnd);
            lastFilled = 0;
            wasClear = false;
            shownScore = 0;
            scoreBounceElapsed = ScoreBounceSeconds;
            scoreText = "0";
            scorePopups.Clear();
            soulFlashAge = 1f;
            courseText = Chart.GetCourseName(course.Type);
            // 画像がない場合の文字も、演奏開始前に準備する。
            FontManager.Measure(courseText, 22);
            songTitle = title.Replace('\r', ' ').Replace('\n', ' ').Trim();
            FontManager.PrepareSkinMainText(songTitle);
            PrepareSongTitleLayout();
        }

        // 曲名はスキンのメインのフォント（太い字）に黒い縁
        //   11/14 たけらい「演奏画面のタイトル名の文字、曲数のフォント逆」：11/13 に細かい字のフォントにしたのが逆だった。
        //   細かい字のフォントは、曲数・ジャンルの札のほう（UI/SongCounter.cs）
        private void PrepareSongTitleLayout()
        {
            float width = FontManager.MeasureSkinMain(songTitle, SongTitleFontSize).X;
            float scale = width > SongTitleMaxWidth ? SongTitleMaxWidth / width : 1f;
            songTitleSize = SongTitleFontSize * scale;
            songTitleX = Math.Min(SongTitleCenterX - width * scale / 2f, SongTitleRight - width * scale);
            songTitleSkinGeneration = SkinManager.Generation;
        }

        public void DrawSongTitle()
        {
            if (songTitle.Length == 0) return;
            // スキン適用時にフォントと必要な文字は準備済み。ここでは幅だけを再計算する。
            if (songTitleSkinGeneration != SkinManager.Generation) PrepareSongTitleLayout();
            // 黒い縁 → 白い文字(SDF フォントで2回。前は8方向にずらして9回描いていた)
            FontManager.DrawSkinMainOutlined(songTitle, songTitleX, SongTitleY, songTitleSize, Color.White, Color.Black, SongTitleOutline);
        }

        // ===== 「ベストスコア更新」の札（11/13 たけらい） =====
        //   絵は MiniTaiko/ScoreRecord_Panel.png（320×90 が7段：0 札、1 字、2 黄色い光、3〜6 白い光が左から右へ）。左上 (-4,335)。
        //   12/29 たけらいの本家の録画（2026-12-29 05-14-35.mkv）を1コマずつ測り直した。スコアがこえたコマを 0 秒として：
        //     0〜0.12秒    札が出てくる（濃さ）
        //     0〜0.13〜0.22 横幅が 1.14 倍 → 縮みすぎて 0.94 倍 → ちょうど
        //     0.13〜0.47   黄色い光（0.28秒まで強くなって、0.33秒から消えていく）
        //     0.13〜0.48   字がだんだん濃くなる
        //     0.23〜0.45   白い光が左から右へ（4コマ）
        //     5.42秒       0.05秒で消える
        private const string ScoreRecordPanel = Dir + "MiniTaiko/ScoreRecord_Panel.png";
        private const float BestX = -4f, BestY = 335f, BestShowSeconds = 5.42f, BestHideSeconds = 0.05f;
        private long bestScore = -1;
        private float bestAge = -1f;

        /// <summary>前の自己ベスト（無ければ 0 以下）。これをこえたら札を出す</summary>
        // リプレイの頭出し：途中の点の数字は出さずに、今の点にする
        public void SkipTo(long total)
        {
            shownScore = total;
            scoreText = total.ToString(CultureInfo.InvariantCulture);
            scoreBounceElapsed = ScoreBounceSeconds;
            scorePopups.Clear();
        }

        public void SetBestScore(long best) { bestScore = best; bestAge = -1f; }

        private void DrawBestUpdate()
        {
            if (bestAge < 0f || bestAge > BestShowSeconds + BestHideSeconds) return;
            float t = bestAge;
            float alpha = Math.Clamp(t / 0.12f, 0f, 1f) * Math.Clamp((BestShowSeconds + BestHideSeconds - t) / BestHideSeconds, 0f, 1f);
            float stretch = t < 0.133f ? 1.14f - 0.20f * (t / 0.133f) : 1f - 0.06f * (1f - EaseOut(Math.Clamp((t - 0.133f) / 0.087f, 0f, 1f)));
            float glow = Math.Clamp((t - 0.13f) / 0.15f, 0f, 1f) * (1f - Math.Clamp((t - 0.33f) / 0.14f, 0f, 1f));
            float letters = t < 0.13f ? 0f : 0.3f + 0.7f * Math.Clamp((t - 0.13f) / 0.35f, 0f, 1f);
            if (SkinManager.GetTexture(ScoreRecordPanel) is Texture2D tex)
            {
                const float w = 320f, h = 90f;
                Rectangle dest = new(BestX + w / 2f * (1f - stretch), BestY, w * stretch, h);
                void Row(int r, float a)
                {
                    if (a > 0f) Raylib.DrawTexturePro(tex, new Rectangle(0, r * h, w, h), dest, Vector2.Zero, 0f, Raylib.ColorAlpha(Color.White, a));
                }
                Row(0, alpha);
                if (t >= 0.23f && t < 0.45f) Row(3 + Math.Min(3, (int)((t - 0.23f) / 0.055f)), alpha);   // 字の後ろを通る
                // 光は塗らずに足す。札の外へはみ出す黄色いもやも、この光の絵に入っている。
                // ほとんどを字の後ろで光らせて、字の上には少しだけ（全部を上にかけると、字が白く飛んで読めない）
                void Glow(float share)
                {
                    if (glow <= 0f) return;
                    Raylib.BeginBlendMode(BlendMode.Additive);
                    Row(2, alpha * glow * share);
                    Raylib.EndBlendMode();
                }
                Glow(0.85f);
                Row(1, alpha * letters);
                Glow(0.15f);
                return;
            }
            // 絵が無いスキン：金色の札に字
            Rectangle plate = new(BestX + 160f - 144f * stretch, BestY + 14f, 288f * stretch, 60f);
            SmoothShapes.Rounded(plate, 1f, 12, Raylib.ColorAlpha(Color.White, alpha));
            SmoothShapes.Rounded(new Rectangle(plate.X + 3, plate.Y + 3, plate.Width - 6, plate.Height - 6), 1f, 12, Raylib.ColorAlpha(new Color(236, 190, 30, 255), alpha));
            UI.MenuDraw.Outlined("ベストスコア更新", plate, 30f, Raylib.ColorAlpha(Color.White, alpha * letters), Raylib.ColorAlpha(Color.Black, alpha * letters));
            if (glow <= 0f) return;
            Raylib.BeginBlendMode(BlendMode.Additive);
            SmoothShapes.Rounded(plate, 1f, 12, Raylib.ColorAlpha(new Color(255, 170, 0, 255), alpha * glow * 0.35f));
            Raylib.EndBlendMode();
        }

        // ===== 自己ベストをこえたあとの、スコアの数字の黄色いもやと小さい光（12/29 たけらい） =====
        //   札が消えたあとも、曲の終わりまでずっと出ている。絵は MiniTaiko/ScoreRecord_Effect.png（上がもや、下が小さい光）。
        //   本家の録画を1コマずつ測った。こえたコマを 0 秒として：
        //   もやと小さい光は数字の手前にもかかる（0 の穴や黒い縁が黄土色になる。白い字は白いまま）。数字のすきまの強い光は後ろ。
        //     0〜0.03     数字のまわりが強く光って、少しふくらむ
        //     0.01〜0.10   もやが数字のそばから左右へ伸びながら明るくなる（0.10 がいちばん明るい）
        //     0.15〜0.18   落ち着いた明るさになって、そのまま続く
        //     0.125〜      小さい光が、0.5秒ごとに同じ順番でまたたく（1つは 0.1 秒：大きくなって小さくなる）
        //     0.2〜         細い光の線が、1秒ごとに数字のそばから左右の外へ飛んでいく（1本 0.15〜0.2 秒）
        //   小さい光の場所と順番は、A-Style の ScoreRecord_StarEffect.aup2 のとおり（録画の場所とも同じだった）
        //   もやの絵には線も描き込まれていて、止まった線に見えたので、もやはコードで作ったなめらかな絵を使う（12/29 たけらい「自己べなった後もちょっと動いてる」）
        private const string ScoreRecordEffect = Dir + "MiniTaiko/ScoreRecord_Effect.png";
        private const float BestGlowX = 163.5f, BestGlowY = 311f;
        private const float BestSparkStart = 0.125f, BestSparkPeriod = 0.5f, BestSparkSeconds = 0.1f;
        private const float BestStreakStart = 0.2f, BestStreakPeriod = 1f, BestStreakSpeed = 370f, BestStreakLength = 44f;
        // 光の線：高さ(まんなかからのずれ)・飛び始める時間(秒)・濃さ・右へ飛ぶか
        private static readonly (float Y, float Start, float Strength, bool Right)[] BestStreaks =
        {
            (-8f, 0.52f, 1f, false), (-1f, 0.50f, 0.9f, false), (14f, 0.54f, 0.8f, false), (5f, 0.02f, 0.55f, false), (-11f, 0.08f, 0.45f, false),
            (-8f, 0.77f, 0.9f, true), (0f, 0.80f, 1f, true), (13f, 0.78f, 0.9f, true), (12f, 0.28f, 0.8f, true), (5f, 0.30f, 0.6f, true), (-9f, 0.04f, 0.45f, true),
        };
        private static readonly Color BestGlowColor = new(173, 127, 0, 255);
        // まんなかからのずれと、光り始める時間（60分の1秒）
        private static readonly (float X, float Y, int[] Starts)[] BestSparks =
        {
            (111.5f, -11f, new[] { 0, 6 }), (111.5f, 9f, new[] { 12, 18 }), (-96.5f, 11.5f, new[] { 4, 10 }),
            (17.5f, -12f, new[] { 0, 6, 17, 23 }), (-41f, 10f, new[] { 3, 9 }), (75f, 9f, new[] { 3, 9 }),
            (-6f, 5f, new[] { 8, 14 }), (-60.5f, -2f, new[] { 12, 18 }), (41f, 8f, new[] { 15, 21 }),
        };

        private static Color BestTint(Color tint) => new((byte)(BestGlowColor.R * tint.R / 255), (byte)(BestGlowColor.G * tint.G / 255), (byte)0, (byte)255);

        private void DrawBestScoreGlow(bool front)
        {
            if (bestAge < 0f) return;
            float t = bestAge;
            Texture2D? art = SkinManager.GetTexture(ScoreRecordEffect);
            float appear = Math.Clamp((t - 0.012f) / 0.083f, 0f, 1f);
            float flash = appear * (1f - Math.Clamp((t - 0.15f) / 0.03f, 0f, 1f));
            float spread = 0.58f + 0.42f * Math.Clamp(t / 0.1f, 0f, 1f);   // 数字のそばから外へ、同じ速さで伸びる
            // 数字のまわりは、こえた瞬間がいちばん強くて、もやが広がると弱くなる
            float near = 0.95f + 0.05f * Math.Clamp((t - 0.01f) / 0.023f, 0f, 1f);
            Raylib.BeginBlendMode(BlendMode.Additive);
            if (front)
            {
                DrawBestHaze(spread, appear * (0.30f + 0.21f * flash), Color.White);
                DrawBestStreaks(t);
                DrawBestDigitGlow(art, t, near * (0.42f - 0.20f * appear), Color.White);
                DrawBestSparks(art, t);
            }
            else
            {
                // 赤い板の上では、本家は赤より緑のほうが強く足されて、だいだい色に寄る
                DrawBestHaze(spread, appear * (0.25f + 0.29f * flash), new Color(50, 255, 0, 255));
                // 数字のすきまと左右のはしの強い光（もやと同じ高さの帯の中だけ）
                DrawBestDigitGlow(art, t, near * (0.78f - 0.40f * appear), new Color(190, 255, 0, 255));
            }
            Raylib.EndBlendMode();
        }

        private void DrawBestDigitGlow(Texture2D? art, float t, float alpha, Color tint)
        {
            float scale = Math.Min(1f, 7f / scoreText.Length), step = ScoreDigitStep * scale;
            // 小さく始まって、2コマ目でぐっとふくらんで、もやが広がると少し戻る
            float width = 43f + 18f * Math.Clamp((t - 0.01f) / 0.023f, 0f, 1f) - 5f * Math.Clamp((t - 0.05f) / 0.05f, 0f, 1f);
            for (int i = 0; i < scoreText.Length; i++)
                DrawBestSpot(art, 272f - 19.5f * scale - (scoreText.Length - 1 - i) * step, BestGlowY + 2f, width * scale, 40f, alpha, tint);
        }

        private static void DrawBestSparks(Texture2D? art, float t)
        {
            if (t < BestSparkStart) return;
            float now = (t - BestSparkStart) % BestSparkPeriod;
            foreach ((float x, float y, int[] starts) in BestSparks)
                foreach (int start in starts)
                {
                    float p = (now - start / 60f) / BestSparkSeconds;
                    if (p is <= 0f or >= 1f) continue;
                    float size = 1f - Math.Abs(p * 2f - 1f);
                    DrawBestSpot(art, BestGlowX + x, BestGlowY + y, 21f * size, 21f * size, 0.7f, Color.White);
                    SmoothShapes.Circle(new Vector2(BestGlowX + x, BestGlowY + y), 3.5f * size, new Color(70, 75, 40, 255));   // まんなかは少し明るい
                }
        }

        // もや：録画で測った明るさの形（縦と横）から作った、なめらかな絵を1枚使う
        private const int BestHazeWidth = 456, BestHazeHeight = 44;
        private static Texture2D bestHaze;

        // 左右：まんなかから 105px までは同じ明るさで、外へなめらかに薄くなる（右は、暗い板のはしから先は弱く）。上下：まんなかがいちばん明るい山の形
        private static float BestHazeShape(float x, float y)
        {
            float side = Math.Clamp((MathF.Abs(x) - 105f) / 120f, 0f, 1f), edge = Math.Clamp((MathF.Abs(y) - 2f) / 18f, 0f, 1f);
            return (1f - 0.65f * Math.Clamp((x - 138f) / 8f, 0f, 1f)) * (1f - side * side * (3f - 2f * side)) * (1f - edge * edge * (3f - 2f * edge));
        }

        private static unsafe Texture2D BestHaze()
        {
            if (bestHaze.Id != 0) return bestHaze;
            Image image = Raylib.GenImageColor(BestHazeWidth, BestHazeHeight, Color.Blank);
            Color* pixels = (Color*)image.Data;
            for (int y = 0; y < BestHazeHeight; y++)
                for (int x = 0; x < BestHazeWidth; x++)
                    pixels[y * BestHazeWidth + x] = new Color(BestGlowColor.R, BestGlowColor.G, (byte)0,
                        (byte)MathF.Round(217f * BestHazeShape(x + 0.5f - BestHazeWidth / 2f, y + 0.5f - BestHazeHeight / 2f)));
            bestHaze = Raylib.LoadTextureFromImage(image);
            Raylib.UnloadImage(image);
            Raylib.SetTextureFilter(bestHaze, TextureFilter.Bilinear);
            return bestHaze;
        }

        // 終わるときに1回呼ぶ
        public static void UnloadBestGlow()
        {
            if (bestHaze.Id != 0) Raylib.UnloadTexture(bestHaze);
            bestHaze = default;
        }

        private static void DrawBestHaze(float spread, float alpha, Color tint)
        {
            if (alpha <= 0f) return;
            float width = BestHazeWidth * spread;
            Raylib.DrawTexturePro(BestHaze(), new Rectangle(0, 0, BestHazeWidth, BestHazeHeight),
                new Rectangle(BestGlowX - width / 2f, BestGlowY + 2.5f - BestHazeHeight / 2f, width, BestHazeHeight), Vector2.Zero, 0f, Raylib.ColorAlpha(tint, alpha));
        }

        // もやの中を、外へ飛んでいく細い光の線（両はしは、すっと消える）
        private static void DrawBestStreaks(float t)
        {
            if (t < BestStreakStart) return;
            float now = (t - BestStreakStart) % BestStreakPeriod;
            foreach ((float y, float start, float strength, bool right) in BestStreaks)
            {
                float age = now - start;
                if (age < 0f) age += BestStreakPeriod;
                if (t - BestStreakStart < age) continue;   // まだ1周目で、始まっていない
                float head = 88f + age * BestStreakSpeed;   // まんなかから、線の先までの長さ（数字の下から出てくる）
                float tail = Math.Max(88f, head - BestStreakLength);
                if (tail > 165f) continue;
                // 外へ行くほど薄くする（右は板のはし、左は画面のはしの手前で消える）
                float alpha = strength * 0.30f * Math.Clamp((165f - tail) / 50f, 0f, 1f);
                head = Math.Min(head, 165f);
                if (head - tail < 2f) continue;
                Color bright = new(255, 225, 120, (int)(alpha * 255f)), clear = new(255, 225, 120, 0);
                float middle = (head - tail) / 2f;
                float x = right ? BestGlowX + tail : BestGlowX - head;
                Raylib.DrawRectangleGradientEx(new Rectangle(x, BestGlowY + y, middle, 1.5f), clear, clear, bright, bright);
                Raylib.DrawRectangleGradientEx(new Rectangle(x + middle, BestGlowY + y, middle, 1.5f), bright, bright, clear, clear);
            }
        }

        // 小さい丸い光（絵の下のほう。まんなかは x 219・y 109）
        private static void DrawBestSpot(Texture2D? art, float x, float y, float width, float height, float alpha, Color tint)
        {
            if (alpha <= 0f || width <= 0f) return;
            Rectangle area = new(x - width / 2f, y - height / 2f, width, height);
            if (art is Texture2D texture && texture.Width >= 240 && texture.Height >= 130)
            {
                Raylib.DrawTexturePro(texture, new Rectangle(198, 88, 42, 42), area, Vector2.Zero, 0f, Raylib.ColorAlpha(tint, alpha));
                return;
            }
            Color color = BestTint(tint);
            int layers = width > 40f ? 10 : 5;   // 数字のまわりは大きいので、段差が見えないように細かく重ねる
            for (int i = 0; i < layers; i++)
            {
                float inset = 0.06f + i * 0.26f / layers;
                SmoothShapes.Rounded(new Rectangle(area.X + width * inset, area.Y + height * inset, width * (1f - inset * 2f), height * (1f - inset * 2f)),
                    1f, 12, Raylib.ColorAlpha(color, alpha / layers));
            }
        }

        private static float EaseOut(float x) => 1f - (1f - x) * (1f - x);

        public void Update(float dt, long score)
        {
            if (bestAge >= 0f) bestAge += dt;
            else if (bestScore > 0 && score > bestScore) bestAge = 0f;
            elapsed = (elapsed + dt) % 60f;
            gaugeFlashElapsed = (gaugeFlashElapsed + dt) % ClearFlashPeriod;
            for (int i = 0; i < cellAge.Length; i++)
                if (cellAge[i] < NewCellEnd) cellAge[i] += dt;
            scoreBounceElapsed = Math.Min(ScoreBounceSeconds, scoreBounceElapsed + dt);
            soulFlashAge += dt;
            for (int i = scorePopups.Count - 1; i >= 0; i--)
            {
                scorePopups[i].Age += dt;
                // 左端の桁まで消え終わってから片付ける。
                float life = ScorePopupHoldSeconds + ScorePopupRiseSeconds
                    + Math.Max(0, scorePopups[i].Text.Length - 1) * ScorePopupDigitDelay;
                if (scorePopups[i].Age >= life) scorePopups.RemoveAt(i);
            }
            if (shownScore == score) return;
            shownScore = score;
            scoreText = score.ToString(CultureInfo.InvariantCulture);
            scoreBounceElapsed = 0f;
        }

        public void OnScoreAdded(long points, long total)
        {
            shownScore = total;
            scoreText = total.ToString(CultureInfo.InvariantCulture);
            scoreBounceElapsed = 0f;
            if (scorePopups.Count >= MaxScorePopups) scorePopups.RemoveAt(0);
            scorePopups.Add(new ScorePopup { Text = points.ToString(CultureInfo.InvariantCulture) });
        }

        public void OnSoulArrival() => soulFlashAge = 0f;

        // 段位のときの左のパネルの背景（A-Style の 08.DanGame。九段の動画で (0, 276)）
        private const string DanScoreBackground = "Image/08.DanGame/MiniTaiko/Background.png";
        private const string DanCourseSymbol = "Image/08.DanGame/MiniTaiko/CourseSymbol.png";
        private const string DanStopper = "Image/08.DanGame/Gauge/Condition_Stopper.png";
        // 段位専用のゲージ（A-Style）。段差が無く、上から 1P・2P・目盛り（84px ずつ）。黄色い所は別の絵で、合格ボーダーより右にだけ重ねる
        //   12/30 たけらい「100%の時の魂ゲージ黄色のところないはずなのにある」：前は、ふつうの演奏のゲージ（段差・黄色つき）を使っていた
        private const string DanBase = "Image/08.DanGame/Gauge/Gauge_Base.png";
        private const string DanBaseClear = "Image/08.DanGame/Gauge/Gauge_Base_Clear.png";
        private const string DanRainbow = "Image/08.DanGame/Gauge/Rainbow.png";

        public void DrawPanel(Course course, bool dan = false)
        {
            // 段位は段位用のパネルの絵（08.DanGame）。スコアのうしろの暗い板（Background_Score）はどちらでも上に重ねる
            //   11/7 たけらい「スコアのバックグラウンドがない」：段位用の絵には板が入っていなかった（本家の六段の動画には (0,284)〜(303,339) にある）
            if (dan) SkinManager.Draw(DanScoreBackground, 0, 276);
            SkinManager.Draw(ScoreBackground, 0, 276);
            if (!dan) DrawBestScoreGlow(front: false);
            DrawScoreNumber();
            if (!dan) DrawBestScoreGlow(front: true);
            DrawScoreAdditions();

            if (dan) DrawDanSymbol();
            else DrawCourseSymbol(course);
            // 難易度の★の数は出さない(難易度のマークだけ)
            if (!dan) DrawBestUpdate();

            // つけているオプションのバッジ(何もつけていなければ何も描かない)
            //   11/12 たけらいのスクショ：3個ずつ2段（難易度の印の右。段の間は約42px）
            OptionBadges.DrawGrid(OptionBadges.Cfg, OptionBadgeX, OptionBadgeY, OptionBadgeScale, 3, gap: 2f);
        }

        // オンライン：ほかの人のパネル（点数と難易度の印だけ）。いつもの場所から縦にずらして描く
        //   below：2人のときの下の人。点数の黒い板を上下逆にして、パネルの下のはしに付ける
        public void DrawRivalPanel(Course course, float scoreShift, float symbolShift, bool below)
        {
            if (below && SkinManager.GetTexture(ScoreBackground) is Texture2D board)
                DrawPart(board, new Rectangle(0, 0, board.Width, -board.Height), 0, 540, board.Width, board.Height);
            Rlgl.PushMatrix();
            Rlgl.Translatef(0, scoreShift, 0);
            if (!below) SkinManager.Draw(ScoreBackground, 0, 276);
            DrawScoreNumber();
            Rlgl.PopMatrix();
            Rlgl.PushMatrix();
            Rlgl.Translatef(0, symbolShift, 0);
            DrawCourseSymbol(course);
            Rlgl.PopMatrix();
        }

        // オンライン4人：ほかの人の魂ゲージ（Wii U の4人演奏のような、まっすぐな横棒）
        //   始まり・マスの幅（21px × 50）・クリアの位置・「魂」の場所は、いつものゲージと同じ。y は横棒の上のはし
        public const float StripHeight = 29f;
        public void DrawGaugeStrip(PlayStats stats, float y)
        {
            Raylib.DrawRectangleRec(new Rectangle(GaugeX, y, 1920 - GaugeX, StripHeight), Color.Black);
            float cellY = y + 3, cellHeight = StripHeight - 6;
            int filled = Math.Clamp((int)(stats.Gauge / 2), 0, Cells), border = stats.Norma / 2 - 1;
            Texture2D? light = SkinManager.GetTexture(GaugeLight);
            for (int i = 0; i < Cells; i++)
            {
                bool red = i < border;
                Rectangle area = new(GaugeX + 12 + i * CellWidth, cellY, CellWidth, cellHeight);
                if (i >= filled) Raylib.DrawRectangleRec(area, red ? new Color(74, 8, 6, 255) : new Color(92, 74, 0, 255));
                else if (stats.IsMax) Raylib.DrawRectangleRec(area, Raylib.ColorFromHSV((i * 7f + 360f - elapsed * 180f % 360f) % 360f, 0.7f, 1f));
                else if (light is Texture2D texture)
                    DrawLightCell(texture, red ? new Rectangle(0, 33, 21, 33) : new Rectangle(84, 0, 21, 66), area.X, area.Y, Color.White, CellWidth, cellHeight);
                else Raylib.DrawRectangleRec(area, red ? new Color(248, 54, 12, 255) : Color.Yellow);
                Raylib.DrawRectangleRec(new Rectangle(area.X + CellWidth - 5, cellY, 5, cellHeight), new Color(0, 0, 0, 72));   // マスの仕切り
            }
            if (SkinManager.GetTexture(ClearText) is Texture2D clear)
            {
                float height = clear.Height / 2f;
                DrawPart(clear, new Rectangle(0, stats.IsClear ? height : 0, clear.Width, height), GaugeX + 14 + border * CellWidth, y + 2, 58, 26);
            }
            // 飛んだ音符が着いた瞬間は、いつもと同じで光る絵にする
            if (SkinManager.GetTexture(SoulText) is Texture2D soul)
                DrawPart(soul, new Rectangle(0, soul.Height / 3f * (soulFlashAge < 0.16f ? 2 : 1), soul.Width, soul.Height / 3f), 1812, y, 44, 44);
        }

        private void DrawScoreNumber()
        {
            // 7桁まで元の大きさ。桁が増えても太鼓やパネルの外へはみ出さない。
            float scale = Math.Min(1f, 7f / scoreText.Length);
            float bounce = 0.15f * MathF.Sin(MathF.PI * scoreBounceElapsed / ScoreBounceSeconds);
            if (!DrawDigits(scoreText, 272, 287, scale, bounce, true))
                FontManager.DrawPlain(scoreText, Math.Max(8, 272 - scoreText.Length * 25), 292, 42, Color.White);
        }

        private void DrawCourseSymbol(Course course)
        {
            int row = (int)course.Type;
            if (row is >= 0 and < 5 && SkinManager.GetTexture(CourseSymbol) is Texture2D symbol)
            {
                float height = symbol.Height / 5f;
                DrawPart(symbol, new Rectangle(0, row * height, symbol.Width, height), 27, 351);
            }
            else FontManager.Draw(courseText, 30, 370, 22, Color.White);
        }

        // 段位道場のときの難易度マーク（赤い布の包み＋「段位道場」）
        //   10/31 の九段の動画を測った：包みは x50〜135・y355〜410、字は「段位道場」で y418〜440・まんなか x93。
        //   A-Style の画像は入れないので、形だけコードでまねる（スキンに CourseSymbol_Dan.png があればそれを使う）
        private const string DanSymbol = Dir + "MiniTaiko/CourseSymbol_Dan.png";
        private static void DrawDanSymbol()
        {
            // A-Style の 08.DanGame/MiniTaiko/CourseSymbol.png（136×136）を (27, 351)。九段の動画のコマに重ねて誤差12
            if (SkinManager.Draw(DanCourseSymbol, 27, 351) || SkinManager.Draw(DanSymbol, 27, 351)) return;

            Vector2 c = new(93f, 382f);
            Color cream = new(244, 230, 196, 255), ink = new(40, 26, 20, 255), red = new(206, 52, 28, 255);
            // うしろの四すみ（ななめに置いたクリーム色の四角）
            DrawDiamond(c, 48f, 34f, ink);
            DrawDiamond(c, 43f, 30f, cream);
            // 赤い布（両わきに白い帯と黒い点）
            Rectangle cloth = new(c.X - 32f, c.Y - 22f, 64f, 44f);
            Raylib.DrawRectangleRec(new Rectangle(cloth.X - 2f, cloth.Y - 2f, cloth.Width + 4f, cloth.Height + 4f), ink);
            Raylib.DrawRectangleRec(cloth, red);
            for (int side = 0; side < 2; side++)
            {
                float x = side == 0 ? cloth.X : cloth.X + cloth.Width - 9f;
                Raylib.DrawRectangleRec(new Rectangle(x, cloth.Y, 9f, cloth.Height), Color.RayWhite);
                for (int i = 0; i < 5; i++) SmoothShapes.Circle(new Vector2(x + 4.5f, cloth.Y + 5f + i * 8.5f), 2f, ink);
            }
            // まんなかの金の紋
            SmoothShapes.Circle(c, 9f, ink);
            SmoothShapes.Circle(c, 7f, new Color(236, 182, 60, 255));
            SmoothShapes.Circle(c, 3f, ink);
            MenuDraw.Outlined("段位道場", new Rectangle(c.X - 50f, 414f, 100f, 30f), 22f, Color.White, ink);
        }

        // ひし形（横の半分 w・縦の半分 h）。三角形は頂点の回る向きで消えることがあるので、両回りで描く
        private static void DrawDiamond(Vector2 c, float w, float h, Color color)
        {
            Vector2 top = new(c.X, c.Y - h), right = new(c.X + w, c.Y), bottom = new(c.X, c.Y + h), left = new(c.X - w, c.Y);
            SmoothShapes.Triangle(top, left, bottom, color);
            SmoothShapes.Triangle(top, bottom, left, color);
            SmoothShapes.Triangle(top, bottom, right, color);
            SmoothShapes.Triangle(top, right, bottom, color);
        }

        private static bool DrawDigits(string text, float x, float y, float scale, float bounce, bool alignRight)
        {
            if (SkinManager.GetTexture(ScoreNumber) is not Texture2D texture) return false;
            float width = texture.Width / 10f, height = texture.Height / 3f;
            float step = ScoreDigitStep * scale;
            // 下端を固定して縦だけ伸ばす。加点直後から約150msで元の高さに戻る。
            float drawHeight = height * scale * (1f + bounce);
            float drawY = y + height * scale - drawHeight;
            if (alignRight) x -= (text.Length - 1) * step + width * scale;
            for (int i = 0; i < text.Length; i++)
            {
                int digit = text[i] - '0';
                if (digit is < 0 or > 9) continue;
                Raylib.DrawTexturePro(texture, new Rectangle(digit * width, 0, width, height),
                    new Rectangle(x + i * step, drawY, width * scale, drawHeight), Vector2.Zero, 0f, Color.White);
            }
            return true;
        }

        private void DrawScoreAdditions()
        {
            Texture2D? numberTexture = SkinManager.GetTexture(ScoreNumber);
            float width = numberTexture is Texture2D digits ? digits.Width / 10f : 20f;
            float height = numberTexture is Texture2D image ? image.Height / 3f : 32f;
            float spacing = numberTexture.HasValue ? ScoreDigitStep : 20f;
            foreach (ScorePopup popup in scorePopups)
            {
                // 合計点と同じ右端にそろえる。出てくるときだけ右からすべり込む
                float slide = Math.Clamp(popup.Age / ScorePopupSlideSeconds, 0f, 1f);
                float slideEase = 1f - (1f - slide) * (1f - slide); // 最後はゆっくり止まる
                float offsetX = ScorePopupSlidePixels * (1f - slideEase);
                float lift = ScorePopupLiftPixels * Math.Clamp((popup.Age - ScorePopupLiftStart) / ScorePopupLiftSeconds, 0f, 1f);
                float x = 272 - (popup.Text.Length - 1) * spacing - width + offsetX;
                for (int i = 0; i < popup.Text.Length; i++)
                {
                    int digit = popup.Text[i] - '0';
                    if (digit is < 0 or > 9) continue;
                    int place = popup.Text.Length - 1 - i; // 0が一の位
                    float riseAge = popup.Age - ScorePopupHoldSeconds - place * ScorePopupDigitDelay;
                    float progress = Math.Clamp(riseAge / ScorePopupRiseSeconds, 0f, 1f);
                    if (progress >= 1f) continue;
                    float y = 235 - lift - ScorePopupRisePixels * progress;
                    float alpha = (1f - progress) * slide; // 出てくるときはだんだん濃く
                    if (numberTexture is Texture2D texture)
                    {
                        Raylib.DrawTexturePro(texture, new Rectangle(digit * width, height, width, height),
                            new Rectangle(x + i * spacing, y, width, height), Vector2.Zero, 0f,
                            Raylib.ColorAlpha(Color.White, alpha));
                    }
                    else FontManager.DrawPlain(ScoreDigitText[digit], (int)(x + i * spacing), (int)y, 32,
                        Raylib.ColorAlpha(Color.Orange, alpha));
                }
            }
        }

        /// <summary>段位の合格ボーダーの x。「99%以上」の矢印と目印をここに合わせる
        ///   12/30 本家のスクショ（九段・100%以上）で、目印と矢印のまん中は x1773.5（前は 7.5px 左だった）</summary>
        public static float NormaBorderX(int norma) => GaugeX + 12 + (norma / 2 - 1) * CellWidth + 7.5f;

        // result：リザルトの小さいゲージ。満タンでないときは「魂」を灰色（Soul_Text.png の1段目）にする
        //   11/13 たけらい「リザルトの魂ゲージ」：TaikøNauts の録画（2026-11-11 23-46-22.mp4 90秒）で、
        //   リザルトの満タンでない魂は灰色だった（演奏画面は満タンでなくても白）
        //   showValue：false ならゲージの中身を出さない（枠だけ。リザルトで、中身が出る前）
        //   allowRainbow：false なら満タンでも虹にしない（リザルトで、中身が出た直後の 0.25秒）
        //   below：オンラインで2人のときの下の人（2P）。水色のゲージを上下逆にして、レーン（540〜804）の下に付ける。字は逆にしない
        public void DrawGauge(PlayStats stats, bool dan = false, bool result = false, bool showValue = true, bool allowRainbow = true, bool below = false)
        {
            bool isMax = showValue && stats.IsMax, isClear = showValue && stats.IsClear;
            if (SkinManager.GetTexture(GaugeBase) is not Texture2D frame
                || SkinManager.GetTexture(GaugeLight) is not Texture2D light)
            {
                Rlgl.PushMatrix();
                if (below) Rlgl.Translatef(0, 804 - 230, 0);
                DrawFallbackGauge(stats);
                Rlgl.PopMatrix();
                return;
            }
            if (below)
            {
                // 上下逆に描くと面が裏向きになるので、その間だけ裏の面も描く
                Rlgl.DrawRenderBatchActive();
                Rlgl.DisableBackfaceCulling();
                Rlgl.PushMatrix();
                Rlgl.Translatef(0, BelowFlip, 0);
                Rlgl.Scalef(1, -1, 1);
            }
            int side = below ? 3 : 0;   // Gauge_Base の4〜6段目が2P（水色）

            int row = stats.Norma <= 60 ? 2 : stats.Norma <= 70 ? 1 : 0;
            int templateNorma = row == 2 ? 60 : row == 1 ? 70 : 80;
            int borderCell = stats.Norma / 2 - 1;
            int templateBorder = templateNorma / 2 - 1;
            float templateStep = 12 + templateBorder * CellWidth;
            float stepX = 12 + borderCell * CellWidth;

            Texture2D? flat = dan && !below ? SkinManager.GetTexture(DanBase) : null;   // 段位専用のゲージ
            if (flat is Texture2D danFrame)
            {
                DrawPart(danFrame, new Rectangle(0, 0, danFrame.Width, 84), GaugeX, GaugeY);
                float clearX = 12 + (borderCell + 1) * CellWidth;
                if (clearX < 1057 && SkinManager.GetTexture(DanBaseClear) is Texture2D danClear)
                    DrawPart(danClear, new Rectangle(clearX - 13, 0, 1057 - clearX, danClear.Height), GaugeX + clearX, GaugeY + 45);
            }
            else
            {
            // ★11以上の追加ノルマにも合わせて、背景の段差を移す。
            DrawPart(frame, new Rectangle(0, (row + side) * 84, templateStep, 84), GaugeX, GaugeY, stepX, 84);
            DrawPart(frame, new Rectangle(templateStep, (row + side) * 84, 1062 - templateStep, 84),
                GaugeX + stepX, GaugeY, 1062 - stepX, 84);
            DrawPart(frame, new Rectangle(1062, (row + side) * 84, 133, 84), GaugeX + 1062, GaugeY);
            }

            string rainbowFile = flat != null ? DanRainbow : Rainbow;
            bool rainbow = allowRainbow && isMax && SkinManager.GetTexture(rainbowFile) is Texture2D;
            int filled = showValue ? Math.Clamp((int)(stats.Gauge / 2), 0, Cells) : 0;

            // 増えたマスを覚える（オレンジに光らせる）。減ったときは数だけ合わせる
            for (int i = lastFilled; i < filled; i++) cellAge[i] = 0f;
            lastFilled = filled;
            // クリアした瞬間から 0.5秒ごとに点滅を数える
            if (isClear && !wasClear) gaugeFlashElapsed = 0f;
            wasClear = isClear;
            if (rainbow && SkinManager.GetTexture(rainbowFile) is Texture2D rainbowTexture)
            {
                // 24枚は80/70/60%の3組×8コマ。組をまたぐと段差まで移動してしまう。
                // TaikøNauts は色がなめらかに流れていたので、今のコマに次のコマを少しずつ重ねてつなぐ
                float height = rainbowTexture.Height / (flat != null ? 8f : 24f);   // 段位は8枚だけ
                float framePosition = elapsed / RainbowFrameSeconds;
                int current = (int)framePosition % 8;
                int next = (current + 1) % 8;
                float blend = framePosition - MathF.Floor(framePosition); // 次のコマの濃さ 0〜1
                int group = flat != null ? 0 : row * 8;
                DrawRainbowFrame(rainbowTexture, group + current, height, Color.White);
                DrawRainbowFrame(rainbowTexture, group + next, height, Raylib.ColorAlpha(Color.White, blend));

                void DrawRainbowFrame(Texture2D texture, int frameIndex, float frameHeight, Color tint)
                {
                    // 11/25 リザルト(0.7倍)だと虹が TaikøNauts より 1px 下に出て、上の黒い縁が 1px 太く見えた → リザルトだけ 1px(縮小前で 1.4px)上げる
                    float rainbowY = GaugeY + 6 - (result ? 1.4f : 0f);
                    // 24枚が縦にすき間なく並んでいるので、縮めて描くと、となりのコマの黒いふちが上に薄い線で出ていた（12/28 たけらい「魂ゲージの上に黒線ある」）
                    //   → 上下を半ドットずつ内側から切り取る（場所も同じだけ内側へ。絵はずれない）
                    const float inset = 0.5f;
                    float sourceY = frameIndex * frameHeight + inset;
                    rainbowY += inset;
                    frameHeight -= inset * 2;
                    if (flat != null || stats.Norma == templateNorma)
                        DrawPart(texture, new Rectangle(0, sourceY, texture.Width, frameHeight),
                            GaugeX + 6, rainbowY, tint: tint);
                    else
                    {
                        // ★11以上でも背景・目盛りと同じ場所に段差を置く。
                        float sourceStep = templateStep - 6, targetStep = stepX - 6;
                        DrawPart(texture, new Rectangle(0, sourceY, sourceStep, frameHeight),
                            GaugeX + 6, rainbowY, targetStep, frameHeight, tint);
                        DrawPart(texture, new Rectangle(sourceStep, sourceY, texture.Width - sourceStep, frameHeight),
                            GaugeX + 6 + targetStep, rainbowY, texture.Width - targetStep, frameHeight, tint);
                    }
                }
            }
            else
            {
                // クリア後は赤い区間全体が黄色く光る（上の①）
                float phase = gaugeFlashElapsed;
                float flash = !isClear || phase <= ClearFlashRiseAt ? 0f
                    : phase < ClearFlashPeakAt ? (phase - ClearFlashRiseAt) / (ClearFlashPeakAt - ClearFlashRiseAt)
                    : (ClearFlashPeriod - phase) / (ClearFlashPeriod - ClearFlashPeakAt);
                flash = Math.Clamp(flash, 0f, 1f);
                Texture2D? mask = PrepareCellMask(light);
                for (int i = 0; i < filled; i++)
                {
                    Rectangle source;
                    float y;
                    if (flat != null)
                    {
                        bool passed = i > borderCell;   // 合格ボーダーより右のマスは黄色
                        DrawLightCell(light, new Rectangle(passed ? 42 : 0, 33, 21, 33), GaugeX + 12 + i * CellWidth, GaugeY + 45, Color.White);
                        if (passed) continue;
                        if (flash > 0f)
                            DrawLightCell(light, new Rectangle(42, 33, 21, 33), GaugeX + 12 + i * CellWidth, GaugeY + 45, Raylib.ColorAlpha(Color.White, flash));
                        float fresh = NewCellGlow(cellAge[i]);
                        if (fresh > 0f && mask is Texture2D danShape)
                            DrawPart(danShape, new Rectangle(0, 0, danShape.Width, danShape.Height), GaugeX + 12 + i * CellWidth, GaugeY + 45,
                                CellWidth, 33f, Raylib.ColorAlpha(NewCellColor, fresh * NewCellPeakAlpha));
                        continue;
                    }
                    if (i < borderCell) { source = new Rectangle(below ? 21 : 0, 33, 21, 33); y = GaugeY + 45; }
                    else
                    {
                        int column = i == borderCell ? 3 : i == Cells - 1 ? 5 : 4;
                        source = new Rectangle(column * 21, 0, 21, 66);
                        y = GaugeY + 12;
                    }
                    DrawLightCell(light, source, GaugeX + 12 + i * CellWidth, y, Color.White);
                    if (i < borderCell && flash > 0f)
                        DrawLightCell(light, new Rectangle(42, 33, 21, 33), GaugeX + 12 + i * CellWidth, y,
                            Raylib.ColorAlpha(Color.White, flash));
                    // 増えたばかりの赤いマスはオレンジに（上の②。黄色いマスは光らない）
                    float glow = NewCellGlow(cellAge[i]);
                    if (!below && i < borderCell && glow > 0f && mask is Texture2D cellShape)
                        DrawPart(cellShape, new Rectangle(0, 0, cellShape.Width, cellShape.Height), GaugeX + 12 + i * CellWidth, y,
                            CellWidth, 33f, Raylib.ColorAlpha(NewCellColor, glow * NewCellPeakAlpha));
                }
            }

            // 虹にも目盛りは重なる。黒線が強すぎないように約28%で合成する。
            Color markTint = Raylib.ColorAlpha(Color.White, GaugeMarkAlpha);
            Texture2D marks = PrepareCrispMarks(frame) ?? frame;
            float markTop = marks.Id == frame.Id ? MarkRowTop : 0f;
            if (flat is Texture2D danMarks)
                DrawPart(danMarks, new Rectangle(0, 168, danMarks.Width, 84), GaugeX, GaugeY, tint: markTint);
            else if (stats.Norma == templateNorma)
                DrawPart(marks, new Rectangle(0, markTop + row * 84, frame.Width, 84), GaugeX, GaugeY, tint: markTint);
            else
            {
                DrawPart(marks, new Rectangle(0, markTop, 12, 84), GaugeX, GaugeY, tint: markTint);
                for (int i = 0; i < Cells; i++)
                {
                    int sourceCell = i < borderCell ? 0 : i == borderCell ? 39 : i == 49 ? 49 : 40;
                    DrawPart(marks, new Rectangle(12 + sourceCell * CellWidth, markTop, CellWidth, 84),
                        GaugeX + 12 + i * CellWidth, GaugeY, tint: markTint);
                }
                DrawPart(marks, new Rectangle(1062, markTop, 133, 84), GaugeX + 1062, GaugeY, tint: markTint);
            }

            if (below)
            {
                Rlgl.PopMatrix();
                Rlgl.DrawRenderBatchActive();
                Rlgl.EnableBackfaceCulling();
            }
            if (dan)
            {
                // 段位：「クリア」の字は出さず、合格ボーダーに白い縦の目印（本家・八段のスクショで x≈1750・y235〜290）
                float mx = NormaBorderX(stats.Norma);
                // A-Style の目印（Condition_Stopper.png 43×70。絵のまんなかは x21）。無ければ白い棒を描く
                if (!SkinManager.Draw(DanStopper, mx - 21f, GaugeY + 26f))
                {
                    SmoothShapes.Rounded(new Rectangle(mx - 7f, GaugeY + 29f, 14f, 59f), 0.5f, 6, new Color(20, 20, 24, 255));
                    SmoothShapes.Rounded(new Rectangle(mx - 4f, GaugeY + 32f, 8f, 53f), 0.5f, 6, Color.White);
                }
            }
            else if (SkinManager.GetTexture(ClearText) is Texture2D clear)
            {
                float height = clear.Height / 2f;
                DrawPart(clear, new Rectangle(0, isClear ? height : 0, clear.Width, height),
                    GaugeX + stepX - 7, below ? BelowFlip - GaugeY - 9 - height : GaugeY + 9);
            }

            if (isMax && SkinManager.GetTexture(SoulAnime) is Texture2D soul)
            {
                float width = soul.Width / 8f;
                int frameIndex = (int)(elapsed / 0.05f) % 8;
                DrawPart(soul, new Rectangle(frameIndex * width, 0, width, soul.Height),
                    1764, below ? BelowFlip - 89 - soul.Height : 89, width, soul.Height);
            }
            if (SkinManager.GetTexture(SoulText) is Texture2D text)
            {
                float height = text.Height / 3f, soulY = below ? BelowFlip - 204 - 84 : 204;
                int soulRow = result && !isMax || flat != null && !isClear ? 0 : 1;   // 0 = 灰色、1 = 白。段位は合格ボーダーに届くまで灰色
                DrawPart(text, new Rectangle(0, soulRow * height, text.Width, height), 1792, soulY);
                // 満タンで常時発光させず、飛んだ音符が到着したときだけ光を重ねる。
                if (soulFlashAge < 0.16f)
                    DrawPart(text, new Rectangle(0, 2 * height, text.Width, height), 1792, soulY,
                        tint: Raylib.ColorAlpha(Color.White, 1f - soulFlashAge / 0.16f));
            }
            else FontManager.DrawPlain("SOUL", 1805, 232, 28, Color.White);
        }

        private static float[] CreateCellAges()
        {
            float[] ages = new float[Cells];
            Array.Fill(ages, NewCellEnd);
            return ages;
        }

        // 増えてからの秒 → オレンジの強さ（0〜1）。0.05秒で1、0.12秒まで1、0.48秒で0
        private static float NewCellGlow(float age)
        {
            if (age >= NewCellEnd) return 0f;
            if (age < NewCellRise) return 0.3f + 0.7f * age / NewCellRise;   // 増えた最初のコマですでに3割くらい光っていた
            if (age < NewCellHold) return 1f;
            return 1f - (age - NewCellHold) / (NewCellEnd - NewCellHold);
        }

        // 赤いマス（Gauge_Light の (0,33) 21×33）の形を白くした絵を作る。
        //   明るい本体ほどこく、暗い区切りはうすくする（ゲーセンでも区切りはほとんど光らなかった）
        private static Texture2D? PrepareCellMask(Texture2D light)
        {
            if (cellMaskSource == (light.Id, SkinManager.Generation)) return cellMask.Id != 0 ? cellMask : null;
            if (cellMask.Id != 0) Raylib.UnloadTexture(cellMask);
            cellMask = default;
            cellMaskSource = (light.Id, SkinManager.Generation);
            if (light.Width < 21 || light.Height < 66) return null;
            Image image = Screen.ReadTexture(light);
            Raylib.ImageFormat(ref image, PixelFormat.UncompressedR8G8B8A8);
            Raylib.ImageCrop(ref image, new Rectangle(0, 33, 21, 33));
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                {
                    Color c = Raylib.GetImageColor(image, x, y);
                    float body = Math.Clamp((c.R - 120f) / 100f, 0f, 1f);
                    Raylib.ImageDrawPixel(ref image, x, y, new Color((byte)255, (byte)255, (byte)255, (byte)(c.A * body)));
                }
            cellMask = Raylib.LoadTextureFromImage(image);
            Raylib.UnloadImage(image);
            return cellMask.Id != 0 ? cellMask : null;
        }

        // 目盛りの3段（Gauge_Base の y504〜755）を切り出し、αを0か255にそろえる（色は元のまま）
        private static Texture2D? PrepareCrispMarks(Texture2D frame)
        {
            if (crispMarksSource == (frame.Id, SkinManager.Generation)) return crispMarks.Id != 0 ? crispMarks : null;
            if (crispMarks.Id != 0) Raylib.UnloadTexture(crispMarks);
            crispMarks = default;
            crispMarksSource = (frame.Id, SkinManager.Generation);
            if (frame.Height < MarkRowTop + 3 * 84) return null;
            Image image = Screen.ReadTexture(frame);
            Raylib.ImageFormat(ref image, PixelFormat.UncompressedR8G8B8A8);
            Raylib.ImageCrop(ref image, new Rectangle(0, MarkRowTop, frame.Width, 3 * 84));
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                {
                    Color c = Raylib.GetImageColor(image, x, y);
                    if (c.A == 0 || c.A == 255) continue;
                    Raylib.ImageDrawPixel(ref image, x, y, new Color(c.R, c.G, c.B, c.A >= 128 ? (byte)255 : (byte)0));
                }
            crispMarks = Raylib.LoadTextureFromImage(image);
            Raylib.UnloadImage(image);
            if (crispMarks.Id != 0) Raylib.SetTextureFilter(crispMarks, TextureFilter.Bilinear);
            return crispMarks.Id != 0 ? crispMarks : null;
        }

        // Gauge_Light の source の部分を、切り出した絵で描く（切り出せなければ元の絵から）
        private static void DrawLightCell(Texture2D light, Rectangle source, float x, float y, Color tint,
            float? width = null, float? height = null)
        {
            if (lightCellsSource != (light.Id, SkinManager.Generation))
            {
                foreach (Texture2D old in lightCells.Values) Raylib.UnloadTexture(old);
                lightCells.Clear();
                lightCellsSource = (light.Id, SkinManager.Generation);
            }
            var key = ((int)source.X, (int)source.Y, (int)source.Width, (int)source.Height);
            if (!lightCells.TryGetValue(key, out Texture2D cell))
            {
                cell = default;
                if (source.X >= 0 && source.Y >= 0 && source.X + source.Width <= light.Width && source.Y + source.Height <= light.Height)
                {
                    Image image = Screen.ReadTexture(light);
                    Raylib.ImageFormat(ref image, PixelFormat.UncompressedR8G8B8A8);
                    Raylib.ImageCrop(ref image, source);
                    cell = Raylib.LoadTextureFromImage(image);
                    Raylib.UnloadImage(image);
                    if (cell.Id != 0)
                    {
                        Raylib.SetTextureFilter(cell, TextureFilter.Bilinear);
                        Raylib.SetTextureWrap(cell, TextureWrap.Clamp);
                    }
                }
                lightCells[key] = cell;   // 作れなかったときも覚えて、毎フレーム作り直さない
            }
            if (cell.Id != 0) DrawPart(cell, new Rectangle(0, 0, cell.Width, cell.Height), x, y, width ?? source.Width, height ?? source.Height, tint);
            else DrawPart(light, source, x, y, width, height, tint);
        }

        private static void DrawFallbackGauge(PlayStats stats)
        {
            Raylib.DrawRectangle((int)GaugeX, 230, 1062, 50, Color.Black);
            Raylib.DrawRectangle((int)GaugeX + 6, 236, 1050, 38, new Color(75, 20, 20, 255));
            Raylib.DrawRectangle((int)GaugeX + 6, 236, (int)(1050 * stats.Gauge / 100), 38,
                stats.IsClear ? Color.Gold : Color.Red);
            int border = (int)(GaugeX + 6 + 1050 * stats.Norma / 100);
            Raylib.DrawRectangle(border, 230, 3, 50, Color.White);
            FontManager.DrawPlain(stats.IsClear ? "CLEAR" : "SOUL", 1800, 238, 28, Color.White);
        }

        private static void DrawPart(Texture2D texture, Rectangle source, float x, float y,
            float? width = null, float? height = null, Color? tint = null)
        {
            Raylib.DrawTexturePro(texture, source,
                new Rectangle(x, y, width ?? source.Width, height ?? source.Height), Vector2.Zero, 0f, tint ?? Color.White);
        }
    }
}