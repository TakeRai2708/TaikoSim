using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace TakeTaikoSimulator.Charts;

// 譜面の難しさ（★より細かい数）。「おすすめ曲」で、今の実力より少しだけ難しい曲を探すのに使う
//   1/2 たけらいの記録 53譜面で比べた：フルコンできた譜面とできていない譜面を見分ける力は、★だけ 0.76・平均の速さ 0.75・この計算 0.79
//   ・1秒くらいの間の「音符の細かさ」（1秒に何個か）を音符ごとに出して、いちばん細かい1割の平均。それと、曲全体の平均の速さを、半分ずつ混ぜる
//   ・音符が多い曲ほど、つなげるのが難しいので、数の 0.15乗を掛ける（600個で 1倍）
//   ・連打・風船は数えない。分岐のある譜面は、達人で見る
public static class ChartPower
{
    private const int Version = 2;
    private const int Courses = (int)CourseType.Edit + 1;
    private static string CacheFile => Configs.DataPaths.Data("Cache", "ChartPower.txt");

    private sealed record Row(long WriteTime, float[] Power);
    private static readonly ConcurrentDictionary<string, Row> rows = new(StringComparer.OrdinalIgnoreCase);
    private static object? startedFor;
    private static int done, total;
    private static volatile bool ready;
    private static bool loaded;

    /// <summary>今の曲の一覧を、全部調べ終わったか</summary>
    public static bool Ready => ready;
    public static int Percent => total <= 0 ? 0 : Math.Clamp(Volatile.Read(ref done) * 100 / total, 0, 99);

    /// <summary>難しさ。まだ調べていない・音符が少なすぎるなら 0</summary>
    public static float Get(SongEntry song, CourseType course) =>
        (int)course is >= 0 and < Courses && rows.TryGetValue(song.Key, out Row? row) && row.WriteTime == song.WriteTime ? row.Power[(int)course] : 0f;

    public static float Of(Course course)
    {
        List<double> times = course.Notes.Where(n => !n.IsRoll && !n.IsBalloon && (n.Branch == null || n.Branch == BranchType.Master))
            .Select(n => n.TimeMs / 1000).OrderBy(t => t).ToList();
        if (times.Count < 20) return 0f;
        var fine = new double[times.Count - 1];
        double now = 0;
        for (int i = 1; i < times.Count; i++)
        {
            double gap = Math.Max(0.03, times[i] - times[i - 1]), keep = Math.Exp(-gap);
            now = now * keep + (1 - keep) / gap;
            fine[i - 1] = now;
        }
        Array.Sort(fine);
        int top = Math.Max(1, fine.Length / 10);
        double hardest = fine.AsSpan(fine.Length - top).ToArray().Average(), whole = times.Count / (times[^1] - times[0]);
        return (float)((hardest + whole) / 2 * Math.Pow(times.Count / 600.0, 0.15));
    }

    /// <summary>裏で調べ始める。前に調べた曲は、.tja が変わっていなければ読み直さない。演奏中は休む</summary>
    public static void Start(IReadOnlyList<SongCategory> categories, Func<bool> busy)
    {
        if (ReferenceEquals(startedFor, categories) || categories.Count == 0) return;
        lock (stateLock) { startedFor = categories; ready = false; }
        List<SongEntry> songs = categories.SelectMany(c => c.Songs).Where(s => !s.HasError).ToList();
        total = songs.Count;
        done = 0;
        new Thread(() => Run(categories, songs, busy)) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "ChartPower" }.Start();
    }

    private static readonly object runLock = new(), stateLock = new();
    // 調べ終わった。途中で曲の一覧が新しくなっていたら、新しい方の係に任せる
    private static void Finish(object forList) { lock (stateLock) if (ReferenceEquals(startedFor, forList)) ready = true; }

    private static void Run(object forList, List<SongEntry> songs, Func<bool> busy)
    {
        lock (runLock)   // 曲を読み直したときに、前の係と同時に動かないように
        {
            try
            {
                if (!loaded) { loaded = true; Load(); }
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                int read = 0;
                foreach (SongEntry song in songs)
                {
                    if (!ReferenceEquals(startedFor, forList)) return;   // 曲の一覧が新しくなった
                    if (!rows.TryGetValue(song.Key, out Row? row) || row.WriteTime != song.WriteTime)
                    {
                        while (busy()) Thread.Sleep(500);
                        rows[song.Key] = new Row(song.WriteTime, Measure(song));
                        if (++read % 500 == 0) Save();   // 途中で閉じても、次は続きから
                    }
                    Interlocked.Increment(ref done);
                }
                if (read > 0)
                {
                    var keep = songs.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (string key in rows.Keys) if (!keep.Contains(key)) rows.TryRemove(key, out _);
                    Save();
                    Console.WriteLine($"[譜面の難しさ] {read}曲を調べました（{System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:0.0}秒）");
                }
                Finish(forList);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[譜面の難しさ] 調べられませんでした：{ex.Message}");
                Finish(forList);   // 調べた分だけで選ぶ（ずっと「調べています」のままにしない）
            }
        }
    }

    private static float[] Measure(SongEntry song)
    {
        var power = new float[Courses];
        try
        {
            foreach (Course course in TjaParser.Load(song.TjaPath).Courses)
                if ((int)course.Type is >= 0 and < Courses) power[(int)course.Type] = Of(course);
        }
        catch { /* 読めない譜面は 0（おすすめに出さない） */ }
        return power;
    }

    // 1行に1曲：場所、.tja の更新日時、かんたん〜裏 の難しさ（タブ区切り）
    private static void Load()
    {
        try
        {
            if (!File.Exists(CacheFile)) return;
            using var reader = new StreamReader(CacheFile);
            if (reader.ReadLine() != $"v{Version}") return;
            while (reader.ReadLine() is string line)
            {
                string[] p = line.Split('\t');
                if (p.Length != 2 + Courses || !long.TryParse(p[1], out long time)) continue;
                var power = new float[Courses];
                bool ok = true;
                for (int i = 0; i < Courses; i++) ok &= float.TryParse(p[2 + i], NumberStyles.Float, CultureInfo.InvariantCulture, out power[i]) && float.IsFinite(power[i]);
                if (ok) rows[p[0]] = new Row(time, power);
            }
        }
        catch (Exception ex) { Console.WriteLine($"[譜面の難しさ] 前の結果を読めませんでした：{ex.Message}"); }
    }

    private static void Save()
    {
        try
        {
            var text = new StringBuilder($"v{Version}\n");
            foreach (var (key, row) in rows)
            {
                if (key.Contains('\t') || key.Contains('\n')) continue;
                text.Append(key).Append('\t').Append(row.WriteTime);
                foreach (float p in row.Power) text.Append('\t').Append(p.ToString("0.###", CultureInfo.InvariantCulture));
                text.Append('\n');
            }
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            string temp = CacheFile + ".tmp";
            File.WriteAllText(temp, text.ToString());
            File.Move(temp, CacheFile, true);
        }
        catch (Exception ex) { Console.WriteLine($"[譜面の難しさ] 保存できませんでした：{ex.Message}"); }
    }
}
