namespace TakeTaikoSimulator.Online;

// 演奏中に送る自分の成績（12/16 C：相手のゲージ・コンボも見せる）
//   文字にするときは「点数 ゲージ コンボ 良 可 不可」を空白で区切る（サーバーと同じ並び）
internal readonly record struct MatchStats(long Score, int Gauge, int Combo, int Good, int Ok, int Bad)
{
    public override string ToString() => $"{Score} {Gauge} {Combo} {Good} {Ok} {Bad}";

    // parts の start 番目から6つを読む。おかしな値なら false
    public static bool TryParse(string[] parts, int start, out MatchStats stats)
    {
        stats = default;
        if (parts.Length < start + 6) return false;
        if (!long.TryParse(parts[start], out long score) || score < 0) return false;
        var numbers = new int[5];
        for (int i = 0; i < 5; i++)
            if (!int.TryParse(parts[start + 1 + i], out numbers[i]) || numbers[i] < 0) return false;
        if (numbers[0] > 100) return false;
        stats = new MatchStats(score, numbers[0], numbers[1], numbers[2], numbers[3], numbers[4]);
        return true;
    }
}

// 成績のくわしい中身（12/22 たけらい「4人まではノーツの画面表示、5人以上は良・可・不可・連打」）。文字では「連打;分岐;判定,判定,…;叩いた回数;叩いた所,…;最大コンボ数」
//   Hits：新しい判定（音符の番号 × 4 ＋ 0 風船が割れた・1 良・2 可・3 不可）。毎回、最後の Keep 個を送るので、1回届かなくても次で追いつく
//   Taps：叩いた所（譜面の時刻 10ms きざみ × 4 ＋ 左縁0・左面1・右面2・右縁3）。最後の KeepTaps 個。相手の画面のミニ太鼓を、叩いた手の側で光らせる
//   TapCount：始まってから叩いた回数（同じ叩きを2回光らせないため）
//   Branch：最後に決まった譜面分岐（何番目の分岐か × 4 ＋ 普通0・玄人1・達人2）
internal sealed record MatchDetail(int Roll, int Branch, int[] Hits)
{
    public const int Keep = 24, KeepTaps = 20;
    public const int Popped = 0, Good = 1, Ok = 2, Bad = 3;
    public static readonly MatchDetail Empty = new(0, 0, []);

    public int TapCount { get; init; }
    public int MaxCombo { get; init; }   // リザルトに出す（MatchStats のコンボは、今のコンボ）
    public int[] Taps { get; init; } = [];

    public static int Tap(double chartMs, int part) => Math.Max(0, (int)(chartMs / 10)) * 4 + part % 4;

    public override string ToString() => $"{Roll};{Branch};{string.Join(',', Hits)};{TapCount};{string.Join(',', Taps)};{MaxCombo}";

    // ルームの処理が、中身を読まずに確かめるだけのもの
    public static bool IsValid(string text) => text.Length <= 450 && text.Count(c => c == ';') == 5
        && text.All(c => char.IsAsciiDigit(c) || c is ';' or ',');

    public static MatchDetail Parse(string text)
    {
        var parts = text.Split(';');
        if (parts.Length != 6 || !int.TryParse(parts[0], out int roll) || !int.TryParse(parts[1], out int branch)
            || !int.TryParse(parts[3], out int taps) || !int.TryParse(parts[5], out int maxCombo)) return Empty;
        return new MatchDetail(roll, branch, Numbers(parts[2])) { TapCount = taps, Taps = Numbers(parts[4]), MaxCombo = maxCombo };

        static int[] Numbers(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(h => int.TryParse(h, out int n) ? n : -1).Where(n => n >= 0).ToArray();
    }
}

// 相手1人の今の様子（自分は入れない）
internal sealed record MatchRival(string Name, string Course, MatchStats Stats, bool Done, bool Dropped)
{
    // ルームのみんなで演奏だけ：ルームに入った順の番号（AUTO はマイナス）・難易度の番号・くわしい中身
    public int No { get; init; }
    public int CourseNo { get; init; } = -1;
    public MatchDetail Detail { get; init; } = MatchDetail.Empty;
}
