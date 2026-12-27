using System.Numerics;
using System.Text.RegularExpressions;
using Raylib_cs;

// 今のゲームと同じ描き方（raylib・OpenGL）。シェーダーはゲームのソースから、そのまま取り出して使う
sealed unsafe class RaylibCanvas : ICanvas
{
    private readonly int width, height; private readonly float scale;
    private readonly List<Texture2D> textures = [];
    private readonly RenderTexture2D canvas;
    private readonly Shader[] shaders = new Shader[4];
    private readonly Dictionary<string, int> places = [];
    private Blend blend; private Fx fx;
    public string Name => "raylib (OpenGL)";
    public int Draws { get; private set; }

    public RaylibCanvas(float scale, Pace pace, string game)
    {
        this.scale = scale; width = (int)(1920 * scale); height = (int)(1080 * scale);
        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.SetConfigFlags(ConfigFlags.HighDpiWindow | (pace == Pace.VSync ? ConfigFlags.VSyncHint : 0));
        Raylib.InitWindow(1440, 810, "raylib");
        Raylib.SetTargetFPS(pace switch { Pace.Cap60 => 60, Pace.Cap120 => 120, _ => 0 });
        if (int.TryParse(Environment.GetEnvironmentVariable("TAKE_FPS"), out int fps)) Raylib.SetTargetFPS(fps);   // ほかの上限を試す用
        canvas = Raylib.LoadRenderTexture(width, height);
        string Source(string file) => Regex.Match(File.ReadAllText(Path.Combine(game, "Graphics", file)), "#version 330.*?(?=\")", RegexOptions.Singleline).Value;
        shaders[(int)Fx.Sdf] = Raylib.LoadShaderFromMemory(null!, Source("DynamicFont.cs"));
        shaders[(int)Fx.Shape] = Raylib.LoadShaderFromMemory(null!, Source("SmoothShapes.cs"));
        shaders[(int)Fx.Heat] = Raylib.LoadShaderFromMemory(null!, Source("SkinManager.cs"));
        for (int i = 1; i < 4; i++) if (shaders[i].Id == Rlgl.GetShaderIdDefault()) throw new Exception($"シェーダー {(Fx)i} を作れない");
        for (int i = 0; i < 20; i++) { Raylib.BeginDrawing(); Raylib.EndDrawing(); }
        Raylib.SetWindowFocused();
    }

    public int Texture(byte[] rgba, int w, int h)
    {
        fixed (byte* p = rgba)
        {
            var t = Raylib.LoadTextureFromImage(new Image { Data = p, Width = w, Height = h, Mipmaps = 1, Format = PixelFormat.UncompressedR8G8B8A8 });
            Raylib.SetTextureFilter(t, TextureFilter.Bilinear); Raylib.SetTextureWrap(t, TextureWrap.Clamp);
            textures.Add(t); return textures.Count - 1;
        }
    }

    public void Begin() { Draws = 0; Raylib.BeginTextureMode(canvas); Raylib.ClearBackground(Color.Black); blend = Blend.Alpha; fx = Fx.None; }

    public void Quad(int texture, Box s, Box d, Rgba c) => Raylib.DrawTexturePro(textures[texture], new Rectangle(s.X, s.Y, s.W, s.H),
        new Rectangle(d.X * scale, d.Y * scale, d.W * scale, d.H * scale), Vector2.Zero, 0, new Color(c.R, c.G, c.B, c.A));

    public void Mode(Blend b, Fx f, ReadOnlySpan<float> u)
    {
        Draws++;
        if (b != blend) { Raylib.EndBlendMode(); if (b != Blend.Alpha) Raylib.BeginBlendMode(b == Blend.Add ? BlendMode.Additive : BlendMode.Multiplied); blend = b; }
        if (fx != Fx.None) Raylib.EndShaderMode();
        fx = f;
        if (f == Fx.None) return;
        Shader s = shaders[(int)f]; Raylib.BeginShaderMode(s);
        if (f == Fx.Sdf) { Set(s, "pxPerUnit", u[..1]); Set(s, "dilate", u.Slice(1, 1)); }
        else if (f == Fx.Heat) Set(s, "heat", u[..1]);
        else
        {
            Set(s, "shape", u[..4]); Set(s, "quadSize", u.Slice(4, 2)); Set(s, "triangleMode", u.Slice(6, 1)); Set(s, "gradMode", u.Slice(7, 1));
            Set(s, "pointA", u.Slice(8, 2)); Set(s, "pointB", u.Slice(10, 2)); Set(s, "pointC", u.Slice(12, 2));
            for (int i = 0; i < 4; i++) Set(s, "gL" + i, u.Slice(16 + i * 4, 4));
            Set(s, "gR0", u.Slice(32, 4)); Set(s, "gR1", u.Slice(36, 4)); Set(s, "gStops", u.Slice(40, 3));
        }
    }

    private void Set(Shader s, string name, ReadOnlySpan<float> v)
    {
        if (!places.TryGetValue(s.Id + name, out int at)) places[s.Id + name] = at = Raylib.GetShaderLocation(s, name);
        fixed (float* p = v) Raylib.SetShaderValue(s, at, p, v.Length switch { 1 => ShaderUniformDataType.Float, 2 => ShaderUniformDataType.Vec2, 3 => ShaderUniformDataType.Vec3, _ => ShaderUniformDataType.Vec4 });
    }

    public void End(bool present)
    {
        Mode(Blend.Alpha, Fx.None, []);
        Raylib.EndTextureMode();
        if (!present) return;
        Raylib.BeginDrawing();
        Raylib.DrawTexturePro(canvas.Texture, new Rectangle(0, 0, width, -height), new Rectangle(0, 0, Raylib.GetScreenWidth(), Raylib.GetScreenHeight()), Vector2.Zero, 0, Color.White);
        Raylib.EndDrawing();
    }

    public byte[] Read()
    {
        Image image = Raylib.LoadImageFromTexture(canvas.Texture); Raylib.ImageFlipVertical(ref image);
        var data = new Span<byte>(image.Data, width * height * 4).ToArray(); Raylib.UnloadImage(image); return data;
    }

    public int PollKeys(List<double> at) { int n = 0; while (Raylib.GetKeyPressed() != 0) n++; return n; }
    public void Dispose() => Raylib.CloseWindow();
}
