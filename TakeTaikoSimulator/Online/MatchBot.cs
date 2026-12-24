using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Online;

// みんなで演奏に入れる AUTO（12/17 たけらい「AUTO に上手さ。上級者・中級者・初級者・初心者」）
//   ・上手さは、段階ごとに決めた範囲の中から、AUTO を作るたびにランダムに決める（数字を一つずつ決めなくてよいように）
//   ・ミスは人間らしく：タイミングのずれ（可・不可）だけ。色をまちがえて叩くことはしない。音符が混んでいるところほどミスしやすい
//   ・連打は人間ができる速さまで（いちばん速くても1秒に16打）
//   演奏はホストの PC で先に計算しておき（Plan）、始まったら時間に合わせて成績を送る（BotRunner）
internal enum BotLevel { Expert, Middle, Beginner, Novice }

internal readonly record struct BotSkill(double Good, double Bad, double RollPerSecond)
{
    // 人間の連打の速さの上限
    public const double MaxRollPerSecond = 16;

    public static string Name(BotLevel level) => level switch
    {
        BotLevel.Expert => "上級者",
        BotLevel.Middle => "中級者",
        BotLevel.Beginner => "初級者",
        _ => "初心者",
    };

    // 段階ごとの範囲（良の割合・不可の割合・連打の速さ）。残りが可
    static (double Lo, double Hi) GoodRange(BotLevel level) => level switch
    {
        BotLevel.Expert => (0.90, 0.98),
        BotLevel.Middle => (0.72, 0.85),
        BotLevel.Beginner => (0.50, 0.65),
        _ => (0.30, 0.45),
    };
    static (double Lo, double Hi) BadRange(BotLevel level) => level switch
    {
        BotLevel.Expert => (0.00, 0.02),
        BotLevel.Middle => (0.03, 0.07),
        BotLevel.Beginner => (0.10, 0.18),
        _ => (0.22, 0.35),
    };
    static (double Lo, double Hi) RollRange(BotLevel level) => level switch
    {
        BotLevel.Expert => (13, 16),
        BotLevel.Middle => (10, 13),
        BotLevel.Beginner => (7, 10),
        _ => (4, 7),
    };

    public static BotSkill Pick(BotLevel level, Random random)
    {
        static double In((double Lo, double Hi) range, Random r) => range.Lo + (range.Hi - range.Lo) * r.NextDouble();
        double good = In(GoodRange(level), random), bad = In(BadRange(level), random);
        if (good + bad > 1) bad = 1 - good;
        return new BotSkill(good, bad, Math.Min(MaxRollPerSecond, In(RollRange(level), random)));
    }
}

internal static class MatchBot
{
    // 上手な AUTO ほど、分岐は上の譜面を通る
    static BranchType Path(BotLevel level) => level switch
    {
        BotLevel.Expert => BranchType.Master,
        BotLevel.Middle => BranchType.Expert,
        _ => BranchType.Normal,
    };

    static bool IsRegular(Note note) => note.Type is NoteType.Don or NoteType.Ka or NoteType.BigDon or NoteType.BigKa;

    // fixedPath：通る分岐を決めておくとき（バトンタッチは、全員同じ分岐）
    public static BotTimeline Plan(Course course, BotLevel level, BotSkill skill, Random random, BranchType? fixedPath = null)
    {
        var stats = new PlayStats();
        stats.Reset(course);
        BranchType path = fixedPath ?? Path(level);
        var notes = course.Notes.Where(n => n.Branch == null || n.Branch == path).OrderBy(n => n.TimeMs).ToArray();
        double[] regularTimes = notes.Where(IsRegular).Select(n => n.TimeMs).ToArray();
        double length = regularTimes.Length > 1 ? Math.Max(1000, regularTimes[^1] - regularTimes[0]) : 1000;
        double average = Math.Max(0.5, regularTimes.Length * 1000.0 / length);   // 1秒あたりの音符の数（曲全体）

        var steps = new List<(double, MatchStats)>();
        var rolls = new List<double>();
        var hits = new List<(double, int)>();
        // 叩いた所：左右を交互に。大きい音符は両手
        var taps = new List<(double, int)>();
        bool right = true;
        void Tap(double time, bool don, bool both)
        {
            int left = don ? 1 : 0;
            if (both || !right) taps.Add((time, MatchDetail.Tap(time, left)));
            if (both || right) taps.Add((time, MatchDetail.Tap(time, 3 - left)));
            right = !right;
        }
        var numbers = course.Notes.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i);   // 音符の番号（どの PC でも同じ）
        int combo = 0, good = 0, ok = 0, bad = 0;
        var rollHits = new List<(double, double, int)>();
        void Step(double time) => steps.Add((time, new MatchStats(stats.Score, (int)Math.Floor(stats.Gauge), combo, good, ok, bad)));

        foreach (Note note in notes)
        {
            if (IsRegular(note))
            {
                // その音符の前後1秒に何個あるか。混んでいるほど、不可・可が増える
                double local = CountWithin(regularTimes, note.TimeMs - 1000, note.TimeMs + 1000) / 2.0;
                double busy = Math.Clamp(Math.Pow(local / average, 0.8), 0.5, 2.5);
                double pBad = Math.Clamp(skill.Bad * busy, 0, 0.9);
                double goodShare = skill.Good / Math.Max(0.0001, skill.Good + (1 - skill.Good - skill.Bad));
                goodShare = Math.Clamp(goodShare - 0.1 * (busy - 1), 0.05, 1);
                double roll = random.NextDouble();
                PlayJudgement judge = roll < pBad ? PlayJudgement.Bad
                    : roll < pBad + (1 - pBad) * goodShare ? PlayJudgement.Good : PlayJudgement.Ok;
                stats.ApplyJudge(note, judge, path);
                if (judge == PlayJudgement.Bad) { bad++; combo = 0; }
                else { combo++; if (judge == PlayJudgement.Good) good++; else ok++; }
                if (judge != PlayJudgement.Bad)
                    Tap(note.TimeMs, note.Type is NoteType.Don or NoteType.BigDon, note.Type is NoteType.BigDon or NoteType.BigKa);
                hits.Add((note.TimeMs, numbers[note] * 4 + judge switch
                {
                    PlayJudgement.Good => MatchDetail.Good, PlayJudgement.Ok => MatchDetail.Ok, _ => MatchDetail.Bad,
                }));
                Step(note.TimeMs);
            }
            else if (note.IsRoll || note.IsBalloon)
            {
                // 連打・風船：その AUTO の速さで（少しだけ揺らす）。風船は打数で割れたらそこまで
                double duration = Math.Max(0, note.EndTimeMs - note.TimeMs);
                double rate = Math.Min(BotSkill.MaxRollPerSecond, skill.RollPerSecond * (0.9 + 0.15 * random.NextDouble()));
                int count = (int)Math.Floor(rate * duration / 1000.0);
                if (note.IsBalloon && note.BalloonCount > 0) count = Math.Min(count, note.BalloonCount);
                for (int i = 0; i < count; i++)
                {
                    stats.ApplyRollHit(note);
                    double at = note.TimeMs + (i + 1) * 1000.0 / rate;
                    rolls.Add(at);
                    rollHits.Add((note.TimeMs, at, numbers[note]));
                    Tap(at, true, false);
                    Step(at);
                    if (note.IsBalloon && i + 1 == note.BalloonCount) hits.Add((at, numbers[note] * 4 + MatchDetail.Popped));
                }
            }
        }
        double end = notes.Length == 0 ? 0 : notes.Max(n => Math.Max(n.TimeMs, n.EndTimeMs));
        double firstBar = course.BarLines.Count > 0 ? course.BarLines[0].TimeMs : 0;
        return new BotTimeline(steps.ToArray(), end, firstBar)
        {
            RollHits = rollHits.OrderBy(r => r.Item2).ToArray(), RollTimes = rolls.ToArray(), Hits = hits.OrderBy(h => h.Item1).ToArray(), Branch = (int)path,
            Taps = taps.OrderBy(t => t.Item1).ToArray(),
        };
    }

    static int CountWithin(double[] sorted, double from, double to)
    {
        int Lower(double value)
        {
            int lo = 0, hi = sorted.Length;
            while (lo < hi) { int mid = (lo + hi) / 2; if (sorted[mid] < value) lo = mid + 1; else hi = mid; }
            return lo;
        }
        return Lower(to) - Lower(from);
    }
}
