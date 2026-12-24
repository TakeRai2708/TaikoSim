using TakeTaikoSimulator.Charts;

namespace TakeTaikoSimulator.Scenes;

// 小節線を隠す指定でも移動先には使う。分岐の重複は普通譜面を基準にまとめる。
public sealed class TrainingTimeline
{
    private readonly double[] starts;

    /// <summary>譜面の終わり（最後の音符・#END の遅い方）</summary>
    public double EndMs { get; }
    public int Count => starts.Length;
    public int SpeedTenths { get; private set; } = 10;
    public double Rate => SpeedTenths / 10.0;
    public double this[int index] => starts[Math.Clamp(index, 0, Count - 1)];

    public TrainingTimeline(Course course)
    {
        starts = course.BarLines.Where(b => b.Branch == null || b.Branch == BranchType.Normal)
            .Select(b => b.TimeMs).Where(double.IsFinite).Distinct().Order().ToArray();
        if (starts.Length == 0) starts = new[] { 0.0 };
        EndMs = Math.Max(starts[^1], course.EndTimeMs);
        foreach (Note note in course.Notes) EndMs = Math.Max(EndMs, Math.Max(note.TimeMs, note.EndTimeMs));
    }

    public int At(double timeMs)
    {
        int found = Array.BinarySearch(starts, timeMs + 0.001);
        return Math.Clamp(found >= 0 ? found : ~found - 1, 0, Count - 1);
    }

    /// <summary>小節の終わり（＝次の小節の頭。最後の小節は譜面の終わり）</summary>
    public double EndOf(int measure) => measure + 1 < Count ? this[measure + 1] : EndMs;

    /// <summary>何小節目のどこか（2.5 なら、3小節目の真ん中）。譜面の流れで音符を置く場所に使う</summary>
    public double PositionOf(double timeMs)
    {
        int measure = At(timeMs);
        // 最後の小節は次の小節線が無いので、1つ前の小節と同じ長さ（それより長く続くなら、終わりまで）と見なす
        double end = measure + 1 < Count ? this[measure + 1]
            : Math.Max(EndMs + 1, measure > 0 ? this[measure] + this[measure] - this[measure - 1] : EndMs + 1);
        return measure + Math.Clamp((timeMs - this[measure]) / Math.Max(1, end - this[measure]), 0, 1);
    }

    public int Move(double timeMs, int direction) => Math.Clamp(At(timeMs) + Math.Sign(direction), 0, Count - 1);

    // 再開時は選択した小節の2小節前から助走する。先頭側に小節がなければ先頭で止める。
    public double LeadInStart(int targetMeasure)
    {
        int target = Math.Clamp(targetMeasure, 0, Count - 1);
        return starts[Math.Max(0, target - 2)];
    }
    public void SetSpeed(int tenths) => SpeedTenths = Math.Clamp(tenths, 5, 10);
}
