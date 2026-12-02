namespace TakeAudio;

/// <summary>出力の再生位置。IAudioClock の位置と、その位置を取った時刻（QPC、100ns単位）の1組。</summary>
public readonly record struct OutputClockReading(int SampleRate, ulong Frequency, ulong Position, ulong Qpc100ns)
{
    /// <summary>出力の先頭（最初の無音を含む）から数えて、再生済みのフレーム数。</summary>
    public double PlayedFrames => Frequency == 0 ? 0 : Position * (double)SampleRate / Frequency;
}

/// <summary>
/// 音声スレッドが IAudioClock の値を1組として公開し、ゲーム側はロックなしで読む。
/// 書き込みは音声スレッドの1本だけ。割り当ては発生しない。
/// </summary>
public sealed class OutputClock
{
    private long version;
    private ulong position, qpc;

    public int SampleRate { get; }
    public ulong Frequency { get; }

    public OutputClock(int sampleRate, ulong frequency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfZero(frequency);
        SampleRate = sampleRate;
        Frequency = frequency;
    }

    internal void Publish(ulong newPosition, ulong newQpc100ns)
    {
        Interlocked.Increment(ref version);
        Volatile.Write(ref position, newPosition);
        Volatile.Write(ref qpc, newQpc100ns);
        Interlocked.Increment(ref version);
    }

    /// <summary>まだ一度も公開されていなければ false。</summary>
    public bool TryRead(out OutputClockReading reading)
    {
        SpinWait wait = default;
        while (true)
        {
            long before = Volatile.Read(ref version);
            if ((before & 1) == 0)
            {
                ulong p = Volatile.Read(ref position), q = Volatile.Read(ref qpc);
                Thread.MemoryBarrier();
                if (before == Volatile.Read(ref version))
                {
                    reading = new OutputClockReading(SampleRate, Frequency, p, q);
                    return before != 0;
                }
            }
            wait.SpinOnce();
        }
    }
}

public enum SongClockState
{
    /// <summary>曲PCMをまだ1フレームも出力へ書いていない（読み込み待ち・空の曲・書く前に止めた）。</summary>
    NotSubmitted,
    /// <summary>曲の先頭がまだ再生されていない。SourceFrame は曲の先頭より前（負の側）になる。</summary>
    BeforeStart,
    /// <summary>書いた曲PCMの範囲を再生中。</summary>
    Playing,
    /// <summary>曲の最後まで再生した（EOF）。SourceFrame は曲の終わりで止まる。</summary>
    Finished,
    /// <summary>曲PCMが途切れた・止めた・出力が止まった。書けた範囲の終わりで止まる。</summary>
    Interrupted,
}

public readonly record struct SongClockResult(SongClockState State, double SourceFrame, int SampleRate)
{
    public double SourceMs => SampleRate == 0 ? 0 : SourceFrame * 1000d / SampleRate;
}

/// <summary>出力の再生位置から、耳に届いている曲の位置を求める（状態を持たない計算だけ）。</summary>
public static class SongClock
{
    /// <summary>今の時刻を、IAudioClock と同じ「QPC を100ns単位にしたもの」で返す。</summary>
    public static ulong NowQpc100ns() => ToQpc100ns(System.Diagnostics.Stopwatch.GetTimestamp(), System.Diagnostics.Stopwatch.Frequency);

    internal static ulong ToQpc100ns(long ticks, long frequency)
    {
        if (ticks <= 0 || frequency <= 0) return 0;
        long seconds = Math.DivRem(ticks, frequency, out long rest);
        return (ulong)seconds * 10_000_000UL + (ulong)(rest * 10_000_000.0 / frequency);
    }

    /// <param name="nowQpc100ns">今の時刻（QPC、100ns単位）。</param>
    /// <param name="maxExtrapolationMs">最後に測った時刻から今までを、何msまで先に延ばすか。
    /// 音声スレッドが止まったときに、時計だけが進み続けないようにする。</param>
    public static SongClockResult Evaluate(SongSubmission submission, OutputClockReading clock,
        ulong nowQpc100ns, double maxExtrapolationMs)
    {
        int rate = clock.SampleRate;
        if (submission.FirstOutputFrame is not long first || rate <= 0 || clock.Frequency == 0)
            return new SongClockResult(SongClockState.NotSubmitted, submission.SourceStartFrame, rate);

        double elapsedMs = nowQpc100ns > clock.Qpc100ns ? (nowQpc100ns - clock.Qpc100ns) / 10000d : 0;
        elapsedMs = Math.Min(elapsedMs, Math.Max(0, maxExtrapolationMs));
        double played = clock.PlayedFrames + elapsedMs * rate / 1000d;
        double relative = played - first;
        long start = submission.SourceStartFrame;

        if (relative < 0)
            return new SongClockResult(SongClockState.BeforeStart, start + relative, rate);
        if (relative < submission.SubmittedFrames)
            return new SongClockResult(SongClockState.Playing, start + relative, rate);

        double end = start + submission.SubmittedFrames;
        return submission.State switch
        {
            SongSubmissionState.EndOfStream => new SongClockResult(SongClockState.Finished, end, rate),
            SongSubmissionState.Underrun or SongSubmissionState.Stopped
                => new SongClockResult(SongClockState.Interrupted, end, rate),
            // 書き込みが再生に追いつかれた（次のブロックを書く直前）。書けた範囲の終わりで待つ。
            _ => new SongClockResult(SongClockState.Playing, end, rate),
        };
    }
}
