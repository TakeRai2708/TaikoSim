using System.Diagnostics;
using System.Runtime.InteropServices;
using Raylib_cs;
using TakeTaikoSimulator;
using TakeTaikoSimulator.Input;

// Mac で、短く押したキーと、引っかかったときの連打が消えないかを確かめる（12/26）
//   引数なしは raylib の窓、sdl を付けると SDL3 の窓で、同じことを確かめる（12/27）
//   本物の窓を出して、自分のプロセスだけに NSEvent を流す（キーボードも、ほかのアプリへの許可もいらない）
int failed = 0;
void Check(bool ok, string name) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}"); if (!ok) failed++; }

Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
bool sdl = args.Contains("sdl");
AppWindow.Init(sdl ? WindowSystemType.Sdl3 : WindowSystemType.Raylib, 320, 180, "mac-key-check");
Check(AppWindow.IsSdl == sdl, $"{AppWindow.Name(AppWindow.Active)} の窓を作れる {AppWindow.FallbackReason}");
AppWindow.SetTargetFPS(60);
MacKeyCapture.Start();
Check(MacKeyCapture.Active, "キーの時刻の受け取りを始められる");
var capture = new WindowsKeyCapture();
capture.CaptureEnabled = capture.Start();
Check(capture.IsActive, "WindowsKeyCapture から使える");

void Frame() { AppWindow.BeginDrawing(); AppWindow.EndDrawing(); }
for (int i = 0; i < 30; i++) { if (!sdl && i % 10 == 0) Raylib.SetWindowFocused(); Frame(); }
Console.WriteLine($"窓が前にあるか：{AppWindow.IsWindowFocused()}");

double Now() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
const ushort F = 0x03, J = 0x26;

// 1. 1フレームの間に押して離す
KeyPresses.BeginFrame(); capture.Reset();
Ns.Key(true, Now() - 0.010, F); Ns.Key(false, Now() - 0.002, F);
Frame(); KeyPresses.BeginFrame();
if (!sdl) Check(!Raylib.IsKeyPressed(KeyboardKey.F), "前の見かた（Raylib.IsKeyPressed）では消える");
Check(KeyPresses.IsPressed(KeyboardKey.F), "短く押しても KeyPresses.IsPressed で分かる");
Check(!KeyPresses.IsPressed(KeyboardKey.J), "押していないキーは false");
Check(KeyPresses.Next() == (int)KeyboardKey.F && KeyPresses.Next() == 0 && KeyPresses.IsPressed(KeyboardKey.F), "取り出しても IsPressed は変わらない");
Frame(); KeyPresses.BeginFrame();
Check(!KeyPresses.IsPressed(KeyboardKey.F), "次のフレームには残らない");

// 2. ふつうに押し続ける：1回だけ
Ns.Key(true, Now(), J); Frame(); KeyPresses.BeginFrame(); bool first = KeyPresses.IsPressed(KeyboardKey.J);
Frame(); KeyPresses.BeginFrame(); bool second = KeyPresses.IsPressed(KeyboardKey.J);
Ns.Key(false, Now(), J); Frame(); KeyPresses.BeginFrame();
Check(first && !second && !KeyPresses.IsPressed(KeyboardKey.J), "押し続けても1回だけ・離しても出ない");

// 3. 引っかかっている間の連打。gapMs おきに count 回
(int Kept, int KeptByFrameTime, double[] Gaps) Burst(double gapMs, int count)
{
    Frame(); KeyPresses.BeginFrame(); capture.Reset();
    double start = Now() - 0.3;
    for (int i = 0; i < count; i++) { Ns.Key(true, start + i * gapMs / 1000, F); Ns.Key(false, start + i * gapMs / 1000 + 0.004, F); }
    Frame(); KeyPresses.BeginFrame();
    capture.Drain(null, 0, 0);
    var exact = new KeyChatter(); var byFrame = new KeyChatter();
    int kept = 0, old = 0, key; long last = 0; var gaps = new List<double>();
    while ((key = KeyPresses.Next()) != 0)
    {
        long collected = Stopwatch.GetTimestamp();
        WindowsKeyEvent? native = capture.Match((KeyboardKey)key, collected);
        long at = native?.CapturedAt ?? collected;
        if (native.HasValue && last != 0) gaps.Add(Stopwatch.GetElapsedTime(last, at).TotalMilliseconds);
        last = at;
        if (!exact.IsBounce((KeyboardKey)key, at, native.HasValue)) kept++;
        if (!byFrame.IsBounce((KeyboardKey)key, collected, true)) old++;
    }
    return (kept, old, gaps.ToArray());
}
var fast = Burst(40, 5);
Check(fast.KeptByFrameTime == 1, $"前の見かたでは 40ms おきの5打が {fast.KeptByFrameTime} 打になる");
Check(fast.Kept == 5, $"押した時刻で見ると5打とも残る（{fast.Kept}）");
Check(fast.Gaps.Length == 4 && fast.Gaps.All(g => Math.Abs(g - 40) < 1), $"間が 40ms と読める（{string.Join("/", fast.Gaps.Select(g => g.ToString("0.0")))}）");
var bounce = Burst(8, 2);
Check(bounce.Kept == 1, $"8ms の跳ね返りは今までどおり捨てる（{bounce.Kept}）");

// 4. 時刻が分からないとき
var unknown = new KeyChatter();
long t = Stopwatch.GetTimestamp();
Check(!unknown.IsBounce(KeyboardKey.F, t, false) && !unknown.IsBounce(KeyboardKey.F, t, false), "時刻が分からないキーは捨てない");

// 5. 番号の表：raylib が同じイベントを同じキーとして受け取るか
int wrong = 0, mapped = 0;
for (ushort code = 0; code < 128; code++)
{
    if (MacKeyCapture.MapKey(code) is not KeyboardKey expected) continue;
    mapped++;
    Ns.Key(true, Now(), code); Ns.Key(false, Now(), code);
    Frame(); KeyPresses.BeginFrame();
    int got = KeyPresses.Next();
    if (got != (int)expected) { wrong++; Console.WriteLine($"  0x{code:X2}：{expected} のはずが {(KeyboardKey)got}"); }
}
Check(wrong == 0, $"キーの番号の表 {mapped} 個が、受け取るキーと同じ（ちがい {wrong}）");

capture.Dispose();
AppWindow.CloseWindow();
Console.WriteLine(failed == 0 ? "全部 PASS" : $"FAIL {failed} 件");
return failed == 0 ? 0 : 1;

static class Ns
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";
    [StructLayout(LayoutKind.Sequential)] private struct Point { public double X, Y; }
    [DllImport(Lib)] private static extern nint objc_getClass(string name);
    [DllImport(Lib)] private static extern nint sel_registerName(string name);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern nint Send(nint self, nint sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern nint Text(nint self, nint sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern void Post(nint self, nint sel, nint item, byte atStart);
    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    private static extern nint Make(nint self, nint sel, nuint type, Point at, nuint flags, double time, nint window, nint context, nint chars, nint bare, byte repeat, ushort code);

    public static void Key(bool down, double time, ushort code)
    {
        nint app = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        nint windows = Send(app, sel_registerName("windows"));
        nint window = Send(windows, sel_registerName("firstObject"));
        nint number = Send(window, sel_registerName("windowNumber"));
        nint text = Text(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), "a");
        nint item = Make(objc_getClass("NSEvent"), sel_registerName("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
            down ? 10u : 11u, default, 0, time, number, 0, text, text, 0, code);
        Post(app, sel_registerName("postEvent:atStart:"), item, 0);
    }
}
