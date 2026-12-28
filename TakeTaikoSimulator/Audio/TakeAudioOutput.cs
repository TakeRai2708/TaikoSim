using ManagedBass;
using TakeAudio;

namespace TakeTaikoSimulator.Audio
{
    // TakeAudio（TakeTaiko 独自の音声エンジン）を動かす係
    //   ・OS の音の出口へ直接出す出力を動かす（Windows：WASAPI 共有／Mac・iPhone・iPad：Core Audio／Android：AAudio）
    //   ・メニューの BGM・プレビュー・効果音・打音は、今までどおり BASS のミキサー（デコード専用）に入れて、
    //     出力のたびに音声スレッドがそのミキサーから直接取り出して混ぜる（先にためる仕組みが無いので、遅れは出力の周期ぶんだけ）
    //   ・演奏中の曲だけは、曲の時計（SongClock）が使えるように TakeAudioSong で流す
    // 設定で「TakeAudioEngine」を選んだときだけ AudioManager から使う
    internal static class TakeAudioOutput
    {
        private const int ReadyTimeoutMs = 3000;

        private static OutputEngine? engine;
        private static Thread? thread;
        private static CancellationTokenSource? stop;
        private static bool failureLogged;

        public static OutputEngine? Engine => engine;

        // この OS に出口があるか
        public static bool Supported => OperatingSystem.IsWindowsVersionAtLeast(10) || OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsAndroid();

        // この OS の出口の名前（説明用）
        public static string ApiName => OperatingSystem.IsWindows() ? "WASAPI 共有" : OperatingSystem.IsAndroid() ? "AAudio" : "Core Audio";
        public static OutputInfo? Info { get; private set; }

        // 動いているか（出力が途中で止まったら false）
        public static bool IsRunning => engine is { } e && Info != null && !e.Completion.IsCompleted;

        public static int SampleRate => Info?.SampleRate ?? 0;

        // 曲の時計で、最後に測った時刻から先に延ばしてよい長さ（出力の周期の2倍、5ms以上）
        public static double MaxExtrapolationMs => Math.Max(5.0, (Info?.PeriodMs ?? 10.0) * 2.0);

        // 出力に書いてから聞こえるまでの目安(ms)：出力のキューの長さ＋Windows の音声エンジンの1周期
        //   メニューの曲（BASS のミキサーの中の曲）の再生位置から引く。演奏中の曲は曲の時計を使うので、これは使わない
        //   Core Audio・AAudio は、OS が教えてくれる値をそのまま使う
        public static double LatencyEstimateMs => Info is { LatencyMs: { } measured } ? measured : Info is { } info && info.SampleRate > 0
            ? info.QueueTargetFrames * 1000.0 / info.SampleRate + info.PeriodMs
            : 0;

        // F3 の表示用（短く）
        public static string ShortText => Info is { } info && info.SampleRate > 0
            ? $"周期 {info.PeriodMs:0.##}ms・キュー {info.QueueTargetFrames * 1000.0 / info.SampleRate:0.#}ms{(IsRunning ? "" : "・停止中")}"
            : "停止中";

        public static string Describe()
        {
            if (Info is not { } info) return "TakeAudioEngine（停止）";
            string period = $"{info.PeriodMs:0.##}ms";
            string queue = info.SampleRate > 0 ? $"{info.QueueTargetFrames * 1000.0 / info.SampleRate:0.#}ms" : "?";
            return $"TakeAudioEngine（{info.Api}・周期 {period}・キュー {queue}・{info.SampleRate}Hz{(info.UsingAudioClient3 ? "・低遅延" : "")}）";
        }

        // 出力を始めて、準備ができるまで待つ。だめなら false と理由
        public static bool Start(out string error)
        {
            Stop();
            failureLogged = false;
            if (!Supported)
            {
                error = "この OS では使用できません（Windows 10 以降が必要です）";
                return false;
            }

            OutputEngine output = OperatingSystem.IsWindows() ? new WasapiEngine() : OperatingSystem.IsAndroid() ? new AAudioEngine() : new CoreAudioEngine();
            var cancel = new CancellationTokenSource();
            var worker = new Thread(() =>
            {
                try
                {
                    // 低遅延の共有周期を頼み、キューは実周期の2回分に詰める（tools/takeaudio の測定で一番よかった組み合わせ）
                    switch (output)
                    {
                        case WasapiEngine wasapi: wasapi.Run(cancel.Token, lowLatency: true, trimQueue: true); break;
                        case CoreAudioEngine core: core.Run(cancel.Token, deviceLatencyMs: Platform.MobileHost.PrepareAudio); break;
                        case AAudioEngine android: android.Run(cancel.Token); break;
                    }
                }
                catch (Exception ex)
                {
                    // 例外をスレッドの外に出すとゲームごと落ちるので、ここで止める（Ready・Completion に入っている）
                    if (ex is not OperationCanceledException)
                        Console.WriteLine($"[音] TakeAudioEngine の出力が止まりました：{ex.Message}");
                }
            })
            {
                IsBackground = true,
                Name = "TakeAudio 出力",
                Priority = ThreadPriority.Highest,
            };

            try
            {
                worker.Start();
                if (!output.Ready.Wait(ReadyTimeoutMs))
                {
                    error = "出力の準備が3秒以内に完了しませんでした";
                    cancel.Cancel();
                    worker.Join(1000);
                    cancel.Dispose();
                    return false;
                }
            }
            catch (AggregateException ex)
            {
                error = ex.InnerException?.Message ?? ex.Message;
                cancel.Cancel();
                worker.Join(1000);
                cancel.Dispose();
                return false;
            }

            engine = output;
            thread = worker;
            stop = cancel;
            Info = output.Ready.Result;
            error = "";
            return true;
        }

        // BASS のミキサー（デコード専用）をつなぐ。0 で外す
        public static void SetBus(int mixer)
        {
            engine?.TrySetBus(mixer != 0 ? new BassBus(mixer) : null);
        }

        // アプリが裏に回った・戻った（携帯だけ。画面のスレッドから呼ばれる）
        public static void SetBackground(bool hidden)
        {
            if (hidden) engine?.Pause(); else engine?.Resume();
        }

        // 出力が途中で止まっていたら、1回だけ記録する（毎フレーム呼んでよい）
        public static void CheckHealth()
        {
            if (failureLogged || engine is not { } e || !e.Completion.IsCompleted) return;
            failureLogged = true;
            Exception? failure = e.Completion.Result;
            Console.WriteLine($"[音] TakeAudioEngine が止まっています：{failure?.Message ?? "停止"}");
        }

        public static void Stop()
        {
            engine?.TrySetBus(null);
            if (stop != null)
            {
                stop.Cancel();
                thread?.Join(2000);
                stop.Dispose();
            }
            engine = null;
            thread = null;
            stop = null;
            Info = null;
        }

        // BASS のデコード専用ミキサーから、出力レートのステレオ float をそのまま取り出す
        //   音声スレッドから呼ばれる。割り当てなし
        private sealed class BassBus(int mixer) : IPcmSource
        {
            public unsafe int Read(Span<float> stereo)
            {
                if (stereo.IsEmpty) return 0;
                int got;
                fixed (float* pointer = stereo)
                    got = Bass.ChannelGetData(mixer, (IntPtr)pointer, stereo.Length * sizeof(float));
                if (got <= 0) return 0;
                return got / (2 * sizeof(float));
            }
        }
    }
}
