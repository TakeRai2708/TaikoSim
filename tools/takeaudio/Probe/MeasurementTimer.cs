using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TakeAudio.Probe;

// 発音を要求する時刻を揃える。出力側のスレッドや Windows 全体のタイマー分解能には触れない。
internal sealed partial class MeasurementTimer : IDisposable
{
    private const uint HighResolution = 0x00000002;
    private const uint TimerModifyState = 0x00000002, Synchronize = 0x00100000;
    private readonly CancellationToken cancellation;
    private readonly WaitHandle stop;
    private readonly TimerHandle? timer;
    private readonly WaitHandle[]? handles;

    internal bool IsHighResolution => timer != null;
    internal int? FallbackError { get; }

    internal MeasurementTimer(CancellationToken cancellation)
    {
        this.cancellation = cancellation;
        stop = cancellation.WaitHandle;
        SafeWaitHandle handle = CreateWaitableTimerEx(0, 0, HighResolution, TimerModifyState | Synchronize);
        if (handle.IsInvalid)
        {
            FallbackError = Marshal.GetLastPInvokeError();
            handle.Dispose();
            return;
        }

        timer = new TimerHandle(handle);
        handles = [stop, timer];
    }

    internal void WaitUntil(long target)
    {
        long remaining;
        while ((remaining = target - Stopwatch.GetTimestamp()) > 0)
        {
            if (timer == null)
            {
                int waitMs = (int)Math.Ceiling(remaining * 1000d / Stopwatch.Frequency);
                if (stop.WaitOne(waitMs))
                    break;
                continue;
            }

            long dueTime = RelativeDueTime(remaining, Stopwatch.Frequency);
            if (SetWaitableTimer(timer.SafeWaitHandle, in dueTime, 0, 0, 0, 0) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "高精度の測定タイマーを開始できませんでした。");
            if (WaitHandle.WaitAny(handles!) == 0)
                break;
        }
        cancellation.ThrowIfCancellationRequested();
    }

    // 負値は現在からの待ち時間。100ns 未満でも 0（絶対時刻）にならないよう切り上げる。
    internal static long RelativeDueTime(long remaining, long frequency) =>
        -(long)(((Int128)remaining * 10_000_000 + frequency - 1) / frequency);

    public void Dispose() => timer?.Dispose();

    private sealed class TimerHandle : WaitHandle
    {
        internal TimerHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    private static partial SafeWaitHandle CreateWaitableTimerEx(nint attributes, nint name, uint flags, uint access);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetWaitableTimer(SafeWaitHandle handle, in long dueTime, int period,
        nint completionRoutine, nint argument, int resume);
}
