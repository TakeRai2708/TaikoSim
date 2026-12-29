using TakeTaikoSimulator.Charts;

namespace TakeTaikoSimulator.Online;

// みんなで段位「ゲージ共有」（12/24）：全員が叩いた成績を合わせて、1つの段位として合否を決める
//   ・ゲージ：全員のゲージの平均（1人が叩いた分は、1÷人数だけ増える）
//   ・良・可・不可・連打・スコアなど：全員の合計。合格に必要な数・許される数は、人数倍してから、難しさの倍率を掛ける
//   ・最大コンボ：曲ごとに、全員の最大コンボの合計
//   ・途中で抜けた人の分は、成績も人数も数えない（12/24 たけらい「②A」：残った人数に合わせて条件を減らす）
//   全員が同じ数字から計算するので、だれの PC でも同じ合否になる
internal sealed class DanTeam
{
    const int PerSong = 6;
    readonly DanCourse source;
    readonly int need, allow;
    int people;

    // 合わせた成績。条件パネル・結果画面は、これを1人分の段位と同じように表示する
    public DanPlay Play { get; }

    public DanTeam(DanCourse source, int need, int allow)
    {
        (this.source, this.need, this.allow) = (source, need, allow);
        var course = new DanCourse
        {
            JsonPath = source.JsonPath, FolderPath = source.FolderPath, Title = source.Title, DanIndex = source.DanIndex, Gauge = source.Gauge,
            PlatePath = source.PlatePath, ShodanTextPaths = source.ShodanTextPaths,
            ShodanRedTextPaths = source.ShodanRedTextPaths, ShodanGoldTextPaths = source.ShodanGoldTextPaths,
        };
        course.Songs.AddRange(source.Songs);
        Play = new DanPlay(course);
        SetPeople(1);
    }

    public int People => people;

    void SetPeople(int count)
    {
        if (count == people) return;
        people = count;
        Play.Course.Exams.Clear();
        Play.Course.Exams.AddRange(source.Exams.Select(e => Scale(source, e, count, need, allow)));
    }

    // 条件1つを、人数と難しさに合わせる
    public static DanExam Scale(DanCourse course, DanExam exam, int people, int need, int allow)
    {
        long Border(long value, int song)
        {
            if (value <= 0) return value;   // 0 は「条件なし」
            if (exam.IsLess) return Math.Max(1, (long)Math.Round(value * people * allow / 100.0));
            long border = (long)Math.Ceiling(value * people * need / 100.0 - 1e-9);
            // 良・叩けた数は、音符の数をこえると絶対に合格できないので、全部叩けば届く数で止める
            if (exam.Type is DanExamType.Great or DanExamType.Hit or DanExamType.MaxCombo)
            {
                long Notes(DanSong s) => s.NoteCounts.Min();
                long all = (exam.PerSong && exam.Type != DanExamType.MaxCombo ? Notes(course.Songs[Math.Min(song, course.Songs.Count - 1)]) : course.Songs.Sum(Notes)) * people;
                if (all > 0) border = Math.Min(border, Math.Max(all, value * people));   // 元から届かない条件は、そのまま
            }
            return border;
        }
        return new DanExam { Type = exam.Type, Thresholds = exam.Thresholds.Select((t, i) => new DanThreshold(Border(t.Red, i), Border(t.Gold, i))).ToArray() };
    }

    // ===== 送る数字：ゲージ（×100）、曲ごとに 良・可・不可・連打・最大コンボ・スコア（MatchDetail.Hits に入れる） =====
    public static int[] Pack(DanPlay dan) =>
        [Hundredths(dan.Gauge), .. dan.Tallies.SelectMany(t => new[] { t.Great, t.Good, t.Miss, t.Roll, t.MaxCombo, (int)Math.Clamp(t.Score, 0, int.MaxValue) })];

    // Pack の逆：1人分の成績に戻す（個別ゲージの結果で、友達のを見るときに使う）
    public static DanPlay Unpack(DanCourse course, int[] numbers, bool done)
    {
        var play = new DanPlay(course) { Gauge = numbers.Length > 0 ? Math.Min(100, numbers[0] / 100.0) : 0 };
        for (int song = 0; song < play.Tallies.Length; song++)
        {
            int Item(int item) => 1 + song * PerSong + item is var at && at < numbers.Length ? numbers[at] : 0;
            DanSongTally tally = play.Tallies[song];
            (tally.Great, tally.Good, tally.Miss, tally.Roll, tally.MaxCombo, tally.Score) = (Item(0), Item(1), Item(2), Item(3), Item(4), Item(5));
            if (done || tally.Great + tally.Good + tally.Miss + tally.Roll > 0) play.SongIndex = song;
        }
        return play;
    }

    static int Hundredths(double gauge) => (int)Math.Round(gauge * 100);

    // others：ほかの人（途中で抜けた人は入れない）の数字
    public void Update(DanPlay mine, IReadOnlyList<int[]> others)
    {
        SetPeople(others.Count + 1);
        int[][] all = [Pack(mine), .. others];
        Play.SongIndex = mine.SongIndex;
        Play.Gauge = all.Sum(n => n.Length > 0 ? n[0] : 0) / 100.0 / all.Length;
        for (int song = 0; song < Play.Tallies.Length; song++)
        {
            long Sum(int item) => all.Sum(n => 1 + song * PerSong + item < n.Length ? (long)n[1 + song * PerSong + item] : 0);
            DanSongTally tally = Play.Tallies[song];
            (tally.Great, tally.Good, tally.Miss, tally.Roll, tally.MaxCombo, tally.Score) =
                ((int)Sum(0), (int)Sum(1), (int)Sum(2), (int)Sum(3), (int)Sum(4), Sum(5));
        }
    }
}
