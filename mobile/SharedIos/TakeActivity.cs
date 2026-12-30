using System.Reflection;
using System.Runtime.InteropServices;
using AVFoundation;
using CoreGraphics;
using Foundation;
using ManagedBass;
using ObjCRuntime;
using Photos;
using UIKit;

namespace TakeTaiko.Mobile;

[Register("TakeAppDelegate")]
public class AppDelegate : UIResponder, IUIApplicationDelegate { }

[Register("TakeSceneDelegate")]
public class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions options)
    {
        if (scene is not UIWindowScene windowScene) return;
        Window = new UIWindow(windowScene);
        TakeActivity.Connect(windowScene, Window);
        Window.MakeKeyAndVisible();
    }
}

// Android 版の TakeActivity と同じ名前・同じ役目：画面の準備・120Hz・文字入力・ログを出す。お試しアプリとゲームで共通
internal static class TakeActivity
{
    [DllImport("raylib")] private static extern IntPtr TakeCreateController();
    [DllImport("raylib")] private static extern void TakeSetHighRefresh(int high);
    [DllImport("libc")] private static extern int sysctlbyname([MarshalAs(UnmanagedType.LPStr)] string name, byte[]? value, ref nint size, IntPtr newValue, nint newSize);

    internal static string Device = "", DisplayModes = "", AudioInfo = "";

    // それぞれのアプリの Main が入れる
    internal static Action RunGame = () => { };           // ゲームの中身（ゲーム用のスレッドで呼ばれる）
    internal static Func<string> LogText = () => "";      // 「ログを出す」で出す文
    internal static Func<UIViewController>? First;        // ゲームの前に出す画面。終わったら Begin を呼ぶ

    private static UIWindow? window;
    private static UIViewController? screen;
    private static NSObject? hidden, shown, interrupted;
    internal static Action<bool> Background = hidden => { if (hidden) Bass.Pause(); else Bass.Start(); };   // 裏に回った（true）・戻った（false）

    internal static string Documents { get; } = NSSearchPath.GetDirectories(NSSearchPathDirectory.DocumentDirectory, NSSearchPathDomain.User)[0];

    // raylib と BASS は、アプリの中の Frameworks フォルダに入っている
    internal static void FindLibraries(params Assembly[] users)
    {
        foreach (Assembly user in users.Distinct()) NativeLibrary.SetDllImportResolver(user, Find);
    }

    private static IntPtr Find(string name, Assembly from, DllImportSearchPath? search) =>
        name is "raylib" or "bass" or "bassmix"
            ? NativeLibrary.Load(Path.Combine(NSBundle.MainBundle.PrivateFrameworksPath!, name + ".framework", name)) : IntPtr.Zero;

    internal static void Connect(UIWindowScene scene, UIWindow to)
    {
        window = to;
        UIDevice device = UIDevice.CurrentDevice;
        IsPhone = device.UserInterfaceIdiom == UIUserInterfaceIdiom.Phone;
        Device = $"{Model()} / {device.SystemName} {device.SystemVersion}";
        DisplayModes = $"最大 {scene.Screen.MaximumFramesPerSecond}";
        UIApplication.SharedApplication.IdleTimerDisabled = true;   // 遊んでいる間は画面を消さない
        if (screen != null) window.RootViewController = screen;
        else if (First != null) window.RootViewController = First();
        else Begin();
    }

    // 画面のスレッドで。ゲームの画面を出して、ゲームは別のスレッドで始める（raylib が、画面の大きさが決まるまで待つ）
    internal static void Begin()
    {
        if (screen != null || window == null) return;
        // ほかのアプリに切り替えている間は音を止める
        hidden = UIApplication.Notifications.ObserveDidEnterBackground((_, _) => Background(true));
        shown = UIApplication.Notifications.ObserveWillEnterForeground((_, _) => Background(false));
        // 電話・アラームなどで音を止められて、終わったとき
        interrupted = AVAudioSession.Notifications.ObserveInterruption((_, e) => { if (e.InterruptionType == AVAudioSessionInterruptionType.Ended) Background(false); });
        screen = Runtime.GetNSObject<UIViewController>(TakeCreateController())!;
        window.RootViewController = screen;
        SetHighRefresh(true);
        new Thread(Run, 16 * 1024 * 1024) { Name = "TakeTaiko", IsBackground = true, Priority = ThreadPriority.Highest }.Start();
    }

    private static void Run()
    {
        try { RunGame(); }
        catch (Exception ex) { Console.WriteLine("止まった: " + ex); Save(LogText() + "\n止まった: " + ex); }
        Environment.Exit(0);   // C# と raylib の状態が残ったまま開き直さないように、アプリごと終わる
    }

    internal static bool IsPhone { get; private set; }   // iPhone か（iPad は振動しない）

    // 叩いたときの短い振動
    private static UIImpactFeedbackGenerator? buzz;
    internal static void Buzz()
    {
        if (IsPhone) UIApplication.SharedApplication.BeginInvokeOnMainThread(() => (buzz ??= new UIImpactFeedbackGenerator(UIImpactFeedbackStyle.Medium)).ImpactOccurred());
    }

    internal static void SetHighRefresh(bool high) => TakeSetHighRefresh(high ? 1 : 0);

    // 「iPad16,3」のような機種の番号
    private static string Model()
    {
        nint size = 0;
        if (sysctlbyname("hw.machine", null, ref size, IntPtr.Zero, 0) != 0 || size <= 1) return UIDevice.CurrentDevice.Model;
        var name = new byte[size];
        return sysctlbyname("hw.machine", name, ref size, IntPtr.Zero, 0) == 0
            ? System.Text.Encoding.ASCII.GetString(name).TrimEnd('\0') : UIDevice.CurrentDevice.Model;
    }

    // TakeAudio で鳴らす用意：消音スイッチに関係なく鳴らす・短い区切りを頼む。返すのは、出口に渡したあと聞こえるまでの遅れ(ms)
    //   何度呼んでもよい（電話などで止められたあとに、また使えるようにする役目もある）
    internal static double PrepareAudio()
    {
        using var pool = new NSAutoreleasePool();
        AVAudioSession audio = AVAudioSession.SharedInstance();
        if (audio.Category != AVAudioSession.CategoryPlayback) audio.SetCategory(AVAudioSessionCategory.Playback);
        audio.SetPreferredSampleRate(48000, out _);
        audio.SetPreferredIOBufferDuration(128 / 48000.0, out _);   // 選ぶのは iPad なので、結果は実測で見る
        audio.SetActive(true, out NSError? error);
        if (error != null) Console.WriteLine("[iOS] 音を使えるようにできなかった: " + error.LocalizedDescription);
        return audio.OutputLatency * 1000;
    }

    // 音量と、音の出口（ログ用。0 なら音は出ない）
    internal static string Volume()
    {
        using var pool = new NSAutoreleasePool();   // ゲームのスレッドから呼ぶので、ここで片付ける
        AVAudioSession audio = AVAudioSession.SharedInstance();
        return $"本体の音量 {audio.OutputVolume * 100:0}% 出口 {string.Join("・", audio.CurrentRoute.Outputs.Select(o => o.PortType.ToString()))} 区切り {audio.IOBufferDuration * 1000:0.0}ms・{audio.SampleRate:0}Hz・出口の遅れ {audio.OutputLatency * 1000:0.0}ms";
    }

    // アプリの「書類」に保存する（「ファイル」アプリの、この iPad 内 → TakeTaiko に出る）
    private static string? Save(string text)
    {
        try
        {
            string path = Path.Combine(Documents, $"TakeTaiko-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(path, text);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("ログを保存できない: " + ex.Message); return null; }
    }

    // 絵（PNG のファイル）を「写真」に入れて、元のファイルを消す。はじめの1回だけ、許可を聞かれる。裏のスレッドから呼ぶこと
    internal static bool SavePicture(string path)
    {
        using var done = new ManualResetEventSlim();
        bool saved = false;
        PHPhotoLibrary.RequestAuthorization(PHAccessLevel.AddOnly, status =>
        {
            if (status is not (PHAuthorizationStatus.Authorized or PHAuthorizationStatus.Limited)) { Console.WriteLine("[iOS] 写真に入れる許可がない: " + status); done.Set(); return; }
            PHPhotoLibrary.SharedPhotoLibrary.PerformChanges(
                () => PHAssetCreationRequest.CreationRequestForAsset().AddResource(PHAssetResourceType.Photo, NSUrl.FromFilename(path), null),
                (ok, error) =>
                {
                    if (ok) { try { File.Delete(path); } catch (IOException) { } }
                    Console.WriteLine(ok ? "[iOS] 写真に入れた" : "[iOS] 写真に入れられない: " + error?.LocalizedDescription);
                    saved = ok;
                    done.Set();
                });
        });
        done.Wait();   // 許可の窓を閉じるまで待つ（裏のスレッドなので、ゲームは止まらない）
        return saved;
    }

    // ログを、保存・コピー・共有画面を開く。保存できたら true
    internal static bool ShareLog()
    {
        string text = LogText();
        string? path = Save(text);
        UIApplication.SharedApplication.BeginInvokeOnMainThread(() =>
        {
            UIPasteboard.General.String = text;
            if (screen?.View is not UIView view || screen.PresentedViewController != null) return;
            NSObject item = path == null ? new NSString(text) : NSUrl.FromFilename(path);
            var share = new UIActivityViewController([item], null);
            // iPad では、吹き出しを出す場所を決めないと止まる
            if (share.PopoverPresentationController is { } popover)
            {
                popover.SourceView = view;
                popover.SourceRect = new CGRect(view.Bounds.GetMidX(), view.Bounds.GetMidY(), 1, 1);
                popover.PermittedArrowDirections = 0;
            }
            screen.PresentViewController(share, true, null);
        });
        return path != null;
    }

    // 文字入力の窓を出す（日本語も入れられる）。［決定］で入れた文字、やめたら null を渡す（画面のスレッドから呼ばれる）
    internal static void AskText(string now, bool lines, Action<string?> done)
    {
        UIApplication.SharedApplication.BeginInvokeOnMainThread(() =>
        {
            if (screen == null || screen.PresentedViewController != null) { done(null); return; }
            UIAlertController box = UIAlertController.Create("文字を入力", null, UIAlertControllerStyle.Alert);
            box.AddTextField(field => { field.ReturnKeyType = UIReturnKeyType.Done; field.Text = now.Replace('\n', ' '); field.ClearButtonMode = UITextFieldViewMode.WhileEditing; });
            void Send(string? text)
            {
                done(text);
                screen.View?.BecomeFirstResponder();   // 外付けキーボードを、またゲームで受け取る
            }
            UIAlertAction enter = UIAlertAction.Create("決定", UIAlertActionStyle.Default, _ => Send(box.TextFields?[0].Text ?? ""));
            box.AddAction(UIAlertAction.Create("キャンセル", UIAlertActionStyle.Cancel, _ => Send(null)));
            box.AddAction(enter);
            box.PreferredAction = enter;   // キーボードの「完了」でも決定になる
            screen.PresentViewController(box, true, () => box.TextFields?[0].SelectAll(null));   // 今の字を全部選んでおく（打てば入れかわる）
        });
    }

    // Web ページか、アプリの「書類」の中のフォルダ（「ファイル」アプリで開く）
    internal static void Open(string to)
    {
        UIApplication.SharedApplication.BeginInvokeOnMainThread(() =>
        {
            NSUrl? url = to.StartsWith("https://", StringComparison.Ordinal) ? NSUrl.FromString(to)
                : NSUrl.FromString("shareddocuments://" + Uri.EscapeDataString(to).Replace("%2F", "/"));
            if (url != null) UIApplication.SharedApplication.OpenUrl(url, new UIApplicationOpenUrlOptions(), ok => { if (!ok) Console.WriteLine("[iOS] 開けなかった: " + to); });
        });
    }
}
