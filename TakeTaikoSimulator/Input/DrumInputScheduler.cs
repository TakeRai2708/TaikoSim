using Raylib_cs;
using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Input
{
    // 1回の入力。EventGameMs はWindowsのコールバック時刻をもとにした推定値。
    // Windows監視が使えない環境ではRaylibのキー取得時刻が代わりになる。
    public readonly record struct DrumInputEvent(
        DrumPart Part, KeyboardKey Key, double EventGameMs,
        long CollectedAt, WindowsKeyEvent? NativeEvent);

    // 判定する時刻を計算し、必要なら一定間隔にそろえて入力を処理する。
    // 画面を60FPSに制限するわけではない。描画FPSと入力スケジューラは独立。
    public readonly record struct ScheduledDrumHit(
        DrumInputEvent Input, double JudgeGameMs, string Mode, bool Limited);

    public sealed class DrumInputScheduler
    {
        private const double TickMs = 1000.0 / 60.0;
        private readonly Queue<ScheduledDrumHit> pending = new();
        private double nextLimitedMs = double.NegativeInfinity;   // 次に空く枠（60打/秒制限）
        private double lastScheduledMs = double.NegativeInfinity;

        public int PendingCount => pending.Count;

        // 60打/秒制限。12/3 たけらい「高精度、60/s打 on だ！」：起動のたびに ON。
        //   設定の「デバッグ」で OFF にできるが保存せず、次の起動でまた ON に戻る。
        //   枠（16.67ms）に入りきらない打は次の枠へ送る。0.1秒（MaxWaitTicks）待っても空かないほど続いたら、そこで初めて捨てる（12/25）
        //   設定画面は GameConfig をJSONで複製して取り消せる作りなので、保存しないこの値は GameConfig に置かない。
        public static bool LimitTo60PerSecond { get; set; } = true;

        public static string ModeName(InputTimingMode mode) => mode == InputTimingMode.Compatible60Hz
            ? "60Hz互換" : "高精度";

        public void Reset()
        {
            pending.Clear();
            nextLimitedMs = double.NegativeInfinity;
            lastScheduledMs = double.NegativeInfinity;
        }

        // 60打/秒制限で待たせてよい枠の数（6枠＝0.1秒）
        //   8本指を同時や交互に落とす連打は、数ms の間に何打もかたまって届く。かたまりの打も、次の枠・その次の枠へ送って全部数える。
        //   たけらいの実機のログ（12/24）：押した 767 回のうち、2枠 537・4枠 713・6枠 767。待たせない版（12/25 の 1.1.2 の試し）は、
        //   毎秒 60 打が 18 打に減って「連打絶望的にはいらない」。上限なし（1.1.1 まで）は、叩き終わったあとも鳴り続けることがあった
        public const int MaxWaitTicks = 6;

        // false：60打/秒を超える打が続いて、0.1秒待っても枠が空かないので捨てた（音も判定もなし）
        public bool Enqueue(DrumInputEvent item, InputTimingMode mode, bool limitTo60, double clockRate = 1.0)
        {
            // 低速再生でも、実時間での60Hz・60打/秒は変えない。
            double tick = TickMs * Math.Clamp(clockRate, 0.5, 1.0);
            double judgeMs = mode == InputTimingMode.Compatible60Hz
                // 最も近い次の60Hz境界にそろえる。遅延は理論上0〜16.67ms。
                ? Math.Ceiling(item.EventGameMs / tick) * tick
                : item.EventGameMs;

            if (limitTo60)
            {
                // 太鼓のキー全部で共有する枠。空いていなければ、次に空く枠へ
                double slotMs = Math.Max(judgeMs, nextLimitedMs);
                if (slotMs - judgeMs > MaxWaitTicks * tick + 0.001) return false;
                judgeMs = slotMs;
                nextLimitedMs = judgeMs + tick;
            }
            // 切替直前の入力が待機している場合も、キューの順番は逆転させない。
            judgeMs = Math.Max(judgeMs, lastScheduledMs);
            lastScheduledMs = judgeMs;
            pending.Enqueue(new ScheduledDrumHit(item, judgeMs, ModeName(mode), limitTo60));
            return true;
        }

        public void ProcessReady(double gameMs, Action<ScheduledDrumHit> onHit, int maxHits = int.MaxValue)
        {
            while (maxHits-- > 0 && pending.Count > 0 && pending.Peek().JudgeGameMs <= gameMs + 0.00001)
            {
                onHit(pending.Dequeue());
            }
            // 待機中の打鍵がなくなった後の次の入力は、通常の入力時刻で処理できる。
            if (pending.Count == 0) lastScheduledMs = double.NegativeInfinity;
        }
    }
}
