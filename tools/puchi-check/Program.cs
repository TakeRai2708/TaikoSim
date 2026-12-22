using System.Reflection;
using TakeTaikoSimulator.Configs;
using System.Runtime.InteropServices;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;
// Linux/Mesaの画面を作らないOpenGLで、本物の描画コードを実行して画素を読む。
// Windowsのゲーム起動や入力・音声の確認とは別。EGLはこの確認用だけの依存。
// 本体の Release ビルド後にリポジトリ直下で dotnet run --project tools/puchi-check -c Release
string library = Path.GetFullPath("TaikoSim/bin/Release/net10.0-windows/runtimes/linux-x64/native/libraylib.so");
NativeLibrary.SetDllImportResolver(typeof(Raylib).Assembly, (name, _, _) => name == "raylib" ? NativeLibrary.Load(library) : IntPtr.Zero);
var skin = Directory.CreateTempSubdirectory("puchi-test-");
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
    var root = skin.CreateSubdirectory("Image/99.Common/PuchiChara");
    void Sprite(string id, string name, Color color)
    {
        var folder = root.CreateSubdirectory(id);
        Image source = Raylib.GenImageColor(64, 64, color);
        try { Check(Raylib.ExportImage(source, Path.Combine(folder.FullName, name)), "PNG"); }
        finally { Raylib.UnloadImage(source); }
    }
    Sprite("still", "Chara.png", Color.Red);
    File.WriteAllText(Path.Combine(root.FullName, "still", "Config.json"), """{"motion":0}""");
    Sprite("single", "Chara.png", Color.Red);
    Sprite("sequence", "0.png", Color.Red);
    Sprite("sequence", "1.png", Color.Blue);
    File.WriteAllText(Path.Combine(root.FullName, "sequence", "Config.json"),
        """{"ensoGameX":[100,200], "ensoGameY":130}""");
    Check(PuchiChara.Choices().Length == 4, "共通の横2コマ、スキンの単体と連番");
    var cfg = new PlayerAppearanceConfig { IsUsePuchiChara = true };
    var draw = typeof(PuchiChara).GetMethod("DrawAppearance", BindingFlags.Static | BindingFlags.NonPublic)!;
    target = Raylib.LoadRenderTexture(512, 320);
    Image Render(string id, double phase, bool goGo = false, int side = 0, float reaction = 0, bool demo = false)
    {
        cfg.PuchiCharaId = id;
        Raylib.BeginTextureMode(target);
        Raylib.ClearBackground(demo ? new Color(255, 244, 218, 255) : Color.Black);
        if (demo)
        {
            Raylib.DrawEllipse(256, 267, 52 - 14 * (float)Math.Pow(Math.Sin(phase * Math.PI), 2), 7, new Color(226, 199, 158, 255));
            Rlgl.PushMatrix();
            Rlgl.Translatef(256, 265, 0);
            Rlgl.Scalef(1.85f, 1.85f, 1);
            Rlgl.Translatef(-294, -265, 0);
        }
        draw.Invoke(null, [cfg, side, "ensoGame", phase, goGo, reaction]);
        if (demo) Rlgl.PopMatrix();
        Raylib.EndTextureMode();
        Image image = Raylib.LoadImageFromTexture(target.Texture);
        Raylib.ImageFlipVertical(ref image);
        return image;
    }
    int Top(string id, double phase, bool goGo = false, int side = 0, bool blue = false)
    {
        Image image = Render(id, phase, goGo, side);
        try
        {
            int x = id == "sequence" ? 132 + side * 100 : 276;
            for (int y = 0; y < 320; y++)
            {
                Color c = Raylib.GetImageColor(image, x, y);
                if (blue ? c.B > 180 : c.R > 180) return y;
            }
            return 320;
        }
        finally { Raylib.UnloadImage(image); }
    }
    int rest = Top("single", 0), jump = Top("single", .5);
    Check(rest < 320 && jump < rest && Top("single", .5, true) < jump, "単体・通常とゴーゴーの高さ");
    Check(rest == Top("single", 1), "1拍で戻る");
    Check(Top("sequence", .1) < 320 && Top("sequence", .6, side: 1, blue: true) < 320, "連番と2P座標");
    Check(Top("もちリーフ", 0) < 320 && Top("もちリーフ", .6) < 320, "共通素材の両コマ");
    Check(Top("missing", 0) == 320, "削除した ID を他の素材で置き換えない");
    Check(Top("still", 0) < 320 && Top("still", 0) == Top("still", .5, true), "静止画");
    Check(Top("single", .25) == Top("single", -0.75), "曲開始前も同じ拍で描画");
    cfg.IsUsePuchiChara = false;
    Check(Top("single", 0) == 320, "なし");
    cfg.IsUsePuchiChara = true;
    if (args.Length > 0)
    {
        Directory.CreateDirectory(args[0]);
        for (int i = 0; i < 240; i++)
        {
            float reaction = i % 60 < 19 ? MathF.Sin(i % 60 * MathF.PI / 19) : 0;
            Image frame = Render("もちリーフ", i % 30 / 30d, i is >= 60 and < 120,
                reaction: i < 120 ? 0 : i < 180 ? reaction : -reaction, demo: true);
            try { Check(Raylib.ExportImage(frame, Path.Combine(args[0], $"{i:D3}.png")), "書き出し"); }
            finally { Raylib.UnloadImage(frame); }
        }
    }
    Console.WriteLine($"PASS: {passed} checks (EGL {major}.{minor})");
}
finally
{
    if (initialized)
    {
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
