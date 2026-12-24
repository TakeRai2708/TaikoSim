using System.Diagnostics;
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
        private const double SlowFrameMs = 8;
        private readonly Queue<ScheduledDrumHit> pending = new();
        private (double RealMs, double FrameMs, uint? OsMs)? lastKept;   // 最後に残した打（60打/秒制限）
        private double lastScheduledMs = double.NegativeInfinity;

        public int PendingCount => pending.Count;

        // 60打/秒制限。12/3 たけらい「高精度、60/s打 on だ！」：起動のたびに ON。
        //   設定の「デバッグ」で OFF にできるが保存せず、次の起動でまた ON に戻る。
        //   片手で3〜4キーを一緒に叩いても、1ストローク1打になる。枠（16.67ms）に入りきらない打は捨てる（12/24 たけらい）。
        //   前は次の枠へ送っていたので、4キーの連打で最大0.7秒遅れ、叩き終わったあとも40打ほど鳴り続けた。
        //   1打だけ待たせる案は、打の間隔が17ms・43ms…と交互になり、音がカクつくのでやめた（模擬で比較）
        //   設定画面は GameConfig をJSONで複製して取り消せる作りなので、保存しないこの値は GameConfig に置かない。
        public static bool LimitTo60PerSecond { get; set; } = true;

        public static string ModeName(InputTimingMode mode) => mode == InputTimingMode.Compatible60Hz
            ? "60Hz互換" : "高精度";

        public void Reset()
        {
            pending.Clear();
            lastKept = null;
            lastScheduledMs = double.NegativeInfinity;
        }

        // false：60打/秒の枠に入りきらず、捨てた（音も判定もなし）
        //   frameMs：前のコマからの時間。キーはコマごとにまとめて取り出すので、取り出した時刻はこれだけ遅れていることがある
        public bool Enqueue(DrumInputEvent item, InputTimingMode mode, bool limitTo60, double clockRate = 1.0, double frameMs = 0)
        {
            // 低速再生でも、実時間での60Hz・60打/秒は変えない。
            double tick = TickMs * Math.Clamp(clockRate, 0.5, 1.0);
            double judgeMs = mode == InputTimingMode.Compatible60Hz
                // 最も近い次の60Hz境界にそろえる。遅延は理論上0〜16.67ms。
                ? Math.Ceiling(item.EventGameMs / tick) * tick
                : item.EventGameMs;

            if (limitTo60 && !Fits(item, frameMs)) return false;
            // 切替直前の入力が待機している場合も、キューの順番は逆転させない。
            judgeMs = Math.Max(judgeMs, lastScheduledMs);
            lastScheduledMs = judgeMs;
            pending.Enqueue(new ScheduledDrumHit(item, judgeMs, ModeName(mode), limitTo60));
            return true;
        }

        // 前に残した打から、枠1つ分（実時間で16.67ms）あいているか
        //   コマが長いとき（125FPS より遅い・処理落ち）は、離れて叩いた2打も同じ時刻に取り出される。取り出した時刻だけで
        //   決めると、正しい打まで捨ててしまう（12/24 Codex の指摘）→ Windows がメッセージに付けた時刻で決める。
        //   その時刻は約15.6ms刻みなので、1刻み（15ms）あいていれば残す
        private bool Fits(DrumInputEvent item, double frameMs)
        {
            double realMs = (item.NativeEvent?.CapturedAt ?? item.CollectedAt) * 1000.0 / Stopwatch.Frequency;
            uint? osMs = item.NativeEvent?.MessageTime;
            if (lastKept is { } last)
            {
                bool slow = Math.Max(frameMs, last.FrameMs) > SlowFrameMs;
                bool fits = slow && osMs is uint now && last.OsMs is uint before
                    ? unchecked((int)(now - before)) >= 15
                    : realMs - last.RealMs >= TickMs - (slow ? 2 : 0.001);   // 60FPS のコマの長さのゆれで捨てない
                if (!fits) return false;
            }
            lastKept = (realMs, frameMs, osMs);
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
