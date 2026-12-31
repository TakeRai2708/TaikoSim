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
    // ゲームのデータ：Android/data/io.github.takerai2708.taketaiko/files（アプリ専用。曲・スキン・設定・記録・ログ）
    //   0.1.1 までは Android/media に置いていた。そこは Android が写真や音楽として管理する所で、
    //   前に置かれた絵が「見えないのに、書くと『もうある』と断られる」ことがあった（12/25 たけらいの S25 Ultra）。ギャラリーにも出てしまう
    internal static string SetFolder(Context context)
    {
        string folder = context.GetExternalFilesDir(null)?.AbsolutePath ?? context.FilesDir!.AbsolutePath;
        // 本体は「exe の横」にデータを置く作りなので、その場所をこのフォルダにする
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", folder + "/");
        return folder;
    }

    // 受け取り口：内部ストレージ/Android/media/io.github.takerai2708.taketaiko の Songs・Skins
    //   スマホの「マイファイル」や、USB でつないだ PC から置ける所。開いたときに、中身をゲームのデータへ移す
    internal static string? InboxFolder(Context context)
    {
#pragma warning disable CA1422, CS0618
        return context.GetExternalMediaDirs()?.FirstOrDefault(d => d != null)?.AbsolutePath;
#pragma warning restore CA1422, CS0618
    }

    internal static string AppVersion(Context context) => context.PackageManager?.GetPackageInfo(context.PackageName!, (PackageInfoFlags)0)?.VersionName ?? "";

    protected override void Prepare() => SetFolder(this);

    protected override void RunGame()
    {
        MobileHost.Version = AppVersion(this);
        MobileHost.SaveLog = ShareLog;
        MobileHost.SavePicture = SavePicture;
        MobileHost.SaveVideo = SaveVideo;
        MobileHost.OpenVideo = OpenVideo;
        TakeTaikoSimulator.Video.ReplayVideo.CreateWriter = (path, _, options) => new MediaCodecWriter(path, options);
        TakeTaikoSimulator.Video.ReplayVideo.OtherFolder = Path.Combine(CacheDir!.AbsolutePath, "Video");
        MobileHost.ConfigLoaded = TouchDrum.FixConfig;
        MobileHost.BeforeUpdate = TouchDrum.Update;
        MobileHost.AfterCompose = TouchDrum.Draw;
        Background = TakeTaikoSimulator.Audio.AudioManager.SetBackground;
        Program.Start();
    }

    protected override string LogText()
    {
        string head = $"TakeTaiko Android {MobileHost.Version} {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{Device}\n使える画面の速さ {DisplayModes}Hz / {AudioInfo}\n{TouchDrum.Summary()}\n\n";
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
