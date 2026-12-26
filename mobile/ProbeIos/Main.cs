using Foundation;
using ManagedBass;
using UIKit;

namespace TakeTaiko.Mobile;

internal static class Program
{
    private static void Main(string[] args)
    {
        TakeActivity.FindLibraries(typeof(Program).Assembly, typeof(Raylib_cs.Raylib).Assembly, typeof(Bass).Assembly);
        MainActivity.Font = File.ReadAllBytes(NSBundle.MainBundle.PathForResource("NotoSansJP-Regular", "ttf")!);
        TakeActivity.RunGame = ProbeApp.Run;
        TakeActivity.LogText = ProbeLog.Text;
        UIApplication.Main(args, null, typeof(AppDelegate));
    }
}

// Android 版の MainActivity と同じ名前：お試しアプリの中身（../Probe）がここから字を読む
internal static class MainActivity
{
    internal static byte[] Font = [];
}
