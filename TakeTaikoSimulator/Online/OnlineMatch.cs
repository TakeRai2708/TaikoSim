using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Online;

// 演奏画面・結果画面から見た「オンラインの試合」（1対1対戦も、ルームのみんなで演奏も同じ形）
//   通信は裏のタスクが持つ。画面のスレッドは、ここで値を渡し・受け取るだけ
internal interface IOnlineMatch
{
    // 開始時刻になったか（それまで演奏画面は時計を止めて待つ）
    bool Started { get; }
    // 読み込みが終わった（ms：読み込み画面の幕を開けられるまでの残り。全員分がそろったら、開ける時刻が決まる。12/23）
    void Loaded(int ms) { }
    // 幕を開けるまでの残り（ミリ秒）。まだ決まっていなければ無限大、待たなくてよければ 0
    double OpensInMs => 0;
    // 開始の時刻から、もうどれだけたったか（ミリ秒）。知らせが届くのが遅れて出おくれた分を、演奏画面が取りもどすのに使う（12/24）
    double LateMs => 0;
    // 上の帯に出す文（相手を待っています・開始まで3秒・勝利 など）
    string Status { get; }
    bool ShowsRank => false;   // Status が「現在 ○位」「段位に挑戦中」など、演奏中ずっと出る文のとき
    // 相手の様子（順位表・相手のゲージ表示に使う）
    IReadOnlyList<MatchRival> Rivals { get; }
    void Report(MatchStats stats);
    // くわしい中身も送る（ルームのみんなで演奏だけ。1対1対戦では使わない）
    void Report(MatchStats stats, MatchDetail detail) => Report(stats);
    void Finish(MatchStats stats);
    // バトンタッチ演奏なら、その通信（ほかは null。12/22）
    BatonLink? Baton => null;
    // 途中でやめた（Esc・画面を離れた）
    void Leave();
    // 結果画面・途中退出のあとに戻る画面
    Scene ReturnScene();
}
