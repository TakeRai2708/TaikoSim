namespace TakeTaikoSimulator.Online;

// ルームの遊び方（RoomCore の style）。Order：0 入った順・1 ランダム（最初に決めた順をくり返す）・2 完全ランダム（毎回ちがう人）
// みんなで段位の遊び方（12/24）：交代で叩いて成績は1つ・全員が叩いてゲージは1つ・ひとりずつ挑戦
internal enum DanMode { None, Baton, Shared, Own }

internal readonly record struct PlayStyle(bool Baton, int Bars, int Order, bool HideNext)
{
    // 段位道場なら、その遊び方（DanMode.Baton のときは、上の Baton も true）
    public DanMode Dan { get; init; }
    public bool IsDan => Dan != DanMode.None;
    // ゲージ共有の難しさ（％）。Need：良などの「以上」の数、Allow：可・不可の「未満」の数
    public int Need { get => need == 0 ? 100 : need; init => need = value; }
    public int Allow { get => allow == 0 ? 100 : allow; init => allow = value; }
    readonly int need, allow;
    public const int MinRate = 10, MaxRate = 1000;
    // 12/24 たけらい「①A」
    public static readonly (string Name, int Need, int Allow)[] Levels = [("ノーマル", 100, 100), ("ハード", 110, 75), ("ベリーハード", 120, 50)];
    public string LevelName { get { foreach (var l in Levels) if (l.Need == Need && l.Allow == Allow) return l.Name; return "カスタム"; } }

    static readonly string[] Kinds = ["", "danbaton", "danshare", "danown"];
    public PlayStyle WithDan(DanMode mode) => this with { Dan = mode, Baton = mode == DanMode.Baton };
    public const int MaxBars = 64;
    public static readonly PlayStyle Default = new(false, 8, 1, false);
    public static readonly string[] OrderNames = ["入った順", "ランダム", "完全ランダム"];

    public override string ToString() => $"{(IsDan ? Kinds[(int)Dan] : Baton ? "baton" : "band")} {Bars} {Order} {(HideNext ? 1 : 0)}" + (IsDan ? $" {Need} {Allow}" : "");
    public static PlayStyle Parse(string text)
    {
        var p = text.Split(' ');
        if (p.Length is not (4 or 6) || !int.TryParse(p[1], out int bars) || !int.TryParse(p[2], out int order)) return Default;
        var style = new PlayStyle(p[0] == "baton", Math.Clamp(bars, 1, MaxBars), Math.Clamp(order, 0, 2), p[3] == "1");
        int dan = Array.IndexOf(Kinds, p[0]);
        if (dan <= 0 || p.Length != 6 || !int.TryParse(p[4], out int need) || !int.TryParse(p[5], out int allow)) return style;
        return style.WithDan((DanMode)dan) with { Need = Math.Clamp(need, MinRate, MaxRate), Allow = Math.Clamp(allow, MinRate, MaxRate) };
    }
}

// バトンタッチ演奏の決まり（RoomCore が開始のときに決めて、全員に同じものを配る）
//   Order：叩く順番（ルームに入った順の番号。AUTO はマイナス。最後まで行ったら最初から）／ Bars：何小節ごとに交代するか
//   Drops：途中で抜けた人と、抜けた時刻（開始からのミリ秒）
internal sealed record BatonRule(int[] Order, int Bars, (int No, long Ms)[] Drops)
{
    public bool Same(BatonRule? other) => other != null && Bars == other.Bars && Order.SequenceEqual(other.Order) && Drops.SequenceEqual(other.Drops);
}

// バトンタッチ演奏の通信（1人分。画面のスレッドと通信のタスクの両方から使う）
//   「だれがどの音符をどう叩いたか」をホストに集めて、全員が同じものを受け取る。
//   成績（MatchStats）は「最後の24個」を何度も送る形なので、通信が1秒とぎれると抜けることがある。
//   バトンタッチは点数・ゲージが1つなので、抜けると人によって結果が変わってしまう。だから、こちらは届いた数を確かめて送り直す
//   Hit は「音符の番号 × 4 ＋ 判定」（MatchDetail の番号）、Roll は「音符の番号 → 叩いた回数」
internal sealed class BatonLink(string who = "me", bool receive = true)
{
    const int SendMax = 200;
    readonly object gate = new();
    readonly List<int> mine = new();
    readonly Queue<int> fresh = new();
    readonly Dictionary<int, int> dirty = new();
    Dictionary<int, int> rolls = new();
    int acked, received;
    volatile BatonRule? rule;

    public BatonRule? Rule => rule;
    public void AddHit(int hit) { lock (gate) mine.Add(hit); }
    public void SetRoll(int note, int count) { lock (gate) dirty[note] = count; }
    // 自分の分が、全部届いたか
    public bool Settled { get { lock (gate) return acked >= mine.Count && dirty.Count == 0; } }
    public bool TryTake(out int hit) { lock (gate) return fresh.TryDequeue(out hit); }
    public Dictionary<int, int> Rolls { get { lock (gate) return rolls; } }

    // 1回分の要求：「だれ 受け取った数 送る先頭の番号 判定,… 音符:回数,…」（空なら -）
    public string Request(out Dictionary<int, int> sentRolls)
    {
        lock (gate)
        {
            sentRolls = new(dirty);
            return $"{who} {(receive ? received : int.MaxValue)} {acked} {Join(mine.Skip(acked).Take(SendMax))} {Join(dirty.Select(r => $"{r.Key}:{r.Value}"))}";
        }
    }

    // 答え：「届いた数／小節 順番／抜けた人／次に受け取る番号／新しい判定／連打」（1行ずつ）
    public void Read(string reply, Dictionary<int, int> sentRolls)
    {
        var lines = reply.Split('\n');
        if (lines.Length != 6 || !int.TryParse(lines[0], out int got) || !int.TryParse(lines[3], out int next)) throw new InvalidDataException();
        int[] hits = Numbers(lines[4]);
        var counts = Pairs(lines[5]).ToDictionary(p => (int)p.Key, p => (int)p.Value);
        var head = lines[1].Split(' ');
        var newRule = head.Length == 2 && int.TryParse(head[0], out int bars) && Numbers(head[1]) is { Length: > 0 } order
            ? new BatonRule(order, bars, Pairs(lines[2]).Select(p => ((int)p.Key, p.Value)).ToArray()) : null;
        lock (gate)
        {
            acked = Math.Clamp(got, acked, mine.Count);
            foreach (var (note, count) in sentRolls)
                if (dirty.TryGetValue(note, out int now) && now == count) dirty.Remove(note);
            if (receive)
            {
                foreach (int hit in hits) fresh.Enqueue(hit);
                received = next;
                rolls = counts;
            }
        }
        if (newRule != null && !newRule.Same(rule)) rule = newRule;
    }

    public static string Join<T>(IEnumerable<T> items) => string.Join(',', items) is { Length: > 0 } text ? text : "-";
    public static int[] Numbers(string text) => text == "-" ? [] : text.Split(',').Select(int.Parse).ToArray();
    public static KeyValuePair<long, long>[] Pairs(string text) => text == "-" ? [] : text.Split(',')
        .Select(p => p.Split(':')).Select(p => KeyValuePair.Create(long.Parse(p[0]), long.Parse(p[1]))).ToArray();
}
