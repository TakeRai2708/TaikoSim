using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Raylib_cs;

namespace TakeTaikoSimulator.Platform
{
    // SDL3 の窓とキー入力（12/27）。AppWindow だけが使う。メインのスレッドだけで動かす。
    //   raylib の窓（GLFW）は作らない。SDL3 が作った OpenGL を rlgl（raylib の描く部分）に渡して、絵は今までどおり raylib で描く。
    //   このとき raylib は窓の大きさを知らないので、描く先の切り替え・画面の入れ替え・時計は、こっちで持つ。
    internal static unsafe class SdlWindow
    {
        private const string Lib = "SDL3";   // 実行ファイルの横の libSDL3.dylib
        private const int KeyCount = 512, MouseButtons = 8;

        private static nint window, context;
        private static bool closeRequested;

        public static int Width { get; private set; }
        public static int Height { get; private set; }
        public static int PixelWidth { get; private set; }
        public static int PixelHeight { get; private set; }
        public static bool Focused { get; private set; }
        public static bool Fullscreen { get; private set; }
        public static bool Borderless { get; private set; }

        // ===== 窓 =====

        /// <summary>窓を作る。できたら null、できなければ理由（片付けも済ませて返す）</summary>
        public static string? Open(int width, int height, string title)
        {
            try
            {
                SDL_SetHint("SDL_NO_SIGNAL_HANDLERS", "1");              // Ctrl+C は .NET が受け取る
                SDL_SetHint("SDL_MAC_SCROLL_MOMENTUM", "1");             // トラックパッドの、指を離したあとの流れ（raylib と同じ）
                SDL_SetHint("SDL_MOUSE_FOCUS_CLICKTHROUGH", "1");        // 後ろにある窓を押したクリックも数える（raylib と同じ）
                SDL_SetHint("SDL_VIDEO_MAC_FULLSCREEN_SPACES", "0");     // 別のデスクトップに移らない全画面（raylib と同じ）
                if (!SDL_Init(InitVideo)) return Fail("SDL_Init");

                SDL_GL_SetAttribute(GlContextMajor, 3);
                SDL_GL_SetAttribute(GlContextMinor, 3);
                SDL_GL_SetAttribute(GlContextProfile, 1);   // Core
                SDL_GL_SetAttribute(GlContextFlags, 2);     // Forward compatible（Mac の OpenGL 3.3 に要る）
                window = SDL_CreateWindow(title, width, height, FlagOpenGL | FlagHighDensity);
                if (window == 0) return Fail("SDL_CreateWindow");
                context = SDL_GL_CreateContext(window);
                if (context == 0) return Fail("SDL_GL_CreateContext");
                if (!SDL_GL_MakeCurrent(window, context)) return Fail("SDL_GL_MakeCurrent");

                nint library = NativeLibrary.Load(Lib, typeof(SdlWindow).Assembly, null);
                Refresh();
                Rlgl.LoadExtensions((void*)NativeLibrary.GetExport(library, "SDL_GL_GetProcAddress"));
                Rlgl.GlInit(PixelWidth, PixelHeight);
                SDL_SetWindowMinimumSize(window, 320, 180);
                SDL_RaiseWindow(window);
                SetupViewport();
                SetVSync(false);
                lastFrameEnd = nextFrame = Stopwatch.GetTimestamp();
                Poll();
                return null;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                window = context = 0;
                return ex.GetType().Name;
            }
        }

        private static string Fail(string what)
        {
            string message = $"{what}: {Marshal.PtrToStringUTF8(SDL_GetError())}";
            Destroy();
            return message;
        }

        public static void Close()
        {
            Rlgl.GlClose();
            Destroy();
        }

        private static void Destroy()
        {
            if (context != 0) SDL_GL_DestroyContext(context);
            if (window != 0) SDL_DestroyWindow(window);
            context = window = 0;
            SDL_Quit();
        }

        // 窓の大きさ・状態を読み直す
        private static void Refresh()
        {
            int w, h, pw, ph;
            SDL_GetWindowSize(window, &w, &h);
            SDL_GetWindowSizeInPixels(window, &pw, &ph);
            (Width, Height, PixelWidth, PixelHeight) = (Math.Max(1, w), Math.Max(1, h), Math.Max(1, pw), Math.Max(1, ph));
            ulong flags = SDL_GetWindowFlags(window);
            Focused = (flags & FlagInputFocus) != 0;
            Fullscreen = (flags & FlagFullscreen) != 0;
            Borderless = (flags & FlagBorderless) != 0;
        }

        // 窓の変更は少し遅れて終わることがあるので、終わるのを待ってから読み直す
        private static void Changed() { SDL_SyncWindow(window); Refresh(); }

        public static void SetFullscreen(bool on) { SDL_SetWindowFullscreen(window, on); Changed(); }
        public static void SetBorderless(bool on) { SDL_SetWindowBordered(window, !on); Changed(); }
        public static void SetSize(int width, int height) { SDL_SetWindowSize(window, width, height); Changed(); }
        public static void SetPosition(int x, int y) { SDL_SetWindowPosition(window, x, y); Changed(); }
        public static Vector2 GetPosition() { int x, y; SDL_GetWindowPosition(window, &x, &y); return new(x, y); }

        public static Rect Monitor()
        {
            Rect bounds;
            return SDL_GetDisplayBounds(SDL_GetDisplayForWindow(window), &bounds) ? bounds : new Rect { W = Width, H = Height };
        }

        /// <summary>閉じるボタン・Cmd+Q が押されたか（読んだら消える。raylib と同じ）</summary>
        public static bool TakeCloseRequest() { bool value = closeRequested; closeRequested = false; return value; }

        // ===== 時計と、画面の入れ替え =====

        private static readonly long started = Stopwatch.GetTimestamp();
        private static long lastFrameEnd, nextFrame;
        private static readonly float[] frameTimes = new float[30];
        private static int frameIndex;

        public static double Time => Stopwatch.GetElapsedTime(started).TotalSeconds;
        public static float FrameTime { get; private set; }
        public static int Fps { get { float sum = frameTimes.Sum(); return sum > 0 ? (int)MathF.Round(frameTimes.Count(t => t > 0) / sum) : 0; } }
        public static int TargetFps { get; set; }
        public static bool VSync { get; private set; }

        public static void SetVSync(bool on) => VSync = SDL_GL_SetSwapInterval(on ? 1 : 0) && on;

        public static void EndDrawing()
        {
            Rlgl.DrawRenderBatchActive();
            SDL_GL_SwapWindow(window);
            if (TargetFps > 0 && !(VSync && TargetFps >= RefreshRate() - 1)) WaitForNextFrame();
            else nextFrame = Stopwatch.GetTimestamp();

            long now = Stopwatch.GetTimestamp();
            FrameTime = (float)((now - lastFrameEnd) / (double)Stopwatch.Frequency);
            lastFrameEnd = now;
            frameTimes[frameIndex++ % frameTimes.Length] = FrameTime;
            Poll();
        }

        // 上限の FPS：「前の予定＋1枚ぶん」まで待つ。待ちすぎた分が次に残らないので、平均がぴったりになる
        //   raylib は毎回「描き終わってから」数え直すので、60 にすると 58.4 FPS になっていた（12/26 の試作で測った）
        private static void WaitForNextFrame()
        {
            long period = Stopwatch.Frequency / TargetFps, now = Stopwatch.GetTimestamp();
            nextFrame += period;
            if (now > nextFrame + period || nextFrame > now + period) { nextFrame = Math.Max(now, Math.Min(nextFrame, now + period)); }   // 大きく遅れた・上限を変えた
            double left = (nextFrame - now) * 1000.0 / Stopwatch.Frequency;
            if (left > 2) Thread.Sleep((int)(left - 1.5));   // Sleep は少し寝すぎるので、手前で起きて、残りは回して待つ
            while (Stopwatch.GetTimestamp() < nextFrame) Thread.SpinWait(20);
        }

        private static float RefreshRate()
        {
            DisplayMode* mode = SDL_GetCurrentDisplayMode(SDL_GetDisplayForWindow(window));
            return mode != null && mode->RefreshRate > 0 ? mode->RefreshRate : 60f;
        }

        // ===== 描く先の切り替え（raylib の同じ名前の関数と同じ中身。窓の大きさだけ、こっちのを使う）=====

        private static int targetHeight;   // 描く先が画像のとき、その高さ。窓なら 0

        private static void SetupViewport()
        {
            Rlgl.Viewport(0, 0, PixelWidth, PixelHeight);
            Rlgl.SetFramebufferWidth(PixelWidth);
            Rlgl.SetFramebufferHeight(PixelHeight);
            Project(PixelWidth, PixelHeight);
            ScaleToPixels();
        }

        private static void Project(int width, int height)
        {
            Rlgl.MatrixMode(MatrixMode.Projection);
            Rlgl.LoadIdentity();
            Rlgl.Ortho(0, width, height, 0, 0, 1);
            Rlgl.MatrixMode(MatrixMode.ModelView);
            Rlgl.LoadIdentity();
        }

        private static void ScaleToPixels() => Rlgl.Scalef(PixelWidth / (float)Width, PixelHeight / (float)Height, 1);

        public static void BeginDrawing() => SetupViewport();

        public static void BeginTexture(RenderTexture2D target)
        {
            Rlgl.DrawRenderBatchActive();
            int width = target.Texture.Width, height = targetHeight = target.Texture.Height;
            Rlgl.EnableFramebuffer(target.Id);
            Rlgl.Viewport(0, 0, width, height);
            Rlgl.SetFramebufferWidth(width);
            Rlgl.SetFramebufferHeight(height);
            Project(width, height);
        }

        public static void EndTexture()
        {
            Rlgl.DrawRenderBatchActive();
            Rlgl.DisableFramebuffer();
            targetHeight = 0;
            SetupViewport();
        }

        public static void EndMode2D()
        {
            Rlgl.DrawRenderBatchActive();
            Rlgl.LoadIdentity();
            if (targetHeight == 0) ScaleToPixels();
        }

        public static void BeginScissor(int x, int y, int width, int height)
        {
            Rlgl.DrawRenderBatchActive();
            Rlgl.EnableScissorTest();
            if (targetHeight > 0) { Rlgl.Scissor(x, targetHeight - (y + height), width, height); return; }
            float sx = PixelWidth / (float)Width, sy = PixelHeight / (float)Height;
            Rlgl.Scissor((int)(x * sx), (int)(PixelHeight - (y + height) * sy), (int)(width * sx), (int)(height * sy));
        }

        // ===== キー・文字・マウス =====

        private static readonly bool[] down = new bool[KeyCount], pressed = new bool[KeyCount], repeated = new bool[KeyCount];
        private static readonly bool[] mouseDown = new bool[MouseButtons], mousePressed = new bool[MouseButtons];
        private static readonly Queue<int> keys = new(), chars = new();
        private static readonly List<string> dropped = new();
        private static bool composing;

        public static Vector2 Mouse { get; private set; }
        public static Vector2 MouseDelta { get; private set; }
        public static float Wheel { get; private set; }

        /// <summary>日本語入力の、変換中の文字（空なら変換していない）とカーソルの位置</summary>
        public static Action<string, int>? CompositionChanged { get; set; }
        /// <summary>変換して確定した文字</summary>
        public static Action<string>? CompositionCommitted { get; set; }

        private static bool Get(bool[] state, int index) => (uint)index < (uint)state.Length && state[index];
        public static bool IsKeyDown(int key) => Get(down, key);
        public static bool IsKeyPressed(int key) => Get(pressed, key);
        public static bool IsKeyRepeated(int key) => Get(repeated, key);
        public static bool IsMouseDown(int button) => Get(mouseDown, button);
        public static bool IsMousePressed(int button) => Get(mousePressed, button);
        public static int NextKey() => keys.TryDequeue(out int key) ? key : 0;
        public static int NextChar() => chars.TryDequeue(out int c) ? c : 0;
        public static bool HasDroppedFiles => dropped.Count > 0;
        public static string[] TakeDroppedFiles() { string[] files = dropped.ToArray(); dropped.Clear(); return files; }

        /// <summary>
        /// 毎フレーム、画面の Update のあとに呼ぶ。日本語も打てる欄にいる間だけ、日本語入力を使えるようにする
        /// （演奏中は切れているので、太鼓のキーが変換に取られない。数字だけの欄も切れたままで、押したキーの字がそのまま入る）
        /// </summary>
        /// <param name="wanted">日本語も打てる欄にいるか</param>
        /// <param name="area">欄の場所（窓の中の座標）。変換の候補が、ここに重ならないように出る</param>
        public static void UpdateTextInput(bool wanted, Rectangle area, float caretX)
        {
            if (wanted != SDL_TextInputActive(window))
            {
                if (wanted) SDL_StartTextInput(window);
                else { CancelComposition(); SDL_StopTextInput(window); }
            }
            if (!wanted) return;
            var rect = new Rect { X = (int)area.X, Y = (int)area.Y, W = (int)area.Width, H = (int)area.Height };
            SDL_SetTextInputArea(window, &rect, (int)(caretX - area.X));
        }

        /// <summary>変換をやめる（変換中の文字は消える）</summary>
        public static void CancelComposition()
        {
            if (!composing) return;
            SDL_ClearComposition(window);
            SetComposition("", 0);
        }

        private static void SetComposition(string text, int cursor)
        {
            composing = text.Length > 0;
            CompositionChanged?.Invoke(text, cursor);
        }

        // たまっているイベントを全部受け取る（1フレームに1回、画面を入れ替えたあと）
        private static void Poll()
        {
            Array.Clear(pressed); Array.Clear(repeated); Array.Clear(mousePressed);
            keys.Clear(); chars.Clear();
            Wheel = 0;
            Vector2 before = Mouse;
            bool wasComposing = composing;   // 確定すると「変換中の文字が空」→「文字」の順に届くので、このフレームに変換していたかで見分ける
            bool textInput = SDL_TextInputActive(window);

            Event e;
            while (SDL_PollEvent(&e))
            {
                switch (e.Type)
                {
                    case EventQuit: case EventCloseRequested: closeRequested = true; break;
                    case EventKeyDown:
                        // 変換中のキー（決定の Enter・消す・矢印）は、日本語入力のもの。ゲームには渡さない
                        if (composing || MapKey(e.Scancode) is not KeyboardKey key) break;
                        if (!textInput && KeyChar(e.Scancode, e.Modifiers) is int typed) chars.Enqueue(typed);
                        if (e.Repeat != 0) { repeated[(int)key] = true; break; }
                        down[(int)key] = pressed[(int)key] = true;
                        keys.Enqueue((int)key);
                        break;
                    case EventKeyUp:
                        if (MapKey(e.Scancode) is KeyboardKey up) down[(int)up] = false;
                        break;
                    case EventTextEditing:
                        string editing = Marshal.PtrToStringUTF8(e.Text) ?? "";
                        SetComposition(editing, Utf16Index(editing, e.EditStart));
                        wasComposing |= composing;
                        break;
                    case EventTextInput:
                        string text = Marshal.PtrToStringUTF8(e.Text) ?? "";
                        if (wasComposing && CompositionCommitted != null) { SetComposition("", 0); CompositionCommitted(text); }
                        else foreach (Rune rune in text.EnumerateRunes()) chars.Enqueue(rune.Value);
                        break;
                    case EventMouseMotion: Mouse = new(e.MotionX, e.MotionY); break;
                    case EventMouseDown: case EventMouseUp:
                        Mouse = new(e.ButtonX, e.ButtonY);
                        if (MapButton(e.Button) is not int button) break;
                        mouseDown[button] = e.Type == EventMouseDown;
                        if (mouseDown[button]) mousePressed[button] = true;
                        break;
                    case EventMouseWheel:
                        // 縦と横で、大きいほう（raylib と同じ）。横の向きは raylib と SDL3 で逆
                        Wheel += MathF.Abs(e.WheelX) > MathF.Abs(e.WheelY) ? -e.WheelX : e.WheelY;
                        break;
                    case EventDropFile:
                        if (Marshal.PtrToStringUTF8(e.DropData) is string file) dropped.Add(file);
                        break;
                    case EventFocusLost:
                        Array.Clear(down); Array.Clear(mouseDown);   // 離したことが届かないことがあるので、全部離したことにする
                        break;
                }
            }
            MouseDelta = Mouse - before;
            Refresh();
        }

        // SDL3 のカーソルの位置は「文字（コードポイント）」の数。C# の string の番号に直す
        private static int Utf16Index(string text, int runes)
        {
            if (runes < 0) return text.Length;
            int index = 0;
            foreach (Rune rune in text.EnumerateRunes()) { if (runes-- <= 0) break; index += rune.Utf16SequenceLength; }
            return index;
        }

        // 日本語入力が切れているときの、キーの字（Shift も見る）。字の無いキー・Ctrl や Cmd と一緒のときは null
        private static int? KeyChar(int code, ushort modifiers)
        {
            if ((modifiers & (ModCtrl | ModGui)) != 0) return null;
            if (code is >= 84 and <= 99) return code == 88 ? null : "/*-+\n1234567890."[code - 84];   // テンキー
            uint key = SDL_GetKeyFromScancode(code, modifiers, false);
            return key is >= 32 and < 0x110000 and not 127 ? (int)key : null;
        }

        private static int? MapButton(byte button) => button switch { 1 => 0, 3 => 1, 2 => 2, 4 => 3, 5 => 4, _ => null };   // 左・右・まん中・横の2つ

        // SDL3 のキーの場所の番号（SDL_scancode.h）→ raylib のキー。場所で決まるので、配列（日本語・英語）が変わっても同じ
        internal static KeyboardKey? MapKey(int code) => code switch
        {
            >= 4 and <= 29 => KeyboardKey.A + (code - 4),
            >= 30 and <= 38 => KeyboardKey.One + (code - 30),
            39 => KeyboardKey.Zero,
            40 => KeyboardKey.Enter, 41 => KeyboardKey.Escape, 42 => KeyboardKey.Backspace, 43 => KeyboardKey.Tab, 44 => KeyboardKey.Space,
            45 => KeyboardKey.Minus, 46 => KeyboardKey.Equal, 47 => KeyboardKey.LeftBracket, 48 => KeyboardKey.RightBracket,
            49 or 50 => KeyboardKey.Backslash, 51 => KeyboardKey.Semicolon, 52 => KeyboardKey.Apostrophe, 53 => KeyboardKey.Grave,
            54 => KeyboardKey.Comma, 55 => KeyboardKey.Period, 56 => KeyboardKey.Slash, 57 => KeyboardKey.CapsLock,
            >= 58 and <= 69 => KeyboardKey.F1 + (code - 58),
            70 => KeyboardKey.PrintScreen, 71 => KeyboardKey.ScrollLock, 72 => KeyboardKey.Pause, 73 or 117 => KeyboardKey.Insert,
            74 => KeyboardKey.Home, 75 => KeyboardKey.PageUp, 76 => KeyboardKey.Delete, 77 => KeyboardKey.End, 78 => KeyboardKey.PageDown,
            79 => KeyboardKey.Right, 80 => KeyboardKey.Left, 81 => KeyboardKey.Down, 82 => KeyboardKey.Up, 83 => KeyboardKey.NumLock,
            84 => KeyboardKey.KpDivide, 85 => KeyboardKey.KpMultiply, 86 => KeyboardKey.KpSubtract, 87 => KeyboardKey.KpAdd, 88 => KeyboardKey.KpEnter,
            >= 89 and <= 97 => KeyboardKey.Kp1 + (code - 89),
            98 => KeyboardKey.Kp0, 99 => KeyboardKey.KpDecimal, 103 => KeyboardKey.KpEqual,
            224 => KeyboardKey.LeftControl, 225 => KeyboardKey.LeftShift, 226 => KeyboardKey.LeftAlt, 227 => KeyboardKey.LeftSuper,
            228 => KeyboardKey.RightControl, 229 => KeyboardKey.RightShift, 230 => KeyboardKey.RightAlt, 231 => KeyboardKey.RightSuper,
            _ => null,
        };

        public static string? GetClipboard()
        {
            nint text = SDL_GetClipboardText();
            try { return Marshal.PtrToStringUTF8(text); }
            finally { SDL_free(text); }
        }

        public static void SetClipboard(string text) => SDL_SetClipboardText(text);

        // ===== SDL3 の番号と関数（3.4.22 のヘッダーのとおり）=====

        private const uint InitVideo = 0x20;
        private const ushort ModCtrl = 0x00C0, ModGui = 0x0C00;
        private const ulong FlagFullscreen = 0x1, FlagOpenGL = 0x2, FlagBorderless = 0x10, FlagInputFocus = 0x200, FlagHighDensity = 0x2000;
        private const int GlContextMajor = 17, GlContextMinor = 18, GlContextFlags = 19, GlContextProfile = 20;
        private const uint EventQuit = 0x100, EventFocusLost = 0x20F, EventCloseRequested = 0x210;
        private const uint EventKeyDown = 0x300, EventKeyUp = 0x301, EventTextEditing = 0x302, EventTextInput = 0x303;
        private const uint EventMouseMotion = 0x400, EventMouseDown = 0x401, EventMouseUp = 0x402, EventMouseWheel = 0x403, EventDropFile = 0x1000;

        // SDL_Event は 128 バイトの共用体。使う所だけ
        [StructLayout(LayoutKind.Explicit, Size = 128)]
        private struct Event
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(24)] public int Scancode;          // SDL_KeyboardEvent
            [FieldOffset(32)] public ushort Modifiers;
            [FieldOffset(37)] public byte Repeat;
            [FieldOffset(24)] public nint Text;             // SDL_TextInputEvent・SDL_TextEditingEvent
            [FieldOffset(32)] public int EditStart;
            [FieldOffset(28)] public float MotionX;         // SDL_MouseMotionEvent
            [FieldOffset(32)] public float MotionY;
            [FieldOffset(24)] public byte Button;           // SDL_MouseButtonEvent
            [FieldOffset(28)] public float ButtonX;
            [FieldOffset(32)] public float ButtonY;
            [FieldOffset(24)] public float WheelX;          // SDL_MouseWheelEvent
            [FieldOffset(28)] public float WheelY;
            [FieldOffset(40)] public nint DropData;         // SDL_DropEvent
        }

        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int X, Y, W, H; }
        [StructLayout(LayoutKind.Sequential)] private struct DisplayMode { public uint Display, Format; public int W, H; public float Density, RefreshRate; }

        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetHint([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_Init(uint flags);
        [DllImport(Lib)] private static extern void SDL_Quit();
        [DllImport(Lib)] private static extern nint SDL_GetError();
        [DllImport(Lib)] private static extern nint SDL_CreateWindow([MarshalAs(UnmanagedType.LPUTF8Str)] string title, int width, int height, ulong flags);
        [DllImport(Lib)] private static extern void SDL_DestroyWindow(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_RaiseWindow(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SyncWindow(nint window);
        [DllImport(Lib)] private static extern ulong SDL_GetWindowFlags(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GetWindowSize(nint window, int* width, int* height);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GetWindowSizeInPixels(nint window, int* width, int* height);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GetWindowPosition(nint window, int* x, int* y);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetWindowSize(nint window, int width, int height);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetWindowMinimumSize(nint window, int width, int height);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetWindowPosition(nint window, int x, int y);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetWindowBordered(nint window, [MarshalAs(UnmanagedType.I1)] bool bordered);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetWindowFullscreen(nint window, [MarshalAs(UnmanagedType.I1)] bool fullscreen);
        [DllImport(Lib)] private static extern uint SDL_GetDisplayForWindow(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GetDisplayBounds(uint display, Rect* bounds);
        [DllImport(Lib)] private static extern DisplayMode* SDL_GetCurrentDisplayMode(uint display);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GL_SetAttribute(int attribute, int value);
        [DllImport(Lib)] private static extern nint SDL_GL_CreateContext(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GL_MakeCurrent(nint window, nint context);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GL_DestroyContext(nint context);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GL_SetSwapInterval(int interval);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_GL_SwapWindow(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_PollEvent(Event* item);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_StartTextInput(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_StopTextInput(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_TextInputActive(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_ClearComposition(nint window);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetTextInputArea(nint window, Rect* area, int cursor);
        [DllImport(Lib)] private static extern uint SDL_GetKeyFromScancode(int scancode, ushort modifiers, [MarshalAs(UnmanagedType.I1)] bool keyEvent);
        [DllImport(Lib)] private static extern nint SDL_GetClipboardText();
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetClipboardText([MarshalAs(UnmanagedType.LPUTF8Str)] string text);
        [DllImport(Lib)] private static extern void SDL_free(nint memory);
    }
}
