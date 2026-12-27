using System.Runtime.InteropServices;

// SDL3 3.4.22 の、試作で使う所だけ（sdk/SDL3.framework/Headers と同じ並び）
static unsafe class Sdl
{
    public struct ShaderInfo { public nuint Size; public byte* Code; public byte* Entry; public uint Format; public int Stage; public uint Samplers, StorageTextures, StorageBuffers, Uniforms, Props; }
    public struct TextureInfo { public int Type, Format; public uint Usage, Width, Height, Layers, Levels; public int Samples; public uint Props; }
    public struct SamplerInfo { public int Min, Mag, Mip, U, V, W; public float Bias, Aniso; public int Compare; public float MinLod, MaxLod; public byte EnableAniso, EnableCompare, P1, P2; public uint Props; }
    public struct BufferInfo { public uint Usage, Size, Props; }
    public struct VertexBuffer { public uint Slot, Pitch; public int Rate; public uint Step; }
    public struct VertexAttribute { public uint Location, Slot; public int Format; public uint Offset; }
    public struct VertexInput { public VertexBuffer* Buffers; public uint BufferCount; public VertexAttribute* Attributes; public uint AttributeCount; }
    public struct Stencil { public int Fail, Pass, DepthFail, Compare; }
    public struct Raster { public int Fill, Cull, Front; public float Bias, Clamp, Slope; public byte EnableBias, EnableClip, P1, P2; }
    public struct Multisample { public int Count; public uint Mask; public byte EnableMask, AlphaToCoverage, P1, P2; }
    public struct Depth { public int Compare; public Stencil Back, Front; public byte CompareMask, WriteMask, Test, Write, StencilTest, P1, P2, P3; }
    public struct BlendState { public int SrcColor, DstColor, ColorOp, SrcAlpha, DstAlpha, AlphaOp; public byte Mask, Enable, EnableMask, P1, P2; }
    public struct TargetFormat { public int Format; public BlendState Blend; }
    public struct Targets { public TargetFormat* Colors; public uint Count; public int DepthFormat; public byte HasDepth, P1, P2, P3; }
    public struct PipelineInfo { public nint Vertex, Fragment; public VertexInput Input; public int Primitive; public Raster Raster; public Multisample Multisample; public Depth Depth; public Targets Targets; public uint Props; }
    public struct ColorTarget { public nint Texture; public uint Mip, Layer; public float R, G, B, A; public int Load, Store; public nint Resolve; public uint ResolveMip, ResolveLayer; public byte Cycle, CycleResolve, P1, P2; }
    public struct BlitRegion { public nint Texture; public uint Mip, Layer, X, Y, W, H; }
    public struct Blit { public BlitRegion Source, Destination; public int Load; public float R, G, B, A; public int Flip, Filter; public byte Cycle, P1, P2, P3; }
    public struct BufferBinding { public nint Buffer; public uint Offset; }
    public struct SamplerBinding { public nint Texture, Sampler; }
    public struct TransferPlace { public nint Buffer; public uint Offset; }
    public struct TextureTransfer { public nint Buffer; public uint Offset, RowPixels, Rows; }
    public struct TextureRegion { public nint Texture; public uint Mip, Layer, X, Y, Z, W, H, D; }
    public struct BufferRegion { public nint Buffer; public uint Offset, Size; }
    [StructLayout(LayoutKind.Explicit, Size = 128)]
    public struct Event { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public ulong Timestamp; [FieldOffset(24)] public int Scancode; [FieldOffset(37)] public byte Repeat; }

    private const string L = "SDL3";
    static Sdl() => NativeLibrary.SetDllImportResolver(typeof(Sdl).Assembly, (name, _, _) => name == L ? NativeLibrary.Load(Library) : 0);
    public static string Library = "";
    [DllImport(L)] public static extern byte SDL_Init(uint flags);
    [DllImport(L)] public static extern void SDL_Quit();
    [DllImport(L)] public static extern byte* SDL_GetError();
    [DllImport(L)] public static extern nint SDL_CreateWindow([MarshalAs(UnmanagedType.LPUTF8Str)] string title, int w, int h, ulong flags);
    [DllImport(L)] public static extern void SDL_DestroyWindow(nint window);
    [DllImport(L)] public static extern byte SDL_RaiseWindow(nint window);
    [DllImport(L)] public static extern byte SDL_PollEvent(Event* item);
    [DllImport(L)] public static extern ulong SDL_GetTicksNS();
    [DllImport(L)] public static extern nint SDL_CreateGPUDevice(uint formats, byte debug, byte* name);
    [DllImport(L)] public static extern byte* SDL_GetGPUDeviceDriver(nint device);
    [DllImport(L)] public static extern void SDL_DestroyGPUDevice(nint device);
    [DllImport(L)] public static extern byte SDL_ClaimWindowForGPUDevice(nint device, nint window);
    [DllImport(L)] public static extern void SDL_ReleaseWindowFromGPUDevice(nint device, nint window);
    [DllImport(L)] public static extern byte SDL_SetGPUSwapchainParameters(nint device, nint window, int composition, int mode);
    [DllImport(L)] public static extern byte SDL_SetGPUAllowedFramesInFlight(nint device, uint count);
    [DllImport(L)] public static extern nint SDL_CreateGPUShader(nint device, ShaderInfo* info);
    [DllImport(L)] public static extern nint SDL_CreateGPUTexture(nint device, TextureInfo* info);
    [DllImport(L)] public static extern nint SDL_CreateGPUSampler(nint device, SamplerInfo* info);
    [DllImport(L)] public static extern nint SDL_CreateGPUBuffer(nint device, BufferInfo* info);
    [DllImport(L)] public static extern nint SDL_CreateGPUTransferBuffer(nint device, BufferInfo* info);
    [DllImport(L)] public static extern void SDL_ReleaseGPUTransferBuffer(nint device, nint buffer);
    [DllImport(L)] public static extern nint SDL_CreateGPUGraphicsPipeline(nint device, PipelineInfo* info);
    [DllImport(L)] public static extern nint SDL_AcquireGPUCommandBuffer(nint device);
    [DllImport(L)] public static extern byte SDL_SubmitGPUCommandBuffer(nint commands);
    [DllImport(L)] public static extern byte SDL_WaitForGPUIdle(nint device);
    [DllImport(L)] public static extern byte SDL_WaitForGPUSwapchain(nint device, nint window);
    [DllImport(L)] public static extern byte SDL_WaitAndAcquireGPUSwapchainTexture(nint commands, nint window, nint* texture, uint* w, uint* h);
    [DllImport(L)] public static extern nint SDL_BeginGPUCopyPass(nint commands);
    [DllImport(L)] public static extern void SDL_EndGPUCopyPass(nint pass);
    [DllImport(L)] public static extern void SDL_UploadToGPUTexture(nint pass, TextureTransfer* source, TextureRegion* to, byte cycle);
    [DllImport(L)] public static extern void SDL_UploadToGPUBuffer(nint pass, TransferPlace* source, BufferRegion* to, byte cycle);
    [DllImport(L)] public static extern void SDL_DownloadFromGPUTexture(nint pass, TextureRegion* source, TextureTransfer* to);
    [DllImport(L)] public static extern void* SDL_MapGPUTransferBuffer(nint device, nint buffer, byte cycle);
    [DllImport(L)] public static extern void SDL_UnmapGPUTransferBuffer(nint device, nint buffer);
    [DllImport(L)] public static extern nint SDL_BeginGPURenderPass(nint commands, ColorTarget* targets, uint count, void* depth);
    [DllImport(L)] public static extern void SDL_EndGPURenderPass(nint pass);
    [DllImport(L)] public static extern void SDL_BindGPUGraphicsPipeline(nint pass, nint pipeline);
    [DllImport(L)] public static extern void SDL_BindGPUVertexBuffers(nint pass, uint first, BufferBinding* bindings, uint count);
    [DllImport(L)] public static extern void SDL_BindGPUFragmentSamplers(nint pass, uint first, SamplerBinding* bindings, uint count);
    [DllImport(L)] public static extern void SDL_PushGPUVertexUniformData(nint commands, uint slot, void* data, uint size);
    [DllImport(L)] public static extern void SDL_PushGPUFragmentUniformData(nint commands, uint slot, void* data, uint size);
    [DllImport(L)] public static extern void SDL_DrawGPUPrimitives(nint pass, uint vertices, uint instances, uint first, uint firstInstance);
    [DllImport(L)] public static extern void SDL_BlitGPUTexture(nint commands, Blit* info);
}
