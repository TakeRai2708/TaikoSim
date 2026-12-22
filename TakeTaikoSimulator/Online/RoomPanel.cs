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

// ルームの処理と、入力。ルームに入る前の画面は RoomEntry.cs、中の画面は RoomView.cs（12/22 に分けた）
internal sealed partial class RoomPanel
{
    enum Page { Home, Create, Join, Match, Inside }
    Page page;
    readonly TextInputBuffer input = new(), password = new();
    bool secret;
    static readonly string[] Modes = ["public", "password", "invite"];
    static readonly string[] Labels = ["公開", "合言葉", "招待制"];
    int mode, offset, createMax = RoomCore.MaxMembers;
    string[] offer = [];
    PublicRoom[] rooms = [];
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
    string launched = "", returned = "";   // 演奏画面に出た演奏・そこから戻ってきた演奏
    // 準備の画面（12/17 たけらい：曲が決まる → 全員ロード画面 → 難易度 → 準備OK → 全員そろったら演奏）
    bool readyOk;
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
    // 席の AUTO の演奏（ホストだけ。12/17）。演奏が始まったら成績を送り始める
    BotRunner? bots;
    string botsFor = "";

    // 席の AUTO 全員を、この演奏に参加させる（難易度はホストと同じ。選び直したときは入れ替える。12/22）
    async Task<Action> PlaceBots(RoomClient room, string id, string path, int course)
    {
        var list = ReadAutos((await room.Status(int.MaxValue)).Split('\n').Skip(4).Select(line => line.Split('\t')));
        var runner = new BotRunner(room, id);
        if (list.Length > 0)
        {
            var target = TjaParser.Load(path).Courses.First(c => (int)c.Type == course);
            var random = new Random();
            foreach (var auto in list)
            {
                var plan = MatchBot.Plan(target, auto.Level, BotSkill.Pick(auto.Level, random), random);
                runner.Add(await room.AddBot(id, course, auto.No), plan);
            }
        }
        return () =>
        {
            bots?.Stop();
            (bots, botsFor) = (runner, id);
            next = 0;
            message = "";
        };
    }

    // ホストが難易度を選んだあとに AUTO を足し引きしたら、演奏に参加する AUTO も合わせる。まだなら何もしない
    Func<RoomClient, Task<Action>> BotsAfterChange()
    {
        if (matchState != "gathering" || readyCourse < 0 || songPath is not { } path)
            return _ => Task.FromResult<Action>(() => { next = 0; message = ""; });
        var (id, course) = (matchId, readyCourse);
        return room => PlaceBots(room, id, path, course);
    }

    void AddAuto(BotLevel level)
    {
        if (Busy) return;
        string name = "";
        // 使っていない、いちばん小さい番号を付ける（1つめは番号なし）
        for (int n = 1; name.Length == 0; n++)
        {
            string head = n == 1 ? "AUTO（" : $"AUTO{n}（";
            if (!autos.Any(a => a.Name.StartsWith(head))) name = $"{head}{BotSkill.Name(level)}）";
        }
        var (room, after) = (client!, BotsAfterChange());
        Run(async () =>
        {
            int no = await room.AddAuto((int)level, name);
            Action done = await after(room);
            return () =>
            {
                autos = [.. autos, new RoomAuto(no, level, -1, name)];
                joinedAt.TryAdd(no, Raylib.GetTime());
                done();
            };
        });
    }

    void RemoveAuto(int no)
    {
        if (Busy) return;
        var (room, after) = (client!, BotsAfterChange());
        Run(async () =>
        {
            await room.RemoveAuto(no);
            Action done = await after(room);
            return () => { autos = autos.Where(a => a.No != no).ToArray(); done(); };
        });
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
        if (m[0] != matchId) NewMatch(m[0]);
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
        if (Member)
        {
            returned = launched;
            next = 0;   // 戻ってきたら、すぐ様子を見る
            return;
        }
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
                .Select(line => line.Split(' ', 5)).Where(p => p.Length == 5 && p[0].Length == 32 && p.Skip(1).Take(3).All(n => int.TryParse(n, out _)))
                .Select(p => new PublicRoom(p[0], int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]), p[4])).ToArray();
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

    // 選曲担当が選曲で決めた曲を配って、みんなの準備を始める。自分の難易度（course）も、もう決まっている
    public void Offer(string path, string genre, int course)
    {
        offering = true;   // 配り終わるまで、前の曲の準備は動かさない
        Run(() => SendSong(path, genre, course));
    }

    async Task<Action> SendSong(string path, string genre, int course)
    {
        offering = true;
        byte[] song = SharedSong.Pack(path, genre);
        string[] info = SharedSong.Describe(song);
        await client!.Upload(song);
        string hash, id;
        try { id = await client.StartMatch(hash = Digest(await client.Status())); }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            return () => message = "ほかの人がまだ演奏中です。終わってから、もう一度曲を選んでください";
        }
        // 次に様子を見るのを待たずに、新しい曲の準備に切り替える
        //   （前の曲の準備が残っている間にドンを押すと、前の曲の難易度の画面が開いて、難易度を2回選ばされていた。12/22）
        return () =>
        {
            (digest, offer, songFor, songPath) = (hash, info, hash, path);
            NewMatch(id);
            openDifficulty = false;
            message = "";
            ChooseCourse(course);
        };
    }

    // 新しい準備が始まった：難易度を選ぶところから
    void NewMatch(string id)
    {
        (matchId, matchState, matchMe) = (id, "gathering", false);
        readyCourse = -1;
        readyOk = false;
        openDifficulty = true;
    }

    // 準備をやめて、曲を選ぶ前に戻す（選曲担当かホスト）
    void CancelMatch()
    {
        if (Busy) return;
        var (room, id) = (client!, matchId);
        Run(async () =>
        {
            await room.CancelMatch(id);
            return () =>
            {
                matchId = matchState = "";
                readyCourse = -1;
                readyOk = openDifficulty = false;
                next = 0;
                message = "";
            };
        });
    }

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
        var (room, after) = (client!, client!.Host ? BotsAfterChange() : _ => Task.FromResult<Action>(() => { next = 0; message = ""; }));
        Run(async () => { await room.Ready(id, course, name); return await after(room); });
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

    void UpdateMatchInput(bool keys)
    {
        if (needScan && !SongList.IsScanning) { SongList.StartScan(); needScan = false; }
        if (!keys || !Open || page != Page.Inside || matchState != "gathering" || songPath == null || chatting || offering) return;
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
        if (WindowsIme.IsComposing) return;           // 変換中の Esc は、変換の取り消し
        if (botSlot >= 0) { botSlot = -1; return; }   // AUTO の上手さを選んでいる間の Esc は、それを閉じるだけ
        if (chatting) { chatting = false; return; }   // チャットを打っている間の Esc は、チャットを閉じるだけ
        if (Busy && !Member && page != Page.Home) return;
        if (page is Page.Join or Page.Create or Page.Match) Form(Page.Home);
        else if (!Member) Open = false;
        else if (matchState == "gathering" && readyCourse >= 0) Reselect();
        else if (matchState == "gathering" && (CanPick || client!.Host)) CancelMatch();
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

    // 設定のキーで開いてよいか。文字を打つ欄があるときは、文字に使わないキー（F1〜F12）のときだけ
    public bool AllowSettingsKey => Member ? !chatting
        : ConfigManager.Key.SystemKeys.TryGetValue(SystemAction.Settings, out KeyboardKey key) && key is >= KeyboardKey.F1 and <= KeyboardKey.F12;

    // keys：キーの操作を受け付けるか（設定を開いている間は false で、通信だけ進める）
    public void Update(bool keys = true)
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
                // 入口の「ID で参加」で合言葉が要るルームだった：合言葉を入れる画面へ
                if (!Member && page == Page.Home && e.StatusCode == System.Net.HttpStatusCode.Unauthorized && input.Text.Length > 0)
                {
                    Form(Page.Join, input.Text);
                    secret = true;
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
        UpdateMatchInput(keys);
        // 通信の途中でも、打った文字や変換がなくならないように先に読む
        if (keys)
        {
            UpdateChatInput();
            UpdateEntryInput();
        }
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
                    ReadRoom(lines);
                    ApplyMatch(match);
                };
            });
        }
    }

    // ルームに入る前の画面の、文字を打つ欄
    void UpdateEntryInput()
    {
        if (!Open || page == Page.Inside || connector == null) return;
        if (page == Page.Home) secret = false;
        Rectangle place = FieldArea(secret);
        // ルーム ID は英数字だけなので、日本語入力は使わない（全角になって見つからない、を防ぐ）
        bool enter = TypeInto(secret ? password : input, FieldMax, place, Inner(place), EntryTextSize, secret, ime: secret || page == Page.Create);
        if ((Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl)) && Raylib.IsKeyPressed(KeyboardKey.V)) Paste();
        if (enter && !Busy && page == Page.Home && input.Text.Trim().Length > 0) Submit(false);
    }

    // 打った文字（日本語も）を field に入れる。Enter で決定したら true（日本語の変換を決める Enter は数えない）
    //   inner：字を描く所（DrawInput と同じもの）。日本語入力の候補を、カーソルの所に出すのに使う
    static bool TypeInto(TextInputBuffer field, int max, Rectangle area, Rectangle inner, float size, bool hidden = false, bool ime = true)
    {
        bool composing = WindowsIme.IsComposing;
        static bool Hit(KeyboardKey key) => Raylib.IsKeyPressed(key) || Raylib.IsKeyPressedRepeat(key);
        for (int c; (c = Raylib.GetCharPressed()) > 0;)
            if (!composing && Rune.IsValid(c) && !Rune.IsControl(new Rune(c))) field.Insert(char.ConvertFromUtf32(c), max);
        string result = WindowsIme.TakeResultText();
        field.Insert(result, max);
        // 変換中・変換を確定したフレームのキーは、日本語入力のもの
        bool own = !composing && result.Length == 0;
        if (own)
        {
            if (Hit(KeyboardKey.Left)) field.MoveLeft();
            if (Hit(KeyboardKey.Right)) field.MoveRight();
            if (Hit(KeyboardKey.Home)) field.MoveHome();
            if (Hit(KeyboardKey.End)) field.MoveEnd();
            if (Hit(KeyboardKey.Backspace)) field.Backspace();
            if (Hit(KeyboardKey.Delete)) field.Delete();
        }
        if (ime) WindowsIme.RequestTextInput(area, new(inner.X + CaretX(field, size, hidden) - InputScroll(field, inner, size, hidden), inner.Y));
        return own && !WindowsIme.IsComposing && (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.KpEnter));
    }

    int FieldMax => secret ? 32 : page == Page.Create ? 24 : MaxCode;

    // 変換の途中でボタンや別の欄を押したら、打った所までを確定して入れる（消えてなくならないように）
    void CommitIme() => (secret ? password : input).Insert(WindowsIme.Commit(), FieldMax);

    void Submit(bool create)
    {
        CommitIme();
        string name = input.Text.Trim(), pass = password.Text;
        if (name.Length == 0 || create && name.Length > 24) { message = "入力内容を確認してください"; return; }
        if (create && mode == 1 && string.IsNullOrWhiteSpace(pass)) { message = "合言葉を入力してください"; return; }
        RoomClient entering;
        string code = name;
        try { entering = create ? connector!.ForCreate() : connector!.ForJoin(name, out code); }
        catch (InvalidDataException) { message = "ルームID・招待コードを確認してください"; return; }
        NamePlateConfig me = MyPlate();
        int size = createMax;
        Run(async () =>
        {
            await entering.Enter(create, code, Modes[mode], pass, size);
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
}
