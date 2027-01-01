using System.Reflection;
// 本体の Release ビルド後に dotnet run --project tools/fast-check -c Release
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Online;
using LeaveAction = TakeTaikoSimulator.Online.RoomLeaveHold.Action;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Audio;
using Raylib_cs;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Scenes;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

// 音符を描く時計は、後ろに戻らない（1/2。12/31 のログの、曲の鳴り始め：34ms 先 → 1コマごとに 10% 直す）
foreach (double frame in new[] { 0.56, 1.0, 4.17, 8.33, 16.67 })
{
    var clock = new ViewClock();
    double now = -100, view = double.NaN, worst = double.MaxValue, real = double.MaxValue, song = double.NaN;
    for (int i = 0; i * frame < 1500; i++)
    {
        double before = now, t = -100 + (i + 1) * frame;
        now += frame;
        if (t > 0) { song = t - 34; now += Math.Abs(song - now) > 50 ? song - now : (song - now) * 0.1; }
        clock.Step(before, frame, now);
        double at = clock.At(now);
        if (i > 0) { worst = Math.Min(worst, at - view); real = Math.Min(real, now - before); }
        view = at;
    }
    Check(worst >= frame * 0.49 && Math.Abs(view - song) < 0.5, $"音符の時計：{1000 / frame:0}fps で戻らず、曲に追いつく（いちばん遅いコマ {worst:+0.00;-0.00}ms。前は {real:+0.00;-0.00}ms）");
}
{
    var clock = new ViewClock();
    clock.Step(0, 8, 8); clock.Step(8, 8, 16);
    Check(clock.At(16) == 16 && clock.At(5000) == 5000, "音符の時計：場所が変わったら、すぐそこを出す");
    clock.Step(5000, 8, 5008);
    Check(clock.At(5008) == 5008, "音符の時計：場所が変わった次のコマも合っている");
    clock.Step(5008, 8, 5016 - 120);   // 音が 120ms 止まった
    Check(clock.At(4896) is > 5008 and < 5016, "音符の時計：大きく引き戻されても、前に進む");
}

// 初回のデータのコピー（12/24）
{
    var paths = typeof(DataPaths);
    var import = paths.GetMethod("ImportLegacy", BindingFlags.Static | BindingFlags.NonPublic)!;
    var progressType = paths.GetNestedType("ImportProgress", BindingFlags.NonPublic)!;
    string root = Directory.CreateTempSubdirectory("taketaiko-import").FullName, from = Path.Combine(root, "old"), to = Path.Combine(root, "new");
    try
    {
        for (int i = 0; i < 300; i++)
        {
            string dir = Directory.CreateDirectory(Path.Combine(from, "Songs", $"曲{i % 40}", "中")).FullName;
            File.WriteAllText(Path.Combine(dir, $"{i}.tja"), new string('a', i));
        }
        foreach (string name in new[] { "Config", "Logs", "Skins" })
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(from, name)).FullName, "a.txt"), "old");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(to, "Skins")).FullName, "a.txt"), "new");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(to, ".take-taiko-import-abc")).FullName, "half"), "x");
        object progress = Activator.CreateInstance(progressType, true)!;
        long Value(string name) => (long)progressType.GetProperty(name)!.GetValue(progress)!;
        Check(import.Invoke(null, [from, to, progress]) == null && Enumerable.Range(0, 300).All(i =>
            new FileInfo(Path.Combine(to, "Songs", $"曲{i % 40}", "中", $"{i}.tja")).Length == i), "初回コピー：曲が全部そろう");
        Check(Value("Copied") == Value("Total") && Value("Total") == 300 * 299 / 2 + 3, "初回コピー：進み具合が 100% で終わる");
        Check((string?)progressType.GetProperty("Stage")!.GetValue(progress) == "曲をコピー中（2 / 2）", "初回コピー：今コピーしているものを知らせる");
        Check(File.ReadAllText(Path.Combine(to, "Config", "a.txt")) == "old" && File.ReadAllText(Path.Combine(to, "Skins", "a.txt")) == "new"
            && !Directory.Exists(Path.Combine(to, "Logs")), "初回コピー：設定は引き継ぎ、今あるスキンは変えず、ログは持ってこない");
        Check(Directory.GetDirectories(to, ".take*").Length == 0 && Directory.GetFiles(Path.Combine(from, "Songs"), "*", SearchOption.AllDirectories).Length == 300,
            "初回コピー：作りかけを片付け、元のデータは残す");
        Directory.Delete(Path.Combine(to, "Songs"), true);
        Check(import.Invoke(null, [from, to, null]) == null && !Directory.Exists(Path.Combine(to, "Songs")), "初回コピー：2回目はしない");
    }
    finally { Directory.Delete(root, true); }
}

// exe に入れてあるファイル（12/24：ランダム選曲の音・もちリーフが、1.1.1 までの ZIP に入っていなかった）
{
    string root = Directory.CreateTempSubdirectory("taketaiko-bundled").FullName;
    try
    {
        string mine = Path.Combine(root, "Assets", "SkinSounds", "A-Style", "Sound", "SongSelect", "RandomStop.ogg");
        File.WriteAllText(Directory.CreateDirectory(Path.GetDirectoryName(mine)!).FullName + "/RandomStop.ogg", "mine");
        DataPaths.WriteBundled(root);
        string source = Path.GetFullPath(Directory.Exists("../TakeTaikoSimulator") ? "../TakeTaikoSimulator" : "../../TakeTaikoSimulator");
        string[] files = new[] { "Assets/SkinSounds", "Global/PuchiChara" }.SelectMany(f => Directory.GetFiles(Path.Combine(source, f), "*", SearchOption.AllDirectories)).ToArray();
        Check(files.Length >= 5 && files.All(f => File.Exists(Path.Combine(root, Path.GetRelativePath(source, f)))), "exe の中のファイルを取り出す");
        Check(File.ReadAllText(mine) == "mine" && files.Where(f => !f.EndsWith("RandomStop.ogg")).All(f =>
            File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, Path.GetRelativePath(source, f))))), "取り出した中身は同じ。もうあるファイルは変えない");

        // exe の横に置くだけのファイルは、自動更新が受け取れる物だけ（ほかの物は ZIP に入らない）
        var allowed = (HashSet<string>)typeof(DataPaths).Assembly.GetType("TakeTaikoSimulator.Updates.UpdatePackage")!
            .GetField("RuntimeFiles", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        string[] lost = System.Xml.Linq.XDocument.Load(Path.Combine(source, "TakeTaikoSimulator.csproj")).Descendants("None")
            .Where(n => n.Attribute("CopyToOutputDirectory") != null || n.Element("CopyToOutputDirectory") != null)
            // macOS だけで入れる物（libbass.dylib など）は Windows の ZIP に入らなくていい
            .Where(n => n.Parent?.Attribute("Condition")?.Value.Contains("!= 'Windows_NT'") != true)
            .Select(n => (n.Attribute("Update") ?? n.Attribute("Include"))!.Value.Replace('\\', '/'))
            .Where(f => !allowed.Contains(f) && !f.StartsWith("HitSounds/") && !f.StartsWith("Skins/TaikoSim-Simple/")).ToArray();
        Check(lost.Length == 0, "配布の ZIP に入らないファイル：" + string.Join("、", lost));
    }
    finally { Directory.Delete(root, true); }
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
var game = ConfigManager.Game;
var f = game.Fast;
Check(f.Retry && f.InstantPreview && f.HoldQuit && f.SkipTransitions && f.InstantResume &&
      !f.SameCourse && !f.AutoReturn && !f.MuteGuidance && !f.QuickBoot, "詳細設定の初期値");
var keys = new KeyConfig();
Check(f.Conflict(keys, KeyboardKey.F2, false) == null && f.Conflict(keys, KeyboardKey.Escape, true) == null,
    "画面別の F2 と Esc");
Check(f.Conflict(keys, KeyboardKey.F1, false) != null && f.Conflict(keys, KeyboardKey.F2, true) != null &&
      f.Conflict(keys, KeyboardKey.Enter, true) != null, "予約と重複");
keys.DrumKeys[DrumPart.LeftDon].Add(KeyboardKey.D);
Check(f.Conflict(keys, KeyboardKey.D, true) != null, "打鍵の重複");
f.SkipTransitions = false;
f.QuitKey = KeyboardKey.G;
f.HoldTenths = 15;
f.RetryKey = KeyboardKey.H;
f.ReturnTenths = 45;
Check(!SceneManager.SkipTransitions && game.EnabledFast?.InstantPreview == true, "個別に切り替え");
game.DopagakiMode = false;
var saved = ConfigManager.Copy(game);
Check(saved.EnabledFast == null, "親 OFF");
saved.DopagakiMode = true;
Check(saved.EnabledFast is { QuitKey: KeyboardKey.G, HoldTenths: 15, RetryKey: KeyboardKey.H, ReturnTenths: 45, SkipTransitions: false },
    "再度 ON にしてキーと時間を復元");
hold.Update(true, true, true, true, 30, 1.5);
Check(hold.Update(true, true, false, true, 31.49, 1.5) == EscapeAction.None &&
      hold.Update(true, true, false, true, 31.5, 1.5) == EscapeAction.Quit, "長押し時間の変更");
game.Fast = new();
game.DopagakiMode = true;

var folder = Directory.CreateTempSubdirectory("taiko-preview-");
try
{
    string path = Path.Combine(folder.FullName, "preview.tja");
    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    void Preview(string header, double expected, int encoding = 65001)
    {
        File.WriteAllText(path, $"TITLE:確認用\r\nWAVE:音源.ogg\r\n{header}\r\n#START\r\nDEMOSTART:999\r\n#END",
            System.Text.Encoding.GetEncoding(encoding));
        var info = TjaParser.ReadPreview(path);
        Check(info?.WavePath == Path.Combine(folder.FullName, "音源.ogg") && info?.DemoStartSec == expected,
            $"TJA {encoding} {header} → {expected} 秒");
    }
    Preview("DEMOSTART:42.5", 42.5);
    Preview(" demostart : 12.345 // サビ", 12.345, 932);
    Preview("OFFSET:-2.5\nDEMOSTART:3.75", 3.75);
    Preview("", 0);
    Preview("DEMOSTART:-3", 0);
    Preview("DEMOSTART:abc", 0);
    var startMs = typeof(SongPreview).GetMethod("PreviewStartMs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
        .CreateDelegate<Func<double, double, double>>();
    Check(startMs(42.5, 60000) == 42500 && startMs(60, 60000) == 0 && startMs(70, 60000) == 0 &&
          startMs(double.NaN, 60000) == 0, "再生位置のミリ秒換算と範囲外の先頭再生");
    var wait = typeof(SongPreview).GetField("wait", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    using var preview = new SongPreview();
    preview.Request(path, true);
    Check((float)wait.GetValue(preview)! == 0, "即プレビューの読み込み待ちなし");
    game.Fast.InstantPreview = false;
    preview.Request(path + ".other", true);
    Check((float)wait.GetValue(preview)! == 0.1f, "通常のプレビュー待ち");
}
finally { folder.Delete(true); }

var leave = new RoomLeaveHold();
leave.Begin(10, true);
Check(leave.Update(10.75, true, true, false) == LeaveAction.None && leave.Progress == .5f, "Esc の進み具合");
Check(leave.Update(11.499, true, false, false) == LeaveAction.Back && leave.Progress == 0, "短い Esc で戻る");
foreach (bool key in new[] { true, false })
{
    leave.Begin(20, key);
    Check(leave.Update(21.499, true, key, !key) == LeaveAction.None &&
          leave.Update(21.5, true, key, !key) == LeaveAction.Leave &&
          leave.Update(23, true, key, !key) == LeaveAction.None, $"1.5秒で一度だけ退出（Esc={key}）");
    leave.Begin(24, key);
    Check(leave.Update(25, false, key, !key) == LeaveAction.None &&
          leave.Update(26, true, key, !key) == LeaveAction.None, "フォーカス喪失・設定表示で中断");
}
leave.Begin(30, false);
Check(leave.Update(31, true, true, false) == LeaveAction.None &&
      leave.Update(32, true, true, false) == LeaveAction.None, "ボタンから Esc へ長押しを持ち越さない");

// ネットワーク接続や描画を開始せず、各画面で実際に使用するオンライン判定を確認する。
var assembly = typeof(Scene).Assembly;
var lobby = (Scene)Activator.CreateInstance(assembly.GetType("TakeTaikoSimulator.Scenes.OnlineScene")!)!;
Check(lobby.IsOnline, "オンライン入口とルーム");
var duel = Activator.CreateInstance(assembly.GetType("TakeTaikoSimulator.Scenes.DuelRoom")!,
    new Uri("http://localhost/"), "test")!;
var match = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
    assembly.GetType("TakeTaikoSimulator.Online.RoomMatch")!);
void CheckOnline(Scene scene, string property, object context)
{
    Check(!scene.IsOnline, $"{scene.GetType().Name} 通常時");
    scene.GetType().GetProperty(property, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .SetValue(scene, context);
    Check(scene.IsOnline, $"{scene.GetType().Name} {property} オンライン時");
}
CheckOnline(new SongSelectScene(), "Sharing", lobby);
CheckOnline(new SongSelectScene(), "Duel", duel);
CheckOnline(new PlayScene(""), "Room", duel);
const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
var early = new PlayScene("");
CheckOnline(early, "Match", match);
early.Exit();
Check((bool)match.GetType().GetField("leaving", hidden)!.GetValue(match)!, "最初の Update 前の退出でも中断を通知");

Type OnlineType(string name) => assembly.GetType("TakeTaikoSimulator.Online." + name, true)!;
var panelType = OnlineType("RoomPanel");
var panel = Activator.CreateInstance(panelType)!;
var transport = (DelayedTransport)DispatchProxy.Create(OnlineType("IRoomTransport"), typeof(DelayedTransport));
var client = Activator.CreateInstance(OnlineType("RoomClient"), transport)!;
var runner = Activator.CreateInstance(OnlineType("BotRunner"), client, "test", null)!;
panelType.GetField("bots", hidden)!.SetValue(panel, runner);
client.GetType().GetProperty("Host")!.SetValue(client, true);
panelType.GetMethod("QueueLeave", hidden)!.Invoke(panel, [client]);
var queue = (Queue<Func<Task<Action>>>)panelType.GetField("queued", hidden)!.GetValue(panel)!;
try { queue.Dequeue()().GetAwaiter().GetResult(); throw new Exception("通信失敗の再現"); }
catch (HttpRequestException) { }
Check(!(bool)runner.GetType().GetField("stopped", hidden)!.GetValue(runner)!, "解散要求の通信失敗で AUTO は停止しない");
// 参加者は、ホストから答えがなくても抜けられる（例外にならず、抜ける処理が返る）
var guest = Activator.CreateInstance(OnlineType("RoomClient"), transport)!;
var guestPanel = Activator.CreateInstance(panelType)!;
panelType.GetMethod("QueueLeave", hidden)!.Invoke(guestPanel, [guest]);
var guestQueue = (Queue<Func<Task<Action>>>)panelType.GetField("queued", hidden)!.GetValue(guestPanel)!;
Check(guestQueue.Dequeue()().GetAwaiter().GetResult() != null, "ホストから答えがなくても参加者は退出できる");

var oldRoot = game.SongsFolder;
var transfer = Directory.CreateTempSubdirectory("taiko-receive-");
try
{
    var tja = Path.Combine(transfer.FullName, "src.tja");
    File.WriteAllText(tja, "TITLE:Test\nWAVE:music.wav\nBPM:120\n#START\n1,\n#END");
    File.WriteAllBytes(Path.Combine(transfer.FullName, "music.wav"), "RIFF0000WAVE"u8.ToArray());
    var shared = OnlineType("SharedSong");
    var pack = (byte[])shared.GetMethod("Pack")!.Invoke(null, [tja, "アニメ"])!;
    var hash = shared.GetMethod("Hash")!.Invoke(null, [pack]);
    var info = shared.GetMethod("Describe")!.Invoke(null, [pack]);
    var root = Directory.CreateDirectory(Path.Combine(transfer.FullName, "Songs")).FullName;
    var receive = (Task<string?>)panelType.GetMethod("Receive", BindingFlags.NonPublic | BindingFlags.Static)!
        .Invoke(null, [client, hash, info, root, Array.Empty<string>()])!;
    panelType.GetField("receiving", hidden)!.SetValue(panel, receive);
    panelType.GetMethod("Outside", hidden)!.Invoke(panel, null);
    game.SongsFolder = root;
    SongList.StartScan();
    transport.Download.SetResult(pack);
    Check(File.Exists(receive.GetAwaiter().GetResult()) &&
        (bool)typeof(SongList).GetProperty("ScanRequested", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!,
        "退出後に受信が完了しても曲を保存して一覧の再読み込みを予約");
    Check(SpinWait.SpinUntil(() =>
    {
        SongList.Update();
        return !SongList.IsScanning && SongList.Categories.Any(c => c.Songs.Any(s => s.TjaPath == receive.Result));
    }, 5000), "一覧の読み込み中でも受信した曲が選曲一覧に入る");
}
finally { game.SongsFolder = oldRoot; transfer.Delete(true); }
CheckOnline(new ResultScene(new PlayResultData(), true, ""), "Online", match);

var online = new Probe { Online = true };
var beforeOnline = ConfigManager.Copy(game);
SceneManager.ChangeScene(online);
Check(SceneManager.IsOnline && game.EnabledFast == null, "オンライン予約時点から無効");
SceneManager.ApplyChange();
Check(game.EnabledFast == null && !SceneManager.SkipTransitions && ConfigManager.Same(beforeOnline, game),
    "オンラインで全設定を停止して保存値を保持");
SceneManager.ChangeScene(new Probe());
Check(game.EnabledFast == null, "オンラインを離れる直前まで無効");
SceneManager.ApplyChange();
Check(game.EnabledFast == game.Fast && SceneManager.SkipTransitions && ConfigManager.Same(beforeOnline, game),
    "通常画面で元の詳細設定に復帰");
game.DopagakiMode = false;
SceneManager.ChangeScene(online);
SceneManager.ApplyChange();
SceneManager.ChangeScene(new Probe());
SceneManager.ApplyChange();
Check(game.EnabledFast == null && !game.DopagakiMode, "元が OFF なら OFF のまま");
game.DopagakiMode = true;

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
    public bool Online { get; init; }
    public override bool IsOnline => Online;
    public int Entries, Exits;
    public override void Enter() => Entries++;
    public override void Exit() => Exits++;
    public override void Draw() { }
}

public class DelayedTransport : DispatchProxy
{
    public readonly TaskCompletionSource<byte[]> Download = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override object? Invoke(MethodInfo? method, object?[]? args) => args?[0] switch
    {
        "leave" => Task.FromException<byte[]>(new HttpRequestException("通信失敗")),
        "download" => Download.Task,
        _ => throw new InvalidOperationException(method?.Name)
    };
}
