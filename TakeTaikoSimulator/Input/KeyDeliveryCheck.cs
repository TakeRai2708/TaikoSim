using System.Runtime.InteropServices;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.Input
{
    // キーが raylib まで届いているかを、いつも見張る係（12/9）
    //
    //   友達の PC（RTX 4060 Ti）で、描画方式が DirectX 11 のときだけ、F1 と設定画面以外のキーが効かなくなり、ずっと戻らなかった。
    //   OpenGL にしたら直った。IME はオフで、FPS も十分出ていた（ログで確認）。どこで止まっているかは、まだ分からない。
    //
    //   そこで、Windows のメッセージ（WM_KEYDOWN）と raylib（GLFW）が「押されている」と思っているかを比べる。
    //     ・文字・数字のキー（太鼓のキーはふつうここ）を Windows が送ったフレームで、raylib が文字・数字のキーを1つも
    //       押されていると思っていなければ「届かなかった」と数える
    //     ・押して離すのが同じフレームの間に終わったものは数えない（raylib の仕組みで見えないことがあるため。誤判定をふせぐ）
    //     ・どのキーかまでは比べない（キーボードの配列によって、Windows のキーと raylib のキーの名前がずれるため）
    //   届かないのが MissesToReport 回続いたら、ログに書く。DirectX 11 / Vulkan なら次の起動から OpenGL にして、画面で知らせる。
    //   ほかに、キーがゲームのウィンドウ以外に送られていたら、そのウィンドウのクラス名をログに書く（原因さがし用）。
    //
    //   メインのスレッドだけで動く（フックも同じスレッドのメッセージだけを見る。グローバルなキーボードフックではない）。
    public static class KeyDeliveryCheck
    {
        private const int WhGetMessage = 3;
        private const int PmRemove = 1;
        private const uint WmKeyDown = 0x0100;
        private const uint WmKeyUp = 0x0101;
        private const uint VkProcessKey = 0xE5;   // IME がキーを受け取ったとき、元のキーの代わりにこれが来る
        private const int MissesToReport = 5;

        private static nint hook;
        private static HookProcedure? callback;   // GC に消されないように持っておく
        private static nint windowHandle;

        // このフレームに Windows から来たもの（フックで書き、Update で読んで消す）
        private static readonly bool[] downThisFrame = new bool[256];
        private static readonly bool[] upThisFrame = new bool[256];
        private static bool anyDownThisFrame;
        private static bool imeKeyThisFrame;

        private static int consecutiveMisses;
        private static int totalMisses, totalHits;
        private static bool reported, reportedOtherWindow, reportedIme;
        private static string? pendingMessage;

        /// <summary>ウィンドウを作ったあとに1回呼ぶ（メインのスレッドで）</summary>
        public static void Start()
        {
            if (!OperatingSystem.IsWindows() || hook != 0) return;
            try
            {
                windowHandle = Platform.GameWindow.Find();
                if (windowHandle == 0)
                {
                    Console.WriteLine("[入力] キーの見張りを始められませんでした（ゲームのウィンドウが見つかりません）");
                    return;
                }
                callback = OnMessage;
                hook = SetWindowsHookExW(WhGetMessage, callback, 0, GetCurrentThreadId());
                if (hook == 0) Console.WriteLine($"[入力] キーの見張りを始められませんでした（Win32: {Marshal.GetLastWin32Error()}）");
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                Console.WriteLine($"[入力] キーの見張りを始められませんでした（{ex.Message}）");
                hook = 0;
            }
        }

        /// <summary>毎フレーム、シーンの Update の前に呼ぶ（raylib がそのフレームのキーを受け取ったあと）</summary>
        public static void Update()
        {
            if (hook == 0) return;

            if (imeKeyThisFrame && !WindowsIme.TextInputAllowed && !reportedIme)
            {
                reportedIme = true;
                Console.WriteLine("[入力] 日本語入力（IME）がキーを受け取っています（文字を入れる場所ではないのに）。キーが効かないときは、IME をオフにしてください");
            }

            if (anyDownThisFrame)
            {
                bool expected = false;
                for (int vk = 0; vk < 256; vk++)
                {
                    if (downThisFrame[vk] && !upThisFrame[vk]) { expected = true; break; }
                }
                if (expected && AppWindow.IsWindowFocused())
                {
                    if (RaylibSeesAnyTextKey())
                    {
                        totalHits++;
                        consecutiveMisses = 0;
                    }
                    else
                    {
                        totalMisses++;
                        consecutiveMisses++;
                        if (consecutiveMisses >= MissesToReport && !reported) Report();
                    }
                }
            }

            Array.Clear(downThisFrame);
            Array.Clear(upThisFrame);
            anyDownThisFrame = false;
            imeKeyThisFrame = false;
        }

        /// <summary>画面に出すお知らせ（あれば1回だけ返す）。Game が毎フレーム取りに来る</summary>
        public static string? TakeMessage()
        {
            string? message = pendingMessage;
            pendingMessage = null;
            return message;
        }

        public static void Stop()
        {
            if (hook != 0)
            {
                UnhookWindowsHookEx(hook);
                hook = 0;
            }
            if (totalMisses > 0)
                Console.WriteLine($"[入力] キーが raylib に届かなかった回数：{totalMisses}回（届いた {totalHits}回・描画方式 {GraphicsBackend.Name(GraphicsBackend.Active)}）");
        }

        private static void Report()
        {
            reported = true;
            string backend = GraphicsBackend.Name(GraphicsBackend.Active);
            Console.WriteLine($"[入力] Windows にはキーが来ているのに、raylib に {consecutiveMisses}回続けて届きませんでした" +
                $"（描画方式 {backend}・届いた {totalHits}回・届かなかった {totalMisses}回）");
            if (GraphicsBackend.IsAngle)
            {
                GraphicsBackend.FallBackForNextStart($"{backend} でキー入力が反応しなかったため、次回の起動から OpenGL に切り替えます");
                pendingMessage = $"{backend} ではキー入力が反応していません。再起動すると OpenGL に切り替わります";
            }
        }

        // raylib（GLFW）が、文字・数字・記号のキー（KeyboardKey の 39〜96）のどれかを押されていると思っているか
        private static bool RaylibSeesAnyTextKey()
        {
            for (int key = 39; key <= 96; key++)   // 39 = KEY_APOSTROPHE 〜 96 = KEY_GRAVE（無い番号は raylib が false を返す）
            {
                if (AppWindow.IsKeyDown((KeyboardKey)key)) return true;
            }
            return false;
        }

        // Windows の文字・数字のキー（A〜Z・0〜9）か
        private static bool IsTextKey(uint vk) => vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A;

        private static nint OnMessage(int code, nint wParam, nint lParam)
        {
            try
            {
                if (code >= 0 && wParam == PmRemove && lParam != 0)
                {
                    NativeMessage msg = Marshal.PtrToStructure<NativeMessage>(lParam);
                    if (msg.Message is WmKeyDown or WmKeyUp)
                    {
                        uint vk = (uint)msg.WParam & 0xFF;
                        bool down = msg.Message == WmKeyDown;
                        bool repeat = down && (msg.LParam.ToInt64() & (1L << 30)) != 0;
                        if (down && vk == VkProcessKey) imeKeyThisFrame = true;
                        if (IsTextKey(vk))
                        {
                            if (msg.Hwnd != windowHandle && down && !reportedOtherWindow)
                            {
                                reportedOtherWindow = true;
                                Console.WriteLine($"[入力] キーがゲームのウィンドウ以外に送られています（宛先 0x{msg.Hwnd:X}・クラス {Platform.GameWindow.ClassName(msg.Hwnd)}）");
                            }
                            if (down && !repeat && msg.Hwnd == windowHandle)
                            {
                                downThisFrame[vk] = true;
                                anyDownThisFrame = true;
                            }
                            else if (!down) upThisFrame[vk] = true;
                        }
                    }
                }
            }
            catch
            {
                // 見張りなので、失敗してもゲームは止めない
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMessage
        {
            public nint Hwnd;
            public uint Message;
            public nuint WParam;
            public nint LParam;
            public uint Time;
            public NativePoint Point;
            public uint Private;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate nint HookProcedure(int code, nint wParam, nint lParam);

        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int idHook, HookProcedure procedure, nint module, uint threadId);
        [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(nint hook);
    }
}
