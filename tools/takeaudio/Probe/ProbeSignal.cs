using System.Runtime.InteropServices;
using TakeAudio;

namespace TakeAudio.Probe;

internal sealed class ProbeSignal(int rate, bool backing)
{
    internal const int ClicksPerSecond = 4;

    internal static long TriggerTicks(int index, long frequency)
    {
        // 250ms の等間隔だけだと、10ms 周期では毎回同じ位置で要求を出しやすい。
        // 0～19ms を全方式で同じ順にずらし、周期内のいろいろな位置を測る。
        long offsetMs = index * 7 % 20;
        return (index + 1) * frequency / ClicksPerSecond + offsetMs * frequency / 1000;
    }
    internal const int BgmFrequency = 110;
    internal const int ClickFrequency = 2000;

    private readonly short[] pcm = MakePcm(rate, backing);

    internal PcmClip ToClip()
    {
        float[] floats = new float[pcm.Length];
        for (int i = 0; i < floats.Length; i++)
            floats[i] = pcm[i] / 32768f;
        return new PcmClip(rate, floats);
    }

    internal byte[] ToWave()
    {
        int bytes = pcm.Length * sizeof(short);
        using var output = new MemoryStream(44 + bytes);
        using var wave = new BinaryWriter(output);
        wave.Write("RIFF"u8);
        wave.Write(36 + bytes);
        wave.Write("WAVEfmt "u8);
        wave.Write(16);
        wave.Write((short)1);
        wave.Write((short)2);
        wave.Write(rate);
        wave.Write(rate * 4);
        wave.Write((short)4);
        wave.Write((short)16);
        wave.Write("data"u8);
        wave.Write(bytes);
        wave.Write(MemoryMarshal.AsBytes(pcm.AsSpan()));
        return output.ToArray();
    }

    private static short[] MakePcm(int rate, bool backing)
    {
        int frames = backing ? rate : rate * 15 / 1000;
        int frequency = backing ? BgmFrequency : ClickFrequency;
        var samples = new short[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            double level = backing ? 0.04 : 0.55 * (1 - (double)i / frames);
            double value = level * Math.Sin(2 * Math.PI * frequency * i / rate);
            samples[i * 2] = samples[i * 2 + 1] = (short)Math.Round(short.MaxValue * value);
        }
        return samples;
    }
}
