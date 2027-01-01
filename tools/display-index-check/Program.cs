// 本体の Release ビルド後、dotnet run -c Release --project tools/display-index-check
// 画面を開かず、実際の索引と全件走査を比較する。判定・描画の実機テストは別途必要。
using System.Reflection;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Scenes;

var scene = new PlayScene("");
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
var type = typeof(PlayScene);
var prepare = type.GetMethod("PrepareDisplayIndex", flags)!.CreateDelegate<Action<Course>>(scene);
var lastBar = type.GetMethod("LastBarIndex", flags)!.CreateDelegate<Func<double, int>>(scene);
var getX = type.GetMethod("GetX", flags)!.CreateDelegate<Func<double, double, double, double, float>>(scene);
var balloonX = type.GetMethod("BalloonX", flags)!.CreateDelegate<Func<Note, double, float?>>(scene);
var offscreen = type.GetMethod("Offscreen", flags)!;
var speed = type.GetField("hiSpeed", flags)!;
int size = (int)type.GetField("DisplayBlockSize", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
var random = new Random(42);
int checks = 0;
foreach (int count in new[] { 0, 1, size - 1, size, size + 1, 257 })
foreach (double scroll in new[] { 1, 0, -1, 0.1 })
{
    var course = new Course();
    for (int i = 0; i < count; i++)
    {
        double start = i * 100;
        double bpm = random.Next(60, 400);
        double rate = i % 63 == 0 ? scroll : 1;
        course.Notes.Add(new Note { Type = (NoteType)(i % 8), TimeMs = start, EndTimeMs = start + random.Next(1, 6000), Bpm = bpm, Scroll = rate });
        // 同時刻と時刻の逆転を含む小節線
        course.BarLines.Add(new BarLine { TimeMs = start - i % 3 * 100 - (i % 7 == 0 ? 500 : 0), Bpm = bpm, Scroll = rate });
    }
    prepare(course);
    Array notes = (Array)type.GetField("noteBlocks", flags)!.GetValue(scene)!;
    Array bars = (Array)type.GetField("barBlocks", flags)!.GetValue(scene)!;
    foreach (double time in new double[] { -1000, 0, 300, 600, 35000, 2500, 10000 }.Concat(
        Enumerable.Range(0, 500).Select(_ => (double)random.Next(-5000, count * 100 + 6000))))
    {
        speed.SetValue(scene, random.Next(1, 81) / 10f);
        int expected = course.BarLines.TakeWhile(b => b.TimeMs <= time).Count() - 1;
        if (lastBar(time) != expected) throw new Exception($"小節線の検索結果が不一致 t={time}");
        for (int b = 0; b < notes.Length; b++)
        {
            bool skipNotes = (bool)offscreen.Invoke(scene, [notes.GetValue(b), time, 130f])!;
            bool skipBars = (bool)offscreen.Invoke(scene, [bars.GetValue(b), time, 0f])!;
            for (int i = b * size; i < Math.Min(count, (b + 1) * size); i++)
            {
                var bar = course.BarLines[i];
                if (skipBars && getX(bar.TimeMs, bar.Bpm, bar.Scroll, time) is >= 494 and <= 1920)
                    throw new Exception($"小節線を誤って除外 i={i}, t={time}");
                var n = course.Notes[i];
                // 風船：流れてくる → 判定枠で待つ → 割れないまま時間が過ぎたら、判定枠から流れていく（SCROLL 0 は消える）
                float? place = balloonX(n, time);
                float? want = time < n.TimeMs ? getX(n.TimeMs, n.Bpm, n.Scroll, time) : time < n.EndTimeMs ? 619.5f : n.Scroll == 0 ? null : getX(n.EndTimeMs, n.Bpm, n.Scroll, time);
                if (n.IsBalloon && (place != want || n.Scroll > 0 && time > n.EndTimeMs && !(place < 619.5f))) throw new Exception($"風船の場所 i={i}, t={time}");
                if (!skipNotes || n.IsBalloon && place == null) continue;
                float x = n.IsBalloon ? place!.Value : getX(n.TimeMs, n.Bpm, n.Scroll, time);
                float endX = n.IsRoll ? getX(n.EndTimeMs, n.Bpm, n.Scroll, time) : x;
                if (x - 130 <= 1920 && endX + 130 >= 0)
                    throw new Exception($"音符を誤って除外 i={i}, t={time}");
            }
        }
        checks++;
    }
}
Console.WriteLine($"PASS: {checks} display index checks");
