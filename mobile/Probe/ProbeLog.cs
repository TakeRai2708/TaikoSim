using System.Text;
#if ANDROID
using Android.Util;
#endif

namespace TakeTaiko.Mobile;

// 測った数字と起きたことを全部ためておく。「ログを出す」で TakeActivity.ShareLog がファイルにする
internal static class ProbeLog
{
    private const int Limit = 4000;   // これより古い行から捨てる
    private static readonly Queue<string> lines = new();

    public static void Add(string text)
    {
#if ANDROID
        Log.Info(TakeActivity.Tag, text);
#else
        Console.WriteLine(text);
#endif
        lock (lines)
        {
            lines.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {text}");
            if (lines.Count > Limit) lines.Dequeue();
        }
    }

    public static string Text()
    {
        var s = new StringBuilder();
        s.AppendLine($"TakeTaiko {ProbeApp.Os} おためし {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        s.AppendLine(TakeActivity.Device);
        s.AppendLine($"使える画面の速さ {TakeActivity.DisplayModes}Hz / {TakeActivity.AudioInfo}");
        s.AppendLine();
        lock (lines) foreach (string line in lines) s.AppendLine(line);
        return s.ToString();
    }
}
