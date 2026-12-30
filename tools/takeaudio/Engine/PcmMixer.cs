using System.Diagnostics;

namespace TakeAudio;

public sealed class PcmClip
{
    internal float[] Samples { get; }
    public int SampleRate { get; }

    public PcmClip(int sampleRate, ReadOnlySpan<float> stereoSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (stereoSamples.IsEmpty || stereoSamples.Length % 2 != 0)
            throw new ArgumentException("ステレオのPCMフレームが必要です。", nameof(stereoSamples));

        Samples = stereoSamples.ToArray();
        foreach (float sample in Samples)
        {
            if (!float.IsFinite(sample) || sample is < -1f or > 1f)
                throw new ArgumentException("PCMは有限の -1～1 の値が必要です。", nameof(stereoSamples));
        }
        SampleRate = sampleRate;
    }
}

public readonly record struct ClockSample(ulong Position, ulong Qpc100ns);

/// <summary>
/// 出力のたびに音声スレッドから呼ばれて、ステレオPCM（出力レート、-1〜1）を渡す音源。
/// ゲーム側のミキサー（メニューのBGM・効果音など）をつなぐのに使う。短時間で返し、割り当てをしないこと。
/// 戻り値は埋めたフレーム数。残りは無音として扱う。
/// </summary>
public interface IPcmSource
{
    int Read(Span<float> stereo);
}
public readonly record struct RenderPoint(long SubmittedFrame, long EnqueuedTicks, long RenderTicks, ClockSample Clock)
{
    public long SubmittedTicks { get; init; }
}

public sealed class PlaybackMarker
{
    private RenderPoint point;
    private int state; // 0: 待機中、1: 書き込み済み、2: 同時発音枠の不足、3: 出力終了

    public RenderPoint? Point => Volatile.Read(ref state) == 1 ? point : null;
    public bool VoiceLimitReached => Volatile.Read(ref state) == 2;
    public bool OutputStopped => Volatile.Read(ref state) == 3;

    internal void Report(RenderPoint value)
    {
        point = value;
        Volatile.Write(ref state, 1);
    }

    internal void Reject() => Volatile.Write(ref state, 2);
    internal void Cancel() => Volatile.Write(ref state, 3);
}

internal sealed class PcmMixer(int sampleRate, int voiceCount = 32, int queueCapacity = 64, float outputGain = 1f,
    int maxBlockFrames = 4096)
{
    private readonly record struct Request(PcmClip Clip, float Gain, bool Loop, PlaybackMarker? Marker, long Ticks);

    private struct Voice
    {
        public Request Request;
        public int Offset;
        public bool Active;
    }

    private readonly Request[] queue = new Request[queueCapacity];
    private readonly Voice[] voices = new Voice[voiceCount];
    private readonly (PlaybackMarker Marker, RenderPoint Point)[] stagedMarkers = new (PlaybackMarker, RenderPoint)[voiceCount];
    private readonly object producerLock = new();
    private PcmSongStream? song;
    private IPcmSource? bus;
    private readonly float[] busBuffer = new float[Math.Max(1, maxBlockFrames) * 2];
    private long busFailures;
    private PcmSongStream? stagedSong;
    private PcmSongStream.Block stagedSongBlock;
    private long stagedSongOutputFrame;
    private int nextRead;
    private int nextWrite;
    private int stagedCount;
    private bool closed;

    // 出力1つにつき、同時に鳴らす曲は1本。前の曲が終わる（EOF・途切れ・止めた）と音声スレッドが外すので、
    // その後なら次の曲を登録できる。止めて頼んだ直後は、外れるまで（次の出力ブロックまで）false を返す。
    internal bool TryStartSong(PcmSongStream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.SampleRate != sampleRate)
            throw new ArgumentException("曲と出力のサンプルレートを合わせてください。", nameof(source));

        lock (producerLock)
        {
            if (closed || Volatile.Read(ref song) != null || !source.TryAttach())
                return false;
            Volatile.Write(ref song, source);
            return true;
        }
    }

    // ゲーム側のミキサーをつなぐ（null で外す）。次のブロックから混ぜる。
    internal void SetBus(IPcmSource? source) => Volatile.Write(ref bus, source);

    // つないだ音源が例外を出した回数（出したら外す）。
    internal long BusFailures => Interlocked.Read(ref busFailures);

    // 書き込み側同士だけを同期する。音声スレッドはロックを取らない。
    internal bool TryPlay(PcmClip clip, float gain, bool loop, PlaybackMarker? marker)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (clip.SampleRate != sampleRate)
            throw new ArgumentException("音源と出力のサンプルレートを合わせてください。", nameof(clip));
        if (!float.IsFinite(gain) || gain is < 0f or > 1f)
            throw new ArgumentOutOfRangeException(nameof(gain));

        lock (producerLock)
        {
            int after = (nextWrite + 1) % queue.Length;
            if (closed || after == Volatile.Read(ref nextRead))
                return false;

            queue[nextWrite] = new Request(clip, gain, loop, marker, Stopwatch.GetTimestamp());
            Volatile.Write(ref nextWrite, after);
            return true;
        }
    }

    internal int Render(Span<float> output, long submittedFrame, ClockSample clock)
    {
        if (stagedCount != 0 || stagedSong != null)
            throw new InvalidOperationException("前の音声ブロックの書き込みが確定していません。");
        // このブロックの処理量をキュー容量内に抑える。
        int write = Volatile.Read(ref nextWrite);
        // このブロックに入る要求を確定した後で時刻を取る。
        long renderTicks = nextRead == write ? 0 : Stopwatch.GetTimestamp();
        int slot = 0;
        while (nextRead != write)
        {
            Request request = queue[nextRead];
            queue[nextRead] = default;
            Volatile.Write(ref nextRead, (nextRead + 1) % queue.Length);

            while (slot < voices.Length && voices[slot].Active)
                slot++;

            if (slot == voices.Length)
            {
                request.Marker?.Reject();
                continue;
            }

            voices[slot++] = new Voice { Request = request, Active = true };
            if (request.Marker is { } marker)
                stagedMarkers[stagedCount++] = (marker, new RenderPoint(submittedFrame, request.Ticks, renderTicks, clock));
        }

        output.Clear();
        if (Volatile.Read(ref song) is { } songStream)
        {
            // 止めてと頼まれた曲は、このブロックから鳴らさない（書いた長さは増やさず、状態だけ Stopped にする）
            PcmSongStream.Block block;
            long firstOutput = submittedFrame;
            if (songStream.StopRequested) block = new PcmSongStream.Block(0, SongSubmissionState.Stopped);
            else
            {
                (long offset, firstOutput, int skipped) = songStream.PlanStart(submittedFrame);
                block = offset * 2 >= output.Length ? default : songStream.Render(output[(int)(offset * 2)..]);
                if (skipped > 0) block = block with { Frames = block.Frames + skipped };   // 飛ばした分も、鳴らし終えた長さに数える
            }
            if (block.State != SongSubmissionState.Waiting)
            {
                stagedSong = songStream;
                stagedSongBlock = block;
                stagedSongOutputFrame = firstOutput;
            }
        }
        if (Volatile.Read(ref bus) is { } busSource)
            MixBus(busSource, output);
        foreach (ref Voice voice in voices.AsSpan())
        {
            if (!voice.Active)
                continue;

            ReadOnlySpan<float> source = voice.Request.Clip.Samples;
            int outputOffset = 0;
            while (outputOffset < output.Length)
            {
                int count = Math.Min(output.Length - outputOffset, source.Length - voice.Offset);
                for (int i = 0; i < count; i++)
                    output[outputOffset + i] += source[voice.Offset + i] * voice.Request.Gain;

                voice.Offset += count;
                outputOffset += count;
                if (voice.Offset < source.Length)
                    continue;

                if (!voice.Request.Loop)
                {
                    voice = default;
                    break;
                }

                voice.Offset = 0;
            }
        }

        int clipped = 0;
        for (int i = 0; i < output.Length; i++)
        {
            float sample = output[i] * outputGain;
            if (sample is < -1f or > 1f) clipped++;
            output[i] = Math.Clamp(sample, -1f, 1f);
        }
        return clipped;
    }

    private void MixBus(IPcmSource source, Span<float> output)
    {
        try
        {
            for (int offset = 0; offset < output.Length;)
            {
                Span<float> chunk = busBuffer.AsSpan(0, Math.Min(busBuffer.Length, output.Length - offset));
                int frames = Math.Clamp(source.Read(chunk), 0, chunk.Length / 2);
                Span<float> target = output.Slice(offset, chunk.Length);
                for (int i = 0; i < frames * 2; i++)
                {
                    float sample = chunk[i];
                    if (float.IsFinite(sample)) target[i] += sample;
                }
                offset += chunk.Length;
            }
        }
        catch
        {
            // ゲーム側の音源の失敗で、曲と打音の出力まで止めない。外して数える。
            Interlocked.CompareExchange(ref bus, null, source);
            Interlocked.Increment(ref busFailures);
        }
    }

    internal void CommitRender()
    {
        if (stagedSong is { } source)
        {
            source.Commit(stagedSongOutputFrame, stagedSongBlock);
            stagedSong = null;
            // 終わった曲は外して、次の曲を登録できるようにする（書き込み元は音声スレッドとこの関数だけ）
            if (PcmSongStream.IsTerminal(stagedSongBlock.State))
                Interlocked.CompareExchange(ref song, null, source);
        }
        if (stagedCount == 0) return;
        long submittedTicks = Stopwatch.GetTimestamp();
        for (int i = 0; i < stagedCount; i++)
        {
            var (marker, point) = stagedMarkers[i];
            marker.Report(point with { SubmittedTicks = submittedTicks });
        }
        Array.Clear(stagedMarkers, 0, stagedCount);
        stagedCount = 0;
    }

    // 出力ループを抜けた後に呼ぶ。出力中は producerLock を取得しない。
    internal void Close()
    {
        lock (producerLock)
        {
            closed = true;
            song?.Stop();
            while (nextRead != nextWrite)
            {
                queue[nextRead].Marker?.Cancel();
                queue[nextRead] = default;
                nextRead = (nextRead + 1) % queue.Length;
            }
        }
        for (int i = 0; i < stagedCount; i++)
            stagedMarkers[i].Marker.Cancel();
        Array.Clear(stagedMarkers, 0, stagedCount);
        stagedCount = 0;
        stagedSong = null;
    }
}
