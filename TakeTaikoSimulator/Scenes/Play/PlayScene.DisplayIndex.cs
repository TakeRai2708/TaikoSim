using TakeTaikoSimulator.Charts;

namespace TakeTaikoSimulator.Scenes;

public partial class PlayScene
{
    // 曲の読み込み時に一度だけ作る。譜面の順番は変えず、判定には使わない。
    private const int DisplayBlockSize = 32;
    private DisplayBlock[] noteBlocks = [];
    private DisplayBlock[] barBlocks = [];
    private double[] barMaxTimes = [];

    private struct DisplayBlock()
    {
        public double First = double.PositiveInfinity;
        public double Last = double.NegativeInfinity;
        public double MinBpm = double.PositiveInfinity;
        public double MinScroll = double.PositiveInfinity;

        public void Include(double start, double end, double bpm, double scroll)
        {
            First = Math.Min(First, start);
            Last = Math.Max(Last, Math.Max(start, end));
            MinBpm = Math.Min(MinBpm, bpm);
            MinScroll = Math.Min(MinScroll, scroll);
        }
    }

    private void PrepareDisplayIndex(Course data)
    {
        noteBlocks = new DisplayBlock[(data.Notes.Count + DisplayBlockSize - 1) / DisplayBlockSize];
        for (int i = 0; i < data.Notes.Count; i++)
        {
            ref DisplayBlock block = ref noteBlocks[i / DisplayBlockSize];
            if (i % DisplayBlockSize == 0) block = new();
            Note note = data.Notes[i];
            double end = note.IsRoll || note.IsBalloon ? note.EndTimeMs : note.TimeMs;
            block.Include(note.TimeMs, end, note.Bpm, note.Scroll);
        }

        barBlocks = new DisplayBlock[(data.BarLines.Count + DisplayBlockSize - 1) / DisplayBlockSize];
        barMaxTimes = new double[data.BarLines.Count];
        double latest = double.NegativeInfinity;
        for (int i = 0; i < data.BarLines.Count; i++)
        {
            ref DisplayBlock block = ref barBlocks[i / DisplayBlockSize];
            if (i % DisplayBlockSize == 0) block = new();
            BarLine bar = data.BarLines[i];
            block.Include(bar.TimeMs, bar.TimeMs, bar.Bpm, bar.Scroll);
            if (bar.TimeMs > latest) latest = bar.TimeMs;
            barMaxTimes[i] = latest;
        }
    }

    // 元の先頭からの探索は、最初に指定時刻を超えた時点で終了する。
    // 分岐などで時刻が戻っても、そこまでの最大値なら同じ境界を二分探索できる。
    private int LastBarIndex(double timeMs)
    {
        int left = 0, right = barMaxTimes.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (barMaxTimes[mid] > timeMs) right = mid;
            else left = mid + 1;
        }
        return left - 1;
    }

    private bool Offscreen(in DisplayBlock block, double viewMs, float margin)
    {
        // 正方向だけなら、最も遅い速度で一番近い端を計算しても画面外のときだけ省ける。
        // 連打の末尾・風船の停止時間と、音符より幅の広い文字も含める。
        if (!(block.MinBpm > 0 && block.MinScroll > 0)) return false;
        if (viewMs < block.First)
            return GetX(block.First, block.MinBpm, block.MinScroll, viewMs) - margin > Graphics.Screen.Width;
        return viewMs > block.Last && GetX(block.Last, block.MinBpm, block.MinScroll, viewMs) + margin < 0;
    }
}
