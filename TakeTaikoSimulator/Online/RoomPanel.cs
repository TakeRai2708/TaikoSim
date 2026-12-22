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

// ルームの処理と、ルームに入る前の画面。ルームの中の画面は RoomView.cs（12/22 に分けた）
internal sealed partial class RoomPanel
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
    bool readyOk;
    string[][] players = [];   // 参加した人（名前・難易度・準備OKか・AUTO か）
    // いつもの難易度の画面を開くか（戻ってきたら false。「難易度を選ぶ」かドンでもう一度開く）
    bool openDifficulty;
    // 受け取った曲を、曲の一覧に入れるための読み直しがまだか
    bool needScan;
    public RoomSong? Choosing { get; private set; }
    public void ClearChoosing() => Choosing = null;
    public bool IsPreparing(string match) => matchState == "gathering" && matchId == match;
    // 曲の受け取り（様子の確認を続けながら、裏で動かす。receiveFor は、どの配布曲か）
    Task<string?>? receiving;
    string receiveFor = "";
    // 配布中の曲を自分も持っていれば、その TJA（songFor は、どの配布曲について調べたか）
    string? songPath;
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
    //   Song は、曲の一覧にあるその曲（まだ一覧に無ければ null。そのときは Title を使う）
    public (string Path, int Course, string Match, string Title, SongEntry? Song, SongCategory Category)? Launch { get; private set; }
    public void ClearLaunch() => Launch = null;

    static string[] Library() => SongList.Categories.SelectMany(c => c.Songs).Select(s => s.TjaPath).ToArray();

    // 自分の名前（今のプレイヤーのネームプレート）
    static string PlayerName() => MyPlate().Name;

    static NamePlateConfig MyPlate()
    {
        try { return PlayerDataStore.NamePlate(LocalSession.Profiles[LocalSession.MenuPlayer]); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return new(); }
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
            readyCourse = -1;
            readyOk = false;
            openDifficulty = true;
        }
        (matchId, matchState, matchPlayers, matchMe) = (m[0], m[1], players, m[3] == "1");
        if (matchState == "playing" && matchMe && launched != matchId && songPath != null && readyCourse >= 0)
        {
            launched = matchId;
            if (botsFor == matchId) bots?.Start();
            var (genre, title) = OfferName();
            SongCategory category = Box(genre);   // boxSong もここで決まる
            Launch = (songPath, readyCourse, matchId, title, boxSong, category);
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

    // 演奏画面に出す、みんなのネームプレート（ルームに入った順の番号ごと）
    public Dictionary<int, NamePlateConfig> Plates() => members.ToDictionary(m => m.No, m => m.Plate);
    // 曲を選べるか（選曲担当か。まだルームの様子が届いていなければ、ホストかどうか）
    public bool CanPick => members.FirstOrDefault(m => m.Me)?.Picker ?? client?.Host == true;
    // 曲を選んでいる間に、担当がほかの人に変わった
    public void PickLost() => message = "選曲担当がほかの人に変わりました";

    // 選曲担当が選曲で決めた曲を配って、みんなの準備を始める
    public void Offer(string path, string genre) => Run(async () =>
    {
        offering = true;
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
    static async Task<string?> Receive(RoomClient room, string hash, string[] info, string root, string[] library)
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
        return path;
    }

    void UpdateReceive()
    {
        if (receiving is { IsCompleted: true } done)
        {
            receiving = null;
            try
            {
                string? path = done.GetAwaiter().GetResult();
                if (receiveFor == digest && path != null)
                {
                    (songFor, songPath, needScan) = (digest, path, true);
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

    public void ChooseCourse(int course)
    {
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
        openDifficulty = true;
    }

    void UpdateMatchInput()
    {
        if (needScan && !SongList.IsScanning) { SongList.StartScan(); needScan = false; }
        if (!Open || page != Page.Inside || matchState != "gathering" || songPath == null || chatting) return;
        bool don = InputManager.IsDonPressed() || Raylib.IsKeyPressed(KeyboardKey.Enter);
        if (readyCourse >= 0)
        {
            if (don && !readyOk) SetOk(true);
            return;
        }
        if (don) openDifficulty = true;
        // 受け取ったばかりの曲は、一覧の読み直しが終わってから
        if (!openDifficulty || Busy || needScan || SongList.IsScanning) return;
        openDifficulty = false;
        if (FindSong(songPath) is var (song, category))
        {
            message = "";
            Choosing = new RoomSong(song, category, matchId);
            Open = false;
        }
        else message = "この曲の譜面を読めませんでした";
    }

    static (SongEntry Song, SongCategory Category)? FindSong(string path)
    {
        path = Path.GetFullPath(path);
        foreach (var category in SongList.Categories)
            if (category.Songs.Find(s => !s.HasError && string.Equals(Path.GetFullPath(s.TjaPath), path, StringComparison.OrdinalIgnoreCase)) is { } song)
                return (song, category);
        return null;
    }

    // 決まった曲のカテゴリ（自分の box.def）。まだ持っていない曲は、同じジャンルのカテゴリ
    SongCategory? box;
    SongEntry? boxSong;   // 自分が持っているその曲（難易度と★を出す。まだ持っていなければ null）
    (string?, string, object)? boxFor;
    SongCategory Box(string genre)
    {
        var key = (songPath, genre, (object)SongList.Categories);
        if (box == null || boxFor != key)
        {
            boxFor = key;
            var found = songPath != null ? FindSong(songPath) : null;
            boxSong = found?.Song;
            box = found?.Category
                ?? SongList.Categories.FirstOrDefault(c => string.Equals(string.IsNullOrWhiteSpace(c.Genre) ? c.Title : c.Genre, genre, StringComparison.OrdinalIgnoreCase))
                ?? new SongCategory { Title = genre, Genre = genre, Color = SongList.GenreColor(genre) };
        }
        return box;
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
        if (chatting) { chatting = false; return; }   // チャットを打っている間の Esc は、チャットを閉じるだけ
        if (Busy && !Member && page != Page.Home) return;
        if (page is Page.Join or Page.Create or Page.Match) Form(Page.Home);
        else if (!Member) Open = false;
        else if (matchState == "gathering" && readyCourse >= 0) Reselect();
        else message = client!.Host ? "右上の「長押しで解散」を押し続けると、ルームを終了します" : "右上の「長押しで退出」を押し続けると、ルームを抜けます";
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
            if (working) offering = false;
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
                    403 => "今の選曲担当ではないので、曲を決められませんでした",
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
        UpdateChatInput();   // 通信の途中でも、打った文字がなくならないように先に読む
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
            int seen = lastChat;
            bool missing = songPath == null;
            pending = Task.Run<Action>(async () =>
            {
                string[] state = (await client!.Status(seen)).Split('\n');
                string[] info = state.Length >= 3 && state[2].Length > 0
                    ? Encoding.UTF8.GetString(Convert.FromBase64String(state[2])).Split('\n') : [];
                string newDigest = state.Length >= 2 ? state[1] : "";
                string[] match = state.Length >= 4 && state[3].Length > 0 ? state[3].Split(' ') : [];
                bool look = library != null && info.Length == 4 && (newDigest != known || missing);
                string? path = look ? SharedSong.Find(library!, info) : null;
                return () =>
                {
                    count = state[0]; digest = newDigest; offer = info;
                    // 確認している間に受け取りが済んでいたら（songPath がある）、見つからなかった結果で消さない
                    if (newDigest != songFor || look && path != null) { songFor = newDigest; songPath = path; }
                    string[][] lines = state.Skip(4).Select(line => line.Split('\t')).ToArray();
                    players = lines.Where(p => p.Length == 4).ToArray();
                    ReadRoom(lines);
                    ApplyMatch(match);
                };
            });
        }
        if (!Open || page is not (Page.Create or Page.Join or Page.Match)) return;
        var field = secret ? password : input;
        int max = secret ? 32 : page == Page.Create ? 24 : MaxCode;
        TypeInto(field, max, new Rectangle(540, secret ? 535 : 330, 840, 64), new(552, secret ? 546 : 342));
    }

    // 打った文字（日本語も）を field に入れる。Enter で決定したら true（日本語の変換を決める Enter は数えない）
    static bool TypeInto(TextInputBuffer field, int max, Rectangle area, System.Numerics.Vector2 caret)
    {
        bool composing = WindowsIme.IsComposing;
        WindowsIme.RequestTextInput(area, caret);
        for (int c; (c = Raylib.GetCharPressed()) > 0;)
            if (!composing && Rune.IsValid(c) && !Rune.IsControl(new Rune(c))) field.Insert(char.ConvertFromUtf32(c), max);
        string ime = WindowsIme.TakeResultText();
        field.Insert(ime, max);
        if (composing || ime.Length > 0) return false;
        if (Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace)) field.Backspace();
        return Raylib.IsKeyPressed(KeyboardKey.Enter);
    }

    static void Label(string text, float y, float size = 30, float x = 540, float max = 840, Color? color = null)
    {
        float width = FontManager.Measure(text, size).X;
        FontManager.Draw(text, x, y, width > max ? size * max / width : size, color ?? Gui.TextColor);
    }

    void Field(TextInputBuffer field, int y, bool hidden)
    {
        Rectangle area = new(540, y, 840, 62);
        bool focused = secret == hidden;
        if (focused) Gui.Glow(area, 12, Gui.AccentColor, 0.6f);
        SmoothShapes.Rectangle(area, 12, Gui.BoxColor);
        SmoothShapes.Border(area, 12, 1.5f, focused ? Gui.AccentColor : Gui.BorderColor);
        if (Gui.Clicked(area)) secret = hidden;
        string text = hidden ? new string('*', field.Text.Length) : field.Text;
        if (focused) text += WindowsIme.CompositionText + "│";
        Label(text, y + 14, 30, 560, 800);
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
        NamePlateConfig me = MyPlate();
        Run(async () =>
        {
            await entering.Enter(create, code, Modes[mode], pass);
            // ルームの画面にネームプレートを出す（前の版の中継サーバーは知らない操作なので、失敗しても入るのは続ける）
            try { await entering.SetPlate(me.Name, me.Title, me.Rank, me.IsRankGold, me.NamePlateId, me.RankType); }
            catch (HttpRequestException) { }
            return () =>
            {
                client = entering;
                Form(Page.Inside);
                count = ""; digest = ""; next = 0; ResetRoom();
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
        ResetRoom();
        Form(Page.Home);
    }

    static void Panel(Rectangle area)
    {
        UiTheme.FillPanel(area, 24, 0.8f);
        SmoothShapes.Border(area, 24, 1.5f, Gui.BorderColor);
    }

    public void Draw()
    {
        Gui.ResetClip();
        Rectangle screen = new(0, 0, 1920, 1080);
        DrawBackground(screen);
        if (Member) { DrawInside(); return; }
        Panel(new(470, 142, 980, 796));
        MenuDraw.Text(page switch { Page.Create => "ルームを作る", Page.Join => "ルームに参加",
            Page.Match => "1対1対戦", _ => "オンライン" }, 540, 184, 50, Gui.TextColor);
        Label(message, 770, 26, color: Gui.SakuraColor);
        if (page == Page.Home)
        {
            if (EosLogin.Status.Length > 0) Label(EosLogin.Status, 900, 22, color: Gui.SubTextColor);
            if (EosLogin.CanRetry && Gui.Button(new(1090, 834, 290, 58), "EOSに再接続")) EosLogin.Start();
        }
        if (Gui.Button(new(540, 834, 260, 58), "戻る")) { Back(); return; }
        if (Busy) { Label("通信中…", 370); return; }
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
            if (!connector.CanList)
            {
                if (Gui.PrimaryButton(new(540, 290, 840, 120), "ルームを作る", 40)) Form(Page.Create);
                Label("曲を選んで、最大8人で同時に演奏できます（2人なら対戦に）", 424, 24, color: Gui.SubTextColor);
                if (Gui.Button(new(540, 500, 840, 120), "ID・招待コードで参加", 40)) Form(Page.Join);
                Label("ルームを作った人から「ルームID」をもらってください", 634, 24, color: Gui.SubTextColor);
                return;
            }
            if (Gui.PrimaryButton(new(540, 275, 400, 64), "ルームを作る")) Form(Page.Create);
            if (Gui.Button(new(980, 275, 400, 64), "ID・招待コードで参加")) Form(Page.Join);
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
    }
}
