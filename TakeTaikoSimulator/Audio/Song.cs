using ManagedBass;
using ManagedBass.Mix;
using TakeTaikoSimulator.Diagnostics;

namespace TakeTaikoSimulator.Audio
{
    // 曲1つ分(.tja の WAVE: のファイル)
    // 使い終わったら Dispose() で片付ける
    // ※ Raylib にも「Music」があって名前がぶつかるので「Song」にしている
    //
    // 鳴らし方は2通り(AudioManager.Mixer で決まる)
    //   ・BASS / DirectSound … BASS に直接鳴らしてもらう(今まで通り)
    //   ・WASAPI / ASIO      … ミキサーに入れておいて、一時停止を外して鳴らす(OpenTaiko と同じ)
    public sealed class Song : IDisposable
    {
        // BASSが曲を区別するための番号(0 なら読み込めていない)
        private int handle;
        private readonly double originalFrequency;
        private double playbackRate = 1.0;

        // ミキサーに入れて鳴らしているか(読み込んだときに決まる)
        private readonly bool inMixer;

        // ミキサーのとき：鳴らしている途中か(止めたら false)
        private bool mixerPlaying = false;

        // 曲の長さ(ミリ秒)
        public double LengthMs { get; }

        // TakeAudioEngine で演奏中の曲を鳴らすとき（Load の forPlay）。null なら BASS で鳴らす
        private readonly TakeAudioSong? takeAudio;

        private Song(TakeAudioSong takeAudio)
        {
            this.takeAudio = takeAudio;
            LengthMs = takeAudio.LengthMs;
        }

        // 動画に入れる曲（鳴らさない。Video/VideoAudio.cs）
        private readonly Video.VideoAudio.Track? video;
        private Song(Video.VideoAudio.Track video)
        {
            this.video = video;
            LengthMs = video.LengthMs;
        }

        private Song(int handle, bool inMixer)
        {
            this.handle = handle;
            this.inMixer = inMixer;
            Bass.ChannelGetAttribute(handle, ChannelAttribute.Frequency, out float frequency);
            originalFrequency = frequency;
            LengthMs = Bass.ChannelBytes2Seconds(handle, Bass.ChannelGetLength(handle)) * 1000.0;
        }

        // 曲を読み込む。失敗したら null を返して、理由を error に入れる
        //   デバッグ記録が ON なら、かかった時間を events.csv に書く
        //   forPlay … 演奏画面の曲。TakeAudioEngine のときは、曲の時計が使える TakeAudio で鳴らす
        //             （メニューの BGM・プレビューなどは今までどおり。出力1つにつき TakeAudio の曲は1本だけ）
        public static Song? Load(string path, out string error, bool forPlay = false)
        {
            if (Video.VideoClock.Audio is { } recorder)
            {
                Video.VideoAudio.Track? track = recorder.LoadTrack(path);
                error = track == null ? $"曲を読み込めませんでした：{Path.GetFileName(path)}" : "";
                return track == null ? null : new Song(track);
            }
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            Song? song = forPlay ? LoadForPlay(path, out error) : LoadCore(path, out error);
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            DebugLog.Event("曲の読み込み", song != null
                ? $"{Path.GetFileName(path)}（{song.LengthMs / 1000.0:F1}秒）"
                : $"{Path.GetFileName(path)} を読み込めませんでした：{error}", ms);
            return song;
        }

        private static Song? LoadForPlay(string path, out string error)
        {
            if (AudioManager.IsAvailable && AudioManager.CurrentType == AudioOutputType.TakeAudioEngine
                && TakeAudioOutput.IsRunning && File.Exists(path))
            {
                if (TakeAudioSong.Load(path, out error) is { } precise) return new Song(precise);
                // TakeAudio で読めなかったら、BASS のミキサーで鳴らす（位置は少し粗くなる）
                Console.WriteLine($"[音] 曲を TakeAudio で鳴らせないので BASS のミキサーで鳴らします：{error}");
            }
            return LoadCore(path, out error);
        }

        private static Song? LoadCore(string path, out string error)
        {
            if (!AudioManager.IsAvailable)
            {
                error = $"音声を使用できません：{AudioManager.Status}";
                return null;
            }
            if (!File.Exists(path))
            {
                error = $"曲ファイルが見つかりません：{Path.GetFileName(path)}";
                return null;
            }

            int mixer = AudioManager.Mixer;

            // ----- BASS / DirectSound：今まで通り -----
            if (mixer == 0)
            {
                // Prescan = mp3 の長さや位置を正確にする(読み込みが少し遅くなるかわりにズレにくい)
                int direct = Bass.CreateStream(path, 0, 0, BassFlags.Prescan);
                if (direct == 0)
                {
                    error = $"曲を読み込めませんでした（{Bass.LastError}）";
                    return null;
                }
                error = "";
                return new Song(direct, inMixer: false);
            }

            // ----- WASAPI / ASIO：ミキサーに入れる -----
            // Decode = 自分では鳴らさない(ミキサーが読みに来る)。Float = ミキサーと同じ形
            int stream = Bass.CreateStream(path, 0, 0, BassFlags.Decode | BassFlags.Float | BassFlags.Prescan);
            if (stream == 0)
            {
                error = $"曲を読み込めませんでした（{Bass.LastError}）";
                return null;
            }

            // MixerChanPause = 一時停止の状態で入れておく(Play で外す)
            // MixerChanNoRampin = 鳴り始めをフェードしない(頭がちゃんと聞こえるように)
            if (!BassMix.MixerAddChannel(mixer, stream, BassFlags.MixerChanPause | BassFlags.MixerChanNoRampin))
            {
                error = $"曲をミキサーに追加できませんでした（{Bass.LastError}）";
                Bass.StreamFree(stream);
                return null;
            }

            error = "";
            return new Song(stream, inMixer: true);
        }

        // 今どこが聞こえているか(ミリ秒)
        // ミキサーのときは「ミキサーから出したところ − まだ鳴っていない分(出力の遅延)」
        public double PositionMs
        {
            get
            {
                if (video != null) return video.PositionMs;
                if (takeAudio != null) return takeAudio.PositionMs;
                if (!TryReadPositionMs(out double positionMs)) return 0;
                bool playing = inMixer ? mixerPlaying : Bass.ChannelIsActive(handle) == PlaybackState.Playing;
                return playing ? positionMs - PlaybackLatencyMs : positionMs;
            }
        }

        // F3 の表示用：TakeAudio で鳴らしている曲なら、曲の時計の状態。BASS の曲なら null
        internal string? TakeAudioStateText => takeAudio?.LastStateText;

        // 鳴っている途中か(最後まで鳴り終わったら false)
        public bool IsPlaying => video?.IsPlaying ?? takeAudio?.IsPlaying ?? TryReadPlayingPositionMs(out _);

        internal bool TryGetPlayingPositionMs(out double positionMs)
        {
            if (video != null) { positionMs = video.PositionMs; return video.IsPlaying; }
            if (takeAudio != null) return takeAudio.TryGetPlayingPositionMs(out positionMs);
            if (!TryReadPlayingPositionMs(out positionMs)) return false;
            positionMs -= PlaybackLatencyMs;
            return true;
        }

        private double PlaybackLatencyMs =>
            (inMixer ? AudioManager.OutputLatencyMs : AudioManager.BassOutputLatencyMs) * playbackRate;

        private bool TryReadPlayingPositionMs(out double positionMs)
        {
            positionMs = 0;
            if (handle == 0 || (inMixer ? !mixerPlaying : Bass.ChannelIsActive(handle) != PlaybackState.Playing))
                return false;
            return TryReadPositionMs(out positionMs) && (!inMixer || positionMs < LengthMs);
        }

        private bool TryReadPositionMs(out double positionMs)
        {
            positionMs = 0;
            if (handle == 0) return false;
            long bytes = inMixer ? BassMix.ChannelGetPosition(handle) : Bass.ChannelGetPosition(handle);
            if (bytes < 0) return false;   // BASS は取得失敗を -1 で返す
            positionMs = Bass.ChannelBytes2Seconds(handle, bytes) * 1000.0;
            return double.IsFinite(positionMs) && positionMs >= 0;
        }

        // 特訓（0.5〜1.0倍）・演奏速度（0.5〜2.0倍）用。再生周波数を変えるので、速度と一緒に音程も変わる。
        //   12/28：上限が1.0倍のままで、演奏速度の 1.1〜2.0倍を選んでも曲は元の速さだった（しかも「変えられた」と答えていた）
        public const double MinRate = 0.5, MaxRate = 2.0;
        public bool SetPlaybackRate(double rate)
        {
            if (takeAudio != null) return takeAudio.SetPlaybackRate(rate);
            rate = Math.Clamp(rate, MinRate, MaxRate);
            if (video != null) { video.SetRate(rate); return true; }
            if (handle == 0 || originalFrequency <= 0) return false;
            if (!Bass.ChannelSetAttribute(handle, ChannelAttribute.Frequency, originalFrequency * rate)) return false;
            playbackRate = rate;
            return true;
        }

        // 音量(0〜1)。ミキサーの中の曲も、この設定で混ぜてくれる
        public void SetVolume(float volume)
        {
            if (video != null) { video.SetVolume(volume); return; }
            if (takeAudio != null) { takeAudio.SetVolume(volume); return; }
            if (handle == 0) return;
            Bass.ChannelSetAttribute(handle, ChannelAttribute.Volume, Math.Clamp(volume, 0f, 1f));
        }

        // 途中で切れた曲（読み込みが間に合わなかった・出力先が変わった）を、songMs の位置に合わせて鳴らし直す。
        //   切れていない・まだ鳴らし直せないなら false（TakeAudioEngine の曲だけ）
        internal bool TryResume(double songMs) => takeAudio?.TryResume(songMs) ?? false;

        // 最後まで行ったら頭に戻って、ずっと鳴らすか(リザルト画面などの BGM 用)
        public void SetLoop(bool loop)
        {
            video?.SetLoop(loop);
            if (handle == 0) return;   // TakeAudio の曲（演奏中の曲）はループしない
            Bass.ChannelFlags(handle, loop ? BassFlags.Loop : BassFlags.Default, BassFlags.Loop);
        }

        // startMs の位置から鳴らす
        public void Play(double startMs) => TryPlay(startMs, out _);

        internal bool TryPlay(double startMs, out string error)
        {
            if (video != null) { video.Play(startMs); error = ""; return true; }
            if (takeAudio != null) return takeAudio.TryPlay(startMs, out error);
            if (handle == 0)
            {
                error = "曲が読み込まれていません";
                return false;
            }
            long bytes = Bass.ChannelSeconds2Bytes(handle, Math.Max(0, startMs) / 1000.0);

            // シークに失敗した場合は、古い位置から再生を始めない。
            bool started = bytes >= 0 && (inMixer
                ? BassMix.ChannelSetPosition(handle, bytes) && BassMix.ChannelRemoveFlag(handle, BassFlags.MixerChanPause)
                : Bass.ChannelSetPosition(handle, bytes) && Bass.ChannelPlay(handle));
            if (inMixer) mixerPlaying = started;
            error = started ? "" : Bass.LastError.ToString();
            return started;
        }

        // 止める
        public void Stop()
        {
            if (video != null) { video.Stop(); return; }
            if (takeAudio != null) { takeAudio.Stop(); return; }
            if (handle == 0) return;

            if (!inMixer)
            {
                Bass.ChannelStop(handle);
                return;
            }

            BassMix.ChannelAddFlag(handle, BassFlags.MixerChanPause);
            mixerPlaying = false;
        }

        // 片付け(何回呼んでも大丈夫)
        public void Dispose()
        {
            video?.Dispose();
            takeAudio?.Dispose();
            if (handle == 0) return;
            if (inMixer) BassMix.MixerRemoveChannel(handle);
            Bass.StreamFree(handle);
            handle = 0;
            mixerPlaying = false;
        }
    }
}
