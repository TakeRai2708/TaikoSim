using System.Runtime.InteropServices;

namespace TakeTaiko.Mobile;

// native/take_android.c（libraylib.so の中に入っている）
[StructLayout(LayoutKind.Sequential)]
internal struct Touch
{
    public long EventNs;
    public int Action, Id;   // Action：1 触れた・0 離した・2 スマホの「戻る」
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
    [DllImport("raylib")] public static extern void TakeSetBlocks(float* rects, int count);
    [DllImport("raylib")] public static extern void TakeKey(int key, int down);
    [DllImport("raylib")] public static extern long TakeNowNs();
}
