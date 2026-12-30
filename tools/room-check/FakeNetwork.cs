using System.Collections.Concurrent;
using TakeTaikoSimulator.Online;

// PC の中だけの仮のネットワーク（EOS の P2P の代わり。12/16 B のテスト用）
internal sealed class FakeNetwork
{
    readonly ConcurrentDictionary<string, ConcurrentQueue<(long At, string From, byte[] Packet)>> boxes = new();
    public long Packets;
    // 0 より大きければ、100パケット受け取るごとにこの時間だけ止まる（遅い回線のつもり）
    public int SlowMs;
    // 届くまでの時間（片道）
    public int LatencyMs;

    public IPacketChannel Join(string name)
    {
        boxes.TryAdd(name, new());
        return new Channel(this, name);
    }

    sealed class Channel(FakeNetwork network, string name) : IPacketChannel
    {
        int received;
        public string Self => name;
        public void Send(string peer, byte[] packet)
        {
            if (packet.Length > 1170) throw new Exception("packet too large for EOS P2P");
            Interlocked.Increment(ref network.Packets);
            // 宛先が無ければ捨てる（EOS でも、つながらない相手には届かない）
            if (network.boxes.TryGetValue(peer, out var box)) box.Enqueue((Environment.TickCount64 + network.LatencyMs, name, (byte[])packet.Clone()));
        }
        public bool TryReceive(out string peer, out byte[] packet)
        {
            if (network.boxes[name].TryPeek(out var item) && item.At <= Environment.TickCount64 && network.boxes[name].TryDequeue(out item))
            {
                if (network.SlowMs > 0 && ++received % 100 == 0) Thread.Sleep(network.SlowMs);
                (peer, packet) = (item.From, item.Packet);
                return true;
            }
            (peer, packet) = ("", []);
            return false;
        }
    }
}
