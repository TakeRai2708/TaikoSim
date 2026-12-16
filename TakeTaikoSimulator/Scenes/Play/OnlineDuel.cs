using System.Security.Cryptography;
using System.Text;

namespace TakeTaikoSimulator.Scenes;

internal sealed record DuelRoom(Uri Server, string Key)
{
    public static DuelRoom? Read()
    {
        try
        {
            var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "online.txt"));
            if (lines.Length != 2 || lines[1].Trim().Length < 8 ||
                !Uri.TryCreate(lines[0].Trim(), UriKind.Absolute, out var uri) ||
                !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback)) return null;
            return new(new Uri(uri, "/duel/v1"),
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lines[1].Trim()))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

// The network task owns the protocol. The game thread only exchanges snapshots.
internal sealed class OnlineDuel
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 512
    };
    private long score;
    private volatile bool finished, leaving;
    private volatile string status = "接続中";
    private long start = long.MaxValue;
    public bool Started => Environment.TickCount64 >= Interlocked.Read(ref start);
    public string Status => status;
    public void Report(long value) => Interlocked.Exchange(ref score, value);
    public void Finish(long value) { Report(value); finished = true; }
    public void Leave() => leaving = true;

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
        try
        {
            string chart;
            using (var file = File.OpenRead(path))
                chart = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(
                    Convert.ToHexString(SHA256.HashData(file)) + "/" + course)));
            string player = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            string match = "-";
            while (true)
            {
                string action = leaving ? "leave" : finished ? "done" : "play";
                if (action == "leave" && match == "-") return;
                long mine = Interlocked.Read(ref score);
                using var body = new StringContent($"{room.Key} {player} {chart} {match} {mine} {action}");
                long sent = Environment.TickCount64;
                using var response = await Client.PostAsync(room.Server, body);
                response.EnsureSuccessStatusCode();
                string reply = await response.Content.ReadAsStringAsync();
                if (action == "leave") return;
                var parts = reply.Split(' ');
                if (parts.Length == 1)
                {
                    Abort(reply switch
                    {
                        "different" => "譜面または難易度が違います",
                        "full" => "満室です",
                        "gone" => "対戦中止（切断・時間切れ）",
                        _ => "サーバー応答エラー"
                    });
                    return;
                }
                if (!Guid.TryParseExact(parts[0], "N", out _)) throw new InvalidDataException();
                match = parts[0];
                if (parts.Length == 2 && parts[1] == "wait") status = "対戦相手を待っています";
                else
                {
                    if (parts.Length != 4 || !long.TryParse(parts[1], out long delay) ||
                        !long.TryParse(parts[2], out long rival)) throw new InvalidDataException();
                    long now = Environment.TickCount64;
                    // Estimate server time at the midpoint of the round trip.
                    if (!Started) Interlocked.Exchange(ref start, sent + (now - sent) / 2 + delay);
                    if (action == "done" && parts[3] == "1")
                    {
                        string result = mine == rival ? "引き分け" : mine > rival ? "勝利" : "敗北";
                        status = $"{result}　自分 {mine:N0}　相手 {rival:N0}";
                        return;
                    }
                    status = !Started ? $"開始まで {Math.Max(1, (delay + 999) / 1000)} 秒"
                        : action == "done" ? $"集計中　相手 {rival:N0}" : $"相手 {rival:N0}　差 {mine - rival:+#,0;-#,0;0}";
                }
                await Task.Delay(200);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException
            or OperationCanceledException or InvalidDataException or InvalidOperationException)
        {
            Abort("通信または譜面エラー・対戦中止");
        }
    }
}
