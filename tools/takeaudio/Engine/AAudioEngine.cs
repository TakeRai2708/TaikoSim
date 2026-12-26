using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TakeAudio;

/// <summary>
/// Android の出口。AAudio の低遅延の出力へ、OS の音声スレッドから直接書く。
/// たまっている長さは2回分から始めて、途切れたら1回分ずつ増やす。
/// </summary>
public sealed unsafe class AAudioEngine : CallbackEngine
{
    private const int MaxFrames = 4096;
    private const string Library = "aaudio";

    [DllImport(Library)] private static extern int AAudio_createStreamBuilder(nint* builder);
    [DllImport(Library)] private static extern int AAudioStreamBuilder_delete(nint builder);
    [DllImport(Library)] private static extern void AAudioStreamBuilder_setPerformanceMode(nint builder, int mode);
    [DllImport(Library)] private static extern void AAudioStreamBuilder_setSharingMode(nint builder, int mode);
    [DllImport(Library)] private static extern void AAudioStreamBuilder_setFormat(nint builder, int format);
    [DllImport(Library)] private static extern void AAudioStreamBuilder_setChannelCount(nint builder, int channels);
    [DllImport(Library)] private static extern void AAudioStreamBuilder_setSampleRate(nint builder, int rate);
    [DllImport(Library)] private static extern void AAudioStreamBuilder_setUsage(nint builder, int usage);
    [DllImport(Library)] private static extern void AAudioStreamBuilder_setDataCallback(nint builder, delegate* unmanaged<nint, void*, void*, int, int> callback, nint context);
    [DllImport(Library)] private static extern void AAudioStreamBuilder_setErrorCallback(nint builder, delegate* unmanaged<nint, void*, int, void> callback, nint context);
    [DllImport(Library)] private static extern int AAudioStreamBuilder_openStream(nint builder, nint* stream);
    [DllImport(Library)] private static extern int AAudioStream_requestStart(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_requestPause(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_requestStop(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_close(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_getSampleRate(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_getChannelCount(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_getFormat(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_getSharingMode(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_getFramesPerBurst(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_getBufferCapacityInFrames(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_setBufferSizeInFrames(nint stream, int frames);
    [DllImport(Library)] private static extern int AAudioStream_getXRunCount(nint stream);
    [DllImport(Library)] private static extern int AAudioStream_getTimestamp(nint stream, int clock, long* frame, long* nanoseconds);

    private readonly object streamLock = new();
    private nint stream;
    private long streamStart;            // この出口を開いたとき、すでに書いてあった長さ（開き直しても時計が続くように）
    private double fallbackFrames;       // 時刻をまだもらえないときに使う、遅れの見積もり
    private int bufferFrames, burst, capacity, xruns;
    private int disconnected, paused;

    public void Run(CancellationToken cancellationToken, float outputGain = 1f) => RunOnce(cancellationToken, outputGain, () =>
    {
        if (!OperatingSystem.IsAndroid() && !AllowAnyOs) throw new PlatformNotSupportedException("Android だけの出口です。");
        RunCore(cancellationToken, outputGain);
    });

    // 偽の aaudio でこの係だけを試すとき用
    internal static bool AllowAnyOs { get; set; }

    private void RunCore(CancellationToken cancellation, float outputGain)
    {
        GCHandle self = GCHandle.Alloc(this);
        try
        {
            Open(GCHandle.ToIntPtr(self), outputGain);
            WaitFirstBlocks(cancellation);
            Publish(AAudioStream_getSharingMode(stream) == 0 ? "AAudio（独り占め）" : "AAudio（共有）", "AAudio", () => 0);

            int retries = 0;
            while (!cancellation.WaitHandle.WaitOne(200))
            {
                ThrowIfFailed();
                if (Volatile.Read(ref disconnected) == 0 || Volatile.Read(ref paused) != 0) { if (disconnected == 0) retries = 0; continue; }
                // イヤホンを挿した・抜いたなど。出口が使えなくなるので、開き直して続ける
                Close();
                try { Open(GCHandle.ToIntPtr(self), outputGain); }
                catch (InvalidOperationException) when (++retries < 10) { Volatile.Write(ref disconnected, 1); }
            }
        }
        finally
        {
            StopAccepting();
            Close();
            Finish();
            self.Free();
        }
    }

    private void Open(nint context, float outputGain)
    {
        nint builder = 0, opened = 0;
        Check(AAudio_createStreamBuilder(&builder), "AAudio の準備");
        try
        {
            AAudioStreamBuilder_setPerformanceMode(builder, 12);   // 低遅延
            AAudioStreamBuilder_setSharingMode(builder, 0);        // 独り占め（だめなら、Android が自動で共有にする）
            AAudioStreamBuilder_setFormat(builder, 2);             // float
            AAudioStreamBuilder_setChannelCount(builder, 2);
            AAudioStreamBuilder_setUsage(builder, 14);             // ゲーム
            if (Rate != 0) AAudioStreamBuilder_setSampleRate(builder, Rate);   // 開き直すときは、前と同じ
            AAudioStreamBuilder_setDataCallback(builder, &OnData, context);
            AAudioStreamBuilder_setErrorCallback(builder, &OnError, context);
            Check(AAudioStreamBuilder_openStream(builder, &opened), "AAudio を開く所");
        }
        finally { AAudioStreamBuilder_delete(builder); }

        try
        {
            int rate = AAudioStream_getSampleRate(opened);
            if (AAudioStream_getFormat(opened) != 2 || AAudioStream_getChannelCount(opened) != 2 || rate <= 0 || (Rate != 0 && rate != Rate))
                throw new InvalidOperationException($"AAudio の形式が合いません（{rate}Hz）。");
            if (Rate == 0) { Rate = rate; Prepare(outputGain, MaxFrames); }
            burst = Math.Max(1, AAudioStream_getFramesPerBurst(opened));
            capacity = AAudioStream_getBufferCapacityInFrames(opened);
            int set = AAudioStream_setBufferSizeInFrames(opened, Math.Min(capacity, burst * 2));
            bufferFrames = set > 0 ? set : burst * 2;
            fallbackFrames = bufferFrames + burst;
            xruns = 0;
            streamStart = SubmittedFrames;
            Volatile.Write(ref disconnected, 0);
            lock (streamLock)
            {
                if (paused == 0) Check(AAudioStream_requestStart(opened), "AAudio を始める所");
                stream = opened;
            }
        }
        catch { AAudioStream_close(opened); throw; }
    }

    private void Close()
    {
        lock (streamLock)
        {
            if (stream == 0) return;
            AAudioStream_requestStop(stream);
            AAudioStream_close(stream);   // 戻ったあとは、もう呼ばれない
            stream = 0;
        }
    }

    public override void Pause()
    {
        lock (streamLock) { Volatile.Write(ref paused, 1); if (stream != 0) AAudioStream_requestPause(stream); }
    }

    public override void Resume()
    {
        lock (streamLock) { if (stream != 0) AAudioStream_requestStart(stream); Volatile.Write(ref paused, 0); }
    }

    // OS の音声スレッドから呼ばれる。例外を外に出さない
    [UnmanagedCallersOnly]
    private static int OnData(nint from, void* context, void* data, int frames)
    {
        var output = new Span<float>(data, frames * 2);
        var engine = GCHandle.FromIntPtr((nint)context).Target as AAudioEngine;
        try
        {
            if (engine != null) engine.Render(from, output); else output.Clear();
        }
        catch (Exception error)
        {
            output.Clear();
            engine?.Fail(error);
        }
        return 0;   // 続ける
    }

    [UnmanagedCallersOnly]
    private static void OnError(nint from, void* context, int error)
    {
        if (GCHandle.FromIntPtr((nint)context).Target is AAudioEngine engine) Volatile.Write(ref engine.disconnected, 1);
    }

    private void Render(nint from, Span<float> stereo)
    {
        // 途切れていたら、たまる長さを1回分増やす
        int count = AAudioStream_getXRunCount(from);
        if (count > xruns)
        {
            xruns = count;
            int next = Math.Min(capacity, bufferFrames + burst);
            if (next > bufferFrames && AAudioStream_setBufferSizeInFrames(from, next) is > 0 and var set) bufferFrames = set;
        }

        // 「この時刻に、このフレームが鳴った」を Android に聞いて、今聞こえている所まで延ばす
        ulong now = SongClock.NowQpc100ns();
        long frame = 0, nanoseconds = 0;
        double played;
        if (AAudioStream_getTimestamp(from, 1, &frame, &nanoseconds) == 0 && nanoseconds > 0)
        {
            double elapsed = Math.Clamp((now * 100.0 - nanoseconds) / 1e9, -0.5, 0.5);
            played = Math.Min(streamStart + frame + elapsed * Rate, SubmittedFrames);
        }
        else played = SubmittedFrames - fallbackFrames;
        RenderBlock(stereo, played, now);
    }

    private static void Check(int result, string what)
    {
        if (result != 0) throw new InvalidOperationException($"{what}に失敗しました（{result}）。");
    }
}
