using System.Net;

namespace TakeTaikoSimulator.Online;

// 成績の移り変わり（譜面の時刻 → その時点の成績）。時刻の順
internal sealed record BotTimeline((double TimeMs, MatchStats Stats)[] Steps, double EndMs, double FirstBarMs)
{
    // 連打した時刻・1つずつの判定（時刻の順。MatchDetail の番号）・通る譜面分岐（12/22）
    public double[] RollTimes { get; init; } = [];
    public (double TimeMs, int Hit)[] Hits { get; init; } = [];
    public (double NoteMs, double TimeMs, int Note)[] RollHits { get; init; } = [];   // 連打・風船の1打ずつ（バトンタッチ用）
    public (double TimeMs, int Tap)[] Taps { get; init; } = [];   // 叩いた所（MatchDetail.Taps の番号）
    public int Branch { get; init; }

    public MatchDetail DetailAt(double chartMs)
    {
        int taps = Taps.TakeWhile(t => t.TimeMs <= chartMs).Count();
        return new(RollTimes.Count(t => t <= chartMs), Branch,
            Hits.TakeWhile(h => h.TimeMs <= chartMs).TakeLast(MatchDetail.Keep).Select(h => h.Hit).ToArray())
        {
            MaxCombo = Steps.TakeWhile(s => s.TimeMs <= chartMs).Select(s => s.Stats.Combo).DefaultIfEmpty().Max(),
            TapCount = taps, Taps = Taps.Take(taps).TakeLast(MatchDetail.KeepTaps).Select(t => t.Tap).ToArray(),
        };
    }

    public MatchStats At(double chartMs)
    {
        MatchStats result = default;
        int lo = 0, hi = Steps.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (Steps[mid].TimeMs <= chartMs) { result = Steps[mid].Stats; lo = mid + 1; }
            else hi = mid - 1;
        }
        return result;
    }
}

// ホストの PC で、AUTO の成績を時間に合わせてルームに送る（12/17）
//   演奏画面の時計は「最初の小節の3秒前（小節が0より前ならそこから）」から始まるので、それに合わせる（PlayScene.Restart）
internal sealed class BotRunner
{
    const long RetryMs = 6000;
    // 先に送る時間：判定・叩いた所は、届いた側が音符の時刻に合わせて出すので、余裕をもって先に送る。
    //   点数・コンボ・ゲージは時刻が付いていないので、届くのにかかる分だけ（12/22：ほかの人の譜面を、自分と同じ位置で流すため）
    const double DetailAheadMs = 1000, StatsAheadMs = 300;
    readonly RoomClient client;
    readonly string match;
    readonly List<(string Key, BotTimeline Plan)> bots = new();
    // バトンタッチ：その時刻の担当（番号）を答える関数。仲良く演奏なら null
    readonly Func<BatonRule, double, int>? owner;
    volatile bool stopped;
    long start = long.MaxValue;

    public BotRunner(RoomClient client, string match, Func<BatonRule, double, int>? owner = null)
    {
        this.owner = owner;
        this.client = client;
        this.match = match;
    }

    public int Count => bots.Count;
    public void Add(string key, BotTimeline plan) => bots.Add((key, plan));
    public void Stop() => stopped = true;

    // ホストがスタートを押したあとに呼ぶ
    public void Start()
    {
        if (bots.Count == 0) return;
        var list = bots.ToArray();
        _ = Task.Run(() => Run(list));
    }

    async Task Run((string Key, BotTimeline Plan)[] list)
    {
        var done = new bool[list.Length];
        var batons = list.Select(b => owner == null ? null : new BotBaton(b.Key, b.Plan, owner)).ToArray();
        long lastOk = Environment.TickCount64;
        while (!stopped && done.Any(d => !d))
        {
            for (int i = 0; i < list.Length && !stopped; i++)
            {
                if (done[i]) continue;
                var (key, plan) = list[i];
                long now = Environment.TickCount64;
                bool started = now >= Interlocked.Read(ref start);
                // 譜面の時刻 = 開始からの時間 − 3秒 ＋ 最初の小節（0より前なら）
                double chartMs = started ? now - start - 3000 + Math.Min(0, plan.FirstBarMs) : double.NegativeInfinity;
                bool finished = started && chartMs > plan.EndMs + 1000;
                MatchStats stats = started ? plan.At(chartMs + StatsAheadMs) : default;
                try
                {
                    string reply = await client.BotReport(match, key, finished, stats, started ? plan.DetailAt(chartMs + DetailAheadMs) : MatchDetail.Empty);
                    lastOk = Environment.TickCount64;
                    var head = reply.Split(' ');
                    if (head.Length == 2 && long.TryParse(head[1], out long startIn) && head[0] != "gathering"
                        && Interlocked.Read(ref start) == long.MaxValue && startIn >= 0)
                        Interlocked.Exchange(ref start, now + startIn);
                    if (head[0] == "finished") return;
                    if (batons[i] is { } baton)
                    {
                        if (started) baton.Play(chartMs + DetailAheadMs);
                        await client.SyncBaton(match, baton.Link);
                        // 最後の判定が届く前に終わると、みんなの結果に入らない
                        finished &= chartMs > plan.EndMs + 1000 && baton.Link.Settled;
                    }
                    if (finished) done[i] = true;
                }
                catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
                {
                    return;   // ルームが終わった・新しい演奏に変わった
                }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
                {
                    if (Environment.TickCount64 - lastOk >= RetryMs) return;
                }
            }
            await Task.Delay(250);
        }
    }
}

// バトンタッチの AUTO：自分の番の音符だけを、時刻の順に送る
internal sealed class BotBaton(string key, BotTimeline plan, Func<BatonRule, double, int> owner)
{
    readonly int no = int.Parse(key["bot".Length..]);
    readonly Dictionary<int, int> rolls = new();
    int nextHit, nextRoll;
    public BatonLink Link { get; } = new(key, receive: false);

    public void Play(double untilMs)
    {
        if (Link.Rule is not { } rule) return;
        for (; nextHit < plan.Hits.Length && plan.Hits[nextHit].TimeMs <= untilMs; nextHit++)
        {
            var (time, hit) = plan.Hits[nextHit];
            // 風船が割れた時刻は、番が変わったあとのことがある。担当は、風船の始まりで決まる
            double at = hit % 4 == MatchDetail.Popped ? plan.RollHits.First(r => r.Note == hit / 4).NoteMs : time;
            if (owner(rule, at) == no) Link.AddHit(hit);
        }
        for (; nextRoll < plan.RollHits.Length && plan.RollHits[nextRoll].TimeMs <= untilMs; nextRoll++)
        {
            var (start, _, note) = plan.RollHits[nextRoll];
            if (owner(rule, start) != no) continue;
            Link.SetRoll(note, rolls[note] = rolls.GetValueOrDefault(note) + 1);
        }
    }
}
