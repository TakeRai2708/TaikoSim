namespace TakeTaikoSimulator.Charts;

/// <summary>「ランダムにえらぶ」の条件：難易度（null は全部）と、★の範囲。High が 10 なら、11 以上も入れる</summary>
public readonly record struct RandomFilter(CourseType? Course, int Low, int High)
{
    public const int Max = 10;
    /// <summary>おにの表と裏を、両方（1/2 たけらい「表と裏も指定できるようにしたい」）。Course は Oni にしておく</summary>
    public bool BothOni { get; init; }
    private const int BothCode = (int)CourseType.Edit + 1;

    /// <summary>設定に残す番号：-1 すべて、0〜4 難易度（3 表・4 裏）、5 おにの表と裏</summary>
    public int Code => BothOni ? BothCode : Course is CourseType c ? (int)c : -1;
    public RandomFilter WithCode(int code) => From(code, Low, High);
    public static readonly RandomFilter All = new(null, 1, Max);

    public static RandomFilter From(int course, int low, int high)
    {
        low = Math.Clamp(low, 1, Max);
        return new(course is >= 0 and <= (int)CourseType.Edit ? (CourseType)course : course == BothCode ? CourseType.Oni : null, low, Math.Clamp(high, low, Max)) { BothOni = course == BothCode };
    }

    /// <summary>条件に合う難易度。★の範囲を全部にしているときは、★0（書いていない譜面）も入れる</summary>
    public bool Fits(CourseType type, int level) =>
        type <= CourseType.Edit && (Course == null || Course == type || BothOni && type == CourseType.Edit) && (level >= Low || Low == 1) && (level <= High || High == Max);

    public bool Fits(IEnumerable<(CourseType Type, int Level)> courses)
    {
        foreach (var (type, level) in courses) if (Fits(type, level)) return true;
        return false;
    }

    /// <summary>決まった曲で、カーソルを合わせる難易度。何もしぼっていなければ null（ふだんどおり）</summary>
    /// <param name="random">おにの表と裏を両方にしているとき、両方とも条件に合う曲で、どちらにするか</param>
    public CourseType? Pick(IReadOnlyList<(CourseType Type, int Level)> courses, CourseType last, Random? random = null)
    {
        if (this == All) return null;
        if (BothOni)
        {
            RandomFilter self = this;
            CourseType[] fits = courses.Where(c => self.Fits(c.Type, c.Level)).Select(c => c.Type).ToArray();
            return fits.Length == 0 ? null : fits[(random ?? Random.Shared).Next(fits.Length)];
        }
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
