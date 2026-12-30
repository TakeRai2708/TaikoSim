using System.Numerics;
using System.Runtime.InteropServices;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.Input
{
    // 日本語入力(IME)の係。Windows のときだけ動く(ほかの OS では何もしない)
    //
    // Raylib の中の GLFW は IME のメッセージ(WM_IME_*)を何も処理しないので、
    // そのままだと変換中の文字が Windows の小さい窓(ウィンドウの左上)に出てしまう。
    // そこで、ウィンドウに届くメッセージを先に受け取って(ウィンドウプロシージャのサブクラス化)、
    //   ・変換中の文字とカーソル位置を覚える(画面にはこっちで描く)
    //   ・確定した文字を覚える(TakeResultText で取り出す)
    //   ・Windows の変換中の窓は出さない。候補の一覧は、指定した場所(検索の箱の下)に出してもらう
    //   ・画面いっぱいに出しているときは、Windows の候補の窓がゲームの後ろに隠れて見えないので、
    //     候補を読み取って、ゲームの中に描く(UI/ImeCandidateList.cs。12/22 たけらい「フルスクリーンで変換候補が見えない」)
    // をする。
    //
    // 使い方
    //   ・起動時に Init()、終了時に Shutdown()(Game がやる)
    //   ・文字を入力させたい画面は、そのフレームの Update の中で RequestTextInput(...) を呼ぶ
    //   ・Game が毎フレーム EndFrame() を呼ぶ。そのフレームに RequestTextInput が無ければ IME を切る
    //     → 演奏中・設定パネル・数字の箱では IME が使えない(叩くキーが IME に食われない)
    public static class WindowsIme
    {
        /// <summary>変換の候補（今のページのぶん）。Selected は Items の中の番号、Number・Total は全体で何番目か</summary>
        public sealed record CandidatePage(string[] Items, int Selected, int Number, int Total);

        // ----- Windows のメッセージの番号など -----
        private const int GwlpWndProc = -4;
        private const uint WmImeSetContext = 0x0281;
        private const uint WmImeStartComposition = 0x010D;
        private const uint WmImeEndComposition = 0x010E;
        private const uint WmImeComposition = 0x010F;
        private const uint WmImeNotify = 0x0282;
        private const int ImnChangeCandidate = 3, ImnCloseCandidate = 4, ImnOpenCandidate = 5;
        private const long IscShowUiAllCandidateWindow = 0x0000000F;
        private const int CandidateHeader = 24, DefaultPageSize = 9;   // CANDIDATELIST の、文字の場所の表までのバイト数
        private const long IscShowUiCompositionWindow = 0x80000000;
        private const uint GcsCompStr = 0x0008;
        private const uint GcsCursorPos = 0x0080;
        private const uint GcsResultStr = 0x0800;
        private const uint IaceDefault = 0x0010;
        private const uint NiCompositionStr = 0x0015;
        private const uint CpsComplete = 0x0001;
        private const uint CpsCancel = 0x0004;
        private const uint CfsPoint = 0x0002;
        private const uint CfsExclude = 0x0080;

        private static nint windowHandle;
        private static nint originalProc;
        private static readonly WndProcedure ownProc = WndProc; // GC に消されないように持っておく
        private static bool enabled = true; // Init で切る(最初は IME なし)

        // このフレームで文字の入力を頼まれたか・候補の一覧を出す場所(キャンバスの座標)
        private static bool requested;
        private static Rectangle requestArea;
        private static Vector2 requestCaret;

        // 確定した文字(取り出されるまでためておく)
        private static string resultText = "";

        // 今変換中か・変換中の文字・その中のカーソルの位置(文字数)
        public static bool IsComposing { get; private set; }
        public static string CompositionText { get; private set; } = "";
        public static int CompositionCursor { get; private set; }

        // ゲームの中に描く候補(画面いっぱいのときだけ。無ければ null)と、それを出す場所
        public static CandidatePage? Candidates { get; private set; }
        public static Rectangle InputArea => requestArea;
        public static Vector2 InputCaret => requestCaret;
        private static uint candidateIndex;

        // ウィンドウがモニターを丸ごとおおっているか(本物のフルスクリーンと、モニターと同じ大きさの枠なし)
        private static bool CoversMonitor => AppWindow.IsWindowFullscreen() || AppWindow.IsWindowState(ConfigFlags.UndecoratedWindow);

        // IME の係が動いているか(Windows 以外や、準備に失敗したときは false)
        public static bool IsActive => originalProc != 0;

        /// <summary>今、IME を使ってよい状態か（文字の入力欄にいる）。準備に失敗していたら、IME は切れていないので false（12/9 キーの見張り用）</summary>
        public static bool TextInputAllowed => IsActive && enabled;

        // ===== 準備・片付け =====

        // ウィンドウを作った後に1回呼ぶ。失敗してもゲームは今まで通り動く(IME の文字が左上に出るだけ)
        public static void Init()
        {
            if (AppWindow.IsSdl)
            {
                // SDL3：変換中の文字と確定した文字を、SDL3 からもらう（Mac の raylib では、変換中の文字が見えなかった）
                Platform.SdlWindow.CompositionChanged = (text, cursor) => (CompositionText, CompositionCursor, IsComposing) = (text, cursor, text.Length > 0);
                Platform.SdlWindow.CompositionCommitted = AddText;
            }
            if (!OperatingSystem.IsWindows() || IsActive) return;
            try
            {
                // Raylib が作ったウィンドウを探す（12/9：前は名前 "TakeTaikoSimulator" で探していて、今の名前 "TakeTaiko" では見つからなかった）
                nint hwnd = Platform.GameWindow.Find();
                if (hwnd == 0)
                {
                    Console.WriteLine("[IME] 準備できませんでした（ゲームのウィンドウが見つかりません）");
                    return;
                }
                uint thread = GetWindowThreadProcessId(hwnd, out uint processId);
                if (processId != (uint)Environment.ProcessId || thread != GetCurrentThreadId())
                {
                    Console.WriteLine("[IME] 準備できませんでした（ウィンドウのスレッドが違います）");
                    return;
                }

                windowHandle = hwnd;
                originalProc = SetWindowLongPtrW(hwnd, GwlpWndProc, Marshal.GetFunctionPointerForDelegate(ownProc));
                if (originalProc == 0)
                {
                    Console.WriteLine($"[IME] 準備できませんでした（Win32: {Marshal.GetLastWin32Error()}）");
                    return;
                }

                SetEnabled(false); // 最初は IME なし(検索の箱に入ったら使えるようにする)
                Console.WriteLine("[IME] 準備できました");
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                Console.WriteLine($"[IME] 準備できませんでした（{ex.Message}）");
                originalProc = 0;
            }
        }

        // 終了時に呼ぶ(ウィンドウを閉じる前)。元のウィンドウプロシージャと IME を元に戻す
        public static void Shutdown()
        {
            if (!IsActive) return;
            SetEnabled(true);
            SetWindowLongPtrW(windowHandle, GwlpWndProc, originalProc);
            originalProc = 0;
            windowHandle = 0;
        }

        // ===== 毎フレーム =====

        // 文字を入力させたい画面が、そのフレームの Update で呼ぶ
        //   area  … 入力の箱(キャンバスの座標)。候補の一覧はここに重ならないように出る
        //   caret … 変換中の文字を描き始める位置(キャンバスの座標。文字の左上)
        internal static void RequestTextInput(Rectangle area, Vector2 caret, UI.TextInputBuffer? field = null)
        {
            touchField = field;
            requested = true;
            requestArea = area;
            requestCaret = caret;
        }

        // Game が Update の後に毎フレーム呼ぶ。頼まれていれば IME を使えるように、無ければ切る
        public static void EndFrame()
        {
            if (!IsActive)
            {
                TouchWanted = requested;
                if (AppWindow.IsSdl && !requested) resultText = "";   // 欄から出たあとに残った文字を、次の欄に入れない
                requested = false;
                return;
            }

            SetEnabled(requested);
            if (requested) PlaceCandidateWindow();
            requested = false;
        }

        // Android 版：文字の入力欄にいるか。いたら、スマホの文字入力の窓を出して、入れた文字を AddText で渡してもらう（mobile/Game/TouchDrum.cs）
        internal static bool TouchWanted { get; private set; }
        internal static void AddText(string text) => resultText += text;

        // スマホの窓に、はじめから出しておく字。決定したら、欄の字を窓の字に入れかえる
        //   （12/30 たけらいの録画：窓はいつも空で、決めた字は後ろに足されていた。「ス・」のあと「ス」と打ち直すと「ス・ス」になった）
        private static UI.TextInputBuffer? touchField;
        internal static string TouchText => touchField?.Text ?? "";
        internal static bool TouchMultiline => touchField?.Multiline ?? false;   // 改行も入れられる欄か
        internal static void SetTouchText(string text)
        {
            touchField?.Reset("");
            AddText(text);
        }

        // 確定した文字を取り出す(取り出したら空になる)
        public static string TakeResultText()
        {
            string text = resultText;
            resultText = "";
            return text;
        }

        /// <summary>変換の途中なら、今の形で確定して、その文字を返す（途中でボタンを押したときに消えないように。12/22）</summary>
        public static string Commit()
        {
            if (AppWindow.IsSdl && IsComposing)
            {
                resultText += CompositionText;
                Platform.SdlWindow.CancelComposition();
            }
            if (IsActive && IsComposing)
            {
                nint himc = ImmGetContext(windowHandle);
                if (himc != 0)
                {
                    ImmNotifyIME(himc, NiCompositionStr, CpsComplete, 0);   // 確定した文字は WM_IME_COMPOSITION で resultText に入る
                    ImmReleaseContext(windowHandle, himc);
                }
            }
            return TakeResultText();
        }

        // ===== 中の処理 =====

        private static void SetEnabled(bool value)
        {
            if (enabled == value) return;
            enabled = value;

            if (!value)
            {
                // 変換の途中なら取り消してから切る(切ったあとに勝手に確定しないように)
                nint himc = ImmGetContext(windowHandle);
                if (himc != 0)
                {
                    ImmNotifyIME(himc, NiCompositionStr, CpsCancel, 0);
                    ImmReleaseContext(windowHandle, himc);
                }
                ImmAssociateContextEx(windowHandle, 0, 0); // 0 = IME を使わない
                ClearComposition();
                resultText = "";
            }
            else
            {
                ImmAssociateContextEx(windowHandle, 0, IaceDefault); // いつもの IME に戻す
            }
        }

        // 候補の一覧を、入力の箱の下に出してもらう(座標はウィンドウの中の座標に直して渡す)
        private static void PlaceCandidateWindow()
        {
            nint himc = ImmGetContext(windowHandle);
            if (himc == 0) return;

            Vector2 caret = Screen.CanvasToWindow(requestCaret);
            Vector2 areaTopLeft = Screen.CanvasToWindow(new Vector2(requestArea.X, requestArea.Y));
            Vector2 areaBottomRight = Screen.CanvasToWindow(new Vector2(requestArea.X + requestArea.Width, requestArea.Y + requestArea.Height));
            NativeRect area = new()
            {
                Left = (int)areaTopLeft.X,
                Top = (int)areaTopLeft.Y,
                Right = (int)areaBottomRight.X,
                Bottom = (int)areaBottomRight.Y,
            };
            NativePoint point = new() { X = (int)caret.X, Y = (int)caret.Y };

            // 変換中の窓の位置(出さないけど、IME によっては候補の一覧をこの位置の近くに出すので入れておく)
            CompositionForm composition = new() { Style = CfsPoint, CurrentPos = point, Area = area };
            ImmSetCompositionWindow(himc, ref composition);

            // 候補の一覧：箱(area)に重ならないように、箱の下に出す
            CandidateForm candidate = new() { Index = 0, Style = CfsExclude, CurrentPos = point, Area = area };
            ImmSetCandidateWindow(himc, ref candidate);

            ImmReleaseContext(windowHandle, himc);
        }

        private static void ClearComposition()
        {
            IsComposing = false;
            CompositionText = "";
            CompositionCursor = 0;
            Candidates = null;
        }

        // 候補の一覧を読む。読めたら true
        //   CANDIDATELIST：大きさ・種類・数・選んでいる番号・ページの先頭・1ページの数(4バイトずつ) → 文字の場所の表 → 文字
        private static bool ReadCandidates(nint hwnd, uint index)
        {
            Candidates = null;
            nint himc = ImmGetContext(hwnd);
            if (himc == 0) return false;
            try
            {
                uint size = ImmGetCandidateListW(himc, index, null, 0);
                if (size <= CandidateHeader) return false;
                byte[] data = new byte[size];
                if (ImmGetCandidateListW(himc, index, data, size) == 0) return false;

                int Number(int at) => BitConverter.ToInt32(data, at);
                int total = Math.Min(Number(8), (data.Length - CandidateHeader) / 4);
                if (total <= 0) return false;
                int selected = Math.Clamp(Number(12), 0, total - 1), first = Number(16), page = Number(20);
                if (page is < 1 or > DefaultPageSize) page = DefaultPageSize;
                // ページの先頭が入っていない IME もあるので、選んでいる候補が必ず入るようにする
                if (first < 0 || selected < first || selected >= first + page) first = selected / page * page;

                var items = new string[Math.Min(page, total - first)];
                for (int i = 0; i < items.Length; i++)
                {
                    int start = Number(CandidateHeader + (first + i) * 4), end = start;
                    if (start < CandidateHeader || start >= data.Length) return false;
                    while (end + 1 < data.Length && (data[end] | data[end + 1]) != 0) end += 2;
                    items[i] = System.Text.Encoding.Unicode.GetString(data, start, end - start);
                }
                candidateIndex = index;
                Candidates = new CandidatePage(items, selected - first, selected + 1, total);
                return true;
            }
            finally
            {
                ImmReleaseContext(hwnd, himc);
            }
        }

        // ウィンドウに届くメッセージを、GLFW より先に見る(メインの流れ(PollEvents の中)で呼ばれる)
        private static nint WndProc(nint hwnd, uint message, nint wParam, nint lParam)
        {
            try
            {
                switch (message)
                {
                    case WmImeSetContext:
                        // Windows の「変換中の窓」を出さない(こっちで描くので)
                        if (wParam != 0) lParam = (nint)(lParam.ToInt64() & ~IscShowUiCompositionWindow);
                        // 画面いっぱいのときは、候補の窓もこっちで描く
                        if (wParam != 0 && CoversMonitor) lParam = (nint)(lParam.ToInt64() & ~IscShowUiAllCandidateWindow);
                        break;

                    case WmImeNotify when (int)wParam is ImnOpenCandidate or ImnChangeCandidate:
                    {
                        // lParam は、どの一覧か(ビットの場所)。読めたときだけ、Windows の候補の窓を止める
                        uint lists = (uint)lParam.ToInt64();
                        if (CoversMonitor && ReadCandidates(hwnd, lists == 0 ? 0u : (uint)BitOperations.TrailingZeroCount(lists))) return 0;
                        break;
                    }

                    case WmImeNotify when (int)wParam == ImnCloseCandidate:
                        Candidates = null;
                        break;

                    case WmImeStartComposition:
                        IsComposing = true;
                        CompositionText = "";
                        CompositionCursor = 0;
                        return 0; // 元に渡すと Windows の変換中の窓が出るので渡さない

                    case WmImeComposition:
                        ReadComposition(hwnd, (uint)lParam.ToInt64());
                        return 0; // 確定した文字はこっちで受け取ったので、元には渡さない(二重に入らないように)

                    case WmImeEndComposition:
                        ClearComposition();
                        return 0;
                }
            }
            catch (Exception ex)
            {
                // ネイティブから呼ばれる関数で例外を投げるとゲームが落ちるので、ここで止める
                Console.WriteLine($"[IME] {ex.GetType().Name}: {ex.Message}");
            }
            return CallWindowProcW(originalProc, hwnd, message, wParam, lParam);
        }

        // 変換中の文字・確定した文字を読む
        private static void ReadComposition(nint hwnd, uint flags)
        {
            nint himc = ImmGetContext(hwnd);
            if (himc == 0) return;
            try
            {
                // 確定した文字(変換中の文字と一緒に来ることもあるので、先に読む)
                if ((flags & GcsResultStr) != 0)
                {
                    resultText += GetString(himc, GcsResultStr);
                }

                if ((flags & GcsCompStr) != 0)
                {
                    CompositionText = GetString(himc, GcsCompStr);
                    int cursor = ImmGetCompositionStringW(himc, GcsCursorPos, null, 0);
                    CompositionCursor = Math.Clamp(cursor, 0, CompositionText.Length);
                }
                else if ((flags & GcsResultStr) != 0 || flags == 0)
                {
                    // 確定だけのとき・取り消したとき(何も付いていない)：変換中の文字は無くなった
                    CompositionText = "";
                    CompositionCursor = 0;
                }
                IsComposing = CompositionText.Length > 0;
                // 候補を選び直しただけで、一覧の知らせが来ない IME のために、ここでも読み直す
                if (!IsComposing) Candidates = null;
                else if (Candidates != null) ReadCandidates(hwnd, candidateIndex);
            }
            finally
            {
                ImmReleaseContext(hwnd, himc);
            }
        }

        // ImmGetCompositionStringW で文字を取る(長さはバイト数で返ってくる)
        private static string GetString(nint himc, uint index)
        {
            int bytes = ImmGetCompositionStringW(himc, index, null, 0);
            if (bytes <= 0) return "";
            char[] buffer = new char[bytes / 2];
            int got = ImmGetCompositionStringW(himc, index, buffer, (uint)bytes);
            return got <= 0 ? "" : new string(buffer, 0, got / 2);
        }

        // ===== Windows の関数 =====

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CompositionForm
        {
            public uint Style;
            public NativePoint CurrentPos;
            public NativeRect Area;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CandidateForm
        {
            public uint Index;
            public uint Style;
            public NativePoint CurrentPos;
            public NativeRect Area;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate nint WndProcedure(nint hwnd, uint message, nint wParam, nint lParam);

        [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
        private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

        [DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint newValue);

        [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
        private static extern nint CallWindowProcW(nint previous, nint hwnd, uint message, nint wParam, nint lParam);

        [DllImport("imm32.dll", EntryPoint = "ImmGetContext")]
        private static extern nint ImmGetContext(nint hwnd);

        [DllImport("imm32.dll", EntryPoint = "ImmReleaseContext")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ImmReleaseContext(nint hwnd, nint himc);

        [DllImport("imm32.dll", EntryPoint = "ImmGetCompositionStringW", CharSet = CharSet.Unicode)]
        private static extern int ImmGetCompositionStringW(nint himc, uint index, [Out] char[]? buffer, uint bufferBytes);

        [DllImport("imm32.dll", EntryPoint = "ImmGetCandidateListW")]
        private static extern uint ImmGetCandidateListW(nint himc, uint index, [Out] byte[]? buffer, uint bufferBytes);

        [DllImport("imm32.dll", EntryPoint = "ImmAssociateContextEx")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ImmAssociateContextEx(nint hwnd, nint himc, uint flags);

        [DllImport("imm32.dll", EntryPoint = "ImmNotifyIME")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ImmNotifyIME(nint himc, uint action, uint index, uint value);

        [DllImport("imm32.dll", EntryPoint = "ImmSetCompositionWindow")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ImmSetCompositionWindow(nint himc, ref CompositionForm form);

        [DllImport("imm32.dll", EntryPoint = "ImmSetCandidateWindow")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ImmSetCandidateWindow(nint himc, ref CandidateForm form);
    }
}