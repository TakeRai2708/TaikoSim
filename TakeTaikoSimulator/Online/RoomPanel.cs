using System.Text;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Online;

internal sealed class RoomPanel
{
    enum Page { Home, Create, Join, Match, Inside }
    Page page;
    readonly TextInputBuffer input = new(), password = new();
    bool secret;
    static readonly string[] Modes = ["public", "password", "invite"];
    static readonly string[] Labels = ["公開", "合言葉", "招待制"];
    int mode, offset;
    string[] rooms = [], offer = [];
    string message = "", digest = "", count = "";
    RoomClient? client;
    // どの通信でルームを使うか（中継サーバー・EOS の P2P。12/16 B）。未設定なら null
    IRoomConnector? connector;
    // EOS のログイン待ちで、まだルームを使えない（済んだら Show をやり直す。12/17）
    bool waitingEos;
    // ルームID・招待コードの長さの上限（EOS のときは「ホストの宛先.ID.コード」で長くなる）
    const int MaxCode = 120;
    Task<Action>? pending;
    // 押した操作（順番に送る）。様子の確認（1〜2秒ごと）の途中で押しても、なくならないように待たせる（12/17）
    readonly Queue<Func<Task<Action>>> queued = new();
    // 押した操作を送っているか（様子の確認だけのときは false。画面を「通信中」にしない）
    bool working;
    bool Busy => working || queued.Count > 0;
    long next;
    public bool Open { get; private set; }
    public DuelRoom? Duel { get; private set; }
    public bool Member => page == Page.Inside;
    public RoomClient? Client => client;

    // ===== みんなで演奏（12/16 A） =====
    // status の4行目から：演奏の ID・状態（gathering / playing / finished）・参加人数・自分が参加しているか
    string matchId = "", matchState = "";
    int matchPlayers, readyCourse = -1;
    bool matchMe;
    string launched = "";
    // 準備の画面（12/17 たけらい：曲が決まる → 全員ロード画面 → 難易度 → 準備OK → 全員そろったら演奏）
    int cursor = -1;
    bool readyOk;
    string[][] players = [];   // 参加した人（名前・難易度・準備OKか）
    // 曲の受け取り（様子の確認を続けながら、裏で動かす。receiveFor は、どの配布曲か）
    Task<(string? Path, int[] Courses)>? receiving;
    string receiveFor = "";
    // 配布中の曲を自分も持っていれば、その TJA と遊べる難易度（songFor は、どの配布曲について調べたか）
    string? songPath;
    int[] courses = [];
    string songFor = "";
    // みんなで演奏に入れた AUTO（ホストだけ。12/17）。スタートを押したら成績を送り始める
    BotRunner? bots;
    string botsFor = "";
    BotRunner Bots(string id)
    {
        if (bots == null || botsFor != id)
        {
            bots?.Stop();
            bots = new BotRunner(client!, id);
            botsFor = id;
        }
        return bots;
    }
    static readonly BotLevel[] BotLevels = [BotLevel.Expert, BotLevel.Middle, BotLevel.Beginner, BotLevel.Novice];

    // 演奏を始める（OnlineScene が受け取って演奏画面へ）
    public (string Path, int Course, string Match, string Title)? Launch { get; private set; }
    public void ClearLaunch() => Launch = null;

    static string[] Library() => SongList.Categories.SelectMany(c => c.Songs).Select(s => s.TjaPath).ToArray();

    // その TJA で遊べる難易度（かんたん〜おに・裏）
    static int[] Courses(string path) => TjaParser.Load(path).Courses.Select(c => (int)c.Type)
        .Where(t => t is >= 0 and <= 4).Distinct().Order().ToArray();

    // 自分の名前（今のプレイヤーのネームプレート）
    static string PlayerName()
    {
        try { return Configs.PlayerDataStore.NamePlate(LocalSession.Profiles[LocalSession.MenuPlayer]).Name; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return "プレイヤー"; }
    }

    void ApplyMatch(string[] m)
    {
        if (m.Length != 4 || !int.TryParse(m[2], out int players))
        {
            matchId = matchState = "";
            matchPlayers = 0;
            matchMe = false;
            return;
        }
        if (m[0] != matchId)
        {
            readyCourse = cursor = -1;
            readyOk = false;
        }
        (matchId, matchState, matchPlayers, matchMe) = (m[0], m[1], players, m[3] == "1");
        if (matchState == "playing" && matchMe && launched != matchId && songPath != null && readyCourse >= 0)
        {
            launched = matchId;
            if (botsFor == matchId) bots?.Start();
            Launch = (songPath, readyCourse, matchId, offer.Length == 4 ? offer[3] : "");
        }
    }

    public void Show()
    {
        Open = true;
        Duel = null;
        if (Member) return;
        waitingEos = false;
        try
        {
            connector ??= OnlineSettings.Connector();
            client = null;
            message = "";
            if (connector.CanList) Refresh();
        }
        catch (EosNotReadyException)
        {
            waitingEos = true;
            message = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or UriFormatException or ArgumentException)
        {
            message = "ルーム・対戦の接続先（中継サーバー、または EOS）が未設定です";
            connector = null;
            client = null;
        }
    }

    void Refresh()
    {
        Run(async () =>
        {
            var list = (await connector!.ForList().List()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(' ', 3)).Where(p => p.Length == 3 && p[0].Length == 32)
                .Select(p => p[0] + " " + p[1] + "/8  " + p[2]).ToArray();
            return () => { rooms = list; offset = 0; };
        });
    }

    void Run(Func<Task<Action>> work) => queued.Enqueue(work);

    // ホストが選曲で決めた曲を配って、みんなの準備を始める
    public void Offer(string path, string genre) => Run(async () =>
    {
        await client!.Upload(SharedSong.Pack(path, genre));
        try { await client.StartMatch(Digest(await client.Status())); }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            return () => message = "ほかの人がまだ演奏中です。終わってから、もう一度曲を選んでください";
        }
        return () => { next = 0; message = ""; };
    });

    static string Digest(string status) => status.Split('\n')[1];

    // 持っていない曲を受け取って保存する。曲の一覧の読み込み中でも見つかるように、Songs を直接探す
    static async Task<(string?, int[])> Receive(RoomClient room, string hash, string[] info, string root, string[] library)
    {
        string? Local() => Directory.Exists(root)
            ? SharedSong.Find(Directory.EnumerateFiles(root, "*.tja", new EnumerationOptions { RecurseSubdirectories = true }), info)
            : null;
        string? path = Local();
        if (path == null)
        {
            byte[] data = await room.Download(hash);
            if (!SharedSong.Describe(data).SequenceEqual(info)) throw new InvalidDataException();
            SharedSong.Save(root, library, data, hash);
            path = Local();
        }
        return (path, path != null ? Courses(path) : []);
    }

    void UpdateReceive()
    {
        if (receiving is { IsCompleted: true } done)
        {
            receiving = null;
            try
            {
                var (path, list) = done.GetAwaiter().GetResult();
                if (receiveFor == digest && path != null)
                {
                    (songFor, songPath, courses) = (digest, path, list);
                    SongList.StartScan();
                }
                else if (receiveFor == digest) message = "受け取った曲を読めませんでした";
            }
            catch (Exception)
            {
                // 受け取っている間に曲が変わったときは、新しい曲を受け取り直す
                if (receiveFor == digest) message = "曲を受け取れませんでした";
            }
        }
        if (receiving == null && Member && matchState == "gathering" && songPath == null && songFor == digest
            && receiveFor != digest && offer.Length == 4)
        {
            var (room, hash, info, root, library) = (client!, receiveFor = digest, offer, SongList.SongsFolder, Library());
            receiving = Task.Run(() => Receive(room, hash, info, root, library));
        }
    }

    void ChooseCourse(int course)
    {
        MenuSounds.Don();
        (readyCourse, readyOk) = (course, false);
        string id = matchId, name = PlayerName();
        Run(async () => { await client!.Ready(id, course, name); return () => { next = 0; message = ""; }; });
    }

    void SetOk(bool ok)
    {
        MenuSounds.Don();
        readyOk = ok;
        string id = matchId;
        Run(async () => { await client!.Ok(id, ok); return () => next = 0; });
    }

    // 難易度を選び直す（準備OKは取り消し）
    void Reselect()
    {
        if (readyOk) SetOk(false);
        readyCourse = -1;
    }

    // 太鼓・キーボードでの難易度選びと準備OK
    void UpdateMatchInput()
    {
        if (!Open || page != Page.Inside || matchState != "gathering" || songPath == null || courses.Length == 0) return;
        bool don = InputManager.IsDonPressed() || Raylib.IsKeyPressed(KeyboardKey.Enter);
        if (readyCourse >= 0)
        {
            if (don && !readyOk) SetOk(true);
            return;
        }
        if (cursor < 0) cursor = courses.Length - 1;
        int move = 0;
        if (InputManager.IsDrumPressed(DrumPart.LeftKa) || Raylib.IsKeyPressed(KeyboardKey.Left)) move--;
        if (InputManager.IsDrumPressed(DrumPart.RightKa) || Raylib.IsKeyPressed(KeyboardKey.Right)) move++;
        int target = Math.Clamp(cursor + move, 0, courses.Length - 1);
        if (target != cursor) { cursor = target; MenuSounds.Ka(); }
        if (don) ChooseCourse(courses[cursor]);
    }

    void Form(Page target, string value = "")
    {
        page = target;
        input.Reset(value);
        password.Reset("");
        secret = false;
        message = "";
    }

    public void Back()
    {
        if (Busy && !Member && page != Page.Home) return;
        if (page is Page.Join or Page.Create or Page.Match) Form(Page.Home);
        else if (!Member) Open = false;
        else if (matchState == "gathering" && readyCourse >= 0) Reselect();
        else message = client!.Host ? "ルームを終了するには「解散」を押してください" : "「退出」でルームを抜けます";
    }

    public void Exit()
    {
        if (!Member) return;
        var room = client!;
        var link = connector;
        bots?.Stop();
        // 退出を送ってから、ホストの役目・受け取りを止める（EOS のとき）
        _ = room.Leave().ContinueWith(_ => link?.Closed(room));
    }

    public void Update()
    {
        if (waitingEos && EosLogin.LoggedIn) Show();
        if (pending is { IsCompleted: true } result)
        {
            pending = null;
            working = false;
            try { result.GetAwaiter().GetResult()(); }
            catch (HttpRequestException e)
            {
                readyOk = false;   // 準備OKが届いていないかもしれないので、もう一度押せるようにする
                if (Member && e.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized)
                {
                    bots?.Stop();
                    connector?.Closed(client!);
                    Outside();
                }
                message = (int?)e.StatusCode switch
                {
                    401 => "合言葉・招待コードまたは参加資格を確認してください",
                    404 => "ルームが見つかりません",
                    409 => "満室またはサーバーが混雑しています",
                    _ => "サーバーに接続できませんでした"
                };
            }
            catch (Exception) { message = "処理に失敗しました。譜面・音源・保存先を確認してください"; }
        }
        UpdateReceive();
        UpdateMatchInput();
        if (pending != null) return;
        if (queued.TryDequeue(out var work))
        {
            working = true;
            pending = Task.Run(work);
            return;
        }
        if (Member && Environment.TickCount64 >= next)
        {
            // 曲が決まった・始まったのにすぐ気づけるように、準備中は1秒、ほかは2秒ごと
            next = Environment.TickCount64 + (matchState == "gathering" ? 1000 : 2000);
            // 曲の一覧は画面のスレッドで読んでおく。配布曲が変わったか、まだ見つかっていなければ、裏で探す
            string[]? library = songPath == null || songFor != digest ? Library() : null;
            string known = songFor;
            bool missing = songPath == null;
            pending = Task.Run<Action>(async () =>
            {
                string[] state = (await client!.Status()).Split('\n');
                string[] info = state.Length >= 3 && state[2].Length > 0
                    ? Encoding.UTF8.GetString(Convert.FromBase64String(state[2])).Split('\n') : [];
                string newDigest = state.Length >= 2 ? state[1] : "";
                string[] match = state.Length >= 4 && state[3].Length > 0 ? state[3].Split(' ') : [];
                bool look = library != null && info.Length == 4 && (newDigest != known || missing);
                string? path = look ? SharedSong.Find(library!, info) : null;
                int[] list = path != null ? Courses(path) : [];
                return () =>
                {
                    count = state[0]; digest = newDigest; offer = info;
                    // 確認している間に受け取りが済んでいたら（songPath がある）、見つからなかった結果で消さない
                    if (newDigest != songFor || look && path != null) { songFor = newDigest; songPath = path; courses = list; }
                    players = state.Skip(4).Select(line => line.Split('\t')).Where(p => p.Length == 3).ToArray();
                    ApplyMatch(match);
                };
            });
        }
        if (!Open || page is not (Page.Create or Page.Join or Page.Match)) return;
        var field = secret ? password : input;
        int max = secret ? 32 : page == Page.Create ? 24 : MaxCode;
        bool composing = WindowsIme.IsComposing;
        WindowsIme.RequestTextInput(new Rectangle(540, secret ? 535 : 330, 840, 64), new(552, secret ? 546 : 342));
        for (int c; (c = Raylib.GetCharPressed()) > 0;)
            if (!composing && Rune.IsValid(c) && !Rune.IsControl(new Rune(c))) field.Insert(char.ConvertFromUtf32(c), max);
        string ime = WindowsIme.TakeResultText();
        field.Insert(ime, max);
        if (!composing && ime.Length == 0 && (Raylib.IsKeyPressed(KeyboardKey.Backspace) ||
            Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace))) field.Backspace();
    }

    static void Label(string text, int y, int size = 30)
    {
        float width = FontManager.Measure(text, size).X;
        FontManager.Draw(text, 540, y, width > 840 ? size * 840 / width : size, Color.White);
    }

    void Field(TextInputBuffer field, int y, bool hidden)
    {
        Rectangle area = new(540, y, 840, 62);
        Raylib.DrawRectangleRec(area, new Color(34, 51, 73, 255));
        if (Gui.Clicked(area)) secret = hidden;
        string text = hidden ? new string('*', field.Text.Length) : field.Text;
        if (secret == hidden) text += WindowsIme.CompositionText + "│";
        Label(text, y + 12);
    }

    void Submit(bool create)
    {
        string name = input.Text.Trim(), pass = password.Text;
        if (name.Length == 0 || create && name.Length > 24) { message = "入力内容を確認してください"; return; }
        if (create && mode == 1 && string.IsNullOrWhiteSpace(pass)) { message = "合言葉を入力してください"; return; }
        RoomClient entering;
        string code = name;
        try { entering = create ? connector!.ForCreate() : connector!.ForJoin(name, out code); }
        catch (InvalidDataException) { message = "ルームID・招待コードを確認してください"; return; }
        Run(async () =>
        {
            await entering.Enter(create, code, Modes[mode], pass);
            return () =>
            {
                client = entering;
                Form(Page.Inside);
                count = ""; digest = ""; next = 0;
                message = create ? "ルーム作成完了" : "ルームに参加しました";
            };
        });
    }

    // ルームの外に出た：ルームの中のことを忘れる
    void Outside()
    {
        queued.Clear();
        receiving = null;
        receiveFor = matchId = matchState = "";
        Form(Page.Home);
    }

    static void Loading(string text)
    {
        Label(text, 440);
        Raylib.DrawRectangle(540, 520, 840, 10, new Color(34, 51, 73, 255));
        int x = (int)(Raylib.GetTime() * 600 % 1040) - 200;   // 左から右へ流れる光
        int left = Math.Max(0, x), right = Math.Min(840, x + 200);
        Raylib.DrawRectangle(540 + left, 520, right - left, 10, new Color(230, 90, 60, 255));
    }

    // 曲が決まってから演奏が始まるまで：ロード → 難易度 → 準備OK
    void DrawMatch()
    {
        Label(offer.Length == 4 ? offer[3] : "", 250);
        if (matchState == "playing")
        {
            Label(matchMe ? "まもなく始まります" : "演奏中です。終わるまで待ってください", 440);
            return;
        }
        if (songPath == null)
        {
            if (receiving != null || receiveFor != digest) Loading("曲を準備しています…");
            else if (Gui.PrimaryButton(new(540, 520, 400, 64), "もう一度受け取る")) { receiveFor = ""; message = ""; }
            return;
        }
        if (courses.Length == 0) { Label("この譜面には遊べる難易度がありません", 440); return; }
        if (readyCourse < 0)
        {
            Label("難易度を選んでください（カッで選ぶ・ドンで決定）", 330, 26);
            for (int i = 0; i < courses.Length; i++)
            {
                Rectangle area = new(540 + i * 170, 420, 160, 120);
                string label = Chart.GetCourseName((CourseType)courses[i]);
                if (i == cursor ? Gui.PrimaryButton(area, label) : Gui.Button(area, label)) { ChooseCourse(courses[i]); return; }
            }
            return;
        }
        if (readyOk) Label("準備OK！　ほかの人を待っています", 304);
        else if (Gui.PrimaryButton(new(540, 294, 580, 54), "ドンで準備OK！")) SetOk(true);
        if (Gui.Button(new(1140, 294, 240, 54), "難易度を変える")) { Reselect(); return; }
        for (int i = 0; i < players.Length; i++)
        {
            var (name, course, ok) = (players[i][0], players[i][1], players[i][2] == "1");
            Raylib.DrawRectangle(540, 364 + i * 41, 840, 37, ok ? new Color(30, 92, 66, 255) : new Color(34, 51, 73, 255));
            FontManager.Draw(name, 556, 369 + i * 41, 24, Color.White);
            FontManager.Draw(int.TryParse(course, out int c) ? Chart.GetCourseName((CourseType)c) : "", 1000, 369 + i * 41, 24, Color.White);
            FontManager.Draw(ok ? "準備OK" : "準備中", 1250, 369 + i * 41, 24, Color.White);
        }
        // AUTO も参加人数に入るので、人数（count）とは別に数える
        int botCount = botsFor == matchId ? bots?.Count ?? 0 : 0;
        int total = (int.TryParse(count, out int people) ? people : 0) + botCount;
        if (client!.Host && total > players.Length) Label($"あと {total - players.Length}人が曲の準備・難易度を選んでいます", 742, 22);
        // 受け取れない人などがいても始められるように（ホストだけ）
        if (client.Host && readyOk && (players.Any(p => p[2] != "1") || total > players.Length)
            && Gui.Button(new(820, 834, 280, 58), "待たずに始める"))
        {
            string id = matchId;
            Run(async () => { await client.Go(id); return () => next = 0; });
        }
        // AUTO を入れる（ホストだけ）。難易度はホストと同じ
        if (client.Host && !readyOk && total < 8)
        {
            Label("AUTO を入れる", 702, 22);
            for (int i = 0; i < BotLevels.Length; i++)
            {
                BotLevel level = BotLevels[i];
                if (!Gui.Button(new(760 + i * 155, 695, 145, 44), BotSkill.Name(level))) continue;
                string id = matchId, path = songPath;
                int course = readyCourse, number = botCount + 1;
                string name = number == 1 ? $"AUTO（{BotSkill.Name(level)}）" : $"AUTO{number}（{BotSkill.Name(level)}）";
                Run(async () =>
                {
                    var chart = TjaParser.Load(path);
                    var target = chart.Courses.First(c => (int)c.Type == course);
                    var random = new Random();
                    var plan = MatchBot.Plan(target, level, BotSkill.Pick(level, random), random);
                    string key = await client.AddBot(id, course, name);
                    return () =>
                    {
                        Bots(id).Add(key, plan);
                        next = 0;
                        message = $"{name}（{Chart.GetCourseName((CourseType)course)}）を入れました";
                    };
                });
            }
        }
    }

    public void Draw()
    {
        Raylib.ClearBackground(new Color(20, 38, 64, 255));
        Gui.ResetClip();
        Raylib.DrawRectangle(0, 0, 1920, 1080, new Color(0, 0, 0, 170));
        Raylib.DrawRectangle(470, 142, 980, 796, new Color(16, 28, 49, 252));
        Label(page switch { Page.Create => "ルームを作る", Page.Join => "ルームに参加",
            Page.Match => "1対1対戦", Page.Inside => $"{client!.Name}　{count} / 8", _ => "オンライン" }, 190, 44);
        Label(message, 770, 26);
        if (page == Page.Home)
        {
            if (EosLogin.Status.Length > 0) Label(EosLogin.Status, 900, 22);
            if (EosLogin.CanRetry && Gui.Button(new(1090, 834, 290, 58), "EOSに再接続")) EosLogin.Start();
        }
        if (!Member && Gui.Button(new(540, 834, 260, 58), "戻る")) { Back(); return; }
        if (Busy && (!Member || matchState != "gathering"))
        {
            if (Member) Loading("通信中…"); else Label("通信中…", 370);
            return;
        }
        // 準備OKのまま選曲に行くと、選んでいる間に始まってしまうので、取り消すまで出さない
        if (Member && client!.Host && matchState != "playing" && !(matchState == "gathering" && readyOk)
            && Gui.Button(new(540, 834, 260, 58), matchState == "gathering" ? "曲を変える" : "曲を選ぶ"))
        {
            Open = false;
            return;
        }
        if (connector == null)
        {
            Label(waitingEos ? "EOS にログインすると、ルームを使えます（状態は画面の下）"
                : "ルーム・対戦には中継サーバーの設定が必要です。", 470, 26);
            return;
        }
        if (page == Page.Match)
        {
            Label("対戦相手と同じ合言葉を入力してください（8文字以上）", 430, 26);
            Field(password, 535, true);
            if (Gui.PrimaryButton(new(980, 834, 400, 58), "曲を選ぶ"))
            {
                if (connector.DuelServer is not Uri server) { message = "この接続では1対1対戦は使えません"; return; }
                Duel = DuelRoom.FromPassphrase(server, password.Text);
                if (Duel == null) message = "合言葉は8文字以上必要です";
                else { password.Reset(""); Open = false; }
            }
            return;
        }
        if (page == Page.Home && connector.DuelServer != null && Gui.Button(new(1090, 180, 290, 62), "1対1対戦"))
        {
            Form(Page.Match);
            secret = true;
            return;
        }
        if (page == Page.Home)
        {
            if (Gui.PrimaryButton(new(540, 275, 400, 64), "ルームを作る")) Form(Page.Create);
            if (Gui.Button(new(980, 275, 400, 64), "ID・招待コードで参加")) Form(Page.Join);
            if (!connector.CanList)
            {
                Label("このルームは、作った人から「ルームID」を受け取って参加します", 400, 26);
                Label("1対1で対戦するときは、2人でルームに入って「みんなで演奏」を使います", 450, 24);
                return;
            }
            Label("公開ルーム", 376);
            if (Gui.Button(new(1120, 361, 260, 55), "更新")) Refresh();
            foreach (var (line, i) in rooms.Skip(offset).Take(4).Select((v, i) => (v, i)))
                if (Gui.Button(new(540, 430 + i * 65, 840, 58), line[33..]))
                {
                    Form(Page.Join, line[..32]);
                    Submit(false);
                }
            if (offset > 0 && Gui.Button(new(540, 695, 160, 52), "前へ")) offset -= 4;
            if (offset + 4 < rooms.Length && Gui.Button(new(1220, 695, 160, 52), "次へ")) offset += 4;
        }
        else if (page is Page.Create or Page.Join or Page.Match)
        {
            bool create = page == Page.Create;
            Label(create ? "ルーム名（24文字まで）" : "ルームID または 招待コード", 276);
            Field(input, 330, false);
            if (create)
            {
                for (int i = 0; i < 3; i++)
                {
                    Rectangle area = new(540 + i * 285, 415, 270, 58);
                    if (mode == i ? Gui.PrimaryButton(area, Labels[i]) : Gui.Button(area, Labels[i]))
                    { mode = i; secret = mode == 1; }
                }
            }
            else if (Gui.Button(new(540, 410, 300, 55), "貼り付け"))
            {
                string code = (Raylib.GetClipboardText_() ?? "").Trim();
                if (code.Length <= MaxCode && !code.Any(char.IsControl)) input.Reset(code);
            }
            if (!create || mode == 1)
            {
                Label(create ? "合言葉" : "合言葉（必要な場合）", 492);
                Field(password, 535, true);
            }
            if (Gui.PrimaryButton(new(980, 834, 400, 58), create ? "作成" : "参加")) Submit(create);
        }
        else
        {
            if (client == null) return;   // ルームの中（Member）のときは必ずある
            if (matchState is "gathering" or "playing")
            {
                DrawMatch();
            }
            else
            {
                Label(Labels[Array.IndexOf(Modes, client.Mode)], 270);
                if (client.Mode != "invite" && Gui.Button(new(540, 335, 420, 62), "ルームIDをコピー"))
                { Raylib.SetClipboardText(connector.Share(client.Id)); message = "IDをコピーしました"; }
                if (client.Host && client.Mode == "invite" && Gui.Button(new(540, 335, 600, 62), "使い切り招待コードを発行・コピー"))
                    Run(async () =>
                    {
                        string code = connector.Share(await client.Invite());
                        return () => { Raylib.SetClipboardText(code); message = "コピー完了。再発行すると前のコードは無効です"; };
                    });
                Label(client.Host ? "「曲を選ぶ」で曲を決めると、みんなの準備が始まります" : "ホストが曲を選ぶのを待っています", 460);
                if (client.Host) Label("持っていない人には自動で配ります。配布許可のある曲だけを使ってください", 530, 24);
                if (matchState == "finished") Label("前回の演奏は終わりました", 600, 24);
                // 配布中の曲で、もう一度準備を始める
                if (client.Host && matchState == "finished" && Gui.Button(new(540, 650, 420, 58), "同じ曲でもう一度"))
                    Run(async () =>
                    {
                        await client.StartMatch(digest);
                        return () => { next = 0; message = ""; };
                    });
            }
            if (Gui.Button(new(1110, 834, 270, 58), client.Host ? "解散" : "退出"))
                Run(async () =>
                {
                    var room = client;
                    bots?.Stop();
                    await room.Leave();
                    return () =>
                    {
                        connector.Closed(room);
                        Outside();
                        if (connector.CanList) Refresh();
                    };
                });
        }
    }
}
