using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Graphics
{
    // 1920×1080の論理座標を、実際の画面解像度へ直接描く係
    public static class Screen
    {
        // キャンバスの大きさ(座標は全部この大きさで考える)
        public const int Width = 1920;
        public const int Height = 1080;

        private static RenderTexture2D canvas;
        private static float canvasX, canvasY, canvasScale = 1;
        public static bool IsDrawingCanvas { get; private set; }
        /// <summary>1920×1080 の範囲が、今のキャンバスで何画素か（1枚にまとめておく絵を、同じ細かさで作る用）</summary>
        internal static (int Width, int Height) CanvasPixels => ((int)MathF.Round(Width * canvasScale), (int)MathF.Round(Height * canvasScale));
        public static float TextRasterScale => IsDrawingCanvas ? canvasScale : 1;
        public static Vector2 SnapTextPosition(Vector2 position) => !IsDrawingCanvas ? position : new(
            (MathF.Round(canvasX + position.X * canvasScale) - canvasX) / canvasScale,
            (MathF.Round(canvasY + position.Y * canvasScale) - canvasY) / canvasScale);

        // 11/22：画面が 1920×1080 より小さいとき(ふつうのウィンドウ)は、1920×1080 のまま描いて最後に画面ごと縮める(TaikøNauts と同じ)。
        //   画面の大きさで直接描くと、絵を 0.9 倍などに縮めて描くことになり、
        //   ・数字やゲージのように1枚に何コマも並べた絵で、となりのコマのはしが混ざって黒い線が出る
        //   ・魂ゲージの細い仕切りの太さが場所でちがって、マスの幅がバラバラに見える
        //   ということが起きていた(たけらいの 11/21 のスクショ)。
        //   1920×1080 以上(フルスクリーンなど)は、今までどおり画面の大きさで直接描く(文字がくっきりする)。
        private static bool downscaled;   // true：1920×1080 で描いて、DrawToWindow で縮めて出す

        private static void PrepareCanvas(int width, int height)
        {
            width = Math.Max(1, width); height = Math.Max(1, height);
            if (Platform.MobileHost.Active)
            {
                // 携帯の画面は横長（iPhone）か縦長（iPad）なので、黒帯の分は描かない（12/26：描く画素が iPad 13 で25%、iPhone で18% 減る）
                float fit = Math.Min(width / (float)Width, height / (float)Height);
                width = Math.Max(1, (int)MathF.Round(Width * fit)); height = Math.Max(1, (int)MathF.Round(Height * fit));
            }
            bool shrink = width < Width || height < Height;
            if (shrink) { width = Width; height = Height; }
            // 1080p 等倍と縮小は同じサイズの描画先を使うが、フィルターが異なる。
            if (canvas.Id != 0 && canvas.Texture.Width == width && canvas.Texture.Height == height && shrink == downscaled)
                return;
            downscaled = shrink;
            if (canvas.Texture.Width != width || canvas.Texture.Height != height)
            {
                if (canvas.Id != 0) Raylib.UnloadRenderTexture(canvas);
                canvas = LoadTarget(width, height);
            }
            // 縮めて出すときはなめらかに(Bilinear)。同じ大きさで写すときは1画素ずつそのまま(Point)
            Raylib.SetTextureFilter(canvas.Texture, downscaled ? TextureFilter.Bilinear : TextureFilter.Point);
            canvasScale = Math.Min(width / (float)Width, height / (float)Height);
            canvasX = (width - Width * canvasScale) / 2;
            canvasY = (height - Height * canvasScale) / 2;
        }

        // 描く先の絵を作る。携帯では、使わない奥行きの分（1画素4バイト）を作らない（メモリーと、GPU が毎回読み書きする分が減る）
        internal static unsafe RenderTexture2D LoadTarget(int width, int height)
        {
            if (!Platform.MobileHost.Active) return Raylib.LoadRenderTexture(width, height);
            var target = new RenderTexture2D { Id = Rlgl.LoadFramebuffer() };
            if (target.Id == 0) return Raylib.LoadRenderTexture(width, height);
            target.Texture = new Texture2D { Id = Rlgl.LoadTexture(null, width, height, PixelFormat.UncompressedR8G8B8A8, 1),
                Width = width, Height = height, Format = PixelFormat.UncompressedR8G8B8A8, Mipmaps = 1 };
            target.Depth = new Texture2D { Width = width, Height = height };
            Rlgl.EnableFramebuffer(target.Id);
            Rlgl.FramebufferAttach(target.Id, target.Texture.Id, FramebufferAttachType.ColorChannel0, FramebufferAttachTextureType.Texture2D, 0);
            bool ok = target.Texture.Id != 0 && Rlgl.FramebufferComplete(target.Id);
            Rlgl.DisableFramebuffer();
            if (ok) return target;
            Raylib.UnloadRenderTexture(target);
            return Raylib.LoadRenderTexture(width, height);
        }

        // 描画座標は従来の1920×1080。切り取りだけを実際の描画先の画素へ変換する。
        public static void BeginScissorMode(int x, int y, int width, int height)
        {
            if (!IsDrawingCanvas) { AppWindow.BeginScissorMode(x, y, width, height); return; }
            int left = (int)MathF.Floor(canvasX + x * canvasScale), top = (int)MathF.Floor(canvasY + y * canvasScale);
            int right = (int)MathF.Ceiling(canvasX + (x + width) * canvasScale), bottom = (int)MathF.Ceiling(canvasY + (y + height) * canvasScale);
            AppWindow.BeginScissorMode(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        }
        public static void EndScissorMode() => AppWindow.EndScissorMode();

        // スクロールする所で、上下にはみ出して見えない図形と文字を描かない（1つ描くごとに GPU へ送るので、見えない分も重い。12/25 S25 Ultra の設定が 22 FPS）
        private static float cullTop = float.NegativeInfinity, cullBottom = float.PositiveInfinity;
        public static void BeginCull(float top, float bottom) { cullTop = top; cullBottom = bottom; }
        public static void EndCull() { cullTop = float.NegativeInfinity; cullBottom = float.PositiveInfinity; }
        public static bool IsCulled(float top, float bottom) => bottom < cullTop || top > cullBottom;

        // ウィンドウ設定を反映する予約(描画中に大きさを変えると危ないので、次のフレームの最初にやる)
        private static bool applyRequested = false;

        // スクリーンショットを保存するフォルダ(exeと同じ場所の Screenshots)
        public static string ScreenshotFolder => Configs.DataPaths.Data("Screenshots");

        // スクリーンショットの予約
        private static bool screenshotRequested = false;

        // 準備(ウィンドウを作った後に呼ぶ)
        public static void Init()
        {
            PrepareCanvas(AppWindow.GetRenderWidth(), AppWindow.GetRenderHeight());
            SmoothShapes.Preload(); // 設定を開いた瞬間にシェーダーを準備して止まらないようにする
        }

        // 後片付け
        public static void Unload()
        {
            SmoothShapes.Unload();
            Raylib.UnloadRenderTexture(canvas);
            canvas = default; IsDrawingCanvas = false;
        }

        // ここから先の描画はキャンバスに描かれる
        public static void BeginCanvas() => BeginCanvas(AppWindow.GetRenderWidth(), AppWindow.GetRenderHeight());

        internal static void BeginCanvas(int width, int height)
        {
            PrepareCanvas(width, height);
            AppWindow.BeginTextureMode(canvas);
            drawTarget = canvas.Id;
            AppWindow.BeginMode2D(new Camera2D { Offset = new(canvasX, canvasY), Target = Vector2.Zero, Rotation = 0, Zoom = canvasScale });
            IsDrawingCanvas = true;
        }

        private static uint drawTarget;   // 今描いている先

        // GPU の絵を読み返す。描いている途中で Raylib.LoadImageFromTexture を直接使わないこと：
        //   OpenGL ES（DirectX 11 の ANGLE・スマホ）では、読んだあと描く先がウィンドウに変わって、そのコマの残りの絵がキャンバスに入らない
        //   （12/31 動画の1コマ目だけ、レーンや太鼓が無かった。ふだんの画面でも1コマ欠けていたはず）。描いていた先に戻す
        internal static Image ReadTexture(Texture2D texture)
        {
            Image image = Raylib.LoadImageFromTexture(texture);
            if (IsDrawingCanvas && drawTarget != 0) Rlgl.EnableFramebuffer(drawTarget);
            return image;
        }

        // 別の絵（16:9。1920×1080 より大きければ、その細かさで描く）に1枚描く（動画のコマ。Video/ReplayVideo.cs）。描画の外で呼ぶ
        internal static void DrawTo(RenderTexture2D target, Action draw)
        {
            var (x, y, scale) = (canvasX, canvasY, canvasScale);
            (canvasX, canvasY, canvasScale) = (0f, 0f, target.Texture.Height / (float)Height);
            AppWindow.BeginTextureMode(target);
            drawTarget = target.Id;
            AppWindow.BeginMode2D(new Camera2D { Zoom = canvasScale });
            IsDrawingCanvas = true;
            try
            {
                Raylib.ClearBackground(Color.Black);
                draw();
            }
            finally
            {
                AppWindow.EndMode2D();
                IsDrawingCanvas = false;
                AppWindow.EndTextureMode();
                (canvasX, canvasY, canvasScale) = (x, y, scale);
            }
        }

        // キャンバスへの描画を終わる
        public static void EndCanvas()
        {
            AppWindow.EndMode2D();
            IsDrawingCanvas = false;
            // ClearBackgroundを使う画面でも、16:9の外は黒帯にする。
            int left = (int)MathF.Floor(canvasX), top = (int)MathF.Floor(canvasY);
            if (left > 0)
            {
                Raylib.DrawRectangle(0, 0, left, canvas.Texture.Height, Color.Black);
                int right = (int)MathF.Ceiling(canvasX + Width * canvasScale);
                Raylib.DrawRectangle(right, 0, canvas.Texture.Width - right, canvas.Texture.Height, Color.Black);
            }
            if (top > 0)
            {
                Raylib.DrawRectangle(0, 0, canvas.Texture.Width, top, Color.Black);
                int bottom = (int)MathF.Ceiling(canvasY + Height * canvasScale);
                Raylib.DrawRectangle(0, bottom, canvas.Texture.Width, canvas.Texture.Height - bottom, Color.Black);
            }
            AppWindow.EndTextureMode();
        }

        // キャンバスをウィンドウに表示する(縦横比が合わないときは黒帯)
        public static void DrawToWindow()
        {
            // RenderTexture は上下が逆さまに保存されているので、高さをマイナスにして反転する
            Rectangle source = new Rectangle(0, 0, canvas.Texture.Width, -canvas.Texture.Height);
            Rectangle dest = new Rectangle(0, 0, AppWindow.GetScreenWidth(), AppWindow.GetScreenHeight());
            if (downscaled)
            {
                // 1920×1080 のキャンバスを、縦横比を保って真ん中に縮めて出す(まわりの黒帯は Game が先に塗っている)
                GetViewport(out float vx, out float vy, out float vscale);
                dest = new Rectangle(vx, vy, Width * vscale, Height * vscale);
            }
            else if (Platform.MobileHost.Active)   // 絵は表示する大きさちょうど。画素の境目に合わせて、真ん中に置く
                dest = new Rectangle((AppWindow.GetScreenWidth() - canvas.Texture.Width) / 2, (AppWindow.GetScreenHeight() - canvas.Texture.Height) / 2, canvas.Texture.Width, canvas.Texture.Height);

            // キャンバスの色(RGB)をそのまま写す。キャンバスの透明度(A)は使わない。
            //   半透明の絵(フェード中の光・顔など)をふつうの合成でキャンバスに描くと、
            //   色は正しく混ざるのに、キャンバスの A だけが 1 より小さくなってしまう
            //   (例：50% で描くと A = 0.5×0.5 + 1×0.5 = 0.75)。
            //   そのまま A を使って黒いウィンドウに描くと、その分だけ暗く見えていた(魂ゲージの光の途中など)。
            //   そこで「元の色 × 1 ＋ 下の色 × 0」で写して、A を無視する。
            const int GlZero = 0; // OpenGL の GL_ZERO
            Rlgl.SetBlendFactorsSeparate(Rlgl.ONE, GlZero, Rlgl.ONE, GlZero, Rlgl.FUNC_ADD, Rlgl.FUNC_ADD);
            Raylib.BeginBlendMode(BlendMode.CustomSeparate);
            Raylib.DrawTexturePro(canvas.Texture, source, dest, Vector2.Zero, 0f, Color.White);
            Raylib.EndBlendMode();
        }

        // マウスの位置をキャンバスの座標(1920×1080)に変換して返す
        public static Vector2 GetMousePosition()
        {
            Vector2 mouse = AppWindow.GetMousePosition();
            // Mac のフルスクリーン：raylib の画面の大きさは画素の数、マウスは Mac の座標（Retina だと半分）なので、そろえる
            if (OperatingSystem.IsMacOS() && !AppWindow.IsSdl && AppWindow.IsWindowFullscreen())
            {
                int points = AppWindow.GetMonitorWidth(AppWindow.GetCurrentMonitor());
                if (points > 0) mouse *= AppWindow.GetScreenWidth() / (float)points;
            }
            GetViewport(out float x, out float y, out float scale);
            return new Vector2((mouse.X - x) / scale, (mouse.Y - y) / scale);
        }

        // ウィンドウ設定の反映を予約する
        public static void RequestApply()
        {
            applyRequested = true;
        }

        // 予約されていたら反映する(Game が毎フレーム最初に呼ぶ)
        public static void ApplyIfRequested()
        {
            if (!applyRequested) return;
            applyRequested = false;
            ApplyWindowMode();
        }

        // ウィンドウ設定を全部反映する(起動時に呼ぶ)
        public static void ApplyWindowSettings()
        {
            ApplyWindowMode();
            ApplyFrameSettings();
        }

        // 解像度とフルスクリーンを反映する
        //   11/8：OpenTaiko と同じ「枠ありのウィンドウ」か「本物のフルスクリーン」の2つだけにした。
        //   前は自前のボーダーレス（枠なしで画面とぴったり同じ大きさ）もあったけど、
        //   Windows がそれをフルスクリーンのゲームあつかいして、画面の出し方を特別な近道に切りかえるらしく、
        //   Claude の操作で撮るスクショが古い画面のままになったり、クリックが「デスクトップ」あつかいになったりした（推測。11/8 の調べもの）。
        //   OpenTaiko（Silk.NET + GLFW）にも自前のボーダーレスは無い。
        public static void ApplyWindowMode()
        {
            if (Platform.MobileHost.Active) return;   // スマホは、いつも画面いっぱい
            GameConfig game = ConfigManager.Game;
            Diagnostics.DebugLog.Event("画面の設定", $"ウィンドウ {game.WindowWidth}×{game.WindowHeight}　フルスクリーン {game.Fullscreen}");

            // 1. いったん普通の枠ありウィンドウに戻す（前のバージョンの枠なし・Raylib のボーダーレスも外す）
            if (AppWindow.IsWindowFullscreen()) AppWindow.ToggleFullscreen();
            if (AppWindow.IsWindowState(ConfigFlags.BorderlessWindowMode)) Raylib.ToggleBorderlessWindowed();
            if (AppWindow.IsWindowState(ConfigFlags.UndecoratedWindow)) AppWindow.ClearWindowState(ConfigFlags.UndecoratedWindow);

            int monitor = AppWindow.GetCurrentMonitor();
            int monitorWidth = AppWindow.GetMonitorWidth(monitor), monitorHeight = AppWindow.GetMonitorHeight(monitor);

            if (game.Fullscreen)
            {
                // 2. 本物のフルスクリーン。解像度はモニターのまま（切り替えない）
                //    モニターの解像度を切り替えるのは、落ちたり画面が真っ暗のまま戻らなかったりしやすいので、やらない。
                //    1920×1080 のキャンバスを、モニターの大きさに合わせて表示する（DrawToWindow）
                AppWindow.SetWindowSize(monitorWidth, monitorHeight);
                AppWindow.ToggleFullscreen();
                return;
            }

            int width = game.WindowWidth, height = game.WindowHeight;

            // 3. モニターと同じ大きさ(以上)のウィンドウ → 枠なしでモニターにぴったり重ねる（OpenTaiko の「ボーダーレス」と同じ）
            //    11/22：枠ありのまま 1920×1080 にすると、Windows がタイトルバーのぶん高さを縮めて(左右に帯)、タスクバーも上に乗った。
            //    TaikøNauts の「ウィンドウで 1920×1080 にするとフルスクリーンっぽく出る」に合わせる。
            //    ※ 11/8 に自前のボーダーレスをやめたのは、Claude の画面操作（スクショ・クリック）がおかしくなったから。
            //      それが起きるのはこの大きさのときだけ。困ったらウィンドウを小さくすればいい
            if (width >= monitorWidth && height >= monitorHeight)
            {
                AppWindow.SetWindowState(ConfigFlags.UndecoratedWindow);
                AppWindow.SetWindowSize(monitorWidth, monitorHeight);
                System.Numerics.Vector2 origin = AppWindow.GetMonitorPosition(monitor);
                AppWindow.SetWindowPosition((int)origin.X, (int)origin.Y);
                return;
            }

            // 4. ふつうの枠ありのウィンドウ。モニターに入りきらない大きさなら、入る大きさ（16:9）まで小さくする
            //    （タイトルバーとタスクバーのぶん、上下に少し余白を取る）
            int maxWidth = monitorWidth - 16, maxHeight = monitorHeight - 100;
            if (width > maxWidth || height > maxHeight)
            {
                float fit = Math.Min((float)maxWidth / width, (float)maxHeight / height);
                width = Math.Max(640, (int)(width * fit));
                height = Math.Max(360, (int)(height * fit));
            }
            AppWindow.SetWindowSize(width, height);
            CenterWindow();
        }

        // 垂直同期と目標フレームレートを反映する
        public static void ApplyFrameSettings()
        {
            if (Platform.MobileHost.Active) { AppWindow.SetTargetFPS(0); return; }   // スマホは画面の速さ（120Hz など）に合わせて待つ
            GameConfig game = ConfigManager.Game;

            if (game.VSync) AppWindow.SetWindowState(ConfigFlags.VSyncHint);
            else AppWindow.ClearWindowState(ConfigFlags.VSyncHint);

            appliedFps = FrameLimit(game.TargetFps, game.VSync);
            AppWindow.SetTargetFPS(appliedFps); // 0 は無制限
        }

        private static int appliedFps;

        // Mac で「無制限」のときは、モニターの速さに合わせて上限をかける（60Hz → 2倍の 120、120Hz 以上 → 同じ数）。
        //   Mac は、画面に出せる速さより多く描くと、EndDrawing の中で不規則に待たされる。60Hz の画面では平均 119 FPS のまま、
        //   間隔が 7ms と 14ms を行ったり来たりしていた（PDCA-20261226-02）。先に上限をかけると、同じ 119 FPS で 8.3ms にそろう。
        //   165Hz の画面で2倍（330）にすると、出し切れずに無制限と同じようにばらついた。
        //   数字を自分で決めているとき・垂直同期のとき・Mac 以外は、設定のまま。
        private static int FrameLimit(int target, bool vsync)
        {
            if (!OperatingSystem.IsMacOS() || target != 0 || vsync) return target;
            int hz = Math.Max(0, AppWindow.GetMonitorRefreshRate(AppWindow.GetCurrentMonitor()));   // 分からないとき（0）は無制限のまま
            return hz < 120 ? hz * 2 : hz;
        }

        // 窓を別のモニターに動かしたら、上限も合わせる（Mac だけ。Game が1秒ごとに呼ぶ）
        public static void FollowMonitor()
        {
            if (!OperatingSystem.IsMacOS()) return;
            if (FrameLimit(ConfigManager.Game.TargetFps, ConfigManager.Game.VSync) != appliedFps) ApplyFrameSettings();
        }

        // スクリーンショットを予約する（このコマを描き終わったら撮る）
        public static void RequestScreenshot() => screenshotRequested = true;

        // 今見えている絵（ひとつ前に描き終わったコマ）を、すぐ撮る。
        //   このあと同じコマで暗くなったり次の画面に変わったりしても、写るのは今の画面
        public static void TakeScreenshotNow(string name)
        {
            string fileName = $"{name}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
            Image image = Raylib.LoadImageFromTexture(canvas.Texture);
            savingScreenshots.Add(Task.Run(() => SaveScreenshot(image, fileName)));
        }
        private static readonly List<Task<string>> savingScreenshots = new();

        // 予約されていたら、実解像度のキャンバスを画像で保存する(EndCanvas の後に毎フレーム呼ぶ)
        //   絵を受け取るのはここで、PNG にして書くのは裏でやる（12/29。前は書き終わるまで画面が止まっていた）。
        //   書き終わったら結果のメッセージを返す。無ければ null
        public static string? SaveScreenshotIfRequested()
        {
            if (screenshotRequested)
            {
                screenshotRequested = false;
                TakeScreenshotNow("TaikoSim");
            }
            for (int i = 0; i < savingScreenshots.Count; i++)
            {
                if (!savingScreenshots[i].IsCompleted) continue;
                string message = savingScreenshots[i].Result;
                savingScreenshots.RemoveAt(i);
                return message;
            }
            return null;
        }

        // 終わるとき：書いている途中のものを最後まで待つ
        public static void WaitForScreenshots()
        {
            Task.WaitAll(savingScreenshots.ToArray<Task>(), 5000);
            savingScreenshots.Clear();
        }

        private static unsafe string SaveScreenshot(Image image, string fileName)
        {
            try
            {
                Raylib.ImageFlipVertical(ref image); // RenderTexture は上下逆さまなので戻す
                // 透明度(A)は捨てて、色だけで保存する(画面に出しているのと同じ見え方にする)
                Raylib.ImageFormat(ref image, PixelFormat.UncompressedR8G8B8);
                // raylib に場所を渡すと、日本語の入った名前で書けないことがあるので、PNG の中身だけ作ってもらって自分で書く
                int size = 0;
                byte* png;
                fixed (byte* type = ".png\0"u8) png = Raylib.ExportImageToMemory(image, (sbyte*)type, &size);
                if (png == null || size <= 0) return "スクリーンショットの保存に失敗しました";
                try
                {
                    Directory.CreateDirectory(ScreenshotFolder);
                    using FileStream file = File.Create(Path.Combine(ScreenshotFolder, fileName));
                    file.Write(new ReadOnlySpan<byte>(png, size));
                }
                finally { Raylib.MemFree(png); }
                if (Platform.MobileHost.SavePicture is { } save)   // スマホ：「写真」に入れて、元のファイルは消す
                {
                    string full = Path.Combine(ScreenshotFolder, fileName);
                    if (!save(full)) return "スクリーンショットを「写真」に保存できませんでした";
                    return "結果の画面を「写真」に保存しました";
                }
                Console.WriteLine($"[スクショ] {fileName}");
                return "スクリーンショットを保存しました";
            }
            // 書けない場所・いっぱいのディスクでも、ゲームは続ける
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"スクリーンショットを保存できませんでした：{ex.Message}"; }
            finally { Raylib.UnloadImage(image); }
        }

        // ファイル名に使える形にする（使えない字は _ に。長い曲名は切る）
        internal static string FileNamePart(string text, int maxLength = 60)
        {
            var name = new System.Text.StringBuilder();
            foreach (System.Text.Rune rune in text.EnumerateRunes())
            {
                if (name.Length + rune.Utf16SequenceLength > maxLength) break;
                name.Append(rune.Value < 32 || "<>:\"/\\|?*".Contains((char)Math.Min(rune.Value, 0xFFFF)) ? "_" : rune.ToString());
            }
            string result = name.ToString().Trim(' ', '.');
            return result.Length > 0 ? result : "曲名なし";
        }

        // ウィンドウを画面の真ん中に移動する
        public static void CenterWindow()
        {
            int monitor = AppWindow.GetCurrentMonitor();
            int monitorWidth = AppWindow.GetMonitorWidth(monitor);
            int monitorHeight = AppWindow.GetMonitorHeight(monitor);

            // 絵の部分(タイトルバーを除く)の左上を決める。モニターが2枚以上でも、今のモニターの中に置く
            System.Numerics.Vector2 origin = AppWindow.GetMonitorPosition(monitor);
            int x = (int)origin.X + Math.Max(0, (monitorWidth - AppWindow.GetScreenWidth()) / 2);
            int y = (int)origin.Y + Math.Max(0, (monitorHeight - AppWindow.GetScreenHeight()) / 2);
            AppWindow.SetWindowPosition(x, y);
        }

        // キャンバスの座標(1920×1080)を、ウィンドウの中の座標に変換して返す(GetMousePosition の逆)
        // 日本語入力の候補の一覧を出す場所に使う
        public static Vector2 CanvasToWindow(Vector2 point)
        {
            GetViewport(out float x, out float y, out float scale);
            return new Vector2(x + point.X * scale, y + point.Y * scale);
        }

        // キャンバスをウィンドウのどこに、何倍で表示するか計算する
        private static void GetViewport(out float x, out float y, out float scale)
        {
            float windowWidth = AppWindow.GetScreenWidth();
            float windowHeight = AppWindow.GetScreenHeight();

            // 縦と横で、はみ出さない方の倍率を使う
            scale = Math.Min(windowWidth / Width, windowHeight / Height);

            // 真ん中に寄せる
            x = (windowWidth - Width * scale) / 2f;
            y = (windowHeight - Height * scale) / 2f;
        }
    }
}

