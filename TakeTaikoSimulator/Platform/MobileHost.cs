namespace TakeTaikoSimulator.Platform;

// Android 版（mobile/Game）・iPhone と iPad 版（mobile/GameIos）と本体をつなぐ所。PC 版では全部 null のままで、何も変わらない
public static class MobileHost
{
    public static bool Active { get; internal set; } = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    // アプリの版（"0.2.0" など）。PC 版では空
    public static string Version = "";
    // ログを保存して、送る画面を開く（設定の「データ」）
    public static Func<bool>? SaveLog;

    // 結果の画面の絵（PNG のファイル）を、「写真」に入れる。裏のスレッドから呼ばれる。入れられたら true（iPhone は許可を待つので、頼めたら true）
    public static Func<string, bool>? SavePicture;
    // できた動画（mp4 のファイル）を「写真」に入れて、元のファイルを消す。返すのは、あとで開くときの名前。入れられなければ null
    public static Func<string, string?>? SaveVideo;
    // 「写真」に入れた動画を、見る（share が true なら、ほかのアプリに送る画面を出す）
    public static Action<string, bool>? OpenVideo;
    // 曲や段位の足し方（曲が無い画面・設定の「曲」）
    public static string AddSongs => OperatingSystem.IsIOS()
        ? "「ファイル」アプリの TakeTaiko に、曲やスキンの zip かフォルダを置いて、アプリを開き直します"
        : "パソコンの「スマホに入れる.cmd」で送るか、zip をスマホの Android/media/（TakeTaiko）/Songs に置いて、アプリを開き直します";

    // 設定を読んだあと（スマホ用の初期値を入れる）
    public static Action? ConfigLoaded;
    // 毎フレーム、画面の処理の前（タッチを、太鼓のキーに直す）
    public static Action? BeforeUpdate;
    // 1920×1080 の絵を画面に出したあと（太鼓とボタンを重ねて描く）
    public static Action? AfterCompose;
    // フォルダ・Web ページを開く（iPhone・iPad は Process.Start が使えない）。null なら PC と同じやり方
    public static Action<string>? Open;
    // TakeAudio で鳴らす前に、OS の音の設定をする（iPhone・iPad）。返す値は、出口に渡したあと聞こえるまでの遅れ(ms)
    public static Func<double>? PrepareAudio;
    // 振動できる機械か（iPad はできない）
    public static bool CanVibrate = true;

    // 画面のボタンで押す、設定の「システムキー」
    public static Raylib_cs.KeyboardKey Key(Configs.SystemAction action) => Configs.ConfigManager.Key.SystemKeys.GetValueOrDefault(action);

    // 操作の説明。スマホにキーは無いので、画面のボタンの名前に変える。PC 版ではそのまま返す
    public static string Hint(string text) => !Active ? text : text
        .Replace("Shift+Enter：改行　", "").Replace("・Enter", "").Replace("Enter：", "決定：")
        .Replace("Esc：戻る", "戻る：前の画面へ").Replace("Esc", "戻る")
        .Replace("設定（F1）の「一般」", "右上の［設定］の「曲」");
}
