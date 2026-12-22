using System.Net;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Online;

// ルームのみんなで演奏（12/16 たけらい A：最大8人で同じ曲を同時に演奏して点数を競う。難易度は各自が選ぶ）
//   通信は裏のタスク。演奏中は 0.2 秒ごとに自分の成績を送り、ほかの人の成績を受け取る（RoomCore の report）
//   終わったあとも、ルームの画面に戻る（Close）までは3秒ごとに送る（結果画面にいる間にルームから外されないように）
internal sealed class RoomMatch : IOnlineMatch
{
    const long RetryMs = 6000;
    readonly RoomClient client;
    readonly string id;
    readonly Func<Scene> back;
    readonly object gate = new();
    MatchStats stats;
    MatchDetail detail = MatchDetail.Empty;
    volatile bool finished, leaving, closed;
    volatile string status = "接続中";
    volatile MatchRival[] rivals = [];
    long start = long.MaxValue;

    public BatonLink? Baton { get; }
    // バトンタッチは、順番が届いてから始める
    public bool Started => Environment.TickCount64 >= Interlocked.Read(ref start) && (Baton == null || Baton.Rule != null);
    public string Status => status;
    public IReadOnlyList<MatchRival> Rivals => rivals;
    public void Report(MatchStats value) { lock (gate) stats = value; }
    public void Report(MatchStats value, MatchDetail more) { lock (gate) (stats, detail) = (value, more); }
    public void Finish(MatchStats value) { Report(value); finished = true; }
    public void Leave() => leaving = true;
    public Scene ReturnScene() => back();
    // ルームの画面に戻ったら、通信をやめる
    public void Close() => closed = true;

    public RoomMatch(RoomClient client, string id, Func<Scene> back, bool baton = false)
    {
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
    }

    async Task Run()
    {
        long lastOk = Environment.TickCount64;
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
                if (Baton != null) await client.SyncBaton(id, Baton);
                reply = await client.Report(id, done, mine, more);
                lastOk = Environment.TickCount64;
            }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
            {
                Abort("ルームが終わりました（演奏はそのまま続けられます）");
                return;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or InvalidDataException)
            {
                if (Environment.TickCount64 - lastOk >= RetryMs)
                {
                    Abort("通信が切れました（演奏はそのまま続けられます）");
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
                    catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { }
                }
                return;
            }
            await Task.Delay(200);
        }
    }

    // 答えを読む。全員が終わっていたら true
    bool Handle(string reply, long sent, bool done, MatchStats mine)
    {
        var lines = reply.Split('\n');
        var head = lines[0].Split(' ');
        if (head.Length != 2 || !long.TryParse(head[1], out long startIn))
        {
            status = "サーバー応答エラー";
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
        if (!Started && state != "gathering" && startIn >= 0 && Interlocked.Read(ref start) == long.MaxValue)
            Interlocked.Exchange(ref start, sent + (now - sent) / 2 + startIn);

        int total = list.Count + 1;
        int rank = 1 + list.Count(r => !r.Dropped && r.Stats.Score > mine.Score);
        status = state switch
        {
            "gathering" => "ほかの人を待っています",
            "finished" when Baton != null => $"みんなでつないだ結果　{mine.Score:N0}点",
            "finished" => $"{rank}位（{total}人中）　{mine.Score:N0}点",
            _ when !Started => $"開始まで {Math.Max(1, (startIn + 999) / 1000)} 秒",
            _ when done => "集計中（ほかの人が終わるのを待っています）",
            _ when Baton != null => "今 バトンタッチ演奏中",
            _ => $"今 {rank}位（{total}人中）",
        };
        return state == "finished";
    }
}
