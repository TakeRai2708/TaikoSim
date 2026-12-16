using TakeTaikoSimulator.Scenes;
using System.Security.Cryptography;

DuelRoom Room() => new(new Uri("http://127.0.0.1:5189/duel/v1"),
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
    room == DuelRoom.FromPassphrase(endpoint, secret + "a") || room.Server.AbsolutePath != "/duel/v1")
    throw new Exception("duel routing");
var a = Join(room);
await Expect(a, "待って");
await Expect(Join(room, 2), "違います");
var b = Join(room);
await Expect(b, "開始まで");
await Expect(Join(room), "満室");
if (a.Started || b.Started) throw new Exception("early start");
await Expect(a, "相手 0");
if (!a.Started || !b.Started) throw new Exception("late start");
a.Report(123);
await Expect(b, "相手 123");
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
await Expect(a, "対戦中止");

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
Console.WriteLine("PASS: matching, countdown, live scores, win/loss, disconnect, draw");
