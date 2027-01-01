
namespace TakeTaikoSimulator.Configs
{
    // フルスクリーンの方式
    /// <summary>演奏中のどんちゃん：ふつう／1秒に15コマ／表示しない（1/2。GPU・CPU の弱い PC 用）</summary>
    public enum PlayCharaMode { Normal, Fps15, Hidden }

    public enum FullscreenType
    {
        Borderless, // 枠なしで画面いっぱい
        Exclusive,  // 本物のフルスクリーン(画面の解像度ごと切り替わる)
    }

    // 打鍵の時刻をどう扱うか（60HzはTaikøNauts風の実験モード）。
    public enum InputTimingMode
    {
        HighPrecision,
        Compatible60Hz,
    }

    public enum RecordGroup { Easy, Normal, Hard, Oni, OniAndUra }

    // 演奏オプションの「ランダム」（Charts/NoteOptions.cs）。しない／きまぐれ（21%）／でたらめ（51%）
    public enum NoteRandom { Off, Kimagure, Detarame }

    // ゲーム全体の設定
    public class GameConfig
    {
        public const string FileName = "GameConfig.json";

        // 曲を入れてるフォルダの場所。空なら exe の横の Songs フォルダを使う（12/22 たけらい「スキンと曲のフォルダを指定できるようにしたい。json でも」）
        //   例: "D:\\TaikoSongs"。設定の「曲」でも変えられる。書き方は DataPaths.Folder
        //   記録（王冠・スコア・お気に入り）は、このフォルダから見た場所で覚えている。中の並びが同じなら、場所を変えても残る
        public string SongsFolder { get; set; } = "";

        // 選べる解像度(TaikoNautsと同じ)
        public static readonly (int Width, int Height)[] Resolutions =
        {
            (1920, 1080),
            (1600, 900),
            (1366, 768),
            (1280, 720),
            (1024, 600),
        };

        // オフセットの範囲(ミリ秒)
        public const int OffsetMin = -150;
        public const int OffsetMax = 150;

        // 音オフセット(ミリ秒)：判定のタイミングごとずらす
        // マイナスで早く、プラスで遅く
        //   初期値は −6（12/5 たけらい「これをデフォでいい」）：TakeAudio・BASS とも、0 だと叩いたズレの平均が −5〜−8ms（早い）で、
        //   −6 にすると ADAMAS で平均 −1.5ms・良 97.9% になった。TaikøNauts で遊び慣れた叩き方に合う
        //   12/20 たけらい「コードで -9 にして、そこから設定で変える。設定の表示は ±0 から」：
        //     土台はコード（BaseAudioOffsetMs）。12/21 たけらい「−3 のほうが音オフセットやりやすい」で -9 → -3、さらに 12/21「土台はー１４にして」で -14。設定の AudioOffsetMs は、そこからの調整分（初期値 0）
        //     判定に使うのは EffectiveAudioOffsetMs（= 土台 + 設定）
        public const int BaseAudioOffsetMs = -14;   // 12/28 たけらい「リリース版のオフセットをベースにして」：リリース版の設定が −12 ＋ −2 だった（12/23 は −12）
        public const int DefaultAudioOffsetMs = 0;
        public int AudioOffsetMs { get; set; } = DefaultAudioOffsetMs;
        [System.Text.Json.Serialization.JsonIgnore]
        public int EffectiveAudioOffsetMs => Video.VideoClock.Active ? 0 : BaseAudioOffsetMs + AudioOffsetMs;   // 動画は、聞こえるまでの遅れが無いので 0
        // 12/20：設定の音オフセットを「土台からの調整分」に変えたとき、前の値（ずらす量そのもの）を一度だけ 0 にしたか
        //   そのままだと、たとえば前の -6 が -9 + -6 = -15 になってしまうため。音声プリセットの値も 0 にする
        public bool AudioOffsetRelativeMigrated { get; set; } = false;

        // 譜面オフセット(ミリ秒)：音符の見た目(表示位置)だけずらす。判定は変わらない
        // マイナスで早く、プラスで遅く
        //   音オフセットと同じで、設定は土台からの調整分（初期値 0）。土台は、同じく 12/28 のリリース版の設定（+1）
        public const int BaseChartOffsetMs = 1;
        public int ChartOffsetMs { get; set; } = 0;
        [System.Text.Json.Serialization.JsonIgnore]
        public int EffectiveChartOffsetMs => Video.VideoClock.Active ? 0 : BaseChartOffsetMs + ChartOffsetMs;
        // 12/28：土台を −12／0 から −14／+1 に変えたとき、自分で合わせてあった値（0 以外）を一度だけ直したか
        public bool OffsetBase1228Migrated { get; set; } = false;
        /// <summary>前の土台のときの調整分 → 今の土台での調整分。自分で合わせてあった人は、実際のずれが変わらない。0（合わせていない）なら 0 のまま、新しい土台になる</summary>
        public static int FromOldBase(int value, int oldBase, int newBase) => value == 0 ? 0 : Math.Clamp(value + oldBase - newBase, OffsetMin, OffsetMax);

        // UI の色（"Dark" ダーク／"Pink" ピンク）。11/26 たけらい：初回セットアップで選ぶ。選ぶまではダーク
        public string UiTheme { get; set; } = "Dark";

        // 設定・着せ替え・管理・オンラインの後ろで動くもの（UI/BackMotion.cs の BackMotionKind。12/28）
        public string BackgroundMotion { get; set; } = "Lines";

        // 演奏を軽くする設定（1/2 たけらい「背景のアニメーションを静止画にする。どんちゃんを非表示or15fps化」）。次の曲から変わる
        //   動画を作るときは、本当の時間より遅くてもよいので、いつもふつうに動かす
        public bool StillPlayBackground { get; set; } = false;
        public PlayCharaMode PlayChara { get; set; } = PlayCharaMode.Normal;

        // ウィンドウの大きさ(Resolutions のどれか)
        public int WindowWidth { get; set; } = 1280;
        public int WindowHeight { get; set; } = 720;

        // フルスクリーンにするか
        public bool Fullscreen { get; set; } = false;

        // フルスクリーンの方式（11/8 から使っていない。前の設定ファイルを読めるように残しているだけ。
        //   フルスクリーンはいつも本物のフルスクリーン。Graphics/Screen.cs の ApplyWindowMode）
        public FullscreenType FullscreenType { get; set; } = FullscreenType.Borderless;

        // 描画方式（OpenGL / DirectX 11 / Vulkan。変えたら再起動。Graphics/GraphicsBackend.cs）
        //   12/9 たけらい「直すぞ」：初期値を OpenGL にもどした（11/22〜12/9 は DirectX 11）。
        //   友達の PC（RTX 4060 Ti）で、DirectX 11 だとキーが効かない・起動中に応答なしになり、OpenGL では両方とも出なかった
        public Graphics.GraphicsBackendType GraphicsBackend { get; set; } = Graphics.GraphicsBackendType.OpenGL;

        // 描画方式を一度だけ OpenGL にしたか（12/9）。DirectX 11 が初期値だったころの設定ファイルには、選んでいなくても
        //   "DirectX11" が書かれているので、初期値を変えただけでは今の人は OpenGL にならない。ConfigManager.LoadAll で1回だけ OpenGL にする。
        //   そのあとに設定で DirectX 11 / Vulkan を選んだら、そのまま使う
        public bool GraphicsOpenGLMigrated { get; set; } = false;

        // 窓とキー入力を、raylib と SDL3 のどちらで動かすか（12/27。変えたら再起動。AppWindow.cs）。今は Mac だけで選べる
        public WindowSystemType WindowSystem { get; set; } = WindowSystemType.Raylib;

        // 垂直同期
        public bool VSync { get; set; } = false;

        // 目標フレームレート(0 は無制限。1〜29 は選べない)
        public const int TargetFpsLeast = 30;
        public int TargetFps { get; set; } = 60;

        // 12/3 たけらい「確定だけにして、設定画面のデバッグ項目でオンオフだけ」「高精度、60/s打 on だ！」：
        //   入力方式（高精度／60Hz互換）と60打/秒制限は、設定ファイルに持たない。入力は高精度で固定。
        //   60打/秒制限は起動のたびに ON。設定の「デバッグ」で OFF にできる（DrumInputScheduler.LimitTo60PerSecond。保存しない）。
        //   古い GameConfig.json に InputTiming・LimitDrumHitsTo60PerSecond が残っていても読み込まず、次の保存で消える。

        // 選曲画面の演奏オプション。初期値は手動、切り替えた状態は保存する。
        public bool AutoPlay { get; set; } = false;

        // 0は譜面どおり。正の値はTJAのSCROLLに掛ける表示倍率(判定時刻は変えない)。
        public float HiSpeed { get; set; } = 0f;

        // オート演奏の連打の速さ(1秒に何打)。0 ならオートは連打・風船を叩かない
        // 範囲は OpenTaiko と同じ 0〜1000。初期値は今までと同じ 20(50msごと)
        // 風船もこの速さで叩く。この速さで終わりまでに割れないときは、終わるギリギリで割れる叩き方(OpenTaiko と同じ)にする
        public int AutoRollPerSecond { get; set; } = 20;
        public const int AutoRollMin = 0;
        public const int AutoRollMax = 1000;

        // オート演奏の良・可・不可の割合(%)。合計が100でなくても、割合として使う(全部0なら全部良)
        //   初期値は今までと同じ全部良
        public int AutoGoodPercent { get; set; } = 100;
        public int AutoOkPercent { get; set; } = 0;
        public int AutoBadPercent { get; set; } = 0;
        public const int AutoPercentMin = 0;
        public const int AutoPercentMax = 100;

        // オートの良・可・不可の出方を、同じ曲・同じ難易度・同じ割合なら毎回同じにするか(false なら毎回ランダム)
        public bool AutoFixedPattern { get; set; } = false;

        // 音色(ドン・カッの音)。HitSounds フォルダの中のフォルダ名。空ならスキンの音(Audio/HitSounds.cs)
        public string HitSound { get; set; } = "";

        // 演奏画面の左下に、良・可・不可・連打数の板を出すか
        public bool ShowScoreboard { get; set; } = true;

        // ミニ太鼓の光の重なり：ドンとカッが一緒に光ったとき、カッ（縁）を上に描くか。false ならドン（面）が上（12/23 たけらい「設定で変えれるように」）
        //   12/25 TaikøNauts の録画で、4つ同時に光ったコマはカッが上だった → 初めの値をカッが上に。前の版で保存された「ドンが上」も、一度だけ直す
        public bool MiniTaikoKaOnTop { get; set; } = true;
        public bool MiniTaikoOrderMigrated { get; set; } = false;

        // ===== スマホの太鼓（設定の「太鼓」。PC では使わない。12/25 たけらい） =====
        public int TouchDrumSize { get; set; } = 100;    // 大きさ[%]
        public int TouchDrumAlpha { get; set; } = 40;    // 濃さ[%]
        public int TouchDrumUp { get; set; } = 0;        // 上へずらす量（1920×1080 の px。マイナスで下）
        public int TouchKaHeight { get; set; } = 60;     // 演奏中に、画面の下からどこまでをカッにするか[%]（12/26 たけらい：前の 50% の 20% 増し）
        public bool TouchVibration { get; set; } = false;   // 叩いたら振動
        public const int TouchSizeMin = 60, TouchSizeMax = 120, TouchUpMin = -80, TouchUpMax = 120, TouchKaMin = 40, TouchKaMax = 80;

        // ===== 演奏オプション（11/12 たけらい。UI/PlayOptionsPanel.cs） =====
        // ドロン：音符の絵を消す（下の文字「ドン・カッ・連打・ふうせん」だけ流れる）
        public bool Doron { get; set; } = false;
        // あべこべ：ドン⇔カッ を全部入れかえる
        public bool Abekobe { get; set; } = false;
        // ランダム：音符ごとに、決まった確率で ドン⇔カッ を入れかえる
        public NoteRandom Random { get; set; } = NoteRandom.Off;
        // 演奏速度：曲そのものの速さ（1.0 がふつう）。選べる値は PlaySpeeds（A-Style のアイコンがある値だけ）
        //   音の高さも一緒に変わる。段位道場・2人プレイ・特訓モードでは使わない（PlayScene）
        public float PlaySpeed { get; set; } = 1f;
        public static readonly float[] PlaySpeeds = { 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 1.0f, 1.1f, 1.2f, 1.3f, 1.4f, 1.5f, 2.0f };
        // ボイス：演奏中のコンボの声（50コンボ…）を鳴らすか
        public bool ComboVoice { get; set; } = true;

        // 王冠・スコアランクの獲得数で表示する難易度。曲ごとの記録はそのまま。
        public RecordGroup RecordGroup { get; set; } = RecordGroup.OniAndUra;

        // デバッグ記録(CSV)を取るか。ON の間、Logs/Debug_日付_時間/ に frames.csv・events.csv・input.csv を書く
        //   (前の「入力診断CSV保存」はこれに入った。入力の記録は input.csv)
        public bool DebugLog { get; set; } = false;

        // 重さの内訳(どこに何 ms かかっているか)を画面の右上に出すか
        public bool ShowPerfOverlay { get; set; } = false;

        // 実際に使っている音声エンジンを画面の右上に出すか
        public bool ShowAudioEngineOverlay { get; set; } = false;

        // 画面切り替えの演出を省き、Esc 長押しで終了する
        public bool DopagakiMode { get; set; }
        public FastOptions Fast { get; set; } = new();
        public int LastProfile { get; set; }
        public int LastSide { get; set; }
        public int LastKeySet { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public FastOptions? EnabledFast => DopagakiMode && !Scenes.SceneManager.IsOnline ? Fast : null;

        // 「ランダムにえらぶ」の条件（1/2）。難易度は CourseType の数（-1 は全部、5 はおにの表と裏）。★の上が 10 なら、11 以上も
        public int RandomCourse { get; set; } = -1;
        public int RandomLow { get; set; } = 1;
        public int RandomHigh { get; set; } = 10;

        // リプレイを動画にするときの設定（12/31。選べる値は Video/VideoOptions.cs）。音量の -1 は「ゲームの音量のバランスに合わせる」
        public int VideoFps { get; set; } = 60;
        public int VideoMbps { get; set; } = 24;
        public int VideoHeight { get; set; } = 1080;
        public int VideoMusicVolume { get; set; } = -1;
        public int VideoSeVolume { get; set; } = -1;
        public bool VideoResult { get; set; } = true;
        public bool VideoScoreboard { get; set; } = true;

        // FPSを表示するか
        public bool ShowFps { get; set; } = true;

        // マウスを置いた所の座標(1920×1080)を出すか。素材の位置を自分で直すとき用(11/11)
        public bool ShowCursorPosition { get; set; } = false;

        // 設定の「デバッグ」カテゴリを出すか(11/26)。ふつうは隠しておいて、裏コマンドで出す：
        //   設定を開いているときに キーボードで d・e・b・u・g と打つ か、上の「設定」の文字を7回クリック。もう一度やると隠れる
        public bool DebugMenu { get; set; } = false;

        // 演奏中のデバッグ用のキー(F3 表示・F8 入力診断・F10 見た目)を使うか(11/26)
        //   段位道場の F3(強制終了)は、これと関係なく使える
        public bool DebugPlayKeys { get; set; } = true;

        // 前からあるデータのネームプレート "00" を、一度だけ「おまかせ」（1P 02・2P 03）に変えたか(11/26 たけらい「おまかせ」)
        //   前は、データを作ると "00" が書かれていた（選んでいなくても）。変えたあとに着せ替えで 00 を選べば、そのまま 00
        public bool NamePlateAutoMigrated { get; set; } = false;

        // エントリーで 60秒さわらないときに、スキンのデモ画面を流すか（12/30。Scenes/Entry/DemoScene.cs）
        public bool DemoScreen { get; set; } = true;

        // リザルトの自動スクリーンショット
        //   12/30 たけらい「自己べ以外にもフルコンボ、ドンダフルコンボでとれるように設定項目増やそ」→ 1つずつオンオフ
        public bool ResultShotBest { get; set; } = true;
        public bool ResultShotFullCombo { get; set; } = true;
        public bool ResultShotDonda { get; set; } = true;
        public bool ResultShotEvery { get; set; } = false;

        // Discord の「プレイ中」に、今なにをしているかを出すか(11/11)
        public bool DiscordPresence { get; set; } = true;

        // Discord に曲名を出さないか(ON なら難易度だけ出す)
        public bool DiscordHideSongTitle { get; set; } = false;

        // おかしな値を直す
        public void Fix()
        {
            Fast ??= new();
            Fast.Fix();
            SongsFolder ??= "";
            if (!Enum.IsDefined(RecordGroup)) RecordGroup = RecordGroup.OniAndUra;
            if (!Enum.IsDefined(WindowSystem)) WindowSystem = WindowSystemType.Raylib;
            if (!Enum.IsDefined(GraphicsBackend)) GraphicsBackend = Graphics.GraphicsBackendType.OpenGL;
            if (!float.IsFinite(HiSpeed) || HiSpeed < 0f) HiSpeed = 0f;
            HiSpeed = Math.Min(HiSpeed, 100f);
            if (!Enum.IsDefined(Random)) Random = NoteRandom.Off;
            if (!Enum.IsDefined(PlayChara)) PlayChara = PlayCharaMode.Normal;
            // 演奏速度は、選べる値のうち一番近いものにそろえる
            PlaySpeed = float.IsFinite(PlaySpeed) ? PlaySpeeds.MinBy(s => Math.Abs(s - PlaySpeed)) : 1f;
            AutoRollPerSecond = Math.Clamp(AutoRollPerSecond, AutoRollMin, AutoRollMax);
            AutoGoodPercent = Math.Clamp(AutoGoodPercent, AutoPercentMin, AutoPercentMax);
            AutoOkPercent = Math.Clamp(AutoOkPercent, AutoPercentMin, AutoPercentMax);
            AutoBadPercent = Math.Clamp(AutoBadPercent, AutoPercentMin, AutoPercentMax);

            TouchDrumSize = Math.Clamp(TouchDrumSize, TouchSizeMin, TouchSizeMax);
            TouchDrumAlpha = Math.Clamp(TouchDrumAlpha, 0, 100);
            TouchKaHeight = Math.Clamp(TouchKaHeight, TouchKaMin, TouchKaMax);
            TouchDrumUp = Math.Clamp(TouchDrumUp, TouchUpMin, TouchUpMax);

            // オフセットは -150〜150ms
            AudioOffsetMs = Math.Clamp(AudioOffsetMs, OffsetMin, OffsetMax);
            ChartOffsetMs = Math.Clamp(ChartOffsetMs, OffsetMin, OffsetMax);

            // 一覧に無い解像度なら1280×720に戻す
            if (!Resolutions.Contains((WindowWidth, WindowHeight)))
            {
                WindowWidth = 1280;
                WindowHeight = 720;
            }

            // フレームレートは 0(無制限) か 30〜360
            if (TargetFps < 0) TargetFps = 0;
            if (TargetFps > 0 && TargetFps < TargetFpsLeast) TargetFps = TargetFpsLeast;
            if (TargetFps > 360) TargetFps = 360;
        }
    }
}
