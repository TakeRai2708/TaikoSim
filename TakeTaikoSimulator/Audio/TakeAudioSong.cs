using ManagedBass;
using ManagedBass.Mix;
using TakeAudio;

namespace TakeTaikoSimulator.Audio
{
    // 演奏中の曲を TakeAudio で流す（Song の中から使う。TakeAudioEngine のときだけ）
    //   ・曲ファイルは BASS で読み、BASS のミキサー（デコード専用）で出力のサンプルレートに変換する（演奏速度もここで変える）
    //   ・読み込み用のスレッドが、変換した PCM を PcmSongStream（リング）に書いて、出力の音声スレッドが読む
    //   ・再生位置は、出力の時計（Windows が実際に鳴らした位置）から SongClock で求める
    //   ・鳴らし直すたびに新しいリングを作る（前の曲の記録と混ざらない）
    internal sealed class TakeAudioSong : IDisposable
    {
        // リングの長さ(ms)。読み込みスレッドが少し止まっても途切れない長さ
        private const int RingMs = 250;
        // 1回に読む長さ(フレーム)
        private const int ChunkFrames = 1024;
        // 前の曲が出力から外れるのを待つ長さ(ms)。出力の1〜2周期で外れる
        private const int AttachTimeoutMs = 500;

        private readonly int source;      // 曲ファイルのデコード用ストリーム
        private int resampler;            // 出力のレートへ変換するミキサー（デコード専用）
        private int rate;
        private readonly double originalFrequency;
        private double playbackRate = 1.0;
        private float gain = 1f;

        // 今鳴らしている世代
        private PcmSongStream? current;
        private double currentStartMs;
        private double currentRate = 1.0;
        private Thread? worker;
        private CancellationTokenSource? workerStop;
        private double lastPositionMs;
        private volatile OutputEngine? attachedTo;   // 今の曲を登録した出口（作り直した後の出口の時計と、混ぜないため）
        private volatile bool feedFailed;   // 読み込みスレッドが、途中であきらめたか
        private double? alignSongMs;        // 続きから鳴らすとき：alignTicks の時刻に聞こえていてほしい曲の位置
        private long alignTicks, lastResumeTicks;
        private LiveStats before;           // 鳴らし始めたときの記録（終わったときに差をログに出す）
        private long playedTicks;
        private int resumes;
        private bool wantPlaying;           // 鳴らしている途中のはずか（止めたら false）
        internal static Action? TestFeed;   // 試験用：読み込みスレッドを止めてみる
        // 続きから鳴らすとき、今の位置よりどれだけ先から読み始めるか(ms)。読み込みと出力の準備にかかる分
        private const double ResumeLeadMs = 200;
        private const int ResumeIntervalMs = 300;
        private const int AlignWaitMs = 300;
        private bool disposed;

        public double LengthMs { get; }

        // F3 の表示用：最後に求めた曲の時計の状態
        public SongClockState LastState { get; private set; } = SongClockState.NotSubmitted;

        public string LastStateText => LastState switch
        {
            SongClockState.NotSubmitted => "まだ出力に届いていない",
            SongClockState.BeforeStart => "鳴り始め待ち",
            SongClockState.Playing => "再生中",
            SongClockState.Finished => "最後まで鳴った",
            _ => "途切れた・止めた",
        };

        private TakeAudioSong(int source, int resampler, int rate)
        {
            this.source = source;
            this.resampler = resampler;
            this.rate = rate;
            Bass.ChannelGetAttribute(source, ChannelAttribute.Frequency, out float frequency);
            originalFrequency = frequency;
            LengthMs = Bass.ChannelBytes2Seconds(source, Bass.ChannelGetLength(source)) * 1000.0;
        }

        public static TakeAudioSong? Load(string path, out string error)
        {
            int rate = TakeAudioOutput.SampleRate;
            if (!TakeAudioOutput.IsRunning || rate <= 0)
            {
                error = "TakeAudioEngine が起動していません";
                return null;
            }
            int source = Bass.CreateStream(path, 0, 0, BassFlags.Decode | BassFlags.Float | BassFlags.Prescan);
            if (source == 0)
            {
                error = $"曲を読み込めませんでした（{Bass.LastError}）";
                return null;
            }
            // MixerNonStop は付けない（曲が終わったら読み出しが終わる＝曲の終わりが分かる）
            int resampler = BassMix.CreateMixerStream(rate, 2, BassFlags.Decode | BassFlags.Float);
            if (resampler == 0 || !BassMix.MixerAddChannel(resampler, source, BassFlags.MixerChanNoRampin))
            {
                error = $"曲を変換用のミキサーに追加できませんでした（{Bass.LastError}）";
                if (resampler != 0) Bass.StreamFree(resampler);
                Bass.StreamFree(source);
                return null;
            }
            error = "";
            return new TakeAudioSong(source, resampler, rate);
        }

        // 特訓・演奏速度用。再生周波数を変えるので、速度と一緒に音程も変わる（BASS のときと同じ）
        public bool SetPlaybackRate(double value)
        {
            value = Math.Clamp(value, Song.MinRate, Song.MaxRate);
            if (originalFrequency <= 0) return false;
            if (!Bass.ChannelSetAttribute(source, ChannelAttribute.Frequency, originalFrequency * value)) return false;
            playbackRate = value;
            return true;
        }

        public void SetVolume(float volume)
        {
            gain = Math.Clamp(volume, 0f, 1f);
            if (current != null) current.Gain = gain;
        }

        public bool TryPlay(double startMs, out string error)
        {
            StopCurrent();
            alignSongMs = null;
            resumes = 0;
            wantPlaying = true;
            before = TakeAudioOutput.Engine?.ReadLive() ?? default;
            playedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            return Begin(startMs, out error);
        }

        // 途中で切れた曲を、songMs（今の譜面の位置）に合わせて鳴らし直す
        internal bool TryResume(double songMs)
        {
            if (!wantPlaying || !TakeAudioOutput.IsRunning) return false;
            // 読み込みスレッドがまだファイルを待っている間は、BASS をさわらない（画面まで止まってしまう）
            if (worker is { IsAlive: true }) return false;
            if (!feedFailed && current?.ReadSubmission().State is not (SongSubmissionState.Underrun or SongSubmissionState.Stopped)) return false;
            if (lastResumeTicks != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(lastResumeTicks).TotalMilliseconds < ResumeIntervalMs) return false;
            lastResumeTicks = System.Diagnostics.Stopwatch.GetTimestamp();

            double startMs = Math.Max(0, songMs + ResumeLeadMs * playbackRate);
            if (startMs >= LengthMs) return false;
            Retire();
            alignSongMs = songMs;
            alignTicks = lastResumeTicks;
            if (!Begin(startMs, out string error))
            {
                Console.WriteLine($"[音] 曲を続きから鳴らせませんでした：{error}");
                feedFailed = true;
                return false;
            }
            resumes++;
            Console.WriteLine($"[音] 曲が途中で切れたので、{startMs / 1000.0:0.00} 秒から鳴らし直します");
            return true;
        }

        // 出口のサンプルレートが変わっていたら（出力先が変わった）、変換用のミキサーを作り直す
        private bool MatchRate(out string error)
        {
            error = "";
            int wanted = TakeAudioOutput.SampleRate;
            if (wanted <= 0 || wanted == rate) return true;
            int mixer = BassMix.CreateMixerStream(wanted, 2, BassFlags.Decode | BassFlags.Float);
            if (mixer == 0) { error = Bass.LastError.ToString(); return false; }
            BassMix.MixerRemoveChannel(source);
            Bass.StreamFree(resampler);
            resampler = mixer;
            rate = wanted;
            if (BassMix.MixerAddChannel(resampler, source, BassFlags.MixerChanNoRampin)) return true;
            error = Bass.LastError.ToString();
            return false;
        }

        private bool Begin(double startMs, out string error)
        {
            feedFailed = false;
            attachedTo = null;
            if (!MatchRate(out error)) return false;
            TakeAudioOutput.ShortQueue = true;
            startMs = Math.Max(0, startMs);
            // 変換用ミキサーは、曲を最後まで読むと「終わった」状態になる。先に位置を0に戻して、また読めるようにする
            //   （ミキサーの位置は出した長さを数えるだけ。曲の位置は、この後のシークで決める）
            Bass.ChannelSetPosition(resampler, 0, PositionFlags.Bytes);
            long bytes = Bass.ChannelSeconds2Bytes(source, startMs / 1000.0);
            // MixerReset：変換用ミキサーの中に残っている前の位置の音も捨てる
            if (bytes < 0 || !BassMix.ChannelSetPosition(source, bytes, PositionFlags.Bytes | PositionFlags.MixerReset))
            {
                error = $"曲の位置を {startMs / 1000.0:0.00} 秒に移動できませんでした（{Bass.LastError}）";
                return false;
            }

            var stream = new PcmSongStream(rate, Math.Max(ChunkFrames * 2, rate * RingMs / 1000)) { Gain = gain };
            var cancel = new CancellationTokenSource();
            var thread = new Thread(() => Feed(stream, cancel.Token))
            {
                IsBackground = true,
                Name = "TakeAudio 曲の読み込み",
                Priority = ThreadPriority.AboveNormal,
            };
            current = stream;
            currentStartMs = startMs;
            currentRate = playbackRate;
            lastPositionMs = startMs;
            worker = thread;
            workerStop = cancel;
            thread.Start();
            error = "";
            return true;
        }

        // 読み込みスレッド：曲を変換してリングに書き、空きが無ければ少し待つ。先に少し書いてから出力に登録する
        private void Feed(PcmSongStream stream, CancellationToken cancel)
        {
            float[] chunk = new float[ChunkFrames * 2];
            int pending = 0, offset = 0;
            bool ended = false, attached = false;
            long attachStarted = 0;
            try
            {
                while (!cancel.IsCancellationRequested)
                {
                    TestFeed?.Invoke();
                    if (pending == 0 && !ended)
                    {
                        int got = ReadChunk(chunk);
                        if (got > 0) { pending = got; offset = 0; }
                        else ended = true;
                    }

                    bool progressed = false;
                    if (pending > 0)
                    {
                        int written = stream.WriteFrames(chunk.AsSpan(offset * 2, pending * 2));
                        offset += written;
                        pending -= written;
                        progressed = written > 0;
                    }
                    else if (ended && stream.WriteFrames(ReadOnlySpan<float>.Empty, endOfStream: true) == 0)
                    {
                        // 最後の印（EOF）を書けた。あとは出力に登録されるのを見届けて終わる
                        if (attached) return;
                    }

                    // リングが半分たまったら（または曲の終わりまで書いたら）出力に登録する
                    if (!attached && (pending > 0 && !progressed || ended))
                    {
                        if (attachStarted == 0) attachStarted = Environment.TickCount64;
                        if (TakeAudioOutput.Engine is { } engine)
                        {
                            long frame = AlignedFrame(engine);
                            // 出口を作り直した直後は、再生位置がまだ 0 で、譜面と合わせられない。分かるまで少し待つ
                            if (frame < 0 && alignSongMs != null && Environment.TickCount64 - attachStarted < AlignWaitMs) { Thread.Sleep(2); continue; }
                            stream.StartOutputFrame = frame;
                            attachedTo = engine;
                            attached = stream.SampleRate == TakeAudioOutput.SampleRate && engine.TryStartSong(stream);
                        }
                        if (attached) { }
                        else if (Environment.TickCount64 - attachStarted > AttachTimeoutMs)
                        {
                            Console.WriteLine("[音] TakeAudioEngine に曲を登録できませんでした（前の曲が外れない・出力が止まっている）");
                            feedFailed = true;
                            return;
                        }
                    }

                    // 出力の側で途切れた・止められた曲には、もう書けない
                    if (attached && stream.ReadSubmission().State is SongSubmissionState.Underrun or SongSubmissionState.Stopped)
                        return;
                    if (!progressed) Thread.Sleep(2);
                }
            }
            catch (Exception ex)
            {
                // 読み込みに失敗しても、ゲームは止めない（曲が途切れて、譜面は自分の時計で続く）
                Console.WriteLine($"[音] 曲の読み込みが止まりました：{ex.Message}");
                feedFailed = true;
            }
        }

        // 続きから鳴らすとき、曲の頭（currentStartMs）を出力の何フレーム目に置けば、譜面と合うか。決めないなら -1
        private long AlignedFrame(OutputEngine engine)
        {
            if (alignSongMs is not { } songMs || engine.Clock is not { } clock || !clock.TryRead(out OutputClockReading reading) || reading.Position == 0) return -1;
            double sinceClock = ((double)SongClock.NowQpc100ns() - reading.Qpc100ns) / 10000d;
            double sinceAlign = System.Diagnostics.Stopwatch.GetElapsedTime(alignTicks).TotalMilliseconds;
            double untilStart = (currentStartMs - songMs) / currentRate - sinceAlign;   // 今から何 ms 後に、曲の頭が聞こえてほしいか
            return Math.Max(0, (long)Math.Round(reading.PlayedFrames + (sinceClock + untilStart) * reading.SampleRate / 1000d));
        }

        private unsafe int ReadChunk(float[] chunk)
        {
            int got;
            fixed (float* pointer = chunk)
                got = Bass.ChannelGetData(resampler, (IntPtr)pointer, chunk.Length * sizeof(float));
            int frames = got <= 0 ? 0 : got / (2 * sizeof(float));
            ClampSamples(chunk.AsSpan(0, frames * 2));
            return frames;
        }

        // 曲の波を -1〜1 に収める（はみ出した所は切る。数でない値は 0）
        //   12/6 たけらい「段位道場で途切れた」：Lost One no Goukoku（音の大きい曲）で、BASS がデコード・速さの変換をした波が
        //   ±1 を少しはみ出し、PcmSongStream.WriteFrames が受け付けずに読み込みが止まって、曲がそこで切れていた。
        //   BASS で鳴らすときも、最後に出力するところで ±1 に切られるので、聞こえ方は同じ
        internal static void ClampSamples(Span<float> samples)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                float v = samples[i];
                samples[i] = float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) : 0f;
            }
        }

        // 今どこが聞こえているか（Windows が鳴らした位置から求める）。曲がまだ出力に届いていない・終わったら false
        public bool TryGetPlayingPositionMs(out double positionMs)
        {
            positionMs = lastPositionMs;
            // 出力が止まって時計が古くなったら（先に延ばしてよい長さを過ぎたら）、「再生中」とは言わない。
            //   機器が抜けてから気づくまでの間、止まった位置に譜面を合わせて、譜面まで引き戻されるのを防ぐ
            if (current is not { } stream || TakeAudioOutput.Engine is not { Clock: { } clock } engine || (attachedTo is { } owner && owner != engine)
                || !clock.TryRead(out OutputClockReading reading) || IsStale(reading))
            {
                LastState = current == null ? SongClockState.Interrupted : SongClockState.NotSubmitted;
                return false;
            }
            SongClockResult result = SongClock.Evaluate(stream.ReadSubmission(), reading, SongClock.NowQpc100ns(),
                TakeAudioOutput.MaxExtrapolationMs);
            LastState = result.State;
            if (result.State is not (SongClockState.Playing or SongClockState.BeforeStart)) return false;
            positionMs = currentStartMs + result.SourceMs * currentRate;
            lastPositionMs = positionMs;
            return true;
        }

        private static bool IsStale(OutputClockReading reading) =>
            ((double)SongClock.NowQpc100ns() - reading.Qpc100ns) / 10000d > TakeAudioOutput.MaxExtrapolationMs;

        public bool IsPlaying => TryGetPlayingPositionMs(out _);

        public double PositionMs
        {
            get
            {
                TryGetPlayingPositionMs(out double positionMs);
                return positionMs;
            }
        }

        public void Stop() => StopCurrent();

        private void StopCurrent()
        {
            wantPlaying = false;
            if (current != null)
            {
                WriteSummary();
                TakeAudioOutput.ShortQueue = false;
            }
            Retire();
        }

        // この曲の間の、音の記録をログに残す（短いやり直しは書かない）
        private void WriteSummary()
        {
            double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(playedTicks).TotalSeconds;
            if (seconds < 5 || TakeAudioOutput.Engine is not { } engine) return;
            LiveStats now = engine.ReadLive();
            if (now.Dropouts < before.Dropouts || now.LateWakes < before.LateWakes) before = default;   // 途中で出口を作り直した
            Console.WriteLine($"[音] 曲の再生 {seconds:0}秒：音切れ {now.Dropouts - before.Dropouts}回・曲の鳴らし直し {resumes}回・" +
                $"音のスレッドの遅れ {now.LateWakes - before.LateWakes}回（最大 {now.MaxWakeGapMs:0.#}ms）・" +
                $"先読み {TakeAudioOutput.QueueMs:0.#}ms（元の長さに戻した {now.ShortQueueFallbacks - before.ShortQueueFallbacks}回）・音割れ {now.ClippedSamples - before.ClippedSamples}");
        }

        private void Retire()
        {
            current?.RequestStop();
            current = null;
            if (workerStop != null)
            {
                workerStop.Cancel();
                // シークの前に、読み込みスレッドが BASS を読み終わっているようにする
                worker?.Join(500);
                workerStop.Dispose();
            }
            worker = null;
            workerStop = null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            StopCurrent();
            BassMix.MixerRemoveChannel(source);
            Bass.StreamFree(resampler);
            Bass.StreamFree(source);
        }
    }
}
