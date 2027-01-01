using System.Diagnostics;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.Video;

// 描いた絵を、グラフィックボードの中で動画の色（NV12）にする（1/2 たけらい「リプレイの動画化、もっと早くできない？」）
//   前は、毎コマ RGBA の絵（1080p で 8MB）を読み返して、CPU で変えていた。先に変えると、読み返すのが 3MB になり、CPU の仕事も無くなる。
//   1画素（RGBA の4つ）に NV12 の4バイトを入れるので、幅は 1/4・高さは 1.5倍。計算は Nv12.Convert と同じ整数の式で、結果も1つも違わない
internal sealed unsafe class Nv12Shader : IDisposable
{
    private const string Fragment = @"#version 330
uniform sampler2D texture0;
out vec4 finalColor;
ivec2 size;
ivec3 pixel(int x, int y) { return ivec3(texelFetch(texture0, ivec2(x, size.y - 1 - y), 0).rgb * 255.0 + 0.5); }
int luma(int x, int y)
{
    ivec3 c = pixel(x, y);
    return (11966 * c.r + 40254 * c.g + 4064 * c.b + 1048576 + 32768) >> 16;
}
ivec2 chroma(int x, int y)
{
    ivec3 c = pixel(x, y) + pixel(x + 1, y) + pixel(x, y + 1) + pixel(x + 1, y + 1);
    return ivec2(-6596 * c.r - 22189 * c.g + 28784 * c.b, 28784 * c.r - 26145 * c.g - 2639 * c.b) + 33554432 + 131072 >> 18;
}
void main()
{
    size = textureSize(texture0, 0);
    int x = int(gl_FragCoord.x) * 4, y = int(gl_FragCoord.y);
    ivec4 bytes;
    if (y < size.y) bytes = ivec4(luma(x, y), luma(x + 1, y), luma(x + 2, y), luma(x + 3, y));
    else
    {
        int top = (y - size.y) * 2;
        bytes = ivec4(chroma(x, top), chroma(x + 2, top));
    }
    finalColor = vec4(bytes) / 255.0;
}";

    private Shader shader;
    private RenderTexture2D target;

    private Nv12Shader() { }

    /// <summary>使えるなら作る。シェーダーが動かない・CPU と結果が違う・前のやり方より遅いグラフィックボードでは null（CPU で変える）</summary>
    public static Nv12Shader? Create(int width, int height)
    {
        if (width % 4 != 0 || height % 2 != 0) return null;
        var made = new Nv12Shader { shader = Raylib.LoadShaderFromMemory(null!, GraphicsBackend.Glsl(Fragment)) };
        if (made.shader.Id != 0 && made.shader.Id != Rlgl.GetShaderIdDefault() && made.Matches())
        {
            made.target = Raylib.LoadRenderTexture(width / 4, height * 3 / 2);
            if (made.target.Id != 0 && made.IsFaster(width, height)) return made;
        }
        else Console.WriteLine("[動画] グラフィックボードの変換が使えません");
        made.Dispose();
        return null;
    }

    /// <summary>絵を変えて読み返す。返した Image の中身は NV12（width × height × 1.5 バイト）。使い終わったら UnloadImage</summary>
    public Image Convert(Texture2D picture) => Convert(picture, target);

    private Image Convert(Texture2D picture, RenderTexture2D to)
    {
        AppWindow.BeginTextureMode(to);
        Raylib.BeginShaderMode(shader);
        Rlgl.DisableColorBlend();   // 4つ目のバイトは透明度ではないので、混ぜずにそのまま書く
        Raylib.DrawTexturePro(picture, new(0, 0, picture.Width, picture.Height), new(0, 0, to.Texture.Width, to.Texture.Height), default, 0f, Color.White);
        Raylib.EndShaderMode();     // ここで描かれる
        Rlgl.EnableColorBlend();
        AppWindow.EndTextureMode();
        return Raylib.LoadImageFromTexture(to.Texture);
    }

    // 読み返すところまでの時間を、前のやり方（RGBA のまま読む）と比べる。
    //   グラフィックボードの無い PC では、変換も CPU がするので遅くなる（1/2 の試験機で 26.6秒の動画が 38.9秒 → 45.8秒）
    private bool IsFaster(int width, int height)
    {
        RenderTexture2D picture = Raylib.LoadRenderTexture(width, height);
        if (picture.Id == 0) return true;
        double best = double.MaxValue, bestBefore = double.MaxValue;
        for (int i = 0; i < 5; i++)   // 1回目は準備の時間が入るので、いちばん速い回で比べる
        {
            long at = Stopwatch.GetTimestamp();
            Raylib.UnloadImage(Convert(picture.Texture));
            best = Math.Min(best, Stopwatch.GetElapsedTime(at).TotalMilliseconds);
            at = Stopwatch.GetTimestamp();
            Raylib.UnloadImage(Raylib.LoadImageFromTexture(picture.Texture));
            bestBefore = Math.Min(bestBefore, Stopwatch.GetElapsedTime(at).TotalMilliseconds);
        }
        Raylib.UnloadRenderTexture(picture);
        Console.WriteLine($"[動画] 1コマを読み返す時間：グラフィックボードで変換 {best:0.00}ms・そのまま {bestBefore:0.00}ms → {(best <= bestBefore ? "グラフィックボードで変換" : "CPU で変換")}");
        return best <= bestBefore;
    }

    // ざらざらの絵を、両方のやり方で変えて比べる
    private bool Matches()
    {
        const int width = 64, height = 32;
        Image noise = Raylib.GenImageColor(width, height, Color.Black);
        byte* rgba = (byte*)noise.Data;
        uint seed = 20270102;
        for (int i = 0; i < width * height; i++)
        {
            seed = seed * 1664525u + 1013904223u;
            (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]) = i < width ? ((byte)(i / 16 * 85), (byte)(i / 4 % 4 * 85), (byte)(i % 4 * 85)) : ((byte)(seed >> 8), (byte)(seed >> 16), (byte)(seed >> 24));
        }
        byte[] want = new byte[width * height * 3 / 2];
        Nv12.Convert(rgba, width, height, want);
        Texture2D texture = Raylib.LoadTextureFromImage(noise);
        RenderTexture2D small = Raylib.LoadRenderTexture(width / 4, height * 3 / 2);
        bool same = false;
        if (texture.Id != 0 && small.Id != 0)
        {
            Image got = Convert(texture, small);
            same = got.Data != null && got.Format == PixelFormat.UncompressedR8G8B8A8 && new ReadOnlySpan<byte>(got.Data, want.Length).SequenceEqual(want);
            if (got.Data != null) Raylib.UnloadImage(got);
        }
        Raylib.UnloadRenderTexture(small);
        Raylib.UnloadTexture(texture);
        Raylib.UnloadImage(noise);
        return same;
    }

    public void Dispose()
    {
        if (target.Id != 0) Raylib.UnloadRenderTexture(target);
        if (shader.Id != 0 && shader.Id != Rlgl.GetShaderIdDefault()) Raylib.UnloadShader(shader);
        (target, shader) = (default, default);
    }
}
