namespace TakeTaikoSimulator.Charts;

/// <summary>「おすすめ曲」の1曲。Above は、今フルコンできる難しさより何％上か。Odds は、フルコンボできる確率（％、5% きざみ）</summary>
public readonly record struct ChallengePick(string Key, CourseType Course, int Above, int Odds = 0);

// 「おすすめ曲」：まだ遊んでいない曲から、今の実力より少しだけ難しい譜面を 10曲
//   1/2 たけらい「今遊んでる曲よりちょっと難しいやつ。頑張ればフルコンボできるやつ」「新しい曲でちょっとむずいほうがいいかも」
//   ・今の実力：フルコンボした譜面の難しさ（ChartPower）の、上から3つの平均。3つ無ければ、クリアした譜面のまん中あたり
//   ・出す範囲：実力の 0〜15% 上。足りなければ、少しずつ広げる
//   ・お気に入り・最近遊んだ曲と同じジャンルは、出やすくする。日が変わると入れ替わる
public static class ChallengeList
{
    public const int Count = 10, NeedRecords = 3;

    public readonly record struct Record(CourseType Course, SongClearType Clear, float Power);
    public readonly record struct Skill(float Power, CourseType Main)
    {
        /// <summary>出す難易度か。おにで遊んでいる人には、裏も出す</summary>
        public bool Plays(CourseType course) => course == Main || Main == CourseType.Oni && course == CourseType.Edit;
    }

    /// <summary>今フルコンボできる難しさ。記録が少なくて分からなければ null</summary>
    public static Skill? Measure(IEnumerable<Record> records)
    {
        List<Record> known = records.Where(r => r.Power > 0 && r.Course <= CourseType.Edit).ToList();
        List<Record> full = known.Where(r => r.Clear >= SongClearType.FullCombo).OrderByDescending(r => r.Power).Take(3).ToList();
        List<Record> clear = known.Where(r => r.Clear >= SongClearType.Cleared).OrderByDescending(r => r.Power).ToList();
        if (clear.Count < NeedRecords) return null;
        float middle = clear[clear.Count / 2].Power;
        float power = full.Count == 0 ? middle * 0.95f : full.Average(r => r.Power);
        if (full.Count is 1 or 2) power = Math.Max(power, middle * 0.95f);
        // よく遊ぶ難易度：実力の元になった譜面の中で、いちばん上（裏は「おに」の仲間）
        CourseType main = (full.Count > 0 ? full : clear.Take(3)).Max(r => r.Course);
        return new Skill(power, main > CourseType.Oni ? CourseType.Oni : main);
    }

    /// <summary>フルコンボできる確率（0〜1）を、難しさから出す式を作る。今の記録に、なめらかな坂（ロジスティック曲線）を当てはめる</summary>
    //   1/2 たけらい「やっぱりフルコン確率●●％でもいいかも？」。記録が少ないと 0% や 100% に寄りすぎるので、
    //   「実力より 30% やさしい譜面は 2つともフルコン・ちょうど実力の譜面は半々・20% 難しい譜面は 2つともできなかった」という仮の記録を足しておく
    //   （フルコンした記録しか無い人に、少し難しい曲で「約95%」と出てしまったので、上の方を厳しくした）
    public static Func<float, double> Odds(Skill skill, IEnumerable<Record> records)
    {
        List<(double X, bool Full)> data = records.Where(r => r.Power > 0 && skill.Plays(r.Course))
            .Select(r => (r.Power / skill.Power - 1.0, r.Clear >= SongClearType.FullCombo)).ToList();
        data.AddRange([(-0.3, true), (-0.3, true), (0, true), (0, false), (0.2, false), (0.2, false)]);
        double bestMiddle = 0, bestWidth = 0.1, best = double.NegativeInfinity;
        for (double middle = -0.5; middle <= 0.5; middle += 0.02)
            for (double width = 0.08; width <= 0.3; width += 0.02)
            {
                double fit = 0;
                foreach (var (x, full) in data)
                {
                    double p = 1 / (1 + Math.Exp((x - middle) / width));
                    fit += Math.Log(Math.Max(1e-9, full ? p : 1 - p));
                }
                if (fit > best) (best, bestMiddle, bestWidth) = (fit, middle, width);
            }
        return power => 1 / (1 + Math.Exp((power / skill.Power - 1 - bestMiddle) / bestWidth));
    }

    public sealed record Song(string Key, string Title, string Genre, IReadOnlyList<(CourseType Course, float Power)> Courses);

    // (下, 上)：実力より何％上か。初めの3つは 3・4・3曲ずつ、残りは足りないときだけ
    private static readonly (float Low, float High, int Want)[] Bands =
        [(0f, 0.05f, 3), (0.05f, 0.10f, 4), (0.10f, 0.15f, 3), (-0.05f, 0f, Count), (0.15f, 0.25f, Count), (-0.20f, -0.05f, Count)];

    /// <param name="songs">まだ遊んでいない曲だけ</param>
    /// <param name="likes">ジャンルごとの好み（0〜1）</param>
    /// <param name="seed">同じ日・同じ人なら同じ数</param>
    public static List<ChallengePick> Build(Skill skill, IEnumerable<Song> songs, Func<string, double> likes, int seed)
    {
        var all = new List<(ChallengePick Pick, string Title, double Above, double Order)>();
        foreach (Song song in songs)
        {
            double weight = 1 + 2 * Math.Clamp(likes(song.Genre), 0, 1);
            foreach (var (course, power) in song.Courses)
            {
                if (power <= 0 || !skill.Plays(course)) continue;
                double above = power / skill.Power - 1;
                // 重みつきのくじ：曲ごとに決まった数なので、ほかの曲が増えたり減ったりしても、順番はあまり変わらない
                all.Add((new(song.Key, course, (int)Math.Round(above * 100)), song.Title, above, -Math.Log(Luck(song.Key, (int)course, seed)) / weight));
            }
        }
        all.Sort((a, b) => a.Order.CompareTo(b.Order));

        var picked = new List<(ChallengePick Pick, double Above)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 同じ曲（別の譜面・別のフォルダ）は1回だけ
        void Take(float low, float high, int want)
        {
            foreach (var one in all)
            {
                if (want <= 0 || picked.Count >= Count) return;
                if (one.Above < low || one.Above >= high || used.Contains(one.Title) || used.Contains(one.Pick.Key)) continue;
                used.Add(one.Title);
                used.Add(one.Pick.Key);
                picked.Add((one.Pick, one.Above));
                want--;
            }
        }
        foreach (var (low, high, want) in Bands.Take(3)) Take(low, high, want);
        Take(0f, 0.15f, Count);   // どれかの幅が足りなかった分は、まず 0〜15% の中で埋める
        foreach (var (low, high, want) in Bands.Skip(3)) Take(low, high, want);
        return picked.OrderBy(p => p.Above).Select(p => p.Pick).ToList();   // やさしい方から
    }

    // 0より大きく1以下の、曲と日で決まる数（string.GetHashCode は起動のたびに変わるので使わない）
    private static double Luck(string key, int course, int seed)
    {
        ulong h = 14695981039346656037UL ^ (uint)seed;
        foreach (char c in key) h = (h ^ char.ToUpperInvariant(c)) * 1099511628211UL;
        h = (h ^ (uint)course) * 1099511628211UL;
        h ^= h >> 31; h *= 0x9E3779B97F4A7C15UL; h ^= h >> 29;
        return ((h >> 11) + 1) / (double)(1UL << 53);
    }
}

// その日の10曲（SongHistory.json に残す。遊んで実力が変わっても、その日は同じ曲のまま）
internal sealed class ChallengeDay
{
    public string Day { get; set; } = "";
    public List<ChallengeEntry> Songs { get; set; } = new();
}

internal sealed class ChallengeEntry
{
    public string Key { get; set; } = "";
    public int Course { get; set; }
    public int Above { get; set; }
    public int Odds { get; set; }
}
