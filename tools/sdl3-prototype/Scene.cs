using Raylib_cs;

// 演奏画面に近い、試しの場面。絵はシンプルスキン（自作）だけを使う
sealed unsafe class TestScene
{
    private const string Text = "太鼓テスト連打123コンボ良可不";
    private const int Base = 64, Raster = 128, Spread = 8;   // ゲームの文字と同じ考え方（128px で描いて、64px の距離の画像にする）
    private readonly ICanvas c; private readonly float scale;
    private readonly Dictionary<string, (int Id, int W, int H)> images = [];
    private readonly Dictionary<char, (int Id, int W, int H, float X, float Y, float Advance)> glyphs = [];
    private readonly int white;

    public TestScene(ICanvas canvas, float scale, string game)
    {
        c = canvas; this.scale = scale;
        white = c.Texture([255, 255, 255, 255], 1, 1);
        foreach (string f in new[] { "Background/Upper/0/Normal_1P/0/bg", "Background/Lower/Normal/0/0/bg", "Lane/Background_1P", "Lane/GoGo", "MiniTaiko/Background_1P", "Notes/JudgementFrame", "Notes/Normal/0/1", "Notes/Normal/0/2", "Notes/Normal/0/5", "Effects/Hit_Effects", "Gauge/Rainbow", "Effects/Note_Flush" })
        {
            Image i = Raylib.LoadImage(Path.Combine(game, "Skins/TaikoSim-Simple/Image/04.EnsoGame", f + ".png"));
            if (i.Data == null) throw new Exception($"{f} を読めない");
            Raylib.ImageFormat(ref i, PixelFormat.UncompressedR8G8B8A8);
            images[f] = (c.Texture(new Span<byte>(i.Data, i.Width * i.Height * 4).ToArray(), i.Width, i.Height), i.Width, i.Height); Raylib.UnloadImage(i);
        }
        byte[] font = File.ReadAllBytes(Path.Combine(game, "Assets/Fonts/NotoSansJP-Regular.ttf")); int[] codes = Text.Distinct().Select(x => (int)x).ToArray(); int got = 0;
        fixed (byte* data = font) fixed (int* cps = codes)
        {
            GlyphInfo* infos = Raylib.LoadFontData(data, font.Length, Raster, cps, codes.Length, FontType.Default, &got);
            for (int g = 0; g < got; g++)
            {
                GlyphInfo info = infos[g]; int iw = info.Image.Width, ih = info.Image.Height; byte* gray = (byte*)info.Image.Data;
                int w = iw / 2 + Spread * 2 + 1, h = ih / 2 + Spread * 2 + 1; var pixels = new byte[w * h * 4];
                bool In(int x, int y) => x >= 0 && y >= 0 && x < iw && y < ih && gray[y * iw + x] > 127;
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                {
                    int sx = (x - Spread) * 2, sy = (y - Spread) * 2, r = Spread * 2; bool inside = In(sx, sy); float best = r * r;
                    for (int dy = -r; dy <= r; dy++) for (int dx = -r; dx <= r; dx++) { int q = dx * dx + dy * dy; if (q < best && In(sx + dx, sy + dy) != inside) best = q; }
                    float d = MathF.Sqrt(best) / 2 / Spread * (inside ? 1 : -1); int o = (y * w + x) * 4;
                    pixels[o] = pixels[o + 1] = pixels[o + 2] = (byte)Math.Clamp(127.5f + d * 127.5f, 0, 255); pixels[o + 3] = 255;
                }
                glyphs[(char)info.Value] = (c.Texture(pixels, w, h), w, h, info.OffsetX / 2f - Spread, info.OffsetY / 2f - Spread, info.AdvanceX / 2f);
            }
            Raylib.UnloadFontData(infos, got);
        }
    }

    private void Picture(string name, float x, float y, float w = 0, float h = 0, Rgba? color = null)
    { var (id, iw, ih) = images[name]; c.Quad(id, new(0, 0, iw, ih), new(x, y, w == 0 ? iw : w, h == 0 ? ih : h), color ?? new(255, 255, 255)); }

    private void Write(string text, float x, float y, float size, float outline, Rgba fill, Rgba edge)
    {
        float k = size / Base;
        for (int step = outline > 0 ? 0 : 1; step < 2; step++)
        {
            c.Mode(Blend.Alpha, Fx.Sdf, [2f * Spread * k * scale, step == 0 ? Math.Min(outline, Spread * k - 1) * scale : 0]);
            float at = x;
            foreach (char ch in text) { var g = glyphs[ch]; c.Quad(g.Id, new(0, 0, g.W, g.H), new(at + g.X * k, y + g.Y * k, g.W * k, g.H * k), step == 0 ? edge : fill); at += g.Advance * k; }
        }
        c.Mode(Blend.Alpha, Fx.None, []);
    }

    private void Panel(float x, float y, float w, float h, float radius, float border, bool gradient, Rgba color)
    {
        float s = scale, m = 1;   // まわり1画素ぶん広く描く
        Span<float> u = stackalloc float[44]; u.Clear();
        u[0] = w * s / 2; u[1] = h * s / 2; u[2] = radius * s; u[3] = border * s; u[4] = w * s + m * 2; u[5] = h * s + m * 2;
        if (gradient)
        {
            u[7] = 1; ReadOnlySpan<float> g = [1, .45f, .3f, 1, .9f, .2f, .25f, 1, .6f, .1f, .3f, 1, .3f, .05f, .25f, 1, .2f, .5f, .9f, 1, .1f, .2f, .5f, 1, .25f, .5f, .85f, 0];
            g.CopyTo(u[16..]);
        }
        c.Mode(Blend.Alpha, Fx.Shape, u);
        c.Quad(white, new(0, 0, 1, 1), new(x - m / s, y - m / s, w + m * 2 / s, h + m * 2 / s), color);
        c.Mode(Blend.Alpha, Fx.None, []);
    }

    public void Draw(float t, int notes, int labels)
    {
        Picture("Background/Upper/0/Normal_1P/0/bg", 0, 0); Picture("Background/Lower/Normal/0/0/bg", 0, 540);
        Picture("Lane/Background_1P", 494, 276); Picture("MiniTaiko/Background_1P", 0, 276); Picture("Notes/JudgementFrame", 520, 288);
        var gauge = images["Gauge/Rainbow"]; c.Quad(gauge.Id, new(0, 0, gauge.W, 88), new(700, 180, gauge.W, 88), new(255, 255, 255));
        c.Mode(Blend.Add, Fx.None, []); Picture("Lane/GoGo", 494, 288, color: new(255, 255, 255, 120));
        c.Mode(Blend.Multiply, Fx.None, []); c.Quad(white, new(0, 0, 1, 1), new(494, 470, 1426, 30), new(120, 120, 200, 255));
        c.Mode(Blend.Alpha, Fx.None, []);
        for (int i = 0; i < notes; i++)
        {
            float x = 520 + (i * 97.3f - t * 640) % 1500; if (x < 420) x += 1500;
            Picture(i % 3 == 0 ? "Notes/Normal/0/2" : "Notes/Normal/0/1", x, 288 + i / 16 % 40 * 0.5f);
        }
        c.Mode(Blend.Alpha, Fx.Heat, [0.5f + 0.5f * MathF.Sin(t * 3)]); Picture("Notes/Normal/0/5", 1300, 288);
        c.Mode(Blend.Add, Fx.None, []); var hit = images["Effects/Hit_Effects"]; c.Quad(hit.Id, new(0, 0, 195, 195), new(520, 288, 195, 195), new(255, 255, 255, 200)); Picture("Effects/Note_Flush", 900, 288, color: new(255, 255, 255, 90));
        c.Mode(Blend.Alpha, Fx.None, []);
        Panel(80, 640, 520, 300, 40, 0, true, new(255, 255, 255, 235)); Panel(80, 640, 520, 300, 40, 8, false, new(255, 240, 160)); Panel(660, 640, 400, 120, 60, 0, false, new(40, 40, 60, 200));
        Write("太鼓テスト", 120, 690, 80, 6, new(255, 255, 255), new(0, 0, 0)); Write("連打123コンボ", 700, 676, 40, 3, new(255, 230, 80), new(120, 20, 20)); Write("良可不", 1200, 660, 160, 10, new(255, 90, 40), new(255, 255, 255)); Write("太鼓テスト連打", 700, 800, 18, 0, new(20, 20, 20), default);
        for (int i = 0; i < labels; i++) Write("連打123", 80 + i % 12 * 150, 960 + i / 12 * 3, 24, 2, new(255, 255, 255), new(0, 0, 0));
        // 滑らかさを目で見るための縦線
        c.Quad(white, new(0, 0, 1, 1), new(t * 640 % 1920, 1040, 6, 40), new(255, 255, 255));
    }
}
