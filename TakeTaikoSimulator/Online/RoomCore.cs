using System.Security.Cryptography;
using System.Text;

namespace TakeTaikoSimulator.Online;

// ルームの処理の本体（12/16 B：HTTP から切り離した）
//   今は tools/duel-server（中継サーバー）がこれを使う。EOS を使うときは、ホストの PC の中でこれを動かして、
//   ほかの人の要求を P2P で受けて答える（docs: tools/eos/ROOMS-ON-EOS.md）。どちらも同じ答えになる。
//   1つのインスタンスの中は lock で守るので、どのスレッドから呼んでもよい。
//
// 要求は (op, arg, key, value) の4つの文字列。答えは状態コード（HTTP と同じ番号）と中身のバイト列。
//   list / create / join / invite / status / download / leave：ルームと曲の配布（12/16 以前と同じ）
//   match / ready / go / report / drop：みんなで演奏（12/16 A）
//   loaded：読み込みが終わった（12/23）。全員そろったら、読み込み画面の幕を開ける時刻（＝演奏の時計が動き出す時刻）を決める
//   cancel：準備をやめて、曲を選ぶ前に戻す（選曲担当かホスト。12/22）
//   ok：準備OK・取り消し（12/17）。ルームの全員が準備OKになったら、go がなくても始まる
//   plate：ルームの画面に出すネームプレート（12/22）／ chat：チャット（12/22）
//   pick / rotate：選曲担当を決める・1曲ごとに交代（どちらもホストだけ。12/22）。曲の配布と match は選曲担当だけ
//   auto / unauto：ルームの席に AUTO を入れる・外す（どちらもホストだけ。12/22）。曲が終わっても残る
//   style：遊び方（仲良く演奏・バトンタッチ・段位道場の3つ）を決める（選曲担当かホスト）／ baton：バトンタッチの、叩いた音符を集めて配る（12/22）
//   bot / botreport：席の AUTO を演奏に参加させる・その成績を送る（12/17。AUTO の演奏はホストの PC が計算して送る）
internal sealed class RoomCore
{
    public const int SongLimit = 34 * 1024 * 1024;
    public const long TotalSongLimit = 128L * 1024 * 1024;
    public const int MaxRooms = 64, MaxMembers = 8;
    const long MemberTimeoutMs = 90000;
    // 演奏中に報告が来なくなったら切断あつかいにする時間（1対1対戦のサーバーと同じ8秒）
    const long PlayerTimeoutMs = 8000;
    // 12/23 たけらい「ロード中にその処理してできたら幕開けていつも通り始める」：
    //   前はスタートから6秒後に決め打ちで、読み込みが早いと演奏画面で止まって待っていた。
    //   今は全員の loaded がそろってから、少し先（全員に時刻が届くまでの余裕）を開始にする
    //   余裕は、いちばん遅い人の通信の往復の時間で決める（12/24）。速い人だけなら 0.8秒、遅い人がいれば最大3秒
    const long OpenMarginMs = 800, OpenMarginMaxMs = 3000;
    // 開始の時刻は、ほかの人が聞きに来たとき（0.1秒ごと）に届く。聞く間隔と、往復の時間のゆれを見こむ
    internal static long OpenMargin(long roundTripMs) => Math.Clamp(roundTripMs * 2 + 300, OpenMarginMs, OpenMarginMaxMs);
    // 読み込みが終わらない人がいても、スタートからこれだけたったら始める
    const long LoadLimitMs = 20000;
    // チャット：残しておく数と、1つの長さの上限（文字）
    const int ChatKeep = 40;
    public const int ChatLimit = 60;

    readonly Dictionary<string, Room> rooms = new();
    readonly Func<long> clock;

    public RoomCore(Func<long>? clock = null) => this.clock = clock ?? (() => Environment.TickCount64);

    public readonly record struct Reply(int Status, byte[] Body)
    {
        public static Reply Text(string text) => new(200, Encoding.UTF8.GetBytes(text));
        public static Reply Bytes(byte[] data) => new(200, data);
        public static readonly Reply Ok = new(200, []), BadRequest = new(400, []), Unauthorized = new(401, []),
            Forbidden = new(403, []), NotFound = new(404, []), Conflict = new(409, []);
    }

    static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    sealed class Room(string name, string mode, string password, int max)
    {
        public readonly int Max = max;   // 入れる人数（2〜8。12/22）
        public readonly string Host = Token(), Id = Token(), Name = name, Mode = mode, Password = password;
        public readonly Dictionary<string, long> Members = new();
        // ルームの画面に出すネームプレート（12/22。「名前〈タブ〉称号〈タブ〉段位〈タブ〉金か〈タブ〉プレートの番号〈タブ〉段位の飾り」）と、入った順の番号
        public readonly Dictionary<string, string> Plates = new();
        public readonly Dictionary<string, int> Order = new();
        // チャット（新しい ChatKeep 個だけ残す。Key が空なら「入りました」などのお知らせ）
        public readonly List<(int No, string Key, string Name, string Text)> Chat = new();
        // 席に入れた AUTO（番号は -1、-2…で、外しても使い回さない。Level は BotLevel の番号）
        public readonly List<(int No, int Level, string Name)> Autos = new();
        int lastMember, lastChat, lastAuto;

        public int AddAuto(int level, string name)
        {
            Autos.Add((--lastAuto, level, name));
            Say("", "", name + " を追加しました");
            return lastAuto;
        }

        public void DropAuto(int index, string how)
        {
            var auto = Autos[index];
            Autos.RemoveAt(index);
            if (Match is { State: "gathering" } m) m.Players.Remove(BotPrefix + auto.No);
            Say("", "", auto.Name + how);
        }

        public void Enter(string token, long now)
        {
            Members.Add(token, now);
            Order[token] = ++lastMember;
            if (Picker.Length == 0) Picker = token;
        }

        public string NameOf(string token) => Plates.TryGetValue(token, out string? plate) ? PlateName(plate) : "参加者";

        public void SetPicker(string token, string how)
        {
            Picker = token;
            Say("", "", $"{how}{NameOf(token)} が選曲担当になりました");
        }

        // 入った順で、今の選曲担当の次の人（最後まで行ったら最初の人）
        public void NextPicker()
        {
            int now = Order.GetValueOrDefault(Picker);
            string next = Members.Keys.OrderBy(k => Order[k] <= now).ThenBy(k => Order[k]).First();
            if (next != Picker) SetPicker(next, "交代：");
        }

        public void Forget(string token)
        {
            Members.Remove(token);
            Order.Remove(token);
            if (Plates.Remove(token, out string? plate)) Say("", "", PlateName(plate) + " が退出しました");
            // 選曲担当が抜けたら、ホストに戻す
            if (token == Picker && token != Host) SetPicker(Host, "");
        }

        public void Say(string token, string name, string text)
        {
            Chat.Add((++lastChat, token, name, text));
            if (Chat.Count > ChatKeep) Chat.RemoveAt(0);
        }
        public string Invite = "";
        // 選曲担当（はじめはホスト）と、1曲ごとに交代するか
        public string Picker = "";
        public bool Rotate;
        // 遊び方：「band か baton〈空白〉何小節ごとに交代するか（1〜64）〈空白〉順番（0 入った順・1 ランダム・2 完全ランダム）〈空白〉次の人を隠すか」（12/22）
        public string Style = "band 8 1 0";
        //   段位道場（12/24）は「danbaton・danshare・danown〈空白〉上の3つ〈空白〉必要な数の倍率（％）〈空白〉許される数の倍率（％）」
        public bool Baton => Style.StartsWith("baton") || Style.StartsWith("danbaton");
        public bool Dan => Style.StartsWith("dan");
        // 配布中のものが、段位（課題曲ぜんぶ）か
        public bool SongDan;
        public byte[]? Song;
        public string Digest = "", Info = "";
        public Match? Match;
        // 準備中・演奏中か（この間は、AUTO は席をゆずらない）
        public bool Busy => Match?.State is "gathering" or "playing";
        // 一覧の1行：ID 人数 入れる人数 ようす（0 曲を選んでいる・1 準備中・2 演奏中） ルーム名
        //   人数は、入れるかどうかの目安なので、席をゆずれる AUTO は数えない
        // 一覧の1行。様子は 0 曲を選んでいる・1 準備中・2 演奏中（バトンタッチの部屋は ＋3、段位道場の部屋は ＋6）
        public string Summary => $"{Id} {(Busy ? Seats(this) : Members.Count)} {Max} {Match?.State switch { "gathering" => 1, "playing" => 2, _ => 0 } + (Dan ? 6 : Baton ? 3 : 0)} {Name}";
        public string Session(string key) => $"{Id}\n{key}\n{Name}\n{Mode}";
    }

    sealed class Match(string digest)
    {
        public readonly string Id = Token(), Digest = digest;
        public string State = "gathering";   // gathering（難易度を選んで待つ）→ playing → finished
        public long Start = long.MaxValue, Began;   // Start：全員の読み込みが終わるまでは MaxValue
        // report・botreport の答えの状態。loading：演奏は決まったが、まだ読み込みを待っている
        public string Phase => State == "playing" && Start == long.MaxValue ? "loading" : State;
        public long StartIn(long now) => Start == long.MaxValue ? -1 : Start - now;
        public bool Rotated;   // 終わったあとの選曲担当の交代が済んだか
        public readonly Dictionary<string, Player> Players = new();

        // ===== バトンタッチ（12/22） =====
        public bool Baton, Dan;   // Dan：段位道場（難易度は段位で決まっている。AUTO は入れない）
        public int Bars, OrderKind, Course = -1;          // Course：選曲担当が決めた難易度（全員同じ）
        public int[] Order = [];               // 叩く順番（Player.No）
        public readonly List<int> Hits = new();            // 集めた判定（届いた順）
        public readonly HashSet<int> Judged = new();       // もう判定がある音符
        public readonly Dictionary<int, int> Rolls = new(); // 連打・風船の音符 → 叩いた回数
        public readonly List<(int No, long Ms)> Drops = new();
    }

    sealed class Player(string name, int course, long now)
    {
        public readonly string Name = name;
        public int Course = course;
        public int Received;   // バトンタッチ：この人から届いた判定の数
        public long RoundTrip;   // 通信の往復の時間（loaded で届く）
        public long Seen = now, OpenAt = long.MaxValue;   // OpenAt：幕を開けられる時刻（読み込みが終わるまでは MaxValue）
        public string Stats = "0 0 0 0 0 0", Detail = MatchDetail.Empty.ToString();
        public int No;         // ルームに入った順の番号（抜けても変わらない）。AUTO は席の番号（-1、-2…）
        public bool Done, Dropped, Ok;
    }

    const string BotPrefix = "bot";

    // 使っている席の数（AUTO も1席）
    static int Seats(Room room) => room.Members.Count + room.Autos.Count;

    static void Begin(Match match, long now)
    {
        match.State = "playing";
        match.Began = now;
        match.Order = match.Players.Values.Select(p => p.No).OrderBy(no => no < 0).ThenBy(Math.Abs).ToArray();
        // 完全ランダム：同じ人が続くこともある。長い列を先に決めておいて、最後まで行ったら最初から
        if (match.OrderKind == 1) RandomNumberGenerator.Shuffle<int>(match.Order);
        if (match.OrderKind == 2) match.Order = RandomNumberGenerator.GetItems<int>(match.Order, 240);
        foreach (var player in match.Players.Values) player.Seen = now;
    }

    // ルームの全員が準備OKなら始める。抜けた人は参加者から外す
    static void StartIfReady(Room room, long now)
    {
        if (room.Match is not { State: "gathering" } match || match.Digest != room.Digest) return;
        foreach (string key in match.Players.Keys)
            if (!key.StartsWith(BotPrefix) && !room.Members.ContainsKey(key)) match.Players.Remove(key);
        if (room.Members.Keys.All(k => match.Players.TryGetValue(k, out var p) && p.Ok)) Begin(match, now);
    }

    void Expire(long now)
    {
        foreach (var (id, room) in rooms)
        {
            foreach (var (token, seen) in room.Members)
                if (now - seen > MemberTimeoutMs) room.Forget(token);
            if (!room.Members.ContainsKey(room.Host)) rooms.Remove(id);
            else if (room.Match is { } match)
            {
                UpdateMatch(match, now);
                if (match.State == "finished" && !match.Rotated)
                {
                    match.Rotated = true;
                    if (room.Rotate) room.NextPicker();
                }
            }
        }
    }

    // 演奏中に報告が来なくなった人を切断にする。全員が終わったら finished
    static void UpdateMatch(Match match, long now)
    {
        if (match.State != "playing") return;
        foreach (var player in match.Players.Values)
            if (!player.Done && (match.Start == long.MaxValue || now >= match.Start) && now - player.Seen > PlayerTimeoutMs)
                player.Done = player.Dropped = true;
        // 人が全員、途中でやめたか切断なら、AUTO の演奏は待たない
        if (match.Players.Values.All(p => p.Done)
            || match.Players.All(p => p.Key.StartsWith(BotPrefix) || p.Value.Dropped)) match.State = "finished";
        else if (match.Start == long.MaxValue)
        {
            // 読み込み待ち：抜けた人と AUTO は待たない
            var humans = match.Players.Where(p => !p.Key.StartsWith(BotPrefix) && !p.Value.Done).Select(p => p.Value).ToArray();
            long margin = OpenMargin(humans.Max(p => p.RoundTrip));
            if (humans.All(p => p.OpenAt != long.MaxValue)) match.Start = Math.Max(now + margin, humans.Max(p => p.OpenAt));
            else if (now - match.Began > LoadLimitMs) match.Start = now + margin;
        }
    }

    public Reply Handle(string op, string arg, string key, string value)
    {
        lock (rooms)
        {
            long now = clock();
            Expire(now);
            return HandleLocked(op, arg, key, value, now);
        }
    }

    Reply HandleLocked(string op, string arg, string key, string value, long now)
    {
        if (op == "list")
            return Reply.Text(string.Join("\n", rooms.Values.Where(r => r.Mode == "public").Select(r => r.Summary)));
        if (op == "create")
        {
            // key：「入れる人の決め方 人数」（人数が無ければ8）
            var kind = key.Split(' ', 2);
            int max = MaxMembers;
            if (rooms.Count >= MaxRooms || arg.Trim().Length is < 1 or > 24 || arg.Any(char.IsControl)
                || kind[0] is not ("public" or "password" or "invite")
                || kind.Length == 2 && (!int.TryParse(kind[1], out max) || max is < 2 or > MaxMembers)
                || (kind[0] == "password" && value.Length != 64)) return Reply.BadRequest;
            var created = new Room(arg.Trim(), kind[0], value, max);
            created.Enter(created.Host, now);
            rooms.Add(created.Id, created);
            return Reply.Text(created.Session(created.Host));
        }
        if (!rooms.TryGetValue(arg, out var room)) return Reply.NotFound;
        if (op == "join")
        {
            // AUTO で満員なら、最後に入れた AUTO が席をゆずる（12/22 たけらい「A」。準備中・演奏中は抜けない）
            bool full = Seats(room) >= room.Max;
            if (full && (room.Autos.Count == 0 || room.Busy)) return Reply.Conflict;
            if (room.Mode == "invite")
            {
                if (room.Invite.Length == 0 || !Same(room.Invite, value)) return Reply.Unauthorized;
                room.Invite = "";
            }
            if (room.Mode == "password" && !Same(room.Password, value)) return Reply.Unauthorized;
            if (full) room.DropAuto(room.Autos.Count - 1, " が退出し、参加者と交代しました");
            string token = Token();
            room.Enter(token, now);
            return Reply.Text(room.Session(token));
        }
        if (!room.Members.ContainsKey(key)) return Reply.Unauthorized;
        room.Members[key] = now;
        bool host = key == room.Host;
        switch (op)
        {
            case "invite" when host && room.Mode == "invite":
                room.Invite = Token();
                return Reply.Text(room.Id + "." + room.Invite);
            case "status":
                StartIfReady(room, now);   // 準備中の人が抜けて、残りの全員が準備OKのときもここで始まる
                return Reply.Text($"{Seats(room)}\n{room.Digest}\n{room.Info}\n{MatchLine(room, key)}{PlayerLines(room)}{MemberLines(room, key)}{AutoLines(room)}{ChatLines(room, key, value)}\nS\t{room.Style}\nR\t{(room.Rotate ? 1 : 0)}\t{room.Max}");
            case "plate":
            {
                var parts = value.Split('\t');
                if (parts.Length != 6 || parts.Any(p => p.Length > 64 || p.Any(char.IsControl)) || parts[0].Trim().Length == 0
                    || parts[3] is not ("0" or "1") || parts[5] is not ("0" or "1" or "2")) return Reply.BadRequest;
                if (!room.Plates.ContainsKey(key)) room.Say("", "", parts[0] + " が参加しました");
                room.Plates[key] = value;
                return Reply.Ok;
            }
            case "chat":
            {
                string text = value.Trim();
                if (text.Length is < 1 or > ChatLimit || text.Any(char.IsControl)
                    || !room.Plates.TryGetValue(key, out string? plate)) return Reply.BadRequest;
                room.Say(key, PlateName(plate), text);
                return Reply.Ok;
            }
            case "download" when room.Song != null && value == room.Digest:
                return Reply.Bytes(room.Song);
            case "leave":
                room.Forget(key);
                if (room.Match?.Players.TryGetValue(key, out var leaving) == true && !leaving.Done)
                    leaving.Done = leaving.Dropped = true;
                if (host) rooms.Remove(arg);
                return Reply.Ok;
            case "pick" when host:
            {
                // 番号の人を選曲担当に。0 ならルームの全員からランダム。自分の番号なら取り戻す
                if (!int.TryParse(value, out int no)) return Reply.BadRequest;
                string? chosen = no == 0 ? room.Members.Keys.ElementAt(RandomNumberGenerator.GetInt32(room.Members.Count))
                    : room.Members.Keys.FirstOrDefault(k => room.Order[k] == no);
                if (chosen == null) return Reply.BadRequest;
                if (no == 0 || chosen != room.Picker) room.SetPicker(chosen, no == 0 ? "ランダム：" : "");
                return Reply.Ok;
            }
            case "rotate" when host:
                if (value is not ("0" or "1")) return Reply.BadRequest;
                room.Rotate = value == "1";
                return Reply.Ok;
            case "style" when host || key == room.Picker:
            {
                var parts = value.Split(' ');
                bool dan = parts[0] is "danbaton" or "danshare" or "danown";
                if (parts.Length != (dan ? 6 : 4) || !dan && parts[0] is not ("band" or "baton") || !int.TryParse(parts[1], out int bars) || bars is < 1 or > 64
                    || parts[2] is not ("0" or "1" or "2") || parts[3] is not ("0" or "1")
                    || dan && parts.Skip(4).Any(p => !int.TryParse(p, out int rate) || rate is < 10 or > 1000))
                    return Reply.BadRequest;
                if (room.Busy) return Reply.Conflict;
                room.Style = value;
                return Reply.Ok;
            }
            case "baton":
                return Baton(room, key, host, value, now);
            case "match" when key != room.Picker:
                return Reply.Forbidden;
            case "match":
                // 配布中の曲で、みんなで演奏する準備を始める（前の演奏の結果は消える）
                if (room.Song == null || value != room.Digest || room.SongDan != room.Dan) return Reply.BadRequest;
                if (room.Match is { State: "playing" }) return Reply.Conflict;
                var style = room.Style.Split(' ');
                room.Match = new Match(room.Digest) { Baton = room.Baton, Dan = room.Dan, Bars = int.Parse(style[1]), OrderKind = int.Parse(style[2]) };
                return Reply.Text(room.Match.Id);
            case "cancel" when host || key == room.Picker:
                if (room.Match is { State: "gathering" } preparing && preparing.Id == value)
                {
                    room.Match = null;
                    room.Say("", "", "準備を取り消しました");
                }
                return Reply.Ok;
            case "ready":
                return Ready(room, key, value, now);
            case "ok":
            {
                var parts = value.Split(' ');
                if (parts.Length != 2 || parts[1] is not ("0" or "1") || room.Match is not { State: "gathering" } waiting
                    || waiting.Id != parts[0] || !waiting.Players.TryGetValue(key, out var me)) return Reply.BadRequest;
                me.Ok = parts[1] == "1";
                StartIfReady(room, now);
                return Reply.Ok;
            }
            case "auto" when host:
            {
                // 「上手さの番号（0〜3）〈タブ〉名前」。答えは AUTO の番号
                var parts = value.Split('\t');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int level) || level is < 0 or > 3
                    || parts[1].Trim().Length is < 1 or > 16 || parts[1].Any(char.IsControl)) return Reply.BadRequest;
                if (Seats(room) >= room.Max || room.Match is { State: "playing" }) return Reply.Conflict;
                return Reply.Text(room.AddAuto(level, parts[1].Trim()).ToString());
            }
            case "unauto" when host:
            {
                if (!int.TryParse(value, out int no)) return Reply.BadRequest;
                if (room.Match is { State: "playing" }) return Reply.Conflict;
                int index = room.Autos.FindIndex(a => a.No == no);
                if (index >= 0) room.DropAuto(index, " を外しました");
                return Reply.Ok;
            }
            case "bot" when host:
                return AddBot(room, value, now);
            case "botreport" when host:
                return BotReport(room, value, now);
            case "go" when host:
                if (room.Match is not { State: "gathering" } match || match.Id != value || match.Players.Count == 0)
                    return Reply.BadRequest;
                Begin(match, now);
                return Reply.Ok;
            case "loaded":
            {
                // 「ID 幕を開けられるまでの残り（ミリ秒） 通信の往復の時間（ミリ秒）」
                var parts = value.Split(' ');
                if (parts.Length != 3 || !int.TryParse(parts[1], out int ms) || ms is < 0 or > 10000
                    || !int.TryParse(parts[2], out int trip) || trip < 0) return Reply.BadRequest;
                if (room.Match is not { State: not "gathering" } loading || loading.Id != parts[0]
                    || !loading.Players.TryGetValue(key, out var loader)) return Reply.NotFound;
                loader.Seen = now;
                loader.OpenAt = now + ms;
                loader.RoundTrip = trip;
                UpdateMatch(loading, now);
                return Reply.Ok;
            }
            case "report":
                return Report(room, key, value, now);
            case "drop":
                if (room.Match is { } dropping && dropping.Id == value
                    && dropping.Players.TryGetValue(key, out var quitter) && !quitter.Done)
                {
                    quitter.Done = quitter.Dropped = true;
                    UpdateMatch(dropping, now);
                }
                return Reply.Ok;
            default:
                return Reply.BadRequest;
        }
    }

    // status の4行目：みんなで演奏の様子「ID 状態 参加人数 自分が参加しているか」。無ければ空
    static string MatchLine(Room room, string key) => room.Match is { } m
        ? $"{m.Id} {m.State} {m.Players.Count} {(m.Players.ContainsKey(key) ? 1 : 0)}"
        : "";

    // status の5行目から：参加した人「名前〈タブ〉難易度〈タブ〉準備OKか〈タブ〉AUTO か」
    static string PlayerLines(Room room) => room.Match is { State: "gathering" } m
        ? string.Concat(m.Players.Select(p => $"\n{p.Value.Name}\t{p.Value.Course}\t{(p.Value.Ok ? 1 : 0)}\t{(p.Key.StartsWith(BotPrefix) ? 1 : 0)}"))
        : "";

    static string PlateName(string plate) => plate.Split('\t', 2)[0];

    // ルームにいる人（入った順。12/22）：「M〈タブ〉番号〈タブ〉印（H＝ホスト・P＝選曲担当・Y＝自分）〈タブ〉選んだ難易度（まだなら -1）〈タブ〉準備OKか〈タブ〉ネームプレートの6つ」
    //   区切りは10こ。参加者の行（3こ）・チャットの行（4こ）・1曲ごとに交代するかの行「R〈タブ〉0か1」（1こ）とは数でも見分けられる
    static string MemberLines(Room room, string key) => string.Concat(room.Members.Keys.OrderBy(k => room.Order[k]).Select(k =>
    {
        Player? player = null;
        if (room.Match is { State: "gathering" } m) m.Players.TryGetValue(k, out player);
        string plate = room.Plates.TryGetValue(k, out string? p) ? p : "\t\t\t0\t\t0";
        return $"\nM\t{room.Order[k]}\t{(k == room.Host ? "H" : "")}{(k == room.Picker ? "P" : "")}{(k == key ? "Y" : "")}\t{player?.Course ?? -1}\t{(player?.Ok == true ? 1 : 0)}\t{plate}";
    }));

    // 席の AUTO（12/22）：「A〈タブ〉番号 上手さ 難易度（まだ参加していなければ -1）〈タブ〉名前」（区切りは2こ。R の行とは頭の字で見分ける）
    static string AutoLines(Room room) => string.Concat(room.Autos.Select(a =>
    {
        Player? player = null;
        if (room.Match is { State: "gathering" } m) m.Players.TryGetValue(BotPrefix + a.No, out player);
        return $"\nA\t{a.No} {a.Level} {player?.Course ?? -1}\t{a.Name}";
    }));

    // チャット（まだ受け取っていないものだけ。12/22）：「C〈タブ〉番号〈タブ〉印（Y＝自分・S＝お知らせ）〈タブ〉名前〈タブ〉文」
    static string ChatLines(Room room, string key, string since)
    {
        int seen = int.TryParse(since, out int n) ? n : 0;
        return string.Concat(room.Chat.Where(c => c.No > seen).Select(c =>
            $"\nC\t{c.No}\t{(c.Key.Length == 0 ? "S" : c.Key == key ? "Y" : "")}\t{c.Name}\t{c.Text}"));
    }

    // 参加：「ID〈タブ〉難易度（0〜4）〈タブ〉名前（16文字まで）」
    static Reply Ready(Room room, string key, string value, long now)
    {
        var parts = value.Split('\t');
        if (parts.Length != 3 || room.Match is not { State: "gathering" } match || match.Id != parts[0]
            || !int.TryParse(parts[1], out int course) || course is < 0 or > 4) return Reply.BadRequest;
        string name = parts[2].Trim();
        if (name.Length is < 1 or > 16 || name.Any(char.IsControl)) return Reply.BadRequest;
        if (!match.Players.ContainsKey(key) && match.Players.Count >= room.Max) return Reply.Conflict;
        // バトンタッチは、選曲担当が決めた難易度に全員そろえる。担当が選び直したら、ほかの人の準備OKは取り消し
        if (match.Baton && !match.Dan)
        {
            if (key != room.Picker && course != match.Course) return Reply.BadRequest;
            if (course != match.Course)
                foreach (var (other, player) in match.Players)
                {
                    player.Course = course;
                    if (!other.StartsWith(BotPrefix)) player.Ok = false;
                }
            match.Course = course;
        }
        match.Players[key] = new Player(name, course, now) { No = room.Order[key] };
        return Reply.Ok;
    }

    // 席の AUTO を、この演奏に参加させる（ホストだけ）：「ID〈タブ〉難易度〈タブ〉AUTO の番号」。答えは botreport で使う名前
    //   もう参加しているときは、難易度を入れ替える
    static Reply AddBot(Room room, string value, long now)
    {
        var parts = value.Split('\t');
        if (parts.Length != 3 || room.Match is not { State: "gathering" } match || match.Id != parts[0]
            || !int.TryParse(parts[1], out int course) || course is < 0 or > 4 || !int.TryParse(parts[2], out int no)) return Reply.BadRequest;
        int index = room.Autos.FindIndex(a => a.No == no);
        if (index < 0) return Reply.BadRequest;
        if (match.Dan || match.Baton && course != match.Course) return Reply.BadRequest;
        string bot = BotPrefix + no;
        match.Players[bot] = new Player(room.Autos[index].Name, course, now) { Ok = true, No = no };
        return Reply.Text(bot);
    }

    // AUTO の成績（ホストだけ）：「ID AUTOの番号 終わったか 成績6つ くわしい中身」。答えは report の1行目と同じ「状態 開始までのミリ秒」
    static Reply BotReport(Room room, string value, long now)
    {
        var parts = value.Split(' ');
        if (parts.Length != 10 || room.Match is not { } match || match.Id != parts[0]
            || !parts[1].StartsWith(BotPrefix) || !match.Players.TryGetValue(parts[1], out var bot)) return Reply.NotFound;
        if (parts[2] is not ("0" or "1") || !MatchStats.TryParse(parts, 3, out MatchStats stats) || !MatchDetail.IsValid(parts[9])) return Reply.BadRequest;
        bot.Seen = now;
        if (match.State == "playing" && now >= match.Start && !bot.Done)
        {
            (bot.Stats, bot.Detail) = (stats.ToString(), parts[9]);
            bot.Done = parts[2] == "1";
        }
        UpdateMatch(match, now);
        return Reply.Text($"{match.Phase} {match.StartIn(now)}");
    }

    // 演奏中の報告：「ID 終わったか（0/1） 点数 ゲージ コンボ 良 可 不可 くわしい中身（MatchDetail）」
    //   答え：1行目「状態 開始までのミリ秒」、2行目から自分以外の人「名前〈タブ〉難易度〈タブ〉成績6つ〈タブ〉終わったか〈タブ〉切断か〈タブ〉番号〈タブ〉くわしい中身」
    static Reply Report(Room room, string key, string value, long now)
    {
        var parts = value.Split(' ');
        if (parts.Length != 9 || room.Match is not { } match || match.Id != parts[0]) return Reply.NotFound;
        if (!match.Players.TryGetValue(key, out var me)) return Reply.NotFound;
        if (parts[1] is not ("0" or "1") || !MatchStats.TryParse(parts, 2, out MatchStats stats) || !MatchDetail.IsValid(parts[8])) return Reply.BadRequest;
        me.Seen = now;
        if (match.State == "playing" && now >= match.Start && !me.Done)
        {
            (me.Stats, me.Detail) = (stats.ToString(), parts[8]);
            me.Done = parts[1] == "1";
        }
        UpdateMatch(match, now);
        var lines = new List<string> { $"{match.Phase} {match.StartIn(now)}" };
        foreach (var (token, player) in match.Players)
            if (token != key)
                lines.Add($"{player.Name}\t{player.Course}\t{player.Stats}\t{(player.Done ? 1 : 0)}\t{(player.Dropped ? 1 : 0)}\t{player.No}\t{player.Detail}");
        return Reply.Text(string.Join("\n", lines));
    }

    // バトンタッチ：「ID だれ（me か AUTO の番号） 受け取った数 送る先頭の番号 判定,… 音符:回数,…」（BatonLink）
    //   答え（1行ずつ）：この人から届いた数 ／「小節 順番」／ 抜けた人:時刻 ／ 次に受け取る番号 ／ 新しい判定 ／ 連打
    static Reply Baton(Room room, string key, bool host, string value, long now)
    {
        var parts = value.Split(' ');
        if (parts.Length != 6 || room.Match is not { Baton: true } match || match.Id != parts[0]) return Reply.NotFound;
        string who = parts[1] == "me" ? key : parts[1];
        if (who != key && !(host && who.StartsWith(BotPrefix)) || !match.Players.TryGetValue(who, out var player)) return Reply.NotFound;
        if (!int.TryParse(parts[2], out int since) || since < 0 || !int.TryParse(parts[3], out int first) || first < 0 || value.Length > 16000) return Reply.BadRequest;
        int[] hits;
        KeyValuePair<long, long>[] rolls;
        try { (hits, rolls) = (BatonLink.Numbers(parts[4]), BatonLink.Pairs(parts[5])); }
        catch (Exception e) when (e is FormatException or OverflowException or IndexOutOfRangeException) { return Reply.BadRequest; }
        if (hits.Any(h => h is < 0 or >= BatonNotes * 4) || rolls.Any(r => r.Key is < 0 or >= BatonNotes || r.Value is < 0 or > 100000)) return Reply.BadRequest;

        player.Seen = now;
        if (match.State != "gathering" && first <= player.Received)
        {
            // もう届いている分は飛ばす。同じ音符の判定は、先に届いたほうだけ
            foreach (int hit in hits.Skip(player.Received - first))
            {
                player.Received++;
                if (match.Judged.Add(hit / 4)) match.Hits.Add(hit);
            }
            foreach (var (note, count) in rolls)
                match.Rolls[(int)note] = Math.Max(match.Rolls.GetValueOrDefault((int)note), (int)count);
        }
        UpdateMatch(match, now);
        if (match.State != "gathering")
            foreach (var gone in match.Players.Values)
                if (gone.Dropped && !match.Drops.Any(d => d.No == gone.No)) match.Drops.Add((gone.No, Math.Max(0, now - match.Start)));
        int[] fresh = since >= match.Hits.Count ? [] : match.Hits.Skip(since).Take(1000).ToArray();
        return Reply.Text(string.Join('\n', player.Received, $"{match.Bars} {BatonLink.Join(match.Order)}",
            BatonLink.Join(match.Drops.Select(d => $"{d.No}:{d.Ms}")), Math.Min(since, match.Hits.Count) + fresh.Length,
            BatonLink.Join(fresh), BatonLink.Join(match.Rolls.Select(r => $"{r.Key}:{r.Value}"))));
    }
    const int BatonNotes = 100000;   // 譜面の音符の番号の上限

    // 曲の配布（選曲担当だけ）。ルームにいるのに担当ではない人は 403（401 だと、ルームから出されたのと区別できない）
    static int CheckPicker(Room room, string token) => token == room.Picker ? 200 : room.Members.ContainsKey(token) ? 403 : 401;

    // サーバーは本文を読む前に CheckUpload で確かめる（200 なら読んでよい）
    public int CheckUpload(string id, string token, long length)
    {
        lock (rooms)
        {
            Expire(clock());
            if (length is <= 0 or > SongLimit) return 400;
            if (!rooms.TryGetValue(id, out var room)) return 401;
            int check = CheckPicker(room, token);
            if (check != 200) return check;
            return rooms.Values.Where(r => r.Id != id).Sum(r => (long)(r.Song?.Length ?? 0)) + length <= TotalSongLimit ? 200 : 409;
        }
    }

    public Reply Upload(string id, string token, string info, byte[] data)
    {
        if (info.Length is 0 or > 1024 || data.Length is 0 or > SongLimit) return Reply.BadRequest;
        string hash = Convert.ToHexString(SHA256.HashData(data));
        lock (rooms)
        {
            if (!rooms.TryGetValue(id, out var room)) return Reply.NotFound;
            int check = CheckPicker(room, token);
            if (check != 200) return new Reply(check, []);
            if (rooms.Values.Where(r => r.Id != id).Sum(r => (long)(r.Song?.Length ?? 0)) + data.Length > TotalSongLimit)
                return Reply.Conflict;
            room.Members[token] = clock();
            room.Song = data;
            room.Info = info;
            room.Digest = hash;
            room.SongDan = IsDanInfo(info);
            return Reply.Text(hash);
        }
    }

    // 配布の情報（4行を base64 にしたもの）の1行目が「dan」なら、段位（SharedDan.Describe）
    static bool IsDanInfo(string info)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(info)).StartsWith("dan\n"); }
        catch (FormatException) { return false; }
    }

    // 合言葉・招待コードを、かかる時間で中身を推測されないように比べる
    static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
