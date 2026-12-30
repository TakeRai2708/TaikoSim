using System.Net;
using System.Text;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Online;

// みんなで段位（12/24）：配布・遊び方・合わせた成績・通信の遅い人がいるときの開始
internal static class DanChecks
{
    static void Check(bool ok, string what) { if (!ok) throw new Exception("Dan: " + what); }
    static void Near(double a, double b, string what) => Check(Math.Abs(a - b) < 0.001, $"{what} {a} != {b}");
    static async Task Denied(Task request, HttpStatusCode status)
    {
        try { await request; }
        catch (HttpRequestException e) when (e.StatusCode == status) { return; }
        throw new Exception("Dan: should have been denied");
    }
    static void Broken(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Dan: broken data accepted");
    }

    static DanCourse Make(string root, int songs = 3)
    {
        var dan = new DanCourse { Title = "十段\n（テスト）", DanIndex = 14, Gauge = new(97, 100), FolderPath = root };
        for (int i = 0; i < songs; i++)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "曲 " + i)).FullName, tja = Path.Combine(folder, "譜面.tja");
            File.WriteAllText(tja, $"TITLE:Song{i}\nWAVE:音{i}.ogg\nBPM:120\n#START\n1,\n#END");
            File.WriteAllBytes(Path.Combine(folder, $"音{i}.ogg"), Encoding.ASCII.GetBytes("audio" + i));
            dan.Songs.Add(new DanSong { FullPath = tja, Course = i == 2 ? CourseType.Edit : CourseType.Oni, Genre = "ナムコ", IsHidden = i == 2, NoteCounts = [100, 200, 300] });
        }
        dan.Exams.Add(new DanExam { Type = DanExamType.Great, Thresholds = [new(250, 280)] });
        dan.Exams.Add(new DanExam { Type = DanExamType.Miss, Thresholds = new DanThreshold[] { new(10, 5), new(8, 0), new(4, 2) }[..songs] });
        return dan;
    }

    public static async Task Run((string Label, Func<RoomClient> Make)[] transports)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            DanCourse dan = Make(Path.Combine(root.FullName, "source"));
            byte[] pack = SharedDan.Pack(dan);
            string hash = SharedSong.Hash(pack), store = Path.Combine(root.FullName, "store");
            Check(SharedDan.Is(pack) && pack.SequenceEqual(SharedDan.Pack(dan)), "いつも同じ中身");
            string[] info = SharedDan.Describe(pack);
            Check(info.SequenceEqual(["dan", hash, "3", "段位道場　十段（テスト）"]) && SharedDan.IsOffer(info), "配布の情報");
            Check(SharedDan.Find(info, store) == null, "まだ持っていない");
            string json = SharedDan.Save(pack, hash, store);
            Check(SharedDan.Find(info, store) == json && SharedDan.Save(pack, hash, store) == json, "2回目は書き直さない");
            DanCourse read = DanJson.ReadCourse(json);
            Check(read is { Error: "", Title: "十段（テスト）", DanIndex: 14, Gauge: { Red: 97, Gold: 100 } } && read.Songs.Count == 3 && read.Exams.Count == 2, "読み戻し");
            Check(read.Songs.All(s => File.Exists(s.FullPath) && s.FullPath.StartsWith(store)) && read.Songs[2] is { Course: CourseType.Edit, IsHidden: true, Genre: "ナムコ" }, "課題曲");
            Check(File.ReadAllBytes(Path.Combine(store, hash, "2", "音1.ogg")).SequenceEqual(Encoding.ASCII.GetBytes("audio1")), "音源");
            Check(read.Exams[0] is { Type: DanExamType.Great, PerSong: false } && read.Exams[1].Thresholds.SequenceEqual(dan.Exams[1].Thresholds), "条件");

            // こわれたもの・悪いものは受け付けない（どこで切れても、余計なものが付いても）
            for (int cut = 0; cut < pack.Length; cut += 7) Broken(() => SharedDan.Describe(pack[..cut]));
            Broken(() => SharedDan.Describe([.. pack, 0]));
            Broken(() => SharedDan.Save(pack, new string('0', 64), store));
            Broken(() => SharedDan.Find(["dan", "../../x", "3", "a"], store));
            File.WriteAllText(dan.Songs[0].FullPath, "TITLE:x\nWAVE:../../evil.ogg\n#START\n1,\n#END");
            Broken(() => SharedDan.Pack(dan));
            // 段位は新しい5つだけ残る。ほかの人が置いたフォルダは消さない
            Directory.CreateDirectory(Path.Combine(store, "my folder"));
            for (int i = 0; i < 7; i++)
            {
                DanCourse other = Make(Path.Combine(root.FullName, "more" + i), 1);
                other.DanIndex = i;
                byte[] data = SharedDan.Pack(other);
                Check(File.Exists(SharedDan.Save(data, SharedSong.Hash(data), store)), "保存");
            }
            Check(Directory.GetDirectories(store).Length == 6 && Directory.Exists(Path.Combine(store, "my folder")), "古い段位を消す");
            Console.WriteLine("PASS: dan pack, save, reload, broken data, cleanup");

            Team(Make(Path.Combine(root.FullName, "team")));
            foreach (var (label, make) in transports) await Room(label, make, pack, root.FullName);
            Margin(pack);
            await Board();
        }
        finally { root.Delete(true); }
    }

    static void Team(DanCourse dan)
    {
        DanExam great = DanTeam.Scale(dan, dan.Exams[0], 3, 110, 75), miss = DanTeam.Scale(dan, dan.Exams[1], 3, 110, 75);
        Check(great.Thresholds[0] == new DanThreshold(825, 900), "良：250×3×1.1、金は音符の数（100×3曲×3人）で止まる");
        Check(miss.Thresholds.SequenceEqual([new(22, 11), new(18, 0), new(9, 4)]), "不可：10×3×0.75（四捨五入）。金なしの 0 はそのまま");
        Check(DanTeam.Scale(dan, dan.Exams[0], 1, 100, 100).Thresholds[0] == dan.Exams[0].Thresholds[0], "1人・ノーマルは元のまま");

        var mine = new DanPlay(dan) { SongIndex = 2, Gauge = 99 };
        foreach (var t in mine.Tallies) (t.Great, t.Miss, t.MaxCombo, t.Score) = (90, 2, 50, 300_000);
        var other = new DanPlay(dan) { Gauge = 95.5 };
        foreach (var t in other.Tallies) (t.Great, t.Miss, t.MaxCombo, t.Score) = (80, 1, 40, 250_000);
        // 本当に送れる長さ・形か（曲が8つで、数字がどれも大きいとき）
        var big = new DanPlay(Songs(8)) { Gauge = 100 };
        foreach (var t in big.Tallies) (t.Great, t.Good, t.Miss, t.Roll, t.MaxCombo, t.Score) = (2000, 1000, 1000, 2000, 9999, 12_345_678);
        string text = new MatchDetail(9999, 3, DanTeam.Pack(big)) { MaxCombo = 9999 }.ToString();
        Check(MatchDetail.IsValid(text) && MatchDetail.Parse(text).Hits.SequenceEqual(DanTeam.Pack(big)), "送れる長さ");
        DanPlay back = DanTeam.Unpack(big.Course, DanTeam.Pack(big), true);
        Check(DanTeam.Pack(back).SequenceEqual(DanTeam.Pack(big)) && back.IsLastSong && back.Overall() == big.Overall(), "友達の成績を元に戻す");
        Check(DanTeam.Unpack(big.Course, [], false) is { SongIndex: 0, Gauge: 0 }, "まだ届いていない友達");

        var a = new DanTeam(dan, 100, 100);
        a.Update(mine, [DanTeam.Pack(other)]);
        var b = new DanTeam(dan, 100, 100);
        b.Update(other, [DanTeam.Pack(mine)]);
        Near(a.Play.Gauge, 97.25, "ゲージは平均");
        Check(a.Play.Total(DanExamType.Great) == 510 && a.Play.Total(DanExamType.Score) == 1_650_000 && a.Play.Tallies[0].MaxCombo == 90, "合計");
        Check(a.Play.Overall() == DanResultType.Red && b.Play.Overall() == DanResultType.Red && a.Play.Gauge == b.Play.Gauge, "だれが計算しても同じ合否（良 510 ≧ 500）");
        Check(a.Play.Course.Exams[0].Thresholds[0].Red == 500 && dan.Exams[0].Thresholds[0].Red == 250, "元の段位は変えない");
        var hard = new DanTeam(dan, 110, 75);
        hard.Update(mine, [DanTeam.Pack(other)]);
        Check(hard.Play.Overall() == DanResultType.Failed, "ハードだと 550 必要なので不合格");
        a.Update(mine, []);
        Check(a.People == 1 && a.Play.Total(DanExamType.Great) == 270 && a.Play.Course.Exams[0].Thresholds[0].Red == 250 && a.Play.Gauge == 99, "抜けたら、成績も条件も残った人数");
        // 配られた段位には絵が無いので、自分の段位フォルダの絵を借りる
        DanCourse Own(string title, int index, string folder) => new() { Title = title, DanIndex = index, FolderPath = folder, PlatePath = "p.png", ShodanTextPaths = ["s.png"] };
        DanCourse[] owned = [Own("去年の四段", 8, "old"), Own("四段", 8, "new"), Own("外伝A", 19, "a")];
        DanCourse Got(string title, int index) { var got = new DanCourse { Title = title, DanIndex = index }; got.UseImagesOf(owned); return got; }
        Check(Got("四段", 8) is { } same && same.PlatePath == Path.Combine("new", "p.png") && same.ShodanTextFor(true).SequenceEqual([Path.Combine("new", "s.png")]), "同じ段位の看板と昇段の絵");
        Check(Got("友達の四段", 8) is { } near && near.PlatePath == Path.Combine("old", "p.png") && near.ShodanTextPaths.Length == 0, "同じ番号なら看板だけ");
        Check(Got("外伝B", 19).PlatePath == "" && Got("五段", 9).PlatePath == "", "別物の絵は出さない");
        Check(new DanTeam(Got("四段", 8), 100, 100).Play.Course.PlatePath.Length > 0, "ゲージ共有の結果でも看板を出す");
        Console.WriteLine("PASS: dan shared gauge, scaled conditions, same result on every PC, leaver");

        static DanCourse Songs(int count)
        {
            var course = new DanCourse();
            for (int i = 0; i < count; i++) course.Songs.Add(new DanSong());
            return course;
        }
    }

    static async Task Room(string label, Func<RoomClient> make, byte[] pack, string root)
    {
        var host = make();
        var guest = make();
        await host.Enter(true, "段位の部屋", "public", "");
        await guest.Enter(false, host.Id, "", "");
        var style = new PlayStyle(false, 4, 0, false) { Need = 110, Allow = 75 }.WithDan(DanMode.Shared);
        Check(PlayStyle.Parse(style.ToString()) == style && style.LevelName == "ハード" && !style.Baton && style.WithDan(DanMode.Baton).Baton, "遊び方の文字");
        foreach (var wrong in new[] { style with { Need = 9 }, style with { Allow = 1001 } }) await Denied(host.Style(wrong), HttpStatusCode.BadRequest);
        await host.Style(style);
        Check((await guest.Status()).Contains("\nS\tdanshare 4 0 0 110 75\n") && (await guest.List()).Contains($"{host.Id} 2 8 6 段位の部屋"), "部屋の様子");

        int auto = await host.AddAuto(0, "AUTO（上級者）");
        await host.Upload(pack);
        string[] state = (await guest.Status()).Split('\n');
        string[] info = Encoding.UTF8.GetString(Convert.FromBase64String(state[2])).Split('\n');
        byte[] got = await guest.Download(state[1]);
        Check(got.SequenceEqual(pack) && SharedDan.Describe(got).SequenceEqual(info), "配布");
        // 遊び方と、配ったものが合わないと始まらない
        await host.Style(PlayStyle.Default);
        await Denied(host.StartMatch(state[1]), HttpStatusCode.BadRequest);

        foreach (DanMode mode in new[] { DanMode.Shared, DanMode.Baton, DanMode.Own })
        {
            await host.Style(style.WithDan(mode));
            string match = await host.StartMatch(state[1]);
            await Denied(host.AddBot(match, 3, auto), HttpStatusCode.BadRequest);     // AUTO は入れない
            await guest.Ready(match, 3, "ゲスト");                                    // 選曲担当より先でもよい
            await host.Ready(match, 3, "ホスト");
            await guest.Ok(match, true);
            await host.Ok(match, true);
            Check((await host.Status()).Split('\n')[3].StartsWith($"{match} playing 2"), "2人で始まる");
            if (mode == DanMode.Baton)
            {
                var link = new BatonLink();
                await host.SyncBaton(match, link);
                Check(link.Rule is { Bars: 4 } rule && rule.Order.SequenceEqual([1, 2]), "バトンタッチの順番");
            }
            await host.Loaded(match, 0, 0);
            await guest.Loaded(match, 0, 0);
            await Task.Delay(1000);
            var done = new MatchDetail(5, (int)DanResultType.Red, [9725, 90, 1, 2]);
            await host.Report(match, true, new MatchStats(1000, 97, 1, 90, 1, 2), done);
            string line = (await guest.Report(match, false, default)).Split('\n')[1];
            Check(line.EndsWith("\t" + done) && line.Contains("\t1\t0\t1\t"), "成績が届く");
            await host.Drop(match);
            await guest.Drop(match);
        }
        await host.Leave();
        Console.WriteLine($"PASS: {label} dan room: style, transfer, no AUTO, three modes");
    }

    // 公開ルームの一覧：掲示板に載って、押したらそのまま入れる。合言葉・招待制は載らない
    sealed class FakeBoard(string self, Dictionary<string, Func<string>> shared) : IRoomBoard
    {
        public string Problem => "";
        public void Host(Func<string>? line) { if (line == null) shared.Remove(self); else shared[self] = line; }
        public Task<(string Owner, string Line)[]> Find() => Task.FromResult(shared.Select(s => (s.Key, s.Value())).Append(("bad one", new string('x', 40))).Append(("bad", "\n")).ToArray());
    }

    static async Task Board()
    {
        var network = new FakeNetwork();
        var shared = new Dictionary<string, Func<string>>();
        PacketRoomConnector Join(string name) => new(network.Join(name), new FakeBoard(name, shared));
        PacketRoomConnector a = Join("AAA111"), b = Join("BBB222"), c = Join("CCC333");
        RoomClient open = a.ForCreate(), locked = b.ForCreate();
        await open.Enter(true, "だれでも どうぞ", "public", "", 4);
        await locked.Enter(true, "ひみつ", "password", "合言葉");
        Check(c.CanList && !new PacketRoomConnector(network.Join("DDD")).CanList, "一覧が使えるか");
        string[] list = (await c.ForList().List()).Split('\n');
        Check(list.SequenceEqual([$"AAA111.{open.Id} 1 4 0 だれでも どうぞ"]), "公開ルームだけが載る");
        RoomClient guest = c.ForJoin(list[0].Split(' ')[0], out string code);
        await guest.Enter(false, code, "", "");
        Check((await b.ForList().List()).Contains(" 2 4 0 "), "人数が変わる");
        await open.Leave();
        Check(await a.ForList().List() == "", "解散したら消える");
        a.Closed(open);
        Check(!shared.ContainsKey("AAA111"), "載せるのをやめる");
        foreach (var (connector, client) in new[] { (b, locked), (c, guest) }) connector.Closed(client);
        Console.WriteLine("PASS: public room board: listed, joined from the list, count, removed");
    }

    // 通信の遅い人がいるときは、開始までの余裕をのばす（時計を自分で進めて確かめる）
    static void Margin(byte[] pack)
    {
        Check(RoomCore.OpenMargin(0) == 800 && RoomCore.OpenMargin(250) == 800 && RoomCore.OpenMargin(600) == 1500 && RoomCore.OpenMargin(5000) == 3000, "余裕の計算");
        foreach (var (trip, margin) in new[] { (40L, 800L), (900L, 2100L), (9000L, 3000L) })
        {
            long now = 1000;
            var core = new RoomCore(() => now);
            string Send(string op, string arg, string key, string value)
            {
                var reply = core.Handle(op, arg, key, value);
                Check(reply.Status == 200, op + " " + reply.Status);
                return Encoding.UTF8.GetString(reply.Body);
            }
            string[] host = Send("create", "遅い部屋", "public", "").Split('\n');
            string[] guest = Send("join", host[0], "", "").Split('\n');
            string info = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join('\n', SharedDan.Describe(pack))));
            Check(core.Upload(host[0], host[1], info, pack).Status == 200, "upload");
            Send("style", host[0], host[1], new PlayStyle(false, 8, 1, false).WithDan(DanMode.Own).ToString());
            string match = Send("match", host[0], host[1], SharedSong.Hash(pack));
            foreach (string[] who in new[] { host, guest }) Send("ready", host[0], who[1], $"{match}\t3\tだれか");
            foreach (string[] who in new[] { host, guest }) Send("ok", host[0], who[1], $"{match} 1");
            string report = $"{match} 0 {default(MatchStats)} {MatchDetail.Empty}";
            Send("loaded", host[0], host[1], $"{match} 100 5");
            Check(Send("report", host[0], host[1], report).StartsWith("loading -1"), "まだ待つ");
            now += 500;
            Send("loaded", host[0], guest[1], $"{match} 100 {trip}");
            Check(Send("report", host[0], host[1], report).Split('\n')[0] == $"playing {margin}", "遅い人に合わせた余裕");
            now += margin + 700;
            Check(Send("report", host[0], guest[1], report).Split('\n')[0] == "playing -700", "出おくれた分が分かる");
        }
        Console.WriteLine("PASS: start margin follows the slowest connection");
    }
}
