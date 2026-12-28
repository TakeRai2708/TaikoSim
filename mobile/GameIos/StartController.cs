using Foundation;
using UIKit;

namespace TakeTaiko.Mobile;

// 最初に出す画面（絵は ../Game/StartScreen.cs。Android と同じ）。ゲームを始める前に、素材と、置いてある zip を取り出す
//   データはアプリの「書類」（「ファイル」アプリの、この iPad 内 → TakeTaiko）。Songs・Skins に直接入れてもよいし、zip を置いてもよい
//   Finder や PC からは TakeTaiko のすぐ下にしか置けないので、そこに置いた zip・フォルダは、中身を見て Songs か Skins へ移す
internal sealed class StartController : UIViewController
{
    private StartProgress now = new();
    private ScreenView? view;
    private NSTimer? timer;
    private Task? job;
    private bool finished;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.FromRGB(24, 9, 15);
        view = new ScreenView { Frame = View.Bounds, AutoresizingMask = UIViewAutoresizing.FlexibleDimensions, ContentMode = UIViewContentMode.Redraw, BackgroundColor = View.BackgroundColor, Touched = Touched };
        View.AddSubview(view);
        Again();
    }

    public override bool PrefersStatusBarHidden() => true;
    public override UIInterfaceOrientationMask GetSupportedInterfaceOrientations() => UIInterfaceOrientationMask.Landscape;

    private void Again()
    {
        StartProgress next = now = new StartProgress();
        finished = false;
        string bundle = NSBundle.MainBundle.PathForResource("bundle", "zip")!, documents = TakeActivity.Documents;
        job = Task.Run(() =>
        {
            try { Work(next, documents, bundle); }
            catch (Exception ex) { next.Problem("準備", ex.Message); }
        });
        timer?.Invalidate();
        timer = NSTimer.CreateRepeatingScheduledTimer(0.05, _ => Tick());
    }

    private void Tick()
    {
        view!.Progress = now;
        view.SetNeedsDisplay();
        if (finished || job is not { IsCompleted: true } || View?.Window == null) return;
        finished = now.Finished = true;
        timer?.Invalidate();
        if (now.Problems.Count == 0) TakeActivity.Begin();   // あるときは、「もう一度」か「このまま始める」を待つ
    }

    private void Touched(int button)
    {
        if (button == 1) Again(); else if (button == 2) TakeActivity.Begin();
    }

    // 絵は Android と同じ StartScreen.cs。ここは iOS の描く道具につなぐだけ
    private sealed class ScreenView : UIView, StartScreen.IPainter
    {
        public StartProgress Progress = new();
        public Action<int>? Touched;
        private readonly string version = "iOS " + NSBundle.MainBundle.InfoDictionary["CFBundleShortVersionString"];
        private readonly UIImage? icon = LoadIcon();

        // アプリに入っている、ゲームのアイコンの絵
        private static UIImage? LoadIcon()
        {
            using Stream? from = typeof(StartController).Assembly.GetManifestResourceStream("TakeTaikoSimulator.AppIcon.png");
            return from == null ? null : UIImage.LoadFromData(NSData.FromStream(from)!);
        }

        // 1080 の高さにそろえて描く。iPad は縦に長いので、横 1920 が入る大きさにして、上下のまん中に置く
        private (float Scale, float Width, float Top) Fit()
        {
            float w = (float)Bounds.Width, h = (float)Bounds.Height, scale = Math.Min(h / 1080f, w / 1920f);
            return (scale, w / scale, (h - 1080 * scale) / 2);
        }

        public override void Draw(CoreGraphics.CGRect rect)
        {
            if (Bounds.Height <= 0 || UIGraphics.GetCurrentContext() is not { } g) return;
            var (scale, width, top) = Fit();
            g.TranslateCTM(0, top); g.ScaleCTM(scale, scale);
            StartScreen.Draw(this, Progress, width, version);
        }

        public override void TouchesEnded(NSSet touches, UIEvent? evt)
        {
            if (touches.AnyObject is not UITouch touch) return;
            var (scale, width, top) = Fit();
            CoreGraphics.CGPoint at = touch.LocationInView(this);
            Touched?.Invoke(StartScreen.Hit(Progress, width, (float)at.X / scale, ((float)at.Y - top) / scale));
        }

        private static UIColor Paint(uint c) => UIColor.FromRGBA((byte)(c >> 16), (byte)(c >> 8), (byte)c, (byte)(c >> 24));
        private static UIStringAttributes Font(float size, bool bold, uint color = 0xFFFFFFFF) =>
            new() { Font = bold ? UIFont.BoldSystemFontOfSize(size) : UIFont.SystemFontOfSize(size), ForegroundColor = Paint(color) };

        public void Box(float x, float y, float w, float h, float radius, uint color)
        {
            Paint(color).SetFill();
            UIBezierPath.FromRoundedRect(new CoreGraphics.CGRect(x, y, w, h), radius).Fill();
        }
        public float Measure(string text, float size, bool bold) { using var s = new NSString(text); return (float)s.GetSizeUsingAttributes(Font(size, bold)).Width; }
        public void Text(string text, float x, float y, float size, uint color, bool bold) { using var s = new NSString(text); s.DrawString(new CoreGraphics.CGPoint(x, y - size * 0.1f), Font(size, bold, color)); }
        public void Icon(float x, float y, float size) => icon?.Draw(new CoreGraphics.CGRect(x, y, size, size));
    }

    private static void Work(StartProgress now, string folder, string bundle)
    {
        string songs = Path.Combine(folder, "Songs"), skins = Path.Combine(folder, "Skins");
        Directory.CreateDirectory(songs); Directory.CreateDirectory(skins);

        // 置いてある zip を先に並べておく（Songs・Skins に直接置いたものと、TakeTaiko のすぐ下に置いて中身で分けるもの）
        string mark = Path.Combine(folder, "Assets", "unpacked.txt");
        string version = $"{NSBundle.MainBundle.InfoDictionary["CFBundleVersion"]} {new FileInfo(bundle).Length} {File.GetLastWriteTimeUtc(bundle).Ticks}";
        StartItem? assets = File.Exists(mark) && File.ReadAllText(mark) == version ? null : now.Add("ゲームデータ", "", new FileInfo(bundle).Length);
        var zips = new List<(string Path, string To, StartItem Item)>();
        foreach (string place in new[] { folder, songs, skins })
            foreach (string path in Directory.GetFiles(place).Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).Order())
            {
                string name = Path.GetFileName(path), to = place;
                if (place == folder)
                {
                    try
                    {
                        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
                        if (KindOf(zip.Entries.Select(e => e.FullName)) is not string kind) continue;
                        to = Path.Combine(folder, kind);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { now.Problem(name, Reason(ex)); continue; }
                }
                zips.Add((path, to, now.Add(name, Path.GetFileName(to), new FileInfo(path).Length)));
            }

        // 最初の起動・アプリを更新したあと：フォント・シンプルスキン・打音（ユーザーの曲・記録・ほかのスキンは触らない）
        if (assets != null)
        {
            assets.State = StartState.Now;
            using (FileStream from = File.OpenRead(bundle)) Unpacker.Extract(from, folder, part => assets.Part = part);
            File.WriteAllText(mark, version);
            assets.State = StartState.Done;
        }

        // ゲームが使うフォルダ。これ以外が TakeTaiko のすぐ下にあったら、置いてもらった曲かスキン（同じ場所の中で移すだけなので、すぐ終わる）
        string[] own = ["Songs", "Skins", "Assets", "HitSounds", "Global", "Config", "Cache", "Logs", "Screenshots", "PlayerData", "Inbox", "OnlineDan"];
        foreach (string path in Directory.GetDirectories(folder).Order())
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith('.') || own.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            try
            {
                if (KindOf(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f))) is not string to) continue;
                string target = Path.Combine(folder, to, name);
                if (Directory.Exists(target)) now.Problem(name, $"同じ名前のフォルダが {to} にすでにあります");
                else Directory.Move(path, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { now.Problem(name, Reason(ex)); }
        }

        foreach (var (path, to, item) in zips)
        {
            item.State = StartState.Now;
            try
            {
                using (FileStream file = File.OpenRead(path)) Unpacker.Extract(file, to, part => item.Part = part, Path.GetFileNameWithoutExtension(path));
                File.Delete(path);   // 全部取り出せたときだけ消す
                item.State = StartState.Done;
                Console.WriteLine($"[iOS] zip を取り出した：{item.Name}");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                item.State = StartState.Failed;
                now.Problem(item.Name, Reason(ex));
            }
        }
    }

    private static string Reason(Exception ex) => ex is InvalidDataException ? "zip が破損しているか、コピーが完了していません" : ex.Message;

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
}
