using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace TakeTaikoSimulator.Online;

// パケットでルームを動かす部品（12/16 B：EOS の P2P でサーバーなしにするため）
//   EOS の P2P は「小さなパケット（約1KB）を相手に送る・受け取る」だけ。そこで
//     ・RoomClient の要求（op, arg, key, value・曲の配布）を、番号つきの小さなパケットに分けて送り、相手で組み立て直す
//     ・ホストの PC では RoomCore を動かし（RoomHostService）、届いた要求に答える
//   パケットを実際に運ぶのは IPacketChannel。EOS では Online/EosPacketChannel.cs、テストでは PC の中だけの仮のネットワーク。
//   答えはサーバーのときと同じ（HttpRequestException の StatusCode）なので、RoomPanel・RoomMatch はそのまま使える。

// パケットを運ぶもの。どのスレッドから呼んでもよいこと（EOS では、画面のスレッドの Tick で実際に送受信する）
internal interface IPacketChannel
{
    // 自分の宛先（EOS では ProductUserId の文字列）
    string Self { get; }
    void Send(string peer, byte[] packet);
    bool TryReceive(out string peer, out byte[] packet);
}

// パケットの形：[種類 1バイト][要求番号 4][何番目 4][全部で何個 4][中身]
//   種類：1 = 要求、2 = 答え。中身は要求・答えを1つのバイト列にしてから、PartSize ずつに切ったもの
internal static class PacketFraming
{
    // EOS の P2P の1パケットの上限（1170バイト）より小さくする
    public const int PartSize = 1100;
    public const int HeaderSize = 13;
    public const byte Request = 1, Response = 2;
    // 組み立てる1つの要求・答えの上限（曲の配布の上限＋余裕）
    public const int MessageLimit = RoomCore.SongLimit + 64 * 1024;

    public static IEnumerable<byte[]> Split(byte kind, uint id, byte[] message)
    {
        int count = Math.Max(1, (message.Length + PartSize - 1) / PartSize);
        for (int index = 0; index < count; index++)
        {
            int offset = index * PartSize, length = Math.Min(PartSize, message.Length - offset);
            var packet = new byte[HeaderSize + length];
            packet[0] = kind;
            BitConverter.TryWriteBytes(packet.AsSpan(1), id);
            BitConverter.TryWriteBytes(packet.AsSpan(5), index);
            BitConverter.TryWriteBytes(packet.AsSpan(9), count);
            message.AsSpan(offset, length).CopyTo(packet.AsSpan(HeaderSize));
            yield return packet;
        }
    }

    public static bool TryRead(byte[] packet, out byte kind, out uint id, out int index, out int count)
    {
        kind = 0; id = 0; index = count = 0;
        if (packet.Length < HeaderSize) return false;
        kind = packet[0];
        id = BitConverter.ToUInt32(packet, 1);
        index = BitConverter.ToInt32(packet, 5);
        count = BitConverter.ToInt32(packet, 9);
        return kind is Request or Response && count >= 1 && index >= 0 && index < count
            && (long)count * PartSize <= MessageLimit + PartSize;
    }

    // 番号つきのパケットを組み立てる（届く順番がばらばらでもよい）
    public sealed class Assembly(int count)
    {
        readonly byte[]?[] parts = new byte[count][];
        int received, size;
        // 最後に届いた時刻（大きい曲でも、届き続けている間は時間切れにしない。12/22）
        public long Last { get; private set; } = Environment.TickCount64;
        public int Size => size;

        // 全部そろったら、つないだバイト列を返す
        public byte[]? Add(int index, byte[] packet)
        {
            if (parts[index] != null) return null;   // 同じものを送り続けても、時間切れは延びない（12/24）
            Last = Environment.TickCount64;
            var part = packet.AsSpan(HeaderSize).ToArray();
            // 最後以外は、ちょうど PartSize のはず
            if (index < parts.Length - 1 && part.Length != PartSize) throw new InvalidDataException();
            parts[index] = part;
            received++;
            size += part.Length;
            if (size > MessageLimit) throw new InvalidDataException();
            if (received < parts.Length) return null;
            var message = new byte[size];
            int offset = 0;
            foreach (var p in parts)
            {
                p!.CopyTo(message, offset);
                offset += p!.Length;
            }
            return message;
        }
    }

    // 要求：種類（0 = op、1 = 曲の配布）と文字列・バイト列
    public static byte[] EncodeOp(string op, string arg, string key, string value) => Encode(w =>
    {
        w.Write((byte)0); w.Write(op); w.Write(arg); w.Write(key); w.Write(value);
    });

    public static byte[] EncodeUpload(string id, string host, string info, byte[] song) => Encode(w =>
    {
        w.Write((byte)1); w.Write(id); w.Write(host); w.Write(info); w.Write(song.Length); w.Write(song);
    });

    public static byte[] EncodeReply(RoomCore.Reply reply) => Encode(w =>
    {
        w.Write(reply.Status); w.Write(reply.Body.Length); w.Write(reply.Body);
    });

    public static RoomCore.Reply DecodeReply(byte[] message)
    {
        using var reader = new BinaryReader(new MemoryStream(message), Encoding.UTF8);
        int status = reader.ReadInt32(), length = reader.ReadInt32();
        if (length < 0 || length > message.Length) throw new InvalidDataException();
        return new RoomCore.Reply(status, reader.ReadBytes(length));
    }

    static byte[] Encode(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true)) write(writer);
        return stream.ToArray();
    }
}

// ホストの PC：届いた要求を RoomCore で処理して、答えを返す（12/16 B）
//   Pump を何度も呼ぶ（Start で裏のタスクにまかせてもよい）。組み立て途中のものは、時間切れ・合計の上限で捨てる
//   guest：ほかの人が、この PC の中に新しくルームを作るのを断る（EOS のホスト。作れると、公開ルームの一覧の行も乱される。12/24）
internal sealed class RoomHostService(RoomCore core, IPacketChannel channel, bool guest = false)
{
    const long PartialTimeoutMs = 60000;
    const long PartialTotalLimit = 2L * PacketFraming.MessageLimit;
    // 組み立て途中の数：全体・1人・ルームに入っていない人の合計（12/24：上限が全員で1つだと、知らない人が
    //   途中までの要求を64個送るだけで、ほかの人の要求が全部捨てられた）
    const int PartialCountLimit = 64, PeerLimit = 4, StrangerLimit = 24;
    // ルームに入っていない人の要求の大きさ（入るときに要る分だけ。曲は入ってから配る）
    const int StrangerParts = 8;
    readonly HashSet<string> joined = new();   // この PC のルームに入ったことがある人
    readonly Dictionary<(string Peer, uint Id), PacketFraming.Assembly> partial = new();
    volatile bool stopped;
    int dropped;   // 捨てた要求の数（ログは最初の5つだけ）

    public void Start() => _ = Task.Run(async () =>
    {
        while (!stopped)
        {
            if (!Pump()) await Task.Delay(5);
        }
    });

    public void Stop() => stopped = true;

    // 1つでも処理したら true
    public bool Pump()
    {
        bool any = false;
        while (!stopped && channel.TryReceive(out string peer, out byte[] packet))
        {
            any = true;
            try { Receive(peer, packet); }
            catch (Exception e)
            {
                // こわれた要求は捨てる（その要求は相手側で時間切れになる）
                //   どんなエラーでも、ここで止める。1つのパケットで受付ごと止まると、ルームの全員が答えをもらえなくなる
                //   （12/22：文字列の長さがこわれた要求で FormatException が出て、本当に止まった）
                if (dropped++ < 5) Console.WriteLine($"[Room] こわれた要求を捨てました: {e.GetType().Name}");
            }
        }
        long now = Environment.TickCount64;
        foreach (var (key, assembly) in partial)
            if (now - assembly.Last > PartialTimeoutMs) partial.Remove(key);
        return any;
    }

    void Receive(string peer, byte[] packet)
    {
        if (!PacketFraming.TryRead(packet, out byte kind, out uint id, out int index, out int count)
            || kind != PacketFraming.Request) return;
        var key = (peer, id);
        if (!partial.TryGetValue(key, out var assembly))
        {
            // 組み立て中が多すぎる（大量に送りつけられたとき）。1つで足りる要求は、ためないので数えない
            if (count > 1 && Full(peer, count)) return;
            partial[key] = assembly = new PacketFraming.Assembly(count);
        }
        byte[]? message;
        try { message = assembly.Add(index, packet); }
        catch (InvalidDataException) { partial.Remove(key); throw; }
        catch (IndexOutOfRangeException) { partial.Remove(key); return; }
        if (message == null) return;
        partial.Remove(key);
        RoomCore.Reply reply = Handle(peer, message);
        foreach (var part in PacketFraming.Split(PacketFraming.Response, id, PacketFraming.EncodeReply(reply)))
            channel.Send(peer, part);
    }

    bool Full(string peer, int count)
    {
        if (partial.Keys.Count(k => k.Peer == peer) >= PeerLimit) return true;
        if (!joined.Contains(peer)) return count > StrangerParts || partial.Keys.Count(k => !joined.Contains(k.Peer)) >= StrangerLimit;
        return partial.Count >= PartialCountLimit || partial.Values.Sum(a => (long)a.Size) > PartialTotalLimit;
    }

    RoomCore.Reply Handle(string peer, byte[] message)
    {
        using var reader = new BinaryReader(new MemoryStream(message), Encoding.UTF8);
        byte type = reader.ReadByte();
        if (type == 0)
        {
            string op = reader.ReadString();
            if (guest && op == "create") return RoomCore.Reply.BadRequest;
            RoomCore.Reply reply = core.Handle(op, reader.ReadString(), reader.ReadString(), reader.ReadString());
            if (op is "create" or "join" && reply.Status == 200) joined.Add(peer);
            return reply;
        }
        if (type != 1) return RoomCore.Reply.BadRequest;
        string id = reader.ReadString(), host = reader.ReadString(), info = reader.ReadString();
        int length = reader.ReadInt32();
        int check = core.CheckUpload(id, host, length);
        if (check != 200) return new RoomCore.Reply(check, []);
        byte[] song = reader.ReadBytes(length);
        if (song.Length != length) return RoomCore.Reply.BadRequest;
        return core.Upload(id, host, info, song);
    }
}

// ほかの人の PC：要求をパケットでホストに送り、答えを待つ（12/16 B）
internal sealed class PacketRoomTransport : IRoomTransport
{
    // 答えを待つ時間：曲の受け渡しは大きいので60秒、ほかは8秒（ホストがゲームを閉じたとき、早く気づけるように）
    //   どちらも「最後に答えの一部が届いてから」の時間。大きい曲でも、届き続けている間は待つ
    static readonly TimeSpan LongTimeout = TimeSpan.FromSeconds(60), ShortTimeout = TimeSpan.FromSeconds(8);
    readonly TimeSpan longTimeout;
    readonly IPacketChannel channel;
    readonly string host;
    sealed class Pending
    {
        public readonly TaskCompletionSource<RoomCore.Reply> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long Last = Environment.TickCount64;
    }
    readonly ConcurrentDictionary<uint, Pending> waiting = new();
    readonly Dictionary<uint, PacketFraming.Assembly> partial = new();
    readonly object pumpGate = new();
    int nextId;
    volatile bool stopped;

    public Uri? Server => null;

    public PacketRoomTransport(IPacketChannel channel, string host, TimeSpan? longTimeout = null)
    {
        this.longTimeout = longTimeout ?? LongTimeout;
        this.channel = channel;
        this.host = host;
        _ = Task.Run(async () =>
        {
            while (!stopped)
            {
                if (!Pump()) await Task.Delay(5);
            }
        });
    }

    // 受け取りをやめる（同じ channel を次の接続が使うので、パケットを横取りしないように）
    public void Stop() => stopped = true;

    bool Pump()
    {
        bool any = false;
        lock (pumpGate)
        {
            while (channel.TryReceive(out string peer, out byte[] packet))
            {
                any = true;
                if (peer != host || !PacketFraming.TryRead(packet, out byte kind, out uint id, out int index, out int count)
                    || kind != PacketFraming.Response || !waiting.TryGetValue(id, out var request)) continue;
                Interlocked.Exchange(ref request.Last, Environment.TickCount64);
                if (!partial.TryGetValue(id, out var assembly)) partial[id] = assembly = new PacketFraming.Assembly(count);
                byte[]? message;
                try { message = assembly.Add(index, packet); }
                catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException) { partial.Remove(id); continue; }
                if (message == null) continue;
                partial.Remove(id);
                if (waiting.TryRemove(id, out var done))
                {
                    try { done.Done.TrySetResult(PacketFraming.DecodeReply(message)); }
                    catch (Exception e) { done.Done.TrySetException(e); }   // ここで外へ出すと、受け取りの処理ごと止まる
                }
            }
        }
        return any;
    }

    async Task<RoomCore.Reply> Call(byte[] message, TimeSpan timeout, Action<Pending>? started = null)
    {
        uint id = (uint)Interlocked.Increment(ref nextId);
        var pending = new Pending();
        var done = pending.Done.Task;
        waiting[id] = pending;
        started?.Invoke(pending);
        foreach (var part in PacketFraming.Split(PacketFraming.Request, id, message)) channel.Send(host, part);
        while (true)
        {
            double left = timeout.TotalMilliseconds - (Environment.TickCount64 - Interlocked.Read(ref pending.Last));
            if (left > 0)
            {
                if (await Task.WhenAny(done, Task.Delay(TimeSpan.FromMilliseconds(left))) == done) return await done;
                continue;
            }
            waiting.TryRemove(id, out _);
            lock (pumpGate) partial.Remove(id);
            throw new HttpRequestException("ホストから答えがありません");
        }
    }

    static byte[] Check(RoomCore.Reply reply) => reply.Status == 200 ? reply.Body
        : throw new HttpRequestException($"Room {reply.Status}", null, (HttpStatusCode)reply.Status);

    public async Task<byte[]> Send(string op, string arg, string key, string value) =>
        Check(await Call(PacketFraming.EncodeOp(op, arg, key, value), op == "download" ? longTimeout : ShortTimeout));

    // 曲を送っている間は、送り終わるまでホストから何も返ってこない。5秒ごとに様子を聞いて、
    //   ホストがいる間は待ち続ける（ホスト側でも、送っている人が「いなくなった」あつかいにならない。12/22）
    public async Task<string> Upload(string id, string hostToken, string info, byte[] song)
    {
        using var stop = new CancellationTokenSource();
        var sending = Call(PacketFraming.EncodeUpload(id, hostToken, info, song), longTimeout,
            pending => _ = KeepAlive(id, hostToken, pending, stop.Token));
        try { return Encoding.UTF8.GetString(Check(await sending)); }
        finally { stop.Cancel(); }
    }

    async Task KeepAlive(string id, string token, Pending pending, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(5000, stop);
                Check(await Call(PacketFraming.EncodeOp("status", id, token, int.MaxValue.ToString()), ShortTimeout));
                Interlocked.Exchange(ref pending.Last, Environment.TickCount64);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
        }
    }
}

// ルームを作る・入るときに、どの通信を使うかを決める（12/16 B）
//   HTTP：今までどおり中継サーバー。ルームID はサーバーのもの
//   パケット（EOS）：作る人の PC がホストになる。ルームID は「ホストの宛先.ルームID」（招待コードは「宛先.ID.コード」）
internal interface IRoomConnector
{
    // 1対1対戦の中継サーバー（HTTP のときだけ）
    Uri? DuelServer { get; }
    // 公開ルームの一覧を見られるか
    bool CanList { get; }
    RoomClient ForList();
    // 公開ルームの一覧に載せられなかった理由（うまくいっていれば空）
    string ListProblem => "";
    RoomClient ForCreate();
    // 入力されたルームID・招待コードから、つなぐ相手と Enter に渡す文字を決める
    RoomClient ForJoin(string code, out string input);
    // ほかの人に渡すルームID・招待コード
    string Share(string code);
    // ルームを出たとき（ホストならホストの役目をやめる）
    void Closed(RoomClient client);
}

internal sealed class HttpRoomConnector(string address) : IRoomConnector
{
    readonly RoomClient listing = new(address);
    public Uri? DuelServer => new Uri(address);
    public bool CanList => true;
    public RoomClient ForList() => listing;
    public RoomClient ForCreate() => new(address);
    public RoomClient ForJoin(string code, out string input) { input = code; return new RoomClient(address); }
    public string Share(string code) => code;
    public void Closed(RoomClient client) { }
}

// 公開ルームの掲示板（12/24）。P2P にはサーバーが無いので、公開ルームはここに1行ずつ載せて探す（EOS では Lobby。EosRoomBoard.cs）
internal interface IRoomBoard
{
    // 自分のルームを載せる：line は今の1行（RoomCore の list。公開でなければ空）。null でやめる
    void Host(Func<string>? line);
    // 今あるルーム：載せた人の宛先と、その1行
    Task<(string Owner, string Line)[]> Find();
    // 載せられなかった理由（うまくいっていれば空）
    string Problem { get; }
}

// 掲示板から、中継サーバーの list と同じ形の一覧を作る（ルームID は「宛先.ID」。押したらそのまま参加できる）
internal sealed class BoardTransport(IRoomBoard board) : IRoomTransport
{
    public Uri? Server => null;
    public async Task<byte[]> Send(string op, string arg, string key, string value)
    {
        if (op != "list") throw new NotSupportedException();
        // 載っている中身は相手が書いたものなので、形がおかしいものは出さない
        var rooms = (await board.Find()).Where(r => r.Line.Length is > 32 and < 120 && r.Line[32] == ' ' && !r.Line.Any(char.IsControl)
            && r.Owner.Length is > 0 and < 80 && r.Owner.All(char.IsAsciiLetterOrDigit));
        return System.Text.Encoding.UTF8.GetBytes(string.Join("\n", rooms.Select(r => $"{r.Owner}.{r.Line}").Distinct()));
    }
    public Task<string> Upload(string id, string host, string info, byte[] song) => throw new NotSupportedException();
}

internal sealed class PacketRoomConnector(IPacketChannel channel, IRoomBoard? board = null) : IRoomConnector
{
    // 同じ channel を使うのは、いつも1つだけ（ホストの役目か、ほかの人の PC としての接続）
    RoomHostService? hosting;
    PacketRoomTransport? joined;

    // 解散したばかりのルームの受付（12/28）。解散してすぐ止めると、参加者は「ルームがない」の答えをもらえず、
    //   だれもいないルームに残ったままになっていた。少しの間だけ答え続ける。
    //   同じ channel を使う次のルーム（別の画面で作り直した connector も）が始まるときは、すぐ止める
    const int FarewellMs = 15000;
    static readonly ConcurrentDictionary<IPacketChannel, RoomHostService> farewells = new();

    void StopAll()
    {
        if (farewells.TryRemove(channel, out var last)) last.Stop();
        board?.Host(null);
        hosting?.Stop();
        hosting = null;
        joined?.Stop();
        joined = null;
    }
    public Uri? DuelServer => null;
    public bool CanList => board != null;
    public string ListProblem => board?.Problem ?? "";
    public RoomClient ForList() => new(new BoardTransport(board ?? throw new NotSupportedException()));

    public RoomClient ForCreate()
    {
        StopAll();
        var core = new RoomCore();
        hosting = new RoomHostService(core, channel, guest: true);
        hosting.Start();
        board?.Host(() => System.Text.Encoding.UTF8.GetString(core.Handle("list", "", "", "").Body));
        return new RoomClient(new LocalRoomTransport(core));
    }

    public RoomClient ForJoin(string code, out string input)
    {
        var parts = code.Trim().Split('.', 2);
        if (parts.Length != 2 || parts[0].Length == 0 || parts[0].Any(char.IsControl)) throw new InvalidDataException();
        input = parts[1];
        StopAll();
        joined = new PacketRoomTransport(channel, parts[0]);
        return new RoomClient(joined);
    }

    public string Share(string code) => $"{channel.Self}.{code}";

    public void Closed(RoomClient client)
    {
        RoomHostService? ended = hosting;
        hosting = null;
        StopAll();
        if (ended == null) return;
        farewells[channel] = ended;
        _ = Task.Delay(FarewellMs).ContinueWith(_ =>
        {
            ended.Stop();
            farewells.TryRemove(new KeyValuePair<IPacketChannel, RoomHostService>(channel, ended));
        });
    }
}
