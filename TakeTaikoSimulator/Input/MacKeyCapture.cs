using System.Diagnostics;
using System.Runtime.InteropServices;
using Raylib_cs;

namespace TakeTaikoSimulator.Input
{
    // Mac：キーを押した本当の時刻（NSEvent.timestamp）を受け取る係（12/26）
    //   raylib から分かるのは「どのフレームで受け取ったか」だけ。画面が引っかかると、何回もの打が同じ時刻に見える。
    //   自分のアプリに来たイベントだけを見る（addLocalMonitor。ほかのアプリのキーは見えないし、許可もいらない）。
    //   イベントはそのまま返すので、raylib への届き方は変わらない。
    //   時刻は WindowsKeyCapture.AddTouch に渡して、Windows・タッチと同じ道に流す。
    internal static unsafe class MacKeyCapture
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const ulong KeyDownMask = 1UL << 10;
        private const int BlockIsGlobal = 1 << 28;
        private const double MaxAgeSeconds = 10;

        private static nint timestampSelector, keyCodeSelector, repeatSelector;

        public static bool Active { get; private set; }

        /// <summary>ウィンドウを作ったあとに1回呼ぶ（メインのスレッドで）</summary>
        public static void Start()
        {
            if (!OperatingSystem.IsMacOS() || Active) return;
            try
            {
                timestampSelector = sel_registerName("timestamp");
                keyCodeSelector = sel_registerName("keyCode");
                repeatSelector = sel_registerName("isARepeat");

                // Objective-C の「ブロック」を手で作る。アプリが終わるまで使うので解放しない
                nint system = NativeLibrary.Load("/usr/lib/libSystem.B.dylib");
                var descriptor = (BlockDescriptor*)NativeMemory.AllocZeroed((nuint)sizeof(BlockDescriptor));
                descriptor->Size = (nuint)sizeof(Block);
                var block = (Block*)NativeMemory.AllocZeroed((nuint)sizeof(Block));
                block->Isa = NativeLibrary.GetExport(system, "_NSConcreteGlobalBlock");
                block->Flags = BlockIsGlobal;
                block->Invoke = &OnKeyDown;
                block->Descriptor = descriptor;

                nint monitor = SendMonitor(objc_getClass("NSEvent"),
                    sel_registerName("addLocalMonitorForEventsMatchingMask:handler:"), KeyDownMask, (nint)block);
                if (monitor != 0) Send(monitor, sel_registerName("retain"));
                Active = monitor != 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                Console.WriteLine($"[入力] {ex.Message}");
            }
            Console.WriteLine(Active ? "[入力] Mac のキーの時刻：使えます" : "[入力] Mac のキーの時刻を使えません（フレームの時刻で判定します）");
        }

        // ネイティブから呼ばれるので、例外を外に出さない（出すとゲームが落ちる）
        [UnmanagedCallersOnly]
        private static nint OnKeyDown(nint block, nint item)
        {
            try
            {
                if (SendBool(item, repeatSelector) == 0 && MapKey(SendUShort(item, keyCodeSelector)) is KeyboardKey key)
                {
                    // NSEvent.timestamp と Stopwatch は、どちらも「起動してからの時間（スリープ中は止まる）」
                    long now = Stopwatch.GetTimestamp();
                    double age = (double)now / Stopwatch.Frequency - SendDouble(item, timestampSelector);
                    if (age is >= 0 and < MaxAgeSeconds)
                        WindowsKeyCapture.AddTouch(key, true, now - (long)(age * Stopwatch.Frequency), age * 1000);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[入力] Mac のキーの時刻を読めませんでした: {ex.Message}");
            }
            return item;
        }

        // Mac のキーの場所の番号 → raylib のキー（GLFW の cocoa_init.m の表と同じ。配列が変わっても場所で決まる）
        internal static KeyboardKey? MapKey(ushort code) => code switch
        {
            0x1D => KeyboardKey.Zero, 0x12 => KeyboardKey.One, 0x13 => KeyboardKey.Two, 0x14 => KeyboardKey.Three,
            0x15 => KeyboardKey.Four, 0x17 => KeyboardKey.Five, 0x16 => KeyboardKey.Six, 0x1A => KeyboardKey.Seven,
            0x1C => KeyboardKey.Eight, 0x19 => KeyboardKey.Nine,
            0x00 => KeyboardKey.A, 0x0B => KeyboardKey.B, 0x08 => KeyboardKey.C, 0x02 => KeyboardKey.D,
            0x0E => KeyboardKey.E, 0x03 => KeyboardKey.F, 0x05 => KeyboardKey.G, 0x04 => KeyboardKey.H,
            0x22 => KeyboardKey.I, 0x26 => KeyboardKey.J, 0x28 => KeyboardKey.K, 0x25 => KeyboardKey.L,
            0x2E => KeyboardKey.M, 0x2D => KeyboardKey.N, 0x1F => KeyboardKey.O, 0x23 => KeyboardKey.P,
            0x0C => KeyboardKey.Q, 0x0F => KeyboardKey.R, 0x01 => KeyboardKey.S, 0x11 => KeyboardKey.T,
            0x20 => KeyboardKey.U, 0x09 => KeyboardKey.V, 0x0D => KeyboardKey.W, 0x07 => KeyboardKey.X,
            0x10 => KeyboardKey.Y, 0x06 => KeyboardKey.Z,
            0x27 => KeyboardKey.Apostrophe, 0x2A => KeyboardKey.Backslash, 0x2B => KeyboardKey.Comma,
            0x18 => KeyboardKey.Equal, 0x32 => KeyboardKey.Grave, 0x21 => KeyboardKey.LeftBracket,
            0x1B => KeyboardKey.Minus, 0x2F => KeyboardKey.Period, 0x1E => KeyboardKey.RightBracket,
            0x29 => KeyboardKey.Semicolon, 0x2C => KeyboardKey.Slash,
            0x31 => KeyboardKey.Space, 0x30 => KeyboardKey.Tab, 0x24 => KeyboardKey.Enter, 0x33 => KeyboardKey.Backspace,
            0x35 => KeyboardKey.Escape, 0x75 => KeyboardKey.Delete, 0x72 => KeyboardKey.Insert,
            0x7B => KeyboardKey.Left, 0x7C => KeyboardKey.Right, 0x7D => KeyboardKey.Down, 0x7E => KeyboardKey.Up,
            0x73 => KeyboardKey.Home, 0x77 => KeyboardKey.End, 0x74 => KeyboardKey.PageUp, 0x79 => KeyboardKey.PageDown,
            0x7A => KeyboardKey.F1, 0x78 => KeyboardKey.F2, 0x63 => KeyboardKey.F3, 0x76 => KeyboardKey.F4,
            0x60 => KeyboardKey.F5, 0x61 => KeyboardKey.F6, 0x62 => KeyboardKey.F7, 0x64 => KeyboardKey.F8,
            0x65 => KeyboardKey.F9, 0x6D => KeyboardKey.F10, 0x67 => KeyboardKey.F11, 0x6F => KeyboardKey.F12,
            0x52 => KeyboardKey.Kp0, 0x53 => KeyboardKey.Kp1, 0x54 => KeyboardKey.Kp2, 0x55 => KeyboardKey.Kp3,
            0x56 => KeyboardKey.Kp4, 0x57 => KeyboardKey.Kp5, 0x58 => KeyboardKey.Kp6, 0x59 => KeyboardKey.Kp7,
            0x5B => KeyboardKey.Kp8, 0x5C => KeyboardKey.Kp9, 0x45 => KeyboardKey.KpAdd, 0x41 => KeyboardKey.KpDecimal,
            0x4B => KeyboardKey.KpDivide, 0x4C => KeyboardKey.KpEnter, 0x51 => KeyboardKey.KpEqual,
            0x43 => KeyboardKey.KpMultiply, 0x4E => KeyboardKey.KpSubtract,
            _ => null,
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct BlockDescriptor { public nuint Reserved; public nuint Size; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Block
        {
            public nint Isa;
            public int Flags;
            public int Reserved;
            public delegate* unmanaged<nint, nint, nint> Invoke;
            public BlockDescriptor* Descriptor;
        }

        [DllImport(ObjC)] private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC)] private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint self, nint selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendMonitor(nint self, nint selector, ulong mask, nint handler);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern double SendDouble(nint self, nint selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern ushort SendUShort(nint self, nint selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendBool(nint self, nint selector);
    }
}
