namespace TakeTaikoSimulator.Diagnostics;

// 予想していないエラーで落ちるとき、理由と場所をログ（Logs\…\System\TaikoSim.log）に残す（12/22 レビューの②）
//   Release は黒い画面が無いので、前は何も残らずに消えていた
public static class CrashLog
{
    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("ゲームが落ちました", e.ExceptionObject);
        // 裏の処理の、だれも受け取らなかったエラー。ゲームは止まらないので、ログに残すだけ
        TaskScheduler.UnobservedTaskException += (_, e) => Write("裏の処理でエラーがありました", e.Exception);
    }

    private static void Write(string title, object error)
    {
        try { Console.WriteLine($"[エラー] {DateTime.Now:yyyy-MM-dd HH:mm:ss} {title}（版 {typeof(CrashLog).Assembly.GetName().Version}）\n{error}"); }
        catch { }   // ログに書けなくても、落ちる理由を増やさない
    }
}
