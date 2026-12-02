using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.Versioning;
using static TakeAudio.WasapiNative;

namespace TakeAudio;

public readonly record struct SharedPeriodRange(
    int SampleRate, uint DefaultFrames, uint FundamentalFrames, uint MinimumFrames, uint MaximumFrames, uint RequestedFrames);

public readonly record struct SharedEnginePeriod(int SampleRate, uint Frames)
{
    public double Milliseconds => Frames * 1000d / SampleRate;

    // 測ったエンジン周期を、実際に書く形式のフレーム数に換算する。
    internal uint TwoPeriodsInFrames(int renderRate, uint capacity)
    {
        ulong frames = (2UL * Frames * (uint)renderRate + (uint)SampleRate - 1) / (uint)SampleRate;
        return (uint)Math.Min(capacity, frames);
    }
}

public sealed record OutputInfo(
    string EndpointId, int SampleRate, int Channels, int BitsPerSample, int BufferFrames,
    double PeriodMs, double ReportedStreamLatencyMs, int? LowLatencyFallbackHResult,
    bool UsingAudioClient3, bool MmcssActive, ulong ClockFrequency)
{
    public SharedPeriodRange? PeriodRange { get; init; }
    public SharedEnginePeriod? ActivePeriod { get; init; }
    public int ActivePeriodHResult { get; init; }
    public int QueueTargetFrames { get; init; }
}

public readonly record struct RenderStats(
    long Writes, long EmptyPaddingWrites, long EventGapsOverTwoPeriods, double MaxEventGapMs,
    long ClockSamples, ClockSample FirstClock, ClockSample LastClock, long RenderThreadAllocatedBytes,
    uint FinalQueueTargetFrames, long ClippedSamples);

public sealed class WasapiEngine
{
    private readonly TaskCompletionSource<OutputInfo> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Exception?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private PcmMixer? mixer;
    private OutputClock? outputClock;
    private int started;

    public Task<OutputInfo> Ready => ready.Task;

    // 終了時に完了する。通常停止なら null、出力障害なら例外を返す。
    public Task<Exception?> Completion => completion.Task;

    // 計測値は Run が戻ってから読む。
    public RenderStats Stats { get; private set; }

    // true は要求を受理したことを示す。書き込みの成否を知る場合は、要求ごとに marker を渡す。
    public bool TryPlay(PcmClip clip, float gain = 1f, bool loop = false, PlaybackMarker? marker = null) =>
        Volatile.Read(ref mixer)?.TryPlay(clip, gain, loop, marker) ?? false;

    // Ready の後、同時に1本だけ曲を受け付ける。結果は source.ReadSubmission() で読む。
    // 前の曲が終わるか source.RequestStop() で外れた後なら、次の曲を登録できる（やりなおし・ポーズ後の再開）。
    public bool TryStartSong(PcmSongStream source) => Volatile.Read(ref mixer)?.TryStartSong(source) ?? false;

    // ゲーム側のミキサーをつなぐ。Ready の後に呼ぶ。null で外す。Ready 前なら false。
    public bool TrySetBus(IPcmSource? source)
    {
        if (Volatile.Read(ref mixer) is not { } pcm) return false;
        pcm.SetBus(source);
        return true;
    }

    // つないだ音源が例外を出して外れた回数。
    public long BusFailures => Volatile.Read(ref mixer)?.BusFailures ?? 0;

    // Ready の後に使える出力の時計。曲の位置は SongClock.Evaluate(source.ReadSubmission(), reading, now, 上限) で求める。
    public OutputClock? Clock => Volatile.Read(ref outputClock);

    // 専用スレッドで1回だけ呼ぶ。COMの生成、使用、解放をすべてここで行う。
    public void Run(CancellationToken cancellationToken, bool lowLatency = true, bool trimQueue = false, float outputGain = 1f)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("同じ出力インスタンスは再起動できません。");

        Exception? failure = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!float.IsFinite(outputGain) || outputGain is < 0f or > 1f)
                throw new ArgumentOutOfRangeException(nameof(outputGain));
            if (!OperatingSystem.IsWindowsVersionAtLeast(10))
                throw new PlatformNotSupportedException("Windows 10 以降が必要です。");

            RunCore(cancellationToken, lowLatency, trimQueue, outputGain);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ready.TrySetCanceled(cancellationToken);
            throw;
        }
        catch (Exception error)
        {
            failure = error;
            ready.TrySetException(error);
            throw;
        }
        finally
        {
            completion.SetResult(failure);
        }
    }

    [SupportedOSPlatform("windows10.0")]
    private unsafe void RunCore(CancellationToken cancellation, bool lowLatency, bool trimQueue, float outputGain)
    {
        using var audioEvent = new AutoResetEvent(false);
        WaitHandle[] events = [cancellation.WaitHandle, audioEvent];
        Check(CoInitializeEx(0, 0), "CoInitializeEx (MTA)");
        nint enumerator = 0, device = 0, client = 0, mixFormat = 0, renderer = 0, clock = 0, mmcss = 0;
        bool streamStarted = false;
        try
        {
            OpenDefaultRenderEndpoint(&enumerator, &device);
            Guid iid;
            string endpointId = GetEndpointId(device);
            int? fallback = null;
            SharedPeriodRange? periodRange = null;
            bool usingAudioClient3 = false;
            if (lowLatency)
            {
                int result = TryInitializeLowLatency(device, &client, &mixFormat, out periodRange);
                usingAudioClient3 = result >= 0;
                if (!usingAudioClient3)
                {
                    fallback = result;
                    CoTaskMemFree(mixFormat);
                    mixFormat = 0;
                    Release(client);
                    client = 0;
                }
            }

            if (client == 0)
            {
                iid = AudioClientId;
                Check(Table<Device>(device)->Activate(device, &iid, InProcServer, 0, &client), "Activate IAudioClient");
                Check(Table<AudioClient>(client)->GetMixFormat(client, &mixFormat), "GetMixFormat");
                // 共有モードの標準周期とバッファ長は Windows に任せる。
                Check(Table<AudioClient>(client)->Initialize(client, 0, EventCallback, 0, 0, mixFormat, null),
                    "IAudioClient.Initialize");
            }

            EndpointFormat format = ReadEndpointFormat(mixFormat);
            AudioClient* audio = Table<AudioClient>(client);
            uint capacity;
            long defaultPeriod, latency;
            Check(audio->GetBufferSize(client, &capacity), "GetBufferSize");
            Check(audio->GetDevicePeriod(client, &defaultPeriod, null), "GetDevicePeriod");
            Check(audio->GetStreamLatency(client, &latency), "GetStreamLatency");
            if (capacity == 0 || defaultPeriod <= 0)
                throw new InvalidOperationException("WASAPI のバッファ長または周期が無効です。");

            Check(audio->SetEventHandle(client, audioEvent.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
            iid = RenderClientId;
            Check(audio->GetService(client, &iid, &renderer), "GetService IAudioRenderClient");
            iid = AudioClockId;
            Check(audio->GetService(client, &iid, &clock), "GetService IAudioClock");
            ulong clockFrequency;
            Check(Table<AudioClock>(clock)->GetFrequency(clock, &clockFrequency), "IAudioClock.GetFrequency");
            if (clockFrequency == 0)
                throw new InvalidOperationException("WASAPI のクロック周波数が無効です。");

            var pcm = new PcmMixer(format.Rate, outputGain: outputGain, maxBlockFrames: (int)capacity);
            var playedClock = new OutputClock(format.Rate, clockFrequency);
            float[] scratch = new float[checked((int)capacity * 2)];
            byte* buffer;
            RenderClient* render = Table<RenderClient>(renderer);
            Check(render->GetBuffer(renderer, capacity, &buffer), "初回 GetBuffer");
            Check(render->ReleaseBuffer(renderer, capacity, Silent), "初回 ReleaseBuffer");
            cancellation.ThrowIfCancellationRequested();
            uint taskIndex = 0;
            mmcss = AvSetMmThreadCharacteristics("Pro Audio", &taskIndex);
            Check(audio->Start(client), "IAudioClient.Start");
            streamStarted = true;
            SharedEnginePeriod? activePeriod = ReadActivePeriod(client, out int activePeriodResult);
            double estimatedPeriodMs = usingAudioClient3 && periodRange is { } range
                ? range.RequestedFrames * 1000d / range.SampleRate : defaultPeriod / 10000d;
            double periodMs = activePeriod?.Milliseconds ?? estimatedPeriodMs;
            uint queueTarget = trimQueue && activePeriod is { } period
                ? period.TwoPeriodsInFrames(format.Rate, capacity) : capacity;

            Volatile.Write(ref outputClock, playedClock);
            Volatile.Write(ref mixer, pcm);
            ready.SetResult(new OutputInfo(endpointId, format.Rate, format.Channels,
                format.BlockAlign * 8 / format.Channels, (int)capacity, periodMs,
                latency / 10000d, fallback, usingAudioClient3, mmcss != 0, clockFrequency)
            {
                PeriodRange = periodRange,
                ActivePeriod = activePeriod,
                ActivePeriodHResult = activePeriodResult,
                QueueTargetFrames = (int)queueTarget,
            });

            RenderLoop(events, client, renderer, clock, capacity, queueTarget, periodMs, format, pcm, scratch, playedClock);
        }
        finally
        {
            Interlocked.Exchange(ref mixer, null)?.Close();
            if (streamStarted)
                Table<AudioClient>(client)->Stop(client);
            if (mmcss != 0)
                AvRevertMmThreadCharacteristics(mmcss);

            Release(clock);
            Release(renderer);
            CoTaskMemFree(mixFormat);
            Release(client);
            Release(device);
            Release(enumerator);
            CoUninitialize();
        }
    }

    private static unsafe int TryInitializeLowLatency(nint device, nint* client, nint* format, out SharedPeriodRange? range)
    {
        range = null;
        Guid iid = AudioClient3Id;
        int result = Table<Device>(device)->Activate(device, &iid, InProcServer, 0, client);
        if (result < 0)
            return result;

        AudioClient* audio = Table<AudioClient>(*client);
        result = audio->GetMixFormat(*client, format);
        if (result < 0)
            return result;

        AudioClient3* audio3 = Table<AudioClient3>(*client);
        uint standard, fundamental, min, max;
        result = audio3->GetSharedModeEnginePeriod(*client, *format, &standard, &fundamental, &min, &max);
        if (result < 0)
            return result;

        int sampleRate = ReadEndpointFormat(*format).Rate;
        uint period = SelectPeriod(sampleRate, fundamental, min, max);
        range = new SharedPeriodRange(sampleRate, standard, fundamental, min, max, period);
        return audio3->InitializeSharedAudioStream(*client, EventCallback, period, *format, null);
    }

    private static unsafe SharedEnginePeriod? ReadActivePeriod(nint client, out int result)
    {
        Guid iid = AudioClient3Id;
        nint audio3 = 0, format = 0;
        result = Table<Unknown>(client)->QueryInterface(client, &iid, &audio3);
        if (result < 0)
            return null;

        try
        {
            uint frames;
            result = Table<AudioClient3>(audio3)->GetCurrentSharedModeEnginePeriod(audio3, &format, &frames);
            if (result < 0 || format == 0 || frames == 0)
                return null;
            // 周期の換算にはWindowsのエンジン形式のレートを使う。
            int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(new ReadOnlySpan<byte>((void*)(format + 4), 4));
            return sampleRate > 0 ? new SharedEnginePeriod(sampleRate, frames) : null;
        }
        finally
        {
            CoTaskMemFree(format);
            Release(audio3);
        }
    }

    private unsafe void RenderLoop(WaitHandle[] events, nint client, nint renderer, nint clock,
        uint capacity, uint queueTarget, double periodMs, EndpointFormat format, PcmMixer pcm, float[] scratch,
        OutputClock playedClock)
    {
        AudioClient* audio = Table<AudioClient>(client);
        RenderClient* render = Table<RenderClient>(renderer);
        AudioClock* timer = Table<AudioClock>(clock);
        long submitted = capacity, writes = 0, empty = 0, late = 0, clockSamples = 0, clippedSamples = 0;
        long lastWake = 0;
        double maxGap = 0;
        ClockSample firstClock = default, lastClock = default;
        long allocationStart = GC.GetAllocatedBytesForCurrentThread();
        while (true)
        {
            int wake = WaitHandle.WaitAny(events, 2000);
            if (wake == 0)
                break;
            if (wake == WaitHandle.WaitTimeout)
                throw new TimeoutException("WASAPI の出力イベントが2秒間届きませんでした。");

            long now = Stopwatch.GetTimestamp();
            if (lastWake != 0)
            {
                double gap = (now - lastWake) * 1000d / Stopwatch.Frequency;
                maxGap = Math.Max(maxGap, gap);
                if (gap > periodMs * 2)
                    late++;
            }
            lastWake = now;

            uint padding;
            Check(audio->GetCurrentPadding(client, &padding), "GetCurrentPadding");
            if (padding > capacity)
                throw new InvalidOperationException("WASAPI のパディングがバッファ長を超えました。");
            if (padding == 0)
            {
                empty++;
                // 2周期分の余裕で足りなければ、この試行の残りは通常の容量に戻す。
                queueTarget = capacity;
            }
            if (padding >= queueTarget)
                continue;
            uint frames = queueTarget - padding;

            ulong position, qpc;
            int clockResult = timer->GetPosition(clock, &position, &qpc);
            Check(clockResult, "IAudioClock.GetPosition");
            ClockSample sample = default;
            if (clockResult == 0 && qpc != 0)
            {
                sample = new ClockSample(position, qpc);
                playedClock.Publish(position, qpc);
                if (clockSamples++ == 0)
                    firstClock = sample;
                lastClock = sample;
            }

            Span<float> stereo = scratch.AsSpan(0, checked((int)frames * 2));
            int clipped = pcm.Render(stereo, submitted, sample);

            byte* buffer;
            int byteCount = checked((int)frames * format.BlockAlign);
            Check(render->GetBuffer(renderer, frames, &buffer), "GetBuffer");
            uint flags = Silent;
            try
            {
                format.Write(stereo, new Span<byte>(buffer, byteCount));
                flags = 0;
            }
            finally
            {
                Check(render->ReleaseBuffer(renderer, frames, flags), "ReleaseBuffer");
            }
            pcm.CommitRender();
            clippedSamples += clipped;
            submitted += frames;
            writes++;
        }

        Stats = new RenderStats(writes, empty, late, maxGap, clockSamples, firstClock, lastClock,
            GC.GetAllocatedBytesForCurrentThread() - allocationStart, queueTarget, clippedSamples);
    }
}
