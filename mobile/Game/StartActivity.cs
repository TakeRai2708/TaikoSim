using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using System.IO.Compression;

namespace TakeTaiko.Mobile;

// 最初に開く画面。ゲームを始める前に、素材と、置いてある zip を取り出す
//   ゲームの画面（raylib）は、始まる前に長く待たせると「応答なし」になるので、ふつうの画面でやる
//   zip：Songs・Skins のフォルダに置いておくと、次に開いたときに中身を取り出して、zip は消す（12/25 PC から持ってくる用）
[Activity(MainLauncher = true, Exported = true, Label = "TakeTaiko", NoHistory = false,
    ScreenOrientation = ScreenOrientation.SensorLandscape, Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode | ConfigChanges.Density)]
public class StartActivity : Activity
{
    // 画面が作り直されても続くように、取り出しは画面とは別に1つだけ動かす
    private static Task? job;
    private static volatile string status = "準備しています";
    private static volatile int percent;
    private static readonly List<string> problems = [];
    private Handler? timer;
    private TextView? text;
    private ProgressBar? bar;
    private bool shown;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.SetGravity(GravityFlags.Center);
        box.SetBackgroundColor(Android.Graphics.Color.Rgb(20, 8, 14));
        box.SetPadding(120, 40, 120, 40);
        text = new TextView(this) { TextSize = 20, Gravity = GravityFlags.Center };
        text.SetTextColor(Android.Graphics.Color.White);
        bar = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal) { Max = 100 };
        box.AddView(text); box.AddView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = 40 });
        SetContentView(box);

        string folder = MainActivity.SetFolder(this);
        string version = PackageManager!.GetPackageInfo(PackageName!, 0)!.LastUpdateTime.ToString();
        job ??= Task.Run(() => Work(folder, version));
        timer = new Handler(Looper.MainLooper!);
        Tick();
    }

    protected override void OnDestroy() { timer?.RemoveCallbacksAndMessages(null); base.OnDestroy(); }

    private void Tick()
    {
        if (shown || IsFinishing) return;
        text!.Text = status; bar!.Progress = percent;
        if (job is not { IsCompleted: true }) { timer!.PostDelayed(Tick, 100); return; }
        shown = true;
        if (job.Exception?.InnerException is { } error) problems.Add($"準備に失敗しました：{error.Message}");
        job = null;
        if (problems.Count == 0) { Begin(); return; }
        string message = string.Join("\n\n", problems); problems.Clear();
        new AlertDialog.Builder(this).SetTitle("取り出せなかったものがあります")!.SetMessage(message)!.SetCancelable(false)!
            .SetPositiveButton("このまま始める", (_, _) => Begin())!.Show();
    }

    private void Begin()
    {
        base.StartActivity(new Intent(this, typeof(MainActivity)));
        Finish();
    }

    private void Work(string folder, string version)
    {
        // 最初の起動・アプリを更新したあと：フォント・シンプルスキン・打音（ユーザーの曲・記録・ほかのスキンは触らない）
        foreach (string name in new[] { "Songs", "Skins" }) Directory.CreateDirectory(Path.Combine(folder, name));
        string mark = Path.Combine(folder, "Assets", "unpacked.txt");
        if (!File.Exists(mark) || File.ReadAllText(mark) != version)
        {
            using var copy = new MemoryStream();
            using (Stream from = Assets!.Open("bundle.zip")) from.CopyTo(copy);
            Extract(copy, folder, "ゲームの素材");
            File.WriteAllText(mark, version);
        }

        foreach (string kind in new[] { "Songs", "Skins" })
            foreach (string path in Directory.GetFiles(Path.Combine(folder, kind)).Where(p => p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).Order())
            {
                string name = Path.GetFileName(path);
                try
                {
                    using (FileStream file = File.OpenRead(path)) Extract(file, Path.Combine(folder, kind), name, Path.GetFileNameWithoutExtension(path));
                    File.Delete(path);   // 全部取り出せたときだけ消す
                    Android.Util.Log.Info(TakeActivity.Tag, $"[Android] zip を取り出した：{name}");
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
                {
                    problems.Add($"{name}\n{(ex is InvalidDataException ? "zip がこわれているか、コピーの途中です" : ex.Message)}（zip は残してあります）");
                }
            }
    }

    // single：zip の中がフォルダに入っていないとき（いきなり SkinConfig.json があるなど）、この名前のフォルダを作って入れる
    private static void Extract(Stream from, string to, string label, string? single = null)
    {
        using var zip = new ZipArchive(from, ZipArchiveMode.Read);
        if (single != null && zip.Entries.Any(e => e.Name.Length > 0 && !e.FullName.Contains('/') && !e.FullName.Contains('\\'))) to = Path.Combine(to, single);
        string root = Path.GetFullPath(to) + "/";
        long total = Math.Max(1, zip.Entries.Sum(e => e.Length)), done = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            string path = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('\\', '/')));
            if (!path.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException("外のフォルダに書こうとしている zip です");
            if (entry.Name.Length == 0) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
            done += entry.Length;
            percent = (int)(done * 100 / total);
            status = $"{label} を取り出しています　{percent}%";
        }
    }
}
