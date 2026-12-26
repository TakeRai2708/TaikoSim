using System.Runtime.InteropServices;

namespace TakeTaiko.Mobile;

// native/take_android.c（libraylib.so の中に入っている）
[StructLayout(LayoutKind.Sequential)]
internal struct Touch
{
    public long EventNs;
    public int Action, Id;   // Action：1 触れた・0 離した・2 スマホの「戻る」・3 動いた
    public float X, Y;       // 画面の本当の大きさでの位置
}

internal static unsafe class Native
{
    [DllImport("raylib")] public static extern void TakeSetEntry(delegate* unmanaged<void> entry);
    [DllImport("raylib")] public static extern void TakeHookTouch();
    [DllImport("raylib")] public static extern int TakeNextTouch(Touch* touch);
    [DllImport("raylib")] public static extern int TakeDroppedTouches();
    [DllImport("raylib")] public static extern void TakeWindowSize(int* width, int* height);
    [DllImport("raylib")] public static extern int TakeVisible();
    [DllImport("raylib")] public static extern void TakeMouse(float x, float y, int down, float wheel);
    [DllImport("raylib")] public static extern void TakeOwnMouse(int on);
    [DllImport("raylib")] public static extern int TakeFlushes();
    [DllImport("raylib")] public static extern void TakeKey(int key, int down);
    [DllImport("raylib")] public static extern long TakeNowNs();
#if !ANDROID
    [DllImport("raylib")] public static extern float TakeSafeSide();   // 左右の、角の丸みやカメラで欠ける幅（画素）
#endif
}
