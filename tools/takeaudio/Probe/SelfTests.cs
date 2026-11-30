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
            ("2声の混合・ゲイン・クリッピング", Mix),
            ("ブロック境界をまたぐ再生・終了・無音", Continuation),
            ("短い音のループと同時発音上限", LoopAndVoiceLimit),
            ("満杯のキューを拒否して読み出し位置の折り返し後に再使用", QueueWrap),
            ("2つの書き込み元と1つの読み出し先で要求を失わない", ConcurrentQueue),
            ("レンダーを1万回繰り返した後の割り当ては0バイト", Allocation),
            ("出力形式の交渉と WAVEFORMATEXTENSIBLE の検証", Format),
            ("float 5.1の前方2chへの出力と、PCM16モノラルへの変換", ConvertFormat),
            ("2つのバックエンドに渡す合成音が同じPCM", Signal),
            ("ループバック打音検出とパケット内の100ns時刻", Detection),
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
        mixer.Render(output, 480, new ClockSample(100, 1000));
        Samples([1, -1], output);
        RenderPoint first = marker.Point!.Value;
        Equal(480L, first.SubmittedFrame);
        True(now <= first.RenderTicks && first.EnqueuedTicks <= first.RenderTicks);
        Equal(new ClockSample(100, 1000), first.Clock);
        Equal(480L, second.Point!.Value.SubmittedFrame);

        True(mixer.TryPlay(new PcmClip(Rate, [0.75f, -0.75f]), 0.5f, false, null));
        mixer.Render(output, 481, default);
        Samples([0.375f, -0.375f], output);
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
            Thread.Yield();
        }
        Task.WhenAll(first, second).GetAwaiter().GetResult();
        mixer.Render(output, frame, default);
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
        var detector = new OnsetDetector(4);
        var stereo = new EndpointFormat(Rate, 2, 8, true);
        ReadOnlySpan<float> samples = [float.NaN, 0, 0, 0, -0.30f, 0.23f, 0.4f, 0.1f];
        detector.Add(MemoryMarshal.AsBytes(samples), stereo, 10_000_000);
        detector.Add(MemoryMarshal.AsBytes(samples), stereo, 10_500_000);
        ReadOnlySpan<short> pcm = [0, 20000, -12000];
        detector.Add(MemoryMarshal.AsBytes(pcm), new EndpointFormat(Rate, 1, 2, false), 12_500_000);
        True(detector.Onsets.SequenceEqual(new ulong[] { 10_000_416, 12_500_208 }));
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
