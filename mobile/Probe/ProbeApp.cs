using System.Numerics;
using System.Text;
using Android.Util;
using Raylib_cs;

namespace TakeTaiko.Mobile;

// お試しアプリの画面：太鼓を叩いて、絵・音・タッチを確かめる
//   ゲームと同じように、1920×1080 の絵に描いてから、画面に合わせて出す
internal static unsafe class ProbeApp
{
    private const int W = 1920, H = 1080;
    private const string Kanji = "×使備出動取受叩右合同回均変外大太字安定実左平押指数時最本止消準画目秒終絵設速遅際面音鳴鼓（）：";
    private static readonly Vector2 Drum = new(960, 1010);
    private const float DonRadius = 330, DrumRadius = 430;

    // なめらかな丸（ゲームのシェーダーと同じ書き方。OpenGL ES 3.0 で読めるかの確認も兼ねる）
    private const string CircleShader = "#version 300 es\nprecision highp float;\n" +
        "in vec2 fragTexCoord; in vec4 fragColor; out vec4 finalColor;\n" +
        "void main() { float d = length(fragTexCoord - 0.5) * 2.0; float w = fwidth(d); finalColor = vec4(fragColor.rgb, fragColor.a * (1.0 - smoothstep(1.0 - w * 1.5, 1.0, d))); }";

    private static Font font;
    private static Shader circle;
    private static Texture2D white;
    private static readonly float[] light = new float[4];   // 左カッ・左ドン・右ドン・右カッ
    private static readonly int[] counts = new int[4];
    private static readonly List<double> delays = [], errors = [];
    private static readonly HashSet<int> fingers = [];
    private static int most;
    private static bool high = true, quit;
    private static float worst, worstShown, second;

    private static readonly (Rectangle Box, Func<string> Text, Action Do)[] buttons =
    [
        (new(40, 380, 400, 90), () => "音の設定を変える", ProbeAudio.NextBuffer),
        (new(40, 490, 400, 90), () => high ? "画面：速い（120Hz）" : "画面：60Hz", () => { high = !high; MainActivity.SetHighRefresh(high); }),
        (new(1480, 380, 400, 90), () => ProbeAudio.Ticking ? "リズムを止める" : "リズムを鳴らす", () => { errors.Clear(); ProbeAudio.ToggleTick(); }),
        (new(1480, 490, 400, 90), () => "数字を消す", () => { errors.Clear(); delays.Clear(); Array.Clear(counts); most = 0; worstShown = 0; }),
        (new(1660, 30, 220, 80), () => "終わる", () => quit = true),
    ];

    public static volatile bool WindowReady;

    public static void Run()
    {
        Raylib.SetConfigFlags(ConfigFlags.VSyncHint);
        Raylib.InitWindow(0, 0, "TakeTaiko");
        WindowReady = true;
        Raylib.SetTargetFPS(0);
        Native.TakeHookTouch();
        Log.Info(MainActivity.Tag, $"画面 {Raylib.GetScreenWidth()}x{Raylib.GetScreenHeight()} / {MainActivity.Device}");

        int[] codes = Enumerable.Range(32, 95).Concat(Enumerable.Range(0x3000, 0x100)).Concat(Kanji.Select(c => (int)c)).Distinct().ToArray();
        byte[] type = Encoding.ASCII.GetBytes(".ttf\0");
        fixed (byte* t = type) fixed (byte* data = MainActivity.Font) fixed (int* c = codes)
            font = Raylib.LoadFontFromMemory((sbyte*)t, data, MainActivity.Font.Length, 44, c, codes.Length);
        Raylib.SetTextureFilter(font.Texture, TextureFilter.Bilinear);
        circle = Raylib.LoadShaderFromMemory(null!, CircleShader);
        Image dot = Raylib.GenImageColor(2, 2, Color.White); white = Raylib.LoadTextureFromImage(dot); Raylib.UnloadImage(dot);
        RenderTexture2D canvas = Raylib.LoadRenderTexture(W, H);
        Raylib.SetTextureFilter(canvas.Texture, TextureFilter.Bilinear);
        ProbeAudio.Start();
        Log.Info(MainActivity.Tag, $"準備OK 字 {font.GlyphCount} / シェーダー {Raylib.IsShaderValid(circle)} / 絵 {Raylib.IsRenderTextureValid(canvas)} / {ProbeAudio.Status}");

        int seconds = 0; bool visible = false;
        while (!quit && !Raylib.WindowShouldClose())
        {
            // raylib は、通知を引き下げただけでも（手前の窓でなくなると）止まる。見えている間は動かし続けて、裏に回ったら止める
            bool now = Native.TakeVisible() != 0;
            if (now != visible)
            {
                visible = now;
                if (now) Raylib.SetWindowState(ConfigFlags.AlwaysRunWindow); else Raylib.ClearWindowState(ConfigFlags.AlwaysRunWindow);
                Log.Info(MainActivity.Tag, now ? "見えている" : "裏に回った");
            }
            float dt = Raylib.GetFrameTime();
            worst = Math.Max(worst, dt); second += dt;
            if (second >= 1)
            {
                worstShown = worst; worst = 0; second = 0;
                if (++seconds <= 60) Log.Info(MainActivity.Tag, $"動いてる FPS {Raylib.GetFPS()} いちばん遅いコマ {worstShown * 1000:0}ms");
            }
            for (int i = 0; i < 4; i++) light[i] = Math.Max(0, light[i] - dt * 7);

            Rectangle view = View();
            Touch touch;
            while (Native.TakeNextTouch(&touch) != 0) OnTouch(touch, view);

            Raylib.BeginTextureMode(canvas); Draw(); Raylib.EndTextureMode();
            Raylib.BeginDrawing();
            Raylib.ClearBackground(Color.Black);
            Raylib.DrawTexturePro(canvas.Texture, new Rectangle(0, 0, W, -H), view, Vector2.Zero, 0, Color.White);
            Raylib.EndDrawing();
        }
        ProbeAudio.Stop();
        Raylib.CloseWindow();
    }

    // 1920×1080 を、形を変えずに画面いっぱいに置く場所
    private static Rectangle View()
    {
        float sw = Raylib.GetScreenWidth(), sh = Raylib.GetScreenHeight(), s = Math.Min(sw / W, sh / H);
        return new Rectangle((sw - W * s) / 2, (sh - H * s) / 2, W * s, H * s);
    }

    private static void OnTouch(Touch t, Rectangle view)
    {
        if (t.Action == 0) { fingers.Remove(t.Id); return; }
        fingers.Add(t.Id); most = Math.Max(most, fingers.Count);
        int nw, nh; Native.TakeWindowSize(&nw, &nh);
        if (nw == 0 || nh == 0) return;
        var p = new Vector2((t.X / nw * Raylib.GetScreenWidth() - view.X) / view.Width * W, (t.Y / nh * Raylib.GetScreenHeight() - view.Y) / view.Height * H);
        foreach (var b in buttons) if (Raylib.CheckCollisionPointRec(p, b.Box)) { b.Do(); return; }
        if (p.Y < 330) return;

        // 太鼓の面はドン、その外はどこでもカッ。まん中で左右に分ける
        bool isDon = Vector2.Distance(p, Drum) <= DonRadius, left = p.X < Drum.X;
        ProbeAudio.Hit(isDon);
        double age = (Native.TakeNowNs() - t.EventNs) / 1e6;
        delays.Add(age); if (delays.Count > 200) delays.RemoveAt(0);
        if (ProbeAudio.Ticking) { errors.Add(ProbeAudio.TapError(age)); if (errors.Count > 200) errors.RemoveAt(0); }
        int part = left ? (isDon ? 1 : 0) : (isDon ? 2 : 3);
        light[part] = 1; counts[part]++;
        if (counts.Sum() <= 5) Log.Info(MainActivity.Tag, $"叩いた {(left ? "左" : "右")}{(isDon ? "ドン" : "カッ")} 受け取りまで {age:0.0}ms");
    }

    private static void Draw()
    {
        Raylib.ClearBackground(new Color(74, 18, 40, 255));
        var red = new Color(226, 58, 91, 255); var blue = new Color(84, 180, 205, 255);
        Circle(Drum, DrumRadius + 14, Color.Black);
        Circle(Drum, DrumRadius, new Color(84, 40, 26, 255));
        Half(Drum, DrumRadius, true, blue, light[0]); Half(Drum, DrumRadius, false, blue, light[3]);
        Circle(Drum, DonRadius + 10, Color.Black);
        Circle(Drum, DonRadius, new Color(247, 239, 225, 255));
        Half(Drum, DonRadius, true, red, light[1]); Half(Drum, DonRadius, false, red, light[2]);
        Raylib.DrawRectangleRec(new Rectangle(Drum.X - 2, Drum.Y - DrumRadius, 4, DrumRadius), new Color(0, 0, 0, 90));

        Text("TakeTaiko　Android おためし", 40, 28, 44, Color.White);
        Text($"{MainActivity.Device}　画面 {Raylib.GetScreenWidth()}×{Raylib.GetScreenHeight()}　使える速さ {MainActivity.DisplayModes}Hz", 40, 92, 30, Soft);
        Text($"FPS {Raylib.GetFPS()}　1秒でいちばん遅いコマ {worstShown * 1000:0.0}ms", 40, 140, 38, Color.White);
        Text(ProbeAudio.Status, 40, 196, 32, Soft);
        Text(delays.Count == 0 ? "太鼓を叩いてみて（面がドン、外がカッ）" : $"タッチを受け取るまで　平均 {delays.Average():0.0}ms・最大 {delays.Max():0.0}ms　同時押し 最大 {most}本　取りこぼし {Native.TakeDroppedTouches()}", 40, 244, 32, Soft);
        if (ProbeAudio.Ticking)
            Text(errors.Count < 4 ? "リズムに合わせて叩いてね" : $"リズムとのずれ　平均 {errors.Average():+0.0;-0.0}ms・ばらつき {Spread():0.0}ms（{errors.Count}回）", 40, 292, 32, new Color(255, 216, 79, 255));

        foreach (var b in buttons)
        {
            Raylib.DrawRectangleRounded(b.Box, 0.3f, 8, new Color(50, 14, 28, 255));
            string s = b.Text(); float size = 34, w = Raylib.MeasureTextEx(font, s, size, 0).X;
            Text(s, b.Box.X + (b.Box.Width - w) / 2, b.Box.Y + (b.Box.Height - size) / 2, size, Color.White);
        }
        string[] names = ["左カッ", "左ドン", "右ドン", "右カッ"]; float[] xs = [150, 330, 1470, 1650];
        for (int i = 0; i < 4; i++) { Text(names[i], xs[i], 930, 34, Soft); Text(counts[i].ToString(), xs[i], 972, 54, Color.White); }
    }

    private static readonly Color Soft = new(240, 211, 218, 255);
    private static double Spread() { double a = errors.Average(); return Math.Sqrt(errors.Average(e => (e - a) * (e - a))); }
    private static void Text(string s, float x, float y, float size, Color c) => Raylib.DrawTextEx(font, s, new Vector2(x, y), size, 0, c);

    private static void Circle(Vector2 at, float r, Color c)
    {
        Raylib.BeginShaderMode(circle);
        Raylib.DrawTexturePro(white, new Rectangle(0, 0, 2, 2), new Rectangle(at.X - r, at.Y - r, r * 2, r * 2), Vector2.Zero, 0, c);
        Raylib.EndShaderMode();
    }

    private static void Half(Vector2 at, float r, bool left, Color c, float alpha)
    {
        if (alpha <= 0) return;
        Raylib.BeginShaderMode(circle);
        Raylib.DrawTexturePro(white, new Rectangle(left ? 0 : 1, 0, 1, 2), new Rectangle(left ? at.X - r : at.X, at.Y - r, r, r * 2), Vector2.Zero, 0, Raylib.ColorAlpha(c, alpha));
        Raylib.EndShaderMode();
    }
}
