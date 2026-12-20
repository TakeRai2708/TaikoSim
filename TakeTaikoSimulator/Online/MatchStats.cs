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

// 相手1人の今の様子（自分は入れない）
internal sealed record MatchRival(string Name, string Course, MatchStats Stats, bool Done, bool Dropped);
