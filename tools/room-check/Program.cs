using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.Scenes;
using System.Net;

var server = args.FirstOrDefault() ?? "http://127.0.0.1:5189";
// 12/16 B：同じテストを、中継サーバー（HTTP）と、サーバーなしで RoomCore を直接呼ぶ形（EOS のホストと同じ）の両方で流す
var local = new RoomCore();
// パケット：仮のネットワークの上で、"host" の PC が RoomCore を動かし、全員がパケットで要求を送る（EOS の P2P と同じ形）
var network = new FakeNetwork();
var packetHost = new RoomHostService(new RoomCore(), network.Join("host"));
packetHost.Start();
// 12/22：こわれた要求（文字列の長さがおかしい・種類がおかしい・空）が届いても、受付は止まらない
{
    var bad = network.Join("bad");
    foreach (byte[] message in new byte[][] { [0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], [0, 0x80], [9], [], [1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF] })
        foreach (byte[] packet in PacketFraming.Split(PacketFraming.Request, 1, message)) bad.Send("host", packet);
    bad.Send("host", [1, 2, 3]);
    var after = new PacketRoomTransport(network.Join("after-bad"), "host");
    await after.Send("list", "", "", "");   // 止まっていたら、8秒で時間切れの例外になる
    after.Stop();
    Console.WriteLine("PASS: packet host survives broken requests");
}
// 12/24：知らない人が途中までの要求をたくさん送っても、ほかの人は答えをもらえる・入れる・曲を配れる
{
    var net = new FakeNetwork();
    var service = new RoomHostService(new RoomCore(), net.Join("host"));
    service.Start();
    var owner = new PacketRoomTransport(net.Join("owner"), "host");
    string[] made = System.Text.Encoding.UTF8.GetString(await owner.Send("create", "守りの部屋", "public", "")).Split('\n');
    for (int who = 0; who < 40; who++)
    {
        var stranger = net.Join($"stranger{who}");
        for (uint i = 0; i < 64; i++) stranger.Send("host", PacketFraming.Split(PacketFraming.Request, i, new byte[who % 2 == 0 ? 3000 : 500_000]).First());
    }
    var visitor = new PacketRoomTransport(net.Join("visitor"), "host");
    var watch = System.Diagnostics.Stopwatch.StartNew();
    await visitor.Send("list", "", "", "");
    await owner.Send("status", made[0], made[1], int.MaxValue.ToString());
    try { await owner.Upload(made[0], made[1], "", new byte[200_000]); }
    catch (HttpRequestException e) when (e.StatusCode != null) { }   // 中身は曲ではないので断られてよい。答えが返ればよい
    Check(watch.ElapsedMilliseconds < 4000);
    owner.Stop(); visitor.Stop(); service.Stop();

    // 同じパケットを送り続けても、時間切れは延びない
    byte[] half = PacketFraming.Split(PacketFraming.Request, 1, new byte[3000]).First();
    var waiting = new PacketFraming.Assembly(3);
    waiting.Add(0, half);
    long last = waiting.Last;
    await Task.Delay(60);
    waiting.Add(0, half);
    Check(waiting.Last == last);

    // EOS のホスト：ほかの人は、この PC の中に新しいルームを作れない
    var guarded = new RoomHostService(new RoomCore(), net.Join("guarded"), guest: true);
    guarded.Start();
    var guest = new PacketRoomTransport(net.Join("guest"), "guarded");
    bool refused = false;
    try { await guest.Send("create", "勝手な部屋", "public", ""); }
    catch (HttpRequestException e) { refused = e.StatusCode == System.Net.HttpStatusCode.BadRequest; }
    Check(refused && (await guest.Send("list", "", "", "")).Length == 0);
    guest.Stop(); guarded.Stop();
    Console.WriteLine("PASS: strangers cannot block the host or make rooms in it");
}
int peers = 0;
var transports = new (string Label, Func<RoomClient> Make)[]
{
    ("http", () => new RoomClient(server)),
    ("local", () => new RoomClient(new LocalRoomTransport(local))),
    ("packet", () => new RoomClient(new PacketRoomTransport(network.Join($"peer{Interlocked.Increment(ref peers)}"), "host"))),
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
        // 最大人数を決めて作る（3人の部屋に4人目は入れない）
        var small = Client();
        await small.Enter(true, "3人まで", mode, "", 3);
        for (int i = 1; i < 3; i++) await Client().Enter(false, small.Id, "", "");
        await Denied(Client().Enter(false, small.Id, "", ""), HttpStatusCode.Conflict);
        Check((await small.Status()).EndsWith("\nR\t0\t3") && (await guest.List()).Contains($"{small.Id} 3 3 0 3人まで"));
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
        await Denied(guest.Upload(pack), HttpStatusCode.Forbidden);   // 選曲担当ではない（12/22）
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
        await Denied(a.StartMatch(digest), HttpStatusCode.Forbidden);   // 選曲担当以外は始められない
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
        // 全員の読み込みが終わるまでは始まらない（12/23）。最後の人が終わったら、その人の残りに合わせて、全員が同じ時刻に始まる
        await Denied(b.Loaded(match, 0), HttpStatusCode.NotFound);
        await Denied(a.Loaded(match, -1), HttpStatusCode.BadRequest);
        playHost.Loaded(300);
        await Task.Delay(1500);
        Check(!playHost.Started && !playA.Started && double.IsPositiveInfinity(playHost.OpensInMs) && playHost.Status == "ほかの人を待っています");
        playA.Loaded(1500);
        await Until(() => !double.IsPositiveInfinity(playHost.OpensInMs) && !double.IsPositiveInfinity(playA.OpensInMs), "open time");
        Check(Math.Abs(playHost.OpensInMs - playA.OpensInMs) < 100 && playA.OpensInMs is > 700 and <= 1550);
        await Until(() => playHost.Started && playA.Started, "start");
        playHost.Report(new MatchStats(1000, 50, 10, 9, 1, 0));
        playA.Report(new MatchStats(2000, 60, 20, 18, 2, 0), new MatchDetail(7, 5, [4, 9, 14]) { MaxCombo = 25, TapCount = 30, Taps = [401, 406] });
        await Until(() => playHost.Rivals.Count == 1 && playHost.Rivals[0].Stats.Score == 2000, "rival score");
        var rival = playHost.Rivals[0];
        Check(rival.Name == "エーさん" && rival.Course == "ふつう" && rival.Stats == new MatchStats(2000, 60, 20, 18, 2, 0));
        await Until(() => playHost.Status.Contains("2位"), "rank");
        Check(rival.No == 2 && rival.CourseNo == 1 && rival.Detail.Roll == 7 && rival.Detail.Branch == 5 && rival.Detail.Hits.SequenceEqual([4, 9, 14])
            && rival.Detail.MaxCombo == 25 && rival.Detail.TapCount == 30 && rival.Detail.Taps.SequenceEqual([401, 406]));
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
        stay.Loaded(0);
        quit.Loaded(0);
        await Until(() => stay.Started && quit.Started, "second start");
        quit.Leave();
        await Until(() => stay.Rivals.Count == 1 && stay.Rivals[0].Dropped, "dropped");
        stay.Finish(new MatchStats(500, 10, 1, 1, 0, 0));
        await Until(() => stay.Status.StartsWith("1位（2人中）"), "finish after drop");
        stay.Close();

        // 読み込みの途中で抜けた人は待たない
        string early = await host.StartMatch(digest);
        await host.Ready(early, 3, "ホスト");
        await a.Ready(early, 3, "エー");
        await host.Go(early);
        var alone = new RoomMatch(host, early, () => new OnlineScene());
        var gone = new RoomMatch(a, early, () => new OnlineScene());
        alone.Loaded(0);
        await Task.Delay(500);
        Check(!alone.Started);
        gone.Leave();
        await Until(() => alone.Started, "start without the one who left");
        alone.Finish(default);
        await Until(() => alone.Status.StartsWith("1位"), "finish alone");
        alone.Close();

        // ホストが解散したら、演奏中の人には「ルームが終わりました」と出る
        string third = await host.StartMatch(digest);
        await a.Ready(third, 3, "エー");
        await host.Go(third);
        var orphan = new RoomMatch(a, third, () => new OnlineScene());
        orphan.Loaded(0);
        await Until(() => orphan.Started, "third start");
        await host.Leave();
        await Until(() => orphan.Status.Contains("ルームが解散されました"), "host left");
    }
    finally { root.Delete(true); }
    Console.WriteLine($"PASS: {label} match: gathering, admission, countdown, live rivals, ranking, drop, host leave");
}

// ===== 12/31：ほかの人の叩きが、遅れずに届く（たけらい「判定と連打が遅延してるのめっちゃ違和感」） =====
//   片道 30ms の回線で3人。参加者1が連打して、ホストと参加者2に見えるまでの時間を測る（前は 0.28〜0.39秒だった）
{
    var slowLine = new FakeNetwork { LatencyMs = 30 };
    var hosting = new PacketRoomConnector(slowLine.Join("LAGHOST"));
    var host = hosting.ForCreate();
    await host.Enter(true, "おくれ", "public", "");
    var people = new List<RoomClient> { host };
    foreach (string name in new[] { "LAG1", "LAG2" })
    {
        var guest = new PacketRoomConnector(slowLine.Join(name)).ForJoin(hosting.Share(host.Id), out string input);
        await guest.Enter(false, input, "", "");
        people.Add(guest);
    }
    var root = Directory.CreateTempSubdirectory();
    try
    {
        string tja = Path.Combine(root.FullName, "sample.tja");
        File.WriteAllText(tja, "TITLE:Lag\nWAVE:music.wav\nBPM:120\n#START\n1,\n#END");
        File.WriteAllBytes(Path.Combine(root.FullName, "music.wav"), "RIFF0000WAVE"u8.ToArray());
        await host.Upload(SharedSong.Pack(tja, "テスト"));
        string match = await host.StartMatch((await people[1].Status()).Split('\n')[1]);
        for (int i = 0; i < 3; i++) await people[i].Ready(match, 3, $"P{i}");
        await host.Go(match);
        var plays = people.Select(c => new RoomMatch(c, match, () => new OnlineScene())).ToArray();
        foreach (var p in plays) p.Loaded(0);
        await Until(() => plays.All(p => p.Started), "lag start");
        var tapped = new List<double> { 0 };
        var lag = new Dictionary<int, List<double>> { [0] = [], [2] = [] };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 3)
        {
            double now = clock.Elapsed.TotalMilliseconds;
            if (now < 2700 && now - tapped[^1] >= 60) tapped.Add(now);   // 1秒に約16打
            plays[1].Report(new MatchStats(tapped.Count, 0, 0, 0, 0, 0), new MatchDetail(tapped.Count - 1, 0, []) { TapCount = tapped.Count - 1 });
            foreach (var (viewer, times) in lag)
                if (plays[viewer].Rivals.FirstOrDefault(r => r.Name == "P1") is { } rival)
                    while (times.Count < rival.Detail.TapCount) times.Add(now - tapped[times.Count + 1]);
            await Task.Delay(5);
        }
        foreach (var (viewer, times) in lag)
        {
            Check(times.Count == tapped.Count - 1);
            double middle = times.Order().ElementAt(times.Count / 2);
            if (middle > 200) throw new Exception($"ほかの人の叩きが遅い（{viewer}：{middle:0}ms）");
            Console.WriteLine($"  叩いてから見えるまで（{(viewer == 0 ? "ホスト" : "参加者")}）：{middle:0}ms");
        }
        // 終わりまで、ちゃんと進む
        foreach (var p in plays) p.Finish(new MatchStats(100, 10, 1, 1, 0, 0));
        await Until(() => plays.All(p => p.Status.Contains("（3人中）")), "lag finish");
        foreach (var p in plays) p.Close();
    }
    finally { root.Delete(true); }
    Console.WriteLine("PASS: low latency rivals");
}

// ===== 12/17：全員が準備OKになったら始まる =====
foreach (var (label, Client) in transports)
{
    var host = Client();
    var a = Client();
    var b = Client();
    await host.Enter(true, "準備OK", "public", "");
    await a.Enter(false, host.Id, "", "");
    await b.Enter(false, host.Id, "", "");
    var root = Directory.CreateTempSubdirectory();
    try
    {
        string tja = Path.Combine(root.FullName, "ok.tja");
        File.WriteAllText(tja, "TITLE:Ok\nWAVE:music.wav\nBPM:120\n#START\n1,\n#END");
        File.WriteAllBytes(Path.Combine(root.FullName, "music.wav"), "RIFF0000WAVE"u8.ToArray());
        await host.Upload(SharedSong.Pack(tja, "テスト"));
        // 12/22：ネームプレート（入った順・ホストと自分の印）とチャット（受け取った番号より新しいものだけ）
        await Denied(a.Chat("名札の前"), HttpStatusCode.BadRequest);
        await host.SetPlate("ホスト", "称号", "七段", true, "02", 1);
        await a.SetPlate("エー", "", "", false, "", 0);
        async Task<string[][]> Rows(RoomClient c, string kind, int since = 0) => (await c.Status(since)).Split('\n').Skip(4)
            .Select(l => l.Split('\t')).Where(p => p[0] == kind).ToArray();
        var rows = await Rows(a, "M");
        Check(rows.Length == 3 && rows.All(r => r.Length == 11));
        Check(rows[0][2] == "HP" && rows[0][5] == "ホスト" && rows[0][7] == "七段" && rows[1][2] == "Y" && rows[1][3] == "-1");
        await a.Chat("よろしく");
        var talk = await Rows(a, "C");
        Check(talk.Length == 3 && talk.All(r => r.Length == 5) && talk[0][2] == "S" && talk[2][2] == "Y" && talk[2][4] == "よろしく");
        Check((await Rows(host, "C", int.Parse(talk[1][1]))).Single()[2] == "");
        await Denied(a.Chat(new string('あ', RoomCore.ChatLimit + 1)), HttpStatusCode.BadRequest);
        // 12/22：選曲担当（指名・取り戻す・担当だけが曲を決められる・ランダム）
        await Denied(a.Pick(2), HttpStatusCode.BadRequest);      // 決められるのはホストだけ
        async Task<string> Picker() => (await Rows(host, "M")).Single(r => r[2].Contains('P'))[1];
        Check(await Picker() == rows[0][1]);
        await host.Pick(int.Parse(rows[1][1]));
        Check(await Picker() == rows[1][1]);
        var songPack = SharedSong.Pack(tja, "テスト");
        await Denied(host.Upload(songPack), HttpStatusCode.Forbidden);
        await a.Upload(songPack);
        await Denied(host.StartMatch(SharedSong.Hash(songPack)), HttpStatusCode.Forbidden);
        await a.StartMatch(SharedSong.Hash(songPack));
        await host.Pick(0);
        Check(rows.Any(r => r[1] == Picker().Result));
        await host.Pick(int.Parse(rows[0][1]));
        Check(await Picker() == rows[0][1]);
        async Task<string> State(RoomClient c) => (await c.Status()).Split('\n')[3].Split(' ')[1];
        string match = await host.StartMatch((await host.Status()).Split('\n')[1]);
        await Denied(a.Ok(match, true), HttpStatusCode.BadRequest);   // 難易度を選ぶ前は準備OKにできない
        await host.Ready(match, 3, "ホスト");
        await a.Ready(match, 1, "エー");
        await host.Ok(match, true);
        await a.Ok(match, true);
        Check((await host.Status()).Split('\n').Skip(4).Where(l => l.Split('\t').Length == 4).SequenceEqual(["ホスト\t3\t1\t0", "エー\t1\t1\t0"]));
        Check(await State(host) == "gathering");   // b がまだ
        await b.Ready(match, 0, "ビー");
        await a.Ok(match, false);                  // 取り消し
        await b.Ok(match, true);
        Check(await State(host) == "gathering");
        await a.Ready(match, 2, "エー");           // 選び直したら、準備OKも押し直し
        Check(await State(host) == "gathering");
        await a.Ok(match, true);
        Check(await State(b) == "playing");
        // 1曲ごとに交代：終わったら、入った順で次の人（12/22）
        await host.Rotate(true);
        foreach (var c in new[] { host, a, b }) await c.Drop(match);
        Check(await Picker() == rows[1][1]);
        await host.Rotate(false);
        await host.Pick(int.Parse(rows[0][1]));

        // 準備中の人が抜けたら、残りの全員が準備OKなら始まる。抜けた人は数えない
        string second = await host.StartMatch((await host.Status()).Split('\n')[1]);
        foreach (var c in new[] { host, a, b }) await c.Ready(second, 3, "x");
        await host.Ok(second, true);
        await a.Ok(second, true);
        Check(await State(host) == "gathering");
        await b.Leave();
        Check((await host.Status()).Split('\n')[3] == $"{second} playing 2 1");
    }
    finally { root.Delete(true); }
    await host.Leave();
    Console.WriteLine($"PASS: {label} ready: everyone ok starts, cancel, reselect, leaver");
}

// ===== 12/17：みんなで演奏に AUTO を入れる =====
foreach (var (label, Client) in transports)
{
    var host = Client();
    var a = Client();
    await host.Enter(true, "AUTO と演奏", "public", "");
    await a.Enter(false, host.Id, "", "");
    var root = Directory.CreateTempSubdirectory();
    try
    {
        string tja = Path.Combine(root.FullName, "auto.tja");
        File.WriteAllText(tja, "TITLE:Auto\nWAVE:music.wav\nBPM:120\n#START\n1,\n#END");
        File.WriteAllBytes(Path.Combine(root.FullName, "music.wav"), "RIFF0000WAVE"u8.ToArray());
        await host.Upload(SharedSong.Pack(tja, "テスト"));
        string digest = (await a.Status()).Split('\n')[1];
        string match = await host.StartMatch(digest);
        await host.Ready(match, 3, "ホスト");
        await Denied(a.AddBot(match, 3, -1), HttpStatusCode.BadRequest);   // AUTO を入れられるのはホストだけ
        await Denied(a.AddAuto(0, "AUTO"), HttpStatusCode.BadRequest);
        int first = await host.AddAuto(0, "AUTO（上級者）");
        string bot = await host.AddBot(match, 3, first);
        Check(bot.StartsWith("bot"));
        await Denied(a.BotReport(match, bot, false, default), HttpStatusCode.BadRequest);   // AUTO の成績を送れるのもホストだけ
        // 8人まで（人2人 + AUTO 6人）。人の席は AUTO で埋まらない
        for (int i = 2; i <= 6; i++) await host.AddBot(match, 1, await host.AddAuto(3, $"AUTO{i}"));
        await Denied(host.AddAuto(3, "AUTO7"), HttpStatusCode.Conflict);
        await Denied(Client().Enter(false, host.Id, "", ""), HttpStatusCode.Conflict);
        await a.Ready(match, 3, "エー");
        Check((await a.Status()).Split('\n')[3] == $"{match} gathering 8 1");

        // 成績の移り変わり：譜面の 0 ms に 1000 点、500 ms に 3000 点。600 ms で終わり
        var plan = new BotTimeline([(0, new MatchStats(1000, 10, 1, 1, 0, 0)), (500, new MatchStats(3000, 20, 2, 2, 0, 0))], 600, 0);
        Check(plan.At(-1) == default && plan.At(0).Score == 1000 && plan.At(499).Score == 1000 && plan.At(10000).Score == 3000);
        var runner = new BotRunner(host, match);
        runner.Add(bot, plan);
        await host.Go(match);
        runner.Start();
        var play = new RoomMatch(host, match, () => new OnlineScene());
        play.Loaded(0);   // もう1人（エー）は読み込みの連絡も報告もしないので、8秒で「切断」になってから始まる
        await Until(() => play.Started, "auto start", 15);
        // 演奏画面の時計は開始の3秒後に譜面の 0 ms になる。そのあと AUTO の点数が届く
        await Until(() => play.Rivals.Any(r => r.Name == "AUTO（上級者）" && r.Stats.Score == 3000 && r.Done), "auto score", 15);
        var auto = play.Rivals.First(r => r.Name == "AUTO（上級者）");
        Check(auto.Course == "おに" && !auto.Dropped);
        // ほかの AUTO（成績を送っていない）は、8秒で「切断」になる
        await Until(() => play.Rivals.Where(r => r.Name != "AUTO（上級者）").All(r => r.Dropped), "silent bots dropped", 15);
        play.Finish(new MatchStats(2000, 50, 3, 3, 0, 0));
        await Until(() => play.Status.StartsWith("2位（8人中）"), "rank with auto");
        play.Close();
        runner.Stop();
    }
    finally { root.Delete(true); }
    await host.Leave();
    await SeatAutos(label, Client);
    Console.WriteLine($"PASS: {label} auto: host only, 8 players, timeline, report, ranking, silent bot drop");
}

// ===== 12/16 B：パケットの分け方・組み立て、ホストの PC がホストになる流れ =====
{
    // 順番がばらばらに届いても組み立てられる。こわれたもの・数の合わないものは受け付けない
    var message = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
    var packets = PacketFraming.Split(PacketFraming.Request, 7, message).ToArray();
    Check(packets.Length == 5 && packets.All(x => x.Length <= 1170));
    var assembly = new PacketFraming.Assembly(packets.Length);
    byte[]? whole = null;
    foreach (var x in packets.Reverse()) whole = assembly.Add(BitConverter.ToInt32(x, 5), x) ?? whole;
    Check(whole != null && whole.SequenceEqual(message));
    Check(!PacketFraming.TryRead(new byte[5], out _, out _, out _, out _));
    var broken = (byte[])packets[0].Clone();
    BitConverter.TryWriteBytes(broken.AsSpan(9), int.MaxValue);
    Check(!PacketFraming.TryRead(broken, out _, out _, out _, out _));

    // 作る人の PC がホストになり、ほかの人は「ホストの宛先.ルームID」で入る。大きい曲（約3MB）も分けて届く
    var net = new FakeNetwork();
    var hostSide = new PacketRoomConnector(net.Join("HOSTPEER"));
    var guestSide = new PacketRoomConnector(net.Join("GUESTPEER"));
    Check(!hostSide.CanList && hostSide.DuelServer == null);
    var host = hostSide.ForCreate();
    await host.Enter(true, "EOS ルーム", "password", "あいことば");
    string code = hostSide.Share(host.Id);
    Check(code == "HOSTPEER." + host.Id);
    var guest = guestSide.ForJoin(code, out string input);
    await Denied(guest.Enter(false, input, "", "ちがう"));
    guest = guestSide.ForJoin(code, out input);
    await guest.Enter(false, input, "", "あいことば");
    var root = Directory.CreateTempSubdirectory();
    try
    {
        string tja = Path.Combine(root.FullName, "big.tja");
        File.WriteAllText(tja, "TITLE:Big\nWAVE:music.ogg\nBPM:120\n#START\n1,\n#END");
        var audio = new byte[3 * 1024 * 1024];
        new Random(1).NextBytes(audio);
        File.WriteAllBytes(Path.Combine(root.FullName, "music.ogg"), audio);
        var pack = SharedSong.Pack(tja, "大きい曲");
        long before = net.Packets;
        await host.Upload(pack);   // ホストの PC の中の RoomCore に入る（パケットは使わない）
        string hash = (await guest.Status()).Split('\n')[1];
        var received = await guest.Download(hash);
        Check(received.SequenceEqual(pack));
        Check(net.Packets - before > pack.Length / PacketFraming.PartSize);
        // 遅い回線：全部で待ち時間の上限（1秒）を超えても、届き続けている間は失敗しない（12/17）
        guestSide.Closed(guest);
        net.SlowMs = 80;
        var slow = new RoomClient(new PacketRoomTransport(net.Join("SLOWPEER"), "HOSTPEER", TimeSpan.FromSeconds(1)));
        await slow.Enter(false, host.Id, "", "あいことば");
        var slowTimer = System.Diagnostics.Stopwatch.StartNew();
        Check((await slow.Download(hash)).SequenceEqual(pack) && slowTimer.ElapsedMilliseconds > 1500);
        net.SlowMs = 0;
        guest = guestSide.ForJoin(code, out input);
        await guest.Enter(false, input, "", "あいことば");
    }
    finally { root.Delete(true); }
    await host.Leave();
    await Denied(guest.Status(), HttpStatusCode.NotFound);
    // ホストが解散して役目を終えても、しばらくは「ルームがない」と答える（参加者が、だれもいないルームに残らないように。12/28）
    hostSide.Closed(host);
    await Denied(guest.Status(), HttpStatusCode.NotFound);
    // すぐ次のルームを作っても、前の受付が新しいルームの要求を横取りしない
    var again = hostSide.ForCreate();
    await again.Enter(true, "次のルーム", "public", "");
    for (int i = 0; i < 20; i++)
    {
        var late = guestSide.ForJoin(hostSide.Share(again.Id), out string next);
        await late.Enter(false, next, "", "");
        await late.Leave();
    }
    // ホストのゲームが落ちた（だれも答えない）ら、答えが無いまま8秒で失敗する（60秒も待たない）
    guest = new RoomClient(new PacketRoomTransport(net.Join("LONELYPEER"), "NOBODY"));
    var timer = System.Diagnostics.Stopwatch.StartNew();
    try { await guest.Status(); throw new Exception("no host"); }
    catch (HttpRequestException e) when (e.StatusCode == null) { }
    Check(timer.ElapsedMilliseconds is > 7000 and < 15000);
    Console.WriteLine("PASS: packet framing, host on player PC, join code, 3MB transfer, host gone");
}


// ===== 12/22：席の AUTO（曲が終わっても残る・満員なら席をゆずる）・準備をやめる・人が全員やめたら終わり =====
static async Task SeatAutos(string label, Func<RoomClient> make)
{
    static string[] Autos(string status) => status.Split('\n').Where(l => l.StartsWith("A\t")).ToArray();
    static string Line(string status, int index) => status.Split('\n')[index];
    var host = make();
    await host.Enter(true, "席の AUTO", "public", "", 3);
    int one = await host.AddAuto(0, "AUTO（上級者）"), two = await host.AddAuto(3, "AUTO2（初心者）");
    string status = await host.Status();
    Check(Autos(status).SequenceEqual([$"A\t{one} 0 -1\tAUTO（上級者）", $"A\t{two} 3 -1\tAUTO2（初心者）"]) && Line(status, 0) == "3");
    await Denied(host.AddAuto(1, "AUTO3"), HttpStatusCode.Conflict);
    // 満員でも、AUTO が最後の1人ゆずる
    var guest = make();
    await guest.Enter(false, host.Id, "", "");
    Check(Autos(await guest.Status()).Length == 1);
    await Denied(guest.RemoveAuto(one), HttpStatusCode.BadRequest);

    var root = Directory.CreateTempSubdirectory();
    try
    {
        string tja = Path.Combine(root.FullName, "seat.tja");
        File.WriteAllText(tja, "TITLE:Seat\nWAVE:music.wav\nBPM:120\n#START\n1,\n#END");
        File.WriteAllBytes(Path.Combine(root.FullName, "music.wav"), "RIFF0000WAVE"u8.ToArray());
        await host.Upload(SharedSong.Pack(tja, "テスト"));
        string digest = Line(await host.Status(), 1);
        // 準備中は、ゆずらない。準備をやめると、曲を選ぶ前に戻る
        string match = await host.StartMatch(digest);
        await Denied(make().Enter(false, host.Id, "", ""), HttpStatusCode.Conflict);
        await Denied(guest.CancelMatch(match), HttpStatusCode.BadRequest);
        await host.CancelMatch(match);
        Check(Line(await host.Status(), 3) == "" && Autos(await host.Status()).Length == 1);

        // AUTO がまだ演奏していても、人が全員やめたら終わる。席の AUTO は残る
        match = await host.StartMatch(digest);
        await host.Ready(match, 3, "ホスト");
        await guest.Ready(match, 1, "ゲスト");
        await host.AddBot(match, 3, one);
        Check(Autos(await host.Status()).Single() == $"A\t{one} 0 3\tAUTO（上級者）");
        await host.Ok(match, true);
        await guest.Ok(match, true);
        Check(Line(await host.Status(), 3) == $"{match} playing 3 1");
        await Denied(host.RemoveAuto(one), HttpStatusCode.Conflict);
        await host.Drop(match);
        Check(Line(await host.Status(), 3).Contains("playing"));
        await guest.Drop(match);
        Check(Line(await host.Status(), 3) == $"{match} finished 3 1" && Autos(await host.Status()).Length == 1);
        await host.RemoveAuto(one);
        Check(Autos(await host.Status()).Length == 0);
    }
    finally { root.Delete(true); }
    await host.Leave();
    Console.WriteLine($"PASS: {label} seat autos: stay, give way, cancel, all humans quit");
}

// ===== バトンタッチ演奏（12/22）：遊び方・難易度をそろえる・全員に同じ判定が届く・抜けた人 =====
foreach (var (label, make) in transports)
{
    var host = make();
    var a = make();
    var b = make();
    await host.Enter(true, "バトン", "public", "");
    await a.Enter(false, host.Id, "", "");
    await b.Enter(false, host.Id, "", "");
    Check((await host.Status()).Contains("\nS\tband 8 1 0\n"));
    var style = new PlayStyle(true, 7, 0, true);
    await Denied(a.Style(style), HttpStatusCode.BadRequest);      // 選曲担当でもホストでもない
    foreach (var wrong in new[] { style with { Bars = 0 }, style with { Bars = 65 }, style with { Order = 3 } })
        await Denied(host.Style(wrong), HttpStatusCode.BadRequest);
    await host.Pick(2);
    await a.Style(style);                                           // 選曲担当は変えられる
    Check((await b.Status()).Contains("\nS\tbaton 7 0 1\n"));
    Check((await b.List()).Contains($"{host.Id} 3 8 3 バトン"));      // 一覧でも、バトンタッチの部屋と分かる
    await host.Pick(1);

    var root = Directory.CreateTempSubdirectory();
    try
    {
        string tja = Path.Combine(root.FullName, "baton.tja");
        File.WriteAllText(tja, "TITLE:Baton\nWAVE:music.wav\nBPM:120\n#START\n1,\n#END");
        File.WriteAllBytes(Path.Combine(root.FullName, "music.wav"), "RIFF0000WAVE"u8.ToArray());
        await host.Upload(SharedSong.Pack(tja, "テスト"));
        string digest = (await host.Status()).Split('\n')[1];
        int seat = await host.AddAuto(0, "AUTO（上級者）");
        string match = await host.StartMatch(digest);

        // 難易度は、選曲担当が決めたものだけ。担当が選び直したら、準備OKは取り消し
        await Denied(a.Ready(match, 3, "Ａ"), HttpStatusCode.BadRequest);
        await host.Ready(match, 2, "ホスト");
        await Denied(a.Ready(match, 3, "Ａ"), HttpStatusCode.BadRequest);
        await a.Ready(match, 2, "Ａ");
        await a.Ok(match, true);
        await host.Ready(match, 3, "ホスト");
        await Denied(b.Ready(match, 2, "Ｂ"), HttpStatusCode.BadRequest);
        await b.Ready(match, 3, "Ｂ");
        await Denied(host.AddBot(match, 2, seat), HttpStatusCode.BadRequest);
        string bot = await host.AddBot(match, 3, seat);
        await host.Ok(match, true);
        await b.Ok(match, true);
        Check((await host.Status()).Split('\n')[3].StartsWith($"{match} gathering"));
        await a.Ok(match, true);
        Check((await host.Status()).Split('\n')[3].StartsWith($"{match} playing"));

        // 500個ずつ、同時に・何回にも分けて送る。最後は、だれのところにも同じ並びで全部届く
        var links = new[] { new BatonLink(), new BatonLink(), new BatonLink() };
        var people = new[] { host, a, b };
        var auto = new BatonLink(bot, receive: false);
        for (int i = 0; i < 500; i++)
        {
            for (int p = 0; p < 3; p++) links[p].AddHit((i * 4 + p) * 4 + 1 + i % 3);
            auto.AddHit((i * 4 + 3) * 4 + 1);
        }
        links[0].SetRoll(9000, 5);
        links[0].SetRoll(9000, 12);
        links[2].SetRoll(9001, 3);
        await Denied(a.SyncBaton(match, new BatonLink(bot)), HttpStatusCode.NotFound);   // AUTO の分を送れるのはホストだけ
        for (int turn = 0; turn < 6; turn++)
            await Task.WhenAll(people.Select((c, p) => c.SyncBaton(match, links[p])).Append(host.SyncBaton(match, auto)));
        Check(links.All(l => l.Settled) && auto.Settled);
        Check(links[0].Rule is { Bars: 7, Drops.Length: 0 } rule && rule.Order.SequenceEqual([1, 2, 3, seat]) && links.All(l => rule.Same(l.Rule)));
        static List<int> Take(BatonLink link) { var list = new List<int>(); while (link.TryTake(out int hit)) list.Add(hit); return list; }
        var got = links.Select(Take).ToArray();
        Check(got[0].Count == 2000 && got[0].Select(h => h / 4).Distinct().Count() == 2000 && got.All(g => g.SequenceEqual(got[0])));
        Check(links.All(l => l.Rolls.Count == 2 && l.Rolls[9000] == 12 && l.Rolls[9001] == 3));

        // 同じ要求がもう一度届いても（返事だけが消えて送り直したとき）、2回は数えない
        var again = new BatonLink();
        for (int i = 0; i < 10; i++) again.AddHit(i * 4 * 4 + 1);
        await host.SyncBaton(match, again);
        await host.SyncBaton(match, links[0]);
        Check(Take(links[0]).Count == 0);

        // 途中で抜けたら、全員に同じ「抜けた人」が届く
        await b.Drop(match);
        await host.SyncBaton(match, links[0]);
        await a.SyncBaton(match, links[1]);
        Check(links[0].Rule!.Drops is [{ No: 3 }] && links[0].Rule!.Same(links[1].Rule));
        await Denied(host.Style(PlayStyle.Default), HttpStatusCode.Conflict);   // 演奏中は変えられない
        await host.Drop(match);
        await a.Drop(match);

        // ランダム：全員が1回ずつ／完全ランダム：長い列で、いる人だけ
        foreach (int order in new[] { 1, 2 })
        {
            await host.Style(style with { Order = order });
            match = await host.StartMatch(digest);
            foreach (var c in people) await c.Ready(match, 3, "だれか");
            foreach (var c in people) await c.Ok(match, true);
            var link = new BatonLink();
            await host.SyncBaton(match, link);
            int[] list = link.Rule!.Order;
            Check(list.Distinct().Order().SequenceEqual([1, 2, 3]) && list.Length == (order == 1 ? 3 : 240));
            foreach (var c in people) await c.Drop(match);
        }
    }
    finally { root.Delete(true); }
    await host.Leave();
    Console.WriteLine($"PASS: {label} baton: style, same course, same hits for everyone, resend, drop, order");
}
await DanChecks.Run(transports);
packetHost.Stop();
