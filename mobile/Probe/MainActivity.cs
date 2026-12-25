using System.Runtime.InteropServices;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;
using Android.Provider;
using Android.Util;
using Android.Views;
using ManagedBass;
using Stream = System.IO.Stream;

namespace TakeTaiko.Mobile;

[Activity(MainLauncher = true, Exported = true, Label = "TakeTaiko おためし", LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.SensorLandscape, Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode | ConfigChanges.Density
        | ConfigChanges.Mcc | ConfigChanges.Mnc | ConfigChanges.Locale | ConfigChanges.LayoutDirection | ConfigChanges.FontScale
        | ConfigChanges.Touchscreen | ConfigChanges.ColorMode)]
[MetaData("android.app.lib_name", Value = "raylib")]
public class MainActivity : NativeActivity
{
    internal const string Tag = "TakeTaiko";
    internal static byte[] Font = [];
    internal static string Device = "", DisplayModes = "", AudioInfo = "";
    private static MainActivity? current;

    protected override unsafe void OnCreate(Bundle? state)
    {
        current = this;
        Device = $"{Build.Manufacturer} {Build.Model} / Android {Build.VERSION.Release}";
        using (Stream from = Assets!.Open("NotoSansJP-Regular.ttf"))
        using (var to = new MemoryStream()) { from.CopyTo(to); Font = to.ToArray(); }

        // 音の遅れに関係する、この端末の値
        if (GetSystemService(AudioService) is AudioManager audio)
            AudioInfo = $"音 {audio.GetProperty(AudioManager.PropertyOutputSampleRate)}Hz・1回 {audio.GetProperty(AudioManager.PropertyOutputFramesPerBuffer)}コマ"
                + $"・低遅延 {(PackageManager!.HasSystemFeature(PackageManager.FeatureAudioLowLatency) ? "あり" : "なし")}・プロ向け {(PackageManager.HasSystemFeature(PackageManager.FeatureAudioPro) ? "あり" : "なし")}";

        // カメラの穴の横まで使う・画面を消さない
        if (Window is Window window)
        {
            window.AddFlags(WindowManagerFlags.KeepScreenOn);
            if (window.Attributes is { } at) { at.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges; window.Attributes = at; }
        }

        // NativeActivity が libraylib.so を読んで動かし始める前に、ゲーム本体を登録しておく
        Java.Lang.JavaSystem.LoadLibrary("raylib");
        Native.TakeSetEntry(&Entry);
        base.OnCreate(state);
        HideBars();
        SetHighRefresh(true);
    }

    // raylib の main()。ゲーム用のスレッドで呼ばれる
    [UnmanagedCallersOnly]
    private static void Entry()
    {
        try { ProbeApp.Run(); }
        catch (Exception ex) { ProbeLog.Add("止まった: " + ex); SaveLog(ProbeLog.Text()); }
        Java.Lang.JavaSystem.Exit(0);   // C# と raylib の状態が残ったまま開き直さないように、アプリごと終わる
    }

    // いちばん速い画面モード（120Hz など）か、60Hz に近いモードを頼む。選ぶのは Android なので、結果は実測で見る
    internal static void SetHighRefresh(bool high)
    {
        if (current is not MainActivity me) return;
        me.RunOnUiThread(() =>
        {
#pragma warning disable CA1422
            Display? display = OperatingSystem.IsAndroidVersionAtLeast(30) ? me.Display : me.WindowManager?.DefaultDisplay;
#pragma warning restore CA1422
            if (display?.GetMode() is not Display.Mode now || display.GetSupportedModes() is not { } modes || me.Window?.Attributes is not { } at) return;
            var same = modes.Where(m => m.PhysicalWidth == now.PhysicalWidth && m.PhysicalHeight == now.PhysicalHeight).ToArray();
            DisplayModes = string.Join("・", same.Select(m => $"{m.RefreshRate:0}").Distinct());
            var best = high ? same.MaxBy(m => m.RefreshRate) : same.MinBy(m => Math.Abs(m.RefreshRate - 60));
            if (best == null) return;
            at.PreferredDisplayModeId = best.ModeId;
            me.Window.Attributes = at;
        });
    }

    // ログを「ダウンロード」に保存する（Android 10 以上は、自分のファイルを置くだけなら許可はいらない）
    private static Android.Net.Uri? SaveLog(string text)
    {
        try
        {
            if (current?.ContentResolver is not { } files) return null;
            using var about = new ContentValues();
            about.Put("_display_name", $"TakeTaiko-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            about.Put("mime_type", "text/plain");
            if (files.Insert(MediaStore.Downloads.ExternalContentUri, about) is not { } uri) return null;
            using Stream? to = files.OpenOutputStream(uri);
            if (to == null) return null;
            to.Write(System.Text.Encoding.UTF8.GetBytes(text));
            return uri;
        }
        catch (Exception ex) { Log.Error(Tag, "ログを保存できない: " + ex); return null; }
    }

    // ログを、ダウンロードに保存・コピー・共有画面を開く。保存できたら true
    internal static bool ShareLog()
    {
        string text = ProbeLog.Text();
        Android.Net.Uri? uri = SaveLog(text);
        if (current is not MainActivity me) return false;
        me.RunOnUiThread(() =>
        {
            try
            {
                if (me.GetSystemService(ClipboardService) is ClipboardManager clip) clip.PrimaryClip = ClipData.NewPlainText("TakeTaiko log", text);
                var send = new Intent(Intent.ActionSend).SetType("text/plain");
                if (uri == null) send.PutExtra(Intent.ExtraText, text);
                else { send.PutExtra(Intent.ExtraStream, uri); send.AddFlags(ActivityFlags.GrantReadUriPermission); }
                me.StartActivity(Intent.CreateChooser(send, "ログを送る"));
            }
            catch (Exception ex) { Log.Error(Tag, "共有画面を開けない: " + ex); }
        });
        return uri != null;
    }

    private void HideBars()
    {
        if (Window == null) return;
#pragma warning disable CA1422, CS0618
        Window.DecorView.SystemUiFlags = SystemUiFlags.ImmersiveSticky | SystemUiFlags.HideNavigation | SystemUiFlags.Fullscreen
            | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation | SystemUiFlags.LayoutStable;
#pragma warning restore CA1422, CS0618
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) HideBars();
    }

    // テーマが変わったときなどに、Android が画面だけを作り直すことがある。raylib は作り直しに対応していなくて、
    // 「ゲームの終わりを待つ Android」と「画面ができるのを待つ raylib」で固まる。固まる前にアプリごと終わって、開き直してもらう
    protected override void OnDestroy()
    {
        if (IsChangingConfigurations || !ProbeApp.WindowReady)
        {
            ProbeLog.Add("画面の作り直し：アプリごと開き直す");
            // 先に「もう一度開いて」と頼んでおく（終わるだけだと、閉じたままになる）。ユーザーが自分で閉じたときは頼まない
            if (IsChangingConfigurations && PackageManager?.GetLaunchIntentForPackage(PackageName!) is { } again)
                StartActivity(again.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTask));
            Process.KillProcess(Process.MyPid());
        }
        base.OnDestroy();
    }

    // ほかのアプリに切り替えている間は音を止める
    protected override void OnPause() { Bass.Pause(); base.OnPause(); }
    protected override void OnResume() { base.OnResume(); Bass.Start(); }
}
