using System.Runtime.InteropServices;
using System.Text;

namespace TakeTaikoSimulator.Platform;

// ゲームのウィンドウ（Win32 の HWND）を探す係（12/9）
//   前は IME・キーの時刻・KeyProbe がそれぞれ「GetActiveWindow → だめなら FindWindowW(null, "TakeTaikoSimulator")」で探していた。
//   でもウィンドウの名前は 11/22 から "TakeTaiko"（Game.cs の InitWindow）なので、名前では絶対に見つからなかった。
//   起動中に別のウィンドウを触って、ゲームのウィンドウが前に出ていないと、準備に失敗していた。
//   名前に頼らず「このスレッドが作った GLFW のウィンドウ」を探す（raylib は GLFW で "GLFW30" というクラスのウィンドウを作る）。
internal static class GameWindow
{
    private const string GlfwWindowClass = "GLFW30";
    private static nint cached;

    /// <summary>ゲームのウィンドウ。見つからなければ 0（Windows 以外も 0）。ウィンドウを作ったスレッド（メイン）から呼ぶ</summary>
    public static nint Find()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        if (cached != 0 && IsWindow(cached)) return cached;

        uint thread = GetCurrentThreadId();
        enumFound = 0;
        EnumThreadWindows(thread, EnumCallback, 0);
        nint found = enumFound;

        // 念のため：見えていない間（作った直後）でも、前に出ていて自分のスレッドのものなら使う
        if (found == 0)
        {
            nint active = GetActiveWindow();
            if (active != 0 && GetWindowThreadProcessId(active, out _) == thread && ClassName(active) == GlfwWindowClass)
                found = active;
        }
        cached = found;
        return found;
    }

    // EnumThreadWindows から1つずつ呼ばれる。見えている GLFW のウィンドウを見つけたら止める
    //   （Native AOT でも確実に渡せるように、外の変数をつかまない static の関数にしている。WindowsKeyCapture と同じ）
    private static nint enumFound;
    private static readonly EnumWindowsProc EnumCallback = OnEnumWindow;
    private static bool OnEnumWindow(nint hwnd, nint lParam)
    {
        if (!IsWindowVisible(hwnd) || ClassName(hwnd) != GlfwWindowClass) return true;
        enumFound = hwnd;
        return false;   // 見つけたので終わり
    }

    /// <summary>ウィンドウのクラス名（ログ用）</summary>
    public static string ClassName(nint hwnd)
    {
        var buffer = new StringBuilder(64);
        return GetClassNameW(hwnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "";
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint GetActiveWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
