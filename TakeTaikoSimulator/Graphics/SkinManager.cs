using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Raylib_cs;
using TakeTaikoSimulator.Diagnostics;
using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Graphics
{
    // スキンの画像を読み込んで管理する係
    // 使い方: SkinManager.Draw("Image/04.EnsoGame/Notes/Normal/0/0.png", x, y);
    public static class SkinManager
    {
        // 読み込んだ画像(読めなかったものは null で覚えておいて、何度も読みに行かないようにする)
        private static readonly Dictionary<string, Texture2D?> textures = new();
        // 枠の内側に収めた先端の光。0:赤、3:段差、4:黄、5:右端。
        private static readonly Texture2D?[] gaugeGlowCells = new Texture2D?[6];
        // 魂の輪から切り出した丸。スキン適用時に一度だけ用意し、演奏中は使い回す。
        private static Texture2D? soulExplosionDot;
        public static int SoulExplosionDotCount { get; private set; } = 12;
        public static float SoulExplosionRadius { get; private set; }
        private static Shader rollHeatShader;
        private static int rollHeatLocation = -1;
        private const string RollHeatFragment = """
            #version 330
            in vec2 fragTexCoord;
            in vec4 fragColor;
            uniform sampler2D texture0;
            uniform vec4 colDiffuse;
            uniform float heat;
            out vec4 finalColor;
            void main()
            {
                vec4 pixel = texture(texture0, fragTexCoord);
                float yellow = smoothstep(0.08, 0.35, min(pixel.r, pixel.g) - pixel.b);
                vec3 red = vec3(pixel.r, pixel.g * (1.0 - heat), pixel.b * (1.0 - heat));
                pixel.rgb = mix(pixel.rgb, red, yellow);
                finalColor = pixel * colDiffuse * fragColor;
            }
            """;

        // 今の演奏画面で使う画像を、表示する前にまとめて読む。
        // ゴーゴーや大音符など、曲の途中で初めて出る画像もここに入れておく。
        // 演奏用の画像を増やしたときは、この一覧にも追加する。
        // 使っていない背景や別スキンの画像、曲の音源までは読み込まない。
        private static readonly string[] PlayTexturePaths =
        {
            // ドン・カッ・大音符・連打・風船
            "Image/04.EnsoGame/Notes/Normal/0/0.png",
            "Image/04.EnsoGame/Notes/Normal/0/1.png",
            "Image/04.EnsoGame/Notes/Normal/0/2.png",
            "Image/04.EnsoGame/Notes/Normal/0/3.png",
            "Image/04.EnsoGame/Notes/Normal/0/4.png",
            "Image/04.EnsoGame/Notes/Normal/0/5.png",
            "Image/04.EnsoGame/Notes/Normal/0/6.png",
            "Image/04.EnsoGame/Notes/Normal/0/7.png",
            "Image/04.EnsoGame/Notes/Normal/0/8.png",
            "Image/04.EnsoGame/Notes/Normal/0/9.png",
            "Image/04.EnsoGame/Notes/Normal/0/10.png",

            // 通常の顔つき画像。無いスキンでは上の0番へフォールバックする。
            "Image/04.EnsoGame/Notes/Normal/1/0.png",
            "Image/04.EnsoGame/Notes/Normal/1/1.png",
            "Image/04.EnsoGame/Notes/Normal/1/2.png",
            "Image/04.EnsoGame/Notes/Normal/1/3.png",
            "Image/04.EnsoGame/Notes/Normal/1/4.png",
            "Image/04.EnsoGame/Notes/Normal/1/5.png",
            "Image/04.EnsoGame/Notes/Normal/1/6.png",
            "Image/04.EnsoGame/Notes/Normal/1/7.png",
            "Image/04.EnsoGame/Notes/Normal/1/8.png",
            "Image/04.EnsoGame/Notes/Normal/1/9.png",
            "Image/04.EnsoGame/Notes/Normal/1/10.png",
            "Image/04.EnsoGame/Notes/JudgementFrame.png",

            // レーン・左パネル・音符の下の文字・判定文字
            "Image/04.EnsoGame/Lane/Background_1P.png",
            "Image/04.EnsoGame/MiniTaiko/Background_1P.png",
            "Image/04.EnsoGame/SENotes.png",
            "Image/04.EnsoGame/SENotes_Rolling.png",
            "Image/04.EnsoGame/Judge.png",

            // 連打と風船の表示
            "Image/04.EnsoGame/Popup/Roll_Base.png",
            "Image/04.EnsoGame/Popup/Roll_Number.png",
            "Image/04.EnsoGame/Popup/Roll_Text.png",
            "Image/04.EnsoGame/Popup/Balloon_Base.png",
            "Image/04.EnsoGame/Popup/Balloon_Number.png",
            "Image/04.EnsoGame/Popup/Balloon_Anime.png",

            // 打鍵・判定・ミニ太鼓・コンボ・ゴーゴーの演出
            "Image/04.EnsoGame/Lane/Red.png",
            "Image/04.EnsoGame/Lane/Blue.png",
            "Image/04.EnsoGame/Lane/Yellow.png",
            "Image/04.EnsoGame/Lane/GoGo.png",

            // 譜面分岐のレーンの色(玄人・達人)
            "Image/04.EnsoGame/Lane/Branch_Expert.png",
            "Image/04.EnsoGame/Lane/Branch_Master.png",
            "Image/04.EnsoGame/Effects/Hit_Explosion.png",
            "Image/04.EnsoGame/Effects/Hit_Explosion_Big.png",
            "Image/04.EnsoGame/Effects/Hit_Effects.png",
            "Image/04.EnsoGame/Effects/GoGoSplash.png",
            "Image/04.EnsoGame/Effects/Soul_Explosion.png",
            "Image/04.EnsoGame/Effects/Note_Flush.png",
            "Image/04.EnsoGame/Effects/FireWorks.png",
            "Image/04.EnsoGame/MiniTaiko/MiniTaiko.png",
            "Image/04.EnsoGame/MiniTaiko/Combo_Number.png",
            "Image/04.EnsoGame/MiniTaiko/Combo_MiniText.png",
            "Image/04.EnsoGame/MiniTaiko/Effect.png",
            "Image/04.EnsoGame/Lane/GoGoSoul.png",

            // 得点・難易度・魂ゲージ(満タンになったときの虹と魂も先に読む)
            "Image/04.EnsoGame/MiniTaiko/Background_Score.png",
            "Image/04.EnsoGame/MiniTaiko/Score.png",
            "Image/04.EnsoGame/MiniTaiko/CourseSymbol.png",
            "Image/04.EnsoGame/Gauge/Gauge_Base.png",
            "Image/04.EnsoGame/Gauge/Gauge_Light.png",
            "Image/04.EnsoGame/Gauge/Gauge_Light_Glow.png",
            "Image/04.EnsoGame/Gauge/Gauge_Clear_Text.png",
            "Image/04.EnsoGame/Gauge/Rainbow.png",
            "Image/04.EnsoGame/Gauge/Soul_Anime.png",
            "Image/04.EnsoGame/Gauge/Soul_Text.png",

            // 分岐の文字・レベルアップの吹き出し・判定の数の板
            "Image/04.EnsoGame/Lane/Branch_Normal_Text.png",
            "Image/04.EnsoGame/Lane/Branch_Expert_Text.png",
            "Image/04.EnsoGame/Lane/Branch_Master_Text.png",
            "Image/04.EnsoGame/MiniTaiko/Branch_Popup.png",
            "Image/04.EnsoGame/Scoreboard/Base.png",
            "Image/04.EnsoGame/Scoreboard/Number.png",

            // スコアランク(演奏中に出る 粋・雅・極)
            "Image/04.EnsoGame/ScoreRankSymbol.png",

            // 演奏後の演出(クリア失敗・クリア成功・フルコンボ・ドンダフルコンボ)
            "Image/04.EnsoGame/End/Text.png",
            "Image/04.EnsoGame/End/Chara.png",
            "Image/04.EnsoGame/End/Fan.png",
            "Image/04.EnsoGame/End/FullCombo_Text.png",
            "Image/04.EnsoGame/End/DondaFullCombo_Text.png",
            "Image/04.EnsoGame/End/DondaFullCombo_Background.png",
            "Image/04.EnsoGame/End/Confetti.png",
            "Image/04.EnsoGame/End/Star.png",
        };

        // 真っ白にした画像(形はそのまま。白く光らせる演出に使う)。スキンの画像と一緒に片付ける
        private static readonly Dictionary<string, Texture2D?> whiteTextures = new();

        // 演奏中に白い画像を作ると一瞬止まるので、スキンを読むときに作っておく
        private static readonly string[] PlayWhiteTexturePaths =
        {
            "Image/04.EnsoGame/End/Chara.png",
            "Image/04.EnsoGame/End/Text.png",
        };

        // 今使っているスキンのフォルダ(スキンが無ければ null)
        public static string? CurrentPath { get; private set; }

        // 今使っているスキンのフォルダ名
        public static string CurrentName => CurrentPath != null ? Path.GetFileName(CurrentPath) : "なし";

        // どのスキンに合わせた調整（風船の位置・ミニ太鼓の光・足りない音）を使うか。
        //   T-Style は A-Style の文字を TakeTaiko にしたもの（12/29 たけらい）なので、A-Style と同じにする
        //   T-StyleLite のように最後が Lite のものは、絵を軽くしただけ（tools/skin-lite）なので、元のスキンと同じにする
        public static string StyleName
        {
            get
            {
                string name = CurrentName.EndsWith("Lite", StringComparison.Ordinal) ? CurrentName[..^4] : CurrentName;
                return name == "T-Style" ? "A-Style" : name;
            }
        }

        // スキンの SkinConfig.json に書いてある情報
        public static string DisplayName { get; private set; } = "";
        public static string Version { get; private set; } = "";
        public static string Description { get; private set; } = "";
        // SkinConfig.json で指定したフォント(スキンのフォルダからの場所。書いてなければ null)
        //   11/11 たけらい「コンフィグ作ってそこで指定にしよう」
        //   mainFont：曲名・ネームプレートなどの太い字(無ければ今までどおり Font/default.ttf か .otf)
        //   systemFont：設定画面・説明などのふつうの字(無ければ今までどおり Assets/Fonts のフォント)
        // メニューの BGM のくり返し方（Audio/MenuBgm.cs）。TaikøNauts の SkinConfig.json と同じ名前のキーを読む
        //   entryBGMIntroTimeMs・songSelectBGMIntroTimeMs：イントロの長さ（ミリ秒）。2周目からは、ここに戻ってくり返す
        //   playerCustomizeBGMIntroTimeMs・playerCustomizeBGMLoopEndMs：着せ替えの曲（12/22）
        //   entryBGMLoopEndMs・songSelectBGMLoopEndMs：くり返しの終わり（TakeTaikoSimulator だけのキー。無ければ曲の終わり）
        public static double EntryBgmIntroMs { get; private set; }
        public static double SongSelectBgmIntroMs { get; private set; }
        public static double EntryBgmLoopEndMs { get; private set; }
        public static double SongSelectBgmLoopEndMs { get; private set; }
        public static double CustomizeBgmIntroMs { get; private set; }
        public static double CustomizeBgmLoopEndMs { get; private set; }
        public static string? MainFontFile { get; private set; }
        // 細かい字のフォント（TaikøNauts と同じキー detailFontPath）
        public static string? DetailFontFile { get; private set; }
        public static string? SystemFontFile { get; private set; }

        // スキンフォルダの中にあるスキンの一覧(毎フレーム探すと重いので覚えておく)
        public static List<string> SkinNames { get; private set; } = new();

        // スキンを読み直すたびに1増える(画面側で「スキンが変わった？」を調べる用)
        public static int Generation { get; private set; } = 0;

        // 準備(ウィンドウを作った後に呼ぶ)
        public static void Init()
        {
            Reload();
        }

        // 設定に合わせてスキンを読み直す(スキンやフォルダを変えたときに呼ぶ)
        public static void Reload()
        {
            // 設定からの適用は、これまでどおり最後まで読み終えてから戻る。
            foreach (var progress in ReloadSteps()) { }
        }

        // 起動時は1工程ずつ進め、間にロード画面を描けるようにする。
        // GPUを扱う処理も含むので、MoveNextは必ず描画と同じスレッドから呼ぶ。
        // 進捗は処理済み工程の数。所要時間やファイル容量の割合ではない。
        public static IEnumerable<(int Done, int Total, string Stage)> ReloadSteps()
        {
            long started = Stopwatch.GetTimestamp();
            int done = 0;
            int total = PlayTexturePaths.Length + PlayWhiteTexturePaths.Length + 8;
            yield return (done, total, "スキンを準備しています");
            NamePlate.Clear();
            UnloadTextures();
            SkinNames = ConfigManager.Skin.GetSkinList();
            CurrentPath = ConfigManager.Skin.GetCurrentSkinPath();
            ReadSkinInfo();
            yield return (++done, total, "画像を読み込んでいます");

            int loaded = 0;
            foreach (string path in PlayTexturePaths)
            {
                if (GetTexture(path) is Texture2D) loaded++;
                yield return (++done, total, "画像を読み込んでいます");
            }
            Console.WriteLine($"[Skin] 演奏用画像の事前読み込み：{loaded}/{PlayTexturePaths.Length}枚");
            foreach (string path in PlayWhiteTexturePaths)
            {
                GetWhiteTexture(path);
                yield return (++done, total, "演出用の画像を準備しています");
            }
            PrepareSoulExplosionDot();
            yield return (++done, total, "判定の演出を準備しています");
            PrepareGaugeGlowCells();
            yield return (++done, total, "ゲージを準備しています");
            PrepareRollHeatShader();
            yield return (++done, total, "連打の演出を準備しています");
            FontManager.ReloadSystemFont(CurrentPath, SystemFontFile);
            FontManager.ReloadSkinMainFont(CurrentPath, MainFontFile);
            FontManager.ReloadSkinDetailFont(CurrentPath, DetailFontFile);
            yield return (++done, total, "背景を準備しています");
            PlayBackground.ReloadSkin();
            yield return (++done, total, "キャラクターを準備しています");
            Generation++;
            CharaBaker.Start(SystemSkin ? null : CurrentPath, CurrentName);
            yield return (++done, total, "スキンの準備を仕上げています");
            Console.WriteLine($"[Skin] {CurrentName} を使います");
            DebugLog.Event("スキン", $"{CurrentName} を読み直した（画像 {TextureCount}枚）",
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            yield return (++done, total, "完了");
        }

        // 読み込んである画像の数(デバッグ記録用。無かった画像は数えない)
        //   毎フレーム呼ばれるので、LINQ を使わずに数える(メモリを確保しないように)
        public static int TextureCount
        {
            get
            {
                int count = 0;
                foreach (Texture2D? texture in textures.Values) if (texture != null) count++;
                foreach (Texture2D? texture in whiteTextures.Values) if (texture != null) count++;
                return count;
            }
        }

        // 画像を取り出す(初めてなら読み込む)。無ければ null
        // relativePath はスキンフォルダからの場所。区切りは「/」
        public static Texture2D? GetTexture(string relativePath)
        {
            if (CurrentPath == null || SystemSkin) return null;

            if (textures.TryGetValue(relativePath, out Texture2D? cached))
            {
                return cached;
            }

            string fullPath = FullPathOf(relativePath)!;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            Texture2D? texture = LoadTexture(fullPath);
            textures[relativePath] = texture;
            if (texture is Texture2D loaded)
                DebugLog.Event("画像", $"{relativePath}（{loaded.Width}×{loaded.Height}）を読んだ",
                    System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, loaded.Width * loaded.Height * 4 / 1024.0);
            return texture;
        }

        // もう読んである（または、無いと分かっている）画像か。先読みで二重に読まないために使う
        internal static bool IsCached(string relativePath) => textures.ContainsKey(relativePath);

        // もう読んである画像の、パソコンの中の場所（先読みで二重に読まないために使う）
        internal static HashSet<string> CachedFullPaths()
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string relative in textures.Keys)
                if (FullPathOf(relative) is string full) result.Add(Path.GetFullPath(full));
            return result;
        }

        // スキンの中の場所（区切りは「/」）を、パソコンの中の場所にする。スキンが無ければ null
        //   音符だけは、設定で選んだ種類の絵があればそちら（Graphics/NoteImages.cs）
        internal static string? FullPathOf(string relativePath) => CurrentPath == null ? null
            : NoteImages.Find(relativePath, CurrentPath, ConfigManager.Skin.NoteImage) ?? Path.Combine(CurrentPath, relativePath.Replace('/', Path.DirectorySeparatorChar));

        // 音符の絵だけ読み直す（設定で種類を変えたとき。スキン全部を読み直すより、ずっと速い）
        public static void ReloadNotes()
        {
            foreach (string key in textures.Keys.Where(k => k.StartsWith(NoteImages.NotesRoot, StringComparison.Ordinal)).ToList())
            {
                if (textures[key] is Texture2D old) Raylib.UnloadTexture(old);
                textures.Remove(key);
            }
            foreach (string path in PlayTexturePaths)
                if (path.StartsWith(NoteImages.NotesRoot, StringComparison.Ordinal)) GetTexture(path);
        }

        // 画像を真っ白にしたもの(透明なところはそのまま)。元の画像が無ければ null
        // テスト用：true の間は、スキンの画像を全部「無い」ことにする(TakeTaikoSimulator が自分で描く見た目になる)
        //   読み込んだ画像は捨てないので、false に戻すとすぐ元のスキンに戻る
        public static bool SystemSkin { get; set; }

        // フォルダの中の PNG（下のフォルダは見ない）を全部読んで、GetTexture と同じ名前でしまっておく。読んだ枚数を返す
        //   relativeFolder は "Image/04.EnsoGame/Popup/" のように、最後に / をつける
        public static int PreloadFolder(string relativeFolder)
        {
            if (CurrentPath == null || SystemSkin) return 0;
            string full = Path.Combine(CurrentPath, relativeFolder.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(full)) return 0;
            int count = 0;
            try
            {
                foreach (string file in Directory.EnumerateFiles(full, "*.png"))
                {
                    string key = relativeFolder + Path.GetFileName(file);
                    if (textures.ContainsKey(key)) continue;
                    GetTexture(key);
                    count++;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            return count;
        }

        public static Texture2D? GetWhiteTexture(string relativePath)
        {
            if (SystemSkin) return null;
            if (whiteTextures.TryGetValue(relativePath, out Texture2D? cached)) return cached;
            Texture2D? result = null;
            if (GetTexture(relativePath) is Texture2D source)
            {
                Image image = Raylib.LoadImageFromTexture(source);
                // 明るさ +255 で、色は全部白になる。透明度(アルファ)は変わらない
                Raylib.ImageColorBrightness(ref image, 255);
                Texture2D texture = Raylib.LoadTextureFromImage(image);
                Raylib.UnloadImage(image);
                if (texture.Id != 0)
                {
                    Raylib.SetTextureFilter(texture, TextureFilter.Bilinear);
                    Raylib.SetTextureWrap(texture, TextureWrap.Clamp);
                    result = texture;
                }
            }
            whiteTextures[relativePath] = result;
            return result;
        }

        // 画像をそのまま描く(scale で拡大・縮小)。描けたら true
        public static bool Draw(string relativePath, float x, float y, float scale = 1f)
        {
            Texture2D? texture = GetTexture(relativePath);
            if (texture is not Texture2D tex) return false;

            Raylib.DrawTextureEx(tex, new Vector2(x, y), 0f, scale, Color.White);
            return true;
        }

        public static Texture2D? GetSoulExplosionDot() => SystemSkin ? null : soulExplosionDot;

        public static Texture2D? GetGaugeGlowCell(int lightColumn) =>
            !SystemSkin && lightColumn >= 0 && lightColumn < gaugeGlowCells.Length ? gaugeGlowCells[lightColumn] : null;

        private static void PrepareSoulExplosionDot()
        {
            if (GetTexture("Image/04.EnsoGame/Effects/Soul_Explosion.png") is not Texture2D atlas
                || atlas.Height <= 0 || atlas.Width < atlas.Height) return;

            int size = atlas.Height;
            bool hasOuterRing = atlas.Width >= size * 2;
            int tileX = hasOuterRing ? size : 0;
            SoulExplosionDotCount = hasOuterRing ? 12 : 8;
            float center = (size - 1) / 2f;
            float sectorSlope = MathF.Tan(MathF.PI / SoulExplosionDotCount);
            Image source = Raylib.LoadImageFromTexture(atlas);
            try
            {
                if (source.Width < tileX + size || source.Height < size) return;
                List<(int X, int Y, Color Pixel)> pixels = new();
                int left = size, top = size, right = -1, bottom = -1;
                double weight = 0, weightedY = 0;
                for (int y = 0; y < size; y++)
                {
                    float dy = y - center;
                    if (dy >= 0f) continue;
                    for (int x = 0; x < size; x++)
                    {
                        // 真上の丸の領域だけを取る。隣の丸が接していても混ざらない。
                        if (MathF.Abs(x - center) > -dy * sectorSlope) continue;
                        Color pixel = Raylib.GetImageColor(source, tileX + x, y);
                        if (pixel.A == 0) continue;
                        pixels.Add((x, y, pixel));
                        left = Math.Min(left, x); top = Math.Min(top, y);
                        right = Math.Max(right, x); bottom = Math.Max(bottom, y);
                        weight += pixel.A;
                        weightedY += y * pixel.A;
                    }
                }
                if (weight == 0) return;

                // 周囲に透明な1pxを置き、補間で隣の丸の色を拾わないようにする。
                Image dot = Raylib.GenImageColor(right - left + 3, bottom - top + 3, Color.Blank);
                try
                {
                    foreach (var pixel in pixels)
                        Raylib.ImageDrawPixel(ref dot, pixel.X - left + 1, pixel.Y - top + 1, pixel.Pixel);
                    Texture2D texture = Raylib.LoadTextureFromImage(dot);
                    if (texture.Id != 0)
                    {
                        Raylib.SetTextureFilter(texture, TextureFilter.Bilinear);
                        Raylib.SetTextureWrap(texture, TextureWrap.Clamp);
                        soulExplosionDot = texture;
                        SoulExplosionRadius = center - (float)(weightedY / weight);
                    }
                }
                finally { Raylib.UnloadImage(dot); }
            }
            finally { Raylib.UnloadImage(source); }
        }

        // GPUから読むのも加工するのもスキン読込時だけ。演奏中は小さな画像を描くだけにする。
        private static void PrepareGaugeGlowCells()
        {
            const string dir = "Image/04.EnsoGame/Gauge/";
            if (GetTexture(dir + "Gauge_Base.png") is not Texture2D frame
                || GetTexture(dir + "Gauge_Light_Glow.png") is not Texture2D glow
                || frame.Width < 1195 || frame.Height < 84 || glow.Width < 120 || glow.Height < 83)
                return;

            Image mask = Raylib.LoadImageFromTexture(frame);
            Image bloom = Raylib.LoadImageFromTexture(glow);
            try
            {
                if (mask.Width < 1195 || mask.Height < 84 || bloom.Width < 120 || bloom.Height < 83) return;
                foreach (int column in new[] { 0, 3, 4, 5 })
                {
                    // マスの外側にあるぼかしも残す。配置は「マスの左端-6、ゲージ上端+3」。
                    const int width = 32, height = 81;
                    int templateCell = column == 0 ? 0 : column == 3 ? 39 : column == 4 ? 40 : 49;
                    int maskX = 12 + templateCell * 21 - 6;
                    int glowColumn = column == 0 ? 0 : column == 4 ? 3 : 2;
                    int sampleOffset = column == 4 ? 1 : 2;
                    Image cell = Raylib.GenImageColor(width, height, Color.Blank);
                    try
                    {
                        for (int y = 0; y < height; y++)
                        {
                            // 右端の丸みは段差用の上下反転。点灯面の中心は元画像のY=41.5。
                            int sourceY = column == 5 ? 83 - y : y;
                            if (sourceY >= 83) continue;
                            for (int x = 0; x < width; x++)
                            {
                                byte frameAlpha = Raylib.GetImageColor(mask, maskX + x, 3 + y).A;
                                if (frameAlpha == 0) continue;
                                int sourceX = x - sampleOffset;
                                Color a = sourceX >= 0 && sourceX < 30
                                    ? Raylib.GetImageColor(bloom, glowColumn * 30 + sourceX, sourceY) : Color.Blank;
                                Color b = sourceX + 1 >= 0 && sourceX + 1 < 30
                                    ? Raylib.GetImageColor(bloom, glowColumn * 30 + sourceX + 1, sourceY) : Color.Blank;
                                int alphaSum = a.A + b.A;
                                if (alphaSum == 0) continue;
                                // 半ピクセルの位置を補間。透明な画素の黒がぼかしに混ざらないようにする。
                                int round = alphaSum / 2;
                                int alpha = ((alphaSum + 1) / 2 * frameAlpha + 127) / 255;
                                Color color = new Color((byte)((a.R * a.A + b.R * b.A + round) / alphaSum),
                                    (byte)((a.G * a.A + b.G * b.A + round) / alphaSum),
                                    (byte)((a.B * a.A + b.B * b.A + round) / alphaSum), (byte)alpha);
                                Raylib.ImageDrawPixel(ref cell, x, y, color);
                            }
                        }
                        Texture2D texture = Raylib.LoadTextureFromImage(cell);
                        if (texture.Id != 0)
                        {
                            Raylib.SetTextureFilter(texture, TextureFilter.Bilinear);
                            Raylib.SetTextureWrap(texture, TextureWrap.Clamp);
                            gaugeGlowCells[column] = texture;
                        }
                    }
                    finally { Raylib.UnloadImage(cell); }
                }
            }
            finally
            {
                Raylib.UnloadImage(mask);
                Raylib.UnloadImage(bloom);
            }
        }

        // 黄色い部分だけを赤くする。白いふちや顔はそのまま。シェーダーはスキン適用時に準備する。
        public static bool BeginRollHeat(float heat)
        {
            if (heat <= 0f || rollHeatLocation < 0) return false;
            Raylib.SetShaderValue(rollHeatShader, rollHeatLocation, Math.Clamp(heat, 0f, 1f), ShaderUniformDataType.Float);
            Raylib.BeginShaderMode(rollHeatShader);
            return true;
        }

        private static void PrepareRollHeatShader()
        {
            rollHeatShader = Raylib.LoadShaderFromMemory(null!, GraphicsBackend.Glsl(RollHeatFragment));
            rollHeatLocation = Raylib.GetShaderLocation(rollHeatShader, "heat");
            if (rollHeatLocation < 0)
                Console.WriteLine("[Skin] 連打の着色シェーダーを準備できませんでした（通常の色で表示します）");
        }

        // 後片付け(ウィンドウを閉じる前に呼ぶ)
        public static void Unload()
        {
            UnloadTextures();
        }

        // ===== 中身 =====

        // 同じ GetTexture を使うので、読み込んだ画像は演奏中もそのまま使い回せる。
        // 無い画像や読めない画像も null で覚え、演奏中に繰り返し読みに行かない。
        private static void PreloadPlayTextures()
        {
            if (CurrentPath == null) return;

            Stopwatch watch = Stopwatch.StartNew();
            int loaded = 0;
            foreach (string path in PlayTexturePaths)
            {
                if (GetTexture(path) is Texture2D) loaded++;
            }
            watch.Stop();

            Console.WriteLine($"[Skin] 演奏用画像の事前読み込み：{loaded}/{PlayTexturePaths.Length}枚"
                + $"（未配置または読み込み失敗 {PlayTexturePaths.Length - loaded}枚、{watch.Elapsed.TotalMilliseconds:F1}ms）");
        }

        // ファイルを自分で読んでからRaylibに渡す(パスに日本語があっても読めるように)
        // 画像ファイルを1枚読む(スキンの外の画像も読める。設定のスキンのプレビューで使う。片付けは呼んだ側で)
        public static Texture2D? LoadTextureFile(string fullPath) => LoadTexture(fullPath);

        private static Texture2D? LoadTexture(string fullPath)
        {
            if (!File.Exists(fullPath)) return null;

            try
            {
                // 先読みしてあれば、GPU に送るだけ（Graphics/ImagePrefetch.cs）。無ければここでほどく
                //   踊り子の画像は、ほどくときに透明な所の色を埋めておく（Graphics/AlphaBleed.cs）
                Image image;
                if (!ImagePrefetch.TryTake(fullPath, out image))
                {
                    if (ImagePrefetch.Decode(fullPath) is not Image decoded)
                    {
                        Console.WriteLine($"[Skin] 画像を読めませんでした: {fullPath}");
                        return null;
                    }
                    image = decoded;
                }
                Texture2D texture = Raylib.LoadTextureFromImage(image);
                Raylib.UnloadImage(image);
                Raylib.SetTextureFilter(texture, TextureFilter.Bilinear); // 拡大・縮小してもガタガタにしない
                // はしは「くり返し」にしない（11/14 板の右に黒い線：Bar/番号.png の左はしの黒が、右はしになめらか描きでにじんでいた）
                Raylib.SetTextureWrap(texture, TextureWrap.Clamp);
                return texture;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"[Skin] 画像を読めませんでした: {fullPath} ({ex.Message})");
                return null;
            }
        }

        private static readonly HashSet<(string Path, uint Id)> warmed = new();
        private static RenderTexture2D warmTarget;

        // 読み込んだ画像を、見えない小さな所に1回ずつ描いておく。
        //   GPU（とくに DirectX 11 の ANGLE）は、画像を初めて描く瞬間に本当の準備をする。それが演奏中に来ると、
        //   クリアで背景が変わった瞬間などに最大 10ms 止まっていた（12/29 たけらい「プレイ中かくつくときある」の記録）。
        //   曲の読み込みの最後に呼ぶ。前に済ませた画像は飛ばす。戻り値は今回準備した枚数
        public static int WarmTextures()
        {
            int count = 0;
            foreach ((string path, Texture2D? texture) in textures) Warm(path, texture);
            foreach ((string path, Texture2D? texture) in whiteTextures) Warm("白:" + path, texture);
            foreach (Texture2D? cell in gaugeGlowCells) Warm("光るマス", cell);
            Warm("魂の点", soulExplosionDot);
            foreach (Texture2D dancer in PlayDancers.LoadedTextures) Warm($"踊り子 {PlayDancers.LoadCount}", dancer);
            if (count > 0) Raylib.EndTextureMode();
            return count;

            void Warm(string name, Texture2D? texture)
            {
                if (texture is not Texture2D ready || !warmed.Add((name, ready.Id))) return;
                if (count++ == 0)
                {
                    if (warmTarget.Id == 0) warmTarget = Raylib.LoadRenderTexture(8, 8);
                    Raylib.BeginTextureMode(warmTarget);
                }
                Raylib.DrawTexturePro(ready, new Rectangle(0, 0, ready.Width, ready.Height), new Rectangle(0, 0, 8, 8), Vector2.Zero, 0f, Color.White);
            }
        }

        // 読み込んだ画像を全部捨てる
        private static void UnloadTextures()
        {
            warmed.Clear();
            if (warmTarget.Id != 0) Raylib.UnloadRenderTexture(warmTarget);
            warmTarget = default;
            PlayBackground.UnloadSkin();
            if (soulExplosionDot is Texture2D dot) Raylib.UnloadTexture(dot);
            soulExplosionDot = null;
            SoulExplosionDotCount = 12;
            SoulExplosionRadius = 0f;
            for (int i = 0; i < gaugeGlowCells.Length; i++)
            {
                if (gaugeGlowCells[i] is Texture2D cell) Raylib.UnloadTexture(cell);
                gaugeGlowCells[i] = null;
            }
            // 読み込み失敗時に返される既定シェーダーは解放しない。
            if (rollHeatLocation >= 0) Raylib.UnloadShader(rollHeatShader);
            rollHeatShader = default;
            rollHeatLocation = -1;
            foreach (Texture2D? texture in textures.Values)
            {
                if (texture is Texture2D tex) Raylib.UnloadTexture(tex);
            }
            textures.Clear();
            foreach (Texture2D? texture in whiteTextures.Values)
            {
                if (texture is Texture2D tex) Raylib.UnloadTexture(tex);
            }
            whiteTextures.Clear();
        }

        private static double ReadMs(JsonElement root, string key) =>
            root.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double ms) && ms > 0 ? ms : 0;

        // スキンの SkinConfig.json から名前・バージョン・説明を読む
        private static void ReadSkinInfo()
        {
            DisplayName = CurrentName;
            Version = "";
            Description = "";
            MainFontFile = null;
            SystemFontFile = null;
            DetailFontFile = null;
            EntryBgmIntroMs = SongSelectBgmIntroMs = EntryBgmLoopEndMs = SongSelectBgmLoopEndMs = CustomizeBgmIntroMs = CustomizeBgmLoopEndMs = 0;

            if (CurrentPath == null) return;

            string path = Path.Combine(CurrentPath, "SkinConfig.json");
            if (!File.Exists(path)) return;

            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement root = doc.RootElement;

                if (root.TryGetProperty("skinName", out JsonElement name)) DisplayName = name.GetString() ?? DisplayName;
                if (root.TryGetProperty("skinVersion", out JsonElement version)) Version = version.GetString() ?? "";
                if (root.TryGetProperty("skinDescription", out JsonElement description)) Description = description.GetString() ?? "";
                if (root.TryGetProperty("mainFont", out JsonElement mainFont) && mainFont.ValueKind == JsonValueKind.String)
                    MainFontFile = mainFont.GetString();
                if (root.TryGetProperty("systemFont", out JsonElement systemFont) && systemFont.ValueKind == JsonValueKind.String)
                    SystemFontFile = systemFont.GetString();
                // TaikøNauts の書き方（mainFontPath・detailFontPath）も読む。うちの mainFont があればそちらが先
                if (MainFontFile == null && root.TryGetProperty("mainFontPath", out JsonElement mainPath) && mainPath.ValueKind == JsonValueKind.String)
                    MainFontFile = mainPath.GetString();
                if (root.TryGetProperty("detailFontPath", out JsonElement detailPath) && detailPath.ValueKind == JsonValueKind.String)
                    DetailFontFile = detailPath.GetString();
                EntryBgmIntroMs = ReadMs(root, "entryBGMIntroTimeMs");
                SongSelectBgmIntroMs = ReadMs(root, "songSelectBGMIntroTimeMs");
                EntryBgmLoopEndMs = ReadMs(root, "entryBGMLoopEndMs");
                SongSelectBgmLoopEndMs = ReadMs(root, "songSelectBGMLoopEndMs");
                CustomizeBgmIntroMs = ReadMs(root, "playerCustomizeBGMIntroTimeMs");
                CustomizeBgmLoopEndMs = ReadMs(root, "playerCustomizeBGMLoopEndMs");
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is InvalidOperationException)
            {
                Console.WriteLine($"[Skin] SkinConfig.json を読めませんでした: {ex.Message}");
            }
        }
    }
}