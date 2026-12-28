using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace TakeTaiko.Mobile;

// 最初に開く画面。ゲームを始める前に、素材と、置いてある zip を取り出す
//   ゲームの画面（raylib）は、始まる前に長く待たせると「応答なし」になるので、ふつうの画面でやる
//   受け取り口（MainActivity.InboxFolder）の Songs・Skins に zip かフォルダを置いておくと、次に開いたときに
//   ゲームのデータへ移して、置いたものは消す（12/25 PC から持ってくる用）
[Activity(MainLauncher = true, Exported = true, Label = "TakeTaiko", NoHistory = false,
    ScreenOrientation = ScreenOrientation.SensorLandscape, Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode | ConfigChanges.Density)]
public class StartActivity : Activity
{
    // 画面が作り直されても続くように、取り出しは画面とは別に1つだけ動かす
    private static Task? job;
    private static StartProgress progress = new();
    private Handler? timer;
    private ScreenView? view;
    private bool shown;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        MainActivity.SetFolder(this);
        view = new ScreenView(this) { Again = Again, Begin = Begin };
        SetContentView(view);
        timer = new Handler(Looper.MainLooper!);
        if (job == null) Again(); else Tick();
    }

    private void Again()
    {
        string folder = MainActivity.SetFolder(this);
        string version = PackageManager!.GetPackageInfo(PackageName!, 0)!.LastUpdateTime.ToString();
        string? inbox = MainActivity.InboxFolder(this);
        StartProgress now = progress = new();
        shown = false;
        job = Task.Run(() =>
        {
            try { Work(now, folder, inbox, version); }
            catch (Exception ex) { now.Problem("準備", ex.Message); }
            foreach (string problem in now.Problems) Android.Util.Log.Info(TakeActivity.Tag, "[Android] 準備のお知らせ：" + problem);
        });
        Tick();
    }

    protected override void OnDestroy() { timer?.RemoveCallbacksAndMessages(null); base.OnDestroy(); }

    private void Tick()
    {
        if (shown || IsFinishing) return;
        view!.Progress = progress;
        view.Invalidate();
        if (job is not { IsCompleted: true }) { timer!.PostDelayed(Tick, 50); return; }
        shown = true;
        progress.Finished = true;
        if (progress.Problems.Count == 0) Begin();   // あるときは、「もう一度」か「このまま始める」を待つ
    }

    private void Begin()
    {
        job = null;
        base.StartActivity(new Intent(this, typeof(MainActivity)));
        Finish();
    }

    // 絵は StartScreen.cs。ここは Android の描く道具につなぐだけ
    private sealed class ScreenView(Context context) : View(context), StartScreen.IPainter
    {
        public StartProgress Progress = new();
        public Action? Again, Begin;
        private readonly Android.Graphics.Paint paint = new(Android.Graphics.PaintFlags.AntiAlias);
        private readonly Android.Graphics.Bitmap? icon = Android.Graphics.BitmapFactory.DecodeResource(context.Resources, context.Resources!.GetIdentifier("appicon", "mipmap", context.PackageName));
        private Android.Graphics.Canvas? canvas;

        protected override void OnDraw(Android.Graphics.Canvas target)
        {
            canvas = target;
            float scale = Height / 1080f;
            if (scale <= 0) return;
            target.Save(); target.Scale(scale, scale);
            StartScreen.Draw(this, Progress, Width / scale, MainActivity.AppVersion(Context!));
            target.Restore();
        }

        public override bool OnTouchEvent(MotionEvent? e)
        {
            if (e?.Action != MotionEventActions.Up) return true;
            float scale = Height / 1080f;
            int button = StartScreen.Hit(Progress, Width / scale, e.GetX() / scale, e.GetY() / scale);
            if (button == 1) Again?.Invoke(); else if (button == 2) Begin?.Invoke();
            return true;
        }

        public void Box(float x, float y, float w, float h, float radius, uint color)
        {
            paint.Color = new Android.Graphics.Color(unchecked((int)color));
            canvas!.DrawRoundRect(x, y, x + w, y + h, radius, radius, paint);
        }
        public float Measure(string text, float size, bool bold) { Font(size, bold); return paint.MeasureText(text); }
        public void Text(string text, float x, float y, float size, uint color, bool bold)
        {
            Font(size, bold);
            paint.Color = new Android.Graphics.Color(unchecked((int)color));
            canvas!.DrawText(text, x, y + size * 0.88f, paint);   // y は文字の上
        }
        public void Icon(float x, float y, float size)
        {
            if (icon != null) canvas!.DrawBitmap(icon, null, new Android.Graphics.RectF(x, y, x + size, y + size), paint);
        }
        private void Font(float size, bool bold)
        {
            paint.TextSize = size;
            paint.SetTypeface(bold ? Android.Graphics.Typeface.DefaultBold : Android.Graphics.Typeface.Default);
        }
    }

    private void Work(StartProgress now, string folder, string? inbox, string version)
    {
        // 最初の起動・アプリを更新したあと：フォント・シンプルスキン・打音（ユーザーの曲・記録・ほかのスキンは触らない）
        foreach (string name in new[] { "Songs", "Skins" }) Directory.CreateDirectory(Path.Combine(folder, name));
        string mark = Path.Combine(folder, "Assets", "unpacked.txt");
        if (!File.Exists(mark) || File.ReadAllText(mark) != version)
        {
            using var copy = new MemoryStream();
            using (Stream from = Assets!.Open("bundle.zip")) from.CopyTo(copy);
            StartItem item = now.Add("ゲームデータ", "", copy.Length);
            List(now, inbox);   // 曲やスキンも、先に全部並べておく
            item.State = StartState.Now;
            Unpacker.Extract(copy, folder, part => { item.Part = part; item.Note = ""; });
            File.WriteAllText(mark, version);
            item.State = StartState.Done;
        }

        if (inbox == null) return;
        List(now, inbox);
        try { MoveOldData(inbox, folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Android.Util.Log.Info(TakeActivity.Tag, "[Android] 前のデータを移せなかった：" + ex.Message); }

        foreach (string kind in new[] { "Songs", "Skins" })
        {
            string from = Path.Combine(inbox, kind), to = Path.Combine(folder, kind);
            Directory.CreateDirectory(from);   // PC から置く場所が見えるように、いつも作っておく
            foreach (StartItem item in now.Items.Where(i => i.Kind == kind))
            {
                string name = item.Name, path = Path.Combine(from, name);
                bool isFolder = item.IsFolder;   // 並べたときに調べたもの（部品が落ちている間は、フォルダも「無い」と返ってくる）
                item.State = StartState.Now;
                // 置き場所（Android/media）は、Android のファイル管理の部品を通る。それが落ちて作り直されている間は、読むのも消すのも断られるので、
                //   少し待って続きからやる（12/25 エミュレーターで 4 回中 2 回。1 つずつ元を消しているので、とちゅうからでも同じ結果になる）
                long since = System.Diagnostics.Stopwatch.GetTimestamp();   // 部品が戻るまで 18 秒かかった回がある。1つにつき 60 秒まで待つ
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        // 全部移せたときだけ、置いてあったものを消す
                        if (!Directory.Exists(from)) throw new IOException("保存場所を読み込めませんでした");
                        if (isFolder)
                        {
                            if (!Directory.Exists(path)) throw new IOException("フォルダを読み込めませんでした");   // 部品が落ちた瞬間は、あるフォルダも「無い」と返ってくる
                            CopyFolder(path, Path.Combine(to, name), item, move: true);
                            RemoveEmpty(path);
                        }
                        else
                        {
                            using (FileStream file = File.OpenRead(path)) Unpacker.Extract(file, to, part => { item.Part = part; item.Note = ""; }, Path.GetFileNameWithoutExtension(path));
                            File.Delete(path);
                        }
                        Android.Util.Log.Info(TakeActivity.Tag, $"[Android] {(isFolder ? "フォルダを移した" : "zip を取り出した")}：{name}{(attempt > 1 ? $"（{attempt} 回目）" : "")}");
                        item.State = StartState.Done;
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
                    {
                        Android.Util.Log.Info(TakeActivity.Tag, $"[Android] {name} の {attempt} 回目がだめだった：{ex.GetType().Name} {ex.Message}");
                        if (System.Diagnostics.Stopwatch.GetElapsedTime(since).TotalSeconds < 60 && ex is not (InvalidDataException or NotSupportedException))
                        {
                            item.Note = $"再試行しています（{attempt}）";
                            Thread.Sleep(Math.Min(4000, 1000 * attempt));
                            continue;
                        }
                        item.State = StartState.Failed;
                        now.Problem(name, ex is InvalidDataException ? "zip が破損しているか、コピーが完了していません" : ex.Message);
                        break;
                    }
                }
            }
        }
    }

    // 置いてある zip とフォルダを、入れる順に並べる（もう並べてあれば何もしない）
    private static void List(StartProgress now, string? inbox)
    {
        if (inbox == null || now.Items.Any(i => i.Kind.Length > 0)) return;
        foreach (string kind in new[] { "Songs", "Skins" })
        {
            string from = Path.Combine(inbox, kind);
            if (!Directory.Exists(from)) continue;
            foreach (string path in Directory.GetFileSystemEntries(from).Order())
            {
                string name = Path.GetFileName(path);
                bool isFolder = Directory.Exists(path);
                if (name.StartsWith('.') || name == "TaikoSim-Simple" || !isFolder && !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                FileInfo[] files = isFolder ? new DirectoryInfo(path).GetFiles("*", SearchOption.AllDirectories) : [new FileInfo(path)];
                if (files.Length > 0) now.Add(name, kind, files.Sum(f => f.Length), isFolder);   // 前に移し終わって、空の入れ物だけ残っているフォルダは数えない
            }
        }
    }

    // 0.1.1 までは受け取り口がゲームのデータだった。設定と記録を1回だけ持ってきて、アプリに入っている素材の残りは消す
    private static void MoveOldData(string inbox, string folder)
    {
        string old = Path.Combine(inbox, "Config"), now = Path.Combine(folder, "Config");
        if (Directory.Exists(old) && !Directory.Exists(now)) CopyFolder(old, now, new StartItem("設定と記録", "", 1));
        foreach (string name in new[] { "Assets", "HitSounds", "Global", Path.Combine("Skins", "TaikoSim-Simple") })
        {
            string path = Path.Combine(inbox, name);
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // 消せなくても、もう使わないので困らない
        }
    }

    // 移し終わって空になった入れ物を消す。消すと Android のファイル管理の部品が落ちることがある（12/26 エミュレーター）。
    //   中身はもう移っているので、消せなくても終わりにする（空のフォルダは、次から数えない）
    private static void RemoveEmpty(string path)
    {
        try { Directory.Delete(path, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Android.Util.Log.Info(TakeActivity.Tag, $"[Android] 空のフォルダを消せなかった：{Path.GetFileName(path)} {ex.Message}"); }
    }

    // move：1つ移すたびに元を消す（何GBもある曲でも、空きが2倍いらない。途中で閉じても、次に開いたときに続きから移る）
    private static void CopyFolder(string from, string to, StartItem item, bool move = false)
    {
        string[] files = Directory.GetFiles(from, "*", SearchOption.AllDirectories);
        for (int i = 0; i < files.Length; i++)
        {
            string path = Path.Combine(to, Path.GetRelativePath(from, files[i]));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // File.Copy は使わない：受け取り口（Android/media）のファイルに使うと、Android のファイル管理の部品が毎回落ちた（12/26 エミュレーター）
            using (FileStream read = File.OpenRead(files[i]))
            using (FileStream write = File.Create(path)) read.CopyTo(write, 1 << 20);
            if (move) File.Delete(files[i]);
            item.Part = (i + 1f) / files.Length;
            item.Note = "";
        }
    }}
