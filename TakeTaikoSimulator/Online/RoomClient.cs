using System.Net;
using System.Text;

namespace TakeTaikoSimulator.Online;

// ルームの通信の窓口（12/16 B）。中身を差し替えても RoomClient・RoomPanel は変わらない
//   HttpRoomTransport：中継サーバー（tools/duel-server）に HTTPS で送る。今はこれを使う
//   LocalRoomTransport：同じ PC の RoomCore を直接呼ぶ（テスト用。EOS のホストも同じ形で RoomCore を動かす）
//   EOS：tools/eos/ROOMS-ON-EOS.md（作りかけ）
//   失敗は HttpRequestException（StatusCode 付き）で返す。RoomPanel は番号で文を出し分ける
internal interface IRoomTransport
{
    // 1対1対戦に使う中継サーバー（HTTP のときだけ。ほかは null）
    Uri? Server { get; }
    Task<byte[]> Send(string op, string arg, string key, string value);
    Task<string> Upload(string id, string host, string info, byte[] song);
}

internal sealed class HttpRoomTransport : IRoomTransport
{
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = 34 * 1024 * 1024
    };
    readonly Uri endpoint;
    public Uri? Server { get; }

    public HttpRoomTransport(string address)
    {
        var uri = new Uri(address);
        if (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) throw new UriFormatException();
        Server = uri;
        endpoint = new Uri(uri, "/rooms/v1");
    }

    public async Task<byte[]> Send(string op, string arg, string key, string value)
    {
        using var body = new StringContent(string.Join('\n', op, arg, key, value));
        using var response = await Http.PostAsync(endpoint, body);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync();
    }

    public async Task<string> Upload(string id, string host, string info, byte[] song)
    {
        using var content = new ByteArrayContent(song);
        content.Headers.Add("X-Room", id);
        content.Headers.Add("X-Song", info);
        content.Headers.Add("X-Host", host);
        using var result = await Http.PostAsync(new Uri(endpoint + "/song"), content);
        result.EnsureSuccessStatusCode();
        return await result.Content.ReadAsStringAsync();
    }
}

internal sealed class LocalRoomTransport(RoomCore core) : IRoomTransport
{
    public Uri? Server => null;

    static byte[] Check(RoomCore.Reply reply) => reply.Status == 200 ? reply.Body
        : throw new HttpRequestException($"Room {reply.Status}", null, (HttpStatusCode)reply.Status);

    public Task<byte[]> Send(string op, string arg, string key, string value) =>
        Task.FromResult(Check(core.Handle(op, arg, key, value)));

    public Task<string> Upload(string id, string host, string info, byte[] song)
    {
        int check = core.CheckUpload(id, host, song.Length);
        if (check != 200) throw new HttpRequestException($"Room {check}", null, (HttpStatusCode)check);
        return Task.FromResult(Encoding.UTF8.GetString(Check(core.Upload(id, host, info, song))));
    }
}

internal sealed class RoomClient
{
    readonly IRoomTransport transport;
    public Uri? Server => transport.Server;
    string token = "";
    public string Id { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Mode { get; private set; } = "";
    public bool Host { get; private set; }

    public RoomClient(string address) : this(new HttpRoomTransport(address)) { }
    public RoomClient(IRoomTransport transport) => this.transport = transport;

    Task<byte[]> Send(string op, string arg, string key, string value)
    {
        string[] fields = [op, arg, key, value];
        // 改行は区切りに使うので入れない（タブは「みんなで演奏」の参加で区切りに使う）
        if (fields.Any(f => f.Any(c => char.IsControl(c) && c != '\t'))) throw new InvalidDataException();
        return transport.Send(op, arg, key, value);
    }

    async Task<string> Text(string op, string arg, string key, string value = "") =>
        Encoding.UTF8.GetString(await Send(op, arg, key, value));

    public Task<string> List() => Text("list", "", "");
    public Task<string> Invite() => Text("invite", Id, token);
    // chat：もう受け取ったチャットの番号（それより新しいものだけもらう。12/22）
    public Task<string> Status(int chat = 0) => Text("status", Id, token, chat.ToString());
    public Task<byte[]> Download(string hash) => Send("download", Id, token, hash);
    public Task Leave() => Text("leave", Id, token);
    // ルームの画面に出す自分のネームプレート（12/22）
    public Task SetPlate(string name, string title, string rank, bool gold, string plateId, int rankType)
    {
        static string Clean(string text) => new(text.Where(c => !char.IsControl(c)).Take(64).ToArray());
        return Text("plate", Id, token, string.Join('\t', CleanName(name), Clean(title), Clean(rank), gold ? "1" : "0", Clean(plateId), rankType));
    }
    // ホスト：番号の人を選曲担当にする（0 ならランダム）・1曲ごとに交代するか（12/22）
    public Task Pick(int no) => Text("pick", Id, token, no.ToString());
    public Task Rotate(bool on) => Text("rotate", Id, token, on ? "1" : "0");
    // 選曲担当・ホスト：遊び方（12/22）
    public Task Style(PlayStyle style) => Text("style", Id, token, style.ToString());
    // バトンタッチ：自分の叩いた分を送って、みんなの分を受け取る
    public async Task SyncBaton(string match, BatonLink link)
    {
        string request = link.Request(out var rolls);
        link.Read(await Text("baton", Id, token, $"{match} {request}"), rolls);
    }
    public Task Chat(string text) => Text("chat", Id, token, text);

    // ===== みんなで演奏（12/16 A） =====
    // 選曲担当：配布中の曲（digest）で準備を始める。答えは演奏の ID
    public Task<string> StartMatch(string digest) => Text("match", Id, token, digest);
    // 選曲担当・ホスト：準備をやめて、曲を選ぶ前に戻す（12/22）
    public Task CancelMatch(string match) => Text("cancel", Id, token, match);
    // 参加：難易度（0〜4）と名前（16文字まで。タブ・改行は消す）
    public Task Ready(string match, int course, string name) => Text("ready", Id, token, $"{match}\t{course}\t{CleanName(name)}");
    // 準備OK・取り消し。ルームの全員が準備OKになったら始まる（12/17）
    public Task Ok(string match, bool ok) => Text("ok", Id, token, $"{match} {(ok ? 1 : 0)}");
    // ホスト：全員を待たずに、参加した人で始める
    public Task Go(string match) => Text("go", Id, token, match);
    public Task<string> Report(string match, bool done, MatchStats stats, MatchDetail? detail = null) =>
        Text("report", Id, token, $"{match} {(done ? 1 : 0)} {stats} {detail ?? MatchDetail.Empty}");
    // 読み込みが終わった。ms：読み込み画面の幕を開けられるまでの残り（12/23）、trip：通信の往復の時間（12/24）
    public Task Loaded(string match, long ms, long trip = 0) => Text("loaded", Id, token, $"{match} {ms} {trip}");
    public Task Drop(string match) => Text("drop", Id, token, match);
    // ホスト：席に AUTO を入れる（答えは AUTO の番号）・外す（12/22）
    public async Task<int> AddAuto(int level, string name) =>
        int.TryParse(await Text("auto", Id, token, $"{level}\t{CleanName(name)}"), out int no) ? no : throw new InvalidDataException();
    public Task RemoveAuto(int no) => Text("unauto", Id, token, no.ToString());
    // ホスト：席の AUTO を演奏に参加させる（答えは BotReport で使う名前）・AUTO の成績を送る（答えは「状態 開始までのミリ秒」）（12/17）
    public Task<string> AddBot(string match, int course, int no) => Text("bot", Id, token, $"{match}\t{course}\t{no}");
    public Task<string> BotReport(string match, string bot, bool done, MatchStats stats, MatchDetail? detail = null) =>
        Text("botreport", Id, token, $"{match} {bot} {(done ? 1 : 0)} {stats} {detail ?? MatchDetail.Empty}");

    public static string CleanName(string name)
    {
        string clean = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length == 0) clean = "プレイヤー";
        return clean.Length > 16 ? clean[..16] : clean;
    }

    static string Password(string value) => SharedSong.Hash(Encoding.UTF8.GetBytes(value));

    public async Task Enter(bool create, string input, string mode, string secret, int max = RoomCore.MaxMembers)
    {
        var code = input.Trim().Split('.', 2);
        string result = create
            ? await Text("create", input.Trim(), max == RoomCore.MaxMembers ? mode : $"{mode} {max}", mode == "password" ? Password(secret) : "")
            : await Text("join", code[0], "", code.Length == 2 ? code[1] : Password(secret));
        var fields = result.Split('\n');
        if (fields.Length != 4 || fields[0].Length != 32 || fields[1].Length != 32) throw new InvalidDataException();
        (Id, token, Name, Mode, Host) = (fields[0], fields[1], fields[2], fields[3], create);
    }

    public async Task Upload(byte[] song)
    {
        string info = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join('\n', SharedDan.Is(song) ? SharedDan.Describe(song) : SharedSong.Describe(song))));
        if (await transport.Upload(Id, token, info, song) != SharedSong.Hash(song)) throw new InvalidDataException();
    }
}
