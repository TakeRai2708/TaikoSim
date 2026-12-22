using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Online;

// 12/17：みんなで演奏の AUTO（Online/MatchBot.cs）の確認
//   密度が一定の譜面（16分のドン・カッ・大音符、連打、風船）で、段階ごとに200回ずつ演奏を計算する
static void Check(bool ok, string what)
{
    if (!ok) throw new Exception("Assertion failed: " + what);
}

string dir = Directory.CreateTempSubdirectory().FullName;
string tja = Path.Combine(dir, "bot.tja");
var body = new System.Text.StringBuilder();
for (int m = 0; m < 40; m++) body.Append(m % 10 == 9 ? "5000000000000008,\n" : "1212121112121214,\n");
body.Append("7000000000000008,\n");
File.WriteAllText(tja, "TITLE:Bot\nBPM:150\nOFFSET:0\nCOURSE:Oni\nLEVEL:8\nBALLOON:12\n#START\n" + body + "#END\n");
var course = TjaParser.Load(tja).Courses.First(c => c.Type == CourseType.Oni);
int regular = course.Notes.Count(n => n.Type is NoteType.Don or NoteType.Ka or NoteType.BigDon or NoteType.BigKa);
Check(regular == 36 * 16, $"regular notes {regular}");

var averages = new Dictionary<BotLevel, double>();
foreach (BotLevel level in Enum.GetValues<BotLevel>())
{
    double goodSum = 0, badSum = 0, scoreSum = 0, maxRate = 0;
    const int runs = 200;
    for (int seed = 0; seed < runs; seed++)
    {
        var random = new Random(seed * 31 + (int)level);
        var skill = BotSkill.Pick(level, random);
        Check(skill.RollPerSecond <= BotSkill.MaxRollPerSecond && skill.Good + skill.Bad <= 1, "skill range");
        var plan = MatchBot.Plan(course, level, skill, random);
        var last = plan.Steps[^1].Stats;
        // 色を間違えて叩くことはしない：ふつうの音符は、どれも良・可・不可のどれか1つ
        Check(last.Good + last.Ok + last.Bad == regular, "every regular note judged once");
        // 時刻は順番、点数は減らない、不可でコンボが切れる
        for (int i = 1; i < plan.Steps.Length; i++)
        {
            var (t0, s0) = plan.Steps[i - 1];
            var (t1, s1) = plan.Steps[i];
            Check(t1 >= t0 && s1.Score >= s0.Score, "monotonic");
            if (s1.Bad > s0.Bad) Check(s1.Combo == 0, "combo reset on bad");
            // 連打（点数だけが 100 増える）は、1秒に16打より速くならない
            if (s1.Score - s0.Score == 100 && s1.Good == s0.Good && s1.Ok == s0.Ok && s1.Bad == s0.Bad && t1 > t0)
                maxRate = Math.Max(maxRate, 1000.0 / (t1 - t0));
        }
        // 演奏画面に送るくわしい中身（12/22）：判定の数・連打の数が成績と合う
        Check(plan.Hits.Count(h => h.Hit % 4 == MatchDetail.Good) == last.Good && plan.Hits.Count(h => h.Hit % 4 == MatchDetail.Ok) == last.Ok
            && plan.Hits.Count(h => h.Hit % 4 == MatchDetail.Bad) == last.Bad, "details match stats");
        var detail = plan.DetailAt(plan.EndMs + 1000);
        Check(detail.Roll == plan.RollTimes.Length && detail.Hits.Length == MatchDetail.Keep && MatchDetail.IsValid(detail.ToString())
            && MatchDetail.Parse(detail.ToString()).Hits.SequenceEqual(detail.Hits), "detail text");
        Check(detail.TapCount == plan.Taps.Length && plan.Taps.Length >= last.Good + last.Ok + plan.RollTimes.Length && detail.Taps.Length == MatchDetail.KeepTaps
            && MatchDetail.Parse(detail.ToString()).Taps.SequenceEqual(detail.Taps), "taps");
        Check(detail.MaxCombo == plan.Steps.Max(s => s.Stats.Combo) && MatchDetail.Parse(detail.ToString()).MaxCombo == detail.MaxCombo, "max combo");
        goodSum += (double)last.Good / regular;
        badSum += (double)last.Bad / regular;
        scoreSum += last.Score;
    }
    double good = goodSum / runs, bad = badSum / runs;
    averages[level] = scoreSum / runs;
    Console.WriteLine($"{BotSkill.Name(level)}：良 {good:P1}・不可 {bad:P1}・平均 {scoreSum / runs:N0} 点・連打の最高 {maxRate:0.0} 打/秒");
    Check(maxRate <= BotSkill.MaxRollPerSecond + 0.01, "roll speed limit");
    // 段階ごとの範囲（密度が一定の譜面なので、ほぼ範囲どおりになる。少しの余裕をみる）
    var (goodLo, goodHi, badLo, badHi) = level switch
    {
        BotLevel.Expert => (0.88, 0.99, 0.0, 0.03),
        BotLevel.Middle => (0.70, 0.87, 0.02, 0.08),
        BotLevel.Beginner => (0.48, 0.67, 0.09, 0.19),
        _ => (0.28, 0.47, 0.20, 0.37),
    };
    Check(good >= goodLo && good <= goodHi && bad >= badLo && bad <= badHi, $"{level} ratios good={good} bad={bad}");
}
Check(averages[BotLevel.Expert] > averages[BotLevel.Middle] && averages[BotLevel.Middle] > averages[BotLevel.Beginner]
    && averages[BotLevel.Beginner] > averages[BotLevel.Novice], "skill order");

// 風船は打数（12）より多く叩かない
var balloonPlan = MatchBot.Plan(course, BotLevel.Expert, new BotSkill(1, 0, 16), new Random(1));
var balloon = course.Notes.First(n => n.IsBalloon);
int balloonHits = balloonPlan.Steps.Count(s => s.TimeMs > balloon.TimeMs && s.TimeMs <= balloon.EndTimeMs + 1);
Check(balloonHits <= 12, $"balloon hits {balloonHits}");
// ===== バトンタッチ（12/22）：だれの番か・AUTO が自分の番だけ叩くか・点数が届いた順で変わらないか =====
{
    var rule = new BatonRule([1, -1, 2], 7, []);
    var baton = new BatonPlan(course, rule);
    double BarMs(int bar) => course.BarLines[bar].TimeMs;
    Check(baton.Turns == 6 && baton.OwnerAt(-5000) == 1 && baton.OwnerAt(BarMs(7) - 1) == 1 && baton.OwnerAt(BarMs(7)) == -1
        && baton.OwnerAt(BarMs(14)) == 2 && baton.OwnerAt(BarMs(21)) == 1, $"baton owners {baton.Turns}");
    Check(baton.BarsLeft(-3000) == 7 && baton.BarsLeft(BarMs(6) + 1) == 1 && baton.BarsLeft(BarMs(7)) == 7 && baton.IsLast(5) && baton.BarsLeft(BarMs(36)) == 0, "bars left");
    // 抜けた人の番は、1.5秒より後に始まるものから次の人へ
    long dropAt = (long)(BarMs(14) - BatonPlan.ChartMs(course, 0));
    var after = new BatonPlan(course, rule with { Drops = [(-1, dropAt), (2, dropAt)] });
    Check(after.Owner(1) == -1 && after.Owner(2) == 2 && Enumerable.Range(3, 3).All(t => after.Owner(t) == 1), "take over");
    // 全員抜けても、止まらない
    Check(new BatonPlan(course, rule with { Drops = [(1, 0), (-1, 0), (2, 0)] }).Turns == 6, "everyone dropped");

    // 3人とも AUTO：それぞれが自分の番だけ送ると、合わせてちょうど全部の音符になる
    var rule3 = new BatonRule([-1, -2, -3], 3, []);
    var plan3 = new BatonPlan(course, rule3);
    var result = new Dictionary<int, int>();
    int rolls3 = 0;
    foreach (int no in new[] { -1, -2, -3 })
    {
        var time = MatchBot.Plan(course, BotLevel.Middle, BotSkill.Pick(BotLevel.Middle, new Random(no)), new Random(no), BatonPlan.Path);
        var bot = new BotBaton("bot" + no, time, (_, ms) => plan3.OwnerAt(ms));
        bot.Play(1e9);
        Check(bot.Link.Request(out _).EndsWith("- -"), "nothing before the rule arrives");
        bot.Link.Read($"0\n3 -1,-2,-3\n-\n0\n-\n-", []);
        bot.Play(1e9);
        while (!bot.Link.Settled)
        {
            var parts = bot.Link.Request(out var sent).Split(' ');
            int[] hits = BatonLink.Numbers(parts[3]);
            foreach (int hit in hits)
                if (hit % 4 != MatchDetail.Popped) { Check(plan3.OwnerAt(course.Notes[hit / 4].TimeMs) == no, "bot plays only its turn"); Check(result.TryAdd(hit / 4, hit % 4), "judged twice"); }
            foreach (var (note, count) in sent) { Check(plan3.OwnerAt(course.Notes[note].TimeMs) == no, "roll owner"); rolls3 += count; }
            bot.Link.Read($"{int.Parse(parts[2]) + hits.Length}\n3 -1,-2,-3\n-\n0\n-\n-", sent);
        }
    }
    Check(result.Count == regular && rolls3 > 0, $"all notes covered {result.Count}/{regular}");
    int? Judged(int i) => result.TryGetValue(i, out int r) ? r : null;
    var total = BatonScore.Compute(course, Judged, rolls3);
    Check(total.Good + total.Ok + total.Bad == regular && total.MaxCombo >= total.Combo, "baton totals");
    // 1人で全部叩いたときと、点数の出し方が同じ
    var solo = MatchBot.Plan(course, BotLevel.Expert, BotSkill.Pick(BotLevel.Expert, new Random(5)), new Random(5), BatonPlan.Path);
    var soloHits = solo.Hits.Where(h => h.Hit % 4 != MatchDetail.Popped).ToDictionary(h => h.Hit / 4, h => h.Hit % 4);
    var soloScore = BatonScore.Compute(course, i => soloHits.TryGetValue(i, out int r) ? r : null, solo.RollHits.Length);
    var expected = solo.Steps[^1].Stats;
    Check(soloScore.Score == expected.Score && (int)Math.Floor(soloScore.Gauge) == expected.Gauge && soloScore.Good == expected.Good && soloScore.Bad == expected.Bad,
        $"baton score {soloScore} / {expected}");
    Check(PlayStyle.Parse(new PlayStyle(true, 7, 2, true).ToString()) == new PlayStyle(true, 7, 2, true) && PlayStyle.Parse("x") == PlayStyle.Default, "style text");
    Console.WriteLine("PASS: baton turns, take over, bots play only their turn, score same as solo");
}
Directory.Delete(dir, true);
Console.WriteLine("PASS: skill ranges, judged once (no wrong color), combo, roll speed limit, skill order, balloon count");
