namespace TakeTaikoSimulator.Platform;

// Android 版（mobile/Game）と本体をつなぐ所。PC 版では全部 null のままで、何も変わらない
public static class MobileHost
{
    public static bool Active { get; internal set; } = OperatingSystem.IsAndroid();

    // アプリの版（"0.2.0" など）。PC 版では空
    public static string Version = "";
    // ログを保存して、送る画面を開く（設定の「データ」）
    public static Func<bool>? SaveLog;

    // 設定を読んだあと（スマホ用の初期値を入れる）
    public static Action? ConfigLoaded;
    // 毎フレーム、画面の処理の前（タッチを、太鼓のキーに直す）
    public static Action? BeforeUpdate;
    // 1920×1080 の絵を画面に出したあと（太鼓とボタンを重ねて描く）
    public static Action? AfterCompose;
}
