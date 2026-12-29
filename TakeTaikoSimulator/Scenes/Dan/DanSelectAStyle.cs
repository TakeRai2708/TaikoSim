using System.Globalization;
using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;
using static TakeTaikoSimulator.UI.MenuDraw;

namespace TakeTaikoSimulator.Scenes
{
    // 段位選択画面を A-Style の画像（Image/06.DanSelect/）で描く。
    //   画像の置き場所は、10/31 の動画（2026-10-31_01-44-20.mp4 の34秒＝初段・50秒＝確認ポップアップ）のコマに
    //   画像を重ね合わせて、一番ずれの小さい場所を探した値（OpenCV の matchTemplate。誤差は1〜15くらい）。
    //   画像が無いスキンでは false を返すので、DanSelectScene が今までどおりコードで描く。
    internal static class DanSelectAStyle
    {
        private const string Dir = "Image/06.DanSelect/";
        private const string MiniPlate = Dir + "MiniPlate.png";          // 段位の札 80×168 が6色（級・初〜五段・六〜十段・玄人〜超人・達人・外伝）
        private const string PlateEffect = Dir + "Plate_Effect.png";     // 選んでいる札にかぶせる白い縁（中は29%の白）
        private const string PlateArrow = Dir + "Plate_Arrow.png";       // 選んでいる札の左右の青い矢印（右は左右反転）
        private const string Stamp = Dir + "Stamp.png";                  // 合格した札に乗せる「合格」 90×76 が6つ
        private const string Panel = Dir + "Panel.png";                  // クリーム色の大パネル（合格条件のタブと枠も入っている。右下に影）
        private const string PanelSide = Dir + "Panel_Side.png";         // パネルの左右の模様 40×806 が6色（札と同じ並び）
        private const string SongBar = Dir + "SongBar.png";              // 課題曲の帯 1380×110 が3つ（1st/2nd/3rd の玉入り）
        private const string CourseSymbol = Dir + "Song_CourseSymbol.png"; // 難易度のマーク 78×52 が5つ（かんたん〜裏おに）
        private const string ConditionBar = Dir + "Condition_Bar.png";   // 条件の箱（上にラベルのタブ）
        private const string ConditionContent = Dir + "Condition_Content.png"; // 箱の中身：50px ずつ「コイン／1st／2nd／3rd／白いバー」
        private const string GaugeBar = Dir + "GaugeCondition_Bar.png";  // 魂ゲージの箱
        private const string ConfirmBase = Dir + "Challenge_Check/Panel_Base.png";   // 確認の青い箱（質問の文字も入っている）
        private const string ConfirmButtons = Dir + "Challenge_Check/Panel.png";     // スパナ・挑戦する・挑戦しない
        private const string ConfirmCursor = Dir + "Challenge_Check/Select_Effect.png"; // 350×150 が7つ（大：黄・光・白・白塗り／小：黄・光・白）

        // ===== 測った場所 =====
        private const float TileLeft = 190f - 8f, TileStep = 68f, TileTop = 26f, TileWidth = 80f, TileHeight = 168f;
        private const float SelectedDrop = 22f;                          // 選んでいる札は22px 下がる
        private static readonly Vector2 PanelAt = new(344f, 190f);
        private static readonly Vector2 SongBarAt = new(412f, 231f);
        private const float SongStep = 110f;
        private const float SideLeftX = 364f, SideRightX = 1800f, SideY = 215f;
        private const float CondBarX = 751f, CondBarY = 608f, CondStep = 132f;
        private const float ContentX = 768f, ContentY = 654f;            // コインの行（箱1つめ）
        private const float ContentBarX = 773f, ContentBarY = 690f;      // 白いバーの行（箱1つめ）
        private const float ColumnStep = 326f;                           // 曲ごと条件の列の間隔
        private static readonly Vector2 GaugeBoxAt = new(434f, 611f);
        private static readonly Vector2 ConfirmAt = new(276f, 296f);
        // カーソルの枠のまんなか：スパナ・挑戦する・挑戦しない
        //   11/8 たけらい「カーソルがずれてる」：前の値は右に4px・下に2px ずれていた。
        //   10/31 の動画の黄色い枠（挑戦する：x698〜1012・y526〜633、スパナ：x554〜673・y521〜638）と
        //   Select_Effect.png の中の枠の場所（大：x17〜332・y21〜128、小：x115〜232・y16〜133）から出しなおした
        private static readonly Vector2[] ButtonCenters = { new(615f, 580f), new(855.5f, 580f), new(1193.5f, 580f) };

        private static readonly Color Ink = new(24, 18, 16, 255);
        private static readonly string[] SlotNames =
        {
            "五級", "四級", "三級", "二級", "一級", "初段", "二段", "三段", "四段", "五段",
            "六段", "七段", "八段", "九段", "十段", "玄人", "名人", "超人", "達人", "外伝",
        };
        public const int SlotCount = 20;

        /// <summary>
        /// 札に書く名前。枠の場所（danIndex）で決まった名前を使う。
        ///   11/7 たけらい：2026段位道場の玄人・名人の札に「2026段位道場…」と出ていた（dan.json の名前をそのまま縦書きにしていた）。
        ///   枠の外（自分で作った段位など）は dan.json の名前
        /// </summary>
        public static string SlotName(int danIndex, string fallback) =>
            danIndex is >= 0 and < SlotCount ? SlotNames[danIndex] : fallback;

        public static bool Available => MenuSkin.Has(MiniPlate, Panel, SongBar);

        // 札の色（MiniPlate・Panel_Side のコマ）：級＝0・初〜五段＝1・六〜十段＝2・玄人〜超人＝3・達人＝4・外伝＝5
        //   本家の動画では達人だけ金色だった
        public static int ColorCell(int danIndex) => danIndex switch
        {
            <= 4 => 0,
            <= 9 => 1,
            <= 14 => 2,
            <= 17 => 3,
            18 => 4,
            _ => 5,
        };

        // ===== 段位の札 =====

        /// <summary>
        /// 20枠の札。無い段位の枠も名前を出して、色を半分の明るさにする（本家：五級〜一級・玄人〜外伝がそうなっていた。色はちょうど×0.5）
        /// </summary>
        public static void DrawTiles(List<DanCourse> courses, int cursor, float clock)
        {
            for (int slot = 0; slot < SlotCount; slot++)
            {
                int index = courses.FindIndex(c => c.DanIndex == slot);
                if (index == cursor) continue;
                DanCourse? course = index >= 0 ? courses[index] : null;
                bool usable = course != null && course.Playable && (SceneManager.IsOnline || DanUnlock.IsUnlocked(course, out _));
                DrawTile(slot, SlotNames[slot], TileTop, usable, false, clock);
                if (course != null) DrawStamp(course, slot, TileTop);
            }

            if (cursor >= 0 && cursor < courses.Count && courses[cursor].DanIndex is >= 0 and < SlotCount)
            {
                DanCourse course = courses[cursor];
                bool usable = course.Playable && (SceneManager.IsOnline || DanUnlock.IsUnlocked(course, out _));
                DrawTile(course.DanIndex, SlotNames[course.DanIndex], TileTop + SelectedDrop, usable, true, clock);
                DrawStamp(course, course.DanIndex, TileTop + SelectedDrop);
                DrawArrows(course.DanIndex, clock);
            }
        }

        private static void DrawTile(int slot, string name, float top, bool usable, bool selected, float clock)
        {
            float x = TileLeft + slot * TileStep;
            Rectangle dest = new(x, top, TileWidth, TileHeight);
            Color tint = usable ? Color.White : new Color(128, 128, 128, 255);
            MenuSkin.Part(MiniPlate, new Rectangle(ColorCell(slot) * TileWidth, 0, TileWidth, TileHeight), dest, tint);
            if (selected)
            {
                // 白い縁（中は29%の白）。推測なんだけど、本家は少し明るさが行き来していたので、ゆっくり点滅させる
                float pulse = 0.75f + 0.25f * MathF.Sin(clock * MathF.PI * 2f / 1.2f);
                MenuSkin.Whole(PlateEffect, dest, MenuSkin.White(pulse));
            }

            // 段位の名前を縦に（本家：黒い字・1文字の高さ34〜35px・1文字めのまんなかが札の上から88.5px、40.5px ずつ下へ）
            //   11/8 たけらい「文字が下すぎ」：前は 100px・37px ずつ・36px で、11px 下・少し小さかった（10/31 の動画の四段〜八段で測りなおし）
            //   3文字以上（自分で作った段位など）は、2文字のときと同じ場所をまんなかにして、つめて並べる
            const float TwoCenter = 88.5f + 40.5f / 2f;
            float size = name.Length <= 2 ? 39f : Math.Max(20f, 80f / name.Length);
            float step = name.Length <= 2 ? 40.5f : size * 1.02f;
            float first = top + TwoCenter - (name.Length - 1) * step / 2f;
            Color ink = Color.Black;   // 使えない段位の札も、字はまっ黒（12/30 の本家の録画）
            for (int i = 0; i < name.Length; i++)
                Centered(name[i].ToString(CultureInfo.InvariantCulture),
                    new Rectangle(x, first + i * step - size / 2f - 2f, TileWidth, size + 4f), size, ink);
        }

        // 合格した段位の札に「合格」（Stamp.png の6つ。推測なんだけど、2つずつ「赤／金」で、
        //   左から「クリア・フルコンボ・全良」の順。本家のニジイロの段位選択のスクショでは札の上の方に乗っていた）
        private static void DrawStamp(DanCourse course, int slot, float top)
        {
            DanClearRecord record = SongHistory.GetDanRecord(SongHistory.KeyFor(course.JsonPath));
            if (record.Combo < SongClearType.Cleared) return;
            int cell = ((int)record.Combo - 1) * 2 + (record.Gold ? 1 : 0);
            float cx = TileLeft + slot * TileStep + TileWidth / 2f;
            MenuSkin.Part(Stamp, new Rectangle(cell * 90f, 0, 90f, 76f), new Rectangle(cx - 45f, top + 4f, 90f, 76f), Color.White);
        }

        // 選んでいる札の左右の矢印
        //   11/8 測りなおし（10/31 の動画の 33.4〜34.3 秒を画像と重ね合わせ）：
        //     ・画像の左はしは、札のまんなかから左へ81px・右へ22px（前は 85px・29px で、少し外に開きすぎていた）。上は +48px
        //     ・明るさは「パッと 100% → 1秒かけて 0% へ」をくり返す（前は 45〜60% でゆらしていたので、うすすぎた）
        //     ・カーソルを動かすと、100% からやりなおし
        private const float ArrowCycle = 1f;
        private static int arrowSlot = -1;
        private static float arrowStart;

        private static void DrawArrows(int slot, float clock)
        {
            if (slot != arrowSlot || clock < arrowStart) { arrowSlot = slot; arrowStart = clock; }
            float cx = TileLeft + slot * TileStep + TileWidth / 2f;
            float y = TileTop + SelectedDrop + 48f;
            float phase = (clock - arrowStart) / ArrowCycle;
            float alpha = 1f - (phase - MathF.Floor(phase));
            MenuSkin.Whole(PlateArrow, new Rectangle(cx - 81f, y, 56f, 72f), MenuSkin.White(alpha));
            MenuSkin.Part(PlateArrow, new Rectangle(0, 0, -56f, 72f), new Rectangle(cx + 22f, y, 56f, 72f), MenuSkin.White(alpha));
        }

        // ===== パネル =====

        /// <param name="bestAlpha">「自己ベスト」の濃さ（段位を選んだあと、じわっと出る）</param>
        public static void DrawPanel(DanCourse course, float bestAlpha)
        {
            MenuSkin.Whole(Panel, new Rectangle(PanelAt.X, PanelAt.Y, 1522f, 858f), Color.White);
            // 左右の模様は段位の色（初段なら青緑）
            int cell = ColorCell(course.DanIndex);
            Rectangle side = new(cell * 40f, 0, 40f, 806f);
            MenuSkin.Part(PanelSide, side, new Rectangle(SideLeftX, SideY, 40f, 806f), Color.White);
            MenuSkin.Part(PanelSide, new Rectangle(side.X, 0, -40f, 806f), new Rectangle(SideRightX, SideY, 40f, 806f), Color.White);

            DrawSongs(course);
            DrawConditions(course, bestAlpha);
        }

        // 課題曲の帯：玉（1st/2nd/3rd）と白い札と札の ★ は画像に入っている。札に難易度のマークとレベルの数字、右に曲名
        //   本家：マークは (529, 245)、★は (567, 309) がまんなかの黒い字、曲名は x635 から・まんなか y283 の白い字に黒い縁
        private const float SongTitleSize = 39f, SongTitleOutline = 5.5f, LevelSize = 23f, TightKana = 3.4f, TightLatin = 1.8f;   // 12/30 の本家の録画で測った
        private static void DrawSongs(DanCourse course)
        {
            for (int i = 0; i < course.Songs.Count && i < 3; i++)
            {
                DanSong song = course.Songs[i];
                float dy = i * SongStep;
                MenuSkin.Part(SongBar, new Rectangle(0, i * SongStep, 1380f, SongStep),
                    new Rectangle(SongBarAt.X, SongBarAt.Y + dy, 1380f, SongStep), Color.White);

                int symbol = Math.Clamp((int)song.Course, 0, 4);
                MenuSkin.Part(CourseSymbol, new Rectangle(symbol * 78f, 0, 78f, 52f), new Rectangle(535f, 249.5f + dy, 66f, 44f), Color.White);
                // 12/21 たけらい「★重なってる…スキンで描画あるときはそっち優先して」：A-Style の SongBar.png には札の ★ が入っている
                //   （帯の中で x130〜153・y65〜88 → 画面 x542〜565・y296〜319）。うちは数字だけを ★ の右（札の右はし x616 まで）に出す
                // 縁の無い黒い字（12/30 の本家の録画。前は大きい字に白い縁で、右に 8px ずれていた）
                string level = $"{song.Level}";
                Rectangle digit = FontManager.MeasureSkinMainInk(level, LevelSize);
                FontManager.DrawSkinMain(level, 583f - digit.X - digit.Width / 2f, 308.5f + dy - digit.Y - digit.Height / 2f, LevelSize, Color.Black);

                string name = song.IsHidden ? "???" : song.Title.Length > 0 ? song.Title : song.RelativePath;
                float size = SongTitleSize;
                float maxWidth = 1760f - 638f;
                float width = TightWidth(name, size);
                if (width > maxWidth && width > 0) size *= maxWidth / width;
                Rectangle ink = FontManager.MeasureSkinMainInk("国", size);   // 曲名で高さが変わらないように、漢字1文字のまん中でそろえる
                DrawTight(name, 638f - FontManager.MeasureSkinMainInk(name, size).X, 282.5f + dy - ink.Y - ink.Height / 2f, size, Color.White, Ink, SongTitleOutline);
            }
        }

        // 字の間をつめて書く（本家の曲名は、大きさ 39px で かな・漢字は1文字ごとに約 3.4px、英数字は約 1.8px せまい）
        //   となりの字の縁が、前の字の白い所にかぶらないように、先に縁だけ全部描く
        private static float TightWidth(string text, float size) =>
            Measure(text, size).X - Tight(text, StringInfo.ParseCombiningCharacters(text) is { Length: > 0 } at ? at[^1] : 0, size);

        // text の先頭から end 文字目までで、つめる長さ
        private static float Tight(string text, int end, float size)
        {
            float sum = 0f;
            foreach (int i in StringInfo.ParseCombiningCharacters(text))
                if (i < end) sum += text[i] < 0x80 ? TightLatin : TightKana;
            return sum * size / SongTitleSize;
        }

        private static void DrawTight(string text, float x, float y, float size, Color fill, Color outline, float thickness)
        {
            int[] at = StringInfo.ParseCombiningCharacters(text);
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < at.Length; i++)
                {
                    string letter = text[at[i]..(i + 1 < at.Length ? at[i + 1] : text.Length)];
                    float left = x + Measure(text[..at[i]], size).X - Tight(text, at[i], size);
                    if (pass == 0) FontManager.DrawSkinMainOutlined(letter, left, y, size, outline, outline, thickness);
                    else FontManager.DrawSkinMain(letter, left, y, size, fill);
                }
        }

        // 合格条件：左に魂ゲージの箱、右に条件の箱を上から132px ずつ
        //   本家の段位選択では金の数は出していない（赤のボーダーだけ）
        private static void DrawConditions(DanCourse course, float bestAlpha)
        {
            var best = SongHistory.GetDanBest(SongHistory.KeyFor(course.JsonPath));
            void Best(string key, float labelX, float right, float middle, string unit = "")
            {
                if (best != null && best.TryGetValue(key, out long value)) DrawBest($"{value}{unit}", labelX, right, middle, bestAlpha);
            }
            // 魂ゲージ
            MenuSkin.Whole(GaugeBar, new Rectangle(GaugeBoxAt.X, GaugeBoxAt.Y, 333f, 184f), Color.White);
            DanPanelAStyle.Heading("魂ゲージ", new Rectangle(464f, 617.5f, 266f, 36f), 22f);
            MenuSkin.Part(ConditionContent, new Rectangle(0, 0, 333f, 50f), new Rectangle(439f, 667f, 333f, 50f), Color.White);
            MenuSkin.Part(ConditionContent, new Rectangle(0, 200f, 333f, 50f), new Rectangle(433f, 721f, 313f, 50f), Color.White);
            if (course.Gauge.Red > 0)
                NeedRight($"{course.Gauge.Red} %以上", 735f, 693f, 36f);
            Best(DanPlay.BestGauge, 457f, 735f, 746.5f, " %");

            for (int i = 0; i < course.Exams.Count && i < 3; i++)
            {
                DanExam exam = course.Exams[i];
                float dy = i * CondStep;
                MenuSkin.Whole(ConditionBar, new Rectangle(CondBarX, CondBarY + dy, 1033f, 150f), Color.White);
                DanPanelAStyle.Heading(DanPanelAStyle.Label(exam.Type), new Rectangle(782.5f, 617.5f + dy, 282f, 36f), 22f);

                string range = exam.IsLess ? "未満" : "以上";
                if (!exam.PerSong)
                {
                    MenuSkin.Part(ConditionContent, new Rectangle(0, 0, 333f, 50f), new Rectangle(ContentX, ContentY + dy, 333f, 50f), Color.White);
                    MenuSkin.Part(ConditionContent, new Rectangle(0, 200f, 333f, 50f), new Rectangle(ContentBarX, ContentBarY + dy, 333f, 50f), Color.White);
                    NeedRight($"{exam.For(0).Red} {range}", 1085f, 678f + dy, 30f);
                    Best(DanPlay.BestKey(exam, 0), 794f, 1087f, 715f + dy);
                    continue;
                }

                // 曲ごと条件：1st/2nd/3rd の列を331px ずつ
                int count = Math.Min(exam.Thresholds.Length, 3);
                for (int s = 0; s < count; s++)
                {
                    float dx = s * ColumnStep;
                    MenuSkin.Part(ConditionContent, new Rectangle(0, 50f * (1 + s), 333f, 50f),
                        new Rectangle(ContentX + dx, ContentY + dy, 333f, 50f), Color.White);
                    MenuSkin.Part(ConditionContent, new Rectangle(0, 200f, 333f, 50f),
                        new Rectangle(ContentBarX + dx, ContentBarY + dy, 333f, 50f), Color.White);
                    NeedRight($"{exam.Thresholds[s].Red} {range}", 1085f + dx, 678f + dy, 30f);
                    Best(DanPlay.BestKey(exam, s), 794f + dx, 1087f + dx, 715f + dy);
                }
            }
        }

        // 「814 以上」：右はしをそろえた、白い字に黒い縁（12/26 たけらい「文字の色と輪郭の色逆」）
        private static void NeedRight(string text, float right, float centerY, float size)
        {
            float w = Measure(text, size).X;
            using OutlineRatioScope outline = UseOutlineRatio(DanPanelAStyle.HeadingOutline / size);
            OutlinedAt(text, right - w, centerY + 3f - size * 0.62f, size, Color.White, Ink);
        }

        // 白いバーの中の「自己ベスト　57」。縁の無い黒い字（12/30 の本家の録画 2026-12-30 01-10-31.mkv で測った）
        //   labelX・right は字の見えている左はし・右はし、middle は上下のまん中
        private const float BestLabelSize = 15.6f, BestValueSize = 27f;
        private static void DrawBest(string value, float labelX, float right, float middle, float alpha)
        {
            if (alpha <= 0f) return;
            Color ink = Fade(Color.Black, alpha);
            Rectangle label = FontManager.MeasureSkinMainInk("自己ベスト", BestLabelSize), number = FontManager.MeasureSkinMainInk(value, BestValueSize);
            FontManager.DrawSkinMain("自己ベスト", labelX - label.X, middle - label.Y - label.Height / 2f, BestLabelSize, ink);
            FontManager.DrawSkinMain(value, right - number.X - number.Width, middle - number.Y - number.Height / 2f, BestValueSize, ink);
        }

        // ===== 確認ポップアップ =====
        //   本家（動画 45.9〜46.8秒）：0.2秒で暗く → 青い箱が 0.75倍から0.13秒で大きくなって出る → 0.2秒あとにボタンがじわっと出る
        public const float ConfirmBoxIn = 0.13f, ConfirmButtonsAt = 0.2f, ConfirmButtonsFade = 0.13f;

        public static bool ConfirmAvailable => MenuSkin.Has(ConfirmBase, ConfirmButtons);

        /// <summary>choice：0＝スパナ（演奏オプション）・1＝挑戦する・2＝挑戦しない</summary>
        public static void DrawConfirm(float age, int choice, float clock)
        {
            float dim = Math.Clamp(age / 0.2f, 0f, 1f);
            Raylib.DrawRectangle(0, 0, 1920, 1080, new Color(0, 0, 0, (int)(120 * dim)));

            float t = Math.Clamp(age / ConfirmBoxIn, 0f, 1f);
            float scale = 0.75f + 0.25f * EaseOut(t);
            Rectangle full = new(ConfirmAt.X, ConfirmAt.Y, 1368f, 488f);
            Vector2 center = new(full.X + full.Width / 2f, full.Y + full.Height / 2f);
            Rectangle box = new(center.X - full.Width * scale / 2f, center.Y - full.Height * scale / 2f, full.Width * scale, full.Height * scale);
            MenuSkin.Whole(ConfirmBase, box, MenuSkin.White(t));

            float b = Math.Clamp((age - ConfirmButtonsAt) / ConfirmButtonsFade, 0f, 1f);
            if (b <= 0f) return;
            MenuSkin.Whole(ConfirmButtons, full, MenuSkin.White(b));

            // カーソルの枠：黄色い枠＋光（光はゆっくり点滅）。スパナは小さい枠
            bool small = choice == 0;
            Vector2 at = ButtonCenters[Math.Clamp(choice, 0, 2)];
            int frameCell = small ? 4 : 0, glowCell = small ? 5 : 1;
            Rectangle dest = new(at.X - 175f, at.Y - 75f, 350f, 150f);
            float glow = MenuDraw.CursorPulse; // ほかのカーソルと同じ 1.2秒の点滅（11/19 の録画で測った）
            MenuSkin.Part(ConfirmCursor, new Rectangle(0, glowCell * 150f, 350f, 150f), dest, MenuSkin.White(b * glow));
            MenuSkin.Part(ConfirmCursor, new Rectangle(0, frameCell * 150f, 350f, 150f), dest, MenuSkin.White(b));
        }

        /// <summary>クリックされたボタン（無ければ -1）</summary>
        public static int ButtonAt(Vector2 mouse)
        {
            for (int i = 0; i < ButtonCenters.Length; i++)
            {
                float halfWidth = i == 0 ? 50f : 151f;
                if (Math.Abs(mouse.X - ButtonCenters[i].X) <= halfWidth && Math.Abs(mouse.Y - ButtonCenters[i].Y) <= 50f) return i;
            }
            return -1;
        }
    }
}
