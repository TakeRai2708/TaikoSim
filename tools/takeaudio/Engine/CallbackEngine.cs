using System.Diagnostics;

namespace TakeAudio;

/// <summary>
/// OS の音声スレッドが「次の音をちょうだい」と呼びに来る出口（Core Audio・AAudio）の共通部分。
/// 呼ばれる側（RenderBlock）は、待たない・割り当てない。
/// </summary>
public abstract class CallbackEngine : OutputEngine
{
    private const uint TicksPerFrame = 256;   // 時計の細かさ（1フレームの何分の1か）
    private const int ReadyBlocks = 8;        // 実際の区切りと遅れが分かるまでに待つ回数

    private PcmMixer? pcm;
    private OutputClock? clock;
    private long submitted, writes, late, clipped, allocated, allocationStart, clockSamples, lastTicks;
    private double maxGapMs, blockMs, latencyMs;
    private int blockFrames, allocationThread;
    private ClockSample firstClock, lastClock;
    private Exception? failure;

    private protected int Rate { get; set; }
    private protected long SubmittedFrames => submitted;
    private protected long BlockCount => Interlocked.Read(ref writes);

    private protected void Prepare(float outputGain, int maxFrames)
    {
        pcm = new PcmMixer(Rate, outputGain: outputGain, maxBlockFrames: maxFrames);
        clock = new OutputClock(Rate, (ulong)Rate * TicksPerFrame);
    }

    private protected void WaitFirstBlocks(CancellationToken cancellation)
    {
        long began = Stopwatch.GetTimestamp();
        while (BlockCount < ReadyBlocks)
        {
            if (cancellation.WaitHandle.WaitOne(2)) cancellation.ThrowIfCancellationRequested();
            ThrowIfFailed();
            if (Stopwatch.GetElapsedTime(began).TotalMilliseconds > 2500)
                throw new TimeoutException("OS が音を取りに来ませんでした。");
        }
    }

    // 準備完了を知らせる。ここから曲と打音を受け付ける
    private protected void Publish(string endpoint, string api, Func<double> deviceLatencyMs)
    {
        Volatile.Write(ref outputClock, clock);
        Volatile.Write(ref mixer, pcm);
        SetReady(new OutputInfo(endpoint, Rate, 2, 32, blockFrames, blockMs, deviceLatencyMs(), null, false, false, clock!.Frequency)
        { QueueTargetFrames = blockFrames, Api = api, LatencyMs = Volatile.Read(ref latencyMs) });
    }

    /// <param name="playedFrames">出力の先頭から数えて、今聞こえているフレーム。まだ分からなければ負の値。</param>
    private protected void RenderBlock(Span<float> stereo, double playedFrames, ulong nowQpc100ns)
    {
        if (failure != null || pcm == null || clock == null) { stereo.Clear(); return; }
        long started = Stopwatch.GetTimestamp();
        int thread = Environment.CurrentManagedThreadId;
        if (allocationThread != thread)
        {
            // 初めて呼ばれたスレッド。止めて始め直したあとの長いすき間は、遅れに数えない
            allocationThread = thread;
            allocationStart = GC.GetAllocatedBytesForCurrentThread();
            lastTicks = 0;
        }
        if (lastTicks != 0)
        {
            double gap = (started - lastTicks) * 1000d / Stopwatch.Frequency;
            maxGapMs = Math.Max(maxGapMs, gap);
            if (gap > blockMs * 2 && blockMs > 0) late++;
            Volatile.Write(ref liveLate, late);
            Volatile.Write(ref liveMaxGapMs, maxGapMs);
        }
        lastTicks = started;
        int frames = stereo.Length / 2;
        blockFrames = frames;
        blockMs = frames * 1000d / Rate;
        Volatile.Write(ref liveQueueFrames, frames);

        ClockSample sample = default;
        if (playedFrames > 0)
        {
            sample = new ClockSample((ulong)(playedFrames * TicksPerFrame), nowQpc100ns);
            clock.Publish(sample.Position, sample.Qpc100ns);
            if (clockSamples++ == 0) firstClock = sample;
            lastClock = sample;
            Volatile.Write(ref latencyMs, (submitted - playedFrames) * 1000d / Rate);
        }

        clipped += pcm.Render(stereo, submitted, sample);
        pcm.CommitRender();
        Volatile.Write(ref liveClipped, clipped);
        submitted += frames;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
        Interlocked.Increment(ref writes);
    }

    private protected void Fail(Exception error) => Interlocked.CompareExchange(ref failure, error, null);

    private protected void ThrowIfFailed()
    {
        if (Volatile.Read(ref failure) is { } error) throw new InvalidOperationException("音を書けませんでした。", error);
    }

    private protected void StopAccepting() => Interlocked.Exchange(ref mixer, null);

    // 出口を止めて、もう呼ばれなくなってから呼ぶ
    private protected void Finish()
    {
        pcm?.Close();
        Stats = new RenderStats(writes, 0, late, maxGapMs, clockSamples, firstClock, lastClock, allocated, (uint)blockFrames, clipped);
    }
}
