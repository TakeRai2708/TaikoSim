using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using static Sdl;

// SDL3 の GPU 機能で描く（Mac では Metal）。頂点を1フレーム分ためて、まとめて送る
sealed unsafe class SdlCanvas : ICanvas
{
    private struct Vertex { public float X, Y, U, V; public Rgba Color; }
    private struct Draw { public int First, Count, Texture, Pipeline, Uniform; }
    private const int MaxVertices = 1 << 18, UniformFloats = 44;
    private readonly int width, height; private readonly float scale;
    private readonly nint window, device, target, sampler, vertices, staging, download;
    private readonly nint[] pipelines = new nint[12];
    private readonly List<(nint Id, int W, int H)> textures = [];
    private readonly Draw[] draws = new Draw[1 << 15];
    private readonly float[] uniforms = new float[(1 << 15) * UniformFloats];
    private Vertex* map; private int count, drawCount, uniformCount, pipeline, uniform; private bool fresh;
    private readonly double clockOffset;
    private readonly Pace pace;
    public int Draws => drawCount;
    public string Name { get; }

    private const string Msl = """
        #include <metal_stdlib>
        using namespace metal;
        struct In { float2 at [[attribute(0)]]; float2 uv [[attribute(1)]]; float4 color [[attribute(2)]]; };
        struct V { float4 at [[position]]; float2 uv; float4 color; };
        vertex V vert(In v [[stage_in]], constant float4& size [[buffer(0)]])
        { V o; o.at = float4(v.at.x / size.x * 2 - 1, 1 - v.at.y / size.y * 2, 0, 1); o.uv = v.uv; o.color = v.color; return o; }
        fragment float4 plain(V v [[stage_in]], texture2d<float> t [[texture(0)]], sampler s [[sampler(0)]]) { return t.sample(s, v.uv) * v.color; }

        struct Sdf { float px, dilate; };
        static float cover(texture2d<float> t, sampler s, float2 uv, float w, constant Sdf& u)
        { return clamp(((t.sample(s, uv).r - 0.5) * u.px + u.dilate) / w + 0.5, 0.0, 1.0); }
        fragment float4 sdf(V v [[stage_in]], texture2d<float> t [[texture(0)]], sampler s [[sampler(0)]], constant Sdf& u [[buffer(0)]])
        {
            float d = (t.sample(s, v.uv).r - 0.5) * u.px + u.dilate;
            float w = max(fwidth(d), 0.00001);
            float2 dx = dfdx(v.uv), dy = -dfdy(v.uv);   // OpenGL の描き先は上下が逆なので、縦の向きを合わせる
            float a = 0.25 * (cover(t, s, v.uv - 0.375 * dx - 0.125 * dy, w, u) + cover(t, s, v.uv + 0.125 * dx - 0.375 * dy, w, u)
                            + cover(t, s, v.uv + 0.375 * dx + 0.125 * dy, w, u) + cover(t, s, v.uv - 0.125 * dx + 0.375 * dy, w, u));
            return float4(v.color.rgb, v.color.a * a);
        }

        struct Shape { float4 shape; float2 size; float triangle, grad; float2 a, b, c, pad; float4 l0, l1, l2, l3, r0, r1, stops; };
        static float seg(float2 p, float2 a, float2 b) { float2 ab = b - a; return length(p - a - clamp(dot(p - a, ab) / max(dot(ab, ab), 0.00001), 0.0, 1.0) * ab); }
        static float side(float2 p, float2 a, float2 b) { float2 e = b - a, v = p - a; return e.x * v.y - e.y * v.x; }
        fragment float4 shape(V v [[stage_in]], constant Shape& u [[buffer(0)]])
        {
            float2 p = (v.uv - 0.5) * u.size; float d;
            if (u.triangle > 0.5)
            {
                d = min(seg(p, u.a, u.b), min(seg(p, u.b, u.c), seg(p, u.c, u.a)));
                float a = side(p, u.a, u.b), b = side(p, u.b, u.c), c = side(p, u.c, u.a);
                if ((a >= 0 && b >= 0 && c >= 0) || (a <= 0 && b <= 0 && c <= 0)) d = -d;
            }
            else
            {
                float2 q = abs(p) - u.shape.xy + u.shape.z;
                d = min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - u.shape.z;
                if (u.shape.w > 0) d = abs(d + u.shape.w * 0.5) - u.shape.w * 0.5;
            }
            float edge = max(fwidth(d), 0.0001), coverage = 1.0 - smoothstep(-edge * 0.5, edge * 0.5, d);
            float4 color = v.color;
            if (u.grad > 0.5)
            {
                float ty = clamp((p.y + u.shape.y) / (2 * u.shape.y), 0.0, 1.0), tx = clamp((p.x + u.shape.x) / (2 * u.shape.x), 0.0, 1.0);
                float4 left = ty < u.stops.x ? mix(u.l0, u.l1, ty / max(u.stops.x, 0.0001))
                    : ty < u.stops.y ? mix(u.l1, u.l2, (ty - u.stops.x) / max(u.stops.y - u.stops.x, 0.0001))
                    : ty < u.stops.z ? mix(u.l2, u.l3, (ty - u.stops.y) / max(u.stops.z - u.stops.y, 0.0001)) : u.l3;
                color = float4(mix(left.rgb, mix(u.r0, u.r1, ty).rgb, smoothstep(0.3, 0.7, tx)), color.a);
            }
            return float4(color.rgb, color.a * coverage);
        }

        fragment float4 heat(V v [[stage_in]], texture2d<float> t [[texture(0)]], sampler s [[sampler(0)]], constant float4& u [[buffer(0)]])
        {
            float4 c = t.sample(s, v.uv);
            float yellow = smoothstep(0.08, 0.35, min(c.r, c.g) - c.b);
            c.rgb = mix(c.rgb, float3(c.r, c.g * (1 - u.x), c.b * (1 - u.x)), yellow);
            return c * v.color;
        }
        """;

    private static nint Must(nint value, string what) => value != 0 ? value : throw new Exception($"{what}：{Marshal.PtrToStringUTF8((nint)SDL_GetError())}");

    public SdlCanvas(float scale, Pace pace, uint inFlight)
    {
        this.scale = scale; this.pace = pace; width = (int)(1920 * scale); height = (int)(1080 * scale);
        Must(SDL_Init(0x20), "SDL_Init");
        window = Must(SDL_CreateWindow("SDL3", 1440, 810, 0x2000), "窓");
        device = Must(SDL_CreateGPUDevice(1 << 4, 0, null), "GPU");
        Name = $"SDL3 ({Marshal.PtrToStringUTF8((nint)SDL_GetGPUDeviceDriver(device))})";
        Must(SDL_ClaimWindowForGPUDevice(device, window), "窓と GPU");
        Must(SDL_SetGPUSwapchainParameters(device, window, 0, pace == Pace.VSync ? 0 : 1), "表示の方式");
        Must(SDL_SetGPUAllowedFramesInFlight(device, inFlight), "先に送る枚数");

        var t = new TextureInfo { Format = 4, Usage = 3, Width = (uint)width, Height = (uint)height, Layers = 1, Levels = 1 };
        target = Must(SDL_CreateGPUTexture(device, &t), "キャンバス");
        var s = new SamplerInfo { Min = 1, Mag = 1, U = 2, V = 2, W = 2 };
        sampler = Must(SDL_CreateGPUSampler(device, &s), "サンプラー");
        var b = new BufferInfo { Usage = 1, Size = (uint)(MaxVertices * sizeof(Vertex)) };
        vertices = Must(SDL_CreateGPUBuffer(device, &b), "頂点");
        b.Usage = 0; staging = Must(SDL_CreateGPUTransferBuffer(device, &b), "頂点を送る所");
        b = new BufferInfo { Usage = 1, Size = (uint)(width * height * 4) }; download = Must(SDL_CreateGPUTransferBuffer(device, &b), "読み出す所");

        nint vertex = Shader("vert", 0, 0, 1);
        nint[] fragments = [Shader("plain", 1, 1, 0), Shader("sdf", 1, 1, 1), Shader("shape", 1, 0, 1), Shader("heat", 1, 1, 1)];
        for (int f = 0; f < 4; f++) for (int m = 0; m < 3; m++) pipelines[f * 3 + m] = Pipeline(vertex, fragments[f], (Blend)m);
        clockOffset = Now() - SDL_GetTicksNS() / 1e9;
        SDL_RaiseWindow(window); PollKeys([]);
    }

    private static double Now() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

    private nint Shader(string entry, int stage, uint samplers, uint uniformBuffers)
    {
        fixed (byte* code = Encoding.UTF8.GetBytes(Msl + "\0")) fixed (byte* name = Encoding.UTF8.GetBytes(entry + "\0"))
        {
            var info = new ShaderInfo { Size = (nuint)Encoding.UTF8.GetByteCount(Msl), Code = code, Entry = name, Format = 1 << 4, Stage = stage, Samplers = samplers, Uniforms = uniformBuffers };
            return Must(SDL_CreateGPUShader(device, &info), $"シェーダー {entry}");
        }
    }

    private nint Pipeline(nint vertex, nint fragment, Blend blend)
    {
        var buffer = new VertexBuffer { Pitch = (uint)sizeof(Vertex) };
        var at = stackalloc VertexAttribute[3];
        at[0] = new() { Format = 10 }; at[1] = new() { Location = 1, Format = 10, Offset = 8 }; at[2] = new() { Location = 2, Format = 20, Offset = 16 };
        // raylib の合成と同じ：ふつう SRC_ALPHA/1-SRC_ALPHA、加算 SRC_ALPHA/ONE、乗算 DST_COLOR/1-SRC_ALPHA
        int src = blend == Blend.Multiply ? 5 : 7, dst = blend == Blend.Add ? 2 : 8;
        var color = new TargetFormat { Format = 4, Blend = new BlendState { SrcColor = src, DstColor = dst, ColorOp = 1, SrcAlpha = src, DstAlpha = dst, AlphaOp = 1, Enable = 1 } };
        var info = new PipelineInfo { Vertex = vertex, Fragment = fragment, Input = new() { Buffers = &buffer, BufferCount = 1, Attributes = at, AttributeCount = 3 }, Targets = new() { Colors = &color, Count = 1 } };
        return Must(SDL_CreateGPUGraphicsPipeline(device, &info), "描き方");
    }

    public int Texture(byte[] rgba, int w, int h)
    {
        var info = new TextureInfo { Format = 4, Usage = 1, Width = (uint)w, Height = (uint)h, Layers = 1, Levels = 1 };
        nint id = Must(SDL_CreateGPUTexture(device, &info), "画像");
        var size = new BufferInfo { Size = (uint)rgba.Length }; nint up = Must(SDL_CreateGPUTransferBuffer(device, &size), "画像を送る所");
        rgba.CopyTo(new Span<byte>(SDL_MapGPUTransferBuffer(device, up, 0), rgba.Length)); SDL_UnmapGPUTransferBuffer(device, up);
        nint commands = SDL_AcquireGPUCommandBuffer(device), pass = SDL_BeginGPUCopyPass(commands);
        var from = new TextureTransfer { Buffer = up }; var to = new TextureRegion { Texture = id, W = (uint)w, H = (uint)h, D = 1 };
        SDL_UploadToGPUTexture(pass, &from, &to, 0); SDL_EndGPUCopyPass(pass); SDL_SubmitGPUCommandBuffer(commands); SDL_ReleaseGPUTransferBuffer(device, up);
        textures.Add((id, w, h)); return textures.Count - 1;
    }

    public void Begin()
    {
        if (pace == Pace.VSync) SDL_WaitForGPUSwapchain(device, window);
        map = (Vertex*)SDL_MapGPUTransferBuffer(device, staging, 1);
        count = drawCount = uniformCount = pipeline = 0; uniform = -1; fresh = true;
    }

    public void Mode(Blend blend, Fx fx, ReadOnlySpan<float> u)
    {
        pipeline = (int)fx * 3 + (int)blend; fresh = true; uniform = -1;
        if (fx == Fx.None) return;
        u.CopyTo(uniforms.AsSpan(uniformCount * UniformFloats)); uniform = uniformCount++;
    }

    public void Quad(int texture, Box s, Box d, Rgba c)
    {
        if (count + 6 > MaxVertices) throw new Exception("頂点が多すぎる");
        if (fresh || draws[drawCount - 1].Texture != texture) { draws[drawCount++] = new Draw { First = count, Texture = texture, Pipeline = pipeline, Uniform = uniform }; fresh = false; }
        var (_, w, h) = textures[texture];
        float x0 = d.X * scale, y0 = d.Y * scale, x1 = x0 + d.W * scale, y1 = y0 + d.H * scale;
        float u0 = s.X / w, v0 = s.Y / h, u1 = (s.X + s.W) / w, v1 = (s.Y + s.H) / h;
        Vertex a = new() { X = x0, Y = y0, U = u0, V = v0, Color = c }, b = new() { X = x0, Y = y1, U = u0, V = v1, Color = c };
        Vertex e = new() { X = x1, Y = y1, U = u1, V = v1, Color = c }, f = new() { X = x1, Y = y0, U = u1, V = v0, Color = c };
        Vertex* p = map + count; p[0] = a; p[1] = b; p[2] = e; p[3] = a; p[4] = e; p[5] = f; count += 6;
        draws[drawCount - 1].Count += 6;
    }

    public void End(bool present)
    {
        SDL_UnmapGPUTransferBuffer(device, staging);
        nint commands = SDL_AcquireGPUCommandBuffer(device);
        nint copy = SDL_BeginGPUCopyPass(commands);
        var from = new TransferPlace { Buffer = staging }; var to = new BufferRegion { Buffer = vertices, Size = (uint)(count * sizeof(Vertex)) };
        SDL_UploadToGPUBuffer(copy, &from, &to, 1); SDL_EndGPUCopyPass(copy);

        var color = new ColorTarget { Texture = target, A = 1, Load = 1, Cycle = 1 };
        nint pass = SDL_BeginGPURenderPass(commands, &color, 1, null);
        float* size = stackalloc float[4]; size[0] = width; size[1] = height; SDL_PushGPUVertexUniformData(commands, 0, size, 16);
        var bind = new BufferBinding { Buffer = vertices };
        int lastPipeline = -1, lastTexture = -1;
        fixed (float* u = uniforms)
            for (int i = 0; i < drawCount; i++)
            {
                ref Draw d = ref draws[i];
                if (d.Pipeline != lastPipeline) { SDL_BindGPUGraphicsPipeline(pass, pipelines[d.Pipeline]); if (lastPipeline < 0) SDL_BindGPUVertexBuffers(pass, 0, &bind, 1); lastPipeline = d.Pipeline; lastTexture = -1; }
                if (d.Texture != lastTexture && d.Pipeline / 3 != (int)Fx.Shape) { var t = new SamplerBinding { Texture = textures[d.Texture].Id, Sampler = sampler }; SDL_BindGPUFragmentSamplers(pass, 0, &t, 1); lastTexture = d.Texture; }
                if (d.Uniform >= 0) SDL_PushGPUFragmentUniformData(commands, 0, u + d.Uniform * UniformFloats, (Fx)(d.Pipeline / 3) == Fx.Shape ? UniformFloats * 4u : 16u);
                SDL_DrawGPUPrimitives(pass, (uint)d.Count, 1, (uint)d.First, 0);
            }
        SDL_EndGPURenderPass(pass);
        if (present)
        {
            nint screen; uint w, h;
            Must(SDL_WaitAndAcquireGPUSwapchainTexture(commands, window, &screen, &w, &h), "画面");
            if (screen != 0)
            {
                var blit = new Blit { Source = new() { Texture = target, W = (uint)width, H = (uint)height }, Destination = new() { Texture = screen, W = w, H = h }, Load = 2, Filter = 1 };
                SDL_BlitGPUTexture(commands, &blit);
            }
        }
        Must(SDL_SubmitGPUCommandBuffer(commands), "送信");
    }

    public byte[] Read()
    {
        nint commands = SDL_AcquireGPUCommandBuffer(device), pass = SDL_BeginGPUCopyPass(commands);
        var from = new TextureRegion { Texture = target, W = (uint)width, H = (uint)height, D = 1 }; var to = new TextureTransfer { Buffer = download };
        SDL_DownloadFromGPUTexture(pass, &from, &to); SDL_EndGPUCopyPass(pass); SDL_SubmitGPUCommandBuffer(commands); SDL_WaitForGPUIdle(device);
        var data = new Span<byte>(SDL_MapGPUTransferBuffer(device, download, 0), width * height * 4).ToArray(); SDL_UnmapGPUTransferBuffer(device, download); return data;
    }

    public int PollKeys(List<double> at)
    {
        int n = 0; Event e;
        while (SDL_PollEvent(&e) != 0) if (e.Type == 0x300 && e.Repeat == 0) { n++; at.Add(e.Timestamp / 1e9 + clockOffset); }
        return n;
    }

    public void Dispose() { SDL_WaitForGPUIdle(device); SDL_ReleaseWindowFromGPUDevice(device, window); SDL_DestroyGPUDevice(device); SDL_DestroyWindow(window); SDL_Quit(); }
}
