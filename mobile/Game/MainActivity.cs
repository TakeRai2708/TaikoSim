using Android.App;
using Android.Content.PM;
using System.IO.Compression;
using TakeTaikoSimulator;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Platform;

namespace TakeTaiko.Mobile;

[Activity(MainLauncher = true, Exported = true, Label = "TakeTaiko", LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.SensorLandscape, Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode | ConfigChanges.Density
        | ConfigChanges.Mcc | ConfigChanges.Mnc | ConfigChanges.Locale | ConfigChanges.LayoutDirection | ConfigChanges.FontScale
        | ConfigChanges.Touchscreen | ConfigChanges.ColorMode)]
[MetaData("android.app.lib_name", Value = "raylib")]
public class MainActivity : TakeActivity
{
    private static string folder = "";

    // ゲームのフォルダ：内部ストレージ/Android/media/io.github.takerai2708.taketaiko
    //   スマホの「マイファイル」や、USB でつないだ PC から見える所。許可もいらない
    protected override void Prepare()
    {
#pragma warning disable CA1422, CS0618
        string? media = GetExternalMediaDirs()?.FirstOrDefault(d => d != null)?.AbsolutePath;
#pragma warning restore CA1422, CS0618
        folder = media ?? GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath;
        // 本体は「exe の横」にデータを置く作りなので、その場所をこのフォルダにする
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", folder + "/");
    }

    protected override void RunGame()
    {
        Unpack();
        MobileHost.ConfigLoaded = TouchDrum.FixConfig;
        MobileHost.BeforeUpdate = TouchDrum.Update;
        MobileHost.AfterCompose = TouchDrum.Draw;
        Program.Start();
    }

    // 最初の起動・アプリを更新したあと：フォント・シンプルスキン・打音を取り出す（ユーザーの曲・記録・ほかのスキンは触らない）
    private void Unpack()
    {
        string mark = Path.Combine(folder, "Assets", "unpacked.txt");
        string version = PackageManager!.GetPackageInfo(PackageName!, 0)!.LastUpdateTime.ToString();
        foreach (string name in new[] { "Songs", "Skins" }) Directory.CreateDirectory(Path.Combine(folder, name));
        if (File.Exists(mark) && File.ReadAllText(mark) == version) return;
        using var copy = new MemoryStream();
        using (Stream from = Assets!.Open("bundle.zip")) from.CopyTo(copy);
        using (var zip = new ZipArchive(copy)) zip.ExtractToDirectory(folder, overwriteFiles: true);
        File.WriteAllText(mark, version);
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
