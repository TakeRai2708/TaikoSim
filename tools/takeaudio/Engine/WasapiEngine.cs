using System.Diagnostics;
using System.Runtime.Versioning;
using static TakeAudio.WasapiNative;

namespace TakeAudio;

public sealed record OutputInfo(
    string EndpointId, int SampleRate, int Channels, int BitsPerSample, int BufferFrames,
    double PeriodMs, double ReportedStreamLatencyMs, int? LowLatencyFallbackHResult,
    bool UsingAudioClient3, bool MmcssActive, ulong ClockFrequency);

public readonly record struct RenderStats(
    long Writes, long EmptyPaddingWrites, long EventGapsOverTwoPeriods, double MaxEventGapMs,
    long ClockSamples, ClockSample FirstClock, ClockSample LastClock, long RenderThreadAllocatedBytes);

public sealed class WasapiEngine
{
    private readonly TaskCompletionSource<OutputInfo> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private PcmMixer? mixer;
    private int started;

    public Task<OutputInfo> Ready => ready.Task;

    // 計測値は Run が戻ってから読む。
    public RenderStats Stats { get; private set; }

    // marker は1回の再生要求につき1個。終了時に未処理の要求は破棄する。
    public bool TryPlay(PcmClip clip, float gain = 1f, bool loop = false, PlaybackMarker? marker = null) =>
        Volatile.Read(ref mixer)?.TryPlay(clip, gain, loop, marker) ?? false;

    // 専用スレッドで1回だけ呼ぶ。COMの生成、使用、解放をすべてここで行う。
    public void Run(CancellationToken cancellationToken, bool lowLatency = true)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("同じ出力インスタンスは再起動できません。");

        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10))
                throw new PlatformNotSupportedException("Windows 10 以降が必要です。");

            RunCore(cancellationToken, lowLatency);
        }
        catch (Exception error)
        {
            ready.TrySetException(error);
            throw;
        }
        finally
        {
            Volatile.Write(ref mixer, null);
        }
    }

    [SupportedOSPlatform("windows10.0")]
    private unsafe void RunCore(CancellationToken cancellation, bool lowLatency)
    {
        cancellation.ThrowIfCancellationRequested();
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
            uint selectedPeriod = 0;
            if (lowLatency)
            {
                int result = TryInitializeLowLatency(device, &client, &mixFormat, &selectedPeriod);
                if (result < 0)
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

            var pcm = new PcmMixer(format.Rate);
            float[] scratch = new float[checked((int)capacity * 2)];
            byte* buffer;
            RenderClient* render = Table<RenderClient>(renderer);
            Check(render->GetBuffer(renderer, capacity, &buffer), "初回 GetBuffer");
            Check(render->ReleaseBuffer(renderer, capacity, Silent), "初回 ReleaseBuffer");
            double periodMs = selectedPeriod > 0 ? selectedPeriod * 1000d / format.Rate : defaultPeriod / 10000d;

            cancellation.ThrowIfCancellationRequested();
            uint taskIndex = 0;
            mmcss = AvSetMmThreadCharacteristics("Pro Audio", &taskIndex);
            Check(audio->Start(client), "IAudioClient.Start");
            streamStarted = true;
            Volatile.Write(ref mixer, pcm);
            ready.SetResult(new OutputInfo(endpointId, format.Rate, format.Channels,
                format.BlockAlign * 8 / format.Channels, (int)capacity, periodMs,
                latency / 10000d, fallback, selectedPeriod > 0, mmcss != 0, clockFrequency));

            RenderLoop(events, client, renderer, clock, capacity, periodMs, format, pcm, scratch);
        }
        finally
        {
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

    private static unsafe int TryInitializeLowLatency(nint device, nint* client, nint* format, uint* selectedPeriod)
    {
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

        uint period = SelectPeriod(ReadEndpointFormat(*format).Rate, fundamental, min, max);
        result = audio3->InitializeSharedAudioStream(*client, EventCallback, period, *format, null);
        if (result >= 0)
            *selectedPeriod = period;
        return result;
    }

    private unsafe void RenderLoop(WaitHandle[] events, nint client, nint renderer, nint clock,
        uint capacity, double periodMs, EndpointFormat format, PcmMixer pcm, float[] scratch)
    {
        AudioClient* audio = Table<AudioClient>(client);
        RenderClient* render = Table<RenderClient>(renderer);
        AudioClock* timer = Table<AudioClock>(clock);
        long submitted = capacity, writes = 0, empty = 0, late = 0, clockSamples = 0;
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
            uint frames = capacity - padding;
            if (frames == 0)
                continue;
            if (padding == 0)
                empty++;

            ulong position, qpc;
            int clockResult = timer->GetPosition(clock, &position, &qpc);
            Check(clockResult, "IAudioClock.GetPosition");
            ClockSample sample = default;
            if (clockResult == 0 && qpc != 0)
            {
                sample = new ClockSample(position, qpc);
                if (clockSamples++ == 0)
                    firstClock = sample;
                lastClock = sample;
            }

            Span<float> stereo = scratch.AsSpan(0, checked((int)frames * 2));
            pcm.Render(stereo, submitted, sample);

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
            submitted += frames;
            writes++;
        }

        Stats = new RenderStats(writes, empty, late, maxGap, clockSamples, firstClock, lastClock,
            GC.GetAllocatedBytesForCurrentThread() - allocationStart);
    }
}
