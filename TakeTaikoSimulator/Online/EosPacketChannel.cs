#if TAKE_EOS_ROOMS
// ===== 作りかけ（12/16 Claude Code）=====
//   EOS の SDK が無い環境で、記憶にある EOS C# SDK（1.16 前後）の書き方で書いた。一度もコンパイルしていない。
//   -p:EnableEosRooms=true でビルドしたときだけ入る（ふだんの EOS ありのビルドには入らない）。
//   直し方・確かめ方は tools/eos/ROOMS-ON-EOS.md。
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

    readonly P2PInterface p2p;
    readonly ProductUserId local;
    readonly SocketId socket = new SocketId { SocketName = SocketName };
    readonly ConcurrentQueue<(string Peer, byte[] Packet)> outgoing = new(), incoming = new();
    // 送れなかった（EOS の送信の列がいっぱいだった）パケット。次の Tick でもう一度送る
    (string Peer, byte[] Packet)? held;
    readonly ulong connectionNotify;

    public string Self { get; }

    // ログインできたら呼ぶ（EosLogin）
    public static void Open(PlatformInterface platform, ProductUserId localUser)
    {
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
    }

    void OnConnectionRequest(ref OnIncomingConnectionRequestInfo info)
    {
        var accept = new AcceptConnectionOptions { LocalUserId = local, RemoteUserId = info.RemoteUserId, SocketId = socket };
        p2p.AcceptConnection(ref accept);
    }

    public void Send(string peer, byte[] packet) => outgoing.Enqueue((peer, packet));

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
        while (true)
        {
            if (held == null)
            {
                if (!outgoing.TryDequeue(out var item)) break;
                held = item;
            }
            var (peer, packet) = held.Value;
            var target = ProductUserId.FromString(peer);
            if (target == null || !target.IsValid()) { held = null; continue; }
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
            Result result = p2p.SendPacket(ref send);
            if (result == Result.LimitExceeded) break;   // あとで送る（held に残す）
            held = null;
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

    public void Close()
    {
        p2p.RemoveNotifyPeerConnectionRequest(connectionNotify);
        var close = new CloseConnectionsOptions { LocalUserId = local, SocketId = socket };
        p2p.CloseConnections(ref close);
        if (Instance == this) Instance = null;
    }
}
#endif
