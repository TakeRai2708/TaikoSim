namespace TakeAudio;

/// <summary>鳴っている間に読める記録（音切れ・遅れ・先読みの長さ）。出力を始めてからの合計。</summary>
/// <param name="Dropouts">Windows に渡す音が間に合わず、再生位置が止まった回数（音切れ）。</param>
/// <param name="LateWakes">音声スレッドが、周期の2倍より長く起きなかった回数。</param>
/// <param name="ShortQueueFallbacks">短い先読みから、ふつうの先読みに戻した回数。</param>
public readonly record struct LiveStats(long Dropouts, long LateWakes, double MaxWakeGapMs, int QueueFrames, long ShortQueueFallbacks, long ClippedSamples);

/// <summary>
/// 出力に先に書いておく長さを決める（音声スレッドだけが使う）。
/// ふだんは2周期分。演奏中だけ1周期分に短くして、音切れが出たら、その曲の間は2周期分に戻す。
/// </summary>
internal sealed class QueuePolicy
{
    internal const int MaxShortFailures = 3;   // この回数だめだったら、この出力ではもう短くしない
    private readonly uint capacity, shortTarget;
    private uint normal;
    private bool wanted, held;

    internal long Fallbacks { get; private set; }
    internal bool Short { get; private set; }

    /// <param name="periodFrames">1周期のフレーム数。分からなければ 0（短くしない）。</param>
    internal QueuePolicy(uint periodFrames, uint normalTarget, uint capacity)
    {
        this.capacity = capacity;
        normal = Math.Min(normalTarget, capacity);
        shortTarget = periodFrames > 0 && periodFrames < normal ? periodFrames : 0;
    }

    internal uint Next(bool wantShort)
    {
        if (wantShort && !wanted) held = false;   // 次の曲では、もう一度短いほうを試す
        wanted = wantShort;
        Short = wantShort && !held && shortTarget > 0 && Fallbacks < MaxShortFailures;
        return Short ? shortTarget : normal;
    }

    internal void OnDropout()
    {
        if (Short) { held = true; Fallbacks++; Short = false; }
        else normal = capacity;   // 2周期分でも足りなければ、使える長さいっぱいに
    }

    // 2周期分の先読みが空になった（まだ切れてはいないが、余裕がない）
    internal void OnEmpty()
    {
        if (!Short) normal = capacity;
    }
}

/// <summary>
/// 再生位置が、実際の時刻より遅れて戻らなくなったら「音切れ」と数える（音声スレッドだけが使う）。
/// 位置の読みは前後に揺れる機器があるので、続けて遅れたときだけ数える。
/// </summary>
internal sealed class DropoutDetector(ulong clockFrequency, double periodMs)
{
    private const int WarmUp = 20, Confirm = 3;
    private const double DriftPerMs = 0.0005;   // 時計どうしの進み方の違い（1秒で 0.5ms まで）は、音切れに数えない
    private int samples, behind;
    private double baseline, lowest, lastTime;

    internal bool Add(ulong position, ulong qpc100ns)
    {
        double time = qpc100ns / 10000d;
        double lag = time - position * 1000d / clockFrequency;
        if (samples < WarmUp)
        {
            baseline = samples == 0 ? lag : lag > baseline + periodMs * 0.75 ? lag : Math.Min(baseline, lag);
            lastTime = time;
            samples++;
            return false;
        }
        baseline = Math.Min(baseline + Math.Max(0, time - lastTime) * DriftPerMs, lag);
        lastTime = time;
        if (lag <= baseline + periodMs * 0.75) { behind = 0; return false; }
        lowest = behind == 0 ? lag : Math.Min(lowest, lag);
        if (++behind < Confirm) return false;
        behind = 0;
        baseline = lowest;
        return true;
    }
}
