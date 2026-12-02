using System.Diagnostics;

namespace TakeAudio.Probe;

internal sealed class Trigger(PlaybackMarker? marker)
{
    internal PlaybackMarker? Marker { get; } = marker;
    internal long TargetTicks;
    internal long RequestTicks { get; private set; }
    internal bool Queued;

    internal void RecordRequest(long ticks, int number)
    {
        const int maximumDelayMs = 25;
        long lateTicks = ticks - TargetTicks;
        if (lateTicks > Stopwatch.Frequency * maximumDelayMs / 1000)
        {
            double delayMs = lateTicks * 1000d / Stopwatch.Frequency;
            throw new InvalidOperationException(
                $"打音要求 {number} が予定より {delayMs:F2} ms 遅れました。この試行は無効です。");
        }

        RequestTicks = ticks;
    }
}

internal static class Report
{
    internal static int Write(Trigger[] timings, LoopbackRecorder? recorder, int baselineErrors)
    {
        ReadOnlySpan<ulong> onsets = recorder == null ? [] : recorder.Onsets;
        var loopbackMs = new List<double>();
        var renderMs = new List<double>();
        var submitMs = new List<double>();
        var dispatchMs = new List<double>(timings.Length);
        int consumed = 0, unmatched = 0, missed = 0, rejected = 0, callbackFailures = 0, stoppedRequests = 0;
        Console.WriteLine("index,target_ticks,request_ticks,request_success,mixed_frame,enqueue_ticks,render_ticks," +
            "clock_position,clock_qpc_100ns,voice_limit,observed_onset_qpc_100ns,loopback_ms,submitted_ticks,output_stopped");
        for (int i = 0; i < timings.Length; i++)
        {
            Trigger trigger = timings[i];
            dispatchMs.Add((trigger.RequestTicks - trigger.TargetTicks) * 1000d / Stopwatch.Frequency);
            RenderPoint? mark = trigger.Marker?.Point;
            bool limited = trigger.Marker?.VoiceLimitReached == true;
            bool stopped = trigger.Marker?.OutputStopped == true;
            if (stopped) stoppedRequests++;
            if (!trigger.Queued || limited)
                rejected++;
            if (trigger.Queued && trigger.Marker != null && mark == null && !limited && !stopped)
                callbackFailures++;
            if (mark is RenderPoint point)
            {
                renderMs.Add((point.RenderTicks - point.EnqueuedTicks) * 1000d / Stopwatch.Frequency);
                submitMs.Add((point.SubmittedTicks - point.RenderTicks) * 1000d / Stopwatch.Frequency);
            }

            ulong? onset = null;
            double? latency = null;
            if (recorder != null)
            {
                ulong start = ToQpc100ns(trigger.RequestTicks);
                ulong end = start + 2_000_000; // 次の操作とは独立に、200msまでを測る
                if (i + 1 < timings.Length)
                    end = Math.Min(end, ToQpc100ns(timings[i + 1].RequestTicks));

                while (consumed < onsets.Length && onsets[consumed] < start)
                {
                    consumed++;
                    unmatched++;
                }
                if (trigger.Queued && !limited && !stopped && consumed < onsets.Length && onsets[consumed] < end)
                {
                    onset = onsets[consumed++];
                    latency = (onset.Value - start) / 10000d;
                    loopbackMs.Add(latency.Value);
                }
                else
                {
                    missed++;
                }
            }

            Console.WriteLine($"{i + 1},{trigger.TargetTicks},{trigger.RequestTicks},{(trigger.Queued ? 1 : 0)}," +
                $"{mark?.SubmittedFrame},{mark?.EnqueuedTicks},{mark?.RenderTicks},{mark?.Clock.Position}," +
                $"{mark?.Clock.Qpc100ns},{(limited ? 1 : 0)},{onset},{latency:F3},{mark?.SubmittedTicks},{(stopped ? 1 : 0)}");
        }

        unmatched += onsets.Length - consumed;
        Console.Error.WriteLine($"requests={timings.Length},rejected={rejected},unprocessed={callbackFailures}," +
            $"loopback_missing={missed},loopback_unmatched={unmatched},output_stopped={stoppedRequests}");
        WritePercentiles("trigger_lateness_ms", dispatchMs);
        WritePercentiles("queue_to_mix_ms", renderMs);
        WritePercentiles("mix_to_submit_ms", submitMs);
        WritePercentiles("request_to_loopback_ms", loopbackMs);
        return rejected != 0 || callbackFailures != 0 || stoppedRequests != 0 || baselineErrors != 0 || missed != 0 || unmatched != 0
            || recorder is { DiscontinuousPackets: > 0 } or { InvalidTimestamps: > 0 } ? 1 : 0;
    }

    // Windows 上の Stopwatch は QPC。整数演算でキャプチャと同じ 100ns 単位に換算する。
    internal static ulong ToQpc100ns(long ticks) =>
        (ulong)((Int128)ticks * 10_000_000 / Stopwatch.Frequency);

    private static void WritePercentiles(string metric, List<double> values)
    {
        if (values.Count == 0)
            return;

        values.Sort();
        double Percentile(double p) => values[(int)Math.Ceiling(p * values.Count) - 1];
        Console.Error.WriteLine($"{metric}: count={values.Count},p50={Percentile(0.50):F3},p95={Percentile(0.95):F3}," +
            $"p99={Percentile(0.99):F3},max={values[^1]:F3}");
    }
}
