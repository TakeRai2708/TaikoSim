using TakeTaikoSimulator.Video;
using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Platform;

namespace TakeTaikoSimulator
{
    /// <summary>窓・キー・マウス・時計・画面の入れ替えを、どれで動かすか</summary>
    public enum WindowSystemType { Raylib = 0, Sdl3 = 1 }

    // 窓とキー入力の、ただ1つの入り口（12/27 SDL3 への移行の1段目）
    //   名前と意味は raylib と同じ。SDL3 を選んでいれば SdlWindow、そうでなければ今までどおり raylib に渡す。
    //   絵を描く部分（画像・図形・文字・シェーダー）は、どちらでも raylib のまま（SDL3 の窓の OpenGL に、raylib の rlgl で描く）。
    //   窓・キー・マウス・時計は、Raylib.… を直接呼ばずに、必ずここを通す。
    //     SDL3 のときは raylib の窓が無いので、直接呼ぶと 0 が返ったり、落ちたりする（tools/sdl-window-check が見張る）。
    public static class AppWindow
    {
        /// <summary>この起動で SDL3 を使っているか</summary>
        public static bool IsSdl { get; private set; }

        /// <summary>SDL3 を選んでいるのに raylib で動いている理由（無ければ null）</summary>
        public static string? FallbackReason { get; private set; }

        /// <summary>この環境で SDL3 を選べるか。Windows・スマホは、まだ試していないので選べない</summary>
        public static bool SdlAvailable => OperatingSystem.IsMacOS() && !MobileHost.Active
            && File.Exists(Path.Combine(AppContext.BaseDirectory, "libSDL3.dylib"));

        public static WindowSystemType Active => IsSdl ? WindowSystemType.Sdl3 : WindowSystemType.Raylib;
        public static string Name(WindowSystemType type) => type == WindowSystemType.Sdl3 ? "SDL3（試験中）" : "raylib";

        /// <summary>窓を作る。SDL3 で作れなければ、同じ起動の中で raylib にもどす</summary>
        /// <param name="marker">SDL3 で起動している途中の印のファイル。前の起動が途中で落ちていたら、残っている</param>
        public static void Init(WindowSystemType wanted, int width, int height, string title, string? marker = null)
        {
            if (wanted == WindowSystemType.Sdl3)
            {
                if (!SdlAvailable) FallbackReason = "SDL3 が見つからないため、raylib で起動しました";
                else if (marker != null && File.Exists(marker)) FallbackReason = "前回 SDL3 で起動できなかったため、raylib で起動しました（次回の起動時に再度お試しします）";
                else
                {
                    WriteMarker(marker);
                    string? error = SdlWindow.Open(width, height, title);
                    if (error == null) { IsSdl = true; Console.WriteLine("[窓] SDL3 で動かします"); return; }
                    FallbackReason = $"SDL3 のウィンドウを作成できなかったため、raylib で起動しました（{error}）";
                }
                Console.WriteLine($"[窓] {FallbackReason}");
                DeleteMarker(marker);
            }
            // Mac の Retina：これが無いと、半分の細かさで描いた絵を Mac が2倍に引きのばして、ぼやける（12/26 たけらい「画質悪い気がする」）
            //   Windows は今までどおり（ウィンドウの大きさ＝画素の数）
            if (OperatingSystem.IsMacOS()) Raylib.SetConfigFlags(ConfigFlags.HighDpiWindow);
            Raylib.InitWindow(width, height, title);
            if (Raylib.IsWindowReady()) Raylib.SetExitKey(KeyboardKey.Null);   // Esc で勝手に窓を閉じない（Esc は「戻る」に使う）
        }

        /// <summary>最初の1枚を出せたら呼ぶ（起動の途中の印を消す）</summary>
        public static void FirstFrameShown(string marker) { if (IsSdl) DeleteMarker(marker); }

        private static void WriteMarker(string? path)
        {
            if (path == null) return;
            try { File.WriteAllText(path, "SDL3"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        private static void DeleteMarker(string? path)
        {
            if (path == null) return;
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // ----- 窓 -----
        public static bool IsWindowReady() => IsSdl || Raylib.IsWindowReady();
        public static bool WindowShouldClose() => IsSdl ? SdlWindow.TakeCloseRequest() : Raylib.WindowShouldClose();
        public static void CloseWindow() { if (IsSdl) { SdlWindow.Close(); IsSdl = false; } else Raylib.CloseWindow(); }
        public static bool IsWindowFocused() => IsSdl ? SdlWindow.Focused : Raylib.IsWindowFocused();
        public static bool IsWindowFullscreen() => IsSdl ? SdlWindow.Fullscreen : Raylib.IsWindowFullscreen();
        public static void ToggleFullscreen() { if (IsSdl) SdlWindow.SetFullscreen(!SdlWindow.Fullscreen); else Raylib.ToggleFullscreen(); }

        public static bool IsWindowState(ConfigFlags flag) => !IsSdl ? Raylib.IsWindowState(flag) : flag switch
        {
            ConfigFlags.UndecoratedWindow => SdlWindow.Borderless,
            ConfigFlags.VSyncHint => SdlWindow.VSync,
            _ => false,
        };

        public static void SetWindowState(ConfigFlags flag) { if (IsSdl) SetSdlState(flag, true); else Raylib.SetWindowState(flag); }
        public static void ClearWindowState(ConfigFlags flag) { if (IsSdl) SetSdlState(flag, false); else Raylib.ClearWindowState(flag); }

        private static void SetSdlState(ConfigFlags flag, bool on)
        {
            if (flag == ConfigFlags.UndecoratedWindow) SdlWindow.SetBorderless(on);
            else if (flag == ConfigFlags.VSyncHint) SdlWindow.SetVSync(on);
        }

        public static void SetWindowSize(int width, int height) { if (IsSdl) SdlWindow.SetSize(width, height); else Raylib.SetWindowSize(width, height); }
        public static void SetWindowPosition(int x, int y) { if (IsSdl) SdlWindow.SetPosition(x, y); else Raylib.SetWindowPosition(x, y); }
        public static Vector2 GetWindowPosition() => IsSdl ? SdlWindow.GetPosition() : Raylib.GetWindowPosition();

        /// <summary>窓の中の大きさ（マウスと同じ単位）</summary>
        public static int GetScreenWidth() => IsSdl ? SdlWindow.Width : Raylib.GetScreenWidth();
        public static int GetScreenHeight() => IsSdl ? SdlWindow.Height : Raylib.GetScreenHeight();
        /// <summary>窓の中の、実際の画素の数（Retina だと2倍）</summary>
        public static int GetRenderWidth() => IsSdl ? SdlWindow.PixelWidth : Raylib.GetRenderWidth();
        public static int GetRenderHeight() => IsSdl ? SdlWindow.PixelHeight : Raylib.GetRenderHeight();

        // SDL3 は、いつも「今の窓があるモニター」を見るので、番号は使わない
        public static int GetCurrentMonitor() => IsSdl ? 0 : Raylib.GetCurrentMonitor();
        public static int GetMonitorWidth(int monitor) => IsSdl ? SdlWindow.Monitor().W : Raylib.GetMonitorWidth(monitor);
        public static int GetMonitorHeight(int monitor) => IsSdl ? SdlWindow.Monitor().H : Raylib.GetMonitorHeight(monitor);
        public static int GetMonitorRefreshRate(int monitor) => IsSdl ? (int)MathF.Round(SdlWindow.RefreshRate()) : Raylib.GetMonitorRefreshRate(monitor);
        public static Vector2 GetMonitorPosition(int monitor) => IsSdl ? new(SdlWindow.Monitor().X, SdlWindow.Monitor().Y) : Raylib.GetMonitorPosition(monitor);

        // ----- 時計 -----
        public static double GetTime() => VideoClock.Active ? VideoClock.Time : IsSdl ? SdlWindow.Time : Raylib.GetTime();
        public static float GetFrameTime() => VideoClock.Active ? VideoClock.FrameSeconds : IsSdl ? SdlWindow.FrameTime : Raylib.GetFrameTime();
        public static int GetFPS() => IsSdl ? SdlWindow.Fps : Raylib.GetFPS();
        public static void SetTargetFPS(int fps) { if (IsSdl) SdlWindow.TargetFps = fps; else Raylib.SetTargetFPS(fps); }

        // ----- キー・文字・マウス（KeyPresses も見ること。押した瞬間は、あちらを使う）-----
        // 動画を作っている間（VideoClock.Active）は、動画の中の画面にキーとマウスを渡さない
        public static bool IsKeyDown(KeyboardKey key) => !VideoClock.Active && (IsSdl ? SdlWindow.IsKeyDown((int)key) : (bool)Raylib.IsKeyDown(key));
        public static bool IsKeyPressed(KeyboardKey key) => !VideoClock.Active && (IsSdl ? SdlWindow.IsKeyPressed((int)key) : (bool)Raylib.IsKeyPressed(key));
        public static bool IsKeyPressedRepeat(KeyboardKey key) => !VideoClock.Active && (IsSdl ? SdlWindow.IsKeyRepeated((int)key) : (bool)Raylib.IsKeyPressedRepeat(key));
        public static int GetKeyPressed() => IsSdl ? SdlWindow.NextKey() : Raylib.GetKeyPressed();
        public static int GetCharPressed() => IsSdl ? SdlWindow.NextChar() : Raylib.GetCharPressed();
        public static bool IsMouseButtonDown(MouseButton button) => !VideoClock.Active && (IsSdl ? SdlWindow.IsMouseDown((int)button) : (bool)Raylib.IsMouseButtonDown(button));
        public static bool IsMouseButtonPressed(MouseButton button) => !VideoClock.Active && (IsSdl ? SdlWindow.IsMousePressed((int)button) : (bool)Raylib.IsMouseButtonPressed(button));
        public static Vector2 GetMousePosition() => IsSdl ? SdlWindow.Mouse : Raylib.GetMousePosition();
        public static Vector2 GetMouseDelta() => VideoClock.Active ? Vector2.Zero : IsSdl ? SdlWindow.MouseDelta : Raylib.GetMouseDelta();
        public static float GetMouseWheelMove() => IsSdl ? SdlWindow.Wheel : Raylib.GetMouseWheelMove();
        public static string GetClipboardText() => (IsSdl ? SdlWindow.GetClipboard() : Raylib.GetClipboardText_()) ?? "";
        public static void SetClipboardText(string text) { if (IsSdl) SdlWindow.SetClipboard(text); else Raylib.SetClipboardText(text); }
        public static bool IsFileDropped() => IsSdl ? SdlWindow.HasDroppedFiles : Raylib.IsFileDropped();
        public static string[] GetDroppedFiles() => IsSdl ? SdlWindow.TakeDroppedFiles() : Raylib.GetDroppedFiles();

        // ----- 描く先の切り替え（窓の大きさを使うので、ここを通す）-----
        public static void BeginDrawing() { if (IsSdl) SdlWindow.BeginDrawing(); else Raylib.BeginDrawing(); }
        public static void EndDrawing() { if (IsSdl) SdlWindow.EndDrawing(); else Raylib.EndDrawing(); }
        public static void BeginTextureMode(RenderTexture2D target) { if (IsSdl) SdlWindow.BeginTexture(target); else Raylib.BeginTextureMode(target); }
        public static void EndTextureMode() { if (IsSdl) SdlWindow.EndTexture(); else Raylib.EndTextureMode(); }
        public static void BeginMode2D(Camera2D camera) => Raylib.BeginMode2D(camera);   // 行列だけなので、窓が無くても同じ
        public static void EndMode2D() { if (IsSdl) SdlWindow.EndMode2D(); else Raylib.EndMode2D(); }
        public static void BeginScissorMode(int x, int y, int width, int height) { if (IsSdl) SdlWindow.BeginScissor(x, y, width, height); else Raylib.BeginScissorMode(x, y, width, height); }
        public static void EndScissorMode() => Raylib.EndScissorMode();
    }
}
