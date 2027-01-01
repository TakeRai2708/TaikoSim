namespace TakeTaikoSimulator.Charts;

/// <summary>「ランダムにえらぶ」の条件：難易度（null は全部）と、★の範囲。High が 10 なら、11 以上も入れる</summary>
public readonly record struct RandomFilter(CourseType? Course, int Low, int High)
{
    public const int Max = 10;
    public static readonly RandomFilter All = new(null, 1, Max);

    public static RandomFilter From(int course, int low, int high)
    {
        low = Math.Clamp(low, 1, Max);
        return new(course is >= 0 and <= (int)CourseType.Edit ? (CourseType)course : null, low, Math.Clamp(high, low, Max));
    }

    /// <summary>条件に合う難易度。★の範囲を全部にしているときは、★0（書いていない譜面）も入れる</summary>
    public bool Fits(CourseType type, int level) =>
        type <= CourseType.Edit && (Course == null || Course == type) && (level >= Low || Low == 1) && (level <= High || High == Max);

    public bool Fits(IEnumerable<(CourseType Type, int Level)> courses)
    {
        foreach (var (type, level) in courses) if (Fits(type, level)) return true;
        return false;
    }

    /// <summary>決まった曲で、カーソルを合わせる難易度。何もしぼっていなければ null（ふだんどおり）</summary>
    public CourseType? Pick(IReadOnlyList<(CourseType Type, int Level)> courses, CourseType last)
    {
        if (this == All) return null;
        CourseType? best = null;
        foreach (var (type, level) in courses)
        {
            if (!Fits(type, level)) continue;
            if (type == last) return type;      // 前に遊んだ難易度が合っていれば、それ
            if (best == null || type > best) best = type;
        }
        return best;
    }

    // 下と上が逆にならないように、動かした方に、もう片方を合わせる
    public RandomFilter WithLow(int low) { low = Math.Clamp(low, 1, Max); return this with { Low = low, High = Math.Max(High, low) }; }
    public RandomFilter WithHigh(int high) { high = Math.Clamp(high, 1, Max); return this with { High = high, Low = Math.Min(Low, high) }; }
}
