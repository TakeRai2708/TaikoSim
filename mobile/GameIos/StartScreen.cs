using Foundation;
using UIKit;

namespace TakeTaiko.Mobile;

// 最初に出す画面。ゲームを始める前に、素材と、置いてある zip を取り出す
//   データはアプリの「書類」（「ファイル」アプリの、この iPad 内 → TakeTaiko）。Songs・Skins に直接入れてもよいし、zip を置いてもよい
//   Finder や PC からは TakeTaiko のすぐ下にしか置けないので、そこに置いた zip・フォルダは、中身を見て Songs か Skins へ移す
internal sealed class StartScreen : UIViewController
{
    private readonly UILabel text = new() { TextColor = UIColor.White, TextAlignment = UITextAlignment.Center, Lines = 0, Font = UIFont.SystemFontOfSize(20) };
    private readonly UIProgressView bar = new(UIProgressViewStyle.Default);
    private readonly List<string> problems = [];
    private NSTimer? timer;
    private Task? job;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.FromRGB(20, 8, 14);
        View.AddSubviews(text, bar);
        text.TranslatesAutoresizingMaskIntoConstraints = bar.TranslatesAutoresizingMaskIntoConstraints = false;
        NSLayoutConstraint.ActivateConstraints([
            text.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor), text.CenterYAnchor.ConstraintEqualTo(View.CenterYAnchor),
            text.WidthAnchor.ConstraintEqualTo(View.WidthAnchor, 0.8f),
            bar.TopAnchor.ConstraintEqualTo(text.BottomAnchor, 24), bar.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),
            bar.WidthAnchor.ConstraintEqualTo(View.WidthAnchor, 0.6f),
        ]);
        string bundle = NSBundle.MainBundle.PathForResource("bundle", "zip")!;
        job = Task.Run(() => Work(TakeActivity.Documents, bundle));
        timer = NSTimer.CreateRepeatingScheduledTimer(0.1, _ => Tick());
    }

    public override bool PrefersStatusBarHidden() => true;
    public override UIInterfaceOrientationMask GetSupportedInterfaceOrientations() => UIInterfaceOrientationMask.Landscape;

    private void Tick()
    {
        text.Text = Unpacker.Status; bar.Progress = Unpacker.Percent / 100f;
        if (job is not { IsCompleted: true } || View?.Window == null) return;
        timer?.Invalidate();
        if (job.Exception?.InnerException is { } error) problems.Add($"準備に失敗しました：{error.Message}");
        if (problems.Count == 0) { TakeActivity.Begin(); return; }
        var box = UIAlertController.Create("取り出せなかったものがあります", string.Join("\n\n", problems), UIAlertControllerStyle.Alert);
        box.AddAction(UIAlertAction.Create("このまま始める", UIAlertActionStyle.Default, _ => TakeActivity.Begin()));
        PresentViewController(box, true, null);
    }

    private void Work(string folder, string bundle)
    {
        string songs = Path.Combine(folder, "Songs"), skins = Path.Combine(folder, "Skins");
        Directory.CreateDirectory(songs); Directory.CreateDirectory(skins);

        // 最初の起動・アプリを更新したあと：フォント・シンプルスキン・打音（ユーザーの曲・記録・ほかのスキンは触らない）
        string mark = Path.Combine(folder, "Assets", "unpacked.txt");
        string version = $"{NSBundle.MainBundle.InfoDictionary["CFBundleVersion"]} {new FileInfo(bundle).Length} {File.GetLastWriteTimeUtc(bundle).Ticks}";
        if (!File.Exists(mark) || File.ReadAllText(mark) != version)
        {
            using (FileStream from = File.OpenRead(bundle)) Unpacker.Extract(from, folder, "ゲームの素材");
            File.WriteAllText(mark, version);
        }

        // ゲームが使うフォルダ。これ以外が TakeTaiko のすぐ下にあったら、置いてもらった曲かスキン
        string[] own = ["Songs", "Skins", "Assets", "HitSounds", "Global", "Config", "Cache", "Logs", "Screenshots", "PlayerData", "Inbox"];
        foreach (string path in Directory.GetDirectories(folder).Order())
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith('.') || own.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            Try(name, () =>
            {
                string? to = KindOf(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f)));
                if (to == null) return;
                string target = Path.Combine(folder, to, name);
                if (Directory.Exists(target)) problems.Add($"{name}\n同じ名前のフォルダが {to} にもうあります（そのまま残してあります）");
                else Directory.Move(path, target);
            });
        }

        foreach (string place in new[] { folder, songs, skins })
            foreach (string path in Directory.GetFiles(place).Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).Order())
                Try(Path.GetFileName(path), () =>
                {
                    string to = place;
                    if (place == folder)
                    {
                        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
                        if (KindOf(zip.Entries.Select(e => e.FullName)) is not string kind) return;
                        to = Path.Combine(folder, kind);
                    }
                    using (FileStream file = File.OpenRead(path)) Unpacker.Extract(file, to, Path.GetFileName(path), Path.GetFileNameWithoutExtension(path));
                    File.Delete(path);   // 全部取り出せたときだけ消す
                    Console.WriteLine($"[iOS] zip を取り出した：{Path.GetFileName(path)}");
                });
    }

    // スキンの設定が浅い所にあればスキン、譜面があれば曲。どちらでもなければ触らない
    private static string? KindOf(IEnumerable<string> files)
    {
        bool song = false;
        foreach (string file in files)
        {
            string[] parts = file.Split('/', '\\');
            if (parts.Length <= 2 && parts[^1].Equals("SkinConfig.json", StringComparison.OrdinalIgnoreCase)) return "Skins";
            song |= file.EndsWith(".tja", StringComparison.OrdinalIgnoreCase);
        }
        return song ? "Songs" : null;
    }

    private void Try(string name, Action work)
    {
        try { work(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            problems.Add($"{name}\n{(ex is InvalidDataException ? "zip がこわれているか、コピーの途中です" : ex.Message)}（元のファイルは残してあります）");
        }
    }
}
