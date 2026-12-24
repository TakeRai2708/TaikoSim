using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Online;

// バトンタッチ演奏：どの音符を、だれが叩くか（12/22 たけらい。遊び方は TaikøNauts のローテプレイの録画を見た）
//   ・決めた小節ごとに、順番に交代する。交代は小節線のところ。小節線の上の音符は、次の人
//   ・連打・風船は、始まったときの担当が最後まで叩く
//   ・途中で抜けた人の番は、次の人が引き継ぐ。急に来ても困らないように、抜けてから 1.5秒より後に始まる番から
//   ・譜面分岐は、いつも達人譜面（人によって届くのが遅れると、分岐の決まり方が変わってしまうため）
//   全員が同じ譜面と同じ BatonRule で計算するので、だれの PC でも同じ答えになる
internal sealed class BatonPlan
{
    public const BranchType Path = BranchType.Master;
    const double TakeOverMs = 1500, EdgeMs = 0.5;
    readonly double[] bars;
    readonly int[] owners;

    public BatonRule Rule { get; }
    public BarLine[] Starts { get; }   // それぞれの番の、最初の小節線

    // 開始からのミリ秒 → 譜面の時刻（演奏画面は、最初の小節の3秒前から始まる。PlayScene.Restart）
    public static double ChartMs(Course course, double sinceStart) =>
        sinceStart - 3000 + Math.Min(0, course.BarLines.Count > 0 ? course.BarLines[0].TimeMs : 0);

    // みんなで段位（12/24）：turnOffset は、前の課題曲までに回った番の数（順番を続きから回す）。clock は「開始からのミリ秒 → この曲の譜面の時刻」
    public BatonPlan(Course course, BatonRule rule, int turnOffset = 0, Func<double, double>? clock = null)
    {
        Rule = rule;
        double last = course.Notes.Where(n => n.Branch is null or Path).Select(n => n.TimeMs).DefaultIfEmpty(0).Max();
        BarLine[] lines = course.BarLines.Where(b => b.Branch is null or Path).OrderBy(b => b.TimeMs)
            .GroupBy(b => Math.Round(b.TimeMs)).Select(g => g.First()).ToArray();
        bars = lines.Select(b => b.TimeMs).ToArray();
        Starts = lines.Where((b, i) => i % rule.Bars == 0 && (i == 0 || b.TimeMs <= last + EdgeMs)).ToArray();
        if (Starts.Length == 0) Starts = [new BarLine()];

        var gone = rule.Drops.ToDictionary(d => d.No, d => (clock?.Invoke(d.Ms) ?? ChartMs(course, d.Ms)) + TakeOverMs);
        owners = new int[Starts.Length];
        for (int i = 0; i < owners.Length; i++)
        {
            int start = (i + turnOffset) % rule.Order.Length;
            owners[i] = rule.Order[start];
            for (int step = 0; step < rule.Order.Length; step++)
            {
                int no = rule.Order[(start + step) % rule.Order.Length];
                if (gone.TryGetValue(no, out double at) && Starts[i].TimeMs >= at) continue;
                owners[i] = no;
                break;
            }
        }
    }

    public int Turns => owners.Length;
    public int Owner(int turn) => owners[Math.Clamp(turn, 0, owners.Length - 1)];
    public int OwnerAt(double ms) => Owner(TurnAt(ms));
    public bool IsLast(int turn) => turn >= owners.Length - 1;

    public int TurnAt(double ms)
    {
        int turn = 0;
        while (turn + 1 < Starts.Length && ms >= Starts[turn + 1].TimeMs - EdgeMs) turn++;
        return turn;
    }

    // 交代まで、あと何小節か（今の小節も1つに数える。最後の番なら 0）
    public int BarsLeft(double ms)
    {
        int turn = TurnAt(ms);
        if (IsLast(turn)) return 0;
        double end = Starts[turn + 1].TimeMs, from = Math.Max(ms, bars.Length > 0 ? bars[0] : 0);
        return Math.Max(1, bars.Count(b => b > from + EdgeMs && b <= end + EdgeMs));
    }
}

// みんなで1つの成績：届いた順ではなく、譜面の順に計算し直す（だれの PC でも同じ結果になる）
internal readonly record struct BatonScore(long Score, double Gauge, int Combo, int MaxCombo, int Good, int Ok, int Bad)
{
    // judged：音符の番号 → 判定（MatchDetail の 1〜3）。無ければ、まだ決まっていない
    // danNotes・from：みんなで段位のとき、課題曲ぜんぶの音符の数と、前の曲までの成績（点数・ゲージ・コンボを引き継ぐ。良可不可はこの曲だけ）
    public static BatonScore Compute(Course course, Func<int, int?> judged, int rollHits, int[]? danNotes = null, BatonScore from = default)
    {
        var stats = new PlayStats();
        stats.Reset(course, danNotes);
        stats.SetScore(from.Score);
        stats.SetGauge(from.Gauge);
        int combo = from.Combo, max = from.MaxCombo, good = 0, ok = 0, bad = 0;
        foreach (int index in Enumerable.Range(0, course.Notes.Count).Where(i => IsHit(course.Notes[i])).OrderBy(i => course.Notes[i].TimeMs))
        {
            if (judged(index) is not int result) continue;
            Note note = course.Notes[index];
            stats.ApplyJudge(note, result switch { MatchDetail.Good => PlayJudgement.Good, MatchDetail.Ok => PlayJudgement.Ok, _ => PlayJudgement.Bad }, BatonPlan.Path);
            if (result == MatchDetail.Good) good++; else if (result == MatchDetail.Ok) ok++; else bad++;
            combo = result is MatchDetail.Good or MatchDetail.Ok ? combo + 1 : 0;
            max = Math.Max(max, combo);
        }
        return new(stats.Score + 100L * rollHits, stats.Gauge, combo, max, good, ok, bad);
    }

    // 判定のある音符（達人譜面で通るものだけ）
    public static bool IsHit(Note note) => (note.Branch is null or BatonPlan.Path)
        && (note.Type is NoteType.Don or NoteType.Ka or NoteType.BigDon or NoteType.BigKa);
}
