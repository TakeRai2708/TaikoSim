using System.Buffers.Binary;
using ManagedBass;

namespace TakeTaikoSimulator.Audio
{
    // ドン・カッの音の、頭にある無音を飛ばす（12/29）
    //   スキンの don.ogg の頭に 4.3ms の無音があって、その分だけ、叩いてから聞こえるまでが遅くなっていた（カッはほぼ 0）。
    //   音源のファイルは変えない。読み込むときに、鳴り始めから後ろだけの WAV（float）をメモリに作って、それを鳴らす
    internal static class HeadTrim
    {
        private const double MinTrimMs = 0.3;    // これより短い無音は、そのまま使う
        private const double MaxTrimMs = 60;     // これより長いときは、わざと入れた間かもしれないので、そのまま使う
        private const float Level = 0.01f;       // いちばん大きい所の 1% を超えたら、鳴り始め
        private const double KeepMs = 0.1;       // 鳴り始めの少し前から残す（いきなり始まるプツッを防ぐ）

        // 飛ばす長さ（フレーム）。飛ばさないなら 0
        internal static int FindHead(ReadOnlySpan<float> samples, int channels, int rate)
        {
            float peak = 0f;
            foreach (float v in samples) peak = Math.Max(peak, Math.Abs(v));
            if (!(peak > 0f) || channels <= 0 || rate <= 0) return 0;
            int first = 0;
            while (first < samples.Length && !(Math.Abs(samples[first]) > peak * Level)) first++;
            int head = first / channels - (int)Math.Ceiling(rate * KeepMs / 1000);
            return head * 1000.0 / rate is >= MinTrimMs and <= MaxTrimMs ? head : 0;
        }

        // 頭を飛ばした WAV。飛ばす必要がない・読めないなら null（元のファイルをそのまま使う）
        internal static byte[]? Load(string path)
        {
            int stream = Bass.CreateStream(path, 0, 0, BassFlags.Decode | BassFlags.Float);
            if (stream == 0) return null;
            try
            {
                if (!Bass.ChannelGetInfo(stream, out ChannelInfo info) || info.Channels is < 1 or > 2 || info.Frequency <= 0) return null;
                List<float> all = new();
                float[] chunk = new float[8192];
                int limit = info.Frequency * info.Channels * 10;   // 10秒より長い音は、打音ではないので触らない
                while (all.Count <= limit)
                {
                    int got = Bass.ChannelGetData(stream, chunk, chunk.Length * sizeof(float));
                    if (got <= 0) break;
                    all.AddRange(chunk.AsSpan(0, got / sizeof(float)));
                }
                if (all.Count == 0 || all.Count > limit) return null;
                float[] samples = all.ToArray();
                int head = FindHead(samples, info.Channels, info.Frequency);
                if (head == 0) return null;
                Console.WriteLine($"[音] {Path.GetFileName(path)} の頭の無音 {head * 1000.0 / info.Frequency:0.#}ms を飛ばして鳴らします");
                return ToWav(samples.AsSpan(head * info.Channels), info.Channels, info.Frequency);
            }
            finally
            {
                Bass.StreamFree(stream);
            }
        }

        internal static byte[] ToWav(ReadOnlySpan<float> samples, int channels, int rate)
        {
            byte[] wav = new byte[44 + samples.Length * 4];
            "RIFF"u8.CopyTo(wav);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
            "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 3);   // IEEE float
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), (short)channels);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), rate);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), rate * channels * 4);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), (short)(channels * 4));
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 32);
            "data"u8.CopyTo(wav.AsSpan(36));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), samples.Length * 4);
            for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(wav.AsSpan(44 + i * 4), samples[i]);
            return wav;
        }
    }
}
