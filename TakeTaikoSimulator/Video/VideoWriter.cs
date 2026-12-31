namespace TakeTaikoSimulator.Video;

// 動画のファイルを書く係（12/31）。Windows は MediaFoundationWriter。試験では別のものに差しかえる
//   Video：VideoOptions の大きさの NV12（明るさ → 色）。Audio：48kHz・2ch・16bit。どちらも同じスレッドから、時間の順に呼ぶ
internal interface IVideoWriter : IDisposable
{
    /// <summary>グラフィックボードの機能で作っているか（だめだったときに、CPU だけで作り直すため）</summary>
    bool Hardware { get; }
    void Video(byte[] nv12, long frame);
    void Audio(short[] samples, long firstFrame);
    void Finish();
}

// raylib から受け取った絵（RGBA・下から上）を、動画の色（NV12・BT.709・16〜235）にする
internal static unsafe class Nv12
{
    public static void Convert(byte* rgba, int width, int height, byte[] to)
    {
        fixed (byte* fixedTo = to)
        {
            byte* start = fixedTo;
            Parallel.For(0, height / 2, pair =>
            {
                int y = pair * 2;
                byte* top = rgba + (long)(height - 1 - y) * width * 4, bottom = top - (long)width * 4;
                byte* lumaTop = start + (long)y * width, lumaBottom = lumaTop + width;
                byte* chroma = start + (long)width * height + (long)pair * width;
                for (int x = 0; x < width; x += 2, top += 8, bottom += 8)
                {
                    lumaTop[x] = Luma(top); lumaTop[x + 1] = Luma(top + 4);
                    lumaBottom[x] = Luma(bottom); lumaBottom[x + 1] = Luma(bottom + 4);
                    int r = top[0] + top[4] + bottom[0] + bottom[4], g = top[1] + top[5] + bottom[1] + bottom[5], b = top[2] + top[6] + bottom[2] + bottom[6];
                    chroma[x] = (byte)((-6596 * r - 22189 * g + 28784 * b + (128 << 18) + (1 << 17)) >> 18);
                    chroma[x + 1] = (byte)((28784 * r - 26145 * g - 2639 * b + (128 << 18) + (1 << 17)) >> 18);
                }
            });
        }
    }

    // 16 + 219 × (0.2126 R + 0.7152 G + 0.0722 B) / 255 を、65536 倍の整数で
    private static byte Luma(byte* p) => (byte)((11966 * p[0] + 40254 * p[1] + 4064 * p[2] + (16 << 16) + (1 << 15)) >> 16);
}
