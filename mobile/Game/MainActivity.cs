using Android.App;
using Android.Content.PM;
using Android.Content;
using TakeTaikoSimulator;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Platform;

namespace TakeTaiko.Mobile;

[Activity(Exported = false, Label = "TakeTaiko", LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.SensorLandscape, Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode | ConfigChanges.Density
        | ConfigChanges.Mcc | ConfigChanges.Mnc | ConfigChanges.Locale | ConfigChanges.LayoutDirection | ConfigChanges.FontScale
        | ConfigChanges.Touchscreen | ConfigChanges.ColorMode)]
[MetaData("android.app.lib_name", Value = "raylib")]
public class MainActivity : TakeActivity
{
    // ゲームのフォルダ：内部ストレージ/Android/media/io.github.takerai2708.taketaiko
    //   スマホの「マイファイル」や、USB でつないだ PC から見える所。許可もいらない
    internal static string SetFolder(Context context)
    {
#pragma warning disable CA1422, CS0618
        string? media = context.GetExternalMediaDirs()?.FirstOrDefault(d => d != null)?.AbsolutePath;
#pragma warning restore CA1422, CS0618
        string folder = media ?? context.GetExternalFilesDir(null)?.AbsolutePath ?? context.FilesDir!.AbsolutePath;
        // 本体は「exe の横」にデータを置く作りなので、その場所をこのフォルダにする
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", folder + "/");
        return folder;
    }

    protected override void Prepare() => SetFolder(this);

    protected override void RunGame()
    {
        MobileHost.ConfigLoaded = TouchDrum.FixConfig;
        MobileHost.BeforeUpdate = TouchDrum.Update;
        MobileHost.AfterCompose = TouchDrum.Draw;
        Program.Start();
    }

    protected override string LogText()
    {
        string head = $"TakeTaiko Android {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{Device}\n使える画面の速さ {DisplayModes}Hz / {AudioInfo}\n{TouchDrum.Summary()}\n\n";
        try
        {
            string path = Path.Combine(TakeTaikoSimulator.Diagnostics.LogPaths.RunFolder, "System", "TaikoSim.log");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var read = new StreamReader(file);
            return head + read.ReadToEnd();
        }
        catch (Exception ex) { return head + "ログのファイルを読めない: " + ex.Message; }
    }

    protected override bool WindowReady => TouchDrum.Started;
}
