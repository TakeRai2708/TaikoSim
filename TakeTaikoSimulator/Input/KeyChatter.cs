using System.Diagnostics;
using Raylib_cs;

namespace TakeTaikoSimulator.Input
{
    // キーのチャタリング（1回たたいたのに、スイッチが跳ねて2回押したことになる）を捨てる。
    //   12/3 たけらい「1回叩いたのに2回出る」：12/3 01:59 のログで、同じキーを 30ms 未満で押し直した 48 回は
    //   全部「押す→8ms未満で離す→8ms未満でまた押す」の形だった（指で同じキーを 30ms 未満で打ち直すのは無理）。
    //   同じキーの前の押下から LimitMs 未満の押下は数えない（ほかのキーは関係なし）。
    //   12/26：押した時刻が分からないとき（timed = false）は捨てない。受け取った時刻はフレームごとにかたまるので、
    //   画面が引っかかると、ふつうの連打まで間が 0ms に見えて捨てていた（Mac）。
    public sealed class KeyChatter
    {
        public const double LimitMs = 25.0;
        private readonly Dictionary<KeyboardKey, long> lastDownAt = new();

        public bool IsBounce(KeyboardKey key, long pressedAt, bool timed)
        {
            bool bounce = timed && lastDownAt.TryGetValue(key, out long previousAt)
                && Stopwatch.GetElapsedTime(previousAt, pressedAt).TotalMilliseconds < LimitMs;
            lastDownAt[key] = pressedAt;
            return bounce;
        }
    }
}
