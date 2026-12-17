#if TAKE_EOS
// 12/17：本物の EOS C# SDK 1.20.1.3 でコンパイルできることを確認。PC 2台での通信は未確認（tools/eos/ROOMS-ON-EOS.md）
using System.Collections.Concurrent;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using Epic.OnlineServices.Platform;

namespace TakeTaikoSimulator.Online;

// EOS の P2P でパケットを運ぶ（IPacketChannel）。ルームの要求・答えの分け方は PacketTransport.cs
//   EOS の SDK は、Tick を呼ぶスレッド（画面のスレッド）からだけ呼ぶ。ほかのスレッドとは queue でやりとりする
internal sealed class EosPacketChannel : IPacketChannel
{
    public static EosPacketChannel? Instance { get; private set; }

    // ルームの通信だけに使うソケットの名前（英数字 32 文字まで）
    const string SocketName = "TakeTaikoRooms";
    // 1回の Tick で受け取る数の上限（1フレームが重くならないように）
    const int ReceivePerTick = 2048;
    // 曲の配布（たくさんに分けたもの）は、1回の Tick で送る数と、EOS の送信の列にためる量をおさえる。
    //   列をいっぱいにすると、ほかの人への返事（演奏中の成績など）まで待たされて、時間切れになるため
    const int BulkPerTick = 256;
    const ulong BulkQueueBytes = 1024 * 1024;
    // 受信の列。いっぱいになるとパケットが捨てられるので、曲1つ（最大34MB）が画面の止まっている間に届いても入る大きさにする
    const ulong IncomingQueueBytes = 64 * 1024 * 1024;

    readonly P2PInterface p2p;
    readonly ProductUserId local;
    readonly SocketId socket = new SocketId { SocketName = SocketName };
    readonly ConcurrentQueue<(string Peer, byte[] Packet)> outgoing = new(), bulk = new(), incoming = new();
    readonly ulong connectionNotify, closedNotify;

    public string Self { get; }

    // ログインできたら呼ぶ（EosLogin）
    public static void Open(PlatformInterface platform, ProductUserId localUser)
    {
        // 同じ人でログインし直したときは、ルームが使っている今の channel をそのまま使う
        if (Instance?.Self == localUser.ToString()) return;
        Instance?.Close();
        Instance = new EosPacketChannel(platform, localUser);
    }

    EosPacketChannel(PlatformInterface platform, ProductUserId localUser)
    {
        p2p = platform.GetP2PInterface();
        local = localUser;
        Self = localUser.ToString();
        // 相手からの接続の申し込みは、このソケットなら受ける（だれが入れるかは、ホストの RoomCore が合言葉・招待コードで決める）
        var notify = new AddNotifyPeerConnectionRequestOptions { LocalUserId = local, SocketId = socket };
        connectionNotify = p2p.AddNotifyPeerConnectionRequest(ref notify, null, OnConnectionRequest);
        var closed = new AddNotifyPeerConnectionClosedOptions { LocalUserId = local, SocketId = socket };
        closedNotify = p2p.AddNotifyPeerConnectionClosed(ref closed, null, OnConnectionClosed);
        var current = new GetPacketQueueInfoOptions();
        if (p2p.GetPacketQueueInfo(ref current, out PacketQueueInfo info) == Result.Success)
        {
            var size = new SetPacketQueueSizeOptions
            {
                IncomingPacketQueueMaxSizeBytes = IncomingQueueBytes,
                OutgoingPacketQueueMaxSizeBytes = info.OutgoingPacketQueueMaxSizeBytes,
            };
            p2p.SetPacketQueueSize(ref size);
        }
    }

    // いなくなった人あての配布の残りを捨てる（残すと、ほかの人への配布が待たされる）
    void OnConnectionClosed(ref OnRemoteConnectionClosedInfo info)
    {
        string peer = info.RemoteUserId.ToString();
        for (int n = bulk.Count; n > 0 && bulk.TryDequeue(out var item); n--)
            if (item.Peer != peer) bulk.Enqueue(item);
    }

    void OnConnectionRequest(ref OnIncomingConnectionRequestInfo info)
    {
        var accept = new AcceptConnectionOptions { LocalUserId = local, RemoteUserId = info.RemoteUserId, SocketId = socket };
        p2p.AcceptConnection(ref accept);
    }

    // 分けた数が多いもの（曲の配布）は、後回しにする列へ。組み立ては番号でするので、順番が入れかわってもよい
    public void Send(string peer, byte[] packet) =>
        (PacketFraming.TryRead(packet, out _, out _, out _, out int count) && count > 16 ? bulk : outgoing).Enqueue((peer, packet));

    public bool TryReceive(out string peer, out byte[] packet)
    {
        if (incoming.TryDequeue(out var item))
        {
            (peer, packet) = item;
            return true;
        }
        (peer, packet) = ("", []);
        return false;
    }

    // 画面のスレッドから毎フレーム（EosLogin.Tick）
    public void Tick()
    {
        // 送る：送信の列がいっぱい（LimitExceeded）なら、残りは次のフレームへ
        while (outgoing.TryPeek(out var item) && TrySend(item.Peer, item.Packet)) outgoing.TryDequeue(out _);
        var queue = new GetPacketQueueInfoOptions();
        if (outgoing.IsEmpty && !bulk.IsEmpty && p2p.GetPacketQueueInfo(ref queue, out PacketQueueInfo info) == Result.Success)
        {
            ulong used = info.OutgoingPacketQueueCurrentSizeBytes;
            for (int n = 0; n < BulkPerTick && used < BulkQueueBytes && bulk.TryPeek(out var item); n++)
            {
                if (!TrySend(item.Peer, item.Packet)) break;
                bulk.TryDequeue(out _);
                used += (ulong)item.Packet.Length;
            }
        }

        // 受け取る
        var size = new GetNextReceivedPacketSizeOptions { LocalUserId = local };
        for (int n = 0; n < ReceivePerTick; n++)
        {
            if (p2p.GetNextReceivedPacketSize(ref size, out uint bytes) != Result.Success) break;
            var buffer = new byte[bytes];
            var receive = new ReceivePacketOptions { LocalUserId = local, MaxDataSizeBytes = bytes };
            ProductUserId peer = null!;
            SocketId from = default;
            if (p2p.ReceivePacket(ref receive, ref peer, ref from, out byte _, new ArraySegment<byte>(buffer), out uint written)
                != Result.Success) break;
            if (from.SocketName != SocketName || peer == null) continue;
            incoming.Enqueue((peer.ToString(), buffer.AsSpan(0, (int)written).ToArray()));
        }
    }

    // false なら送信の列がいっぱい（あとでもう一度送る）。ほかの失敗は捨てる（要求した側が時間切れで気づく）
    bool TrySend(string peer, byte[] packet)
    {
        var target = ProductUserId.FromString(peer);
        if (target == null || !target.IsValid()) return true;
        var send = new SendPacketOptions
        {
            LocalUserId = local,
            RemoteUserId = target,
            SocketId = socket,
            Channel = 0,
            Data = new ArraySegment<byte>(packet),
            AllowDelayedDelivery = true,
            Reliability = PacketReliability.ReliableOrdered,
        };
        return p2p.SendPacket(ref send) != Result.LimitExceeded;
    }

    public void Close()
    {
        p2p.RemoveNotifyPeerConnectionClosed(closedNotify);
        p2p.RemoveNotifyPeerConnectionRequest(connectionNotify);
        var close = new CloseConnectionsOptions { LocalUserId = local, SocketId = socket };
        p2p.CloseConnections(ref close);
        if (Instance == this) Instance = null;
    }
}
#endif
