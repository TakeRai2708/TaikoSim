using ManagedBass;
using ManagedBass.Mix;
using TakeAudio;

namespace TakeTaikoSimulator.Audio
{
    // TakeAudio（TakeTaiko 独自の音声エンジン）を動かす係
    //   ・OS の音の出口へ直接出す出力を動かす（Windows：WASAPI 共有／Mac・iPhone・iPad：Core Audio／Android：AAudio）
    //   ・メニューの BGM・プレビュー・効果音・打音は、今までどおり BASS のミキサー（デコード専用）に入れて、
    //     出力のたびに音声スレッドがそのミキサーから直接取り出して混ぜる（先にためる仕組みが無いので、遅れは出力の周期ぶんだけ）
    //   ・演奏中の曲だけは、曲の時計（SongClock）が使えるように TakeAudioSong で流す
    //   ・見張り役のスレッドが、出力が止まった（機器が抜けた など）・Windows の既定の出力先が変わったのに気づいて、出口だけを作り直す
    //     （12/29。BASS のミキサーと、読み込んだ音はそのまま使う。演奏中の曲は PlayScene が続きから鳴らし直す）
    // 設定で「TakeAudioEngine」を選んだときだけ AudioManager から使う
    internal static class TakeAudioOutput
    {
        private const int ReadyTimeoutMs = 3000;

        private const int WatchMs = 100;            // 止まっていないかを見る間隔
        private const int DefaultDeviceEvery = 10;  // 既定の出力先が変わっていないかは、その 10 回に 1 回（1秒ごと）

        // 動いている出口ひとそろい（作り直すときは、まとめて入れ替える）
        private sealed record Session(OutputEngine Engine, Thread Thread, CancellationTokenSource Cancel, OutputInfo Info);

        private static volatile Session? session;
        private static Thread? watcher;
        private static ManualResetEvent? watcherStop;
        private static volatile string? message;
        private static volatile bool shortQueue;
        private static int busMixer, busRate, outerMixer;

        // 試験用：本物の出口の代わり・既定の出力先の代わり
        internal static Func<OutputEngine>? TestEngine;
        internal static Func<string?>? TestDefaultDevice;

        public static OutputEngine? Engine => session?.Engine;

        // 出口を作り直した回数
        public static int Recoveries { get; private set; }

        // この OS に出口があるか
        public static bool Supported => OperatingSystem.IsWindowsVersionAtLeast(10) || OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsAndroid();

        // この OS の出口の名前（説明用）
        public static string ApiName => OperatingSystem.IsWindows() ? "WASAPI 共有" : OperatingSystem.IsAndroid() ? "AAudio" : "Core Audio";
        public static OutputInfo? Info => session?.Info;

        // 動いているか（出力が途中で止まったら false）
        public static bool IsRunning => session is { } s && !s.Engine.Completion.IsCompleted;

        public static int SampleRate => Info?.SampleRate ?? 0;

        // 曲の時計で、最後に測った時刻から先に延ばしてよい長さ（出力の周期の2倍、5ms以上）
        public static double MaxExtrapolationMs => Math.Max(5.0, (Info?.PeriodMs ?? 10.0) * 2.0);

        // 出力に書いてから聞こえるまでの目安(ms)：出力のキューの長さ＋Windows の音声エンジンの1周期
        //   メニューの曲（BASS のミキサーの中の曲）の再生位置から引く。演奏中の曲は曲の時計を使うので、これは使わない
        //   Core Audio・AAudio は、OS が教えてくれる値をそのまま使う
        public static double LatencyEstimateMs => Info is { LatencyMs: { } measured } ? measured : Info is { } info && info.SampleRate > 0
            ? QueueMs + info.PeriodMs
            : 0;

        // 今、先に書いておく長さ(ms)。演奏中は短くなる
        public static double QueueMs => session is { } s && s.Info.SampleRate > 0
            ? (s.Engine.ReadLive().QueueFrames is > 0 and var frames ? frames : s.Info.QueueTargetFrames) * 1000.0 / s.Info.SampleRate
            : 0;

        // 演奏中だけ、先に書いておく長さを短くする（叩いた音が早く鳴る）。音切れが出たら、エンジンが自分で元の長さに戻す
        public static bool ShortQueue
        {
            get => shortQueue;
            set { shortQueue = value; if (session is { } s) s.Engine.ShortQueue = value; }
        }

        // F3 の表示用（短く）
        public static string ShortText => Info is { } info && info.SampleRate > 0
            ? $"周期 {info.PeriodMs:0.##}ms・先読み {QueueMs:0.#}ms・音切れ {session?.Engine.ReadLive().Dropouts ?? 0}回{(IsRunning ? "" : "・停止中")}"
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
            if (Open(out error) is not { } opened) return false;
            session = opened;
            message = null;
            watcherStop = new ManualResetEvent(false);
            ManualResetEvent stop = watcherStop;
            watcher = new Thread(() => Watch(stop)) { IsBackground = true, Name = "TakeAudio 見張り" };
            watcher.Start();
            return true;
        }

        // 出口を1つ作って、準備ができるまで待つ
        private static Session? Open(out string error)
        {
            if (!Supported && TestEngine == null)
            {
                error = "この OS では使用できません（Windows 10 以降が必要です）";
                return null;
            }

            OutputEngine output = TestEngine?.Invoke()
                ?? (OperatingSystem.IsWindows() ? new WasapiEngine() : OperatingSystem.IsAndroid() ? new AAudioEngine() : (OutputEngine)new CoreAudioEngine());
            output.ShortQueue = shortQueue;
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
                        case ITestEngine test: test.Run(cancel.Token); break;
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
                if (output.Ready.Wait(ReadyTimeoutMs))
                {
                    error = "";
                    return new Session(output, worker, cancel, output.Ready.Result);
                }
                error = "出力の準備が3秒以内に完了しませんでした";
            }
            catch (AggregateException ex)
            {
                error = ex.InnerException?.Message ?? ex.Message;
            }
            cancel.Cancel();
            worker.Join(1000);
            cancel.Dispose();
            return null;
        }

        private static void Close(Session closing)
        {
            closing.Engine.TrySetBus(null);
            closing.Cancel.Cancel();
            closing.Thread.Join(2000);
            closing.Cancel.Dispose();
        }

        // ===== 見張り役 =====

        // 出力が止まった・既定の出力先が変わったら、出口だけを作り直す。できるまで、少しずつ間をあけてくり返す
        private static void Watch(ManualResetEvent stop)
        {
            int turn = 0, moved = 0;
            LiveStats seen = session?.Engine.ReadLive() ?? default;
            while (!stop.WaitOne(WatchMs))
            {
                if (session is not { } current) return;
                // いつ切れたか（画面が止まった記録と照らし合わせるため）。続けて出ても、ログは 0.1 秒に1行まで
                LiveStats live = current.Engine.ReadLive();
                if (live.Dropouts > seen.Dropouts)
                    Console.WriteLine($"[音] 音切れ {live.Dropouts - seen.Dropouts}回（音のスレッドの遅れ {live.LateWakes - seen.LateWakes}回・今までの最大 {live.MaxWakeGapMs:0.#}ms・先読み {QueueMs:0.#}ms）");
                seen = live;
                string? reason = null;
                if (current.Engine.Completion.IsCompleted) reason = "出力が止まった";
                else if (++turn % DefaultDeviceEvery == 0)
                {
                    // 切り替えの途中を拾わないように、2回続けて違ったら変わったとみなす
                    moved = DefaultDevice() is { } id && id != current.Info.EndpointId ? moved + 1 : 0;
                    if (moved >= 2) reason = "既定の出力先が変わった";
                }
                if (reason == null) continue;
                moved = 0;
                if (!Reopen(current, reason, stop)) return;
                seen = default;
            }
        }

        private static string? DefaultDevice()
        {
            if (TestEngine != null) return TestDefaultDevice?.Invoke();
            return OperatingSystem.IsWindowsVersionAtLeast(10) ? WasapiEngine.ReadDefaultEndpointId() : null;   // ほかの OS は、OS が切り替えてくれる
        }

        private static bool Reopen(Session old, string reason, ManualResetEvent stop)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            string detail = old.Engine.Completion is { IsCompleted: true } done && done.Result is { } failure ? failure.Message : old.Info.Api;
            Console.WriteLine($"[音] {reason}ので、出力を作り直します（{detail}）");
            Close(old);
            FreeOuterMixer();
            bool told = false;
            for (int wait = 0; !stop.WaitOne(wait); wait = Math.Min(wait + 500, 2000))
            {
                if (Open(out string error) is not { } opened)
                {
                    if (!told) { message = "音の出力先が見つかりません（つなぐと自動で再開します）"; Console.WriteLine($"[音] まだ出力できません：{error}"); }
                    told = true;
                    continue;
                }
                ConnectBus(opened);
                session = opened;
                opened.Engine.ShortQueue = shortQueue;
                Recoveries++;
                message = "音の出力先が変わったため、出力し直しました";
                Console.WriteLine($"[音] 出力を作り直しました（{System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0}ms）：{Describe()}");
                return true;
            }
            return false;
        }

        // 画面に1回だけ出すお知らせ（無ければ null）
        public static string? TakeMessage()
        {
            string? text = message;
            if (text != null) message = null;
            return text;
        }

        // BASS のミキサー（デコード専用）をつなぐ。0 で外す
        public static void SetBus(int mixer, int rate)
        {
            busMixer = mixer;
            busRate = rate;
            if (session is { } s) ConnectBus(s);
        }

        // 出口のサンプルレートがミキサーと違うとき（作り直した先の機器が違う）は、変換用のミキサーを間に入れる
        private static void ConnectBus(Session target)
        {
            if (busMixer == 0) { target.Engine.TrySetBus(null); return; }
            int rate = target.Info.SampleRate, source = busMixer;
            if (rate != busRate)
            {
                int outer = BassMix.CreateMixerStream(rate, 2, BassFlags.MixerNonStop | BassFlags.Float | BassFlags.Decode);
                if (outer == 0 || !BassMix.MixerAddChannel(outer, busMixer, BassFlags.MixerChanNoRampin))
                {
                    Console.WriteLine($"[音] 変換用のミキサーを用意できませんでした（{Bass.LastError}）");
                    if (outer != 0) Bass.StreamFree(outer);
                    return;
                }
                source = outerMixer = outer;
            }
            target.Engine.TrySetBus(new BassBus(source));
        }

        private static void FreeOuterMixer()
        {
            if (outerMixer == 0) return;
            BassMix.MixerRemoveChannel(busMixer);
            Bass.StreamFree(outerMixer);
            outerMixer = 0;
        }

        // アプリが裏に回った・戻った（携帯だけ。画面のスレッドから呼ばれる）
        public static void SetBackground(bool hidden)
        {
            if (hidden) Engine?.Pause(); else Engine?.Resume();
        }

        public static void Stop()
        {
            // 見張り役を先に止める（作り直している途中と重ならないように）
            watcherStop?.Set();
            watcher?.Join(ReadyTimeoutMs + 3000);
            watcherStop?.Dispose();
            watcher = null;
            watcherStop = null;
            if (session is { } s) Close(s);
            session = null;
            if (outerMixer != 0) FreeOuterMixer();
            busMixer = 0;
            message = null;
        }

        // 試験用の出口（本物の機器が無いところで、止まる・作り直すを試す）
        internal interface ITestEngine { void Run(CancellationToken cancel); }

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
