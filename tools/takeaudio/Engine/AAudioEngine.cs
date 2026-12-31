using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TakeAudio;

/// <summary>
/// Android の出口。AAudio の低遅延の出力へ、OS の音声スレッドから直接書く。
/// たまっている長さは2回分から始めて、途切れたら1回分ずつ増やす。
/// 出口がおかしくなったら、開き直して続ける（12/31：Discord の画面共有を始めたら、譜面が流れず、打音も鳴らなくなった）
///   ・裏から戻ったとき（その間に、画面共有やイヤホンで音の行き先が変わっていることがある）
///   ・Android が音を取りに来なくなったとき　・「どこまで鳴ったか」が進まなくなったとき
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
    private long lastCallTicks;          // 最後に音を取りに来た時刻
    private long stampFrame, stampSeen;  // 最後に進んだ「鳴ったフレーム」と、そのときまでに書いた長さ
    private int stale;                   // 「鳴ったフレーム」が進まなくなった
    private volatile string reason = "";
    private const string Returned = "裏から戻った";
    private readonly AutoResetEvent check = new(false);
    private const double SilentMs = 600, StaleSeconds = 0.25, ReopenAfterStaleSeconds = 2, MaxLatencySeconds = 1;

    /// <summary>出口の様子（ログ用）</summary>
    public string Health { get; private set; } = "";
    /// <summary>開き直した回数</summary>
    public int Reopened { get; private set; }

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

            int retries = 0, staleReopens = 0;
            long openedTicks = Stopwatch.GetTimestamp();
            WaitHandle[] signals = [cancellation.WaitHandle, check];
            while (WaitHandle.WaitAny(signals, 200) != 0)
            {
                ThrowIfFailed();
                if (Volatile.Read(ref paused) != 0) { openedTicks = Stopwatch.GetTimestamp(); continue; }
                long last = Math.Max(Volatile.Read(ref lastCallTicks), openedTicks);
                if (Volatile.Read(ref disconnected) != 0) { if (reason.Length == 0) reason = "音の行き先が変わった"; }
                else if (Stopwatch.GetElapsedTime(last).TotalMilliseconds > SilentMs) reason = "Android が音を取りに来ない";
                // 2回開き直しても位置が進まない端末では、開き直さない（音が何度も切れるので）。見積もりの時計で進める
                else if (Volatile.Read(ref stale) != 0 && staleReopens < 2)
                {
                    reason = "再生位置が進まない";
                    if (++staleReopens == 2) Console.WriteLine("[音] 再生位置が2回止まったので、これからは見積もりで進めます");
                }
                else { if (Stopwatch.GetElapsedTime(openedTicks).TotalSeconds > 10) { retries = 0; if (stale == 0) staleReopens = 0; } continue; }

                // 出口が使えなくなった。開き直して続ける。続けてだめなら、独り占めをやめて共有で開く
                string why = reason;
                if (Volatile.Read(ref disconnected) != 0) staleReopens = 0;   // 行き先が変わった・裏から戻ったなら、数え直す
                bool returned = why == Returned;   // 裏から戻っただけなら、こわれたとは数えない
                reason = "";
                Close();
                try
                {
                    Open(GCHandle.ToIntPtr(self), outputGain, share: retries >= 1 && !returned);
                    Reopened++;
                    if (!returned) retries++;
                    Console.WriteLine($"[音] 出口を開き直しました（{why}）：{Health}");
                }
                catch (InvalidOperationException error) when (++retries < 40)
                {
                    if (retries == 1) Console.WriteLine($"[音] 出口を開き直せません（{why}）：{error.Message}");
                    reason = why;
                    Volatile.Write(ref disconnected, 1);
                }
                openedTicks = Stopwatch.GetTimestamp();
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

    private void Open(nint context, float outputGain, bool share = false)
    {
        nint builder = 0, opened = 0;
        Check(AAudio_createStreamBuilder(&builder), "AAudio の準備");
        try
        {
            AAudioStreamBuilder_setPerformanceMode(builder, 12);   // 低遅延
            AAudioStreamBuilder_setSharingMode(builder, share ? 1 : 0);   // 独り占め（だめなら、Android が自動で共有にする）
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
            streamStart = stampSeen = SubmittedFrames;
            stampFrame = 0;
            Volatile.Write(ref stale, 0);
            Health = $"{(AAudioStream_getSharingMode(opened) == 0 ? "独り占め" : "共有")}・1回 {burst}コマ・ためる長さ {bufferFrames}コマ";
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
        lock (streamLock)
        {
            if (paused == 0) return;
            // 前の出口をそのまま始めずに、開き直す（裏にいる間に音の行き先が変わっていると、始めても鳴らないことがある）
            reason = Returned;
            Volatile.Write(ref disconnected, 1);
            Volatile.Write(ref paused, 0);
        }
        check.Set();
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
        Volatile.Write(ref lastCallTicks, Stopwatch.GetTimestamp());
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
        double played = SubmittedFrames - fallbackFrames;
        if (AAudioStream_getTimestamp(from, 1, &frame, &nanoseconds) == 0 && nanoseconds > 0)
        {
            if (frame != stampFrame) (stampFrame, stampSeen) = (frame, SubmittedFrames);
            // 位置が進まない・ありえないほど遅いときは信じない（曲の時計が止まって、譜面も止まってしまう）
            double stuck = (SubmittedFrames - stampSeen) / (double)Rate;
            if (stuck > ReopenAfterStaleSeconds) Volatile.Write(ref stale, 1);
            double elapsed = Math.Clamp((now * 100.0 - nanoseconds) / 1e9, -0.5, 0.5);
            double told = Math.Min(streamStart + frame + elapsed * Rate, SubmittedFrames);
            if (stuck < StaleSeconds && told > SubmittedFrames - MaxLatencySeconds * Rate) played = told;
        }
        RenderBlock(stereo, played, now);
    }

    private static void Check(int result, string what)
    {
        if (result != 0) throw new InvalidOperationException($"{what}に失敗しました（{result}）。");
    }
}
