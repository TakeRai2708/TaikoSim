using System.Security.Cryptography;
using System.Text;
using TakeTaikoSimulator.Online;

namespace TakeTaikoSimulator.Scenes;

internal sealed record DuelRoom(Uri Server, string Key)
{
    public static DuelRoom? FromPassphrase(Uri server, string passphrase)
    {
        string key = passphrase.Trim();
        if (key.Length < 8) return null;
        return new(new Uri(server, "/duel/v2"),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
    }
}

// The network task owns the protocol. The game thread only exchanges snapshots.
//   12/16：IOnlineMatch にして、相手のゲージ・コンボ・良可不可も受け取る（/duel/v2）。
//   通信が1回失敗しただけで中止にしない。最後に成功してから RetryMs までは、少し待ってやり直す
//   （サーバーは8秒応答が無いと切断あつかいにするので、それより短くする）
internal sealed class OnlineDuel : IOnlineMatch
{
    private const long RetryMs = 6000;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 512
    };
    private MatchStats stats;
    private readonly object gate = new();
    private volatile bool finished, leaving;
    private volatile string status = "接続中";
    private volatile MatchRival[] rivals = [];
    private long start = long.MaxValue;
    public bool Started => Environment.TickCount64 >= Interlocked.Read(ref start);
    public string Status => status;
    public IReadOnlyList<MatchRival> Rivals => rivals;
    public void Report(MatchStats value) { lock (gate) stats = value; }
    public void Finish(MatchStats value) { Report(value); finished = true; }
    // 点数だけを渡す古い呼び方（テスト用）
    public void Report(long score) => Report(new MatchStats(score, 0, 0, 0, 0, 0));
    public void Finish(long score) => Finish(new MatchStats(score, 0, 0, 0, 0, 0));
    public void Leave() => leaving = true;
    public Scene ReturnScene() => new OnlineScene();

    public OnlineDuel(DuelRoom room, string path, int course)
    {
        _ = Task.Run(() => Run(room, path, course));
    }

    private void Abort(string reason)
    {
        // Before the start, keep the clock stopped until Esc. Otherwise finish locally.
        if (!Started) Interlocked.Exchange(ref start, long.MaxValue);
        status = reason;
    }

    private async Task Run(DuelRoom room, string path, int course)
    {
        string chart, player;
        try
        {
            using (var file = File.OpenRead(path))
                chart = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(
                    Convert.ToHexString(SHA256.HashData(file)) + "/" + course)));
            player = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Abort("譜面を読み込めなかったため、対戦を中止しました");
            return;
        }
        string match = "-";
        long lastOk = Environment.TickCount64;
        while (true)
        {
            string action = leaving ? "leave" : finished ? "done" : "play";
            if (action == "leave" && match == "-") return;
            MatchStats mine;
            lock (gate) mine = stats;
            // 開始前の点数は 0（サーバーが開始前の点数を受け付けないため）
            if (match == "-") mine = default;
            string reply;
            long sent = Environment.TickCount64;
            try
            {
                using var body = new StringContent($"{room.Key} {player} {chart} {match} {action} {mine}");
                using var response = await Client.PostAsync(room.Server, body);
                response.EnsureSuccessStatusCode();
                reply = await response.Content.ReadAsStringAsync();
                lastOk = Environment.TickCount64;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
            {
                if (action == "leave") return;
                // 400（送った内容がおかしい）はやり直しても同じなので、すぐ中止
                bool badRequest = e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest };
                if (badRequest || Environment.TickCount64 - lastOk >= RetryMs)
                {
                    Abort("通信が切断されたため、対戦を中止しました");
                    return;
                }
                status = "通信が不安定です（再接続中）";
                await Task.Delay(500);
                continue;
            }
            if (action == "leave") return;
            if (!Handle(reply, sent, action, mine, ref match)) return;
            await Task.Delay(200);
        }
    }

    // サーバーの返事を読む。続けるなら true
    private bool Handle(string reply, long sent, string action, MatchStats mine, ref string match)
    {
        var parts = reply.Split(' ');
        if (parts.Length == 1)
        {
            Abort(reply switch
            {
                "different" => "譜面または難易度が相手と異なります",
                "full" => "ルームが満員です",
                "gone" => "切断または時間切れのため、対戦を中止しました",
                _ => "サーバーから正しい応答がありません"
            });
            return false;
        }
        if (!Guid.TryParseExact(parts[0], "N", out _))
        {
            Abort("サーバーから正しい応答がありません");
            return false;
        }
        match = parts[0];
        if (parts.Length == 2 && parts[1] == "wait")
        {
            status = "対戦相手を待っています";
            return true;
        }
        if (parts.Length != 9 || !long.TryParse(parts[1], out long delay)
            || !MatchStats.TryParse(parts, 3, out MatchStats rival))
        {
            Abort("サーバーから正しい応答がありません");
            return false;
        }
        bool rivalDone = parts[2] == "1";
        rivals = [new MatchRival("相手", "", rival, rivalDone, false)];
        long now = Environment.TickCount64;
        // Estimate server time at the midpoint of the round trip.
        if (!Started) Interlocked.Exchange(ref start, sent + (now - sent) / 2 + delay);
        if (action == "done" && rivalDone)
        {
            string result = mine.Score == rival.Score ? "引き分け" : mine.Score > rival.Score ? "勝利" : "敗北";
            status = $"{result}　自分 {mine.Score:N0}　相手 {rival.Score:N0}";
            return false;
        }
        status = !Started ? $"開始まで {Math.Max(1, (delay + 999) / 1000)} 秒"
            : action == "done" ? $"集計中　相手 {rival.Score:N0}"
            : $"相手 {rival.Score:N0}　差 {mine.Score - rival.Score:+#,0;-#,0;0}";
        return true;
    }
}
