using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;
using static TakeTaikoSimulator.UI.MenuDraw;

namespace TakeTaikoSimulator.Scenes
{
    // 段位選択画面（モード選択の「段位道場」から入る）
    //   見た目は TaikøNauts の動画（10/31 の 2026-10-31_01-44-20.mp4）を測った値に合わせている。
    //     ・上に段位の札が横一列（幅68px・x=190 から。選んでいる札だけ少し大きい）
    //     ・左に段位プレートの縦看板（dan.json の danPlatePath）
    //     ・中央にクリーム色の大パネル：課題曲3行（1st/2nd/3rd の色玉つき）と合格条件
    //     ・決定すると「この段位に挑戦するのか？」の確認が出る
    //   操作：カッ・←→・ホイール：えらぶ／ドン・Enter・クリック：決定／Esc：モード選択へ／F2：読み込み直し
    public sealed class DanSelectScene : Scene
    {
        public override Platform.DiscordPresence.Info? Presence => new("段位道場で段位を選択中");

        // ルームで遊ぶ段位を選んでいるとき（選曲担当。12/24）。決めたら、課題曲ごと配ってルームの画面へ戻る
        internal OnlineScene? Sharing { get; init; }
        public override bool IsOnline => Sharing != null;

        // 前に開いていた場所を覚えておく（段位から戻ってきたとき同じところに居る）
        private static int categoryCursor;

        /// <summary>選んでいるカテゴリ（モード選択の吹き出しで決める）</summary>
        public static int CategoryIndex
        {
            get => categoryCursor;
            set { if (value != categoryCursor) courseCursor = 0; categoryCursor = Math.Max(0, value); }
        }
        private static int courseCursor;

        // ===== 測った値（1920×1080） =====
        private const float TileX = 190f;        // 札の左はし
        private const float TilePitch = 68f;     // 札の間隔（＝札の幅）
        private const float TileY = 38f;         // 札の上
        private const float TileHeight = 152f;
        private const float TileGrow = 1.1f;     // 選んでいる札の大きさ

        private const float PanelX = 365f, PanelY = 215f, PanelWidth = 1480f, PanelHeight = 815f;
        private const float PanelBorder = 40f;   // 赤い枠の太さ

        private const float SongTop = 240f, SongStep = 110f, SongHeight = 90f;
        private const float SongLeft = 420f, SongRight = 1790f;
        private const float BallSize = 85f;      // 1st/2nd/3rd の色玉
        private const float LevelLeft = 525f, LevelSize = 85f;
        private const float TitleLeft = 635f;

        // 合格条件（動画：タブ y568〜612、条件の箱は y636 から 133px ずつ・高さ110。
        //   ラベルは箱の上辺にまたがって乗る。全体を1つの枠線が囲む）
        private const float CondTabY = 568f;
        private const float CondFrameTop = 605f, CondFrameBottom = 1010f;
        private const float CondTop = 636f;
        private const float GaugeBoxX = 437f, GaugeBoxWidth = 320f, GaugeBoxHeight = 149f;
        private const float CondBoxX = 775f, CondBoxWidth = 990f;
        private const float CondBoxHeight = 110f, CondBoxStep = 133f;

        // 段位プレート：本家の段位選択（ニジイロ・達人のスクショ）は x145〜375・y205〜、幅約230・高さ約485。
        //   縦横比は保ってこの枠に収める（10/31 に測り直した。前は高さ320で小さかった）
        private const float PlateX = 145f, PlateY = 205f, PlateWidth = 230f, PlateHeight = 485f;
        // A-Style は TaikøNauts の段位選択と同じ（12/30 の録画に八段の看板の絵を重ねて測った：等倍 190x371 で左上が 180,272）
        private static readonly Rectangle PlateAStyle = new(180f, 272f, 190f, 371f);

        // 色（動画から拾った）
        private static readonly Color Cream = new(250, 242, 218, 255);
        private static readonly Color PanelRed = new(214, 66, 54, 255);
        private static readonly Color Ink = new(44, 32, 26, 255);
        private static readonly Color TabBrown = new(96, 66, 44, 255);
        private static readonly Color BoxTan = new(236, 206, 164, 255);
        // 1st / 2nd / 3rd の色玉（課題曲と曲ごと条件で同じ色を使う）
        private static readonly Color[] SongColors =
        {
            new(150, 214, 108, 255),   // 1st 緑
            new(118, 198, 234, 255),   // 2nd 水色
            new(246, 160, 184, 255),   // 3rd ピンク
        };

        // 決定したときの点滅
        private DanCourse? deciding;
        private float decideTimer;
        private const float DecideBlink = 0.53f;

        // 確認ポップアップ
        private DanCourse? confirming;
        public override (string Text, KeyboardKey Key)[] TouchKeys => confirming == null ? [("読み直し", KeyboardKey.F2)] : [];
        public override bool TouchDrumHidden => options.IsOpen;
        public override bool TouchHit(Vector2 at) => confirming != null && (ThreeButtons ? DanSelectAStyle.ButtonAt(at) >= 0
            : (bool)Raylib.CheckCollisionPointRec(at, new Rectangle(640, 560, 640, 120)));   // 「挑戦する」「挑戦しない」
        private int confirmChoice = 1;   // 0＝スパナ（演奏オプション。A-Style のときだけ）・1＝挑戦する・2＝挑戦しない
        private float confirmAge;
        public override bool IsWaitingKey => options.IsTyping;
        private readonly PlayOptionsPanel options = new();   // 確認のスパナから開く演奏オプション

        private string toast = "";
        private float toastTimer;

        // ===== 入りの演出（モード選択から来たとき） =====
        //   A-Style の 06.DanSelect/Background/Anime.aup2 をそのまま再生する（扉 → 「段」「位」「道」「場」→ 扉が開く → 道場）。
        //   aup2 のあとの動きは 10/31 の動画（2026-10-31_01-44-20.mp4）を測った値（aup2 の始まり＝26.72秒として、コマ＝60コマ/秒）：
        //     197コマ：上のヘッダー（Header.png）が出る／221〜263コマ：段位の札が左から右へ出てくる／
        //     263〜275コマ：パネルとプレートが右からすべりこむ。ここから操作できる
        private const string IntroAnime = "Image/06.DanSelect/Background/Anime.aup2";
        private const string HeaderImage = "Image/06.DanSelect/Header.png";
        private const string IntroSoundFile = "Sound/DanSelect/Intro.ogg";      // aup2 の中の Sound.ogg と同じ長さ（3.4秒）
        private const string BgmFile = "Sound/BGM/DanSelect.ogg";
        private const float HeaderFrame = 197f, TilesFrom = 221f, TilesTo = 263f, PanelFrom = 263f, PanelTo = 275f;
        private readonly bool withIntro;
        private Aup2? intro;
        private float introTime;
        private SoundEffect? introSound;
        private Song? bgm;
        private bool bgmStarted;

        // どんちゃんの声と札の音（11/9 の TaikøNauts の録画 2026-11-09 02-11-13.mp4・02-13-14.mp4・02-23-14.mp4 で確かめた）
        //   ・入りの音（Intro.ogg）から 3.43秒 → 札が出る音（Plate.ogg）、4.33秒 → 「段位を選ぶ」系の声（DanSelectIn.ogg）
        //     入りの演出が無いとき（段位から戻ってきたとき）は、0.5秒で声だけ
        //   ・段位を決めて「このお題に挑戦するのカッ？」が出る → Select.ogg（声）
        //   ・「挑戦する」を決める → Decide.ogg（声）
        private const string PlateSe = "Sound/DanSelect/Plate.ogg";
        private const string DanSelectInVoice = "Sound/DanSelect/DanSelectIn.ogg";
        private const string ConfirmVoice = "Sound/DanSelect/Select.ogg";
        private const string ChallengeVoice = "Sound/DanSelect/Decide.ogg";
        private const float PlateSeAt = 3.43f, DanSelectInAt = 4.33f, DanSelectInAtNoIntro = 0.5f;
        private bool plateSePlayed, danSelectInPlayed;
        private float sceneTime;

        // 段位を切りかえたときのパネルの動き（前のパネルが横へ出ていって、次のパネルが反対から入る。動画：合わせて約0.2秒）
        private const float SlideOut = 0.1f, SlideIn = 0.1f, SlideDistance = 1700f;
        private DanCourse? slidingFrom;
        private int slideDirection;
        private float slideTime = 99f;

        /// <param name="intro">モード選択から来たときは true（入りの演出を出す）。段位から戻ってきたときは false</param>
        public DanSelectScene(bool intro = false) => withIntro = intro && !SceneManager.SkipTransitions;

        // aup2 が無いスキン（シンプル）の入り：本家みたいな扉や文字の演出はしないで、
        //   画面が明るくなってきたら（0.2秒）札が左から出て（0.7秒）、パネルがすべりこむ（0.2秒）だけ。合わせて約1.1秒
        //   （11/5 たけらい「ド派手じゃなくていい。シンプルで。文字の演出もまねしなくていい」）
        private const float SimpleLeadFrames = 12f;
        private float IntroFrame => intro != null ? introTime * Aup2.FramesPerSecond
            : withIntro ? TilesFrom - SimpleLeadFrames + introTime * Aup2.FramesPerSecond
            : float.MaxValue;

        /// <summary>入りの演出が終わって、操作できるか</summary>
        private bool IntroDone => IntroFrame >= PanelTo;

        // 段位プレートの画像（スキンではなく段位のフォルダから直接読む）
        private readonly Dictionary<string, Texture2D> plates = new(StringComparer.OrdinalIgnoreCase);

        private static List<DanCategory> Categories => DanList.Categories;

        private static DanCategory? Category =>
            Categories.Count == 0 ? null : Categories[Math.Clamp(categoryCursor, 0, Categories.Count - 1)];

        private static List<DanCourse> Courses => Category?.Courses ?? new List<DanCourse>();

        private static DanCourse? Current =>
            Courses.Count == 0 ? null : Courses[Math.Clamp(courseCursor, 0, Courses.Count - 1)];

        private readonly MenuChara chara = new();   // 左下のどんちゃん（A-Style だけ。MenuChara.cs）

        public override void Enter()
        {
            chara.Load();
            chara.SetIdle("songselect_loop", c => c.DanSelectLoopTime);
            if (!DanList.IsScanned && !DanList.IsScanning) DanList.StartScan();
            categoryCursor = Math.Clamp(categoryCursor, 0, Math.Max(0, Categories.Count - 1));
            courseCursor = Math.Clamp(courseCursor, 0, Math.Max(0, Courses.Count - 1));
            deciding = null;
            confirming = null;

            // 入りの演出と BGM（A-Style に無ければ何もしない）
            string? skin = SkinManager.CurrentPath;
            if (skin != null)
            {
                intro = Aup2.Load(Path.Combine(skin, IntroAnime));
                intro?.Preload();
                bgm = Song.Load(Path.Combine(skin, BgmFile), out _);
                bgm?.SetLoop(true);
                if (withIntro && intro != null)
                {
                    introSound = SoundEffect.Load(Path.Combine(skin, IntroSoundFile), out _, 1);
                    introSound?.Play((float)ConfigManager.Sound.GetFinalVolume(ConfigManager.Sound.SeVolume));
                }
            }
            // 戻ってきたとき（演出なし）は、最後の絵（道場）から始める
            introTime = withIntro ? 0f : 9999f;
            sceneTime = 0f;
            plateSePlayed = danSelectInPlayed = false;
        }

        public override void Exit()
        {
            options.CloseNow();
            chara.Dispose();
            foreach (Texture2D t in plates.Values) if (t.Id != 0) Raylib.UnloadTexture(t);
            plates.Clear();
            intro?.Unload();
            intro = null;
            introSound?.Dispose();
            introSound = null;
            bgm?.Dispose();
            bgm = null;
        }

        // 設定で音量を動かしたら、鳴っている BGM にもすぐかける（12/28：この画面だけ、入り直すまで変わらなかった）
        public override void ApplyVolume() =>
            bgm?.SetVolume((float)ConfigManager.Sound.GetFinalVolume(ConfigManager.Sound.BgmVolume));

        public override void OnBack()
        {
            if (options.IsOpen) { options.Close(); return; }
            if (confirming != null) { CloseConfirm(); return; }
            if (Sharing != null) { Sharing.ReturnFromPicker(); return; }
            SceneManager.ToModeFromSongSelect(new ModeSelectScene());
        }

        // ===== 更新 =====

        public override void Update(float dt)
        {
            Sharing?.UpdatePicker();   // 選んでいる間も、ルームの通信を続ける
            if (Sharing != null && SceneManager.IsBlocking) return;
            chara.Update(dt);
            DanList.Update();
            if (toastTimer > 0f) toastTimer -= dt;
            introTime += dt;
            sceneTime += dt;
            UpdateIntroSounds();
            slideTime += dt;
            bool optionsWasOpen = options.IsOpen;
            options.Update(dt);
            if (optionsWasOpen && !options.IsOpen) return;
            if (!IntroDone) return;   // 入りの演出の間は操作できない
            if (!bgmStarted && bgm != null)
            {
                bgmStarted = true;
                bgm.SetVolume((float)ConfigManager.Sound.GetFinalVolume(ConfigManager.Sound.BgmVolume));
                bgm.Play(0);
            }
            if (DanList.IsScanning || !DanList.IsScanned) return;

            courseCursor = Math.Clamp(courseCursor, 0, Math.Max(0, Courses.Count - 1));

            // 決定の点滅中。終わったら段位を始める
            if (deciding != null)
            {
                decideTimer += dt;
                if (!SceneManager.SkipTransitions && decideTimer < DecideBlink) return;
                DanCourse course = deciding;
                deciding = null;
                Start(course);
                return;
            }

            if (confirming != null) { UpdateConfirm(dt); return; }

            if (KeyPresses.IsPressed(KeyboardKey.F2))
            {
                DanList.Reload();
                ShowToast("段位リストを再読み込みしています…");
                return;
            }
            if (Courses.Count == 0) return;

            // ↑↓ でカテゴリを切り替え（dan.def が複数あるときだけ。←→ は段位の移動に使う）
            if (Categories.Count > 1)
            {
                int categoryMove = 0;
                if (KeyPressed(KeyboardKey.Up)) categoryMove--;
                if (KeyPressed(KeyboardKey.Down)) categoryMove++;
                if (categoryMove != 0)
                {
                    categoryCursor = (categoryCursor + categoryMove + Categories.Count) % Categories.Count;
                    courseCursor = 0;
                    MenuSounds.Ka();
                    ShowToast($"カテゴリ：{Category?.Title}");
                    return;
                }
            }

            // 札は横に並んでいるので、カッ(左縁)・← で左、カッ(右縁)・→ で右
            int move = 0;
            if (InputManager.IsDrumPressed(DrumPart.LeftKa) || KeyPressed(KeyboardKey.Left)) move--;
            if (InputManager.IsDrumPressed(DrumPart.RightKa) || KeyPressed(KeyboardKey.Right)) move++;
            float wheel = AppWindow.GetMouseWheelMove();
            if (wheel > 0) move--;
            else if (wheel < 0) move++;
            if (move != 0) Move(move);

            if (InputManager.IsDonPressed() || KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter))
                OpenConfirm();
        }

        private static bool KeyPressed(KeyboardKey key) => KeyPresses.IsPressed(key) || AppWindow.IsKeyPressedRepeat(key);

        private void Move(int direction)
        {
            // 先頭と末尾で止まる（ぐるっと回らない）
            int next = Math.Clamp(courseCursor + Math.Sign(direction), 0, Courses.Count - 1);
            if (next == courseCursor) return;
            slidingFrom = Current;
            slideDirection = Math.Sign(direction);
            slideTime = 0f;
            courseCursor = next;
            MenuSounds.Ka();
        }

        // ===== 確認ポップアップ =====

        private void OpenConfirm()
        {
            if (Current is not DanCourse course) return;

            if (!course.Playable)
            {
                MenuSounds.Ka();
                ShowToast(course.Error.Length > 0 ? course.Error : "この段位は遊べません");
                return;
            }
            // みんなで段位では、解禁条件を見ない
            string unlockError = "";
            bool unlocked = Sharing != null || DanUnlock.IsUnlocked(course, out unlockError);
            if (unlockError.Length > 0) ShowToast(unlockError);
            if (!unlocked)
            {
                MenuSounds.Ka();
                ShowToast("まだ解禁されていません");
                return;
            }

            MenuSounds.Don();
            MenuVoice.Play(ConfirmVoice);
            confirming = course;
            confirmChoice = 2;   // 11/22 TaikøNauts の録画：最初は「挑戦しない」にカーソル
            confirmAge = SceneManager.SkipTransitions ? 1f : 0f;
        }

        private void CloseConfirm()
        {
            confirming = null;
            MenuSounds.Ka();
        }

        // A-Style のときは「スパナ・挑戦する・挑戦しない」の3つ（本家と同じ）、ほかは「挑戦する・挑戦しない」の2つ
        private bool ThreeButtons => DanSelectAStyle.ConfirmAvailable;

        private void UpdateConfirm(float dt)
        {
            confirmAge += dt;
            if (options.IsOpen) return;   // 演奏オプションを開いている間は、板の方が入力を使う

            int move = 0;
            if (InputManager.IsDrumPressed(DrumPart.LeftKa) || KeyPressed(KeyboardKey.Left)) move--;
            if (InputManager.IsDrumPressed(DrumPart.RightKa) || KeyPressed(KeyboardKey.Right)) move++;
            if (move != 0)
            {
                int min = ThreeButtons ? 0 : 1;
                int next = Math.Clamp(confirmChoice + move, min, 2);
                if (next != confirmChoice) { confirmChoice = next; MenuSounds.Ka(); }
            }

            if (InputManager.IsDonPressed() || KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter))
                ChooseConfirm(confirmChoice);
        }

        private void ChooseConfirm(int choice)
        {
            if (confirming is not DanCourse course) return;
            if (choice == 0)
            {
                options.Open();   // 開く音は板の方で鳴らす
                return;
            }
            confirming = null;
            if (choice == 1)
            {
                MenuSounds.Don();
                MenuVoice.Play(ChallengeVoice);
                deciding = course;
                decideTimer = 0f;
            }
            else MenuSounds.Ka();
        }

        private void UpdateIntroSounds()
        {
            bool withSound = withIntro && intro != null;
            if (withSound && !plateSePlayed && sceneTime >= PlateSeAt)
            {
                plateSePlayed = true;
                MenuVoice.PlaySe(PlateSe);
            }
            if (!danSelectInPlayed && sceneTime >= (withSound ? DanSelectInAt : DanSelectInAtNoIntro))
            {
                danSelectInPlayed = true;
                MenuVoice.Play(DanSelectInVoice);
            }
        }

        private void Start(DanCourse course)
        {
            if (Sharing != null) { Sharing.OfferDan(course); return; }
            // 本家は曲の読み込み画面（幕）ではなく、道場の絵の読み込み画面（11/5 の六段の動画）
            SceneManager.ToDanPlay(new PlayScene(course), course);
        }

        private void ShowToast(string text)
        {
            toast = text;
            toastTimer = Gui.NoticeSeconds;
        }

        // ===== 描画 =====

        public override void Draw()
        {
            using OutlineRatioScope outlineScope = UseOutlineRatio(DanOutlineRatio);   // 段位の画面は文字の縁を本家に合わせて細く
            Gui.BeginFrame();
            if (intro != null) intro.Draw(IntroFrame, holdLast: true);   // 入りの演出（終わったら道場の絵のまま）
            else DrawBackground();

            float frame = IntroFrame;
            // 右上の「OK」と数字の丸。段位の板が出てからは、板の手前に描き直す（12/30 の本家の録画：丸の下が板にかぶっていた）
            void DrawHeader() { if (frame >= HeaderFrame) MenuSkin.Whole(HeaderImage, new Rectangle(0, 0, Screen.Width, Screen.Height), Color.White); }
            if (frame < PanelFrom) DrawHeader();
            if (frame < TilesFrom) return;   // 扉・道場の間は、ほかに何も出さない

            if (DanList.IsScanning || !DanList.IsScanned)
            {
                Centered("段位を読み込み中…", new Rectangle(0, 460, Screen.Width, 80), 44, Color.White);
                return;
            }
            if (Courses.Count == 0) { DrawEmpty(); return; }

            // 段位の札：左から右へ出てくる
            float tiles = Math.Clamp((frame - TilesFrom) / (TilesTo - TilesFrom), 0f, 1f);
            if (tiles < 1f) Screen.BeginScissorMode(0, 0, (int)(Screen.Width * tiles), Screen.Height);
            DrawTiles();
            if (tiles < 1f) Screen.EndScissorMode();

            // パネルとプレート：入りでは右からすべりこむ。段位を切りかえたら横へ入れかわる
            if (frame >= PanelFrom)
            {
                float enter = Math.Clamp((frame - PanelFrom) / (PanelTo - PanelFrom), 0f, 1f);
                float introOffset = (1f - EaseOut(enter)) * SlideDistance;
                if (slidingFrom != null && slideTime < SlideOut)
                {
                    // 前のパネルが、動かした向きと反対へ出ていく（左へ動かしたら右へ）
                    DrawCourseShifted(slidingFrom, introOffset - slideDirection * SlideDistance * EaseOut(slideTime / SlideOut));
                }
                else if (Current is DanCourse current)
                {
                    float into = slidingFrom == null ? 1f : Math.Clamp((slideTime - SlideOut) / SlideIn, 0f, 1f);
                    DrawCourseShifted(current, introOffset + slideDirection * SlideDistance * (1f - EaseOut(into)));
                }
            }
            if (frame >= PanelFrom) DrawHeader();
            // どんちゃん：入りの演出が終わってから、パネルより手前に
            //   11/8 たけらい「どんちゃんが隠れてる」。本家（10/31 の録画）は、どんちゃんの右のふちがパネルの左の枠にかぶっていた
            //   12/24 たけらい「どんちゃんの座標、段位のもおなじようにしてほしい」→ 選曲と同じ位置・大きさ（スキンの danSelectX などは使わない）
            if (IntroDone && CharaBaker.Config is CharaConfig dc) chara.Draw(dc.SongSelectX[0], dc.SongSelectY[0], dc.SongSelectScale);

            // 下の操作説明と、右下のカテゴリ名は出さない（11/7 たけらい「いらない」）

            if (confirming != null)
            {
                if (ThreeButtons)
                {
                    DanSelectAStyle.DrawConfirm(confirmAge, confirmChoice, introTime);
                    // F1 の設定を開いている間は、後ろのボタンを押させない（12/25 まで、設定のクリックが突き抜けていた）
                    if (!options.IsOpen && !Game.IsSettingsOpen && AppWindow.IsMouseButtonPressed(MouseButton.Left))
                    {
                        int clicked = DanSelectAStyle.ButtonAt(Screen.GetMousePosition());
                        if (clicked >= 0) { confirmChoice = clicked; ChooseConfirm(clicked); }
                    }
                }
                else DrawConfirm();
            }
            NamePlate.Draw(SongHistory.ActiveProfile, LocalSession.Controller, 16, 950);
            PuchiChara.Draw(SongHistory.ActiveProfile, LocalSession.Controller, "danSelect");
            options.Draw(!Game.IsSettingsOpen);
            if (toastTimer > 0f) Gui.Notice(toast, toastTimer);
        }

        // パネルとプレートを、横に dx ずらして描く
        private void DrawCourseShifted(DanCourse course, float dx)
        {
            bool shifted = Math.Abs(dx) > 0.5f;
            if (shifted)
            {
                Rlgl.PushMatrix();
                Rlgl.Translatef(dx, 0f, 0f);
            }
            DrawPlate(course);
            DrawPanel(course);
            if (shifted) Rlgl.PopMatrix();
        }

        private static void DrawBackground()
        {
            Rectangle screen = new(0, 0, Screen.Width, Screen.Height);
            if (MenuSkin.Whole("Image/01.Entry/DanSelect/Background.png", screen, Color.White)) return;
            if (MenuSkin.Whole(MenuSkin.ModeFolder + "Background.png", screen, Color.White)) return;
            Raylib.DrawRectangleGradientV(0, 0, Screen.Width, Screen.Height,
                new Color(44, 30, 24, 255), new Color(20, 14, 12, 255));
        }

        // 上の段位の札（横一列）
        //   本家は札の場所が danIndex で決まっている（x = 190 + danIndex × 68。五級＝0 … 外伝＝19 の20枠）。
        //   無い段位の枠も、うすい札で場所だけ出る（10/31 の動画：七段＝danIndex 11 が x938 で一致）。
        //   カーソルは、ある段位だけを動く（Courses は danIndex の順に並んでいる）
        private const int SlotCount = 20;
        private void DrawTiles()
        {
            bool fixedSlots = Courses.All(c => c.DanIndex is >= 0 and < SlotCount)
                              && Courses.Select(c => c.DanIndex).Distinct().Count() == Courses.Count;
            if (fixedSlots && DanSelectAStyle.Available)
            {
                DanSelectAStyle.DrawTiles(Courses, courseCursor, introTime);
                return;
            }
            if (fixedSlots)
            {
                for (int slot = 0; slot < SlotCount; slot++)
                {
                    int index = Courses.FindIndex(c => c.DanIndex == slot);
                    float x = TileX + slot * TilePitch;
                    if (index < 0) DrawEmptyTile(slot, x);
                    else if (index != courseCursor) DrawTile(Courses[index], x, false);
                }
                // 選んでいる札は大きくなってとなりに重なるので、最後に描く
                if (courseCursor >= 0 && courseCursor < Courses.Count)
                    DrawTile(Courses[courseCursor], TileX + Courses[courseCursor].DanIndex * TilePitch, true);
                return;
            }

            // danIndex が重なっている・範囲の外のときは、今までどおり左から詰めて並べる
            //   札が多すぎて画面からはみ出すときは、選んでいる札が真ん中に来るようにずらす
            float total = Courses.Count * TilePitch;
            float offset = 0f;
            float maxRight = Screen.Width - 250f;   // 右上のクレジット表示のぶんを空ける
            if (TileX + total > maxRight)
            {
                float want = TileX + courseCursor * TilePitch - (maxRight - TileX) / 2f;
                offset = -Math.Clamp(want - TileX, 0f, TileX + total - maxRight);
            }

            for (int i = 0; i < Courses.Count; i++)
            {
                if (i == courseCursor) continue;
                float x = TileX + offset + i * TilePitch;
                if (x + TilePitch < 0 || x > Screen.Width) continue;
                DrawTile(Courses[i], x, false);
            }
            if (courseCursor >= 0 && courseCursor < Courses.Count)
                DrawTile(Courses[courseCursor], TileX + offset + courseCursor * TilePitch, true);
        }

        // 段位が無い枠：その色をうすくした札（字なし）
        private static void DrawEmptyTile(int slot, float x)
        {
            Rectangle area = new(x + 2f, TileY, TilePitch - 4f, TileHeight);
            float round = Roundness(area, 10f);
            Color fill = Fade(Raylib.ColorBrightness(TileColor(slot), -0.35f), 0.45f);
            SmoothShapes.Rounded(area, round, 8, fill);
            SmoothShapes.RoundedLines(area, round, 8, 2f, Fade(new Color(0, 0, 0, 255), 0.25f));
        }

        private void DrawTile(DanCourse course, float x, bool selected)
        {
            Color baseColor = TileColor(course.DanIndex);
            bool usable = course.Playable && (Sharing != null || DanUnlock.IsUnlocked(course, out _));
            Color fill = usable ? baseColor : Raylib.ColorBrightness(baseColor, -0.45f);

            float w = TilePitch, h = TileHeight, y = TileY;
            if (selected)
            {
                // 選んでいる札だけ少し大きく、ちょっと下げて（動画では幅75px・y48〜219）
                w *= TileGrow;
                h *= TileGrow;
                x -= (w - TilePitch) / 2f;
                y += 10f;
            }

            Rectangle area = new(x + 2f, y, w - 4f, h);
            float round = Roundness(area, 10f);

            // 影 → 本体 → ふち
            SmoothShapes.Rounded(new Rectangle(area.X + 3f, area.Y + 4f, area.Width, area.Height), round, 8,
                new Color(0, 0, 0, 90));
            SmoothShapes.Rounded(area, round, 8, fill);
            SmoothShapes.RoundedLines(area, round, 8, selected ? 4f : 2f,
                selected ? Color.White : Raylib.ColorBrightness(fill, -0.5f));

            // 段位名を縦書き（1文字ずつ下に並べる。枠の場所で決まった名前）
            string name = DanSelectAStyle.SlotName(course.DanIndex, course.Title);
            float charSize = Math.Min(30f, (area.Height - 24f) / Math.Max(1, name.Length));
            float cy = area.Y + (area.Height - charSize * name.Length) / 2f;
            Color text = usable ? Color.White : new Color(205, 205, 215, 255);
            foreach (char c in name)
            {
                Outlined(c.ToString(), new Rectangle(area.X, cy, area.Width, charSize), charSize * 0.96f,
                    text, Raylib.ColorBrightness(fill, -0.65f));
                cy += charSize;
            }
        }

        // 札の色（動画の色分け：級＝茶、初段〜五段＝青緑、六段〜十段＝赤、玄人〜達人＝灰、外伝＝濃緑）
        private static Color TileColor(int danIndex) => danIndex switch
        {
            <= 4 => new Color(150, 118, 70, 255),     // 五級〜一級
            <= 9 => new Color(72, 158, 160, 255),     // 初段〜五段
            <= 14 => new Color(226, 76, 60, 255),     // 六段〜十段
            <= 18 => new Color(126, 128, 138, 255),   // 玄人〜達人
            _ => new Color(58, 104, 76, 255),         // 外伝
        };

        // 左の段位プレート（縦看板）
        private void DrawPlate(DanCourse course)
        {
            if (Plate(course) is not Texture2D plate || plate.Id == 0) return;
            Rectangle box = DanSelectAStyle.Available ? PlateAStyle : new Rectangle(PlateX, PlateY, PlateWidth, PlateHeight);

            Raylib.DrawTexturePro(plate, new Rectangle(0, 0, plate.Width, plate.Height),
                DanPanel.FitPlate(plate, box.X, box.Y, box.Width, box.Height), System.Numerics.Vector2.Zero, 0f, Color.White);
        }

        // 「自己ベスト」は、板が入ってきたあとに 1秒かけてじわっと出る（本家の録画 2026-12-30 01-10-31.mkv）
        private float BestAlpha(DanCourse course) =>
            course == slidingFrom && slideTime < SlideOut ? 1f : Math.Clamp(slideTime - SlideOut - SlideIn, 0f, 1f);

        // 中央のクリーム色の大パネル
        private void DrawPanel(DanCourse course)
        {
            if (DanSelectAStyle.Available)
            {
                DanSelectAStyle.DrawPanel(course, BestAlpha(course));
                return;
            }

            Rectangle outer = new(PanelX, PanelY, PanelWidth, PanelHeight);
            SmoothShapes.Rounded(outer, Roundness(outer, 14f), 10, PanelRed);
            Rectangle inner = new(PanelX + PanelBorder, PanelY + 14f, PanelWidth - PanelBorder * 2f, PanelHeight - 28f);
            SmoothShapes.Rounded(inner, Roundness(inner, 10f), 10, Cream);

            DrawSongRows(course);
            DrawConditions(course);
        }

        private void DrawSongRows(DanCourse course)
        {
            for (int i = 0; i < course.Songs.Count && i < 5; i++)
            {
                DanSong song = course.Songs[i];
                float y = SongTop + i * SongStep;
                Rectangle row = new(SongLeft, y, SongRight - SongLeft, SongHeight);
                SmoothShapes.Rounded(row, Roundness(row, 16f), 10, new Color(255, 255, 255, 235));

                // 1st / 2nd / 3rd の色玉
                Color ball = SongColors[Math.Min(i, SongColors.Length - 1)];
                Rectangle ballBox = new(SongLeft + 5f, y + (SongHeight - BallSize) / 2f, BallSize, BallSize);
                SmoothShapes.Circle(new System.Numerics.Vector2(ballBox.X + BallSize / 2f, ballBox.Y + BallSize / 2f),
                    BallSize / 2f, ball);
                Outlined(Ordinal(i), ballBox, 28f, Color.White, Raylib.ColorBrightness(ball, -0.5f));

                // 難易度のマーク（鬼の面）と★
                Rectangle levelBox = new(LevelLeft, y + (SongHeight - LevelSize) / 2f, LevelSize, LevelSize);
                DrawLevelIcon(levelBox, song);

                // 曲名（伏せる指定なら「???」）。本家は黒い字に白い縁
                string name = song.IsHidden ? "???" : song.Title.Length > 0 ? song.Title : song.RelativePath;
                OutlinedLeft(name, TitleLeft, y + 20f, SongRight - TitleLeft - 24f, 44f, Ink, Color.White);
            }
        }

        // 縁取りした文字を左から。はみ出すときは小さくする
        private static void OutlinedLeft(string text, float x, float y, float maxWidth, float size, Color fill, Color outline)
        {
            if (text.Length == 0) return;
            float width = Measure(text, size).X + OutlineWidth(size) * 2f;
            if (width > maxWidth && width > 0) size *= maxWidth / width;
            OutlinedAt(text, x + OutlineWidth(size), y, size, fill, outline);
        }

        // 難易度のマーク：クリーム色の札に、難易度の色の鬼の面（角2本＋顔）と「★レベル」
        //   本家（10/31 の動画）は札の中にピンクの鬼の面と ★9。A-Style の画像は使わずに形だけまねる
        private static void DrawLevelIcon(Rectangle box, DanSong song)
        {
            SmoothShapes.Rounded(box, Roundness(box, 10f), 8, new Color(246, 238, 222, 255));
            SmoothShapes.RoundedLines(box, Roundness(box, 10f), 8, 2f, new Color(200, 184, 160, 255));
            Color mask = CourseColor(song.Course), ink = new(30, 20, 30, 255);
            float cx = box.X + box.Width / 2f, top = box.Y + box.Height * 0.12f;
            float face = box.Width * 0.22f;
            Vector2 c = new(cx, top + box.Height * 0.32f);
            // 角（左右の三角。両回りで描いて消えないようにする）
            for (int side = -1; side <= 1; side += 2)
            {
                Vector2 a = new(cx + side * face * 0.95f, c.Y - face * 0.2f);
                Vector2 b = new(cx + side * face * 0.35f, c.Y - face * 0.5f);
                Vector2 tip = new(cx + side * face * 1.05f, top);
                SmoothShapes.Triangle(a, b, tip, mask);
                SmoothShapes.Triangle(a, tip, b, mask);
            }
            SmoothShapes.Circle(c, face, mask);
            SmoothShapes.Circle(new Vector2(c.X - face * 0.38f, c.Y - face * 0.05f), face * 0.2f, ink);
            SmoothShapes.Circle(new Vector2(c.X + face * 0.38f, c.Y - face * 0.05f), face * 0.2f, ink);
            Outlined($"★{song.Level}", new Rectangle(box.X, box.Y + box.Height * 0.58f, box.Width, box.Height * 0.38f),
                box.Height * 0.3f, ink, Color.White);
        }

        private void DrawConditions(DanCourse course)
        {
            // 「合格条件」の茶色いタブ
            // 全体を囲む枠線 → 「合格条件」の茶色いタブ
            Rectangle frame = new(SongLeft, CondFrameTop, SongRight - SongLeft, CondFrameBottom - CondFrameTop);
            SmoothShapes.RoundedLines(frame, Roundness(frame, 18f), 10, 3f, new Color(120, 96, 72, 255));
            Rectangle tab = new(SongLeft + 5f, CondTabY, 405f, 44f);
            SmoothShapes.Rounded(tab, Roundness(tab, 10f), 8, TabBrown);
            Centered("合格条件", tab, 30f, Cream);

            // 魂ゲージは左に独立
            DrawCondBox(new Rectangle(GaugeBoxX, CondTop, GaugeBoxWidth, GaugeBoxHeight),
                "魂ゲージ", GaugeNeedText(course), null, 0);
            // 白いバーの中に自己ベスト
            var best = SongHistory.GetDanBest(SongHistory.KeyFor(course.JsonPath));
            void Best(string key, Rectangle bar, string unit = "")
            {
                if (best == null || !best.TryGetValue(key, out long value)) return;
                Color ink = Fade(Ink, BestAlpha(course));
                string text = $"{value}{unit}";
                Text("自己ベスト", bar.X + 12f, bar.Y + bar.Height / 2f - 9f, 15f, ink);
                Text(text, bar.X + bar.Width - 14f - Measure(text, 22f).X, bar.Y + bar.Height / 2f - 13f, 22f, ink);
            }
            Best(DanPlay.BestGauge, new(GaugeBoxX + 14f, CondTop + GaugeBoxHeight - 34f, GaugeBoxWidth - 28f, 24f), " %");

            // ほかの条件は右に縦積み
            float y = CondTop;
            for (int i = 0; i < course.Exams.Count; i++)
            {
                DanExam exam = course.Exams[i];
                if (y + CondBoxHeight > CondFrameBottom + 4f) break;   // 入りきらないぶんは出さない
                DrawCondBox(new Rectangle(CondBoxX, y, CondBoxWidth, CondBoxHeight), exam.Label, "", exam, 0);
                int bars = exam.PerSong ? Math.Min(exam.Thresholds.Length, 5) : 1;
                float barWidth = (CondBoxWidth - 28f) / bars;
                for (int s = 0; s < bars; s++)
                    Best(DanPlay.BestKey(exam, s), new(CondBoxX + 14f + s * barWidth, y + CondBoxHeight - 29f, barWidth - (bars > 1 ? 12f : 0f), 21f));
                y += CondBoxStep;
            }
        }

        private static string GaugeNeedText(DanCourse course)
        {
            if (course.Gauge.Red <= 0) return "条件なし";
            return course.HasGoldGauge ? $"{course.Gauge.Red} ％以上（金 {course.Gauge.Gold}）" : $"{course.Gauge.Red} ％以上";
        }

        // 条件1つの箱：上に茶色いラベル、中に「○○ 未満／以上」、下に空の進捗バー
        private void DrawCondBox(Rectangle box, string label, string need, DanExam? exam, int songIndex)
        {
            SmoothShapes.Rounded(box, Roundness(box, 12f), 8, new Color(255, 255, 255, 215));
            SmoothShapes.RoundedLines(box, Roundness(box, 12f), 8, 2f, new Color(170, 150, 128, 255));

            // ラベルは箱の上辺にまたがって乗せる
            Rectangle tab = new(box.X + 22f, box.Y - 17f, Math.Min(296f, box.Width - 44f), 34f);
            SmoothShapes.Rounded(tab, Roundness(tab, 9f), 8, BoxTan);
            Centered(label, tab, 22f, Ink);

            if (exam == null)
            {
                // 魂ゲージ
                Text(need, box.X + 36f, box.Y + 28f, 32f, Ink);
                Rectangle bar = new(box.X + 14f, box.Y + box.Height - 34f, box.Width - 28f, 24f);
                SmoothShapes.Rounded(bar, 1f, 8, new Color(255, 255, 255, 255));
                SmoothShapes.RoundedLines(bar, 1f, 8, 2f, new Color(190, 180, 160, 255));
                return;
            }

            string range = exam.IsLess ? "未満" : "以上";
            if (!exam.PerSong)
            {
                Text($"{exam.Thresholds[0].Red} {range}", box.X + 150f, box.Y + 22f, 30f, Ink);
                if (exam.HasGold(0))
                    Text($"金 {exam.Thresholds[0].Gold}", box.X + box.Width - 150f, box.Y + 26f, 22f, new Color(170, 130, 40, 255));
                Rectangle bar = new(box.X + 14f, box.Y + box.Height - 30f, box.Width - 28f, 22f);
                SmoothShapes.Rounded(bar, 1f, 8, Color.White);
                SmoothShapes.RoundedLines(bar, 1f, 8, 2f, new Color(190, 180, 160, 255));
                return;
            }

            // 曲ごと条件：1st / 2nd / 3rd を横に並べる（課題曲の色玉と同じ色）
            int count = Math.Min(exam.Thresholds.Length, 5);
            float cellWidth = (box.Width - 28f) / count;
            for (int i = 0; i < count; i++)
            {
                float cx = box.X + 14f + i * cellWidth;
                Color ball = SongColors[Math.Min(i, SongColors.Length - 1)];
                Rectangle badge = new(cx, box.Y + 20f, 54f, 30f);
                SmoothShapes.Rounded(badge, 1f, 8, ball);
                Centered(Ordinal(i), badge, 20f, Color.White);
                Text($"{exam.Thresholds[i].Red} {range}", cx + 62f, box.Y + 22f, 26f, Ink);

                Rectangle bar = new(cx, box.Y + box.Height - 28f, cellWidth - 12f, 20f);
                SmoothShapes.Rounded(bar, 1f, 8, Color.White);
                SmoothShapes.RoundedLines(bar, 1f, 8, 2f, new Color(190, 180, 160, 255));
            }
        }

        private static string Ordinal(int index) => index switch
        {
            0 => "1st",
            1 => "2nd",
            2 => "3rd",
            _ => $"{index + 1}th",
        };

        private static Color CourseColor(CourseType course) => course switch
        {
            CourseType.Easy => new Color(228, 72, 92, 255),
            CourseType.Normal => new Color(176, 136, 78, 255),
            CourseType.Hard => new Color(100, 150, 70, 255),
            CourseType.Oni => new Color(136, 78, 180, 255),
            CourseType.Edit => new Color(84, 148, 176, 255),
            _ => new Color(110, 110, 120, 255),
        };

        // 「この段位に挑戦するのか？」
        private void DrawConfirm()
        {
            if (confirming is not DanCourse course) return;
            float t = Math.Clamp(confirmAge / 0.18f, 0f, 1f);

            Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, new Color(0, 0, 0, (int)(150 * t)));

            float w = 900f, h = 360f;
            float scale = 0.9f + 0.1f * EaseOut(t);
            Rectangle box = new(Screen.Width / 2f - w * scale / 2f, Screen.Height / 2f - h * scale / 2f, w * scale, h * scale);
            SmoothShapes.Rounded(box, Roundness(box, 20f), 10, PanelRed);
            Rectangle inner = new(box.X + 16f, box.Y + 16f, box.Width - 32f, box.Height - 32f);
            SmoothShapes.Rounded(inner, Roundness(inner, 16f), 10, Cream);

            Centered($"「{course.Title}」に挑戦しますか？", new Rectangle(inner.X, inner.Y + 40f, inner.Width, 60f), 40f, Ink);

            float buttonWidth = 300f, buttonHeight = 86f;
            float by = inner.Y + inner.Height - buttonHeight - 40f;
            DrawConfirmButton(new Rectangle(inner.X + inner.Width / 2f - buttonWidth - 20f, by, buttonWidth, buttonHeight),
                "挑戦する", confirmChoice == 1);
            DrawConfirmButton(new Rectangle(inner.X + inner.Width / 2f + 20f, by, buttonWidth, buttonHeight),
                "挑戦しない", confirmChoice == 2);
        }

        private void DrawConfirmButton(Rectangle box, string label, bool selected)
        {
            Color fill = selected ? new Color(253, 253, 0, 255) : new Color(230, 222, 200, 255);
            SmoothShapes.Rounded(box, Roundness(box, 14f), 8, fill);
            SmoothShapes.RoundedLines(box, Roundness(box, 14f), 8, selected ? 5f : 2f,
                selected ? new Color(214, 66, 54, 255) : new Color(180, 170, 150, 255));
            Centered(label, box, 34f, Ink);

            if (Gui.Clicked(box))
            {
                confirmChoice = label == "挑戦する" ? 1 : 2;
                ChooseConfirm(confirmChoice);
            }
        }

        private void DrawEmpty()
        {
            Text("段位がありません", 160, 360, 40, new Color(255, 120, 120, 255));
            if (Platform.MobileHost.Active)
            {
                string[] add = Platform.MobileHost.AddSongs.Split("、zip を", 2);   // 1行だと右にはみ出す
                Text(add[0] + (add.Length > 1 ? "、" : "。"), 160, 430, 28, Color.White);
                if (add.Length > 1) Text("zip を" + add[1] + "。", 160, 472, 28, Color.White);
                Text("段位のフォルダには dan.def を、その中の段位ごとのフォルダには dan.json・譜面・音源を入れます。", 160, 530, 28, Color.White);
                return;
            }
            Text("Songs フォルダに、段位のフォルダを追加してください。", 160, 430, 28, Color.White);
            Text(SongList.SongsFolder, 160, 480, 24, new Color(255, 236, 160, 255));
            Text("段位をまとめるフォルダに dan.def（中に #TITLE:名前）を置き、", 160, 540, 28, Color.White);
            Text("その中の段位ごとのフォルダに、dan.json・譜面・音源を入れます。", 160, 582, 28, Color.White);
            Text("追加したら、F2 で再読み込みしてください。", 160, 640, 28, Color.White);
        }

        private Texture2D? Plate(DanCourse course)
        {
            // スキンのプレート → 無ければ段位フォルダの danPlatePath（Graphics/DanPlates.cs）
            string key = DanPlates.Find(course) ?? course.FolderPath;
            if (plates.TryGetValue(key, out Texture2D cached)) return cached.Id == 0 ? null : cached;

            Texture2D texture = DanPlates.Load(course);
            plates[key] = texture;   // 読めなかったことも覚える(毎フレーム試さないように)
            return texture.Id == 0 ? null : texture;
        }
    }
}

