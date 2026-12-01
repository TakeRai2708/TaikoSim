using Raylib_cs;
using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Input
{
    // 1回の入力。EventGameMs はWindowsのコールバック時刻をもとにした推定値。
    // Windows監視が使えない環境ではRaylibのキー取得時刻が代わりになる。
    public readonly record struct DrumInputEvent(
        DrumPart Part, KeyboardKey Key, double EventGameMs,
        long CollectedAt, WindowsKeyEvent? NativeEvent);

    public readonly record struct ScheduledDrumHit(DrumInputEvent Input, double JudgeGameMs);

    public sealed class DrumInputScheduler
    {
        private readonly Queue<DrumInputEvent> pending = new();

        public void Reset() => pending.Clear();

        public void Enqueue(DrumInputEvent item) => pending.Enqueue(item);

        // そのフレームの打鍵をすべて判定する。時計の照合に失敗して時刻が逆転しても入力順は保つ。
        public void Process(Action<ScheduledDrumHit> onHit)
        {
            double lastJudgeMs = double.NegativeInfinity;
            while (pending.TryDequeue(out DrumInputEvent item))
            {
                lastJudgeMs = Math.Max(item.EventGameMs, lastJudgeMs);
                onHit(new ScheduledDrumHit(item, lastJudgeMs));
            }
        }
    }
}
