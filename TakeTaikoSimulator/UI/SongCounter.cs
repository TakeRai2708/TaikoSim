using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Scenes;
using static TakeTaikoSimulator.UI.MenuDraw;

namespace TakeTaikoSimulator.UI
{
    // 「N曲目 / 3曲」の札と、演奏画面のジャンルの札
    //
    //   11/13 たけらい「演奏画面の曲数のカウント、ジャンル表示を実装してほしい。リザルトは曲数のカウントだけ。選曲も曲数のカウントだけ」
    //   TaikøNauts の録画（2026-11-11 23-42-45.mp4・23-46-22.mp4）で測った：
    //     ・選曲・リザルト：99.Common/SongCountSystem/Plate.png（284×77。「曲目」「曲」の字が入っている）
    //         左上 選曲 (1609,232。12/23 に本家の録画と重ねて 3px 左へ)・リザルト (1631,2)。大きい数字 Number_Large.png（36×37 が10個）は 札の左上から (+48,+19)、
    //         小さい数字 Number_Small.png（26×27 が10個）は (+188,+29)。2けた以上は右はしをそろえて左へのばす
    //     ・演奏画面：曲名の下 (1584,99) に 04.EnsoGame/Genre/Song.png（「1曲目 | 3曲」）と Genre/Bar.png（ジャンル名）を
    //         約2秒ずつ交互に出す（曲数が先）。字は 曲数・ジャンルとも 白に黒いふち
    //   「何曲目」は、エントリーしてから始めた曲の数（LocalSession.SongsPlayed）。1プレイは TaikøNauts と同じ 3曲 として、
    //   4曲目からはまた「1曲目」から数える（TakeTaikoSimulator はフリープレイなので、終わりにはしない）
    public static class SongCounter
    {
        public const int SongsPerPlay = 3;
        private const string CountFolder = "Image/99.Common/SongCountSystem/";
        private const string GenreFolder = "Image/04.EnsoGame/Genre/";
        private const float PillSeconds = 2f, PillFade = 0.2f;
        public const float SongSelectX = 1609f, SongSelectY = 232f, ResultX = 1631f, ResultY = 2f;
        public const float PlayX = 1586f, PlayY = 100f;   // 12/23 本家の録画（05-01-24）と並べると、札が 2px 左・1px 上だった

        /// <summary>今の「何曲目」（1〜3）。started = すでに始めた曲の数（選曲では次の曲 = +1 したもの）</summary>
        public static int Number(int started) => ((Math.Max(1, started) - 1) % SongsPerPlay) + 1;

        /// <summary>選曲・リザルトの札。number は 1〜3</summary>
        public static void DrawPlate(float x, float y, int number, float alpha = 1f)
        {
            Color white = Fade(Color.White, alpha);
            if (SkinManager.GetTexture(CountFolder + "Plate.png") is Texture2D plate)
            {
                Raylib.DrawTextureV(plate, new System.Numerics.Vector2(x, y), white);
                DrawDigits(CountFolder + "Number_Large.png", 36, 37, number.ToString(), x + 48f + 36f, y + 19f, white);
                DrawDigits(CountFolder + "Number_Small.png", 26, 27, SongsPerPlay.ToString(), x + 188f + 26f, y + 29f, white);
                return;
            }
            // 絵が無いスキン：同じ形をプログラムで描く（白い左・薄紫の右）
            //   11/15 たけらい「シンプルスキンの曲数、大きい気がする。文字の大きさはいい」：箱を 258×52 → 214×44（右はしはそのまま）
            //   12/25 たけらい「曲数の最大のほうがちょっと小さくない」：「3曲」の字を 24 → 30（「N曲目」・演奏画面と同じで、左右をそろえる）
            Rectangle all = new(x + 56f, y + 14f, 214f, 44f);
            SmoothShapes.Rounded(new Rectangle(all.X, all.Y + 3f, all.Width, all.Height), 1f, 16, Fade(new Color(0, 0, 0, 60), alpha));
            SmoothShapes.Rounded(all, 1f, 16, Fade(new Color(186, 190, 226, 255), alpha));
            SmoothShapes.Rounded(new Rectangle(all.X, all.Y, all.Width * 0.6f, all.Height), 1f, 16, white);
            Outlined($"{number}曲目", new Rectangle(all.X, all.Y, all.Width * 0.6f, all.Height), 30f, white, Fade(Color.Black, alpha));
            Outlined($"{SongsPerPlay}曲", new Rectangle(all.X + all.Width * 0.6f, all.Y, all.Width * 0.4f, all.Height), 30f, white, Fade(Color.Black, alpha));
        }

        // 数字を、右はし right にそろえて描く
        private static void DrawDigits(string image, float w, float h, string text, float right, float y, Color tint)
        {
            if (SkinManager.GetTexture(image) is not Texture2D tex) return;
            for (int i = 0; i < text.Length; i++)
            {
                int d = text[i] - '0';
                float x = right - (text.Length - i) * w;
                Raylib.DrawTexturePro(tex, new Rectangle(d * w, 0, w, h), new Rectangle(x, y, w, h), System.Numerics.Vector2.Zero, 0f, tint);
            }
        }

        /// <summary>演奏画面：曲数とジャンルを交互に。clock は演奏画面に入ってからの秒。total は右の「○曲」（段位は課題曲の数）</summary>
        //   11/14 たけらい：曲数とジャンルの字は細かい字のフォント（曲名のほうが太い字）。ジャンルの札は、そのジャンルの色
        //   録画（09-41-48 の1秒）：アニメの札はべたぬりのピンク (253,146,223) に、白い字と黒い縁
        //   スキンの Genre/Bar.png は1枚だけ（どのジャンルでも同じ）なので、白い札にジャンルの色をかけて描いている（推測）
        public static void DrawPlay(int number, string genre, Color genreColor, float clock, int total = SongsPerPlay)
        {
            float countAlpha = 1f;
            if (genre.Length > 0)
            {
                float t = clock % (PillSeconds * 2f);
                countAlpha = t < PillSeconds
                    ? Math.Clamp((PillSeconds - t) / PillFade, 0f, 1f)
                    : 1f - Math.Clamp((PillSeconds * 2f - t) / PillFade, 0f, 1f);
            }
            Rectangle area = new(PlayX, PlayY, 296f, 40f);
            if (countAlpha > 0f)
            {
                Color a = Fade(Color.White, countAlpha);
                if (!MenuSkin.Whole(GenreFolder + "Song.png", area, a))
                {
                    SmoothShapes.Rounded(area, 1f, 12, Fade(new Color(200, 228, 246, 255), countAlpha));
                    SmoothShapes.Rounded(new Rectangle(area.X, area.Y, 160f, area.Height), 1f, 12, a);
                }
                // 12/23 たけらい「曲数は黒ふちに白文字だったよ」：本家の録画（05-01-24）で確認。白い字・黒いふち 3px
                //   ふち込みの場所：「4」1637〜1658・「曲目」1665〜1709 ／「4」1787〜1808・「曲」1815〜1839、高さ 107〜132
                //   （前は TaikøNauts に合わせて、黒い字・ふちなしだった）
                Color ink = Fade(Color.Black, countAlpha);
                void Word(string text, float center, float size) =>
                    OutlinedDetail(text, new Rectangle(center - 60f, PlayY, 120f, 40f), size, a, ink, 3f);
                if (PlateHasText())
                {
                    PlateText($"{number}", 1647.5f, a, ink);
                    PlateText($"{total}", 1797.5f, a, ink);
                }
                else if (FontManager.HasSkinDetail)
                {
                    Word($"{number}", 1647.5f, 22f);
                    Word("曲目", 1687.5f, 22f);
                    Word($"{total}", 1797.5f, 22f);
                    Word("曲", 1827f, 22f);
                }
                else
                {
                    // 細かい字のフォントが無いとき：ふつうの字に白・黒ふちだと細くて読みにくいので、曲名の太い字で書く
                    PlateText($"{number}", 1647.5f, a, ink);
                    PlateText("曲目", 1687.5f, a, ink);
                    PlateText($"{total}", 1797.5f, a, ink);
                    PlateText("曲", 1827f, a, ink);
                }
            }
            if (genre.Length > 0 && countAlpha < 1f)
            {
                float g = 1f - countAlpha;
                if (!MenuSkin.Whole(GenreFolder + "Bar.png", area, Fade(genreColor, g)))
                    SmoothShapes.Rounded(area, 1f, 12, Fade(genreColor, g));
                // 11/14 TaikøNauts のスクショ：ジャンル名は白い字の高さ 17px・縁 4px（ナムコオリジナルの札はべたぬり (254,112,39)）
                OutlinedDetail(genre, new Rectangle(area.X + 10f, area.Y, area.Width - 20f, area.Height), FontManager.HasSkinDetail ? 21f : 27f, Fade(Color.White, g), Fade(Color.Black, g), 4f);
            }
        }

        // 札の絵 Song.png に「曲目」「曲」の字が入っているか
        //   12/23 たけらい「右上の曲数がおかしいことになってる」：A-Style には、字が入っている版（白い字・黒いふち。x 79〜123 と 229〜252）と、
        //   無地の版がある。字が入っている版に「曲目」を重ねて描いて、二重になっていた
        private static bool plateHasText;
        private static int plateGeneration = -1;

        private static bool PlateHasText()
        {
            if (plateGeneration == SkinManager.Generation) return plateHasText;
            plateGeneration = SkinManager.Generation;
            plateHasText = false;
            string file = Path.Combine(SkinManager.CurrentPath ?? "", GenreFolder, "Song.png");
            if (SkinManager.CurrentPath == null || !File.Exists(file)) return false;
            Image image = Raylib.LoadImage(file);
            // 「曲目」のあたりの真ん中の行に、濃い点（字のふち）があるか
            for (int x = image.Width / 4; x < image.Width * 45 / 100 && !plateHasText; x++)
            {
                Color c = Raylib.GetImageColor(image, x, image.Height / 2);
                plateHasText = c.A > 128 && c.R < 80 && c.G < 80 && c.B < 80;
            }
            if (image.Width > 0) Raylib.UnloadImage(image);
            return plateHasText;
        }

        // 札の字を1つずつ、真ん中をそろえて書く。本家の「4」と同じ、ふち込みの高さ 25px（107〜132）・白い字・黒いふち 3px
        //   細かい字のフォントが無いときは、ふつうの字だと細すぎるので、曲名の太い字で書く
        private static void PlateText(string text, float center, Color fill, Color ink)
        {
            const float Height = 19f, Outline = 3f;
            bool detail = FontManager.HasSkinDetail;
            Rectangle Ink(string s, float size) => detail ? FontManager.MeasureDetailInk(s, size) : FontManager.MeasureSkinMainInk(s, size);
            float fontSize = 24f * Height / Math.Max(1f, Ink("4", 24f).Height);
            Rectangle box = Ink(text, fontSize);
            float x = center - box.X - box.Width / 2f, y = PlayY + 19.5f - box.Y - box.Height / 2f;
            float thick = Math.Min(Outline, DynamicFont.MaxOutline(fontSize));
            if (detail) FontManager.DrawDetailOutlined(text, x, y, fontSize, fill, ink, thick);
            else FontManager.DrawSkinMainOutlined(text, x, y, fontSize, fill, ink, thick);
        }

        /// <summary>譜面のファイルから、ジャンル名（カテゴリの Genre、無ければカテゴリの名前）を探す</summary>
        public static string GenreOf(string tjaPath) => GenreInfo(tjaPath).Name;

        // ジャンルの札の色
        //   11/19 たけらい「ジャンルの色違う。box.def の色になってる」：TaikøNauts は選曲の板の絵(02.SongSelect/Bar/番号.png)の色に近い。
        //   録画の札の色と板の絵のまん中の色を比べると、札のほうが約1.04倍明るかった
        //   (アニメ：板 (243,143,214) → 札 (253,146,223)／ボーカロイド：板 (210,212,226) → 札 (219,218,233))。
        //   板の絵が無いスキン・番号が決まらないジャンルは、今までどおり box.def の色
        private static readonly Dictionary<int, Color?> barColors = new();
        private static int barColorGeneration = -1;
        private const float PillBrighten = 1.04f;

        private static Color GenreColor(SongCategory category)
        {
            int type = SongSelectScene.CategoryBarType(category);
            if (type < 0 || SkinManager.CurrentPath == null) return category.Color;
            if (barColorGeneration != SkinManager.Generation) { barColors.Clear(); barColorGeneration = SkinManager.Generation; }
            if (!barColors.TryGetValue(type, out Color? color))
            {
                color = null;
                string file = Path.Combine(SkinManager.CurrentPath, "Image", "02.SongSelect", "Bar", $"{type}.png");
                if (File.Exists(file))
                {
                    Image image = Raylib.LoadImage(file);
                    if (image.Width > 0)
                    {
                        Color c = Raylib.GetImageColor(image, image.Width / 2, image.Height / 2);
                        byte B(byte v) => (byte)Math.Min(255f, v * PillBrighten);
                        color = new Color(B(c.R), B(c.G), B(c.B), (byte)255);
                    }
                    Raylib.UnloadImage(image);
                }
                barColors[type] = color;
            }
            return color ?? category.Color;
        }

        /// <summary>段位の課題曲のジャンル名と色。曲の一覧にあればそのカテゴリ、無ければ dan.json のジャンル名と同じカテゴリの色</summary>
        //   12/6 たけらい「段位の専用以外は演奏と同じやつ使ってほしい」：段位でも、ふつうの演奏画面と同じ札で出す
        public static (string Name, Color Color) GenreInfo(string tjaPath, string fallbackGenre)
        {
            (string name, Color color) = GenreInfo(tjaPath);
            if (name.Length > 0 || string.IsNullOrWhiteSpace(fallbackGenre)) return (name, color);
            foreach (SongCategory category in SongList.Categories)
                if (category.Genre == fallbackGenre || category.Title == fallbackGenre)
                    return (fallbackGenre, GenreColor(category));
            return (fallbackGenre, SongList.GenreColor(fallbackGenre));
        }

        /// <summary>ジャンル名と、そのジャンルの色（選曲の板の絵の色）</summary>
        public static (string Name, Color Color) GenreInfo(string tjaPath)
        {
            if (Video.VideoWorker.Active) return Video.VideoWorker.Genre;   // 裏で動画を作る方は、曲の一覧を読まない
            foreach (SongCategory category in SongList.Categories)
                foreach (SongEntry song in category.Songs)
                    if (string.Equals(song.TjaPath, tjaPath, StringComparison.OrdinalIgnoreCase))
                        return GenreInfo(category);
            return ("", Color.White);
        }

        /// <summary>カテゴリのジャンル名と色。ジャンルの無い曲の集まりなら、名前は空</summary>
        public static (string Name, Color Color) GenreInfo(SongCategory category) =>
            category.IsLoose || category.Title == SongList.OthersTitle ? ("", Color.White)
                : (string.IsNullOrWhiteSpace(category.Genre) ? category.Title : category.Genre, GenreColor(category));
    }
}
