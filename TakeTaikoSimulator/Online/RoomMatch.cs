using System.Net;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Online;

// ルームのみんなで演奏（12/16 たけらい A：最大8人で同じ曲を同時に演奏して点数を競う。難易度は各自が選ぶ）
//   通信は裏のタスク。自分の成績を送り、ほかの人の成績を受け取る（RoomCore の report）
//     叩いたら、次の番を待たずにすぐ送る。受け取りは、4人までは 33ms ごと、5人からは 100ms ごと
//     （12/31 たけらい「判定と連打が遅延してるのめっちゃ違和感」：前は送るのも受け取るのも 0.2秒ごとで、0.3〜0.6秒遅れていた）
//   終わったあとも、ルームの画面に戻る（Close）までは3秒ごとに送る（結果画面にいる間にルームから外されないように）
internal sealed class RoomMatch : IOnlineMatch
{
    const long RetryMs = 6000;
    readonly RoomClient client;
    readonly string id;
    readonly Func<Scene> back;
    const int LanePaceMs = 33, CrowdPaceMs = 100, RelayPaceMs = 200, LanePeople = 4, MinGapMs = 12;
    readonly object gate = new();
    readonly SemaphoreSlim wake = new(0, 1);   // 叩いたので、すぐ送る
    MatchStats stats;
    MatchDetail detail = MatchDetail.Empty;
    volatile bool finished, leaving, closed;
    volatile string status = "接続中";
    volatile MatchRival[] rivals = [];
    long start = long.MaxValue;
    long openAt = long.MaxValue;   // 自分が幕を開けられる時刻（読み込みが終わるまでは MaxValue）
    volatile bool aborted;
    readonly DanMode dan;
    // 通信の往復の時間（新しい5回）。いちばん遅かった回を、開始までの余裕を決めるのに送る
    readonly Queue<long> trips = new();

    public BatonLink? Baton { get; }
    // バトンタッチは、順番が届いてから始める
    public bool Started => Environment.TickCount64 >= Interlocked.Read(ref start) && (Baton == null || Baton.Rule != null);
    public void Loaded(int ms) => Interlocked.CompareExchange(ref openAt, Environment.TickCount64 + ms, long.MaxValue);
    // 通信が切れたときは、待たずに幕を開ける（演奏画面に理由が出て、Esc で戻れる）
    public double OpensInMs => aborted ? 0
        : Interlocked.Read(ref start) is var at && at == long.MaxValue ? double.PositiveInfinity : at - Environment.TickCount64;
    public double LateMs => Interlocked.Read(ref start) is var at && at == long.MaxValue ? 0 : Environment.TickCount64 - at;
    public string Status => status;
    public bool ShowsRank => status == rankText;
    string? rankText;
    public IReadOnlyList<MatchRival> Rivals => rivals;
    public void Report(MatchStats value) { lock (gate) stats = value; }
    public void Report(MatchStats value, MatchDetail more)
    {
        bool fresh;
        lock (gate)
        {
            fresh = more.TapCount != detail.TapCount || more.Roll != detail.Roll || !more.Hits.AsSpan().SequenceEqual(detail.Hits);
            (stats, detail) = (value, more);
        }
        if (fresh) Wake();
    }
    void Wake() { try { wake.Release(); } catch (SemaphoreFullException) { } }   // もう知らせてある

    // 演奏中だけ：前の答えを待たずに、次々と送る（往復の時間の分だけ、遅れが減る）
    //   答えが前後して届いたら、古いほうは使わない。うまくいかなければ戻って、Run の作り直しにまかせる
    const int InFlightMax = 8;
    async Task Stream()
    {
        object order = new();
        int next = 0, shown = 0, flying = 0;
        bool stop = false;
        async Task One(int number)
        {
            MatchStats mine;
            MatchDetail more;
            lock (gate) (mine, more) = (stats, detail);
            try
            {
                long sent = Environment.TickCount64;
                string reply = await client.Report(id, false, mine, more);
                lock (order)
                {
                    if (stop || number < shown) return;
                    shown = number;
                    if (Handle(reply, sent, false, mine)) stop = true;
                }
            }
            catch (Exception) { lock (order) stop = true; }
            finally { Interlocked.Decrement(ref flying); }
        }
        while (!closed && !leaving && !finished && !Volatile.Read(ref stop))
        {
            if (Volatile.Read(ref flying) < InFlightMax)
            {
                Interlocked.Increment(ref flying);
                _ = One(++next);
            }
            await Pace();
        }
        lock (order) stop = true;   // あとから届く答えは使わない
    }

    // 次に送るまで待つ。中継サーバーは、回数を増やすと重くなるので、今までどおり
    async Task Pace()
    {
        if (!Started) { await Task.Delay(100); return; }   // 始まる前は、開ける時刻が早く届くように細かく聞く
        if (client.Server != null || finished) { await Task.Delay(RelayPaceMs); return; }
        bool lanes = rivals.Length < LanePeople;
        await Task.Delay(lanes ? MinGapMs : LanePaceMs);   // 続けて叩いても、送りすぎない
        await wake.WaitAsync((lanes ? LanePaceMs : CrowdPaceMs) - (lanes ? MinGapMs : LanePaceMs));
    }
    public void Finish(MatchStats value) { Report(value); finished = true; }
    public void Leave() => leaving = true;
    public Scene ReturnScene() => back();
    // ルームの画面に戻ったら、通信をやめる
    public void Close() => closed = true;

    public RoomMatch(RoomClient client, string id, Func<Scene> back, bool baton = false, DanMode dan = DanMode.None)
    {
        this.dan = dan;
        if (baton) Baton = new BatonLink();
        this.client = client;
        this.id = id;
        this.back = back;
        _ = Task.Run(Run);
    }

    void Abort(string reason)
    {
        // 開始前なら時計を止めたまま（Esc で戻る）。始まっていたら、手元の演奏はそのまま続けられる
        if (!Started) Interlocked.Exchange(ref start, long.MaxValue);
        status = reason;
        aborted = true;
    }

    async Task Run()
    {
        long lastOk = Environment.TickCount64;
        bool toldLoaded = false;
        // 途中でやめたときは、画面が先に閉じても（closed）、やめたことだけは必ず送る
        //   （送らないと、ルームが「演奏中」のまま8秒、AUTO がいると曲が終わるまで戻らなかった。12/22）
        while (!closed || leaving)
        {
            if (leaving)
            {
                try { await client.Drop(id); } catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
                return;
            }
            // バトンタッチは、自分の叩いた分が全部届くまで「終わった」と言わない
            bool done = finished && Baton?.Settled != false;
            MatchStats mine;
            MatchDetail more;
            lock (gate) (mine, more) = (stats, detail);
            string reply;
            long sent = Environment.TickCount64;
            try
            {
                if (!toldLoaded && Interlocked.Read(ref openAt) is var open && open != long.MaxValue)
                {
                    await client.Loaded(id, Math.Max(0, open - Environment.TickCount64), trips.DefaultIfEmpty(0).Max());
                    toldLoaded = true;
                }
                if (Baton != null) await client.SyncBaton(id, Baton);
                sent = Environment.TickCount64;   // ここまでの通信を入れると、開始の時刻の計算がずれる
                reply = await client.Report(id, done, mine, more);
                trips.Enqueue(Environment.TickCount64 - sent);
                if (trips.Count > 5) trips.Dequeue();
                lastOk = Environment.TickCount64;
            }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
            {
                Abort("ルームが解散されました（演奏はこのまま続けられます）");
                return;
            }
            catch (Exception)   // こわれた答えなど、何が起きても通信のタスクを止めない（止まると、順位も結果も動かなくなる）
            {
                if (Environment.TickCount64 - lastOk >= RetryMs)
                {
                    Abort("通信が切断されました（演奏はこのまま続けられます）");
                    return;
                }
                status = "通信が不安定です（再接続中）";
                await Task.Delay(500);
                continue;
            }
            if (Handle(reply, sent, done, mine))
            {
                // 終わったら順位はそのまま。ルームから外されないように連絡だけ続ける
                //   （ホストが次の曲を決めると前の演奏の ID は消えるので、report は使わない）
                while (!closed)
                {
                    await Task.Delay(3000);
                    if (closed) return;
                    try { await client.Status(); }
                    catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized) { return; }
                    catch (Exception) { }
                }
                return;
            }
            if (Started && !done && Baton == null && client.Server == null) await Stream();
            else await Pace();
        }
    }

    // 答えを読む。全員が終わっていたら true
    bool Handle(string reply, long sent, bool done, MatchStats mine)
    {
        var lines = reply.Split('\n');
        var head = lines[0].Split(' ');
        if (head.Length != 2 || !long.TryParse(head[1], out long startIn))
        {
            status = "サーバーから正しい応答がありません";
            return false;
        }
        string state = head[0];
        var list = new List<MatchRival>();
        foreach (string line in lines.Skip(1))
        {
            var parts = line.Split('\t');
            if (parts.Length != 7 || !int.TryParse(parts[1], out int course)
                || !MatchStats.TryParse(parts[2].Split(' '), 0, out MatchStats rival)) continue;
            list.Add(new MatchRival(parts[0], Chart.GetCourseName((CourseType)course), rival, parts[3] == "1", parts[4] == "1")
            {
                No = int.TryParse(parts[5], out int no) ? no : 0, CourseNo = course, Detail = MatchDetail.Parse(parts[6]),
            });
        }
        rivals = list.ToArray();
        long now = Environment.TickCount64;
        // 届くのが遅れて、もう開始時刻を過ぎていたら（マイナス）、すぐ始める
        if (state == "playing" && Interlocked.Read(ref start) == long.MaxValue)
            Interlocked.Exchange(ref start, sent + (now - sent) / 2 + startIn);
        if (state == "finished" && Interlocked.Read(ref start) == long.MaxValue)
        {
            Abort("演奏に参加できませんでした");
            return true;
        }

        int total = list.Count + 1;
        int rank = 1 + list.Count(r => !r.Dropped && r.Stats.Score > mine.Score);
        status = state switch
        {
            "gathering" or "loading" => "ほかの人を待っています",
            "finished" when dan != DanMode.None => "全員の結果がそろいました",
            "finished" when Baton != null => $"チームの結果　{mine.Score:N0}点",
            "finished" => $"{rank}位（{total}人中）　{mine.Score:N0}点",
            _ when !Started => $"開始まで {Math.Max(1, (startIn + 999) / 1000)} 秒",
            _ when done => "集計中（ほかの人の終了を待っています）",
            _ when dan != DanMode.None => "段位に挑戦中",
            _ when Baton != null => "バトンタッチ演奏中",
            _ => $"現在 {rank}位（{total}人中）",
        };
        if (state == "playing" && Started && !done) rankText = status;
        return state == "finished";
    }
}
