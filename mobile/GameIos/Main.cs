using ManagedBass;
using ManagedBass.Mix;
using TakeTaikoSimulator.Diagnostics;
using TakeTaikoSimulator.Platform;
using UIKit;

namespace TakeTaiko.Mobile;

// iPhone・iPad 版の入り口。中身は PC 版と同じで、太鼓とボタンは Android 版（../Game/TouchDrum.cs）と同じ
internal static class IosMain
{
    private static void Main(string[] args)
    {
        // 本体は「exe の横」にデータを置く作りなので、その場所をアプリの「書類」にする（「ファイル」アプリや PC から見える）
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", TakeActivity.Documents + "/");
        TakeActivity.FindLibraries(typeof(IosMain).Assembly, typeof(Raylib_cs.Raylib).Assembly, typeof(Bass).Assembly, typeof(BassMix).Assembly);
        TakeActivity.First = () => new StartController();
        TakeActivity.LogText = LogText;
        TakeActivity.RunGame = () =>
        {
            MobileHost.Version = "iOS " + Foundation.NSBundle.MainBundle.InfoDictionary["CFBundleShortVersionString"];
            MobileHost.SaveLog = TakeActivity.ShareLog;
            MobileHost.SavePicture = TakeActivity.SavePicture;
            MobileHost.CanVibrate = TakeActivity.IsPhone;
            MobileHost.ConfigLoaded = TouchDrum.FixConfig;
            MobileHost.BeforeUpdate = TouchDrum.Update;
            MobileHost.AfterCompose = TouchDrum.Draw;
            MobileHost.Open = TakeActivity.Open;
            MobileHost.PrepareAudio = TakeActivity.PrepareAudio;
            TakeActivity.Background = TakeTaikoSimulator.Audio.AudioManager.SetBackground;
            TakeTaikoSimulator.Program.Start();
        };
        UIApplication.Main(args, null, typeof(AppDelegate));
    }

    private static string LogText()
    {
        string head = $"TakeTaiko iOS {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{TakeActivity.Device}\n使える画面の速さ {TakeActivity.DisplayModes}Hz\n{TouchDrum.Summary()}\n\n";
        try
        {
            using var file = new FileStream(Path.Combine(LogPaths.RunFolder, "System", "TaikoSim.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var read = new StreamReader(file);
            return head + read.ReadToEnd();
        }
        catch (Exception ex) { return head + "ログのファイルを読めない: " + ex.Message; }
    }
}
