using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static TakeAudio.WasapiNative;

namespace TakeAudio.Probe;

internal static class SelfTests
{
    private const int Rate = 48000;

    internal static void Run()
    {
        (string Name, Action Test)[] tests =
        [
            ("合法な周期へ切り上げ、機器の最短・最長へ丸める", Period),
            ("実周期の2回分を出力レートへ換算し、バッファ容量内に収める", QueueTarget),
            ("待ちタイマーを負の100ns単位に換算し、ゼロへの丸めを防ぐ", TimerUnits),
            ("打音要求を周期内の異なる位置に振り分け、200msの検出区間を保つ", TriggerPhases),
            ("PCMはコピーし、不正な入力と異なるレートを拒否", PcmInput),
            ("出力初期化前の中止と設定エラーを終了通知で識別する", EngineCompletion),
            ("2声の混合・ゲイン・クリッピング", Mix),
            ("WASAPI書き込みの確定と失敗時の打音通知", RenderCommitAndClose),
            ("曲PCMをリングで折り返し、打音と混ぜて書き込み後に曲位置を公開", StreamedSongMix),
            ("開始前の無音とEOF、途中の曲PCM不足を区別", SongEndAndUnderrun),
            ("曲PCMの不正入力、レート不一致、二重登録を拒否", SongInput),
            ("曲PCMを出力する間に割り当てが発生しない", SongRenderAllocation),
            ("出力の時計を1組で公開し、読み書きで割り当てが発生しない", OutputClockPublish),
            ("再生位置から曲の位置へ換算し、曲の前・再生中・終わり・途切れを区別", SongClockMapping),
            ("時刻を先に延ばす量に上限をつけ、QPCを100ns単位へ換算", SongClockExtrapolation),
            ("止めた曲は次のブロックから鳴らさず外れ、次の曲を登録できる", SongStopAndReplace),
            ("つないだ外部音源を混ぜ、失敗したら外す。曲の音量はすぐ効き、割り当ては0", BusAndSongGain),
            ("曲の頭を、決めた出力フレームに置く。過ぎていたら曲を飛ばして合わせる", SongStartFrame),
            ("短い先読みは演奏中だけ。止まったら1秒だけ元に戻し、何度も切れる機器ではやめる", ShortQueuePolicy),
            ("再生位置の遅れから音切れを数え、位置の揺れと時計の差は数えない", DropoutDetection),
            ("固定ゲインでミックスのクリッピングを防ぐ", MixHeadroom),
            ("ブロック境界をまたぐ再生・終了・無音", Continuation),
            ("短い音のループと同時発音上限", LoopAndVoiceLimit),
            ("満杯のキューを拒否して読み出し位置の折り返し後に再使用", QueueWrap),
            ("2つの書き込み元と1つの読み出し先で要求を失わない", ConcurrentQueue),
            ("レンダーを1万回繰り返した後の割り当ては0バイト", Allocation),
            ("出力形式の交渉と WAVEFORMATEXTENSIBLE の検証", Format),
            ("float 5.1の前方2chへの出力と、PCM16モノラルへの変換", ConvertFormat),
            ("2つのバックエンドに渡す合成音が同じPCM", Signal),
            ("PCMの打音を周波数と減衰で照合し、別音と偽ピークを除く", Detection),
            ("再生とループバックの機器IDが異なるか不明なら拒否", EndpointMatch),
            ("打音要求は25msまで受理し、超過時に試行を無効化", TriggerTiming),
            ("COM vtable の継承とスロット配置", Abi),
        ];

        foreach ((string name, Action test) in tests)
        {
            test();
            Console.WriteLine($"PASS {name}");
        }
        Console.WriteLine($"{tests.Length}/{tests.Length} PASS");
    }

    private static void Period()
    {
        Equal(144u, SelectPeriod(48000, 16, 48, 480));
        Equal(144u, SelectPeriod(44100, 16, 48, 480));
        Equal(192u, SelectPeriod(48000, 48, 192, 480));
        Equal(96u, SelectPeriod(48000, 16, 48, 96));
        Equal(128u, SelectPeriod(48000, 16, 49, 135));
        Equal(480u, SelectPeriod(48000, 480, 480, 480));
        Throws<InvalidOperationException>(() => SelectPeriod(48000, 0, 48, 480));
        Throws<InvalidOperationException>(() => SelectPeriod(48000, 16, 49, 55));
    }

    private static void QueueTarget()
    {
        var period = new SharedEnginePeriod(48000, 480);
        Equal(10.0, period.Milliseconds);
        Equal(960u, period.TwoPeriodsInFrames(48000, 1056));
        Equal(900u, period.TwoPeriodsInFrames(48000, 900));
        Equal(882u, period.TwoPeriodsInFrames(44100, 1056));
        Equal(3u, new SharedEnginePeriod(44100, 1).TwoPeriodsInFrames(48000, 100));
    }

    private static void TimerUnits()
    {
        Equal(-1L, MeasurementTimer.RelativeDueTime(1, 1_000_000_000));
        Equal(-1L, MeasurementTimer.RelativeDueTime(10, 100_000_000));
        Equal(-2L, MeasurementTimer.RelativeDueTime(11, 100_000_000));
        Equal(-10_000L, MeasurementTimer.RelativeDueTime(10_000, 10_000_000));
        Equal(-2_500_000L, MeasurementTimer.RelativeDueTime(500_000, 2_000_000));
    }

    private static void TriggerPhases()
    {
        const long frequency = 10_000_000;
        const long ticksPerMs = frequency / 1000;
        var offsets = new HashSet<long>();
        long previous = 0;
        for (int i = 0; i < 20; i++)
        {
            long ticks = ProbeSignal.TriggerTicks(i, frequency);
            long offset = ticks - (i + 1) * frequency / ProbeSignal.ClicksPerSecond;
            True(offset >= 0 && offset <= 19 * ticksPerMs && offsets.Add(offset));
            True(ticks - previous >= 225 * ticksPerMs);
            previous = ticks;
        }
        Equal(20, offsets.Count);
    }

    private static void PcmInput()
    {
        float[] data = [0.25f, -0.5f];
        var clip = new PcmClip(Rate, data);
        data[0] = 0;
        Equal(0.25f, clip.Samples[0]);
        Throws<ArgumentException>(() => new PcmClip(Rate, [float.NaN, 0]));
        Throws<ArgumentException>(() => new PcmClip(Rate, [0, float.PositiveInfinity]));
        Throws<ArgumentException>(() => new PcmClip(Rate, [0, -1.5f]));
        Throws<ArgumentException>(() => new PcmClip(Rate, [0]));
        var mixer = new PcmMixer(Rate);
        Throws<ArgumentException>(() => mixer.TryPlay(new PcmClip(44100, [0, 0]), 1, false, null));
        Throws<ArgumentOutOfRangeException>(() => mixer.TryPlay(clip, float.NaN, false, null));
    }

    private static void Mix()
    {
        var mixer = new PcmMixer(Rate);
        var marker = new PlaybackMarker();
        var second = new PlaybackMarker();
        True(mixer.TryPlay(new PcmClip(Rate, [0.75f, -0.875f]), 1, false, marker));
        True(mixer.TryPlay(new PcmClip(Rate, [0.75f, -0.75f]), 0.5f, false, second));
        long now = Stopwatch.GetTimestamp();
        Span<float> output = stackalloc float[2];
        Equal(2, mixer.Render(output, 480, new ClockSample(100, 1000)));
        Samples([1, -1], output);
        True(marker.Point == null);
        mixer.CommitRender();
        RenderPoint first = marker.Point!.Value;
        Equal(480L, first.SubmittedFrame);
        True(now <= first.RenderTicks && first.EnqueuedTicks <= first.RenderTicks);
        True(first.SubmittedTicks >= first.RenderTicks);
        Equal(new ClockSample(100, 1000), first.Clock);
        Equal(480L, second.Point!.Value.SubmittedFrame);

        True(mixer.TryPlay(new PcmClip(Rate, [0.75f, -0.75f]), 0.5f, false, null));
        mixer.Render(output, 481, default);
        Samples([0.375f, -0.375f], output);
    }

    private static void EngineCompletion()
    {
        var cancelled = new WasapiEngine();
        Throws<OperationCanceledException>(() => cancelled.Run(new CancellationToken(canceled: true)));
        True(cancelled.Ready.IsCanceled && cancelled.Completion.Result == null);

        var invalid = new WasapiEngine();
        Throws<ArgumentOutOfRangeException>(() => invalid.Run(CancellationToken.None, outputGain: float.NaN));
        True(invalid.Ready.Exception?.InnerException is ArgumentOutOfRangeException);
        True(invalid.Completion.Result is ArgumentOutOfRangeException);
    }

    private static void RenderCommitAndClose()
    {
        var mixer = new PcmMixer(Rate);
        var clip = new PcmClip(Rate, [0.5f, -0.5f]);
        var submitted = new PlaybackMarker();
        var uncommitted = new PlaybackMarker();
        var queued = new PlaybackMarker();
        Span<float> output = stackalloc float[2];

        True(mixer.TryPlay(clip, 1, false, submitted));
        mixer.Render(output, 0, default);
        True(submitted.Point == null && !submitted.OutputStopped);
        mixer.CommitRender();
        True(submitted.Point != null && !submitted.OutputStopped);

        True(mixer.TryPlay(clip, 1, false, uncommitted));
        mixer.Render(output, 1, default);
        True(mixer.TryPlay(clip, 1, false, queued));
        mixer.Close();
        True(uncommitted.Point == null && uncommitted.OutputStopped);
        True(queued.Point == null && queued.OutputStopped);
        True(submitted.Point != null && !submitted.OutputStopped);
        True(!mixer.TryPlay(clip, 1, false, null));
    }

    private static void MixHeadroom()
    {
        var mixer = new PcmMixer(Rate, outputGain: 0.5f);
        var clip = new PcmClip(Rate, [0.75f, -0.75f]);
        True(mixer.TryPlay(clip, 1, false, null));
        True(mixer.TryPlay(clip, 1, false, null));
        Span<float> output = stackalloc float[2];
        Equal(0, mixer.Render(output, 0, default));
        Samples([0.75f, -0.75f], output);
    }

    private static void StreamedSongMix()
    {
        foreach (int rate in new[] { 44100, Rate, 96000 })
        {
            var mixer = new PcmMixer(rate);
            var source = new PcmSongStream(rate, 3, sourceStartFrame: 100);
            var marker = new PlaybackMarker();
            Span<float> output = new float[8];
            Equal(3, source.WriteFrames([0.125f, -0.125f, 0.25f, -0.25f, 0.375f, -0.375f, 0.5f, -0.5f]));
            Equal(0, source.WriteFrames([0.5f, -0.5f]));
            True(mixer.TryStartSong(source));
            True(mixer.TryPlay(new PcmClip(rate, [0.125f, -0.125f]), 1, false, marker));

            Equal(0, mixer.Render(output[..4], 480, default));
            Samples([0.25f, -0.25f, 0.25f, -0.25f], output[..4]);
            Equal(new SongSubmission(100, null, 0, SongSubmissionState.Waiting), source.ReadSubmission());
            True(marker.Point == null);
            mixer.CommitRender();
            Equal(new SongSubmission(100, 480, 2, SongSubmissionState.Submitting), source.ReadSubmission());
            Equal(480L, marker.Point!.Value.SubmittedFrame);

            Equal(2, source.WriteFrames([0.5f, -0.5f, 0.625f, -0.625f], endOfStream: true));
            mixer.Render(output, 482, default);
            Samples([0.375f, -0.375f, 0.5f, -0.5f, 0.625f, -0.625f, 0, 0], output);
            Equal(2L, source.ReadSubmission().SubmittedFrames);
            mixer.CommitRender();
            Equal(new SongSubmission(100, 480, 5, SongSubmissionState.EndOfStream), source.ReadSubmission());

            mixer.Render(output, 486, default);
            mixer.CommitRender();
            Samples([0, 0, 0, 0, 0, 0, 0, 0], output);
            mixer.Close();
            Equal(new SongSubmission(100, 480, 5, SongSubmissionState.EndOfStream), source.ReadSubmission());
        }
    }

    private static void SongStartFrame()
    {
        static float[] Ramp(int frames) => Enumerable.Range(0, frames * 2).Select(i => (i / 2 + 1) / 64f).ToArray();
        Span<float> output = new float[8];

        // まだ先：無音で待って、ブロックの途中から始まる
        var mixer = new PcmMixer(Rate);
        var source = new PcmSongStream(Rate, 16) { StartOutputFrame = 106 };
        Equal(16, source.WriteFrames(Ramp(16)));
        True(mixer.TryStartSong(source));
        mixer.Render(output, 100, default); mixer.CommitRender();
        Samples([0, 0, 0, 0, 0, 0, 0, 0], output);
        Equal(new SongSubmission(0, null, 0, SongSubmissionState.Waiting), source.ReadSubmission());
        mixer.Render(output, 104, default); mixer.CommitRender();
        Samples([0, 0, 0, 0, 1 / 64f, 1 / 64f, 2 / 64f, 2 / 64f], output);
        Equal(new SongSubmission(0, 106, 2, SongSubmissionState.Submitting), source.ReadSubmission());
        mixer.Render(output, 108, default); mixer.CommitRender();
        Samples([3 / 64f, 3 / 64f, 4 / 64f, 4 / 64f, 5 / 64f, 5 / 64f, 6 / 64f, 6 / 64f], output);

        // もう過ぎている：その分を飛ばす。曲の時計は、決めたフレームから数える
        mixer = new PcmMixer(Rate);
        source = new PcmSongStream(Rate, 16) { StartOutputFrame = 95 };
        Equal(16, source.WriteFrames(Ramp(16)));
        True(mixer.TryStartSong(source));
        mixer.Render(output, 100, default); mixer.CommitRender();
        Samples([6 / 64f, 6 / 64f, 7 / 64f, 7 / 64f, 8 / 64f, 8 / 64f, 9 / 64f, 9 / 64f], output);
        Equal(new SongSubmission(0, 95, 9, SongSubmissionState.Submitting), source.ReadSubmission());

        // 飛ばせるだけ書けていない：頭から鳴らす（ズレは演奏画面が合わせる）
        mixer = new PcmMixer(Rate);
        source = new PcmSongStream(Rate, 16) { StartOutputFrame = 10 };
        Equal(16, source.WriteFrames(Ramp(16)));
        True(mixer.TryStartSong(source));
        mixer.Render(output, 100, default); mixer.CommitRender();
        Samples([1 / 64f, 1 / 64f, 2 / 64f, 2 / 64f, 3 / 64f, 3 / 64f, 4 / 64f, 4 / 64f], output);
        Equal(new SongSubmission(0, 100, 4, SongSubmissionState.Submitting), source.ReadSubmission());
    }

    private static void ShortQueuePolicy()
    {
        static uint After(QueuePolicy policy, int wakes)
        {
            uint target = 0;
            for (int i = 0; i < wakes; i++) target = policy.Next(true);
            return target;
        }
        var policy = new QueuePolicy(480, 960, 1056);
        Equal(960u, policy.Next(false));
        Equal(480u, policy.Next(true));
        policy.OnEmpty();                        // 1周期分のときは、空になるのがふつう
        Equal(480u, policy.Next(true));
        policy.OnStall();                        // 長く止まった：多めに書いて、少ししたら短く戻る
        Equal(960u, policy.Next(true));
        policy.OnEmpty();
        Equal(960u, After(policy, QueuePolicy.RestWakes - 2));
        Equal(480u, policy.Next(true));
        for (int song = 0; song < 3; song++)
        {
            policy.Next(false);
            Equal(480u, policy.Next(true));      // 次の曲でもう一度
            policy.OnDropout();
            Equal(480u, After(policy, QueuePolicy.RestWakes));
            policy.OnDropout();
            Equal(480u, After(policy, QueuePolicy.RestWakes));
            policy.OnDropout();
            Equal(960u, After(policy, QueuePolicy.RestWakes * 3));   // 1曲に3回切れたら、その曲は戻したまま
        }
        policy.Next(false);
        Equal(960u, policy.Next(true));          // 3曲だめなら、もう短くしない
        policy.Next(false);
        policy.OnDropout();
        Equal(1056u, policy.Next(false));        // 2周期分でも切れたら、いっぱいに

        policy = new QueuePolicy(480, 960, 1056);
        policy.Next(false); policy.OnEmpty();
        Equal(1056u, policy.Next(false));
        policy = new QueuePolicy(0, 960, 1056);  // 周期が分からない機器
        Equal(960u, policy.Next(true));
    }

    private static void DropoutDetection()
    {
        // 10ms ごとに読む。jitter：位置の読みの揺れ(ms)、drift：時計の進み方の違い、stops：止まった所（何回目に何 ms）
        static int Count(int reads, Func<int, double> jitter, double drift, params (int At, double Ms)[] stops)
        {
            var detector = new DropoutDetector(48000, 10);
            int found = 0;
            for (int i = 0; i < reads; i++)
            {
                double time = i * 10, played = time * (1 + drift) - stops.Where(s => i >= s.At).Sum(s => s.Ms) + jitter(i) + 100;
                if (detector.Add((ulong)(played * 48), (ulong)(time * 10000))) found++;
            }
            return found;
        }
        Equal(0, Count(60000, _ => 0, 0));
        Equal(0, Count(60000, i => i % 2 == 0 ? 0 : -9.9, 0));        // 1周期ずつ揺れる機器
        Equal(0, Count(60000, _ => 0, 0.0002)); Equal(0, Count(60000, _ => 0, -0.0002));
        Equal(1, Count(1000, _ => 0, 0, (500, 10)));
        Equal(1, Count(1000, _ => 0, 0, (500, 16), (501, 0), (503, 12)));   // 1回の停止が、2段に分かれて見えても1回
        Equal(3, Count(3000, i => i % 3, -0.0002, (500, 10), (900, 20), (2000, 10)));
    }

    private static void SongEndAndUnderrun()
    {
        Span<float> output = stackalloc float[4];
        var mixer = new PcmMixer(Rate);
        var source = new PcmSongStream(Rate, 4);
        True(mixer.TryStartSong(source));
        mixer.Render(output, 100, default);
        mixer.CommitRender();
        Samples([0, 0, 0, 0], output);
        Equal(new SongSubmission(0, null, 0, SongSubmissionState.Waiting), source.ReadSubmission());

        Equal(2, source.WriteFrames([0.125f, 0.25f, 0.375f, 0.5f]));
        mixer.Render(output, 102, default);
        mixer.CommitRender();
        Equal(1, source.WriteFrames([0.625f, 0.75f]));
        mixer.Render(output, 104, default);
        Samples([0.625f, 0.75f, 0, 0], output);
        Equal(new SongSubmission(0, 102, 2, SongSubmissionState.Submitting), source.ReadSubmission());
        mixer.CommitRender();
        Equal(new SongSubmission(0, 102, 3, SongSubmissionState.Underrun), source.ReadSubmission());
        Equal(0, source.WriteFrames([0.625f, 0.75f]));
        mixer.Render(output, 106, default);
        mixer.CommitRender();
        Samples([0, 0, 0, 0], output);

        var emptyMixer = new PcmMixer(Rate);
        var empty = new PcmSongStream(Rate, 4);
        Equal(0, empty.WriteFrames([], endOfStream: true));
        True(emptyMixer.TryStartSong(empty));
        emptyMixer.Render(output, 300, default);
        emptyMixer.CommitRender();
        Equal(new SongSubmission(0, null, 0, SongSubmissionState.EndOfStream), empty.ReadSubmission());

        var failedMixer = new PcmMixer(Rate);
        var failed = new PcmSongStream(Rate, 4, sourceStartFrame: 25);
        True(failedMixer.TryStartSong(failed));
        Equal(4, failed.WriteFrames([0.125f, -0.125f, 0.25f, -0.25f, 0.375f, -0.375f, 0.5f, -0.5f]));
        failedMixer.Render(output, 400, default);
        failedMixer.CommitRender();
        failedMixer.Render(output, 402, default);
        failedMixer.Close(); // 最後のブロックは ReleaseBuffer 失敗を想定して確定しない。
        Equal(new SongSubmission(25, 400, 2, SongSubmissionState.Stopped), failed.ReadSubmission());
        Equal(0, failed.WriteFrames([0.625f, 0.75f]));
    }

    private static void SongInput()
    {
        Throws<ArgumentOutOfRangeException>(() => new PcmSongStream(0, 1));
        Throws<ArgumentOutOfRangeException>(() => new PcmSongStream(Rate, 0));
        Throws<ArgumentOutOfRangeException>(() => new PcmSongStream(Rate, 1, sourceStartFrame: -1));
        var source = new PcmSongStream(Rate, 1);
        Throws<ArgumentException>(() => source.WriteFrames([1]));
        Throws<ArgumentException>(() => source.WriteFrames([0.25f, float.NaN]));
        Throws<ArgumentException>(() => new PcmMixer(44100).TryStartSong(source));
        True(new PcmMixer(Rate).TryStartSong(source));
        True(!new PcmMixer(Rate).TryStartSong(source));
        var engine = new WasapiEngine();
        True(!engine.TryStartSong(new PcmSongStream(Rate, 1)));

        var partial = new PcmSongStream(Rate, 1);
        var mixer = new PcmMixer(Rate);
        Span<float> frame = stackalloc float[2];
        True(mixer.TryStartSong(partial));
        Equal(1, partial.WriteFrames([0.25f, -0.25f, 0.5f, -0.5f], endOfStream: true));
        mixer.Render(frame, 0, default);
        mixer.CommitRender();
        Equal(new SongSubmission(0, 0, 1, SongSubmissionState.Submitting), partial.ReadSubmission());
        Equal(1, partial.WriteFrames([0.5f, -0.5f], endOfStream: true));
        mixer.Render(frame, 1, default);
        mixer.CommitRender();
        Equal(new SongSubmission(0, 0, 2, SongSubmissionState.EndOfStream), partial.ReadSubmission());
    }

    private static void SongRenderAllocation()
    {
        var mixer = new PcmMixer(Rate);
        var source = new PcmSongStream(Rate, 3);
        True(mixer.TryStartSong(source));
        Span<float> input = stackalloc float[4] { 0.25f, -0.25f, 0.5f, -0.5f };
        Span<float> output = stackalloc float[4];
        for (int i = 0; i < 100; i++)
        {
            source.WriteFrames(input);
            mixer.Render(output, i * 2, default);
            mixer.CommitRender();
        }
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 100; i < 10100; i++)
        {
            source.WriteFrames(input);
            mixer.Render(output, i * 2, default);
            mixer.CommitRender();
        }
        Equal(0L, GC.GetAllocatedBytesForCurrentThread() - start);
        Equal(20200L, source.ReadSubmission().SubmittedFrames);
    }

    private static void OutputClockPublish()
    {
        var clock = new OutputClock(Rate, 384000);
        True(!clock.TryRead(out _));
        clock.Publish(3840, 123456789);
        True(clock.TryRead(out OutputClockReading reading));
        Equal(new OutputClockReading(Rate, 384000, 3840, 123456789), reading);
        Equal(480d, reading.PlayedFrames);
        Throws<ArgumentOutOfRangeException>(() => new OutputClock(0, 1));
        Throws<ArgumentOutOfRangeException>(() => new OutputClock(Rate, 0));

        for (int i = 0; i < 100; i++) { clock.Publish((ulong)i, (ulong)i); clock.TryRead(out _); }
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) { clock.Publish((ulong)i * 8, (ulong)i); clock.TryRead(out _); }
        Equal(0L, GC.GetAllocatedBytesForCurrentThread() - start);
    }

    private static void SongClockMapping()
    {
        // 48kHz、時計は8単位/フレーム。曲の100フレーム目から、出力の480フレーム目に書き始めた。
        const ulong freq = 384000, qpc = 1_000_000;
        OutputClockReading At(double playedFrames) => new(Rate, freq, (ulong)Math.Round(playedFrames * 8), qpc);
        var playing = new SongSubmission(100, 480, 960, SongSubmissionState.Submitting);

        True(SongClock.Evaluate(new SongSubmission(100, null, 0, SongSubmissionState.Waiting), At(900), qpc, 20).State == SongClockState.NotSubmitted);
        True(SongClock.Evaluate(playing, new OutputClockReading(Rate, 0, 0, qpc), qpc, 20).State == SongClockState.NotSubmitted);

        SongClockResult before = SongClock.Evaluate(playing, At(400), qpc, 20);
        True(before.State == SongClockState.BeforeStart);
        Equal(20d, before.SourceFrame);                       // 先頭の80フレーム前

        SongClockResult head = SongClock.Evaluate(playing, At(480), qpc, 20);
        True(head.State == SongClockState.Playing);
        Equal(100d, head.SourceFrame);

        SongClockResult middle = SongClock.Evaluate(playing, At(480 + 480), qpc, 20);
        True(middle.State == SongClockState.Playing);
        Equal(580d, middle.SourceFrame);
        Equal(580 * 1000d / Rate, middle.SourceMs);

        // 書いた範囲を再生し終わったときの扱い
        Equal(new SongClockResult(SongClockState.Playing, 1060, Rate), SongClock.Evaluate(playing, At(480 + 2000), qpc, 20));
        Equal(new SongClockResult(SongClockState.Finished, 1060, Rate),
            SongClock.Evaluate(playing with { State = SongSubmissionState.EndOfStream }, At(480 + 2000), qpc, 20));
        Equal(new SongClockResult(SongClockState.Interrupted, 1060, Rate),
            SongClock.Evaluate(playing with { State = SongSubmissionState.Underrun }, At(480 + 2000), qpc, 20));
        Equal(new SongClockResult(SongClockState.Interrupted, 1060, Rate),
            SongClock.Evaluate(playing with { State = SongSubmissionState.Stopped }, At(480 + 2000), qpc, 20));
        // 止めても、書いた範囲の中を再生している間は曲の位置を返す（もう鳴っている分）
        True(SongClock.Evaluate(playing with { State = SongSubmissionState.Stopped }, At(900), qpc, 20).State == SongClockState.Playing);

        foreach (int rate in new[] { 44100, 96000 })
        {
            var reading = new OutputClockReading(rate, (ulong)rate, (ulong)rate * 2, qpc); // 2秒再生済み
            SongClockResult r = SongClock.Evaluate(new SongSubmission(0, rate, (long)rate * 10, SongSubmissionState.Submitting), reading, qpc, 20);
            Equal(1000d, r.SourceMs);
        }
    }

    private static void SongClockExtrapolation()
    {
        const ulong qpc = 50_000_000;
        var submission = new SongSubmission(0, 0, Rate * 10, SongSubmissionState.Submitting);
        var reading = new OutputClockReading(Rate, Rate, Rate, qpc);      // 1秒再生済み
        Equal(1000d, SongClock.Evaluate(submission, reading, qpc, 20).SourceMs);
        Equal(1005d, SongClock.Evaluate(submission, reading, qpc + 50_000, 20).SourceMs);   // 5ms後
        Equal(1020d, SongClock.Evaluate(submission, reading, qpc + 1_000_000, 20).SourceMs); // 100ms後でも上限20ms
        Equal(1000d, SongClock.Evaluate(submission, reading, qpc - 10_000, 20).SourceMs);   // 測った時刻より前は延ばさない
        Equal(1000d, SongClock.Evaluate(submission, reading, qpc + 50_000, -1).SourceMs);

        Equal(0UL, SongClock.ToQpc100ns(0, 10_000_000));
        Equal(12_345UL, SongClock.ToQpc100ns(12_345, 10_000_000));
        Equal(20_000_000UL + 3_333_333UL, SongClock.ToQpc100ns(7, 3));
        Equal(10_000_000UL * 100_000, SongClock.ToQpc100ns(3_579_545L * 100_000, 3_579_545)); // 大きな値で桁あふれしない
        True(SongClock.NowQpc100ns() > 0);
    }

    private static void SongStopAndReplace()
    {
        Span<float> output = stackalloc float[4];
        var mixer = new PcmMixer(Rate);
        var first = new PcmSongStream(Rate, 8, sourceStartFrame: 10);
        True(mixer.TryStartSong(first));
        Equal(4, first.WriteFrames([0.125f, 0.125f, 0.25f, 0.25f, 0.375f, 0.375f, 0.5f, 0.5f]));
        mixer.Render(output, 100, default);
        mixer.CommitRender();
        Samples([0.125f, 0.125f, 0.25f, 0.25f], output);

        var second = new PcmSongStream(Rate, 8);
        True(!mixer.TryStartSong(second));          // 1本目が鳴っている間は登録できない
        first.RequestStop();
        True(!mixer.TryStartSong(second));          // 外れるのは次のブロック
        mixer.Render(output, 102, default);
        Samples([0, 0, 0, 0], output);              // 止めたブロックから鳴らさない
        mixer.CommitRender();
        Equal(new SongSubmission(10, 100, 2, SongSubmissionState.Stopped), first.ReadSubmission());
        Equal(0, first.WriteFrames([0.5f, 0.5f]));

        True(mixer.TryStartSong(second));
        Equal(2, second.WriteFrames([0.75f, 0.75f, 0.875f, 0.875f], endOfStream: true));
        mixer.Render(output, 104, default);
        mixer.CommitRender();
        Samples([0.75f, 0.75f, 0.875f, 0.875f], output);
        Equal(new SongSubmission(0, 104, 2, SongSubmissionState.EndOfStream), second.ReadSubmission());
        Equal(new SongSubmission(10, 100, 2, SongSubmissionState.Stopped), first.ReadSubmission()); // 前の曲の記録は変わらない

        // 最後まで鳴った曲も外れるので、同じ出力で次の曲を鳴らせる
        var third = new PcmSongStream(Rate, 8);
        True(mixer.TryStartSong(third));
        True(!mixer.TryStartSong(new PcmSongStream(Rate, 8)));

        // 書く前に止めた曲は、1フレームも書かずに Stopped になる
        third.RequestStop();
        mixer.Render(output, 106, default);
        mixer.CommitRender();
        Equal(new SongSubmission(0, null, 0, SongSubmissionState.Stopped), third.ReadSubmission());
        True(mixer.TryStartSong(new PcmSongStream(Rate, 8)));

        // 書き込みを確定できなかったブロック（ReleaseBuffer 失敗）の後に閉じると Stopped
        var closing = new PcmMixer(Rate);
        var last = new PcmSongStream(Rate, 8);
        True(closing.TryStartSong(last));
        last.WriteFrames([0.25f, 0.25f, 0.25f, 0.25f]);
        closing.Render(output, 0, default);
        closing.Close();
        Equal(new SongSubmission(0, null, 0, SongSubmissionState.Stopped), last.ReadSubmission());
    }

    private sealed class ConstantSource(float value, int framesPerRead) : IPcmSource
    {
        public int Calls;
        public bool Throw;
        public int Read(Span<float> stereo)
        {
            Calls++;
            if (Throw) throw new InvalidOperationException("テスト用の失敗");
            int frames = Math.Min(framesPerRead, stereo.Length / 2);
            stereo[..(frames * 2)].Fill(value);
            stereo[(frames * 2)..].Fill(float.NaN);   // 埋めなかった所は使われない
            return frames;
        }
    }

    private static void BusAndSongGain()
    {
        Span<float> output = stackalloc float[8];
        var mixer = new PcmMixer(Rate, maxBlockFrames: 3);     // 4フレームのブロックを3フレームずつ読む
        var bus = new ConstantSource(0.25f, 2);
        mixer.SetBus(bus);
        var song = new PcmSongStream(Rate, 8) { Gain = 0.5f };
        True(mixer.TryStartSong(song));
        Equal(4, song.WriteFrames([0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f]));
        mixer.Render(output, 0, default);
        mixer.CommitRender();
        // 1回目の読み出し(3フレーム分)で2フレーム、2回目(1フレーム分)で1フレームを外部音源が埋める
        Samples([0.5f, 0.5f, 0.5f, 0.5f, 0.25f, 0.25f, 0.5f, 0.5f], output);
        Equal(2, bus.Calls);

        song.Gain = float.NaN;
        Equal(0f, song.Gain);
        song.Gain = 2f;
        Equal(1f, song.Gain);

        bus.Throw = true;
        mixer.Render(output, 4, default);   // 外部音源が失敗しても例外を出さない
        mixer.CommitRender();
        Equal(1L, mixer.BusFailures);
        bus.Throw = false;
        int calls = bus.Calls;
        mixer.Render(output, 8, default);
        mixer.CommitRender();
        Equal(calls, bus.Calls);            // 外れたので、もう呼ばれない
        Samples([0, 0, 0, 0, 0, 0, 0, 0], output);

        var steady = new PcmMixer(Rate, maxBlockFrames: 4);
        steady.SetBus(new ConstantSource(0.125f, 4));
        for (int i = 0; i < 100; i++) { steady.Render(output, i * 4, default); steady.CommitRender(); }
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 100; i < 10100; i++) { steady.Render(output, i * 4, default); steady.CommitRender(); }
        Equal(0L, GC.GetAllocatedBytesForCurrentThread() - start);
        Samples([0.125f, 0.125f, 0.125f, 0.125f, 0.125f, 0.125f, 0.125f, 0.125f], output);
    }

    private static void Continuation()
    {
        var mixer = new PcmMixer(Rate);
        True(mixer.TryPlay(new PcmClip(Rate, [1, -1, 0.5f, -0.5f, 0.25f, -0.25f]), 1, false, null));
        Span<float> output = stackalloc float[4];
        mixer.Render(output, 0, default);
        Samples([1, -1, 0.5f, -0.5f], output);
        mixer.Render(output, 2, default);
        Samples([0.25f, -0.25f, 0, 0], output);
        mixer.Render(output, 4, default);
        Samples([0, 0, 0, 0], output);
    }

    private static void LoopAndVoiceLimit()
    {
        var mixer = new PcmMixer(Rate, voiceCount: 1);
        var loop = new PcmClip(Rate, [1, -1, 0.5f, -0.5f]);
        var dropped = new PlaybackMarker();
        True(mixer.TryPlay(loop, 1, true, null));
        True(mixer.TryPlay(loop, 1, false, dropped));
        Span<float> output = stackalloc float[6];
        mixer.Render(output, 0, default);
        Samples([1, -1, 0.5f, -0.5f, 1, -1], output);
        True(dropped.VoiceLimitReached);
        mixer.Render(output, 3, default);
        Samples([0.5f, -0.5f, 1, -1, 0.5f, -0.5f], output);
    }

    private static void QueueWrap()
    {
        var mixer = new PcmMixer(Rate, queueCapacity: 3);
        var clip = new PcmClip(Rate, [0.25f, -0.5f]);
        Span<float> output = stackalloc float[2];
        for (int i = 0; i < 6; i++)
        {
            True(mixer.TryPlay(clip, 1, false, null));
            True(mixer.TryPlay(clip, 1, false, null));
            True(!mixer.TryPlay(clip, 1, false, null));
            mixer.Render(output, i, default);
            Samples([0.5f, -1], output);
        }
    }

    private static void ConcurrentQueue()
    {
        const int total = 2000;
        var mixer = new PcmMixer(Rate, voiceCount: 64);
        var clip = new PcmClip(Rate, [0.125f, -0.125f]);
        PlaybackMarker[] markers = Enumerable.Range(0, total).Select(_ => new PlaybackMarker()).ToArray();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task first = Task.Run(() => Write(0));
        Task second = Task.Run(() => Write(1));
        long frame = 0;
        Span<float> output = stackalloc float[2];
        while (!first.IsCompleted || !second.IsCompleted)
        {
            mixer.Render(output, frame++, default);
            mixer.CommitRender();
            Thread.Yield();
        }
        Task.WhenAll(first, second).GetAwaiter().GetResult();
        mixer.Render(output, frame, default);
        mixer.CommitRender();
        True(markers.All(m => m.Point is RenderPoint point && point.EnqueuedTicks <= point.RenderTicks && !m.VoiceLimitReached));

        void Write(int firstIndex)
        {
            for (int i = firstIndex; i < total; i += 2)
            {
                while (!mixer.TryPlay(clip, 1, false, markers[i]))
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    Thread.Yield();
                }
            }
        }
    }

    private static void Allocation()
    {
        var mixer = new PcmMixer(Rate);
        True(mixer.TryPlay(new PcmClip(Rate, [0.5f, -0.5f, 0.25f, -0.25f]), 1, true, null));
        float[] output = new float[288];
        for (int i = 0; i < 500; i++)
            mixer.Render(output, 0, default);

        long baseline = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
            mixer.Render(output, 0, default);
        Equal(0L, GC.GetAllocatedBytesForCurrentThread() - baseline);
    }

    private static void Format()
    {
        Equal(new EndpointFormat(Rate, 2, 8, true), EndpointFormat.Read(MakeWaveFormat(3, 2, 32)));
        Equal(new EndpointFormat(Rate, 1, 2, false), EndpointFormat.Read(MakeWaveFormat(1, 1, 16)));
        byte[] surround = MakeWaveFormat(3, 6, 32, 0x3F);
        Equal(new EndpointFormat(Rate, 6, 24, true), EndpointFormat.Read(surround));
        surround[20] = 0xFC;
        Throws<NotSupportedException>(() => EndpointFormat.Read(surround));
        Throws<NotSupportedException>(() => EndpointFormat.Read(MakeWaveFormat(1, 2, 24)));
        Throws<NotSupportedException>(() => EndpointFormat.Read(new byte[17]));
    }

    private static void ConvertFormat()
    {
        Span<float> surround = stackalloc float[12];
        surround.Fill(1);
        new EndpointFormat(Rate, 6, 24, true).Write([0.25f, -0.5f, -0.75f, 1], MemoryMarshal.AsBytes(surround));
        Samples([0.25f, -0.5f, 0, 0, 0, 0, -0.75f, 1, 0, 0, 0, 0], surround);

        Span<short> mono = stackalloc short[4];
        new EndpointFormat(Rate, 1, 2, false).Write([-1, -1, 1, 1, 0.5f, -0.5f, 1, 0], MemoryMarshal.AsBytes(mono));
        True(mono.SequenceEqual(new short[] { short.MinValue, short.MaxValue, 0, 16384 }));
    }

    private static void Signal()
    {
        var sound = new ProbeSignal(Rate, backing: false);
        PcmClip clip = sound.ToClip();
        byte[] wave = sound.ToWave();
        True(wave.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        True(wave.AsSpan(36, 4).SequenceEqual("data"u8));
        Equal(Rate, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
        Equal(720 * 4, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40)));
        for (int i = 0; i < clip.Samples.Length; i++)
            Equal(clip.Samples[i], BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + i * 2)) / 32768f);
    }

    private static void Detection()
    {
        foreach (int rate in new[] { 44100, Rate })
        {
            const ulong startQpc = 10_000_000;
            var detector = new OnsetDetector(4, rate);
            var stereo = new EndpointFormat(rate, 2, 8, true);
            float[] click = new ProbeSignal(rate, backing: false).ToClip().Samples;
            float[] signal = new float[rate * 2];
            for (int i = 0; i < rate; i++)
            {
                float value = (float)(0.04 * Math.Sin(2 * Math.PI * ProbeSignal.BgmFrequency * i / rate));
                signal[i * 2] = signal[i * 2 + 1] = value;
            }
            signal[2 * (rate / 10)] += 0.3f; // 予定外の単発ピーク
            for (int i = 0; i < rate / 30; i++)
                signal[2 * (rate / 4 + i)] += (float)(0.4 * Math.Sin(2 * Math.PI * 3000 * i / rate));
            for (int i = 0; i < rate / 40; i++)
                signal[2 * (rate / 3 + i)] += (float)(0.4 * Math.Sin(2 * Math.PI * ProbeSignal.ClickFrequency * i / rate));

            int clickStart = rate / 2;
            for (int i = 0; i < click.Length; i++) signal[2 * clickStart + i] += click[i] * 0.7f;
            int firstCrossing = clickStart;
            while (Math.Abs(signal[2 * firstCrossing]) < 0.16f) firstCrossing++;
            ulong expected = startQpc + (ulong)firstCrossing * 10_000_000 / (uint)rate;

            // 認識に必要な区間を複数のパケットに分けても最初の時刻を保つ。
            for (int start = 0; start < rate; start += 113)
            {
                int frames = Math.Min(113, rate - start);
                detector.Add(MemoryMarshal.AsBytes(signal.AsSpan(start * 2, frames * 2)), stereo,
                    startQpc + (ulong)start * 10_000_000 / (uint)rate);
            }
            Equal(1, detector.Onsets.Length);
            True(detector.Onsets[0] == expected || detector.Onsets[0] + 1 == expected);

            short[] mono = new short[click.Length / 2];
            for (int i = 0; i < mono.Length; i++) mono[i] = (short)Math.Round(click[2 * i] * 32768);
            var pcm16 = new OnsetDetector(2, rate);
            pcm16.Add(MemoryMarshal.AsBytes(mono.AsSpan()), new EndpointFormat(rate, 1, 2, false), startQpc);
            Equal(1, pcm16.Onsets.Length);
        }
        Equal(10_000_000UL, Report.ToQpc100ns(Stopwatch.Frequency));
    }

    private static void EndpointMatch()
    {
        LoopbackRecorder.ValidateEndpoint("{ABC}", "{abc}");
        Throws<InvalidOperationException>(() => LoopbackRecorder.ValidateEndpoint(null, "{abc}"));
        Throws<InvalidOperationException>(() => LoopbackRecorder.ValidateEndpoint(" ", "{abc}"));
        Throws<InvalidOperationException>(() => LoopbackRecorder.ValidateEndpoint("{xyz}", "{abc}"));
    }

    private static void TriggerTiming()
    {
        var trigger = new Trigger(null) { TargetTicks = Stopwatch.Frequency };
        long lastAllowed = trigger.TargetTicks + Stopwatch.Frequency * 25 / 1000;
        trigger.RecordRequest(trigger.TargetTicks, 1);
        Equal(trigger.TargetTicks, trigger.RequestTicks);
        trigger.RecordRequest(lastAllowed, 2);
        Equal(lastAllowed, trigger.RequestTicks);
        Throws<InvalidOperationException>(() => trigger.RecordRequest(lastAllowed + 1, 3));
        Throws<InvalidOperationException>(() => trigger.RecordRequest(trigger.TargetTicks + Stopwatch.Frequency, 4));
        Equal(lastAllowed, trigger.RequestTicks);
    }

    private static void Abi()
    {
        Slot<Unknown>(nameof(Unknown.QueryInterface), 0);
        Slot<Unknown>(nameof(Unknown.Release), 2);
        Slot<DeviceEnumerator>(nameof(DeviceEnumerator.GetDefaultAudioEndpoint), 4);
        Slot<Device>(nameof(Device.Activate), 3);
        Slot<Device>(nameof(Device.GetId), 5);
        Slot<AudioClient>(nameof(AudioClient.GetMixFormat), 8);
        Slot<AudioClient>(nameof(AudioClient.GetService), 14);
        Slot<AudioClient3>(nameof(AudioClient3.GetSharedModeEnginePeriod), 18);
        Slot<AudioClient3>(nameof(AudioClient3.GetCurrentSharedModeEnginePeriod), 19);
        Slot<AudioClient3>(nameof(AudioClient3.InitializeSharedAudioStream), 20);
        Slot<RenderClient>(nameof(RenderClient.ReleaseBuffer), 4);
        Slot<CaptureClient>(nameof(CaptureClient.GetNextPacketSize), 5);
        Slot<AudioClock>(nameof(AudioClock.GetPosition), 4);

        static void Slot<T>(string field, int expected) where T : struct =>
            Equal(expected * IntPtr.Size, Marshal.OffsetOf<T>(field).ToInt32());
    }

    private static byte[] MakeWaveFormat(ushort encoding, ushort channels, ushort bits, uint mask = 0)
    {
        byte[] wave = new byte[mask == 0 ? 18 : 40];
        BinaryPrimitives.WriteUInt16LittleEndian(wave, mask == 0 ? encoding : (ushort)0xfffe);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(2), channels);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4), Rate);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(12), (ushort)(channels * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(14), bits);
        if (mask != 0)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(16), 22);
            BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(18), bits);
            BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(20), mask);
            Guid subFormat = new($"{encoding:X8}-0000-0010-8000-00aa00389b71");
            True(subFormat.TryWriteBytes(wave.AsSpan(24)));
        }
        return wave;
    }

    private static void Samples(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual)
    {
        if (!expected.SequenceEqual(actual))
            throw new InvalidOperationException($"PCMが異なります。期待=[{string.Join(", ", expected.ToArray())}] 実際=[{string.Join(", ", actual.ToArray())}]");
    }

    private static void Equal<T>(T expected, T actual) where T : IEquatable<T>
    {
        if (!expected.Equals(actual))
            throw new InvalidOperationException($"期待={expected} 実際={actual}");
    }

    private static void True(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("検証条件に一致しません。");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"{typeof(T).Name} が発生しませんでした。");
    }
}
