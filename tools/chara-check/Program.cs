using Raylib_cs;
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
// 12/20：巻物の見え方を TaikøNauts の録画（60fps）のコマに合わせた。f は出てからのコマ、left は残りのコマ（全部で106）
(int Row, float Paper, float Text) At(int f) => PlayEffects.MilestoneLook(f / 60f);
Check(At(0) is (0, 0.5f, 0f), "0コマ目：閉じた巻物が半分の濃さ");
Check(At(1) is (0, 1f, 0f), "1コマ目：閉じた巻物");
Check(At(2).Row == 2 && At(2).Text == 0f, "2コマ目：開く（数字はまだ）");
Check(At(6).Text > 0f && At(6).Text < 0.3f && At(11).Text == 1f, "6〜11コマ：数字が現れる");
Check(At(106 - 15).Text == 1f && At(106 - 12).Text > 0f && At(106 - 11).Text == 0f, "終わりの15〜11コマ前：数字が消える");
Check(At(106 - 5).Row == 2 && At(106 - 4).Row == 0, "終わりの4コマ前：閉じる");
Check(At(106 - 1).Paper is > 0f and < 0.5f && At(106).Paper == 0f, "最後：透明になって消える");
// 12/20：「どちらの太鼓で」のどんちゃん。収まるキャラはそのまま、下寄りのキャラは上へ、大きすぎるキャラは小さく
Check(EntryScene.SideCharaPlace(null) == (554f, 76f, 1.02f), "中身が分からないときは今までどおり");
Check(EntryScene.SideCharaPlace(new Rectangle(100, 100, 400, 300)) == (554f, 76f, 1.02f), "収まるキャラは動かさない");
var low = EntryScene.SideCharaPlace(new Rectangle(200, 283, 430, 280));   // スクショのキャラ：下の端が y≈650（名札に隠れる）
Check(low.X == 554f && low.Scale == 1.02f && MathF.Abs(low.Y + (283 + 280) * 1.02f - 590f) < 0.01f
    && low.Y + 283 * 1.02f >= 185f, "下寄りのキャラは名札の上まで上げる");
var big = EntryScene.SideCharaPlace(new Rectangle(0, 50, 820, 549));
Check(big.Scale < 1.02f && MathF.Abs(big.Y + 50 * big.Scale - 185f) < 0.01f && MathF.Abs(big.Y + 599 * big.Scale - 590f) < 0.01f
    && MathF.Abs(big.X + 410 * big.Scale - (554f + 410 * 1.02f)) < 0.01f, "大きすぎるキャラは真ん中を保って小さく");
effects.SetCombo(10100);
effects.Reset();
effects.SetCombo(1000, carryOver: true);
Check(effects.VisibleMilestone == 0, "リセット・引き継ぎで非表示");
Console.WriteLine($"PASS: {checks} animation and combo checks");
