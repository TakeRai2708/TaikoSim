using Android.Media;
using Java.Nio;
using TakeTaikoSimulator.Video;

namespace TakeTaiko.Mobile;

// Android に最初から入っている MediaCodec で、mp4（H.264＋AAC）を作る（12/31 たけらい「まだ追加できてない機能もいれて」）
//   Windows の MediaFoundationWriter と同じ役目。全部、動画を書く裏のスレッドから呼ばれる
internal sealed unsafe class MediaCodecWriter : IVideoWriter
{
    private const int AudioBitrate = VideoOptions.AudioKbps * 1000;
    private const int TryAgain = -1, FormatChanged = -2;
    private const int AacDelay = 2048;   // Android の AAC の係が、頭に付ける空白（サンプル）。12/31 仮のスマホで作った動画の音が、ちょうどこの分（42.7ms）遅れていた
    private const long WaitUs = 10_000, GiveUpMs = 15_000;

    // 絵か音の、1つの流れ
    private sealed class Track(MediaCodec codec, string name) : IDisposable
    {
        public readonly MediaCodec Codec = codec;
        public readonly string Name = name;
        public readonly MediaCodec.BufferInfo Info = new();
        public int Index = -1;          // mp4 の中の番号。まだ形式が分からなければ -1
        public bool Ended;
        public void Dispose()
        {
            try { Codec.Stop(); } catch (Java.Lang.IllegalStateException) { }
            Codec.Release();
            Codec.Dispose();
            Info.Dispose();
        }
    }

    private readonly MediaMuxer muxer;
    private readonly Track video, audio;
    private readonly List<(Track Track, byte[] Data, long TimeUs, MediaCodecBufferFlags Flags)> early = [];   // 両方の形式が分かる前にできた分
    private bool started, finished;
    private long audioDelayUs = AacDelay * 1_000_000L / VideoAudio.Rate;

    public bool Hardware => false;   // 「グラフィックボードなしで作り直す」は無い

    private readonly int Width, Height, fps;

    public MediaCodecWriter(string path, VideoOptions options)
    {
        (Width, Height, fps) = (options.Width, options.Height, options.Fps);
        try
        {
            using MediaFormat picture = MediaFormat.CreateVideoFormat("video/avc", Width, Height);
            picture.SetInteger("color-format", 0x7F420888);   // YUV420（並び方は GetInputImage で聞く）
            picture.SetInteger("bitrate", options.Mbps * 1_000_000);
            picture.SetInteger("frame-rate", fps);
            picture.SetInteger("i-frame-interval", 2);
            picture.SetInteger("color-standard", 1);          // BT.709
            picture.SetInteger("color-transfer", 3);
            picture.SetInteger("color-range", 2);             // 16〜235
            picture.SetInteger("priority", 1);                // その場で見せるものではない
            video = Start("video/avc", picture, "映像");
            using MediaFormat sound = MediaFormat.CreateAudioFormat("audio/mp4a-latm", VideoAudio.Rate, VideoAudio.Channels);
            sound.SetInteger("bitrate", AudioBitrate);
            sound.SetInteger("aac-profile", 2);               // AAC LC
            audio = Start("audio/mp4a-latm", sound, "音");
            muxer = new MediaMuxer(path, MuxerOutputType.Mpeg4);
        }
        catch (Exception ex) when (ex is Java.Lang.Exception)
        {
            video?.Dispose();
            audio?.Dispose();
            throw new VideoException($"この端末では動画を作る準備ができませんでした（{ex.Message}）");
        }
    }

    private static Track Start(string type, MediaFormat format, string name)
    {
        MediaCodec codec = MediaCodec.CreateEncoderByType(type);
        try
        {
            codec.Configure(format, null, null, MediaCodecConfigFlags.Encode);
            codec.Start();
            Console.WriteLine($"[動画] {name}：{codec.Name}");
            return new Track(codec, name);
        }
        catch { codec.Release(); throw; }
    }

    public void Video(byte[] nv12, long frame) => Guard(() =>
    {
        int at = InputBuffer(video);
        int size;
        using (ByteBuffer whole = video.Codec.GetInputBuffer(at)!) size = whole.Capacity();
        using (Image image = video.Codec.GetInputImage(at) ?? throw new VideoException("この端末の動画の形式には対応していません"))
            Fill(image, nv12);
        video.Codec.QueueInputBuffer(at, 0, size, frame * 1_000_000 / fps, MediaCodecBufferFlags.None);
        Drain(video, 0);
    });

    // 端末が決めた並び方（1行の長さ・色の間隔）に合わせて写す
    private void Fill(Image image, byte[] nv12)
    {
        Image.Plane[] planes = image.GetPlanes()!;
        fixed (byte* from = nv12)
        {
            using (ByteBuffer y = planes[0].Buffer!) Rows(from, Width, Height, y, planes[0].RowStride);
            using ByteBuffer u = planes[1].Buffer!, v = planes[2].Buffer!;
            byte* chroma = from + Width * Height, toU = (byte*)u.GetDirectBufferAddress(), toV = (byte*)v.GetDirectBufferAddress();
            int row = planes[1].RowStride, step = planes[1].PixelStride, rowV = planes[2].RowStride;
            if (step == 2 && toV == toU + 1) Rows(chroma, Width, Height / 2, u, row);   // 元と同じ並び（ほとんどの端末）
            else
                for (int line = 0; line < Height / 2; line++, chroma += Width)
                    for (int x = 0; x < Width / 2; x++)
                    {
                        toU[line * row + x * step] = chroma[x * 2];
                        toV[line * rowV + x * step] = chroma[x * 2 + 1];
                    }
        }
        foreach (Image.Plane plane in planes) plane.Dispose();
    }

    private static void Rows(byte* from, int width, int height, ByteBuffer buffer, int stride)
    {
        byte* to = (byte*)buffer.GetDirectBufferAddress();
        if (to == null) throw new VideoException("この端末の動画の形式には対応していません");
        for (int y = 0; y < height; y++) System.Buffer.MemoryCopy(from + (long)y * width, to + (long)y * stride, width, width);
    }

    public void Audio(short[] samples, long firstFrame) => Guard(() =>
    {
        for (int done = 0; done < samples.Length;)
        {
            int at = InputBuffer(audio);
            using ByteBuffer to = audio.Codec.GetInputBuffer(at)!;
            int count = Math.Min(samples.Length - done, to.Capacity() / 4 * 2);   // 左右の組を分けない
            new ReadOnlySpan<short>(samples, done, count).CopyTo(new Span<short>((void*)to.GetDirectBufferAddress(), count));
            audio.Codec.QueueInputBuffer(at, 0, count * 2, (firstFrame + done / 2) * 1_000_000 / VideoAudio.Rate, MediaCodecBufferFlags.None);
            done += count;
            Drain(audio, 0);
        }
    });

    // 入れ物が空くまで待つ。待つ間も、できた分を受け取る（受け取らないと空かない）
    private int InputBuffer(Track track)
    {
        long from = Environment.TickCount64;
        while (true)
        {
            int at = track.Codec.DequeueInputBuffer(WaitUs);
            if (at >= 0) return at;
            Drain(video, 0);
            Drain(audio, 0);
            if (Environment.TickCount64 - from > GiveUpMs) throw new VideoException($"動画の{track.Name}を作る所が止まりました");
        }
    }

    // できた分を mp4 に入れる
    private void Drain(Track track, long waitUs)
    {
        while (!track.Ended)
        {
            int at = track.Codec.DequeueOutputBuffer(track.Info, waitUs);
            if (at == TryAgain) return;
            if (at == FormatChanged)
            {
                using (MediaFormat format = track.Codec.OutputFormat)
                {
                    if (track == audio)
                    {
                        // 端末が教えてくれるなら、その長さ。無ければ、ふつうの長さ
                        bool told = format.ContainsKey("encoder-delay");
                        int delay = told ? format.GetInteger("encoder-delay") : AacDelay;
                        audioDelayUs = delay * 1_000_000L / VideoAudio.Rate;
                        if (told && OperatingSystem.IsAndroidVersionAtLeast(29)) format.RemoveKey("encoder-delay");   // mp4 の方でもう1回引かれないように
                        Console.WriteLine($"[動画] 音の頭の空白 {delay}（{(told ? "端末の値" : "見積もり")}）を取り除きます");
                    }
                    track.Index = muxer.AddTrack(format);
                }
                if (video.Index >= 0 && audio.Index >= 0) StartMuxer();
                continue;
            }
            if (at < 0) continue;
            MediaCodec.BufferInfo info = track.Info;
            bool keep = info.Size > 0 && (info.Flags & MediaCodecBufferFlags.CodecConfig) == 0;
            // 音は、頭の空白の分だけ早める。はみ出した所（動画の頭の無音）は捨てる
            if (keep && track == audio)
            {
                long time = info.PresentationTimeUs - audioDelayUs;
                if (keep = time >= -1) info.Set(info.Offset, info.Size, Math.Max(0, time), info.Flags);
            }
            if (keep)
            {
                using ByteBuffer data = track.Codec.GetOutputBuffer(at)!;
                if (started) muxer.WriteSampleData(track.Index, data, info);
                else
                {
                    byte[] copy = new byte[info.Size];
                    data.Position(info.Offset);
                    data.Get(copy);
                    early.Add((track, copy, info.PresentationTimeUs, info.Flags));
                }
            }
            track.Ended = (info.Flags & MediaCodecBufferFlags.EndOfStream) != 0;
            track.Codec.ReleaseOutputBuffer(at, false);
        }
    }

    private void StartMuxer()
    {
        muxer.Start();
        started = true;
        using var info = new MediaCodec.BufferInfo();
        foreach (var (track, data, time, flags) in early)
        {
            info.Set(0, data.Length, time, flags & ~MediaCodecBufferFlags.EndOfStream);
            using ByteBuffer buffer = ByteBuffer.Wrap(data)!;
            muxer.WriteSampleData(track.Index, buffer, info);
        }
        early.Clear();
    }

    public void Finish() => Guard(() =>
    {
        foreach (Track track in new[] { video, audio })
            track.Codec.QueueInputBuffer(InputBuffer(track), 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
        long from = Environment.TickCount64;
        while (!video.Ended || !audio.Ended)
        {
            Drain(video, WaitUs);
            Drain(audio, WaitUs);
            if (Environment.TickCount64 - from > GiveUpMs) throw new VideoException("動画の仕上げが終わりませんでした");
        }
        finished = true;
        muxer.Stop();   // ここで mp4 の目次が書かれる
    });

    private static void Guard(Action action)
    {
        try { action(); }
        catch (Java.Lang.Exception ex) { throw new VideoException($"動画を作る所でエラーになりました（{ex.GetType().Name}）", ex); }
    }

    public void Dispose()
    {
        if (started && !finished) try { muxer.Stop(); } catch (Java.Lang.IllegalStateException) { }   // 途中でやめた。ファイルは消される
        try { muxer.Release(); } catch (Java.Lang.IllegalStateException) { }
        muxer.Dispose();
        video.Dispose();
        audio.Dispose();
    }
}
