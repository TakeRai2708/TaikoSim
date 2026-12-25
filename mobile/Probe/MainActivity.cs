using System.Runtime.InteropServices;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Util;
using Android.Views;
using ManagedBass;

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
    internal static string Device = "", DisplayModes = "";
    private static MainActivity? current;

    protected override unsafe void OnCreate(Bundle? state)
    {
        current = this;
        Device = $"{Build.Manufacturer} {Build.Model} / Android {Build.VERSION.Release}";
        using (Stream from = Assets!.Open("NotoSansJP-Regular.ttf"))
        using (var to = new MemoryStream()) { from.CopyTo(to); Font = to.ToArray(); }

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
        catch (Exception ex) { Log.Error(Tag, "止まった: " + ex); }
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
            Log.Info(Tag, "画面の作り直し：アプリごと開き直す");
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
