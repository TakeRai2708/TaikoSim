// 本体の Release ビルド後に dotnet run --project tools/fast-check -c Release
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Scenes;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

var hold = new EscapeHold();
Check(hold.Update(false, true, true, true, 0) == EscapeAction.Back &&
      hold.Update(false, true, false, true, 5) == EscapeAction.None, "OFF は押した瞬間だけ戻る");
Check(hold.Update(true, true, true, true, 6) == EscapeAction.None &&
      hold.Update(true, true, false, false, 8.99) == EscapeAction.Back &&
      hold.Update(true, true, false, false, 9) == EscapeAction.None, "短押しは離したときだけ戻る");
Check(hold.Update(true, true, true, false, 10) == EscapeAction.Back, "同じフレームで押して離す");
hold.Update(true, true, true, true, 11);
Check(hold.Update(true, true, false, true, 13.999) == EscapeAction.None &&
      hold.Update(true, true, false, true, 14) == EscapeAction.Quit &&
      hold.Update(true, true, false, true, 15) == EscapeAction.None &&
      hold.Update(true, true, false, false, 16) == EscapeAction.None, "3秒で一度だけ終了");
hold.Update(true, true, true, true, 17);
hold.Update(true, false, false, true, 18);
Check(hold.Update(true, true, false, true, 21) == EscapeAction.None &&
      hold.Update(true, true, false, false, 22) == EscapeAction.None, "フォーカスを失ったら解除");

Check(!SceneManager.SkipTransitions, "初期値 OFF");
ConfigManager.Game.DopagakiMode = true;
Check(ConfigManager.Copy(ConfigManager.Game).DopagakiMode, "設定の JSON 往復");
var first = new Probe();
SceneManager.Simple(first);
Check(!SceneManager.IsBlocking && first.Entries == 0, "フェード省略、フレーム境界まで予約");
SceneManager.ApplyChange();
var play = new Probe();
SceneManager.ToPlayWithLoading(play, "", "");
SceneManager.ApplyChange();
Check(first.Entries == 1 && first.Exits == 1 && play.Entries == 1 && !SceneManager.IsBlocking, "演奏の準備と片付け");
var dan = new Probe();
SceneManager.ToDanPlay(dan, null!);
SceneManager.ApplyChange();
Check(play.Exits == 1 && dan.Entries == 1 && !SceneManager.IsBlocking, "段位への移行");
ConfigManager.Game.DopagakiMode = false;
SceneManager.Simple(new Probe());
SceneManager.ApplyChange();
Check(SceneManager.IsBlocking && dan.Exits == 0, "OFF でフェード復帰");

sealed class Probe : Scene
{
    public int Entries, Exits;
    public override void Enter() => Entries++;
    public override void Exit() => Exits++;
    public override void Draw() { }
}
