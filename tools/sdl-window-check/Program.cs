using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Raylib_cs;
using TakeTaikoSimulator;
using TakeTaikoSimulator.Platform;

// 窓とキー入力の入り口（AppWindow）を、raylib と SDL3 の両方で確かめる（12/27。Mac だけ。使い方は tools/CHECKS.md）
//   check raylib|sdl  … 描いた絵を書き出して、窓の大きさ・マウス・文字・日本語入力を確かめる
//   compare           … 2つの絵を比べる。本体に、AppWindow を通さない呼び出しが残っていないかも見る
//   pace raylib|sdl <上限> <vsync 0/1> <秒>  … 画面を出す間隔
int failed = 0;
void Check(bool ok, string name) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}"); if (!ok) failed++; }
int Done() { Console.WriteLine(failed == 0 ? "全部 PASS" : $"FAIL {failed} 件"); return failed == 0 ? 0 : 1; }
string Shot(string mode) => Path.Combine(AppContext.BaseDirectory, $"{mode}.rgba");
Raylib.SetTraceLogLevel(TraceLogLevel.Warning);

if (args[0] == "compare")
{
    byte[] a = File.ReadAllBytes(Shot("raylib")), b = File.ReadAllBytes(Shot("sdl"));
    int worst = 0, different = 0; bool same = a.Length == b.Length;
    for (int i = 0; same && i < a.Length; i++) { int d = i % 4 == 3 ? 0 : Math.Abs(a[i] - b[i]); worst = Math.Max(worst, d); if (d > 1) different++; }
    Check(same && a.Distinct().Count() > 50, $"絵の大きさが同じで、まっくろではない（{a.Length} / {b.Length}）");
    Check(worst <= 1, $"raylib の窓と SDL3 の窓で、同じ絵になる（差の最大 {worst}・2以上ちがう所 {different}）");

    string source = args[1];
    var direct = new Regex(@"(?<![\w.])Raylib\.(Is(Key|Mouse|Window|File|Cursor)|Get(Key|Char|Mouse|Screen|Render|Monitor|Current|Window|Time|FrameTime|FPS|Dropped|Clip|FontDefault|Touch)|Set(Window|Target|Exit|Clip|Config|Mouse)|InitWindow|CloseWindow|WindowShould|Toggle|DrawText\(|(Begin|End)(Drawing|TextureMode|Mode2D|Scissor))");
    // ここだけは直接でよい：入り口そのもの・標準の字（SDL3 では使わない）・Mac の窓に無いアイコン・Windows だけの古い枠なし
    string[] allowed = { "AppWindow.cs", "FontManager.cs", "AppIcon.cs", "Screen.cs:ToggleBorderless" };
    var left = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/"))
        .SelectMany(f => File.ReadLines(f).Select((line, n) => (File: Path.GetFileName(f), Line: n + 1, Match: direct.Match(line.Split("//")[0]))))
        .Where(x => x.Match.Success && !allowed.Contains(x.File) && !(x.File == "Screen.cs" && x.Match.Value.Contains("Toggle"))).ToList();
    foreach (var x in left) Console.WriteLine($"  {x.File}:{x.Line} {x.Match.Value}");
    Check(left.Count == 0, "本体に、AppWindow を通さない窓・キー・時計の呼び出しが無い");
    return Done();
}

bool sdl = args[1] == "sdl";
AppWindow.Init(sdl ? WindowSystemType.Sdl3 : WindowSystemType.Raylib, 640, 360, "sdl-window-check");
Check(AppWindow.IsSdl == sdl, $"{AppWindow.Name(AppWindow.Active)} の窓を作れる {AppWindow.FallbackReason}");
void Frame() { AppWindow.BeginDrawing(); Raylib.ClearBackground(Color.Black); AppWindow.EndDrawing(); }

if (args[0] == "pace")
{
    int cap = int.Parse(args[2]); double seconds = double.Parse(args[4]);
    if (args[3] == "1") AppWindow.SetWindowState(ConfigFlags.VSyncHint);
    AppWindow.SetTargetFPS(cap);
    for (int i = 0; i < 60; i++) Frame();
    var times = new List<double>(); long start = Stopwatch.GetTimestamp(); double now;
    while ((now = Stopwatch.GetElapsedTime(start).TotalSeconds) < seconds) { times.Add(now); Frame(); }
    var gaps = times.Zip(times.Skip(1), (a, b) => (b - a) * 1000).Order().ToList();
    var filled = times.Select(t => (int)(t * 60)).ToHashSet(); int slots = (int)(seconds * 60) - 1;
    Console.WriteLine($"{args[1],-6} 上限{cap,3} 垂直同期{args[3]}  {1000 / gaps.Average():0.0} FPS（表示 {AppWindow.GetFPS()}）  間隔 1% {gaps[gaps.Count / 100]:0.0} / 中央 {gaps[gaps.Count / 2]:0.0} / 99% {gaps[(int)(gaps.Count * .99)]:0.0} / 最大 {gaps[^1]:0.0} ms  60Hz で絵なし {Enumerable.Range(0, slots).Count(i => !filled.Contains(i))}/{slots}");
    AppWindow.CloseWindow();
    return 0;
}

// ----- 絵：窓の中に直接・画像の中・その入れ子・切り抜き・拡大 -----
AppWindow.SetTargetFPS(60);
for (int i = 0; i < 20; i++) { if (!sdl) Raylib.SetWindowFocused(); Frame(); }
RenderTexture2D big = Raylib.LoadRenderTexture(1280, 720), small = Raylib.LoadRenderTexture(200, 100);
void Shapes(float shift)
{
    Raylib.DrawRectangleGradientH(10, 10, 300, 80, Color.Red, Color.Blue);
    Raylib.DrawCircle(200, 200, 70, new Color(80, 220, 120, 180));
    Raylib.DrawRing(new(420, 200), 30, 60, 0, 270, 40, Color.Gold);
    Raylib.DrawRectangleRounded(new(30 + shift, 260, 220, 60), 0.6f, 12, new Color(255, 255, 255, 120));
    Raylib.DrawTriangle(new(500, 60), new(460, 130), new(560, 130), Color.Purple);
    Raylib.DrawLineEx(new(5, 350), new(600, 30), 5, Color.SkyBlue);
}
AppWindow.BeginTextureMode(small); Raylib.ClearBackground(Color.DarkGreen); Raylib.DrawRectangle(10, 10, 60, 20, Color.White); AppWindow.EndTextureMode();
AppWindow.BeginTextureMode(big); Raylib.ClearBackground(Color.DarkBlue);
AppWindow.BeginMode2D(new Camera2D { Offset = new(40, 20), Zoom = 1.7f }); Shapes(0);
AppWindow.BeginScissorMode(100, 400, 500, 120); Raylib.DrawRectangle(0, 0, 1280, 720, new Color(255, 120, 0, 160)); AppWindow.EndScissorMode();
AppWindow.EndMode2D(); Raylib.DrawRectangle(1100, 600, 150, 90, Color.Lime); AppWindow.EndTextureMode();
AppWindow.BeginDrawing(); Raylib.ClearBackground(new Color(20, 20, 30, 255));
Raylib.DrawTexturePro(big.Texture, new(0, 0, 1280, -720), new(0, 0, AppWindow.GetScreenWidth(), AppWindow.GetScreenHeight()), Vector2.Zero, 0, Color.White);
Raylib.DrawTexturePro(small.Texture, new(0, 0, 200, -100), new(420, 240, 200, 100), Vector2.Zero, 0, Color.White);
AppWindow.BeginScissorMode(300, 30, 200, 100); Raylib.DrawRectangle(0, 0, 640, 360, new Color(255, 0, 255, 120)); AppWindow.EndScissorMode();
AppWindow.BeginMode2D(new Camera2D { Offset = new(330, 180), Zoom = 0.5f }); Shapes(30); AppWindow.EndMode2D();
Raylib.DrawRectangle(600, 320, 30, 30, Color.White);
Rlgl.DrawRenderBatchActive();
int pw = AppWindow.GetRenderWidth(), ph = AppWindow.GetRenderHeight();
unsafe { byte* p = Rlgl.ReadScreenPixels(pw, ph); File.WriteAllBytes(Shot(args[1]), new Span<byte>(p, pw * ph * 4).ToArray()); Raylib.MemFree(p); }
AppWindow.EndDrawing();
Check(AppWindow.GetScreenWidth() == 640 && AppWindow.GetScreenHeight() == 360 && pw >= 640, $"窓の大きさ {AppWindow.GetScreenWidth()}×{AppWindow.GetScreenHeight()}・画素 {pw}×{ph}");

// ----- 窓：大きさ・場所・枠・全画面 -----
AppWindow.SetWindowSize(800, 450); Frame(); Frame();
Check(AppWindow.GetScreenWidth() == 800 && AppWindow.GetRenderWidth() == 800 * pw / 640, "大きさを変えられる");
Vector2 origin = AppWindow.GetMonitorPosition(AppWindow.GetCurrentMonitor());
AppWindow.SetWindowPosition((int)origin.X + 200, (int)origin.Y + 150); Frame(); Frame();
Check(AppWindow.GetWindowPosition() == origin + new Vector2(200, 150), $"場所を変えられる（{AppWindow.GetWindowPosition()}）");
int mw = AppWindow.GetMonitorWidth(AppWindow.GetCurrentMonitor()), mh = AppWindow.GetMonitorHeight(AppWindow.GetCurrentMonitor());
Console.WriteLine($"モニター {mw}×{mh}");
if (sdl)   // raylib の全画面は、今の動きのまま（ここでは確かめない）
{
    AppWindow.SetWindowState(ConfigFlags.UndecoratedWindow); Check(AppWindow.IsWindowState(ConfigFlags.UndecoratedWindow), "枠を消せる");
    AppWindow.ClearWindowState(ConfigFlags.UndecoratedWindow); Check(!AppWindow.IsWindowState(ConfigFlags.UndecoratedWindow), "枠を戻せる");
    for (int round = 1; round <= 2; round++)
    {
        AppWindow.ToggleFullscreen(); for (int i = 0; i < 10; i++) Frame();
        Check(AppWindow.IsWindowFullscreen() && AppWindow.GetScreenWidth() == mw && AppWindow.GetScreenHeight() == mh, $"全画面（{round}回目）{AppWindow.GetScreenWidth()}×{AppWindow.GetScreenHeight()}・画素 {AppWindow.GetRenderWidth()}×{AppWindow.GetRenderHeight()}");
        AppWindow.ToggleFullscreen(); for (int i = 0; i < 10; i++) Frame();
        Check(!AppWindow.IsWindowFullscreen() && AppWindow.GetScreenWidth() == 800, $"窓に戻る（{round}回目）{AppWindow.GetScreenWidth()}×{AppWindow.GetScreenHeight()}");
    }
}

// ----- マウス -----
for (int i = 0; i < 30; i++) Frame();
Ns.Mouse(5, 300, 200); Frame();
// SDL3 は、流したイベントの座標ではなく、本物のカーソルの場所を見る。どちらでも、窓の中の座標として合っていればよい
Vector2 real = Ns.Cursor() - AppWindow.GetWindowPosition(), mouse = AppWindow.GetMousePosition();
Check(Vector2.Distance(mouse, new(300, 200)) < 1.1f || Vector2.Distance(mouse, real) < 3f, $"マウスの場所（{mouse}・本物のカーソル {real}）");
Ns.Mouse(1, 300, 200); Frame();
bool down = AppWindow.IsMouseButtonDown(MouseButton.Left) && AppWindow.IsMouseButtonPressed(MouseButton.Left); Frame();
bool held = AppWindow.IsMouseButtonDown(MouseButton.Left) && !AppWindow.IsMouseButtonPressed(MouseButton.Left);
Ns.Mouse(2, 300, 200); Frame();
Check(down && held && !AppWindow.IsMouseButtonDown(MouseButton.Left), "クリックは最初の1回だけ・離せば終わる");
if (sdl) { Ns.Mouse(1, 300, 200); Ns.Mouse(2, 300, 200); Frame(); Check(AppWindow.IsMouseButtonPressed(MouseButton.Left) && !AppWindow.IsMouseButtonDown(MouseButton.Left), "1フレームの間のクリックも消えない"); }

// ----- 押し続けたとき -----
if (!AppWindow.IsWindowFocused()) { Console.WriteLine("やり直し：途中で窓が後ろに行ったので、キーを確かめられない（ほかのアプリを触らずに、もう一度）"); return 2; }
Ns.Key(true, 3, "f"); Frame(); bool repeatFirst = AppWindow.IsKeyPressedRepeat(KeyboardKey.F);
Ns.Key(true, 3, "f", repeat: true); Frame();
Check(!repeatFirst && AppWindow.IsKeyPressedRepeat(KeyboardKey.F) && AppWindow.IsKeyDown(KeyboardKey.F), "押し続けると、くり返しが分かる");
Ns.Key(false, 3, "f"); Frame();
Check(!AppWindow.IsKeyDown(KeyboardKey.F) && !AppWindow.IsKeyPressedRepeat(KeyboardKey.F), "離すと終わる");

// ----- 文字と日本語入力 -----
string Chars() { string s = ""; for (int c; (c = AppWindow.GetCharPressed()) > 0;) s += char.ConvertFromUtf32(c); return s; }
if (sdl)
{
    string composition = "", committed = ""; int cursor = 0;
    SdlWindow.CompositionChanged = (text, at) => (composition, cursor) = (text, at); SdlWindow.CompositionCommitted = text => committed += text;
    Ns.Key(true, 3, "f"); Ns.Key(false, 3, "f"); Frame();
    Check(!Ns.TextView() && KeyIs(KeyboardKey.F), "文字の欄がないときは、日本語入力が切れていて、キーだけ届く");
    Check(Chars() == "f", "日本語入力が切れている欄（数字など）でも、キーの字が届く");
    Ns.Key(true, 0x53, "1"); Ns.Key(false, 0x53, "1"); Ns.Key(true, 0x33, "\x7f"); Ns.Key(false, 0x33, "\x7f"); Frame();
    Check(Chars() == "1", "テンキーの字が届き、消すキーは字にならない");
    var box = new Rectangle(100, 100, 300, 40);
    SdlWindow.UpdateTextInput(true, box, 120); Frame();
    Check(Ns.TextView(), "文字の欄に入ると、日本語入力が使える");
    Ns.Insert("a漢😀"); Frame(); string typed = Chars();
    Check(typed == "a漢😀", $"文字が届く（{typed}）");
    Ns.Marked("たいこ😀", 2); Frame();
    Check(composition == "たいこ😀" && cursor == 2, $"変換中の文字とカーソル（{composition}・{cursor}）");
    Ns.Key(true, 0x24, "\r", text: false); Frame();
    bool enterHidden = !KeyIs(KeyboardKey.Enter);
    Ns.Key(false, 0x24, "\r"); Frame();
    Check(enterHidden, "変換中の Enter は、ゲームに届かない");
    // Enter で、日本語入力が自分で確定していることもある。まだなら、ここで確定する
    if (committed.Length == 0) { Ns.Marked("太鼓", 2); Frame(); Ns.Insert("太鼓"); Frame(); }
    Check(committed.Length > 0 && composition == "" && Chars() == "", $"確定した文字は、確定した文字として届く（{committed}）");
    Ns.Marked("とちゅう", 4); Frame(); SdlWindow.UpdateTextInput(false, default, 0); Frame();
    Check(composition == "" && !Ns.TextView(), "欄から出ると、変換をやめる");
    Ns.Key(true, 3, "f"); Ns.Key(false, 3, "f"); Frame();
    Check(KeyIs(KeyboardKey.F), "そのあとも、キーが届く");
}
else { Ns.Key(true, 3, "f"); Ns.Key(false, 3, "f"); Frame(); Check(Chars() == "f", "文字が届く"); }
bool KeyIs(KeyboardKey key) { bool found = false; for (int k; (k = AppWindow.GetKeyPressed()) != 0;) found |= k == (int)key; return found; }

// ----- 時計・閉じる -----
double before = AppWindow.GetTime(); for (int i = 0; i < 60; i++) { Frame(); AppWindow.GetFPS(); }
double took = AppWindow.GetTime() - before;
Check(took is > 0.9 and < 1.15 && AppWindow.GetFrameTime() is > 0.010f and < 0.025f && AppWindow.GetFPS() is >= 55 and <= 65, $"60回で {took:0.000} 秒・{AppWindow.GetFPS()} FPS");
Check(!AppWindow.WindowShouldClose(), "勝手に閉じない");
Ns.CloseButton(); Frame();
bool closing = AppWindow.WindowShouldClose(); Frame();
Check(closing && !AppWindow.WindowShouldClose(), "閉じるボタンが分かる");
Raylib.UnloadRenderTexture(big); Raylib.UnloadRenderTexture(small);
AppWindow.CloseWindow();
return Done();

// 自分のプロセスの窓だけに、キー・マウス・日本語入力のイベントを流す（キーボードも、ほかのアプリへの許可もいらない）
static class Ns
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";
    [StructLayout(LayoutKind.Sequential)] private struct Point { public double X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Range { public nuint At, Length; }
    [DllImport(Lib)] private static extern nint objc_getClass(string name);
    [DllImport(Lib)] private static extern nint sel_registerName(string name);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern nint Send(nint self, nint sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern nint Send(nint self, nint sel, nint value);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern byte Ask(nint self, nint sel, nint value);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern nint Text(nint self, nint sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern void Post(nint self, nint sel, nint item, byte atStart);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern void InsertText(nint self, nint sel, nint text, Range replace);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] private static extern void SetMarked(nint self, nint sel, nint text, Range selected, Range replace);
    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    private static extern nint MakeKey(nint self, nint sel, nuint type, Point at, nuint flags, double time, nint window, nint context, nint chars, nint bare, byte repeat, ushort code);
    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    private static extern nint MakeMouse(nint self, nint sel, nuint type, Point at, nuint flags, double time, nint window, nint context, nint number, nint clicks, float pressure);

    [DllImport("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")] private static extern nint CGEventCreate(nint source);
    [DllImport("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")] private static extern Point CGEventGetLocation(nint item);
    public static Vector2 Cursor() { Point p = CGEventGetLocation(CGEventCreate(0)); return new((float)p.X, (float)p.Y); }

    private static nint App => Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
    private static nint Window => Send(Send(App, sel_registerName("windows")), sel_registerName("firstObject"));
    private static nint String(string s) => Text(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), s);
    private static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
    private static nint Responder => Send(Window, sel_registerName("firstResponder"));

    public static void Key(bool down, ushort code, string chars, bool repeat = false, bool text = true) =>
        Post(App, sel_registerName("postEvent:atStart:"), MakeKey(objc_getClass("NSEvent"), sel_registerName("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
            down ? 10u : 11u, default, 0, Now, Send(Window, sel_registerName("windowNumber")), 0, String(chars), String(chars), repeat ? (byte)1 : (byte)0, code), 0);

    // y は上から。NSEvent は下から
    public static void Mouse(uint type, double x, double y) =>
        Post(App, sel_registerName("postEvent:atStart:"), MakeMouse(objc_getClass("NSEvent"), sel_registerName("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:"),
            type, new Point { X = x, Y = AppWindow.GetScreenHeight() - y }, 0, Now, Send(Window, sel_registerName("windowNumber")), 0, 0, 1, 1), 0);

    // 日本語入力が呼ぶのと同じ関数（NSTextInputClient）を、窓の文字の係に直接呼ぶ
    public static bool TextView() => Ask(Responder, sel_registerName("respondsToSelector:"), sel_registerName("setMarkedText:selectedRange:replacementRange:")) != 0;
    private static readonly Range None = new() { At = (nuint)long.MaxValue };
    public static void Insert(string s) => InsertText(Responder, sel_registerName("insertText:replacementRange:"), String(s), None);
    public static void Marked(string s, int cursor) => SetMarked(Responder, sel_registerName("setMarkedText:selectedRange:replacementRange:"), String(s), new Range { At = (nuint)cursor }, None);
    public static void CloseButton() => Send(Window, sel_registerName("performClose:"), 0);
}
