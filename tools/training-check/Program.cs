using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Configs;
using Raylib_cs;

int passed = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    passed++;
}
void Near(double actual, double expected, string message) => Check(Math.Abs(actual - expected) < 0.01, $"{message}: {actual} != {expected}");

// 実際のTJAパーサーを通す。BPM変更・変拍子・DELAY・非表示小節線・OFFSETを含む。
string path = Path.Combine(Path.GetTempPath(), $"training-{Guid.NewGuid():N}.tja");
try
{
    File.WriteAllText(path, """
        TITLE:特訓テスト
        BPM:120
        OFFSET:1
        COURSE:Oni
        LEVEL:3
        #START
        1000,
        #BPMCHANGE 240
        #MEASURE 3/4
        #BARLINEOFF
        100,
        #DELAY 0.5
        #BARLINEON
        100,
        #END
        """);
    Course course = TjaParser.Load(path).Courses[0];
    var timeline = new TrainingTimeline(course);
    Check(timeline.Count == 3, "非表示小節線も含めて3小節");
    Near(timeline[0], -1000, "OFFSETで曲より前に始まる小節");
    Near(timeline[1], 1000, "120BPMの4拍後");
    Near(timeline[2], 2250, "240BPMの3拍とDELAY");
    Check(timeline.At(1200) == 1, "小節途中の番号");
    Check(timeline.Move(1200, -1) == 0, "前の小節");
    Check(timeline.Move(1200, 1) == 2, "次の小節");
    Check(timeline.Move(-1000, -1) == 0, "先頭を越えない");
    Check(timeline.Move(99999, 1) == 2, "末尾を越えない");
    Near(timeline[99], 2250, "末尾の安全な参照");
    Near(timeline[-99], -1000, "先頭の安全な参照");
    Near(timeline.LeadInStart(2), -1000, "選択小節の2小節前に戻る");
    Near(timeline.LeadInStart(1), -1000, "2小節未満なら先頭まで戻る");
    Near(timeline.LeadInStart(0), -1000, "先頭小節を選択した場合");
    var fourBars = new Course();
    foreach (double time in new[] { 0d, 2000d, 3250d, 4800d })
        fourBars.BarLines.Add(new BarLine { TimeMs = time });
    Near(new TrainingTimeline(fourBars).LeadInStart(3), 2000, "変拍子でも実際の2小節前の位置を使う");
    for (int i = 5; i <= 10; i++)
    {
        timeline.SetSpeed(i);
        Near(timeline.Rate, i / 10.0, "0.1刻みの速度");
    }
    timeline.SetSpeed(0); Near(timeline.Rate, 0.5, "速度の下限");
    timeline.SetSpeed(20); Near(timeline.Rate, 1, "速度の上限");

    course.BarLines.Add(new BarLine { TimeMs = 1000, Branch = BranchType.Expert });
    course.BarLines.Add(new BarLine { TimeMs = 1000, Branch = BranchType.Master });
    course.BarLines.Add(new BarLine { TimeMs = 1000, Branch = BranchType.Normal });
    Check(new TrainingTimeline(course).Count == 3, "分岐の同じ小節を重複させない");
    var empty = new TrainingTimeline(new Course());
    Check(empty.Count == 1 && empty[0] == 0 && empty.Move(0, 1) == 0, "空の譜面");
}
finally { File.Delete(path); }

static long Ticks(double ms) => (long)Math.Round(ms * System.Diagnostics.Stopwatch.Frequency / 1000);
// コマごとにまとめて取り出すとき：押した時刻 → 取り出した時刻（コマの終わり）。残った打の数と、いちばん長く待った時間を返す
static (int Kept, double Wait) Keep(IEnumerable<double> presses, double fps)
{
    var scheduler = new DrumInputScheduler();
    double frame = 1000 / fps, wait = 0;
    int kept = 0;
    foreach (double ms in presses)
    {
        double captured = Math.Ceiling(ms / frame) * frame;
        if (scheduler.Enqueue(new DrumInputEvent(DrumPart.LeftDon, KeyboardKey.D, captured, Ticks(captured), null), InputTimingMode.HighPrecision, true)) kept++;
    }
    scheduler.ProcessReady(double.MaxValue, hit => wait = Math.Max(wait, hit.JudgeGameMs - hit.Input.EventGameMs));
    return (kept, wait);
}
foreach (double fps in new[] { 30.0, 60, 100, 125, 144, 165, 240, 1000 })
{
    // 1キーずつの連打（毎秒40・50・58打）は、どのFPS・どのずれ方でも1打も捨てない
    int lost = 0;
    foreach (double rate in new[] { 40.0, 50, 58 })
        for (double from = 0.1; from < 40; from += 1.7)
            lost += 200 - Keep(Enumerable.Range(0, 200).Select(i => from + i * 1000 / rate), fps).Kept;
    Check(lost == 0, $"60打制限：{fps}FPS で正しい打を捨てない（{lost}打）");
    // 8本指の連打（左手4本・右手4本を交互に落とす。12/25 たけらい「連打絶望的にはいらない」）：毎秒56打なら全部数える
    var (eight, _) = Keep(Enumerable.Range(0, 70).SelectMany(i => Enumerable.Range(0, 4).Select(k => 3.3 + i * 1000 / 14.0 + k * 3)), fps);
    Check(eight == 280, $"60打制限：{fps}FPS で8本指の連打を全部数える（{eight}/280）");
    // 毎秒80打：約60打/秒で頭打ち。遅れは0.1秒まで
    var (over, wait) = Keep(Enumerable.Range(0, 100).SelectMany(i => Enumerable.Range(0, 4).Select(k => 3.3 + i * 1000 / 20.0 + k * 3)), fps);
    Check(over is >= 295 and <= 310 && wait <= 100.01, $"60打制限：{fps}FPS で毎秒80打（{over}打・遅れ {wait:0}ms）");
}
// 太鼓に使える記号キーも、Windows の時刻と対応する（日本語・英語の配列とも、キーの場所で決まる）
var mapKey = typeof(WindowsKeyEvent).Assembly.GetType("TakeTaikoSimulator.Input.WindowsKeyCapture")!
    .GetMethod("MapKey", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
foreach (var (vk, scan, key) in new (uint, uint, KeyboardKey)[] { (0xBA, 0x27, KeyboardKey.Semicolon), (0xBB, 0x27, KeyboardKey.Semicolon),
    (0xBC, 0x33, KeyboardKey.Comma), (0xBE, 0x34, KeyboardKey.Period), (0xBF, 0x35, KeyboardKey.Slash), (0x44, 0x20, KeyboardKey.D) })
    Check(Equals(mapKey.Invoke(null, [vk, scan, false]), key), $"キーの対応：{key}");
// 0.5倍でも2.0倍でも、実時間の60Hz枠は16.67ms。通常1倍の動作も変わらないことを確かめる。
foreach (double rate in new[] { 0.5, 0.7, 1.0, 1.5, 2.0 })
{
    var scheduler = new DrumInputScheduler();
    var results = new List<ScheduledDrumHit>();
    var input = new DrumInputEvent(DrumPart.LeftDon, KeyboardKey.D, 0, 0, null);
    // 枠（実時間で16.67ms）に入りきらない打は、次の枠へ。0.1秒待っても空かない分だけ捨てる
    bool Press(double realMs) => scheduler.Enqueue(input with { EventGameMs = realMs * rate, CollectedAt = Ticks(realMs) }, InputTimingMode.HighPrecision, true, rate);
    Check(Enumerable.Range(0, 8).Count(_ => Press(0)) == 7 && Press(50), "60打制限：待てるのは6枠まで");
    scheduler.ProcessReady(1000, results.Add);
    Check(results.Count == 8 && results.Select((r, i) => Math.Abs(r.JudgeGameMs / rate - i * 1000.0 / 60) < 0.001).All(ok => ok), "60打制限：16.67msごとに並ぶ");
    results.Clear();
    Check(Press(5000), "60打制限：間があけば遅れない");
    scheduler.ProcessReady(5000 * rate, results.Add);
    Check(results.Count == 1 && scheduler.PendingCount == 0, "60打制限：間があけば、押した時刻で判定する");
    // 制限なしなら、同時押しも全部通る
    scheduler.Reset(); results.Clear();
    for (int k = 0; k < 4; k++) scheduler.Enqueue(input, InputTimingMode.HighPrecision, false, rate);
    scheduler.ProcessReady(0, results.Add);
    Check(results.Count == 4, "制限なし：打鍵を落とさない");
    scheduler.Reset(); results.Clear();
    scheduler.Enqueue(input with { EventGameMs = 1 }, InputTimingMode.Compatible60Hz, false, rate);
    scheduler.ProcessReady(0, results.Add);
    Check(results.Count == 0, "入力の予定時刻より前は判定しない");
    scheduler.ProcessReady(100, results.Add);
    Near(results[0].JudgeGameMs, 1000.0 / 60 * rate, "60Hz互換の譜面時刻");
    scheduler.Reset();
    scheduler.Enqueue(input, InputTimingMode.HighPrecision, true, rate);
    scheduler.Reset();
    Check(scheduler.PendingCount == 0, "一時停止時に待機打鍵を消せる");
}
Console.WriteLine($"PASS: {passed} checks (TJA measures, boundaries, speed, input timing)");

var keys = new KeyConfig();
keys.SystemKeys.Remove(SystemAction.TrainingPause);
keys.Fix();
Check(keys.SystemKeys[SystemAction.TrainingPause] == KeyboardKey.Space, "旧設定に一時停止の初期値を補う");
Check(keys.TrySetSystemKey(SystemAction.TrainingPause, KeyboardKey.K, out _), "一時停止を変更できる");
Check(!keys.TrySetSystemKey(SystemAction.TrainingNextBar, KeyboardKey.K, out _), "重複キーを拒否する");
Check(!keys.TrySetSystemKey(SystemAction.TrainingPause, KeyboardKey.Escape, out _), "Escを予約する");
var json = System.Text.Json.JsonSerializer.Serialize(keys, TrainingJsonContext.Default.KeyConfig);
var restored = System.Text.Json.JsonSerializer.Deserialize(json, TrainingJsonContext.Default.KeyConfig)!;
Check(restored.SystemKeys[SystemAction.TrainingPause] == KeyboardKey.K, "変更したキーがJSON保存・復元できる");
// 特訓の文字キー（Q・E・P・L・M）は、太鼓のキーにゆずる。ほかのシステムキーはゆずらない
Check(keys.SystemKeys[SystemAction.TrainingPreviousSection] == KeyboardKey.Q && keys.SystemKeys[SystemAction.TrainingMenu] == KeyboardKey.M, "足したキーの初期値");
Check(keys.TryAddDrumKey(DrumPart.LeftKa, KeyboardKey.E, out _) && keys.DrumKeys[DrumPart.LeftKa].Contains(KeyboardKey.E), "太鼓に E を入れられる");
Check(keys.SystemKeys[SystemAction.TrainingNextSection] is not (KeyboardKey.E or KeyboardKey.Null), "ゆずったキーは空いているキーへ移る");
Check(keys.SystemKeys.Values.Distinct().Count() == keys.SystemKeys.Count, "移した後もキーが重ならない");
Check(!keys.TryAddDrumKey(DrumPart.LeftKa, KeyboardKey.Left, out _), "矢印は今までどおり太鼓に入れられない");
Console.WriteLine($"PASS: {passed} checks including training key configuration");

// ジャンプポイントと区間演奏
var section = new TrainingSection();
Check(!section.Toggle() && !section.Enabled, "区間が無いのにオンにならない");
section.Pick(12);
Check(section.PickingEnd && !section.Ready, "1回目は開始だけ");
section.Pick(9);
Check(section.Start == 9 && section.End == 12 && section.Enabled, "逆に選んでも開始〜終わりの順になり、オンになる");
Check(section.Contains(9) && section.Contains(12) && !section.Contains(8) && !section.Contains(13), "両端の小節を含む");
Check(section.StartFrom(3) == 9 && section.StartFrom(11) == 11 && section.StartFrom(20) == 9, "区間の外から始めたら開始へ");
section.Toggle();
Check(section.Ready && section.StartFrom(3) == 3, "オフにしても区間は残り、好きな所から始められる");
section.Pick(5);
Check(section.Start == 5 && section.End == null && !section.Enabled, "選び直し");
section.Pick(5);
Check(section.Start == 5 && section.End == 5 && section.Enabled, "1小節だけの区間");
section.Clear();
Check(section.Start == null && !section.Ready, "消す");
Check(TrainingSection.MoveDivision(0, 25, 1) == 5 && TrainingSection.MoveDivision(7, 25, -1) == 5 && TrainingSection.MoveDivision(5, 25, -1) == 0, "5つの区間を行き来する");
Check(TrainingSection.MoveDivision(24, 25, 1) == 24 && TrainingSection.MoveDivision(0, 25, -1) == 0, "端で止まる");
for (int count = 1; count < 80; count++)
{
    int at = 0;
    for (int i = 0; i < 9; i++) { int next = TrainingSection.MoveDivision(at, count, 1); Check(next >= at && next < count, "短い譜面でもはみ出さない"); at = next; }
    Check(at == count - 1, "すすみ続けると最後の小節");
}
var bars = new Course { EndTimeMs = 6000 };
foreach (double time in new[] { 0d, 2000d, 3000d }) bars.BarLines.Add(new BarLine { TimeMs = time });
bars.Notes.Add(new Note { TimeMs = 6500 });
var flow = new TrainingTimeline(bars);
Near(flow.EndOf(0), 2000, "小節の終わりは次の小節線");
Near(flow.EndOf(2), 6500, "最後の小節の終わりは譜面の終わり");
Near(flow.PositionOf(1000), 0.5, "小節の真ん中");
Near(flow.PositionOf(2750), 1.75, "短い小節でも割合で決まる");
Near(flow.PositionOf(99999), 3, "終わりの先は最後の小節の端");
Console.WriteLine($"PASS: {passed} checks including practice section and chart overview");

var motion = new TrainingScrollMotion();
motion.Reset(0);
motion.MoveFrom(0, 2000);
motion.Update(0.12f);
Check(motion.Position > 1500 && motion.Position < 2000, "前半で大きく進むイージング");
motion.Update(0.12f);
Near(motion.Position, 2000, "移動先に止まる");
Check(motion.Repeat(1, 0) == 1, "押し始めに1小節");
Check(motion.Repeat(1, 0.3f) == 0, "長押し開始前は連続移動しない");
Check(motion.Repeat(1, 0.2f) == 1, "低速の連続移動");
motion.Repeat(1, 1.0f);
Check(motion.Repeat(1, 0.21f) >= 2, "1.5秒以降は加速");
Check(motion.Repeat(0, 0) == 0, "離すと停止");
Check(motion.Repeat(-1, 0) == -1, "反対方向は押し始めから");
motion.Reset(12);
Near(motion.Position, 12, "再開前に表示と論理位置をそろえる");
Console.WriteLine($"PASS: {passed} checks including eased scrolling and hold repeat");

// 12/28：コード全体の見直しで直した所
{
    var hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
    var game = typeof(GameConfig).Assembly;
    // 演奏速度で選べる速さは、全部そのまま曲の速さにできる（上限が1.0倍で、1.1〜2.0倍が元の速さのままだった）
    var song = game.GetType("TakeTaikoSimulator.Audio.Song")!;
    double Limit(string name) => (double?)song.GetField(name, hidden)?.GetRawConstantValue() ?? 1.0;
    foreach (float speed in GameConfig.PlaySpeeds)
        Check(speed >= Limit("MinRate") - 0.001 && speed <= Limit("MaxRate") + 0.001, $"演奏速度 {speed} 倍で曲を鳴らせる");

    // 「#」だけの行は、音符に数えない
    string Body(string extra) => $"TITLE:a\nBPM:120\nCOURSE:Oni\nLEVEL:1\n#START\n10{extra}00,\n#END\n";
    string odd = Path.Combine(Path.GetTempPath(), $"odd-{Guid.NewGuid():N}.tja");
    try
    {
        File.WriteAllText(odd, Body("")); double plain = TjaParser.Load(odd).Courses[0].BarLines.Count;
        File.WriteAllText(odd, "TITLE:a\nBPM:120\nCOURSE:Oni\nLEVEL:1\n#START\n1010\n#\n1010,\n#END\n");
        Course c = TjaParser.Load(odd).Courses[0];
        Check(plain == 1 && c.Notes.Count == 4, "音符は4つ");
        Near(c.Notes[1].TimeMs - c.Notes[0].TimeMs, 500, "# だけの行があっても、音符の間がずれない");
    }
    finally { File.Delete(odd); }

    // 更新が途中で止まった印：修復したら「済み」になり、次から起動できる
    var update = game.GetType("TakeTaikoSimulator.Updates.StartupUpdate")!;
    string root = Path.Combine(Path.GetTempPath(), $"update-{Guid.NewGuid():N}"), stage = Path.Combine(root, "temp", "TakeTaikoUpdate-" + Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(stage); Directory.CreateDirectory(Path.Combine(root, "temp", "ほかのフォルダ"));
        File.WriteAllText(Path.Combine(stage, "applying"), ""); File.WriteAllText(Path.Combine(root, "temp", "ほかのフォルダ", "applying"), "");
        bool Stopped() => (bool)update.GetMethod("HasInterruptedUpdate", hidden)!.Invoke(null, [root])!;
        Check(Stopped(), "止まった更新が分かる");
        update.GetMethod("ClearInterrupted", hidden)!.Invoke(null, [root]);
        Check(!Stopped() && File.Exists(Path.Combine(stage, "completed")), "修復したら、起動できる");
        Check(File.Exists(Path.Combine(root, "temp", "ほかのフォルダ", "applying")), "関係ないフォルダは、さわらない");
        update.GetMethod("CleanCompletedUpdates", hidden)!.Invoke(null, [root]);
        Check(!Directory.Exists(stage) && Directory.Exists(Path.Combine(root, "temp", "ほかのフォルダ")), "次の起動で片づく");
    }
    finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

    // 記録のファイルで addedPlays が null でも、読んだあとに落ちない
    var history = game.GetType("TakeTaikoSimulator.Charts.SongHistory")!;
    object file = history.GetMethod("Parse", hidden)!.Invoke(null, ["{\"AddedPlays\":null,\"addedPlays\":null}"])!;
    Check(file.GetType().GetProperty("AddedPlays")!.GetValue(file) != null, "addedPlays が null");
}
// 12/28 夜：全部のコードを読み直して、直した所
{
    var all = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
    var game = typeof(GameConfig).Assembly;
    Type Of(string name) => game.GetType("TakeTaikoSimulator." + name, true)!;
    // 設定で音量を変えたら、鳴っている BGM にもかける画面か（段位の2つだけ抜けていた）
    foreach (string name in new[] { "DanSelectScene", "DanResultScene" })
        Check(Of("Scenes." + name).GetMethod("ApplyVolume", all)!.DeclaringType!.Name == name, $"{name} の BGM も音量に合わせる");
    // 手で書き換えて null になった設定でも、起動できる
    var broken = new KeyConfig { DrumKeys = null!, SystemKeys = null! };
    broken.Fix();
    Check(broken.DrumKeys.Count == 8 && broken.SystemKeys[SystemAction.Settings] == KeyboardKey.F1, "キー設定が null でも初期値になる");
    broken.DrumKeys[DrumPart.LeftDon] = [KeyboardKey.F];
    var presets = new PresetConfig { Keys = [null!, new KeyPreset { Name = "のこす", DrumKeys = new() { [DrumPart.LeftDon] = null!, [DrumPart.RightDon] = [KeyboardKey.J] } }], Audio = null! };
    presets.Fix(new GameConfig(), new SoundConfig(), broken);
    Check(presets.Keys.Count == PresetConfig.Count && presets.Audio.Count == PresetConfig.Count && presets.Keys.All(p => p != null), "プリセットが null でも3つそろう");
    Check(presets.Keys[0] is { Name: "のこす" } kept && kept.DrumKeys[DrumPart.RightDon].Single() == KeyboardKey.J, "読めたプリセットは残す");
    // 曲のキャッシュに欠けた行があっても、ほかの曲は読める
    var list = Of("Charts.SongList");
    string cache = (string)list.GetProperty("CacheFile", all)!.GetValue(null)!;
    byte[]? before = File.Exists(cache) ? File.ReadAllBytes(cache) : null;
    try
    {
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        int version = (int)list.GetField("CacheVersion", all)!.GetRawConstantValue()!;
        File.WriteAllText(cache, "{\"Version\":" + version + """
            ,"Songs":[null,{"Path":null},{"Path":"x/a.tja","Title":null},{"Path":"x/b.tja","Title":"b","Courses":null},{"Path":"x/c.tja","Title":"c","Courses":[null]},{"Path":"x/good.tja","Title":"good","Courses":[]}]}
            """);
        var rows = (System.Collections.IDictionary)list.GetMethod("LoadCache", all)!.Invoke(null, ["", 0])!;
        Check(rows.Count == 1 && rows.Contains("x/good.tja"), "欠けた行だけ読み直す");
    }
    finally { if (before == null) File.Delete(cache); else File.WriteAllBytes(cache, before); }
    // 演奏速度を遅くした演奏だけ、記録に残さない（たけらい「B」）
    foreach (float speed in GameConfig.PlaySpeeds)
    {
        var play = new PlayScene("");
        typeof(PlayScene).GetField("playSpeed", all)!.SetValue(play, (double)speed);
        Check((bool)typeof(PlayScene).GetProperty("SlowPlay", all)!.GetValue(play)! == speed < 1f, $"演奏速度 {speed} の記録");
    }
    // 1回だけの動きが終わったら、次の動きは頭から始まる（長さがちがっても）
    foreach (var (first, then) in new[] { (500, 1000), (1000, 300), (400, 400) })
    {
        var chara = new TakeTaikoSimulator.Graphics.MenuChara();
        chara.PlayThen("a", first, "b", then);
        for (double t = 0; t < first + 5; t += 10) chara.Update(0.01f);
        double at = (double)typeof(TakeTaikoSimulator.Graphics.MenuChara).GetField("clock", all)!.GetValue(chara)!;
        Check(at is >= 0 and < 0.02, $"動きのつなぎ目 {first} → {then}ms：{at * 1000:0}ms から始まった");
    }
    // デバッグ記録を始められなかったら、設定を一度 OFF にするまで、やり直さない
    var run = Of("Diagnostics.LogPaths").GetField("runFolder", all)!;
    object? oldRun = run.GetValue(null);
    string place = Path.Combine(Path.GetTempPath(), $"debuglog-{Guid.NewGuid():N}");
    File.WriteAllText(place, "");
    try
    {
        run.SetValue(null, place);   // ファイルの中にフォルダは作れない
        ConfigManager.Game.DebugLog = true;
        TakeTaikoSimulator.Diagnostics.DebugLog.BeginFrame();
        File.Delete(place);
        TakeTaikoSimulator.Diagnostics.DebugLog.BeginFrame();
        Check(!TakeTaikoSimulator.Diagnostics.DebugLog.Active && !Directory.Exists(place), "記録を始められなかったら、毎フレームやり直さない");
        ConfigManager.Game.DebugLog = false; TakeTaikoSimulator.Diagnostics.DebugLog.BeginFrame();
        ConfigManager.Game.DebugLog = true; TakeTaikoSimulator.Diagnostics.DebugLog.BeginFrame();
        Check(TakeTaikoSimulator.Diagnostics.DebugLog.Active, "OFF → ON で、また始められる");
        ConfigManager.Game.DebugLog = false; TakeTaikoSimulator.Diagnostics.DebugLog.BeginFrame();
        Check(!TakeTaikoSimulator.Diagnostics.DebugLog.Active, "OFF で止まる");
    }
    finally { run.SetValue(null, oldRun); if (File.Exists(place)) File.Delete(place); if (Directory.Exists(place)) Directory.Delete(place, true); }
}
// 太鼓のキーが空の組は使わない（エントリーで下の板をクリックしたとき・前回の続きから始めるとき）
{
    var before = ConfigManager.Key.DrumKeys;
    try
    {
        ConfigManager.Key.DrumKeys = new KeyConfig().DrumKeys;   // 最初の設定：どちらも空
        Check(ConfigManager.Key.UsableKeySet(0) == 0 && ConfigManager.Key.UsableKeySet(1) == 0, "どちらも空なら、はじめの設定で入れる 1P");
        ConfigManager.Key.DrumKeys[DrumPart.LeftDon] = new() { KeyboardKey.F };
        ConfigManager.Key.DrumKeys[DrumPart.LeftKa] = new() { KeyboardKey.D };
        Check(ConfigManager.Key.UsableKeySet(0) == 0 && ConfigManager.Key.UsableKeySet(1) == 0, "2P のキーが空なら、1P のキーを使う");
        ConfigManager.Key.DrumKeys[DrumPart.P2LeftDon] = new() { KeyboardKey.V };
        Check(ConfigManager.Key.UsableKeySet(1) == 0, "2P がドンだけなら、1P のキーを使う");
        ConfigManager.Key.DrumKeys[DrumPart.P2RightKa] = new() { KeyboardKey.M };
        Check(ConfigManager.Key.UsableKeySet(1) == 1 && ConfigManager.Key.UsableKeySet(0) == 0, "2P のキーを入れてあれば、2P のまま");
        for (int i = 0; i < 4; i++) ConfigManager.Key.DrumKeys[(DrumPart)i] = new();
        Check(ConfigManager.Key.UsableKeySet(0) == 1, "1P だけ空なら 2P のキーを使う");
    }
    finally { ConfigManager.Key.DrumKeys = before; }
}
Console.WriteLine($"PASS: {passed} checks including the 12/28 review");

[System.Text.Json.Serialization.JsonSerializable(typeof(KeyConfig))]
internal partial class TrainingJsonContext : System.Text.Json.Serialization.JsonSerializerContext { }
