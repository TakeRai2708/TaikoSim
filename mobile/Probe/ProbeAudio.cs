using ManagedBass;

namespace TakeTaiko.Mobile;

// 音のお試し：ドン・カッと、0.5秒ごとの「カチッ」。音はその場で作る（素材を入れなくていいように）
internal static class ProbeAudio
{
    private const int Rate = 48000, BeatMs = 500;
    private static readonly int[] Buffers = [0, 10, 20, 40, 60];   // 0 は BASS におまかせ
    private static int bufferIndex, defaultBuffer = -1, don, ka, tick, tickChannel;

    public static string Status { get; private set; } = "";
    public static bool Ticking => tickChannel != 0;

    public static void Start()
    {
        if (defaultBuffer < 0) defaultBuffer = Bass.DeviceBufferLength;
        int want = Buffers[bufferIndex];
        Bass.DeviceBufferLength = want == 0 ? defaultBuffer : want;
        Bass.UpdatePeriod = 5;
        if (!Bass.Init(-1, Rate, DeviceInitFlags.Latency)) { Status = $"音を出せません（{Bass.LastError}）"; return; }
        don = Sample(Make(0.28, (t, _) => Math.Sin(2 * Math.PI * (95 * t + 6 * (1 - Math.Exp(-t * 40)))) * Math.Exp(-t * 14)), 16);
        ka = Sample(Make(0.12, (t, noise) => (0.5 * Math.Sin(2 * Math.PI * 1150 * t) + 0.5 * noise) * Math.Exp(-t * 45)), 16);
        tick = Sample(Make(BeatMs / 1000.0, (t, _) => t < 0.03 ? Math.Sin(2 * Math.PI * 1800 * t) * Math.Exp(-t * 160) * 0.7 : 0), 1, BassFlags.Loop);
        Bass.GetInfo(out BassInfo info);
        Status = $"バッファ指定 {(want == 0 ? "おまかせ" : want + "ms")}（実際 {Bass.DeviceBufferLength}ms）・遅れの目安 {info.Latency}ms・{info.SampleRate}Hz";
    }

    public static void Stop() { tickChannel = 0; Bass.Free(); }

    public static void NextBuffer()
    {
        bufferIndex = (bufferIndex + 1) % Buffers.Length;
        bool ticking = Ticking;
        Stop(); Start();
        if (ticking) ToggleTick();
    }

    public static void Hit(bool isDon)
    {
        int channel = Bass.SampleGetChannel(isDon ? don : ka);
        if (channel != 0) Bass.ChannelPlay(channel, true);
    }

    public static void ToggleTick()
    {
        if (tickChannel != 0) { Bass.ChannelStop(tickChannel); tickChannel = 0; return; }
        tickChannel = Bass.SampleGetChannel(tick);
        if (tickChannel != 0) Bass.ChannelPlay(tickChannel, true);
    }

    // ageMs 前に叩いたとき、いちばん近い「カチッ」からのずれ（プラスは遅い）
    public static double TapError(double ageMs)
    {
        long at = Bass.ChannelGetPosition(tickChannel);
        double ms = Bass.ChannelBytes2Seconds(tickChannel, at) * 1000 - ageMs;
        ms = ((ms % BeatMs) + BeatMs) % BeatMs;
        return ms > BeatMs / 2.0 ? ms - BeatMs : ms;
    }

    private static short[] Make(double seconds, Func<double, double, double> wave)
    {
        var random = new Random(1);
        var pcm = new short[(int)(Rate * seconds)];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(Math.Clamp(wave(i / (double)Rate, random.NextDouble() * 2 - 1), -1, 1) * 28000);
        return pcm;
    }

    private static int Sample(short[] pcm, int voices, BassFlags flags = BassFlags.Default)
    {
        int id = Bass.CreateSample(pcm.Length * 2, Rate, 1, voices, flags | BassFlags.SampleOverrideLongestPlaying);
        if (id != 0) Bass.SampleSetData(id, pcm);
        return id;
    }
}
