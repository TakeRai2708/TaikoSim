using System.Runtime.InteropServices;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;
// Linux/Mesaの画面を作らないOpenGLで、本物の描画コードを実行して画素を読む。
// Windowsのゲーム起動や入力・音声の確認とは別。EGLはこの確認用だけの依存。
// 本体の Release ビルド後にリポジトリ直下で dotnet run --project tools/dancer-check -c Release
string library = Path.GetFullPath("TaikoSim/bin/Release/net10.0-windows/runtimes/linux-x64/native/libraylib.so");
NativeLibrary.SetDllImportResolver(typeof(Raylib).Assembly, (name, _, _) => name == "raylib" ? NativeLibrary.Load(library) : IntPtr.Zero);
var skin = Directory.CreateTempSubdirectory("dancer-test-");
IntPtr display = Egl.eglGetPlatformDisplay(0x31DD, IntPtr.Zero, IntPtr.Zero);
if (Egl.eglInitialize(display, out int major, out int minor) == 0) throw new Exception("EGL initialize: " + Egl.eglGetError());
IntPtr surface = IntPtr.Zero, context = IntPtr.Zero;
bool initialized = false;
RenderTexture2D target = default;
int passed = 0;
void Check(bool value, string description) { if (!value) throw new Exception(description); passed++; }
try
{
    Check(Egl.eglBindAPI(0x30A2) != 0, "OpenGL API");
    int[] attributes = { 0x3033, 1, 0x3040, 8, 0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, 0x3038 };
    Check(Egl.eglChooseConfig(display, attributes, out IntPtr config, 1, out int count) != 0 && count > 0, "EGL config");
    surface = Egl.eglCreatePbufferSurface(display, config, new[] { 0x3057, 1, 0x3056, 1, 0x3038 });
    context = Egl.eglCreateContext(display, config, IntPtr.Zero, new[] { 0x3098, 3, 0x30FB, 3, 0x30FD, 1, 0x3038 });
    Check(surface != IntPtr.Zero && context != IntPtr.Zero && Egl.eglMakeCurrent(display, surface, surface, context) != 0, "EGL context");
    unsafe { Rlgl.LoadExtensions((void*)NativeLibrary.GetExport(NativeLibrary.Load("libEGL.so.1"), "eglGetProcAddress")); }
    Rlgl.GlInit(1920, 1080); initialized = true;
    Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
    typeof(SkinManager).GetProperty(nameof(SkinManager.CurrentPath))!.SetValue(null, skin.FullName);
    var folder = skin.CreateSubdirectory("Dancer/Test/0");
    File.WriteAllText(Path.Combine(folder.FullName, "Config.json"), """
        {
          "inMotionMeasureCount":1, "loopMotionMeasureCount":4, "outMotionMeasureCount":1,
          "dancerInX":[8,24,40,56,72], "dancerInY":[16,16,16,16,16],
          "dancerLoopX":[8,24,40,56,72], "dancerLoopY":[16,16,16,16,16],
          "dancerInMotionIndex":[0,1], "dancerLoopMotionIndex":[0,1,2,3]
        }
        """);
    // 色でコマ番号を識別。登場の最後と通常の踊りの先頭は同じ絵。
    void Save(string motion, int index, int red)
    {
        var image = Raylib.GenImageColor(16, 16, new Color(red, 0, 0, 255));
        try { Check(Raylib.ExportImage(image, Path.Combine(folder.CreateSubdirectory(motion).FullName, $"{index}.png")), "PNG"); }
        finally { Raylib.UnloadImage(image); }
    }
    Save("In", 0, 10);
    Save("In", 1, 20);
    for (int i = 0; i < 4; i++) Save("Loop", i, 20 + i * 10);
    var plan = new PlayDancers.Plan("Dancer/Test", [0,0,0,0,0], [0,0,0,40,80]);
    var dancers = new PlayDancers();
    target = Raylib.LoadRenderTexture(80, 16);
    void CheckFrame(string label, params int[] expected)
    {
        Raylib.BeginTextureMode(target);
        Raylib.ClearBackground(Color.Black);
        dancers.Draw();
        Raylib.EndTextureMode();
        Image image = Raylib.LoadImageFromTexture(target.Texture);
        try
        {
            for (int i = 0; i < expected.Length; i++)
            {
                var red = Raylib.GetImageColor(image, 8 + i * 16, 8).R;
                Check(red == expected[i], $"{label} slot={i} expected={expected[i]} actual={red}");
            }
        }
        finally { Raylib.UnloadImage(image); }
    }
    void CheckMotion()
    {
        PlayDancers.Load(plan);
        foreach (int fps in new[] { 30, 60, 120, 144 })
        {
            dancers.Reset();
            void Advance(int ticks, int gauge)
            {
                for (int i = 0; i < ticks; i++) dancers.Update(1f / fps, gauge, 1.0);
            }
            Advance(1, 0);
            CheckFrame("登場", 10,10,10,0,0);
            Advance(fps * 3 / 4, 0);
            CheckFrame("着地", 20,20,20,0,0);
            Advance(fps / 3, 0);
            CheckFrame("踊り始め", 20,20,20,0,0);
            Advance(1, 40);
            CheckFrame("4体目登場", 20,20,20,10,0);
            Advance(fps + 1, 40);
            CheckFrame("4体で同期", 30,30,30,30,0);
            Advance(fps + 1, 80);
            CheckFrame("5体で同期", 40,40,40,40,40);
            Advance(fps + 2, 0);
            CheckFrame("退場後", 50,50,50,0,0);
            Advance(fps, 0);
            CheckFrame("2周目", 20,20,20,0,0);
        }
    }
    CheckMotion();

    // 先読み後にディスクの絵を変えても、用意済みの画像だけで同じ動きを描ける。
    var prefetch = typeof(PlayDancers).Assembly.GetType("TakeTaikoSimulator.Graphics.ImagePrefetch")!;
    prefetch.GetMethod("Prefetch")!.Invoke(null, [PlayDancers.ImagePaths(plan)]);
    Save("In", 0, 99);
    CheckMotion();
    Save("In", 0, 10);

    // aup2 では配置基準が左上。PNG と同じ位置・色で各コマを描く。
    void AddClip(string motion, int count)
    {
        var lines = new List<string> { "[scene.0]", "video.width=16", "video.height=16" };
        for (int i = 0; i < count; i++)
            lines.AddRange([$"[{i}]", $"frame={i},{i}", $"[{i}.0]", "effect.name=画像ファイル", $"ファイル={i}.png"]);
        File.WriteAllLines(Path.Combine(folder.FullName, motion, "Anime.aup2"), lines);
    }
    AddClip("In", 2);
    AddClip("Loop", 4);
    string configFile = Path.Combine(folder.FullName, "Config.json");
    File.WriteAllText(configFile, File.ReadAllText(configFile)
        .Replace("[8,24,40,56,72]", "[0,16,32,48,64]")
        .Replace("[16,16,16,16,16]", "[0,0,0,0,0]"));
    CheckMotion();

    // 静止画（演奏中の背景＝静止画）：踊りの1コマ目だけ。登場・退場の動きは無く、ゲージに合わせて出る・消える
    void CheckStill(string label, int firstRed)
    {
        PlayDancers.Load(plan, true);
        dancers.Reset();
        dancers.Update(1f / 60, 0, 1.0);
        CheckFrame(label + "：はじめ", firstRed, firstRed, firstRed, 0, 0);
        for (int i = 0; i < 200; i++) dancers.Update(1f / 60, 80, 1.0);
        CheckFrame(label + "：動かない・全員", firstRed, firstRed, firstRed, firstRed, firstRed);
        dancers.Update(1f / 60, 50, 1.0);
        CheckFrame(label + "：ゲージが下がる", firstRed, firstRed, firstRed, firstRed, 0);
    }
    CheckStill("aup2", 20);
    File.Delete(Path.Combine(folder.FullName, "In", "Anime.aup2"));
    File.Delete(Path.Combine(folder.FullName, "Loop", "Anime.aup2"));
    File.WriteAllText(configFile, File.ReadAllText(configFile)
        .Replace("[0,16,32,48,64]", "[8,24,40,56,72]")
        .Replace("[0,0,0,0,0]", "[16,16,16,16,16]"));
    Check(PlayDancers.ImagePaths(plan, true).Count() == 1, "静止画の先読みは1枚");
    CheckStill("連番", 20);
    Check(((System.Collections.ICollection)typeof(PlayDancers).GetField("loaded", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!).Count == 1, "静止画で読む絵は1枚");
    File.Delete(Path.Combine(folder.FullName, "Loop", "0.png"));   // 1コマ目の絵が無いスキンは、次のコマ
    CheckStill("1コマ目が無い連番", 30);
    Console.WriteLine($"PASS: {passed} checks (EGL {major}.{minor})");
}
finally
{
    if (initialized)
    {
        PlayDancers.Unload();
        SkinManager.Unload();
        if (target.Id != 0) Raylib.UnloadRenderTexture(target);
        Rlgl.GlClose();
    }
    Egl.eglMakeCurrent(display, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    if (context != IntPtr.Zero) Egl.eglDestroyContext(display, context);
    if (surface != IntPtr.Zero) Egl.eglDestroySurface(display, surface);
    Egl.eglTerminate(display);
    skin.Delete(true);
}
