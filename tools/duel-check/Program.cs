using TakeTaikoSimulator.Scenes;
using System.Security.Cryptography;
using System.Text;
using TakeTaikoSimulator.Online;

DuelRoom Room() => new(new Uri("http://127.0.0.1:5189/duel/v2"),
    Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
OnlineDuel Join(DuelRoom room, int course = 3) => new(room, typeof(Program).Assembly.Location, course);
async Task Expect(OnlineDuel client, string message)
{
    for (int i = 0; i < 120; i++)
    {
        if (client.Status.Contains(message)) return;
        await Task.Delay(50);
    }
    throw new Exception($"Expected {message}, got {client.Status}");
}

var endpoint = new Uri("http://127.0.0.1:5189/rooms/v1");
if (DuelRoom.FromPassphrase(endpoint, " 1234567 ") != null) throw new Exception("short passphrase");
var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
var room = DuelRoom.FromPassphrase(endpoint, secret) ?? throw new Exception("passphrase");
if (room != DuelRoom.FromPassphrase(endpoint, $" {secret} ") ||
    room == DuelRoom.FromPassphrase(endpoint, secret + "a") || room.Server.AbsolutePath != "/duel/v2")
    throw new Exception("duel routing");
var a = Join(room);
await Expect(a, "待って");
await Expect(Join(room, 2), "相手と異なります");
var b = Join(room);
await Expect(b, "開始まで");
await Expect(Join(room), "満員");
if (a.Started || b.Started) throw new Exception("early start");
await Expect(a, "相手 0");
if (!a.Started || !b.Started) throw new Exception("late start");
a.Report(123);
await Expect(b, "相手 123");
// 12/16 C：ゲージ・コンボ・良可不可も相手に届く
a.Report(new MatchStats(456, 87, 12, 10, 2, 1));
await Expect(b, "相手 456");
var seen = b.Rivals.Single().Stats;
if (seen != new MatchStats(456, 87, 12, 10, 2, 1)) throw new Exception($"rival stats {seen}");
a.Finish(200);
await Expect(a, "集計中");
b.Finish(100);
await Expect(a, "勝利");
await Expect(b, "敗北");

room = Room();
a = Join(room);
b = Join(room);
await Expect(a, "開始まで");
b.Leave();
await Expect(a, "対戦を中止しました");

var cancelled = a;
room = Room();
a = Join(room);
b = Join(room);
await Expect(b, "相手 0");
if (cancelled.Started) throw new Exception("started after cancellation");
a.Finish(300);
b.Finish(300);
await Expect(a, "引き分け");
await Expect(b, "引き分け");

// 12/16：古い版のゲーム（/duel/v1・点数だけ）も、今までどおり使える
using (var http = new HttpClient())
{
    string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    string chart = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    async Task<string> V1(string player, string match, long score, string action)
    {
        var response = await http.PostAsync("http://127.0.0.1:5189/duel/v1",
            new StringContent($"{key} {player} {chart} {match} {score} {action}"));
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }
    string p1 = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    string p2 = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    if (!(await V1(p1, "-", 0, "play")).EndsWith(" wait")) throw new Exception("v1 wait");
    var reply = (await V1(p2, "-", 0, "play")).Split(' ');
    if (reply.Length != 4 || reply[2] != "0") throw new Exception("v1 reply " + string.Join(' ', reply));
}

// 12/16 直し1：つながらなくても、すぐには中止しない（やり直してから、6秒で中止）
var offline = new OnlineDuel(new DuelRoom(new Uri("http://127.0.0.1:9/duel/v2"), Convert.ToHexString(RandomNumberGenerator.GetBytes(32))),
    typeof(Program).Assembly.Location, 3);
var watch = System.Diagnostics.Stopwatch.StartNew();
await Expect(offline, "不安定");
for (int i = 0; i < 200 && !offline.Status.Contains("対戦を中止しました"); i++) await Task.Delay(50);
if (!offline.Status.Contains("対戦を中止しました") || watch.ElapsedMilliseconds < 5500) throw new Exception($"retry {watch.ElapsedMilliseconds} {offline.Status}");
Console.WriteLine("PASS: matching, countdown, live scores, rival stats, win/loss, disconnect, draw, v1 compatibility, retry");
