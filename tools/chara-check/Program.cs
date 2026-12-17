// 本体の Release ビルド後、dotnet run -c Release --project tools/chara-check
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Scenes;

int checks = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    checks++;
}

foreach (var (source, seconds, expected) in new[] {
    (236, 1d, 60), (60, 1d, 60), (471, 2d, 120), (30, 1d, 30),
    (175, 175 / 60d, 175), (100, .2, 12), (1, .5, 1) })
{
    var seen = new HashSet<int>();
    for (int k = 0; k < expected; k++)
    {
        var frames = CharaFrames.At(source, seconds, (double)k / expected);
        Check(frames.Steps == expected, "コマ数");
        Check(seen.Add(frames.Frame(0)), "同じコマの重複");
        for (int offset = 0; offset <= 10; offset++)
        {
            int next = (k + offset) % expected;
            Check(frames.Frame(offset) == next * source / expected, "先読みと表示の一致");
        }
    }
}
Check(CharaFrames.At(67, .36, 1, true).Frame(0) == 66, "選曲ジャンプの停止位置");
Check(CharaFrames.At(80, .2, 1, true).Frame(5) == 79, "風船の最後で停止");
Check(CharaFrames.At(471, double.PositiveInfinity, 0).Frame(0) == 0, "BPM 0");

var effects = new PlayEffects(619.5f, 389);
var milestones = new List<int>();
effects.ComboMilestone += milestones.Add;
for (int i = 1; i <= 1200; i++) effects.SetCombo(i);
Check(milestones.SequenceEqual(new[] { 50 }.Concat(Enumerable.Range(1, 12).Select(n => n * 100))), "節目");
effects.SetCombo(1200);
effects.Reset();
effects.SetCombo(1200, carryOver: true);
Check(milestones.Count == 13, "重複・段位の引き継ぎ");
effects.SetCombo(0);
for (int i = 1; i <= 50; i++) effects.SetCombo(i);
Check(milestones.Count == 14 && milestones[^1] == 50, "切れた後の再到達");
foreach (int n in new[] { 50, 100, 200, 900, 1000, 1100, 1200, 10000 })
{
    effects.Reset();
    effects.SetCombo(n);
    effects.SetCombo(n + 1);
    Check(effects.VisibleMilestone == n, $"巻物の値を保持 {n}");
    effects.Update(1.6f);
    Check(effects.VisibleMilestone == n, "表示中");
    effects.Update(0.21f);
    Check(effects.VisibleMilestone == 0, "終了");
}
effects.SetCombo(10100);
effects.Reset();
effects.SetCombo(1000, carryOver: true);
Check(effects.VisibleMilestone == 0, "リセット・引き継ぎで非表示");
Console.WriteLine($"PASS: {checks} animation and combo checks");
