using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.Scenes;
using System.Net;

var server = args.FirstOrDefault() ?? "http://127.0.0.1:5189";
// 12/16 B：同じテストを、中継サーバー（HTTP）と、サーバーなしで RoomCore を直接呼ぶ形（EOS のホストと同じ）の両方で流す
var local = new RoomCore();
var transports = new (string Label, Func<RoomClient> Make)[]
{
    ("http", () => new RoomClient(server)),
    ("local", () => new RoomClient(new LocalRoomTransport(local))),
};
static void Check(bool ok)
{
    if (!ok) throw new Exception("Assertion failed");
}
static async Task Denied(Task request, HttpStatusCode status = HttpStatusCode.Unauthorized)
{
    try { await request; }
    catch (HttpRequestException e) when (e.StatusCode == status) { return; }
    throw new Exception("Access should have been denied");
}

foreach (var (label, Client) in transports)
foreach (string mode in new[] { "public", "password", "invite" })
{
    var host = Client();
    var guest = Client();
    await host.Enter(true, "テスト ルーム", mode, "ひみつ");
    Check((await guest.List()).Contains(host.Id) == (mode == "public"));
    if (mode != "public") await Denied(guest.Enter(false, host.Id, "", "wrong"));
    var code = mode == "invite" ? await host.Invite() : host.Id;
    await guest.Enter(false, code, "", "ひみつ");
    if (mode == "invite") await Denied(Client().Enter(false, code, "", ""));
    Check(guest.Name == host.Name && guest.Mode == mode);
    if (mode == "public")
    {
        for (int i = 2; i < 8; i++) await Client().Enter(false, code, "", "");
        await Denied(Client().Enter(false, code, "", ""), HttpStatusCode.Conflict);
        Check((await host.Status()).StartsWith("8\n"));
    }
    var root = Directory.CreateTempSubdirectory();
    try
    {
        string songs = Path.Combine(root.FullName, "Songs");
        string tja = Path.Combine(root.FullName, "sample.tja");
        File.WriteAllText(tja, "TITLE:Test\nWAVE:music.wav\nBPM:120\n#START\n1,\n#END");
        File.WriteAllBytes(Path.Combine(root.FullName, "music.wav"), "RIFF0000WAVE"u8.ToArray());
        var pack = SharedSong.Pack(tja, "アニメ");
        await Denied(guest.Upload(pack));
        await host.Upload(pack);
        var state = (await guest.Status()).Split('\n');
        var hash = state[1];
        var info = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(state[2])).Split('\n');
        Check(info[3] == "アニメ　Test" && !SharedSong.Owned([], info));
        var received = await guest.Download(hash);
        Check(received.SequenceEqual(pack));
        if (mode == "public")
        {
            Directory.CreateDirectory(Path.Combine(songs, "02"));
            File.WriteAllText(Path.Combine(songs, "02/box.def"), "#GENRE:アニメ");
        }
        Check(SharedSong.Save(songs, [], received, hash));
        var existing = Directory.GetFiles(songs, "*.tja", SearchOption.AllDirectories);
        Check(SharedSong.Owned(existing, info));
        Check(existing.Length == 1 && !SharedSong.Save(songs, existing, received, hash));
        Check(File.ReadAllBytes(existing[0]).SequenceEqual(File.ReadAllBytes(tja)));
        var category = Directory.GetParent(existing[0])!.Parent!;
        Check(File.ReadAllText(Path.Combine(category.FullName, "box.def")).Contains("#GENRE:アニメ"));
        if (mode == "public") Check(category.Name == "02");
        received[^1] ^= 1;
        try { SharedSong.Save(songs, [], received, hash); throw new Exception("tamper"); }
        catch (InvalidDataException) { }
        File.WriteAllText(tja, "WAVE:../music.wav");
        try { SharedSong.Pack(tja, "アニメ"); throw new Exception("path"); }
        catch (InvalidDataException) { }
    }
    finally { root.Delete(true); }
    await host.Leave();
    await Denied(guest.Status(), HttpStatusCode.NotFound);
    Console.WriteLine($"PASS: {label} {mode}, admission, transfer, categorization, duplicate and tamper checks");
}

// ===== 12/16 A：みんなで演奏 =====
static async Task Until(Func<bool> condition, string what, int seconds = 12)
{
    for (int i = 0; i < seconds * 20; i++)
    {
        if (condition()) return;
        await Task.Delay(50);
    }
    throw new Exception("Timed out: " + what);
}

foreach (var (label, Client) in transports)
{
    var host = Client();
    var a = Client();
    var b = Client();
    await host.Enter(true, "みんなで演奏", "public", "");
    await a.Enter(false, host.Id, "", "");
    await b.Enter(false, host.Id, "", "");
    var root = Directory.CreateTempSubdirectory();
    try
    {
        string tja = Path.Combine(root.FullName, "sample.tja");
        File.WriteAllText(tja, "TITLE:Match\nWAVE:music.wav\nBPM:120\n#START\n1,\n#END");
        File.WriteAllBytes(Path.Combine(root.FullName, "music.wav"), "RIFF0000WAVE"u8.ToArray());
        await Denied(host.StartMatch("0"), HttpStatusCode.BadRequest);   // 配布前は始められない
        await host.Upload(SharedSong.Pack(tja, "テスト"));
        string digest = (await a.Status()).Split('\n')[1];
        await Denied(a.StartMatch(digest), HttpStatusCode.BadRequest);   // ホスト以外は始められない
        string match = await host.StartMatch(digest);
        Check((await a.Status()).Split('\n')[3] == $"{match} gathering 0 0");
        await host.Ready(match, 3, "ホスト");
        await a.Ready(match, 1, "エー\tさん");   // タブなどは名前から消える
        await Denied(a.Ready(match, 9, "x"), HttpStatusCode.BadRequest);   // 難易度は 0〜4
        await Denied(a.Go(match), HttpStatusCode.BadRequest);              // スタートはホストだけ
        Check((await a.Status()).Split('\n')[3] == $"{match} gathering 2 1");
        Check((await b.Status()).Split('\n')[3] == $"{match} gathering 2 0");
        await host.Go(match);
        Check((await b.Status()).Split('\n')[3] == $"{match} playing 2 0");
        await Denied(b.Ready(match, 3, "おそい"), HttpStatusCode.BadRequest);   // 始まったあとは参加できない
        await Denied(b.Report(match, false, default), HttpStatusCode.NotFound); // 参加していない人は報告できない

        var playHost = new RoomMatch(host, match, () => new OnlineScene());
        var playA = new RoomMatch(a, match, () => new OnlineScene());
        Check(!playHost.Started);
        await Until(() => playHost.Started && playA.Started, "start");
        playHost.Report(new MatchStats(1000, 50, 10, 9, 1, 0));
        playA.Report(new MatchStats(2000, 60, 20, 18, 2, 0));
        await Until(() => playHost.Rivals.Count == 1 && playHost.Rivals[0].Stats.Score == 2000, "rival score");
        var rival = playHost.Rivals[0];
        Check(rival.Name == "エーさん" && rival.Course == "ふつう" && rival.Stats == new MatchStats(2000, 60, 20, 18, 2, 0));
        await Until(() => playHost.Status.Contains("2位"), "rank");
        playA.Finish(new MatchStats(3000, 80, 30, 28, 2, 0));
        playHost.Finish(new MatchStats(1500, 55, 12, 10, 2, 0));
        await Until(() => playHost.Status.StartsWith("2位（2人中）") && playA.Status.StartsWith("1位（2人中）"), "result");
        var finishedLine = (await b.Status()).Split('\n')[3];
        if (finishedLine != $"{match} finished 2 0") throw new Exception("finished line: " + finishedLine);
        playHost.Close();
        playA.Close();

        // 途中で抜けた人は「切断」になり、ほかの人の演奏は続く
        string second = await host.StartMatch(digest);
        await host.Ready(second, 3, "ホスト");
        await a.Ready(second, 3, "エー");
        await host.Go(second);
        var stay = new RoomMatch(host, second, () => new OnlineScene());
        var quit = new RoomMatch(a, second, () => new OnlineScene());
        await Until(() => stay.Started && quit.Started, "second start");
        quit.Leave();
        await Until(() => stay.Rivals.Count == 1 && stay.Rivals[0].Dropped, "dropped");
        stay.Finish(new MatchStats(500, 10, 1, 1, 0, 0));
        await Until(() => stay.Status.StartsWith("1位（2人中）"), "finish after drop");
        stay.Close();

        // ホストが解散したら、演奏中の人には「ルームが終わりました」と出る
        string third = await host.StartMatch(digest);
        await a.Ready(third, 3, "エー");
        await host.Go(third);
        var orphan = new RoomMatch(a, third, () => new OnlineScene());
        await Until(() => orphan.Started, "third start");
        await host.Leave();
        await Until(() => orphan.Status.Contains("ルームが終わりました"), "host left");
    }
    finally { root.Delete(true); }
    Console.WriteLine($"PASS: {label} match: gathering, admission, countdown, live rivals, ranking, drop, host leave");
}
