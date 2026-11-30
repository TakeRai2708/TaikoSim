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
public readonly record struct RenderPoint(long SubmittedFrame, long EnqueuedTicks, long RenderTicks, ClockSample Clock);

public sealed class PlaybackMarker
{
    private RenderPoint point;
    private int state; // 0: 未観測、1: ミックス済み、2: 同時発音枠の不足

    public RenderPoint? Point => Volatile.Read(ref state) == 1 ? point : null;
    public bool VoiceLimitReached => Volatile.Read(ref state) == 2;

    internal void Report(RenderPoint value)
    {
        point = value;
        Volatile.Write(ref state, 1);
    }

    internal void Reject() => Volatile.Write(ref state, 2);
}

internal sealed class PcmMixer(int sampleRate, int voiceCount = 32, int queueCapacity = 64)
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
    private readonly object producerLock = new();
    private int nextRead;
    private int nextWrite;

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
            if (after == Volatile.Read(ref nextRead))
                return false;

            queue[nextWrite] = new Request(clip, gain, loop, marker, Stopwatch.GetTimestamp());
            Volatile.Write(ref nextWrite, after);
            return true;
        }
    }

    internal void Render(Span<float> output, long submittedFrame, ClockSample clock)
    {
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
            request.Marker?.Report(new RenderPoint(submittedFrame, request.Ticks, renderTicks, clock));
        }

        output.Clear();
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

        for (int i = 0; i < output.Length; i++)
            output[i] = Math.Clamp(output[i], -1f, 1f);
    }
}
