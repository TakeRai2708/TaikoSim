namespace TakeAudio;

public enum SongSubmissionState
{
    Waiting, Submitting, EndOfStream, Underrun, Stopped,
}

// SubmittedFrames は装置へ書けた曲PCMの長さ。装置が再生済みの長さは別途時計から求める。
public readonly record struct SongSubmission(
    long SourceStartFrame, long? FirstOutputFrame, long SubmittedFrames, SongSubmissionState State);

/// <summary>出力レートに変換済みのステレオ曲PCMを、1本のデコードスレッドから渡す。</summary>
public sealed class PcmSongStream
{
    private readonly float[] buffer;
    private long writeBoundary, readFrame; // EOF付きの書き込み位置はビット反転して負の値にする。
    private int attached;
    private int stopRequested;
    private float gain = 1f;
    private long startOutputFrame = -1;

    // 音声スレッドが1組として書き、ゲーム側は版番号を読んで整合性を確認する。
    private long submissionVersion;
    private long firstOutputFrame = -1, submittedFrames;
    private int state;

    public int SampleRate { get; }
    public int CapacityFrames { get; }
    public long SourceStartFrame { get; }

    public PcmSongStream(int sampleRate, int capacityFrames, long sourceStartFrame = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacityFrames);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceStartFrame);
        SampleRate = sampleRate;
        CapacityFrames = capacityFrames;
        SourceStartFrame = sourceStartFrame;
        buffer = new float[checked(capacityFrames * 2)];
    }

    // デコードスレッド1本で呼ぶ。最後のPCMは endOfStream を一緒に渡し、入らなかった分は次回に回す。
    public int WriteFrames(ReadOnlySpan<float> stereo, bool endOfStream = false)
    {
        if (stereo.Length % 2 != 0)
            throw new ArgumentException("ステレオのPCMフレームが必要です。", nameof(stereo));
        long write = writeBoundary;
        if (write < 0 || IsTerminal((SongSubmissionState)Volatile.Read(ref state)))
            return 0;

        int requested = stereo.Length / 2;
        int frames = (int)Math.Min(requested, CapacityFrames - (write - Volatile.Read(ref readFrame)));
        if (frames > long.MaxValue - SourceStartFrame - write)
            throw new InvalidOperationException("曲のフレーム位置が上限を超えました。");

        ReadOnlySpan<float> accepted = stereo[..(frames * 2)];
        foreach (float sample in accepted)
        {
            if (!float.IsFinite(sample) || sample is < -1f or > 1f)
                throw new ArgumentException("PCMは有限の -1～1 の値が必要です。", nameof(stereo));
        }

        int offset = (int)(write % CapacityFrames) * 2;
        int first = Math.Min(accepted.Length, buffer.Length - offset);
        accepted[..first].CopyTo(buffer.AsSpan(offset));
        accepted[first..].CopyTo(buffer);
        long after = write + frames;
        Volatile.Write(ref writeBoundary, endOfStream && frames == requested ? ~after : after);
        return frames;
    }

    public SongSubmission ReadSubmission()
    {
        SpinWait wait = default;
        while (true)
        {
            long before = Volatile.Read(ref submissionVersion);
            if ((before & 1) == 0)
            {
                long first = Volatile.Read(ref firstOutputFrame);
                long frames = Volatile.Read(ref submittedFrames);
                var current = (SongSubmissionState)Volatile.Read(ref state);
                Thread.MemoryBarrier();
                if (before == Volatile.Read(ref submissionVersion))
                    return new SongSubmission(SourceStartFrame, first < 0 ? null : first, frames, current);
            }
            wait.SpinOnce();
        }
    }

    /// <summary>
    /// 曲を止めるよう頼む（ゲーム側から呼んでよい）。実際に止めて出力から外すのは音声スレッドで、
    /// 次の出力ブロックからこの曲は鳴らなくなり、ReadSubmission の状態が Stopped になる。
    /// 止めた後は、同じ出力に新しい曲（新しい PcmSongStream）を登録できる。
    /// </summary>
    public void RequestStop() => Volatile.Write(ref stopRequested, 1);

    /// <summary>曲の音量（0〜1）。音声スレッドが次のブロックから使うので、先に書いたPCMにもすぐ効く（フェード用）。</summary>
    public float Gain
    {
        get => Volatile.Read(ref gain);
        set => Volatile.Write(ref gain, float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f);
    }

    /// <summary>
    /// 曲の先頭を鳴らす出力フレーム（出力の先頭から数える）。出力に登録する前に決める。-1 ならすぐ鳴らす。
    /// それまでは無音で待ち、過ぎていたら、その分だけ曲を飛ばして、時刻に合わせる。
    /// </summary>
    public long StartOutputFrame
    {
        get => Volatile.Read(ref startOutputFrame);
        set => Volatile.Write(ref startOutputFrame, value);
    }

    // このブロックで曲を書き始める位置（ブロックの中のフレーム）と、曲の先頭にあたる出力フレーム。
    // まだ先なら offset はブロックの長さ以上になる。遅れていて飛ばせるなら、その分を読み捨てる。
    internal (long Offset, long FirstOutput, int Skipped) PlanStart(long submittedFrame)
    {
        long start = StartOutputFrame;
        if (start < 0 || submittedFrames > 0) return (0, submittedFrame, 0);
        if (start >= submittedFrame) return (start - submittedFrame, start, 0);
        long boundary = Volatile.Read(ref writeBoundary);
        long available = (boundary < 0 ? ~boundary : boundary) - readFrame, late = submittedFrame - start;
        if (late >= available) return (0, submittedFrame, 0);
        Volatile.Write(ref readFrame, readFrame + late);
        return (0, start, (int)late);
    }

    internal bool StopRequested => Volatile.Read(ref stopRequested) != 0;

    // シークや再試行には新しいリングを使う。1つのリングは1つの出力だけが読む。
    internal bool TryAttach() => Interlocked.CompareExchange(ref attached, 1, 0) == 0;

    internal readonly record struct Block(int Frames, SongSubmissionState State);

    internal Block Render(Span<float> stereo)
    {
        if (stereo.IsEmpty || IsTerminal((SongSubmissionState)state))
            return default;

        // 最終ブロックのPCMとEOFを同時に認識し、最後の短いブロックを不足と取り違えない。
        long boundary = Volatile.Read(ref writeBoundary);
        bool eof = boundary < 0;
        long read = readFrame;
        long available = (eof ? ~boundary : boundary) - read;
        int wanted = stereo.Length / 2;
        int frames = (int)Math.Min(wanted, available);
        int offset = (int)(read % CapacityFrames) * 2;
        int first = Math.Min(frames * 2, buffer.Length - offset);
        buffer.AsSpan(offset, first).CopyTo(stereo);
        buffer.AsSpan(0, frames * 2 - first).CopyTo(stereo[first..]);
        Volatile.Write(ref readFrame, read + frames);
        float level = Volatile.Read(ref gain);
        if (level != 1f)
        {
            Span<float> written = stereo[..(frames * 2)];
            for (int i = 0; i < written.Length; i++) written[i] *= level;
        }

        if (eof && frames == available)
            return new Block(frames, SongSubmissionState.EndOfStream);
        if (frames == 0 && submittedFrames == 0)
            return default; // 再生開始前の無音。曲の位置は進めない。
        return new Block(frames, frames < wanted ? SongSubmissionState.Underrun : SongSubmissionState.Submitting);
    }

    internal void Commit(long outputFrame, Block block)
    {
        Interlocked.Increment(ref submissionVersion);
        if (firstOutputFrame < 0 && block.Frames > 0) firstOutputFrame = outputFrame;
        submittedFrames += block.Frames;
        state = (int)block.State;
        Interlocked.Increment(ref submissionVersion);
    }

    internal void Stop()
    {
        if (!IsTerminal((SongSubmissionState)state))
            Commit(0, new Block(0, SongSubmissionState.Stopped));
    }

    internal static bool IsTerminal(SongSubmissionState value) =>
        value is SongSubmissionState.EndOfStream or SongSubmissionState.Underrun or SongSubmissionState.Stopped;
}
