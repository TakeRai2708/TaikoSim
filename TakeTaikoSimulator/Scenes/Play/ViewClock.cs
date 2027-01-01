namespace TakeTaikoSimulator.Scenes;

// 音符を描くための時計。後ろには動かない
//   1/2 たけらい「演奏画面でのノーツがたまにロールバックする。でも曲にずれはない。」
//   12/31 のログ：曲が鳴り始めたときに、時計が曲より 28〜34ms 先にいて、それを 10ms くらいで引き戻していた
//   （1コマごとに 10% ずつ直すので、1400fps では、1コマで進む 0.6ms より、戻す 3ms の方が大きい）。
//   判定と曲の時計（nowMs）はそのまま。描く方だけ、半分の速さで進みながら待って、追いつく
public sealed class ViewClock
{
    private const double SmoothMs = 30;         // 差を 1/3 くらいにするまでの時間
    private const double MinAdvance = 0.5;      // 待つときも、ふだんの半分の速さでは進む
    private const double JumpMs = 300;          // これより離れたら、場所が変わったと見て、すぐ合わせる

    private double real = double.NaN, view;

    /// <summary>描くときの時間。real が Step のあとで変わっていたら（やり直し・小節の移動・次の曲）、そのまま返す</summary>
    public double At(double realNow) => realNow == real ? view : realNow;

    /// <param name="before">このコマで進める前の、本当の時計</param>
    /// <param name="advance">このコマで進む ms（演奏の速さ込み）</param>
    /// <param name="after">曲に合わせて直したあとの、本当の時計</param>
    public void Step(double before, double advance, double after)
    {
        bool moved = before != real;   // ここ以外で時間が変わった
        real = after;
        if (moved || advance < 0 || Math.Abs(after - (view + advance)) > JumpMs) { view = after; return; }
        view += advance;
        double fix = (after - view) * (1 - Math.Exp(-advance / SmoothMs));
        view += Math.Max(fix, -advance * (1 - MinAdvance));
    }
}
