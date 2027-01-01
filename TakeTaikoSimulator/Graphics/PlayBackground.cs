using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Raylib_cs;
using TakeTaikoSimulator.Diagnostics;

namespace TakeTaikoSimulator.Graphics
{
    // TaikoNautsスキンの背景。AviUtl2の座標・レイヤー・時間制御を読んで再生する。
    // パースとフレームの準備はスキン読込時だけ。演奏中は準備済みの画像を描く。
    public sealed class PlayBackground
    {
        private const string Root = "Image/04.EnsoGame/";
        private static BackgroundSet skin = new();
        private double elapsed, belowUpdated;
        private ClearLook clear, below;   // 上（自分）と、下に敷く2P用
        // 魂ゲージ MAX の演出(Mob)：-1 = 出ていない。MAX になったら In → Loop をくり返す、MAX でなくなったら End まで流して消える
        private double mobFrame = -1;
        private readonly PlayDancers dancers = new();
        private bool mobLeaving;
        // 上の背景がクリアに変わるときの濃さ(0.2秒でじわっと)。11/19 TaikøNauts の録画で、上の背景の色が約0.18秒で変わっていた
        //   12/28：クリアでなくなったときも同じ長さで戻す。前は1コマで消えていて、ゲージが線の前後にいると背景がチカチカした
        private const double ClearFadeSeconds = 0.2;
        // 下の背景が消える・戻る長さ。12/29 たけらい「クリアに切り替わるとき急に切り替わるときある」：
        //   ・消えかけでクリアに戻ると、1コマで濃さ 100% になっていた → 今の濃さから続けて濃くする
        //   ・下の帯が1コマで消えていた → 上の背景と同じ長さでだんだん変える
        //   ・初めから出すときは、雲や波がせり上がる素材の登場の動きを、薄くせずそのまま見せる
        private const double LowerFadeSeconds = 0.25;

        // クリアの背景の出かた。amount … 濃さの進み(0〜1)、seconds … 出てからの秒（消えていく間も動きは続ける）
        internal struct ClearLook
        {
            private bool on;
            private double amount, lower;
            public double Seconds { get; private set; }
            public readonly bool Visible => on || amount > 0 || lower > 0;
            public readonly bool On => on;

            public void Update(double dt, bool isClear)
            {
                dt = Math.Max(0, dt);
                bool shown = Visible;
                if (shown) Seconds += dt;
                if (isClear && !shown) { Seconds = 0; lower = 1; }   // 消えきる前にクリアに戻ったら、登場の動きをやり直さず続ける
                if (isClear == on)
                {
                    amount = Math.Clamp(amount + (on ? dt : -dt) / ClearFadeSeconds, 0, 1);
                    lower = Math.Clamp(lower + (on ? dt : -dt) / LowerFadeSeconds, 0, 1);
                }
                on = isClear;
            }

            public readonly float Fade => (float)(1 - (1 - amount) * (1 - amount)); // はじめ速く、あとゆっくり
            // 下の背景の濃さ（始まりと終わりをゆるやかに）
            public readonly float LowerFade => (float)(lower * lower * (3 - 2 * lower));
        }
        private int generation = -1;

        public void Reset()
        {
            elapsed = belowUpdated = 0;
            clear = below = default;
            mobFrame = -1;
            mobLeaving = false;
            dancers.Reset();
            generation = SkinManager.Generation;
        }

        // gaugePercent … クリア(ノルマ)までの何％か(ノルマで100。ダンサーが出てくる条件)。measureSeconds … 今の BPM での1小節の秒(ダンサーの動きの長さ)
        public void Update(float dt, bool isClear, bool isMax = false, float gaugePercent = 0f, double measureSeconds = 2.0)
        {
            long dancerStart = DebugLog.Active ? DebugLog.Begin() : 0;
            dancers.Update(dt, gaugePercent, measureSeconds);
            DebugLog.RecordDancers(dancerStart, drawing: false);
            if (generation != SkinManager.Generation) Reset();
            elapsed += Math.Max(0f, dt);
            clear.Update(dt, isClear);
            UpdateMob(dt, isMax);
            UpdateSheet();
        }

        // ===== 静止画のとき：背景・踊り子・帯を1枚の絵にまとめておいて、毎フレームはそれを貼るだけにする =====
        //   1/2：動きを止めるだけでは、大きい絵を何枚も重ねる所がそのままで、描く時間は 25% しか減らなかった
        private readonly record struct SheetKey(BackgroundSet Skin, int Dancers, int Shown, bool Clear, bool Mob, int Width, int Height);
        private RenderTexture2D sheet;
        private SheetKey sheetKey;
        private bool sheetReady, plain;   // plain … 前のフレームが、1人のふつうの画面だった（2人の画面では、まとめない）

        // 中身が変わったときだけ描き直す。クリアの切り替えの途中は、まとめずにふつうに描く。描画の外（Update）で呼ぶ
        private void UpdateSheet()
        {
            bool settled = !clear.Visible || (clear.On && clear.Fade >= 1f && clear.LowerFade >= 1f);
            if (!skin.Still || !plain || !settled) { sheetReady = false; return; }
            (int width, int height) = Screen.CanvasPixels;
            SheetKey key = new(skin, PlayDancers.LoadCount, dancers.ShownMask, clear.Visible, mobFrame >= 0, width, height);
            if (sheetReady && key == sheetKey) return;
            if (sheet.Id == 0 || sheet.Texture.Width != width || sheet.Texture.Height != height)
            {
                Unload();
                sheet = Screen.LoadTarget(width, height);
                if (sheet.Id == 0) return;   // 作れなかったら、ふつうに描く
                Raylib.SetTextureFilter(sheet.Texture, TextureFilter.Point);   // 同じ細かさなので、1画素ずつそのまま
            }
            Screen.DrawTo(sheet, () => DrawLayers(0, 0, 1, null));
            sheetKey = key;
            sheetReady = true;
        }

        /// <summary>まとめた絵を捨てる（演奏画面を離れるとき）</summary>
        public void Unload()
        {
            if (sheet.Id != 0) Raylib.UnloadRenderTexture(sheet);
            sheet = default;
            sheetReady = false;
        }

        // レーンの所（276〜540）は背景が無いので貼らない
        private void DrawSheet()
        {
            float scale = sheet.Texture.Height / 1080f;
            void Part(float top, float bottom) => Raylib.DrawTexturePro(sheet.Texture,   // 上下が逆さまに入っている
                new Rectangle(0, sheet.Texture.Height - bottom * scale, sheet.Texture.Width, -(bottom - top) * scale),
                new Rectangle(0, top, 1920, bottom - top), Vector2.Zero, 0f, Color.White);
            float lower = skin.Footer is Texture2D footer ? Math.Clamp(1080 - footer.Height + skin.FooterY, 276, 540) : 540;
            Part(0, 276);
            Part(lower, 1080);
        }

        // Mob(魂ゲージ MAX)：TaikøNauts の説明書どおり、1つの aup2 を In(0〜mobInEndFrame)・Loop(〜mobLoopEndFrame)・End(残り) に分けて使う
        private void UpdateMob(float dt, bool isMax)
        {
            if (skin.Mob.Length == 0) { mobFrame = -1; return; }
            Aup2Clip clip = skin.Mob[0];
            if (mobFrame < 0)
            {
                if (!isMax) return;
                mobFrame = 0;
                mobLeaving = false;
                return;
            }
            mobFrame += Math.Max(0f, dt) * clip.Fps;
            if (isMax && mobLeaving) { mobLeaving = false; mobFrame = skin.MobInEnd; } // また MAX になった：Loop からやり直す
            if (!isMax && !mobLeaving && mobFrame >= skin.MobInEnd) { mobLeaving = true; mobFrame = skin.MobLoopEnd; }
            if (!mobLeaving && mobFrame >= skin.MobLoopEnd)
            {
                int loop = Math.Max(1, skin.MobLoopEnd - skin.MobInEnd);
                mobFrame = skin.MobInEnd + (mobFrame - skin.MobInEnd) % loop;
            }
            if (mobLeaving && mobFrame >= clip.FrameCount) mobFrame = -1;
        }

        // belowClear：null でなければ、下半分に2P用の上の背景を敷く（相手がクリアしているか）。踊り子・群衆・帯は出さない
        //   オンラインで2人のとき（12/22 たけらい「下の背景は上の背景と同じでいいよ」＋ニジイロの2人プレイの画面）
        public void Draw(int viewportX = 0, int viewportY = 0, float scale = 1, bool? belowClear = null)
        {
            plain = scale == 1 && viewportX == 0 && viewportY == 0 && belowClear == null;
            if (plain && sheetReady) DrawSheet();
            else DrawLayers(viewportX, viewportY, scale, belowClear);
        }

        private void DrawLayers(int viewportX, int viewportY, float scale, bool? belowClear)
        {
            // 通常のAlpha合成は描画先のAにもSRC_ALPHAを掛け、半透明の重ね描きで
            // キャンバス自体が透けてしまう。RGBは通常のまま、Aだけ正しく積み重ねる。
            // これでウィンドウへ転送するときの二重の暗化を防ぎ、背景の明かりは残す。
            Rlgl.SetBlendFactorsSeparate(Rlgl.SRC_ALPHA, Rlgl.ONE_MINUS_SRC_ALPHA,
                Rlgl.ONE, Rlgl.ONE_MINUS_SRC_ALPHA, Rlgl.FUNC_ADD, Rlgl.FUNC_ADD);
            Raylib.BeginBlendMode(BlendMode.CustomSeparate);

            // キャンバスの外へ出るアニメ素材が、レーンや別の背景を覆わないようにする。
            Screen.BeginScissorMode(viewportX, viewportY, (int)(1920 * scale), (int)(276 * scale));
            DrawUpper(skin.UpperNormal, skin.UpperClear, 0, clear);
            Screen.EndScissorMode();

            if (belowClear is bool other)
            {
                const int Below = 1080 - 276;   // 画面の下のはしにそろえる
                below.Update(elapsed - belowUpdated, other);
                belowUpdated = elapsed;
                bool own = skin.SecondNormal.Length > 0;   // 2P用の絵が無いスキンは、上と同じ絵
                Screen.BeginScissorMode(viewportX, viewportY + (int)(Below * scale), (int)(1920 * scale), (int)(276 * scale));
                DrawUpper(own ? skin.SecondNormal : skin.UpperNormal, own ? skin.SecondClear : skin.UpperClear, Below, below);
                Screen.EndScissorMode();
                Raylib.EndBlendMode();
                return;
            }

            Screen.BeginScissorMode(viewportX, viewportY + (int)(540 * scale), (int)(1920 * scale), (int)(540 * scale));
            DrawParts(skin.LowerNormal, elapsed, 540);
            if (clear.Visible)
                foreach (Aup2Clip part in skin.LowerClear) part.Draw(clear.Seconds, 540, clear.LowerFade);
            long dancerStart = DebugLog.Active ? DebugLog.Begin() : 0;
            dancers.Draw();
            DebugLog.RecordDancers(dancerStart, drawing: true);
            Screen.EndScissorMode();

            if (scale != 1) Screen.BeginScissorMode(viewportX, viewportY, (int)(1920 * scale), (int)(1080 * scale));
            // 帯を出すかどうかが、ふつうとクリアで違うときは、背景と一緒にだんだん変える
            float footerNormal = skin.NormalUseFooter ? 1f : 0f, footerClear = skin.LowerClear.Length == 0 ? footerNormal : skin.ClearUseFooter ? 1f : 0f;
            float footerAlpha = footerNormal + (footerClear - footerNormal) * clear.Fade;
            if (footerAlpha > 0f && skin.Footer is Texture2D footer)
                Raylib.DrawTextureEx(footer, new Vector2(skin.FooterX, 1080 - footer.Height + skin.FooterY),
                    0f, 1f, Raylib.ColorAlpha(Color.White, footerAlpha));
            if (scale != 1) Screen.EndScissorMode();

            // 魂ゲージ MAX の演出(Mob)。aup2 は 1920×1080 の画面まるごとのキャンバスなので y=0 で置く
            // (前は y=540 で置いていて、画面の下に外れて見えていなかった)。
            // 11/21 の録画：人の群れはダンサーとフッターの前に出る。上半分(レーン)には出ない
            if (mobFrame >= 0)
            {
                Screen.BeginScissorMode(viewportX, viewportY + (int)(540 * scale), (int)(1920 * scale), (int)(540 * scale));
                foreach (Aup2Clip part in skin.Mob) part.DrawFrame(mobFrame, 0, 1f);
                Screen.EndScissorMode();
            }
            Raylib.EndBlendMode();
        }

        private void DrawUpper(Aup2Clip[] normal, Aup2Clip[] cleared, float y, ClearLook look)
        {
            DrawParts(normal, elapsed, y);
            if (!look.Visible) return;
            foreach (Aup2Clip part in cleared) part.Draw(elapsed, y, look.Fade);
        }

        private static void DrawParts(Aup2Clip[] parts, double seconds, float y)
        {
            foreach (Aup2Clip part in parts) part.Draw(seconds, y);
        }

        internal static void UnloadSkin()
        {
            skin = new BackgroundSet();
            PlayDancers.Unload();
        }

        internal static void ReloadSkin() => Randomize();

        // 動きのファイルが無いことを、選曲に戻ったときに1回だけ知らせる（null まだ無い → true 知らせる → false 知らせた）
        private static bool? missingNotice;
        internal static bool TakeMissingNotice()
        {
            if (missingNotice != true) return false;
            missingNotice = false;
            return true;
        }

        // 曲ごとに、上の背景・下の背景・クリアの背景・下の帯(Footer)を、それぞれランダムに選び直す
        //   11/19 たけらい「背景全体の種類をランダムで表示」。TaikøNauts の説明書：フォルダ単位でランダム（songGenreID が default のものだけ）
        //   前は録画と同じ組み合わせ(上0・下2・クリア0)に決め打ちだった。PlayScene.Enter から呼ぶ（やりなおしでは変えない）
        // 選んだ組み合わせと、その画像の先読み（裏のスレッド）
        private sealed record Choice(string Skin, string? Upper, string? Normal, string? Clear, PlayDancers.Plan? Dancers,
            string? Mob, string? Footer, bool Still)
        {
            public Task<(int Count, double Ms)> Prefetching { get; init; } = Task.FromResult((0, 0.0));
        }

        private static Choice? prepared;

        // 12/3 たけらい「難易度選んで演奏画面行くまでが長いし切り替えがスムーズじゃない」：
        //   曲の読み込み画面（SongLoading）が始まったときに呼ぶ。次の演奏の背景・踊り子を先に決めて、
        //   画像をほどく所までを裏のスレッドで始めておく。幕が閉じて演奏画面を準備する（Randomize）ときには、
        //   たいてい終わっているので、メインのスレッドは GPU に送るだけになる（読み込み画面のアニメが止まらない）
        //   still：背景と踊り子を静止画にする（null なら設定のまま。動画は、いつも動かす）
        internal static void BeginPrepare(bool? still = null)
        {
            ImagePrefetch.Clear();   // 前に用意して使わなかったもの
            prepared = null;
            if (SkinManager.CurrentPath is not string skinPath) return;
            try
            {
                Choice choice = Choose(skinPath, still);
                HashSet<string> cached = SkinManager.CachedFullPaths();   // スキンの画像の一覧はメインのスレッドで読む
                prepared = choice with { Prefetching = Task.Run(() => Prefetch(choice, cached)) };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
            {
                Console.WriteLine($"[Background] 先読みの準備に失敗しました: {ex.Message}");
            }
        }

        private static Choice Choose(string skinPath, bool? still = null) => new(skinPath,
            PickPreset(Root + "Background/Upper"),
            PickPreset(Root + "Background/Lower/Normal"),
            PickPreset(Root + "Background/Lower/Clear"),
            PlayDancers.Choose(PickPreset(Root + "Dancer")),
            PickPreset(Root + "Mob"),
            PickPreset(Root + "Footer"),
            still ?? (Configs.ConfigManager.Game.StillPlayBackground && !Video.VideoClock.Active));

        // second：2P用の上の背景（Normal_2P・Clear_2P）も読む（オンラインで2人のときに下半分に敷く）
        internal static void Randomize(bool second = false)
        {
            skin = new BackgroundSet();
            if (SkinManager.CurrentPath is not string skinPath) return;
            Choice? choice = prepared;
            prepared = null;
            try
            {
                // 先に決めてあればそれを使う（スキンが変わっていたら選び直す）。無ければここで決めて、ここで先読みする
                if (choice == null || choice.Skin != skinPath)
                {
                    ImagePrefetch.Clear();
                    choice = Choose(skinPath);
                    HashSet<string> cached = SkinManager.CachedFullPaths();
                    choice = choice with { Prefetching = Task.FromResult(Prefetch(choice, cached)) };
                }
                long waitStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                (int count, double ms) = choice.Prefetching.GetAwaiter().GetResult();
                DebugLog.Event("画像", $"演奏の背景・踊り子の画像を {count} 枚まとめて先読みした（待ち {System.Diagnostics.Stopwatch.GetElapsedTime(waitStarted).TotalMilliseconds:0.0}ms）", ms);

                string? upper = choice.Upper, normal = choice.Normal, clear = choice.Clear, mob = choice.Mob, footer = choice.Footer;
                PlayDancers.Plan? dancers = choice.Dancers;
                bool still = skin.Still = choice.Still;   // 静止画：1コマだけのアニメとして読むので、描く側はふつうと同じ（クリアの切り替えも同じ）

                skin.UpperNormal = LoadParts(upper, "Normal_1P", still: still);
                if (skin.UpperNormal.Length == 0) skin.UpperNormal = LoadParts(upper, "Normal", still: still);
                skin.UpperClear = LoadParts(upper, "Clear_1P", still: still);
                if (skin.UpperClear.Length == 0) skin.UpperClear = LoadParts(upper, "Clear", still: still);
                if (second)
                {
                    skin.SecondNormal = LoadParts(upper, "Normal_2P", still: still);
                    skin.SecondClear = LoadParts(upper, "Clear_2P", still: still);
                }
                skin.LowerNormal = LoadParts(normal, still: still);
                skin.LowerClear = LoadParts(clear, still: still);
                skin.NormalUseFooter = ReadBool(normal, "useFooter", true);
                skin.ClearUseFooter = ReadBool(clear, "useFooter", true);

                PlayDancers.Load(dancers, still);

                skin.Mob = LoadParts(mob, "", "mobInEndFrame", still);
                skin.MobInEnd = ReadInt(mob, "mobInEndFrame", 0);
                skin.MobLoopEnd = Math.Max(skin.MobInEnd + 1, ReadInt(mob, "mobLoopEndFrame", skin.MobInEnd + 1));

                if (footer != null)
                {
                    skin.FooterX = ReadInt(footer, "x", 0);
                    skin.FooterY = ReadInt(footer, "y", 0);
                    // 提供スキンのreferencePoint=0（左上基準）。別形式は誤った位置に描かない。
                    if (ReadInt(footer, "referencePoint", 0) == 0)
                        skin.Footer = SkinManager.GetTexture(footer + "/0.png");
                }
                // 絵はあるのに動きのファイル（Anime.aup2）が無いと、何も描けずに真っ暗になる。前のスマホ用の zip は .aup2 を入れ忘れていた
                //   （12/25・12/30 たけらいの S25：背景が出ない・踊り子が組によって出ない）
                if (upper != null && skin.UpperNormal.Length == 0 && normal != null && skin.LowerNormal.Length == 0)
                {
                    Console.WriteLine("[Background] 背景を動かすファイル（Anime.aup2）がスキンに無いので、背景を表示できません");
                    missingNotice ??= true;
                }
                Console.WriteLine($"[Background] 上:{upper ?? "なし"} 下:{normal ?? "なし"} クリア:{clear ?? "なし"} 帯:{footer ?? "なし"}{(still ? "（静止画）" : "")}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
            {
                Console.WriteLine($"[Background] 背景の準備に失敗しました: {ex.Message}");
            }
            finally
            {
                ImagePrefetch.Clear();   // 使わなかった先読みの画像を捨てる
            }
        }

        // 選んだ背景・踊り子・群衆・帯が使う画像を、まとめて先読みする（読む所と同じ決まりで集める）
        //   裏のスレッドからも呼ぶので、SkinManager の中は触らない（読んである画像の一覧 cached は先に渡す）。DebugLog も書かない
        private static (int Count, double Ms) Prefetch(Choice choice, HashSet<string> cached)
        {
            // 先読みは速くするためだけのもの。失敗しても、読む側がいつもどおり1枚ずつ読む
            try { return PrefetchCore(choice, cached); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Background] 先読みに失敗しました（いつもどおり読みます）: {ex.Message}");
                return (0, 0);
            }
        }

        private static (int Count, double Ms) PrefetchCore(Choice choice, HashSet<string> cached)
        {
            string? upper = choice.Upper, normal = choice.Normal, clear = choice.Clear, mob = choice.Mob, footer = choice.Footer;
            PlayDancers.Plan? dancers = choice.Dancers;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var projects = new List<string>();
            List<string> upperNormal = Aup2Projects(upper, "Normal_1P");
            projects.AddRange(upperNormal.Count > 0 ? upperNormal : Aup2Projects(upper, "Normal"));
            List<string> upperClear = Aup2Projects(upper, "Clear_1P");
            projects.AddRange(upperClear.Count > 0 ? upperClear : Aup2Projects(upper, "Clear"));
            projects.AddRange(Aup2Projects(normal));
            projects.AddRange(Aup2Projects(clear));
            projects.AddRange(Aup2Projects(mob));

            var paths = projects.SelectMany(ImagePrefetch.Aup2Images).ToList();
            paths.AddRange(PlayDancers.ImagePaths(dancers, choice.Still));
            if (footer != null) paths.Add(Path.Combine(choice.Skin, (footer + "/0.png").Replace('/', Path.DirectorySeparatorChar)));
            string[] wanted = paths.Select(Path.GetFullPath).Where(path => !cached.Contains(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            ImagePrefetch.Prefetch(wanted);
            return (wanted.Length, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        // LoadParts が読む aup2 の場所（同じ決まり）
        private static List<string> Aup2Projects(string? preset, string child = "")
        {
            var result = new List<string>();
            if (preset == null) return result;
            string full = FullPath(child.Length == 0 ? preset : preset + "/" + child);
            if (!Directory.Exists(full)) return result;
            string direct = Path.Combine(full, "Anime.aup2");
            if (File.Exists(direct)) result.Add(direct);
            foreach (string folder in Directory.EnumerateDirectories(full))
            {
                string file = Path.Combine(folder, "Anime.aup2");
                if (File.Exists(file)) result.Add(file);
            }
            return result;
        }

        // songGenreID が default のフォルダから1つランダムに選ぶ
        internal static string? PickPreset(string relative)
        {
            string full = FullPath(relative);
            if (!Directory.Exists(full)) return null;
            string[] all = Directory.EnumerateDirectories(full)
                .Select(path => relative + "/" + Path.GetFileName(path))
                .Where(path => ReadString(path, "songGenreID", "default") == "default")
                .ToArray();
            return all.Length == 0 ? null : all[Random.Shared.Next(all.Length)];
        }

        internal static string FullPath(string relative) =>
            Path.Combine(SkinManager.CurrentPath!, relative.Replace('/', Path.DirectorySeparatorChar));

        // リザルト画面からも使う(スキンの中で、使うフォルダを探す)
        internal static string? FindPreset(string relative, string preferred)
        {
            string full = FullPath(relative);
            if (!Directory.Exists(full)) return null;
            return Directory.EnumerateDirectories(full)
                .OrderBy(path => Path.GetFileName(path) == preferred ? 0 : 1)
                .ThenBy(path => int.TryParse(Path.GetFileName(path), out int n) ? n : int.MaxValue)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => relative + "/" + Path.GetFileName(path))
                .FirstOrDefault(path => ReadString(path, "songGenreID", "default") == "default");
        }

        // loopKey … Config.json の「ここからくり返す」の名前(演奏画面は bgInEndFrame、リザルトのクリア背景は clearBgInEndFrame)
        internal static Aup2Clip[] LoadParts(string? preset, string child = "", string loopKey = "bgInEndFrame", bool still = false)
        {
            if (preset == null) return Array.Empty<Aup2Clip>();
            string relative = child.Length == 0 ? preset : preset + "/" + child;
            string full = FullPath(relative);
            if (!Directory.Exists(full)) return Array.Empty<Aup2Clip>();
            int loopStart = Math.Max(0, ReadInt(preset, loopKey, 0));
            List<Aup2Clip> parts = new();
            // リザルト画面の背景は、番号のフォルダが無くて、ここに直接 Anime.aup2 がある
            if (File.Exists(Path.Combine(full, "Anime.aup2")))
            {
                string project = relative + "/Anime.aup2";
                try { parts.Add(Aup2Clip.Load(project, loopStart, still)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    or FormatException or NotSupportedException or OverflowException)
                {
                    Console.WriteLine($"[Background] {project}: {ex.Message}");
                }
            }
            foreach (string folder in Directory.EnumerateDirectories(full)
                .OrderBy(path => int.TryParse(Path.GetFileName(path), out int n) ? n : int.MaxValue)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                string file = Path.Combine(folder, "Anime.aup2");
                if (!File.Exists(file)) continue;
                string project = relative + "/" + Path.GetFileName(folder) + "/Anime.aup2";
                try { parts.Add(Aup2Clip.Load(project, loopStart, still)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    or FormatException or NotSupportedException or OverflowException)
                {
                    Console.WriteLine($"[Background] {project}: {ex.Message}");
                }
            }
            return parts.ToArray();
        }

        private static JsonElement ReadConfig(string? relative)
        {
            if (relative == null) return default;
            string path = FullPath(relative + "/Config.json");
            if (!File.Exists(path)) return default;
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.Clone();
        }

        private static int ReadInt(string? folder, string key, int fallback)
        {
            JsonElement config = ReadConfig(folder);
            return config.ValueKind == JsonValueKind.Object && config.TryGetProperty(key, out JsonElement value)
                && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : fallback;
        }

        private static bool ReadBool(string? folder, string key, bool fallback)
        {
            JsonElement config = ReadConfig(folder);
            return config.ValueKind == JsonValueKind.Object && config.TryGetProperty(key, out JsonElement value)
                && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;
        }

        private static string ReadString(string? folder, string key, string fallback)
        {
            JsonElement config = ReadConfig(folder);
            return config.ValueKind == JsonValueKind.Object && config.TryGetProperty(key, out JsonElement value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;
        }

        private sealed class BackgroundSet
        {
            public bool Still;   // 静止画（設定の「演奏中の背景」）
            public Aup2Clip[] UpperNormal = Array.Empty<Aup2Clip>(), UpperClear = Array.Empty<Aup2Clip>();
            public Aup2Clip[] SecondNormal = Array.Empty<Aup2Clip>(), SecondClear = Array.Empty<Aup2Clip>();   // 2P用
            public Aup2Clip[] LowerNormal = Array.Empty<Aup2Clip>(), LowerClear = Array.Empty<Aup2Clip>();
            public bool NormalUseFooter = true, ClearUseFooter = true;
            public Aup2Clip[] Mob = Array.Empty<Aup2Clip>();
            public int MobInEnd, MobLoopEnd;
            public Texture2D? Footer;
            public int FooterX, FooterY;
        }

        // AviUtl2 のアニメ1つ分(リザルト画面からも使う)
        internal sealed class Aup2Clip
        {
            private readonly Command[][] frames;
            private readonly float fps;
            private readonly int loopStart;
            private readonly Command[][] arrival;   // 登場が終わって、くり返しに入る所（1周目だけ。SmoothArrival）

            private Aup2Clip(Command[][] frames, float fps, int loopStart)
            {
                this.frames = frames;
                this.fps = fps;
                this.loopStart = Math.Clamp(loopStart, 0, frames.Length - 1);
                arrival = SmoothArrival(frames, this.loopStart);
            }

            // 登場の最後と、くり返しの始めで、絵の場所が大きく違う素材がある（A-Style のクリアの背景1は、こまが37px 上に飛ぶ）。
            //   12/29：ずれを 18 コマ（0.3秒）かけて無くす
            private const int ArrivalFrames = 18;
            private static Command[][] SmoothArrival(Command[][] frames, int start)
            {
                if (start < 2 || start + ArrivalFrames >= frames.Length) return Array.Empty<Command[]>();
                Command[][] result = Enumerable.Range(start, ArrivalFrames).Select(i => (Command[])frames[i].Clone()).ToArray();
                bool changed = false;
                foreach (Command before in frames[start - 2])
                {
                    if (before.Next < 0 || frames[start - 1][before.Next] is not { Next: >= 0 } last) continue;
                    int index = last.Next;
                    Rectangle from = last.Destination, to = frames[start][index].Destination;
                    // ここまでの動きをそのまま続けた場所と比べる。ほぼ同じなら、もともとつながっている
                    Vector2 step = new(from.X - before.Destination.X, from.Y - before.Destination.Y), gap = new(from.X - to.X, from.Y - to.Y);
                    if ((gap + step).Length() < 8f) continue;
                    changed = true;
                    for (int f = 0; f < ArrivalFrames && index >= 0; f++)
                    {
                        float t = (float)f / ArrivalFrames, rest = 1f - t * t * (3f - 2f * t);
                        Command command = result[f][index];
                        Rectangle place = command.Destination;
                        place.X += gap.X * rest;
                        place.Y += gap.Y * rest;
                        result[f][index] = command with { Destination = place };
                        index = command.Next;
                    }
                }
                return changed ? result : Array.Empty<Command[]>();
            }

            public void Draw(double seconds, float y) => Draw(seconds, y, 1f);
            public int FrameCount => frames.Length;
            public float Fps => fps;

            // コマ番号を直接指定して描く(Mob のように、In・Loop・End を自分で動かすとき)
            public void DrawFrame(double frame, float y, float alpha) => DrawFrame(frame, 0f, y, alpha);

            // x・y … キャンバスの左上を置く場所(ダンサーのように、1920 より小さいキャンバスの aup2 を好きな場所へ置くとき)
            // frame の小数 … 次のコマとの間。12/28 たけらい「背景のアニメーションがカクつく」：
            //   素材は毎秒60コマで、前はコマ番号を切り捨てていたので、音符がなめらかでも背景だけ60コマのままだった。
            //   同じ部品が次のコマにも続いているときだけ間を作る。部品が入れかわる所（絵の切り替え・くり返しの先頭）は混ぜない
            public void DrawFrame(double frame, float x, float y, float alpha) => DrawFrame(frame, x, y, alpha, false);

            private void DrawFrame(double frame, float x, float y, float alpha, bool firstTime)
            {
                if (alpha <= 0f || frames.Length == 0) return;
                int index = (int)Math.Clamp(frame, 0, frames.Length - 1);
                float part = (float)Math.Clamp(frame - index, 0, 1);
                Command[]? following = part > 0f && index + 1 < frames.Length ? At(index + 1) : null;
                foreach (Command now in At(index))
                {
                    Command command = following != null && now.Next >= 0 ? Between(now, following[now.Next], part) : now;
                    if (command.Color.A == 0) continue;
                    Rectangle destination = command.Destination;
                    destination.X += x;
                    destination.Y += y;
                    Color color = alpha >= 1f ? command.Color : Raylib.ColorAlpha(command.Color, command.Color.A / 255f * alpha);
                    Raylib.DrawTexturePro(command.Texture, command.Source, destination, command.Origin, command.Rotation, color);
                }

                Command[] At(int i) => firstTime && i >= loopStart && i - loopStart < arrival.Length ? arrival[i - loopStart] : frames[i];
            }

            // 2つのコマの間（t = 0〜1）
            private static Command Between(in Command a, in Command b, float t)
            {
                static Rectangle Mix(Rectangle p, Rectangle q, float t) => new(p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t,
                    p.Width + (q.Width - p.Width) * t, p.Height + (q.Height - p.Height) * t);
                float turn = MathF.IEEERemainder(b.Rotation - a.Rotation, 360f);   // -180度と180度の間は近いほうへ回す
                Color color = a.Color;
                color.A = (byte)MathF.Round(a.Color.A + (b.Color.A - a.Color.A) * t);
                return new Command(a.Texture, Mix(a.Source, b.Source, t), Mix(a.Destination, b.Destination, t),
                    Vector2.Lerp(a.Origin, b.Origin, t), a.Rotation + turn * t, color);
            }

            // alpha … 全体の濃さ(0〜1)。背景を切り替えるときにだんだん出す用
            public void Draw(double seconds, float y, float alpha) =>
                DrawFrame(FrameAt(seconds), 0f, y, alpha, seconds * fps < frames.Length);

            // 秒 → コマ番号（小数つき）。最後まで行ったら loopStart からくり返す
            private double FrameAt(double seconds)
            {
                double position = Math.Max(0, seconds) * fps;
                return position < frames.Length ? position : loopStart + (position - loopStart) % (frames.Length - loopStart);
            }

            // still：登場が終わった所（loopStart）の1コマだけを用意する
            public static Aup2Clip Load(string relative, int loopStart, bool still = false)
            {
                var sections = ReadSections(File.ReadAllLines(FullPath(relative)));
                var scene = sections.GetValueOrDefault("scene.0") ?? throw new FormatException("scene.0 がありません");
                float width = Number(scene, "video.width", 1920), height = Number(scene, "video.height", 276);
                float rateScale = Number(scene, "video.scale", 1);
                float fps = rateScale > 0 ? Number(scene, "video.rate", 60) / rateScale : 0;
                if (width <= 0 || height <= 0 || fps <= 0 || fps > 240)
                    throw new FormatException("キャンバスまたはフレームレートが不正です");
                List<TimelineObject> objects = new();
                // 効果 [番号.n] を、部品 [番号] ごとに1回でまとめる
                //   12/25：部品ごとに全部の行を探し直していて、A-Style の「上の背景4」（94万文字）で、曲の始まりが約1秒止まっていた
                Dictionary<string, List<(int Order, Dictionary<string, string> Values)>> effectsOf = new(StringComparer.Ordinal);
                foreach (var (name, values) in sections)
                {
                    int dot = name.IndexOf('.');
                    if (dot <= 0 || !int.TryParse(name.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
                    string owner = name[..dot];
                    if (!effectsOf.TryGetValue(owner, out var list)) effectsOf[owner] = list = new();
                    list.Add((int.Parse(name.AsSpan(dot + 1), CultureInfo.InvariantCulture), values));
                }
                foreach (var (name, values) in sections)
                {
                    if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int id)) continue;
                    if (!values.TryGetValue("frame", out string? range)) continue;
                    string[] ends = range.Split(',');
                    if (ends.Length != 2) throw new FormatException("フレーム範囲が不正です");
                    int first = int.Parse(ends[0], CultureInfo.InvariantCulture);
                    int last = int.Parse(ends[1], CultureInfo.InvariantCulture);
                    if (first < 0 || last < first || last >= 36000)
                        throw new FormatException("フレーム範囲が大きすぎるか不正です");
                    var effects = effectsOf.TryGetValue(name, out var found)
                        ? found.OrderBy(e => e.Order).Select(e => e.Values).ToArray() : Array.Empty<Dictionary<string, string>>();
                    TimelineObject item = TimelineObject.Parse(id, (int)Number(values, "layer", 0), first, last,
                        effects, relative[..relative.LastIndexOf('/')]);
                    objects.Add(item);
                }
                int length = objects.Count == 0 ? 1 : objects.Max(item => item.Last) + 1;
                objects.Sort((a, b) => a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : a.Id.CompareTo(b.Id));
                // 部品ごとに、出ているコマだけを見る（objects の順に足すので、重なる順は変わらない）
                int from = still ? Math.Clamp(loopStart, 0, length - 1) : 0, to = still ? from : length - 1;   // 用意するコマ
                List<Command>?[] building = new List<Command>?[length];
                Dictionary<(int Frame, int Layer, uint Texture), int> starts = new(), finishes = new();   // 部品の始まりと終わり → そのコマの中の番号
                TimelineObject[] groups = objects.Where(item => item.IsGroup).ToArray();
                foreach (TimelineObject item in objects)
                {
                    if (item.Texture is not Texture2D texture) continue;
                    int lastFrame = -2, lastIndex = 0;   // この部品を最後に足したコマと、その中の何番目か
                    ulong lastGroups = 0;
                    bool fades = !item.Transparency.IsSteady;
                    for (int frame = Math.Max(item.First, from); frame <= Math.Min(item.Last, to); frame++)
                    {
                        Matrix3x2 transform = item.Transform(frame);
                        ulong usedGroups = 0;   // かかっている制御。変わった所は、位置が飛ぶことがあるので間を作らない
                        // 下の番号の制御から外側に重ねる。対象レイヤー数=0は、その下の全レイヤー。
                        for (int i = groups.Length - 1; i >= 0; i--)
                        {
                            TimelineObject group = groups[i];
                            if (group.Active(frame) && group.Layer < item.Layer
                                && (group.TargetLayers == 0 || item.Layer <= group.Layer + group.TargetLayers))
                            {
                                transform *= group.Transform(frame);
                                usedGroups = unchecked(usedGroups * 1000003 + (ulong)i + 1);
                            }
                        }
                        float opacity = Math.Clamp(1f - item.Transparency.At(item.Progress(frame)) / 100f, 0f, 1f);
                        if (opacity <= 0 && !fades) continue;   // だんだん出る・消える絵は、透明なコマも残す（次のコマとの間を作るため）
                        Vector2 center = Vector2.Transform(Vector2.Zero, transform) + new Vector2(width / 2, height / 2);
                        float scaleX = new Vector2(transform.M11, transform.M12).Length();
                        float scaleY = new Vector2(transform.M21, transform.M22).Length();
                        if (scaleX < 0.0001f || scaleY < 0.0001f) continue;
                        Rectangle source = item.Source(frame, texture);
                        if (source.Width <= 0 || source.Height <= 0) continue;
                        float angle = MathF.Atan2(transform.M12, transform.M11) * 180f / MathF.PI;
                        float w = source.Width * scaleX, h = source.Height * scaleY;
                        // クリッピング後も画像の元の中心を保ち、残った部分だけを描く。
                        Vector2 origin = new((texture.Width / 2f - source.X) * scaleX,
                            (texture.Height / 2f - source.Y) * scaleY);
                        List<Command> commands = building[frame] ??= new();
                        if (lastFrame == frame - 1 && lastGroups == usedGroups)
                            building[lastFrame]![lastIndex] = building[lastFrame]![lastIndex] with { Next = commands.Count };
                        if (frame == item.First) starts[(frame, item.Layer, texture.Id)] = commands.Count;
                        if (frame == item.Last) finishes[(frame, item.Layer, texture.Id)] = commands.Count;
                        (lastFrame, lastIndex, lastGroups) = (frame, commands.Count, usedGroups);
                        commands.Add(new Command(texture, source, new Rectangle(center.X, center.Y, w, h),
                            origin, angle, Raylib.ColorAlpha(Color.White, opacity)));
                    }
                }
                // 12/29 たけらい「クリアに変わったとき背景がちかちかする」：素材の1つの動きは、いくつもの部品に分かれている。
                //   前は部品のつなぎ目だけ間を作っていなくて、そこで1コマ分止まってから飛んでいた（登場の0.5秒で8回）。
                //   同じ層・同じ絵が続いていて、場所が近ければ、つなぎ目もなめらかにする
                foreach (var ((frame, layer, picture), next) in starts)
                {
                    if (!finishes.TryGetValue((frame - 1, layer, picture), out int index)) continue;
                    Command a = building[frame - 1]![index], b = building[frame]![next];
                    if (a.Next < 0 && Near(a, b)) building[frame - 1]![index] = a with { Next = next };
                }
                Command[][] frames = building.Select(commands => commands?.ToArray() ?? Array.Empty<Command>()).ToArray();
                return still ? new Aup2Clip([frames[from]], fps, 0) : new Aup2Clip(frames, fps, loopStart);
            }

            // つなぎ目として間を作ってよいか。遠くへ飛ぶ・形が大きく変わるのは、素材がわざと切りかえている所
            private static bool Near(in Command a, in Command b) =>
                Vector2.Distance(new(a.Destination.X, a.Destination.Y), new(b.Destination.X, b.Destination.Y)) <= 64f
                && Math.Abs(MathF.IEEERemainder(b.Rotation - a.Rotation, 360f)) <= 30f
                && Math.Abs(a.Destination.Width - b.Destination.Width) <= a.Destination.Width * 0.3f
                && Math.Abs(a.Destination.Height - b.Destination.Height) <= a.Destination.Height * 0.3f;

            private readonly record struct Command(Texture2D Texture, Rectangle Source, Rectangle Destination,
                Vector2 Origin, float Rotation, Color Color, int Next = -1);   // Next … 次のコマの、同じ部品の番号（-1 = 続いていない）

            private sealed class TimelineObject
            {
                public int Id, Layer, First, Last, TargetLayers;
                public bool IsGroup;
                public Texture2D? Texture;
                public Curve X, Y, CenterX, CenterY, Rotation, Transparency, Scale = new(100), Aspect;
                public Curve TiltX, TiltY;   // X軸・Y軸の回転（度）
                public Curve ExtraScale = new(100), ExtraX = new(100), ExtraY = new(100);
                public Curve CropTop, CropBottom, CropLeft, CropRight;
                public bool Active(int frame) => frame >= First && frame <= Last;
                public float Progress(int frame) => Last == First ? 0f : (float)(frame - First) / (Last - First);

                public Matrix3x2 Transform(int frame)
                {
                    float t = Progress(frame);
                    float scale = Scale.At(t) * ExtraScale.At(t) / 10000f;
                    float aspect = Math.Clamp(Aspect.At(t) / 100f, -1f, 1f);
                    float sx = scale * ExtraX.At(t) / 100f * (aspect < 0 ? 1f + aspect : 1f) * Flat(TiltY, t);
                    float sy = scale * ExtraY.At(t) / 100f * (aspect > 0 ? 1f - aspect : 1f) * Flat(TiltX, t);
                    // 「中心」：絵の真ん中から (中心X, 中心Y) の所を軸にして、そこを (X, Y) に置く。
                    //   12/22 たけらい「踊り子の出かたがおかしい」：これを読んでいなくて、A-Style の魚の踊り子（中心Y=315＝足もと）が
                    //   着地してつぶれる所だけ 315px 下に出て、頭しか見えなかった
                    return Matrix3x2.CreateTranslation(-CenterX.At(t), -CenterY.At(t))
                        * Matrix3x2.CreateScale(sx, sy)
                        * Matrix3x2.CreateRotation(Rotation.At(t) * MathF.PI / 180f)
                        * Matrix3x2.CreateTranslation(X.At(t), Y.At(t));
                }

                private static float Flat(Curve tilt, float t) => tilt.IsZero ? 1f : Math.Abs(MathF.Cos(tilt.At(t) * MathF.PI / 180f));

                public Rectangle Source(int frame, Texture2D texture)
                {
                    float t = Progress(frame);
                    float left = Math.Clamp(CropLeft.At(t), 0, texture.Width);
                    float top = Math.Clamp(CropTop.At(t), 0, texture.Height);
                    float right = Math.Clamp(CropRight.At(t), 0, texture.Width - left);
                    float bottom = Math.Clamp(CropBottom.At(t), 0, texture.Height - top);
                    return new Rectangle(left, top, texture.Width - left - right, texture.Height - top - bottom);
                }

                public static TimelineObject Parse(int id, int layer, int first, int last,
                    Dictionary<string, string>[] effects, string directory)
                {
                    TimelineObject result = new() { Id = id, Layer = layer, First = first, Last = last };
                    foreach (var effect in effects)
                    {
                        switch (effect.GetValueOrDefault("effect.name"))
                        {
                            case "画像ファイル":
                                string file = effect.GetValueOrDefault("ファイル", "").Replace('\\', '/');
                                // 作者のPCの絶対パスは使わず、プロジェクトと同じフォルダの画像を使う。
                                string name = file[(file.LastIndexOf('/') + 1)..];
                                if (name.Length > 0) result.Texture = SkinManager.GetTexture(directory + "/" + name);
                                break;
                            case "グループ制御":
                                result.IsGroup = true;
                                result.TargetLayers = (int)Number(effect, "対象レイヤー数", 0);
                                ReadTransform(result, effect);
                                break;
                            case "標準描画":
                                if (effect.GetValueOrDefault("合成モード", "通常") != "通常")
                                    throw new NotSupportedException("通常以外の合成モードは未対応です");
                                ReadTransform(result, effect);
                                result.Transparency = Track(effect, "透明度", 0);
                                result.Aspect = Track(effect, "縦横比", 0);
                                break;
                            case "拡大率":
                                result.ExtraScale = Track(effect, "拡大率", 100);
                                result.ExtraX = Track(effect, "X", 100);
                                result.ExtraY = Track(effect, "Y", 100);
                                break;
                            case "クリッピング":
                                result.CropTop = Track(effect, "上", 0);
                                result.CropBottom = Track(effect, "下", 0);
                                result.CropLeft = Track(effect, "左", 0);
                                result.CropRight = Track(effect, "右", 0);
                                break;
                            case "反転":
                                // 色の反転（輝度・色相）は出せないので、そのまま描く。A-Style の「上の背景5」が一瞬だけ使う。
                                //   12/25：前は読めない効果として、この部品の絵が全部出ていなかった
                                if (Number(effect, "左右反転", 0) != 0 || Number(effect, "上下反転", 0) != 0 || Number(effect, "透明度反転", 0) != 0)
                                    throw new NotSupportedException("左右・上下・透明度の反転は未対応です");
                                break;
                            default:
                                throw new NotSupportedException($"未対応の背景効果: {effect.GetValueOrDefault("effect.name")}");
                        }
                    }
                    return result;
                }

                private static void ReadTransform(TimelineObject target, Dictionary<string, string> effect)
                {
                    // 3D回転は、奥行きなしで「縦・横に縮む」形にする（A-Style の「下の背景4」の桜がひらひら回る。12/25）
                    target.TiltX = Track(effect, "X軸回転", 0);
                    target.TiltY = Track(effect, "Y軸回転", 0);
                    target.X = Track(effect, "X", 0);
                    target.Y = Track(effect, "Y", 0);
                    target.CenterX = Track(effect, "中心X", 0);
                    target.CenterY = Track(effect, "中心Y", 0);
                    target.Rotation = Track(effect, "Z軸回転", 0);
                    target.Scale = Track(effect, "拡大率", 100);
                }
            }

            private readonly struct Curve
            {
                private readonly float from, to, x1, y1, x2, y2;
                private readonly bool ease;
                public bool IsZero => from == 0 && to == 0;
                public bool IsSteady => from == to;
                public Curve(float value) { from = to = value; x1 = y1 = 0; x2 = y2 = 1; ease = false; }
                public Curve(string value)
                {
                    string[] parts = value.Split('|');
                    string[] values = parts[0].Split(',');
                    from = Parse(values[0]);
                    to = values.Length > 1 ? Parse(values[1]) : from;
                    x1 = y1 = 0; x2 = y2 = 1; ease = false;
                    if (values.Length > 2 && values[2] is not ("直線移動" or "直線移動(時間制御)" or "補間移動(時間制御)"))
                        throw new NotSupportedException($"未対応の補間: {values[2]}");
                    if (parts.Length > 1)
                    {
                        string[] handles = parts[1].Split(',');
                        if (handles.Length != 4) throw new FormatException("時間制御のハンドルが不正です");
                        // AviUtl2は両端からのハンドル量を記録する。終点側を(1-x,1-y)へ直す。
                        x1 = Parse(handles[0]); y1 = Parse(handles[1]);
                        x2 = 1f - Parse(handles[2]); y2 = 1f - Parse(handles[3]);
                        ease = true;
                    }
                }
                public float At(float t)
                {
                    if (from == to) return from;
                    t = Math.Clamp(t, 0f, 1f);
                    if (ease)
                    {
                        float low = 0, high = 1;
                        for (int i = 0; i < 14; i++)
                        {
                            float middle = (low + high) * 0.5f;
                            if (Bezier(middle, x1, x2) < t) low = middle;
                            else high = middle;
                        }
                        t = Bezier((low + high) * 0.5f, y1, y2);
                    }
                    return from + (to - from) * t;
                }
                private static float Bezier(float t, float a, float b) =>
                    3f * (1f - t) * (1f - t) * t * a + 3f * (1f - t) * t * t * b + t * t * t;
            }

            private static Curve Track(Dictionary<string, string> values, string key, float fallback) =>
                values.TryGetValue(key, out string? value) ? new Curve(value) : new Curve(fallback);
            private static float Parse(string value)
            {
                float result = float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (!float.IsFinite(result)) throw new FormatException("有限でない数値です");
                return result;
            }
            private static float Number(Dictionary<string, string> values, string key, float fallback) =>
                values.TryGetValue(key, out string? value) ? Parse(value) : fallback;

            private static Dictionary<string, Dictionary<string, string>> ReadSections(string[] lines)
            {
                Dictionary<string, Dictionary<string, string>> sections = new(StringComparer.Ordinal);
                Dictionary<string, string>? current = null;
                foreach (string raw in lines)
                {
                    string line = raw.Trim().TrimStart('\uFEFF');
                    if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
                    if (line.StartsWith('[') && line.EndsWith(']'))
                    {
                        current = new Dictionary<string, string>(StringComparer.Ordinal);
                        sections[line[1..^1]] = current;
                    }
                    else if (current != null)
                    {
                        int equals = line.IndexOf('=');
                        if (equals >= 0) current[line[..equals].Trim()] = line[(equals + 1)..].Trim();
                    }
                }
                return sections;
            }
        }
    }
}

