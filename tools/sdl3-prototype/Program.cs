using System.Diagnostics;
using System.Globalization;
using Raylib_cs;

// 使い方は README.md。1回の起動で、片方の方式を1つだけ測る
string root = Environment.GetEnvironmentVariable("TAKE_ROOT") ?? throw new Exception("TAKE_ROOT がありません");
string game = Path.Combine(root, "TakeTaikoSimulator"), work = Path.Combine(root, "work/sdl3-prototype");
Sdl.Library = Path.Combine(work, "sdk/SDL3.framework/SDL3");
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string command = args[0];
if (command == "compare") return Compare(args[1]);
bool sdl = args[1] == "sdl"; float scale = float.Parse(args[2]);
Pace pace = args.Length > 3 ? Enum.Parse<Pace>(args[3]) : Pace.Uncapped; uint inFlight = args.Length > 4 ? uint.Parse(args[4]) : 2;
double Now() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
using ICanvas c = sdl ? new SdlCanvas(scale, pace, inFlight) : new RaylibCanvas(scale, pace, game);
var scene = new TestScene(c, scale, game);

if (command == "shot")
{
    c.Begin(); scene.Draw(1.234f, 12, 12); c.End(false); byte[] data = c.Read();
    File.WriteAllBytes(Path.Combine(work, $"{args[1]}-{scale}.rgba"), data); Console.WriteLine($"{c.Name} {data.Length} bytes");
}
else if (command == "bench")   // 画面には出さずに描く。最後に1回だけ読み出して、GPU が終わるのを待つ
{
    foreach (var (notes, labels) in new[] { (30, 0), (30, 60), (2000, 0), (2000, 300) })
    {
        const int Frames = 300;
        for (int i = 0; i < 60; i++) { c.Begin(); scene.Draw(i / 60f, notes, labels); c.End(false); }
        c.Read();
        var cpu = new double[Frames]; double start = Now(); TimeSpan used = Process.GetCurrentProcess().TotalProcessorTime;
        for (int i = 0; i < Frames; i++) { double a = Now(); c.Begin(); scene.Draw(i / 60f, notes, labels); c.End(false); cpu[i] = (Now() - a) * 1000; }
        c.Read(); double total = (Now() - start) * 1000 / Frames, process = (Process.GetCurrentProcess().TotalProcessorTime - used).TotalMilliseconds / Frames; Array.Sort(cpu);
        Console.WriteLine($"{c.Name,-18} 音符{notes,5} 文字列{labels,4}  1枚 {total:0.000} ms  作る側(中央) {cpu[Frames / 2]:0.000} ms  CPU合計 {process:0.000} ms  切替 {c.Draws}");
    }
}
else if (command == "pace")   // 画面に出して、間隔とキーの遅れを測る
{
    double seconds = args.Length > 5 ? double.Parse(args[5]) : 10; int hz = 60;
    var posted = new System.Collections.Concurrent.ConcurrentQueue<double>(); Ns.Prepare(); bool stop = false;
    for (int i = 0; i < 60; i++) { c.Begin(); scene.Draw(0, 30, 10); c.End(true); c.PollKeys([]); }
    var keys = new Thread(() => { var r = new Random(1); while (!stop) { Thread.Sleep(r.Next(40, 75)); double at = Now(); posted.Enqueue(at); Ns.Press(at); } }) { IsBackground = true };
    keys.Start();
    var times = new List<double>(); var seen = new List<double>(); var sent = new List<double>(); var error = new List<double>(); var waiting = new List<double>(); var stamps = new List<double>();
    double start = Now(), t = start; int lost = 0;
    while (t - start < seconds)
    {
        c.Begin(); t = Now(); times.Add(t);          // SDL3 はここまでに順番待ちが終わっている
        stamps.Clear(); int n = c.PollKeys(stamps); double got = Now();
        for (int i = 0; i < n; i++) { if (!posted.TryDequeue(out double at)) { lost++; continue; } seen.Add((got - at) * 1000); waiting.Add(at); if (i < stamps.Count) error.Add((stamps[i] - at) * 1000); }
        scene.Draw((float)(t - start), 30, 10); c.End(true); double done = Now();
        foreach (double at in waiting) sent.Add((done - at) * 1000); waiting.Clear();
    }
    stop = true; keys.Join();
    var gaps = times.Zip(times.Skip(1), (a, b) => (b - a) * 1000).ToList();
    // 画面の更新1回（1/60秒）ごとに、新しい絵が何枚用意されたか。0枚＝同じ絵が2回、2枚＝1枚飛ぶ
    var buckets = times.GroupBy(x => (int)Math.Floor((x - start) * hz)).ToDictionary(x => x.Key, x => x.Count()); int last = (int)(seconds * hz) - 1;
    int empty = Enumerable.Range(0, last).Count(i => !buckets.ContainsKey(i)), twice = Enumerable.Range(0, last).Count(i => buckets.GetValueOrDefault(i) >= 2);
    string Line(List<double> v) { if (v.Count == 0) return "-"; v.Sort(); return $"中央 {v[v.Count / 2]:0.00} / 99% {v[(int)(v.Count * .99)]:0.00} / 最大 {v[^1]:0.00}"; }
    double mean = gaps.Average(), sd = Math.Sqrt(gaps.Average(g => (g - mean) * (g - mean)));
    Console.WriteLine($"{c.Name} {pace} 先送り{inFlight}  {1000 / mean:0.0} FPS  ばらつき(標準偏差) {sd:0.00} ms  間隔 {Line(gaps)}  更新{last}回中 絵なし {empty}・2枚以上 {twice}");
    Console.WriteLine($"   キー {seen.Count}回(合わない {lost})  受け取るまで {Line(seen)}  絵を送るまで {Line(sent)}  時刻のずれ {Line(error)}  (ms)");
}
return 0;

int Compare(string s)
{
    float k = float.Parse(s); int w = (int)(1920 * k), h = (int)(1080 * k);
    byte[] a = File.ReadAllBytes(Path.Combine(work, $"raylib-{s}.rgba")), b = File.ReadAllBytes(Path.Combine(work, $"sdl-{s}.rgba")); var diff = new byte[a.Length];
    int[] hist = new int[256]; long sum = 0; int worst = 0, worstAt = 0;
    for (int i = 0; i < a.Length; i += 4)
    {
        int d = 0; for (int j = 0; j < 3; j++) { int e = Math.Abs(a[i + j] - b[i + j]); d = Math.Max(d, e); sum += e; diff[i + j] = (byte)Math.Min(255, e * 32); }
        diff[i + 3] = 255; hist[d]++; if (d > worst) { worst = d; worstAt = i / 4; }
    }
    int all = w * h; Console.WriteLine($"{w}x{h}  完全に同じ {hist[0] * 100.0 / all:0.000}%  差1以下 {(hist[0] + hist[1]) * 100.0 / all:0.0000}%  差3以上 {hist.Skip(3).Sum()} 画素  差9以上 {hist.Skip(9).Sum()} 画素  最大 {worst}（{worstAt % w},{worstAt / w}）  平均 {sum / (all * 3.0):0.0000}");
    foreach (var (name, data) in new[] { ("raylib", a), ("sdl", b), ("diff-x32", diff) }) unsafe { for (int i = 3; i < data.Length; i += 4) data[i] = 255; fixed (byte* p = data) Raylib.ExportImage(new Image { Data = p, Width = w, Height = h, Mipmaps = 1, Format = PixelFormat.UncompressedR8G8B8A8 }, Path.Combine(work, $"{name}-{s}.png")); }
    return 0;
}
