using Android.App;
using Android.Content.PM;

namespace TakeTaiko.Mobile;

[Activity(MainLauncher = true, Exported = true, Label = "TakeTaiko おためし", LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.SensorLandscape, Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode | ConfigChanges.Density
        | ConfigChanges.Mcc | ConfigChanges.Mnc | ConfigChanges.Locale | ConfigChanges.LayoutDirection | ConfigChanges.FontScale
        | ConfigChanges.Touchscreen | ConfigChanges.ColorMode)]
[MetaData("android.app.lib_name", Value = "raylib")]
public class MainActivity : TakeActivity
{
    internal static byte[] Font = [];

    protected override void Prepare()
    {
        using Stream from = Assets!.Open("NotoSansJP-Regular.ttf");
        using var to = new MemoryStream();
        from.CopyTo(to); Font = to.ToArray();
    }
    protected override void RunGame() => ProbeApp.Run();
    protected override string LogText() => ProbeLog.Text();
    protected override bool WindowReady => ProbeApp.WindowReady;
}
