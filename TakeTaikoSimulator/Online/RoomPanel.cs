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
    bool readyOk;
    string[][] players = [];   // 参加した人（名前・難易度・準備OKか・AUTO か）
    string[][] members = [];   // ルームにいる人（"M"・名前・印 H＝ホスト Y＝自分）。12/22
    bool showId;               // ルームの画面の上で、ルームID を見せているか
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
    public (string Path, int Course, string Match, string Title)? Launch { get; private set; }
    public void ClearLaunch() => Launch = null;

    static string[] Library() => SongList.Categories.SelectMany(c => c.Songs).Select(s => s.TjaPath).ToArray();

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
            readyCourse = -1;
            readyOk = false;
            openDifficulty = true;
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
        if (!Open || page != Page.Inside || matchState != "gathering" || songPath == null) return;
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
    (string?, string, object)? boxFor;
    SongCategory Box(string genre)
    {
        var key = (songPath, genre, (object)SongList.Categories);
        if (box == null || boxFor != key)
        {
            boxFor = key;
            box = (songPath != null ? FindSong(songPath)?.Category : null)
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
        if (Busy && !Member && page != Page.Home) return;
        if (page is Page.Join or Page.Create or Page.Match) Form(Page.Home);
        else if (!Member) Open = false;
        else if (matchState == "gathering" && readyCourse >= 0) Reselect();
        else if (matchState is "gathering" or "playing")
            message = client!.Host ? "ルームを終了するには「解散」を押してください" : "「退出」でルームを抜けます";
        else message = client!.Host ? "ルームを終了するには「ルームを解散」を押してください" : "「ルームから出る」でルームを抜けます";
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
                return () =>
                {
                    count = state[0]; digest = newDigest; offer = info;
                    // 確認している間に受け取りが済んでいたら（songPath がある）、見つからなかった結果で消さない
                    if (newDigest != songFor || look && path != null) { songFor = newDigest; songPath = path; }
                    players = state.Skip(4).Select(line => line.Split('\t')).Where(p => p.Length == 4).ToArray();
                    members = state.Skip(4).Select(line => line.Split('\t')).Where(p => p.Length == 3 && p[0] == "M").ToArray();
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

    static void Label(string text, float y, float size = 30, float x = 540, float max = 840, Color? color = null)
    {
        float width = FontManager.Measure(text, size).X;
        FontManager.Draw(text, x, y, width > max ? size * max / width : size, color ?? Gui.TextColor);
    }

    static void Center(string text, float y, float size, Color? color = null) =>
        Gui.DrawCentered(text, new(310, y, 1300, size * 1.6f), size, color ?? Gui.TextColor);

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
        string me = PlayerName();
        Run(async () =>
        {
            await entering.Enter(create, code, Modes[mode], pass);
            // ルームの画面に名前を出す（前の版の中継サーバーは知らない操作なので、失敗しても入るのは続ける）
            try { await entering.SetName(me); } catch (Exception) { }
            return () =>
            {
                client = entering;
                Form(Page.Inside);
                count = ""; digest = ""; next = 0; members = []; showId = false;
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
        Center(text, 480, 34);
        Rectangle track = new(660, 570, 600, 12);
        SmoothShapes.Rectangle(track, 6, Gui.TrackColor);
        float x = (float)(Raylib.GetTime() * 520 % 760) - 160;   // 左から右へ流れる光
        float left = Math.Max(0, x), right = Math.Min(600, x + 160);
        if (right - left < 12) return;
        Rectangle light = new(track.X + left, track.Y, right - left, 12);
        Gui.Glow(light, 6, Gui.AccentColor, 0.8f);
        SmoothShapes.Rectangle(light, 6, Gui.AccentColor);
    }

    // 決まった曲（ジャンルの下に、選曲画面と同じ box.def で決まる板と曲名）
    void DrawSong()
    {
        string[] parts = (offer.Length == 4 ? offer[3] : "").Split('　', 2);
        string genre = parts.Length == 2 ? parts[0] : "", title = parts[^1];
        Rectangle area = new(310, 228, 1300, 110);
        float middle = area.Y + area.Height / 2f;
        SongCategory category = Box(genre);
        if (SongSelectScene.GenreBar(SongSelectScene.CategoryBarType(category), category.Color) is Texture2D bar)
        {
            Raylib.DrawTextureNPatch(bar, new NPatchInfo
            {
                Source = new(0, 0, bar.Width, bar.Height), Left = 40, Top = 40, Right = 40, Bottom = 40, Layout = NPatchLayout.NinePatch,
            }, new(area.X, area.Y - 1, area.Width + 6, area.Height + 9), System.Numerics.Vector2.Zero, 0f, Color.White);   // 絵の右と下の影のぶん（選曲画面と同じ）
            middle += 2;   // 板の絵は上のふちが少し太い
        }
        else
        {
            SmoothShapes.Rectangle(area, 18, category.Color);
            SmoothShapes.Border(area, 18, 2f, Gui.WithAlpha(Color.White, 0.35f));
        }
        Label(genre, 196, 24, 316, 1280, Gui.SakuraColor);
        // 曲名は、字の見えている部分を板のど真ん中に（フォントの余白で上下にずれないように）
        float size = 50 * Math.Min(1f, (area.Width - 80) / Math.Max(1f, MenuDraw.Measure(title, 50).X));
        Rectangle ink = FontManager.MeasureSkinMainInk(title, size);
        MenuDraw.OutlinedAt(title, area.X + (area.Width - ink.Width) / 2f - ink.X, middle - ink.Height / 2f - ink.Y, size, Color.White, Color.Black);
    }

    void DrawCard(int index, string name, int course, string state, Color stateColor, bool ok)
    {
        Rectangle area = new(310 + index % 2 * 660, 350 + index / 2 * 84, 640, 74);
        if (ok) Gui.Glow(area, 14, Gui.AccentColor, 0.35f);
        SmoothShapes.Rectangle(area, 14, Gui.BoxColor);
        SmoothShapes.Border(area, 14, ok ? 2.5f : 1.5f, ok ? Gui.AccentColor : Gui.BorderColor);
        Label(name, area.Y + 21, 30, area.X + 24, 290, course < 0 ? Gui.MutedTextColor : null);
        if (course >= 0)
        {
            Rectangle badge = new(area.X + 330, area.Y + 17, 140, 40);
            SmoothShapes.Rectangle(badge, 20, SongSelectScene.CourseColor((CourseType)course));
            Gui.DrawCentered(Chart.GetCourseName((CourseType)course), badge, 22, Color.White);
        }
        Gui.DrawCentered(state, new(area.X + 485, area.Y + 12, 145, 50), 26, stateColor);
    }

    // 曲が決まってから演奏が始まるまで：ロード → 難易度（SongSelectScene）→ 準備OK
    void DrawMatch()
    {
        DrawSong();
        if (matchState == "playing")
        {
            Center(matchMe ? "まもなく始まります！" : "演奏中です。終わるまで待ってください", 500, 40);
            return;
        }
        if (readyCourse < 0)
        {
            if (songPath == null && receiving == null && receiveFor == digest)
            {
                if (Gui.PrimaryButton(new(760, 520, 400, 72), "もう一度受け取る")) { receiveFor = ""; message = ""; }
            }
            else if (songPath == null || openDifficulty || needScan || SongList.IsScanning) Loading("曲を準備しています…");
            else if (Gui.PrimaryButton(new(660, 500, 600, 96), "ドンで難易度を選ぶ", 40)) openDifficulty = true;
            return;
        }

        int index = 0;
        foreach (var p in players.Take(8))
            DrawCard(index++, p[0], int.TryParse(p[1], out int c) ? c : 0, p[2] == "1" ? "準備OK！" : "準備中",
                p[2] == "1" ? UiTheme.P.Success : Gui.SubTextColor, p[2] == "1");
        // まだ曲の準備・難易度選びの途中の人
        int choosing = Math.Max(0, (int.TryParse(count, out int people) ? people : 0) - players.Count(p => p[3] == "0"));
        for (int i = 0; i < choosing && index < 8; i++) DrawCard(index++, "曲・難易度を選んでいます…", -1, "", Gui.SubTextColor, false);

        Rectangle prompt = new(560, 760, 800, 76);
        if (readyOk) Gui.DrawCentered("準備OK！　ほかの人を待っています", prompt, 34, Gui.TextColor);
        else
        {
            Gui.Glow(prompt, 14, Gui.AccentColor, 0.55f + 0.45f * MathF.Sin((float)Raylib.GetTime() * 4f));
            if (Gui.PrimaryButton(prompt, "ドンで準備OK！", 38)) SetOk(true);
        }
        if (Gui.Button(new(590, 895, 260, 60), "難易度を変える")) { Reselect(); return; }
        // 受け取れない人などがいても始められるように（ホストだけ）
        if (client!.Host && readyOk && (choosing > 0 || players.Any(p => p[2] != "1"))
            && Gui.Button(new(870, 895, 260, 60), "待たずに始める"))
        {
            string id = matchId;
            Run(async () => { await client.Go(id); return () => next = 0; });
        }
        // AUTO を入れる（ホストだけ）。難易度はホストと同じ
        if (client.Host && !readyOk && players.Length + choosing < 8)
        {
            Label("AUTO を入れる", 702, 24, 560, 190, Gui.SubTextColor);
            for (int i = 0; i < BotLevels.Length; i++)
            {
                BotLevel level = BotLevels[i];
                if (!Gui.Button(new(760 + i * 152, 692, 142, 48), BotSkill.Name(level)) || songPath == null) continue;
                string id = matchId, path = songPath;
                int course = readyCourse, number = (botsFor == id ? bots?.Count ?? 0 : 0) + 1;
                string name = number == 1 ? $"AUTO（{BotSkill.Name(level)}）" : $"AUTO{number}（{BotSkill.Name(level)}）";
                Run(async () =>
                {
                    var chart = TjaParser.Load(path);
                    var target = chart.Courses.First(c => (int)c.Type == course);
                    var random = new Random();
                    var plan = MatchBot.Plan(target, level, BotSkill.Pick(level, random), random);
                    string key = await client.AddBot(id, course, name);
                    return () => { Bots(id).Add(key, plan); next = 0; message = ""; };
                });
            }
        }
    }

    // 曲が決まっていないとき：人数・曲を選ぶ・ルームID
    void DrawLobby()
    {
        int people = int.TryParse(count, out int n) ? n : 0;
        for (int i = 0; i < 8; i++)
        {
            System.Numerics.Vector2 at = new(960 + (i - 3.5f) * 84, 280);
            if (i < people) { Gui.GlowCircle(at, 28, Gui.AccentColor, 0.5f); SmoothShapes.Circle(at, 28, Gui.AccentColor); }
            else { SmoothShapes.Circle(at, 28, Gui.BoxColor); SmoothShapes.Ring(at, 26, 28, Gui.BorderColor); }
        }
        bool again = matchState == "finished";
        Center(client!.Host ? again ? "おつかれさま！　次の曲を選ぼう" : "曲を選ぶと、みんなの準備が始まります"
            : again ? "おつかれさま！　ホストが次の曲を選んでいます" : "ホストが曲を選ぶのを待っています", 370, 38);
        if (client.Host)
        {
            Center("持っていない人には自動で配ります。配布許可のある曲だけを使ってください", 440, 24, Gui.SubTextColor);
            if (Gui.PrimaryButton(new(660, 510, 600, 96), "曲を選ぶ", 40)) { Open = false; return; }
            // 配布中の曲で、もう一度準備を始める
            if (again && Gui.Button(new(660, 630, 600, 64), "同じ曲でもう一度", 30))
                Run(async () =>
                {
                    await client.StartMatch(digest);
                    return () => { next = 0; message = ""; };
                });
        }
        Rectangle invite = new(660, 718, 600, 64);
        if (client.Mode != "invite" && Gui.Button(invite, "ルームIDをコピー（友達に送る）"))
        { Raylib.SetClipboardText(connector!.Share(client.Id)); message = "IDをコピーしました"; }
        if (client.Host && client.Mode == "invite" && Gui.Button(invite, "使い切り招待コードを発行・コピー"))
            Run(async () =>
            {
                string code = connector!.Share(await client.Invite());
                return () => { Raylib.SetClipboardText(code); message = "コピー完了。再発行すると前のコードは無効です"; };
            });
    }

    // ===== ルームの画面（12/22 たけらい「参考にしてちょっと作り始めてみて」） =====
    //   上：ルーム名・遊び方の札・ルーム ID を表示／コピー
    //   左：プレイヤーの 8 マス（名前・ホスト）、その下にお知らせ
    //   右：選曲担当（今はホスト）の「曲を選ぶ」、その下に解散・退出
    void DrawRoom()
    {
        RoomClient room = client!;
        // 上の帯
        Raylib.DrawRectangleRec(new(0, 0, 1920, 118), new Color(0, 0, 0, 110));
        SmoothShapes.Rectangle(new(0, 116, 1920, 3), 1.5f, Gui.AccentColor);
        MenuDraw.TextFit(room.Name, 64, 28, 1100, 62, Gui.TextColor);
        string tag = Labels[Math.Max(0, Array.IndexOf(Modes, room.Mode))];
        Rectangle tagArea = new(1200, 50, FontManager.Measure(tag, 22).X + 28, 36);
        SmoothShapes.Rectangle(tagArea, 18, Gui.AccentColor);
        Gui.DrawCentered(tag, tagArea, 22, Gui.OnAccentColor);
        if (room.Mode != "invite")
        {
            if (Gui.Button(new(1384, 42, 230, 52), showId ? "ルーム ID を隠す" : "ルーム ID を表示", 24)) showId = !showId;
            if (Gui.Button(new(1626, 42, 230, 52), "ID をコピー", 24))
            { Raylib.SetClipboardText(connector!.Share(room.Id)); message = "ルーム ID をコピーしました"; }
            if (showId) MenuDraw.TextFit(connector!.Share(room.Id), 1200, 96, 656, 18, Gui.SubTextColor);
        }
        else if (room.Host && Gui.Button(new(1384, 42, 472, 52), "使い切り招待コードを発行・コピー", 24))
            Run(async () =>
            {
                string code = connector!.Share(await room.Invite());
                return () => { Raylib.SetClipboardText(code); message = "コピー完了。再発行すると前のコードは無効です"; };
            });

        // 左：プレイヤー
        Rectangle left = new(50, 140, 1250, 620);
        Panel(left);
        int people = int.TryParse(count, out int n) ? n : members.Length;
        MenuDraw.Text($"プレイヤー　{people}/8", 80, 160, 38, Gui.TextColor);
        for (int i = 0; i < 8; i++)
        {
            Rectangle slot = new(78 + i % 2 * 605, 212 + i / 2 * 112, 590, 100);
            if (i < people) DrawMember(slot, i < members.Length ? members[i] : null);
            else
            {
                SmoothShapes.Rectangle(slot, 14, new Color(0, 0, 0, 60));
                SmoothShapes.Border(slot, 14, 1.5f, Gui.BorderColor);
                Gui.DrawCentered("空き", slot, 28, Gui.MutedTextColor);
            }
        }

        // 左下：お知らせ（あとでチャットにする）
        Rectangle note = new(50, 780, 1250, 260);
        Panel(note);
        if (message.Length > 0) MenuDraw.TextFit(message, 80, 806, 1190, 28, Gui.SakuraColor);
        bool again = matchState == "finished";
        MenuDraw.TextFit(again ? "おつかれさま！　次の曲を待っています" : "曲が決まると、持っていない人にも配られます。全員受け取ったら、各自で難易度を選びます。",
            80, note.Y + note.Height - 56, 1190, 24, Gui.SubTextColor);

        // 右：選曲担当
        Rectangle right = new(1330, 140, 540, 750);
        Panel(right);
        float x = right.X + 26, w = right.Width - 52;
        MenuDraw.TextFit(room.Host ? "あなたが選曲担当です" : "ホストが曲を選びます", x, 164, w, 40, room.Host ? Gui.AccentColor : Gui.TextColor);
        MenuDraw.TextFit("遊び方", x, 228, w, 26, Gui.SubTextColor);
        Rectangle playStyle = new(x, 266, w, 52);
        SmoothShapes.Rectangle(playStyle, 10, Gui.BoxColor);
        MenuDraw.TextFit("ふつう（各自で叩く）", x + 16, 278, w - 32, 26, Gui.TextColor);
        MenuDraw.TextFit("ローテプレイなどは、このあと追加します", x, 330, w, 20, Gui.MutedTextColor);
        if (room.Host)
        {
            if (Gui.PrimaryButton(new(x, 380, w, 90), "曲を選ぶ", 34)) { Open = false; return; }
            // 配布中の曲で、もう一度準備を始める
            if (again && Gui.Button(new(x, 486, w, 58), "同じ曲でもう一度", 26))
                Run(async () =>
                {
                    await room.StartMatch(digest);
                    return () => { next = 0; message = ""; };
                });
            MenuDraw.TextFit("配布許可のある曲だけを使ってください", x, 840, w, 20, Gui.MutedTextColor);
        }
        else Gui.DrawCentered(again ? "おつかれさま！　ホストが次の曲を選んでいます" : "ホストが曲を選ぶのを待っています",
            new(x, 400, w, 60), 26, Gui.SubTextColor);

        // 右下：解散・退出
        Panel(new(1330, 905, 540, 135));
        if (Gui.Button(new(1356, 945, 488, 56), room.Host ? "ルームを解散" : "ルームから出る", 28))
            Run(async () =>
            {
                bots?.Stop();
                await room.Leave();
                return () =>
                {
                    connector!.Closed(room);
                    Outside();
                    if (connector.CanList) Refresh();
                };
            });
    }

    // プレイヤーの 1 マス（名前・ホスト・自分）。名前を送っていない人（前の版）は「参加中」
    static void DrawMember(Rectangle slot, string[]? member)
    {
        bool me = member?[2].Contains('Y') == true, host = member?[2].Contains('H') == true;
        SmoothShapes.Rectangle(slot, 14, new Color(0, 0, 0, 150));
        SmoothShapes.Border(slot, 14, me ? 3f : 1.5f, me ? Gui.AccentColor : Gui.BorderColor);
        string name = member is { } m && m[1].Length > 0 ? m[1] : "参加中";
        MenuDraw.TextFit(name, slot.X + 28, slot.Y + 30, 360, 36, Gui.TextColor);
        if (host)
        {
            Rectangle badge = new(slot.X + slot.Width - 120, slot.Y + 32, 96, 36);
            SmoothShapes.Rectangle(badge, 18, Gui.AccentColor);
            Gui.DrawCentered("ホスト", badge, 22, Gui.OnAccentColor);
        }
    }

    static void Panel(Rectangle area)
    {
        UiTheme.FillPanel(area, 24, 0.8f);
        SmoothShapes.Border(area, 24, 1.5f, Gui.BorderColor);
    }

    void DrawInside()
    {
        // 曲が決まる前は、新しいルームの画面（12/22 TaikøNauts のオンラインを参考に）
        if (matchState is not ("gathering" or "playing") && !Busy) { DrawRoom(); return; }
        Panel(new(260, 80, 1400, 910));
        MenuDraw.TextFit(client!.Name, 310, 116, 900, 50, Gui.TextColor);
        string people = $"{Labels[Array.IndexOf(Modes, client.Mode)]}　{count} / 8人";
        FontManager.Draw(people, 1610 - FontManager.Measure(people, 30).X, 128, 30, Gui.SakuraColor);
        SmoothShapes.Rectangle(new(310, 186, 1300, 3), 1.5f, Gui.AccentColor);
        Center(message, 842, 24, Gui.SakuraColor);
        // 曲を配っている間など。準備の画面では、押した操作を裏で送るだけなので出さない
        if (Busy && matchState != "gathering") { Loading("通信中…"); return; }
        if (matchState is "gathering" or "playing") DrawMatch(); else DrawLobby();
        // 準備OKのまま選曲に行くと、選んでいる間に始まってしまうので、取り消すまで出さない
        if (client.Host && matchState == "gathering" && !readyOk && Gui.Button(new(310, 895, 260, 60), "曲を変える"))
        {
            Open = false;
            return;
        }
        if (Gui.Button(new(1370, 895, 240, 60), client.Host ? "解散" : "退出"))
            Run(async () =>
            {
                var room = client;
                bots?.Stop();
                await room.Leave();
                return () =>
                {
                    connector!.Closed(room);
                    Outside();
                    if (connector.CanList) Refresh();
                };
            });
    }

    public void Draw()
    {
        Gui.ResetClip();
        Rectangle screen = new(0, 0, 1920, 1080);
        // スキンのキャラ設定の背景を少し暗くして使う。スキンに無ければ設定などと同じ背景
        if (MenuSkin.Whole("Image/10.PlayerCustomize/Background.png", screen, Color.White)) Raylib.DrawRectangleRec(screen, new Color(0, 0, 0, 60));
        else UiTheme.FillBackground(screen);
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
