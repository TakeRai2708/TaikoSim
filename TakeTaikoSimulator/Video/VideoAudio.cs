using System.Collections.Concurrent;
using ManagedBass;
using ManagedBass.Mix;
using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Video;

// 動画に入れる音を混ぜる係（12/31）
//   Song・SoundEffect は、動画を作っている間は鳴らさずに「いつ・何を・どの大きさで」をここに伝える。
//   音は、1コマ分ずつ後から混ぜる。打音は、コマの頭ではなく、叩いた時刻ちょうどに置く
internal sealed class VideoAudio : IDisposable
{
    public const int Rate = 48000, Channels = 2;
    private const int CutFrames = Rate * 3 / 1000;   // 前の音を切るときは 3ms で小さくする（プツッと鳴らないように）

    // 読んだ音（48kHz・2ch）。同じファイルは1回だけ読む
    private readonly ConcurrentDictionary<string, Task<float[]>> sounds = new();
    private readonly List<Voice> voices = new();
    private readonly List<Track> tracks = new();
    private long mixed;       // どこまで混ぜたか（フレーム）
    private float gain = 1f;  // 音割れを防ぐ係が、今どれだけ小さくしているか

    /// <summary>次に鳴らす音が、今のコマよりどれだけ前か（秒）。リプレイの打が、コマとコマの間にあるとき</summary>
    public double LateSeconds { get; set; }

    /// <summary>試験用：BASS の代わりに読む係</summary>
    internal static Func<string, byte[]?, double, float[]?>? TestDecode;

    // ===== 効果音 =====

    internal sealed class Sample(VideoAudio audio, Task<float[]> data, int overlap)
    {
        private readonly List<Voice> playing = new();

        public void Play(float volume)
        {
            long at = audio.At(audio.LateSeconds);
            playing.RemoveAll(v => v.Done);
            if (playing.Count >= overlap) { playing[0].Cut(at); playing.RemoveAt(0); }
            var voice = new Voice(data, at, volume);
            playing.Add(voice);
            audio.voices.Add(voice);
        }

        public void Stop()
        {
            foreach (Voice voice in playing) voice.Cut(audio.At(0));
            playing.Clear();
        }
    }

    internal sealed class Voice(Task<float[]> data, long start, float volume)
    {
        public bool Done { get; private set; }
        private long cutAt = long.MaxValue / 2;   // MaxValue だと、下で CutFrames を足したときに桁があふれて、全部の音が消えていた（12/31）

        public void Cut(long at) => cutAt = Math.Min(cutAt, at);

        public void Mix(Span<float> to, long from)
        {
            float[] pcm = data.Result;
            int frames = to.Length / Channels, length = pcm.Length / Channels;
            for (int i = (int)Math.Max(0, start - from); i < frames; i++)
            {
                long at = from + i, position = at - start;
                if (position >= length || at >= cutAt + CutFrames) { Done = true; return; }
                float level = at < cutAt ? volume : volume * (1f - (at - cutAt) / (float)CutFrames);
                to[i * 2] += pcm[position * 2] * level;
                to[i * 2 + 1] += pcm[position * 2 + 1] * level;
            }
        }
    }

    // ===== 曲 =====

    internal sealed class Track(VideoAudio audio, string path, double lengthMs) : IDisposable
    {
        private Task<float[]> data = audio.Load(path, null, 1.0);
        private double rate = 1.0;
        private bool playing, loop;
        private long startAt, startFrom;   // 動画の startAt から、曲の startFrom（フレーム）を鳴らす
        private float volume = 1f, shown = -1f;

        public double LengthMs => lengthMs;

        public void SetRate(double value) { if (value != rate) data = audio.Load(path, null, rate = value); }
        public void SetVolume(float value) => volume = Math.Clamp(value, 0f, 1f);
        public void SetLoop(bool value) => loop = value;

        public void Play(double startMs)
        {
            long from = (long)(Math.Max(0, startMs) / rate / 1000 * Rate), at = audio.At(0);
            // 始まりの1コマ分だけ遅れて呼ばれたときは、曲の頭から、その分だけ早く鳴らす
            if (from <= Rate / VideoClock.Fps + 1) { at -= from; from = 0; }
            (startAt, startFrom, playing, shown) = (at, from, true, volume);
        }

        public void Stop() => playing = false;

        public bool IsPlaying => playing && (loop || PositionMs < lengthMs);
        public double PositionMs => playing ? Math.Max(0, (audio.At(0) - startAt + startFrom) * 1000.0 / Rate * rate) : 0;

        public void Mix(Span<float> to, long from)
        {
            if (!playing) return;
            float[] pcm = data.Result;
            int frames = to.Length / Channels, length = pcm.Length / Channels;
            if (length == 0) return;
            float step = (volume - shown) / frames, level = shown;   // 音量は、1コマの中でなめらかに変える
            shown = volume;
            for (int i = 0; i < frames; i++, level += step)
            {
                long position = from + i - startAt + startFrom;
                if (position < 0) continue;
                if (position >= length) { if (!loop) return; position %= length; }
                to[i * 2] += pcm[position * 2] * level;
                to[i * 2 + 1] += pcm[position * 2 + 1] * level;
            }
        }

        public void Dispose() { playing = false; audio.tracks.Remove(this); }
    }

    // ===== 読む =====

    public Sample LoadSample(string path, byte[]? trimmed, int overlap) => new(this, Load(path, trimmed, 1.0), overlap);

    /// <summary>曲を読む。読めなければ null</summary>
    public Track? LoadTrack(string path)
    {
        if (!File.Exists(path)) return null;
        double lengthMs;
        if (TestDecode is { } test) lengthMs = (test(path, null, 1.0)?.Length ?? 0) / Channels * 1000.0 / Rate;
        else
        {
            int stream = Bass.CreateStream(path, 0, 0, BassFlags.Decode | BassFlags.Prescan);
            if (stream == 0) return null;
            lengthMs = Bass.ChannelBytes2Seconds(stream, Bass.ChannelGetLength(stream)) * 1000;
            Bass.StreamFree(stream);
        }
        var track = new Track(this, path, lengthMs);
        tracks.Add(track);
        return track;
    }

    private Task<float[]> Load(string path, byte[]? memory, double rate) =>
        sounds.GetOrAdd($"{path}|{memory?.Length ?? 0}|{rate}", _ => Task.Run(() =>
        {
            float[]? pcm = TestDecode is { } test ? test(path, memory, rate) : Decode(path, memory, rate);
            if (pcm == null) Console.WriteLine($"[動画] {Path.GetFileName(path)} を読めないので、この音は入りません（{Bass.LastError}）");
            return pcm ?? [];
        }));

    // 48kHz・2ch にそろえて、最後まで読む。rate：速さ（音の高さも一緒に変わる。ゲームの演奏速度と同じ）
    private static float[]? Decode(string path, byte[]? memory, double rate)
    {
        int stream = memory != null
            ? Bass.CreateStream(memory, 0, memory.Length, BassFlags.Decode | BassFlags.Float)
            : Bass.CreateStream(path, 0, 0, BassFlags.Decode | BassFlags.Float | BassFlags.Prescan);
        if (stream == 0) return null;
        int mixer = BassMix.CreateMixerStream(Rate, Channels, BassFlags.Decode | BassFlags.Float | BassFlags.MixerEnd);
        try
        {
            if (mixer == 0) return null;
            Bass.ChannelGetAttribute(stream, ChannelAttribute.Frequency, out float frequency);
            if (rate != 1.0) Bass.ChannelSetAttribute(stream, ChannelAttribute.Frequency, frequency * rate);
            Bass.ChannelSetAttribute(stream, ChannelAttribute.SampleRateConversion, 4);   // いちばん良い変換（待っている人はいない）
            if (!BassMix.MixerAddChannel(mixer, stream, BassFlags.MixerChanNoRampin)) return null;
            double seconds = Bass.ChannelBytes2Seconds(stream, Bass.ChannelGetLength(stream)) / rate;
            var all = new List<float>((int)Math.Clamp((seconds + 0.5) * Rate * Channels, 4096, int.MaxValue / 8));
            float[] chunk = new float[32768];
            while (true)
            {
                int got = Bass.ChannelGetData(mixer, chunk, chunk.Length * sizeof(float));
                if (got <= 0) break;
                all.AddRange(chunk.AsSpan(0, got / sizeof(float)));
            }
            return all.ToArray();
        }
        finally
        {
            if (mixer != 0) Bass.StreamFree(mixer);
            Bass.StreamFree(stream);
        }
    }

    // ===== 混ぜる =====

    private long At(double lateSeconds) => (long)Math.Round((VideoClock.Time - Math.Max(0, lateSeconds)) * Rate);

    /// <summary>動画の seconds の所まで混ぜて返す（1コマ進めるたびに呼ぶ）</summary>
    public short[] MixTo(double seconds)
    {
        long to = (long)Math.Round(seconds * Rate);
        if (to <= mixed) return [];
        var block = new float[(to - mixed) * Channels];
        foreach (Track track in tracks) track.Mix(block, mixed);
        foreach (Voice voice in voices) voice.Mix(block, mixed);
        voices.RemoveAll(v => v.Done);
        mixed = to;

        // 重なって大きくなりすぎた所だけ、小さくする（すぐ下げて、0.3秒くらいでゆっくり戻す）
        float peak = 0f;
        foreach (float v in block) peak = Math.Max(peak, Math.Abs(v));
        float before = gain, target = peak > 0.97f ? 0.97f / peak : 1f;
        gain = target < gain ? target : gain + (target - gain) * 0.06f;
        var result = new short[block.Length];
        int count = block.Length / Channels, ramp = Math.Min(count, 48);   // 1ms で移る
        for (int i = 0; i < count; i++)
        {
            float level = i < ramp ? before + (gain - before) * i / ramp : gain;
            result[i * 2] = (short)(Math.Clamp(block[i * 2] * level, -1f, 1f) * 32767f);
            result[i * 2 + 1] = (short)(Math.Clamp(block[i * 2 + 1] * level, -1f, 1f) * 32767f);
        }
        return result;
    }

    /// <summary>設定の「全体の音量」は、動画には使わない（曲と打音のバランスだけ、設定のまま）</summary>
    public static float Volume(int volume) => volume / 100f;

    public void Dispose()
    {
        tracks.Clear();
        voices.Clear();
        sounds.Clear();
    }
}
