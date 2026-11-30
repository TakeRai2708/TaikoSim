using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using TakeAudio;
using TakeAudio.Probe;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

try
{
    if (args is ["self-test"])
    {
        SelfTests.Run();
        return 0;
    }

    if (args.Length < 2 || args[0] is not ("takeaudio" or "bass" or "bass-shared")
        || !int.TryParse(args[1], out int seconds) || seconds is < 2 or > 1800)
        return Usage();

    bool loopback = false, defaultPeriod = false;
    int bassBuffer = 0;
    for (int i = 2; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--loopback" when !loopback:
                loopback = true;
                break;
            case "--default-period" when args[0] == "takeaudio" && !defaultPeriod:
                defaultPeriod = true;
                break;
            case "--bass-buffer-ms" when args[0] != "takeaudio" && i + 1 < args.Length
                && int.TryParse(args[i + 1], out bassBuffer) && bassBuffer is >= 0 and <= 100:
                i++;
                break;
            default:
                return Usage();
        }
    }

    if (!OperatingSystem.IsWindowsVersionAtLeast(10) || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        throw new PlatformNotSupportedException("発音測定には Windows x64 が必要です。");
    if (loopback && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
        throw new PlatformNotSupportedException("イベント方式のループバックには Windows 10 バージョン1703以降が必要です。");

    return Run(args[0], seconds, loopback, defaultPeriod, bassBuffer);
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("測定を中断しました。");
    return 130;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}

static int Usage()
{
    Console.Error.WriteLine("TakeAudio.Probe self-test");
    Console.Error.WriteLine("TakeAudio.Probe takeaudio <秒 2-1800> [--loopback] [--default-period]");
    Console.Error.WriteLine("TakeAudio.Probe bass|bass-shared <秒 2-1800> [--loopback] [--bass-buffer-ms 0-100]");
    return 2;
}

static int Run(string backend, int seconds, bool loopback, bool defaultPeriod, int bassBuffer)
{
    using var stop = new CancellationTokenSource();
    CancellationToken cancellation = stop.Token;
    ConsoleCancelEventHandler onCancel = (_, args) =>
    {
        args.Cancel = true;
        stop.Cancel();
    };
    Console.CancelKeyPress += onCancel;

    int requests = seconds * ProbeSignal.ClicksPerSecond;
    var timings = new Trigger[requests];
    WasapiEngine? engine = null;
    LoopbackRecorder? recorder = null;
    BassOutput? bass = null;
    Task? playbackThread = null;
    Task? captureThread = null;
    OutputInfo? info = null;
    TimeSpan elapsed, cpuTime;
    try
    {
        string? endpointId;
        PcmClip? click = null;
        if (backend == "takeaudio")
        {
            engine = new WasapiEngine();
            playbackThread = StartWorker(() => engine.Run(cancellation, lowLatency: !defaultPeriod));
            info = engine.Ready.WaitAsync(TimeSpan.FromSeconds(8), cancellation).GetAwaiter().GetResult();

            click = new ProbeSignal(info.SampleRate, backing: false).ToClip();
            PcmClip backing = new ProbeSignal(info.SampleRate, backing: true).ToClip();
            if (!engine.TryPlay(backing, loop: true))
                throw new InvalidOperationException("TakeAudio のループ音源を登録できませんでした。");

            endpointId = info.EndpointId;
            Console.Error.WriteLine($"rate_hz={info.SampleRate},channels={info.Channels},bits={info.BitsPerSample},buffer_frames={info.BufferFrames},period_ms={info.PeriodMs:F3}," +
                $"stream_latency_ms={info.ReportedStreamLatencyMs:F3},audioclient3={info.UsingAudioClient3},fallback_hresult={info.LowLatencyFallbackHResult:X8},mmcss={info.MmcssActive},clock_hz={info.ClockFrequency}");
        }
        else
        {
            bass = new BassOutput();
            bass.Start(backend == "bass-shared", bassBuffer);
            endpointId = bass.EndpointId;
            Console.Error.WriteLine(bass.Details);
        }

        if (loopback)
        {
            recorder = new LoopbackRecorder(requests);
            captureThread = StartWorker(() => recorder.Run(cancellation, endpointId));
            recorder.Ready.WaitAsync(TimeSpan.FromSeconds(8), cancellation).GetAwaiter().GetResult();
        }

        for (int i = 0; i < timings.Length; i++)
            timings[i] = new Trigger(engine != null ? new PlaybackMarker() : null);

        WaitUntil(Stopwatch.GetTimestamp() + Stopwatch.Frequency, cancellation);
        using var process = Process.GetCurrentProcess();
        TimeSpan cpuBefore = process.TotalProcessorTime;
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < timings.Length; i++)
        {
            long target = start + (i + 1) * Stopwatch.Frequency / ProbeSignal.ClicksPerSecond;
            WaitUntil(target, cancellation);
            ThrowIfWorkerFailed(playbackThread);
            ThrowIfWorkerFailed(captureThread);

            Trigger trigger = timings[i];
            trigger.TargetTicks = target;
            trigger.RecordRequest(Stopwatch.GetTimestamp(), i + 1);
            trigger.Queued = engine != null ? engine.TryPlay(click!, marker: trigger.Marker) : bass!.TryClick();
        }
        WaitUntil(start + (seconds * 2L + 1) * Stopwatch.Frequency / 2, cancellation);
        elapsed = Stopwatch.GetElapsedTime(start);
        cpuTime = process.TotalProcessorTime - cpuBefore;
    }
    finally
    {
        Console.CancelKeyPress -= onCancel;
        stop.Cancel();
        try
        {
            // 録音側を先に終了してから BASS を解放する。
            FinishWorkers(playbackThread, captureThread);
        }
        finally
        {
            bass?.Dispose();
        }
    }

    Console.Error.WriteLine($"backend={backend},endpoint={info?.EndpointId ?? bass?.EndpointId},os={Environment.OSVersion.Version}," +
        $"arch={RuntimeInformation.ProcessArchitecture},loopback={loopback}," +
        $"wall_ms={elapsed.TotalMilliseconds:F3},process_cpu_ms={cpuTime.TotalMilliseconds:F3},stopwatch_hz={Stopwatch.Frequency}");
    if (engine != null)
    {
        RenderStats stats = engine.Stats;
        Console.Error.WriteLine($"writes={stats.Writes},empty_padding_writes={stats.EmptyPaddingWrites},gaps_over_two_periods={stats.EventGapsOverTwoPeriods}," +
            $"max_event_gap_ms={stats.MaxEventGapMs:F3},render_thread_alloc_bytes={stats.RenderThreadAllocatedBytes},clock_samples={stats.ClockSamples}," +
            $"first_clock_position={stats.FirstClock.Position},first_clock_qpc_100ns={stats.FirstClock.Qpc100ns}," +
            $"last_clock_position={stats.LastClock.Position},last_clock_qpc_100ns={stats.LastClock.Qpc100ns}");
    }
    if (bass != null)
        Console.Error.WriteLine($"bass_callback_errors={bass.CallbackErrors}");
    if (recorder != null)
        Console.Error.WriteLine($"loopback_discontinuities={recorder.DiscontinuousPackets},loopback_invalid_timestamps={recorder.InvalidTimestamps}");

    return Report.Write(timings, recorder, bass?.CallbackErrors ?? 0);
}

static Task StartWorker(Action run) =>
    Task.Factory.StartNew(run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

static void FinishWorkers(Task? playback, Task? capture)
{
    Task[] workers = new[] { playback, capture }.OfType<Task>().ToArray();
    Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
}

static void ThrowIfWorkerFailed(Task? task)
{
    if (task?.IsCompleted == true)
        task.GetAwaiter().GetResult();
}

static void WaitUntil(long target, CancellationToken cancellation)
{
    long remaining;
    while ((remaining = target - Stopwatch.GetTimestamp()) > 0)
    {
        int waitMs = (int)Math.Ceiling(remaining * 1000d / Stopwatch.Frequency);
        if (cancellation.WaitHandle.WaitOne(waitMs))
            break;
    }
    cancellation.ThrowIfCancellationRequested();
}
