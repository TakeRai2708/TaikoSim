using TakeTaikoSimulator.Charts;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;
using static TakeTaikoSimulator.UI.MenuDraw;

namespace TakeTaikoSimulator.Scenes
{
    // モード選択(起動したら最初に出る画面。前のホーム画面のかわり)
    //   演奏ゲーム → 選曲画面
    //   段位道場 → 段位選択画面／特訓モード → 共通の選曲から専用の演奏画面
    //   設定 → 設定パネル、クレジット → クレジット画面
    // 見た目と動きは選曲画面と同じ(UI/BarList。TaikøNauts の選曲画面を測った値)
    //   ・板は斜めに並ぶ。先頭と末尾で止まる
    //   ・カーソルは0.15秒で1つ動く。止まってから0.43秒で選んでいる板が開く
    //   ・決定すると、黄色い枠が点滅してから次の画面へ
    // 操作：カッ・↑↓・ホイールで選ぶ、ドン・Enter・クリックで決定、Esc を2回で終了
    public class ModeSelectScene : Scene
    {
        public override string? MenuBgmFile => MenuBgm.EntryFile;

        private sealed record Item(string Title, string Description, Color Color, bool Ready);

        private static readonly Item[] Items = new Item[]
        {
            new("演奏ゲーム", "すきな曲・むずかしさをえらんであそぶ", new Color(225, 70, 80, 255), true),
            // 説明は TaikøNauts と同じ3行（10/31 の動画 2026-10-31_01-44-20.mp4 の16秒あたり）
            new("段位道場", "3曲連続して演奏しながら、\nお題の合格を目指そう!\n合格すると腕前が認定されるよ!", new Color(70, 90, 170, 255), true),
            new("オンライン", "オンラインで友達やほかの人と\n腕を競ったり、仲良く\n一緒に演奏しよう！", new Color(12, 137, 178, 255), true),
            new("特訓モード", "小節をえらんで、すきな速さで練習する", new Color(60, 150, 110, 255), true),
            new("リプレイ", "これまでの演奏を\nもう一度見られるよ！", new Color(200, 115, 45, 255), true),   // 12/30 たけらい「モード選択にそれ追加してもいいかも」
            new("着せ替え", "どんちゃん・ぷちキャラ・ネームプレートをえらぶ", new Color(135, 90, 170, 255), true),
            new("設定", "音・キー・画面・スキンなどの設定", new Color(90, 100, 125, 255), true),
            new("フィードバック", "ご意見・不具合を GitHub で送信（ログインが必要）", new Color(170, 90, 120, 255), true),
            new("クレジット", "使用しているソフト・フォント・ライセンス", new Color(60, 130, 150, 255), true),
        }.Where(i => i.Title != "オンライン" || !Platform.MobileHost.Active).ToArray();   // Android 版は、まだオンラインなし

        // 選んでいる項目(ほかの画面から戻ってきても同じ場所)。先頭・末尾を越えない
        private static int cursor = 0;
        private readonly BarList list = new(MenuSkin.ModeFolder) { EntryRim = true };
        public override bool IsOnline => deciding?.Title == "オンライン";
        private Item? deciding;                // 決定して、枠が点滅している項目
        private const string EntryFolder = "Image/01.Entry/";
        private const string EntryBarFolder = EntryFolder + "Bar/";
        private const int EntryBarTopKeep = 110;
        private const string EntryBackground = EntryFolder + "Background.png";
        private float backgroundTime;

        // お知らせ
        private string toast = "";
        private float toastTimer = 0f;

        // 段位道場のカテゴリ選び（dan.def ごと）。TaikøNauts と同じく、モード選択で段位道場を決めると
        //   板の上に吹き出し「◀ 2026段位道場 ▶」が出て、←→で選んでドンで決める（10/31 の動画 01-44-20 の17〜23秒）。
        //   吹き出しは A-Style の 01.Entry/DanCategorySelect/Popup.png（870×122）を原寸で (525, 258)。
        //   動画では吹き出しの外は暗くなる。矢印は Cursor.png（50×50、右は左右反転）
        private const string CategoryPopup = EntryFolder + "DanCategorySelect/Popup.png";
        private const string CategoryCursor = EntryFolder + "DanCategorySelect/Cursor.png";
        private static readonly Rectangle PopupArea = new(525f, 258f, 870f, 122f);
        private bool choosingCategory;
        // 2人目の途中参加（データ選択 → 通信中 → 完了）。まだ使っていない方のキーのドンで開く
        private readonly PlayerJoin join = new();
        public override bool IsWaitingKey => join.Naming;
        public override bool CanOpenSettings => !join.Naming && !join.Busy;
        public override (string Text, KeyboardKey Key)[] TouchKeys => join.Active ? [] : [("データ選択", KeyboardKey.F5)];
        private int categoryChoice;
        private float popupAge;

        // どんちゃんの声（11/9 の TaikøNauts の録画 2026-11-09 02-11-13.mp4・02-23-14.mp4 で確かめた）
        //   ・画面に入る → 「モードを選んでね」（SelectMode）→ 鳴り終わったら、カーソルの項目の声をくり返す
        //     （「演奏ゲーム」は 2.31秒ごと、「段位道場」は 4.35秒ごとに、何もしなければずっと）
        //   ・カーソルを動かす → 板が開いてからその項目の声をくり返す（声の無い項目なら止める）
        //   ・決める → くり返しをやめて「ModeSelected」（段位道場はカテゴリを決めたとき）
        //   前は段位道場の声を「決めたとき」に鳴らしていたけど、本家はカーソルが乗っている間の声だった
        private const string SelectModeVoice = "Sound/Entry/SelectMode.ogg";
        private const string ModeSelectedVoice = "Sound/Entry/ModeSelected.ogg";

        private static string? VoiceOf(Item item) => item.Title switch
        {
            "演奏ゲーム" => "Sound/Entry/EnsoGame.ogg",
            "段位道場" => "Sound/Entry/DaniDojo.ogg",
            _ => null,
        };

        private bool itemVoicePending;
        private bool enterVoiceWaiting;   // 「モードを選んでね」をまだ言っていない。暗い間は待つ（12/30 たけらい）

        // 画面が明るくなりきったら、「モードを選んでね」→ 選んでいる項目の声。先に操作していたら言わない
        private void PlayEnterVoice()
        {
            enterVoiceWaiting = false;
            if (VoiceOf(Current) is string itemVoice) MenuVoice.PlayThenLoop(SelectModeVoice, itemVoice, MenuVoice.GuidePeriod);
            else MenuVoice.Play(SelectModeVoice);
        }

        private void LoopItemVoice()
        {
            enterVoiceWaiting = false;
            if (VoiceOf(Current) is string voice) MenuVoice.Loop(voice, MenuVoice.GuidePeriod);
            else MenuVoice.Stop();
        }

        private static Item Current => Items[cursor];

        private readonly MenuChara chara = new();   // 左下のどんちゃん（A-Style だけ。MenuChara.cs）

        // ===== エントリーから入ってきたときの出かた =====
        //   11/11 の録画（2026-11-11 23-40-44.mp4 の 105.9秒〜）を 1/60秒ずつ見た。エントリーの板が消えきった時を 0 として：
        //     0.07     選んでいる板（閉じた形）とネームプレートが出る
        //     0.33〜0.48 板が開く（BarList のいつもの動き。ここでは 0.43〜0.53秒になる）
        //     0.18〜0.53 どんちゃんが左上から飛んできて、定位置に着地する
        //       12/25 たけらい「左上からきてその定位置に移動してくるって感じ」。2026-12-25 13-26-53.mkv を 1/60秒ずつ測った：
        //       横は1コマ 18.6px の同じ速さ、縦は定位置の 175px 上から、最後の 0.2秒で加速しながら落ちる（前は横にすべるだけだった）
        //     0.47〜0.62 左上の太鼓の案内が、じわっと出る
        //     0.55〜0.67 ほかの板が、上と下の外からすべって入ってくる
        //   その間は操作できない。暗い幕（エントリーの板のうしろ）は、最初の 0.2秒で消える
        //   本家は板がじわっと出る（0.07〜0.2秒）けど、ここではパッと出している
        private const float IntroBarAt = 0.07f, IntroCharaStart = 0.17f, IntroCharaEnd = 0.53f, IntroCharaSpeed = 18.6f * 60f;
        private const float IntroCharaHeight = 175f, IntroCharaFall = 0.2f;
        // 定位置からのずれ（右・下がプラス）
        public static (float X, float Y) IntroCharaOffset(float time)
        {
            float left = Math.Max(0f, IntroCharaEnd - time);   // 着地までの秒
            float fall = 1f - Math.Min(1f, left / IntroCharaFall);
            return (-IntroCharaSpeed * left, -IntroCharaHeight * (1f - fall * fall));
        }
        private const float IntroGuideStart = 0.47f, IntroGuideEnd = 0.62f;
        private const float IntroOthersStart = 0.55f, IntroOthersEnd = 0.67f, IntroOthersShift = 500f, IntroEnd = 0.70f;
        private const float IntroDimSeconds = 0.2f;
        private float introTime = -1f;   // 入ってきてからの秒（-1 なら、ふつうに全部出す）

        // 左上の太鼓の案内（選曲画面と同じ Control_Guide/Large。11/11 の録画でモード選択にも出ていた）
        private Aup2? controlGuide;
        private float guideClock;

        public ModeSelectScene(bool intro = false)
        {
            introTime = intro && !SceneManager.SkipTransitions ? 0f : -1f;
        }

        public override void Enter()
        {
            NamePlate.Preload();
            FontManager.PreloadSkinMain(Items.Select(i => i.Title));
            FontManager.PreloadDetail(Items.Select(i => i.Description.Replace("\n", "")).Concat(new[] { "すきな曲や、むずかしさを", "えらんであそべるよ！" }).Concat(Items.SelectMany(i => i.Description.Split('\n'))));   // 説明は細かい字のフォント
            chara.Load();
            CharaConfig? cc = CharaBaker.Config;
            CharaLoop();
            cursor = Math.Clamp(cursor, 0, Items.Length - 1);
            list.Reset(cursor);
            deciding = null;
            backgroundTime = 0f;
            guideClock = 0f;
            controlGuide?.Unload();
            controlGuide = null;
            if (SkinManager.CurrentPath is string skinPath && !SkinManager.SystemSkin)
            {
                controlGuide = Aup2.Load(Path.Combine(skinPath, "Image", "99.Common", "Control_Guide", "Large", "Anime.aup2"));
                if (controlGuide != null)
                {
                    controlGuide.Preload();
                    if (!controlGuide.HasAllImages) { controlGuide.Unload(); controlGuide = null; }
                }
            }
            MenuSkin.Preload(MenuSkin.ModeFolder, MenuSkin.BarImages.Concat(new[] { "Background.png", "Background/0.png" }));
            MenuSkin.Preload(EntryFolder, new[] { "Background.png", "Header.png", "Background_Fireworks.png" });
            MenuSkin.Preload(EntryBarFolder, new[] { "Bar/0.png", "Bar/1.png", "Title/0.png", "Title/1.png",
                "Overlay.png", "Selected.png", "Pop/0.png", "1POnly.png" });
            choosingCategory = false;
            enterVoiceWaiting = true;
            itemVoicePending = false;
            // 段位のカテゴリを、決める前に読んでおく（裏で読むので止まらない）
            if (!DanList.IsScanned && !DanList.IsScanning) DanList.StartScan();
            // 「はじめの設定」から戻ってきた：途中参加の通信中から続ける
            if (PlayerJoin.Pending is PlayerJoin.ResumeInfo pending) join.Resume(pending);
        }

        public override void Exit()
        {
            chara.Dispose();
            controlGuide?.Unload();
            controlGuide = null;
            MenuVoice.CancelPending();
            MenuVoice.StopLoop();
            join.Dispose();
        }

        // Escでエントリーへ戻る。この戻り方では効果音を鳴らさない。
        public override void OnBack()
        {
            if (join.Active) { join.Back(); return; }
            if (choosingCategory)
            {
                choosingCategory = false;
                LoopItemVoice();
                return;
            }
            if (deciding != null)
            {
                deciding = null;
                list.EndDecide();
                LoopItemVoice();
                CharaBackToLoop();
                return;
            }
            SceneManager.Simple(new EntryScene());
        }

        public override void Update(float dt)
        {
            backgroundTime = (backgroundTime + dt) % 3.2f;
            SongSelectScene.PrepareListText();
            chara.Update(dt);
            if (toastTimer > 0f) toastTimer -= dt;
            list.Update(dt, cursor);
            guideClock += dt;
            if (enterVoiceWaiting && SceneManager.FullyShown && !join.Active) PlayEnterVoice();
            if (introTime >= 0f)
            {
                // 入ってくる動きの間は、何もできない
                introTime += dt;
                if (introTime >= IntroEnd) introTime = -1f;
                else return;
            }
            // 途中参加の板が出ている間は、そちらだけ動かす
            if (join.Active)
            {
                PlayerJoin.Result result = join.Update(dt);
                if (result == PlayerJoin.Result.Finished) LoopItemVoice();   // 「完了」の声で止まった、項目の声を戻す
                else if (result == PlayerJoin.Result.Setup)
                {
                    // 名前を入れた：「はじめの設定」へ行って、終わったらこの画面に戻って通信中から続ける（11/13 たけらい ②B）
                    PlayerJoin.ResumeInfo info = join.MakeResume();
                    PlayerJoin.Pending = info;
                    SceneManager.Simple(new SetupScene(info.Slot, () => new ModeSelectScene()));
                }
                return;
            }
            if (itemVoicePending && list.Expand > 0 && deciding == null && !choosingCategory)
            {
                itemVoicePending = false;
                LoopItemVoice();
            }
            DanList.Update();
            if (choosingCategory)
            {
                UpdateCategory(dt);
                return;
            }

            // 決定したあとの点滅中は、何もできない。点滅が終わったら次の画面へ
            if (deciding != null)
            {
                // 演奏ゲームは板を消して背景だけを見せてから暗転する。
                // お手本36.5〜37秒付近の背景だけの区間。待ち時間0.4秒は仮調整。
                float backgroundWait = deciding.Title == "演奏ゲーム" ? 0.4f : 0f;
                if (list.DecideTime < BarList.BlinkEnd + backgroundWait) return;
                Item item = deciding;
                hideDecidedList = item.Title == "演奏ゲーム";
                deciding = null;
                list.EndDecide();
                Open(item);
                // 画面が替わらないとき（設定は上に重ねて開くだけ）だけ、いつもの動きに戻す。
                //   11/27 たけらい「選んだ時のどんちゃんの動き、画面が切り替わる前にリセットされてる」：
                //   前は画面が替わるときも戻していたので、暗くなっていく間にジャンプの決めポーズが消えていた
                if (!SceneManager.IsBlocking) CharaBackToLoop();
                return;
            }

            // 2人目の途中参加：まだ使っていない方のキーのドン（11/12 たけらい「モード選択の時に2Pキーを押すとエントリーできて…」）
            if (PlayerJoin.NewPlayerPressed)
            {
                join.OpenForNewPlayer();
                return;
            }
            if (KeyPresses.IsPressed(KeyboardKey.F5))
            {
                SceneManager.Simple(new EntryScene(selectData: true));
                return;
            }
            // ← カッ(左縁)・↑ で上、カッ(右縁)・↓ で下
            int move = 0;
            if (InputManager.IsDrumPressed(DrumPart.LeftKa) || KeyPressed(KeyboardKey.Up)) move--;
            if (InputManager.IsDrumPressed(DrumPart.RightKa) || KeyPressed(KeyboardKey.Down)) move++;
            float wheel = AppWindow.GetMouseWheelMove();
            if (wheel > 0) move--;
            else if (wheel < 0) move++;
            if (move != 0) Move(move);

            if (InputManager.IsDonPressed() || KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter))
                Decide();
        }

        private void Move(int direction)
        {
            int next = Math.Clamp(cursor + Math.Sign(direction), 0, Items.Length - 1);
            if (next == cursor) return;
            cursor = next;
            list.Collapse();
            MenuSounds.Ka();
            MenuVoice.Stop();
            enterVoiceWaiting = false;
            itemVoicePending = true;
        }

        private void Decide()
        {
            Item item = Current;
            if (LocalSession.Count == 2 && item.Title is "段位道場" or "特訓モード" or "リプレイ" or "オンライン")
            {
                ShowToast("このモードは1人プレイ専用です");
                MenuSounds.Ka();
                return;
            }
            if (!item.Ready)
            {
                MenuSounds.Ka();
                ShowToast($"{item.Title}は準備中です");
                return;
            }
            MenuSounds.Don();

            // 段位道場：段位のカテゴリが読めていれば、先にカテゴリを選ぶ
            if (item.Title == "段位道場" && DanList.IsScanned && DanList.Categories.Count > 0)
            {
                choosingCategory = true;
                categoryChoice = Math.Clamp(DanSelectScene.CategoryIndex, 0, DanList.Categories.Count - 1);
                popupAge = 0f;
                enterVoiceWaiting = false;
                MenuVoice.StopLoop();   // 本家：カテゴリの吹き出しが出たら、段位道場の声のくり返しが止まった
                return;
            }
            StartDecide(item);
        }

        private void StartDecide(Item item)
        {
            if (item.Title != "オンライン" && SceneManager.SkipTransitions) { Open(item); return; }
            hideDecidedList = false;
            deciding = item;
            list.StartDecide();
            enterVoiceWaiting = false;
            MenuVoice.Play(ModeSelectedVoice);
            // どんちゃんがくるっと1回転して、ポーズで止まる（12/25 の TaikøNauts の録画。CharaBaker.DecideAnim）。
            //   1回転のアニメが無いキャラは、難易度を決めたときと同じジャンプ
            //   11/12 たけらい「モード選択時も選択したらどんちゃんが難易度選んだ時みたいに動いてほしい」
            if (chara.Config is not CharaConfig cc) return;
            if (chara.HasAnim(CharaBaker.DecideAnim)) chara.PlayToEnd(CharaBaker.DecideAnim, cc.EntryModeDecideLoopTime);
            else if (chara.HasAnim(CharaBaker.SongStartAnim))
                chara.PlayHold(CharaBaker.SongStartAnim, cc.SongSelectSongStartTime, cc.SongSelectSongStartJumpIndex);
        }

        // どんちゃんを、いつものくり返しの動きに戻す（決定をやめたとき・設定のように同じ画面に残るとき）
        private void CharaBackToLoop() => CharaLoop();

        // モード選択のどんちゃんの通常の動き：演奏画面の normal（うんうん）
        //   11/13 の録画（2026-11-13_09-37-49.mp4 の 23.6〜39 秒）を 1/60 秒ずつ測った：口を閉じたにっこり顔で、
        //   ジャンプはせず、ちょうど 0.5 秒ごとに1回うなずいていた（顔の上下が 25.25, 25.75, 26.25 … 秒）
        //   推測なんだけど、モード選択の BGM が 120 BPM で、normal を1拍0.5秒で回している。
        //   normal は Config.json の normalMotionBeat 拍で1周なので、1周 = その拍数 × 500ms
        //   normal が無いキャラは songselect_loop。決めたときは、難易度を決めたときと同じ動き（Decide の PlayHold）
        private const float ModeSelectBeatMs = 500f;
        private void CharaLoop()
        {
            if (chara.Config != null && !chara.HasAnim("normal")) { chara.SetIdle("songselect_loop", c => c.SongSelectLoopTime); return; }
            chara.SetIdle("normal", c => (int)Math.Round(c.NormalMotionBeat * ModeSelectBeatMs));
        }

        // カテゴリの吹き出し：カッ・←→で選ぶ、ドンで決める（決めると板が光って段位道場へ）
        private void UpdateCategory(float dt)
        {
            popupAge += dt;
            int count = DanList.Categories.Count;
            if (count == 0) { choosingCategory = false; return; }

            int move = 0;
            if (InputManager.IsDrumPressed(DrumPart.LeftKa) || KeyPressed(KeyboardKey.Left)) move--;
            if (InputManager.IsDrumPressed(DrumPart.RightKa) || KeyPressed(KeyboardKey.Right)) move++;
            float wheel = Game.IsSettingsOpen ? 0f : AppWindow.GetMouseWheelMove();   // ホイールでも変えられる（上で左、下で右）
            if (wheel > 0) move--;
            else if (wheel < 0) move++;
            if (move != 0) MoveCategory(move);

            if (InputManager.IsDonPressed() || KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter))
                DecideCategory();
        }

        // 段位道場のカテゴリを1つ左右へ（キー・太鼓・ホイール・矢印のクリック）
        private void MoveCategory(int move)
        {
            int count = DanList.Categories.Count;
            if (count < 2) return;
            categoryChoice = (categoryChoice + Math.Sign(move) + count) % count;
            MenuSounds.Ka();
        }

        // 段位道場のカテゴリを決める（ドン・Enter・吹き出しか板のクリック）
        private void DecideCategory()
        {
            if (!choosingCategory) return;
            MenuSounds.Don();
            DanSelectScene.CategoryIndex = categoryChoice;
            choosingCategory = false;
            StartDecide(Current);
        }

        // 点滅が終わったら、その項目の画面を開く
        private static void Open(Item item)
        {
            switch (item.Title)
            {
                case "演奏ゲーム": SceneManager.ToSongSelectFromMode(new SongSelectScene(fromMode: true)); break;
                case "オンライン": SceneManager.Simple(new OnlineScene()); break;
                case "特訓モード": SceneManager.ToSongSelectFromMode(new SongSelectScene(training: true, fromMode: true)); break;
                case "段位道場": SceneManager.ToDanSelectFromMode(new DanSelectScene(intro: true)); break;
                case "リプレイ": SceneManager.Simple(new ReplayListScene()); break;
                case "着せ替え": SceneManager.Simple(new DressingScene()); break;
                case "設定": Game.OpenSettings(); break;
                case "フィードバック": SceneManager.Simple(new FeedbackScene()); break;
                case "クレジット": SceneManager.Simple(new CreditsScene()); break;
            }
        }

        private void ShowToast(string text)
        {
            toast = text;
            toastTimer = Gui.NoticeSeconds;
        }

        // .tja がドロップされたら、テスト用に譜面を流す(前のホーム画面と同じ)
        public override void OnFilesDropped(string[] paths)
        {
            string? tja = paths.FirstOrDefault(PlayScene.IsTja);
            if (tja != null) SceneManager.ChangeScene(new PlayScene(tja));
        }

        private static bool KeyPressed(KeyboardKey key) => KeyPresses.IsPressed(key) || AppWindow.IsKeyPressedRepeat(key);

        // ===== 描画 =====

        public override void Draw()
        {
            Gui.BeginFrame();
            // 途中参加の板が出ている間は、下の画面はマウスで押せない
            if (join.Active) Gui.SetClip(new Rectangle(0, 0, 0, 0));
            else Gui.ResetClip();
            bool entryBackground = MenuSkin.Whole(EntryBackground, new Rectangle(0, 0, Screen.Width, Screen.Height), Color.White);
            if (entryBackground) DrawEntryFireworks();
            else if (!DrawSkinBackground())
            {
                Color baseColor = Current.Color;
                Raylib.DrawRectangleGradientV(0, 0, Screen.Width, Screen.Height,
                    Raylib.ColorBrightness(baseColor, -0.55f), Raylib.ColorBrightness(baseColor, -0.8f));
            }

            // どんちゃん：モード選択も選曲と同じ songselect_loop（11/8 の録画で確かめた。板より奥）
            if (CharaBaker.Config is CharaConfig ec && (introTime < 0f || introTime >= IntroCharaStart))
            {
                // 入ってきたとき：左上から飛んできて、定位置に着地する
                var (flyX, flyY) = introTime < 0f ? (0f, 0f) : IntroCharaOffset(introTime);
                Rlgl.PushMatrix();
                Rlgl.Translatef(flyX, flyY, 0f);
                chara.DrawPlayers(ec.EntryX, ec.EntryY, ec.EntryScale, LocalSession.Players);
                Rlgl.PopMatrix();
            }

            DrawList();

            if (entryBackground)
            {
                // 上のプレイ情報は板より手前に出す（板が上へ流れても隠さない）
                MenuSkin.Whole(EntryFolder + "Header.png", new Rectangle(0, 0, Screen.Width, Screen.Height), Color.White);
                FreePlay();
            }
            else
            {
                Text("モードをえらぶ", 40, 26, 44, Color.White);
                // 11/26 たけらい「左下説明いらない」：操作の説明と .tja ドラッグ＆ドロップの説明は出さない
            }

            // 左上の太鼓の案内
            if (controlGuide is Aup2 guide && deciding == null && !hideDecidedList)
            {
                float guideAlpha = introTime < 0f ? 1f : Math.Clamp((introTime - IntroGuideStart) / (IntroGuideEnd - IntroGuideStart), 0f, 1f);
                if (guideAlpha > 0f) guide.Draw(guide.LoopedFrameAt(guideClock), SongSelectScene.GuideOffset, guideAlpha);
            }

            if (introTime < 0f || introTime >= IntroBarAt) NamePlate.DrawPlayers();
            PuchiChara.DrawPlayers("entry");
            // エントリーの板のうしろにあった暗い幕が、消えていく
            if (introTime >= 0f && introTime < IntroDimSeconds)
                Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, new Color(0, 0, 0, (int)(150 * (1f - introTime / IntroDimSeconds))));
            foreach (int side in LocalSession.Players)
                if (!Game.IsSettingsOpen && deciding == null && !choosingCategory && Gui.Clicked(NamePlate.MenuArea(side)))
                { SceneManager.Simple(new EntryScene(selectData: true)); break; }
            if (choosingCategory) DrawCategoryPopup();
            if (toastTimer > 0f) Gui.Notice(toast, toastTimer);
            join.Draw(!Game.IsSettingsOpen);
        }

        // カテゴリの吹き出し（まわりは暗くする）
        private void DrawCategoryPopup()
        {
            float t = Math.Clamp(popupAge / 0.1f, 0f, 1f);
            Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, new Color(0, 0, 0, (int)(110 * t)));
            if (DanList.Categories.Count == 0) return;
            string title = DanList.Categories[Math.Clamp(categoryChoice, 0, DanList.Categories.Count - 1)].Title;
            Color ink = new(12, 12, 16, 255);

            if (!MenuSkin.Whole(CategoryPopup, PopupArea, MenuSkin.White(t)))
            {
                Rectangle pill = new(PopupArea.X + 20f, PopupArea.Y + 18f, PopupArea.Width - 40f, 72f);
                SmoothShapes.Rounded(pill, 1f, 12, Fade(ink, t));
                SmoothShapes.Rounded(new Rectangle(pill.X + 6f, pill.Y + 6f, pill.Width - 12f, pill.Height - 12f), 1f, 12,
                    Fade(new Color(244, 244, 244, 255), t));
            }
            // 12/21 たけらい「文字の座標おかしい」：A-Style の Popup.png は白いところが y31〜88（まんなか 59.5）。
            //   前は字のまんなかが y54 くらい（上のすき間 4px・下 15px）だったので、5px 下げてまんなかにそろえる
            Outlined(title, new Rectangle(PopupArea.X + 90f, PopupArea.Y + 27f, PopupArea.Width - 180f, 66f), 34f,
                Fade(Color.White, t), Fade(ink, t));

            // 左右の矢印（カテゴリが2つ以上のときだけ。ゆっくり明るくなったり暗くなったり）
            if (DanList.Categories.Count < 2) return;
            float pulse = 0.55f + 0.45f * MathF.Abs(MathF.Sin(popupAge * MathF.PI));
            Rectangle left = new(PopupArea.X + 25f, PopupArea.Y + 31f, 50f, 50f);
            Rectangle right = new(PopupArea.X + PopupArea.Width - 75f, PopupArea.Y + 31f, 50f, 50f);
            if (!MenuSkin.Whole(CategoryCursor, left, MenuSkin.White(t * pulse)))
                Outlined("◀", left, 34f, Fade(new Color(255, 236, 110, 255), t * pulse), Fade(ink, t));
            if (!MenuSkin.Part(CategoryCursor, new Rectangle(0, 0, -50, 50), right, MenuSkin.White(t * pulse)))
                Outlined("▶", right, 34f, Fade(new Color(255, 236, 110, 255), t * pulse), Fade(ink, t));

            // クリック（11/27 たけらい「段位道場系はできるようにしよう」）：矢印で左右、吹き出しの真ん中で決定
            //   出てくる途中（0.1秒）は押せない（ドンで開いた直後のクリックで、すぐ決まらないように）
            if (t < 1f || Game.IsSettingsOpen) return;
            if (Gui.Clicked(left)) MoveCategory(-1);
            else if (Gui.Clicked(right)) MoveCategory(1);
            else if (Gui.Clicked(PopupArea)) DecideCategory();
        }

        // 01.Entry が無いスキンはモード専用画像を試し、無ければシステムのグラデーションに戻す
        private static bool DrawSkinBackground()
        {
            Rectangle screen = new(0, 0, Screen.Width, Screen.Height);
            return MenuSkin.Whole(MenuSkin.ModeFolder + "Background.png", screen, Color.White)
                || MenuSkin.Whole(MenuSkin.ModeFolder + "Background/0.png", screen, Color.White);
        }

        private void DrawEntryFireworks()
        {
            // 背景と別になっている花火(300×300 の2コマ)をゆっくり浮かべる
            DrawFirework(380, 75, 0, 0.25f);
            DrawFirework(1360, 85, 1, 1.45f);
        }

        private void DrawFirework(float x, float y, int cell, float offset)
        {
            if (SkinManager.GetTexture(EntryFolder + "Background_Fireworks.png") is not Texture2D texture) return;
            float age = (backgroundTime + offset) % 3.2f;
            if (age >= 1.4f) return;
            float size = 300f * (0.7f + 0.3f * age / 1.4f);
            float alpha = MathF.Sin(age / 1.4f * MathF.PI) * 0.6f;
            Raylib.DrawTexturePro(texture, new Rectangle(cell * 300, 0, 300, 300),
                new Rectangle(x - size / 2, y - size / 2, size, size), System.Numerics.Vector2.Zero, 0f, Fade(Color.White, alpha));
        }

        // 項目(斜めに並べる。先頭と末尾の外には項目を描かない)
        private bool hideDecidedList;

        private void DrawList()
        {
            if (hideDecidedList || deciding?.Title == "演奏ゲーム" && list.DecideTime >= BarList.BlinkEnd) return;
            // カテゴリの吹き出しが出ている間は、ほかの板は押せない（選んでいる板を押すとカテゴリを決める）
            bool clickable = deciding == null && introTime < 0f;
            bool entryLayout = EntryBarType(Items[0]) >= 0;
            int selectedPos = cursor;

            // 選んでいる板は、ほかの板の上に描くので最後
            Rectangle? selectedArea = null;
            for (int pos = 0; pos < Items.Length; pos++)
            {
                Item item = Items[pos];
                float distance = pos - list.Shown;
                Rectangle area = BarList.BarArea(distance);
                // モード選択の動画は選曲より上下の板が50px離れている
                if (entryLayout) area.Y += Math.Clamp(distance, -1f, 1f) * 50f;
                if (area.Y > Screen.Height || area.Y + area.Height < 0) continue;

                bool selected = pos == selectedPos;
                if (selected)
                {
                    Rectangle openedArea = list.OpenArea(area);
                    if (entryLayout)
                    {
                        float spread = 23f * EaseOut(list.Expand);
                        openedArea.Y -= spread;
                        openedArea.Height += spread * 2;
                    }
                    selectedArea = openedArea;
                }
                else if (introTime < 0f) DrawItem(item, area, 0f);
                else if (introTime >= IntroOthersStart)
                {
                    // 入ってきたとき：上の板は上から、下の板は下から、すべって入ってくる
                    float p = Math.Clamp((introTime - IntroOthersStart) / (IntroOthersEnd - IntroOthersStart), 0f, 1f);
                    Rlgl.PushMatrix();
                    Rlgl.Translatef(0f, MathF.Sign(distance) * IntroOthersShift * (1f - p) * (1f - p), 0f);
                    DrawItem(item, area, 0f);
                    Rlgl.PopMatrix();
                }

                // クリック：ほかの項目なら選ぶ、選んでいる項目なら決定
                if (clickable && choosingCategory)
                {
                    if (selected && popupAge >= 0.1f && Gui.Clicked(selectedArea is Rectangle openBar ? openBar : area)) DecideCategory();
                }
                else if (clickable && Gui.Clicked(selected && selectedArea is Rectangle open ? open : area))
                {
                    if (selected) Decide();
                    else
                    {
                        cursor = pos;
                        list.Collapse();
                        MenuSounds.Ka();
                        MenuVoice.Stop();          // キーで動かしたとき（Move）と同じ。前の項目の案内が鳴り続けていた
                        enterVoiceWaiting = false;
                        itemVoicePending = true;
                    }
                }
            }

            if (selectedArea is Rectangle sel && (introTime < 0f || introTime >= IntroBarAt))
            {
                Item selectedItem = Items[selectedPos];
                int entryType = EntryBarType(selectedItem);
                // 素材のない板(特訓モード・着せ替え・設定)も、素材のある板と同じ枠と光(01.Entry/Bar/Selected.png)を使う
                //   11/26 たけらい「素材ないやつの周りのグローの感じが違うからまねして」
                string? entrySelected = MenuSkin.Has(EntryBarFolder + "Selected.png") ? EntryBarFolder + "Selected.png" : null;
                list.DrawFrame(sel, 1f, entrySelected);
                DrawItem(selectedItem, sel, list.Expand);
                if (entryType == 0 && list.FrameShown)
                {
                    float alpha = Math.Clamp(list.FrameSeconds / 0.13f, 0f, 1f);
                    MenuSkin.Whole(EntryBarFolder + $"Pop/{entryType}.png", new Rectangle(288, 271, 1344, 486), MenuSkin.White(alpha));
                }
            }
        }

        // A-Style の 2・3 は「プレイヤー設定」「AIバトル演奏」で、TakeTaikoSimulator の項目とは違う
        private static int EntryBarType(Item item)
        {
            int type = item.Title switch { "演奏ゲーム" => 0, "段位道場" => 1, _ => -1 };
            return type >= 0 && MenuSkin.Has(EntryBarFolder + $"Bar/{type}.png", EntryBarFolder + $"Title/{type}.png")
                ? type : -1;
        }

        // 1本の板。open は開き具合(0→1)
        private void DrawItem(Item item, Rectangle area, float open)
        {
            int entryType = EntryBarType(item);
            if (entryType >= 0)
            {
                DrawEntryBar(item, entryType, area, open);
                return;
            }

            Color fill = item.Ready ? item.Color : Raylib.ColorBrightness(item.Color, -0.4f);
            // 開いた板の中の明るい板は、段位道場と同じで、名前の下から広げる
            //   12/22 たけらい「サブタイトルの枠を…自分で追加した機能たちはこうなってる」→ 段位道場の形にそろえる
            Rectangle plate = DescriptionPlate(area);
            list.DrawBody(area, fill, 1f, plain: false, open > 0f ? plate : null);
            Color text = item.Ready ? Color.White : new Color(215, 215, 225, 255);

            // 演奏ゲームの画像と同じ、見える字の高さ・中心・二重の縁で描く。
            // フォントの行の高さで中央に置くと、字形と太い縁が上下にはみ出す。
            DrawCodeTitle(item.Title, area, open, text, fill);
            if (open > 0f) DrawDescription(item.Description, plate);
        }

        // 開いた板の説明欄（名前の下。スキンの絵の板も、プログラムで描く板も同じ場所）
        private static Rectangle DescriptionPlate(Rectangle area) =>
            new(area.X + 70, area.Y + 135, area.Width - 140, area.Height - 157);

        // 説明：白い字に黒い縁。行の間 55px で、欄の真ん中にそろえる（段位道場の3行に合わせた）
        private static void DrawDescription(string description, Rectangle plate)
        {
            if (plate.Height <= 90) return;
            string[] lines = description.Split('\n');
            float lineHeight = Math.Min(55f, (plate.Height - 20f) / lines.Length);
            float top = plate.Y + (plate.Height - lineHeight * lines.Length) / 2f;
            for (int i = 0; i < lines.Length; i++)
                OutlinedDetail(lines[i], new Rectangle(plate.X + 20, top + i * lineHeight, plate.Width - 40, lineHeight), DescriptionSize, Color.White, DescriptionInk, 4f);
        }

        private static readonly Color DescriptionInk = new(20, 20, 24, 255);

        private const float OpenTitleDrop = 10f, DescriptionSize = 30f;

        // A-Style Title/0.png を実測：白い字は高さ66px、黒い外縁まで85px。
        // 980×160画像内の字の中心(485.5,81.5)を、板の原点へ直すと(幅/2-4.5,63.5)。
        // 自前の名前も白い字65px＋色の縁5.5px＋黒い外縁4pxで、同じ位置に収める。
        private const float CodeTitleInkHeight = 65f;
        private const float CodeTitleInnerOutline = 5.5f, CodeTitleOuterOutline = 9.5f;
        private const float CodeTitleCenterOffsetX = -4.5f, CodeTitleCenterY = 63.5f;

        private static void DrawCodeTitle(string title, Rectangle bar, float open, Color text, Color barColor)
        {
            const float measureSize = 78f;
            Rectangle ink = FontManager.MeasureSkinMainInk(title, measureSize);
            if (ink.Width <= 0f || ink.Height <= 0f) return;

            // 白い字の実際の高さを揃える。文字数やフォントが違っても、外縁まで板に収める。
            float scale = CodeTitleInkHeight / ink.Height;
            float maxWidth = Math.Max(1f, bar.Width - 140f - CodeTitleOuterOutline * 2f);
            scale = Math.Min(scale, maxWidth / ink.Width);
            float size = measureSize * scale;
            float outer = Math.Min(CodeTitleOuterOutline, DynamicFont.MaxOutline(size));
            float inner = Math.Min(CodeTitleInnerOutline, outer);
            float centerX = bar.X + bar.Width / 2f + CodeTitleCenterOffsetX;
            float centerY = bar.Y + CodeTitleCenterY + OpenTitleDrop * Math.Clamp(open, 0f, 1f);
            float x = centerX - (ink.X + ink.Width / 2f) * scale;
            float y = centerY - (ink.Y + ink.Height / 2f) * scale;
            Color colorOutline = Raylib.ColorBrightness(barColor, -0.28f);

            // 外から黒 → 板より少し濃い色 → 白。二つの縁は同じ字形・同じ位置に重ねる。
            // 縁は SDF(太らせた形)で描き、白い字だけはその大きさで作ったくっきりした字で上に重ねる
            //   11/26 たけらい「素材ないやつの文字が見ずらい。ぼやけてる…AAが効いてない」：
            //   SDF は 48px で持っている字を 80px 以上に引き伸ばしていて、画数の多い字(訓・替)の角が丸くぼやけていた
            FontManager.DrawSkinMainOutlined(title, x, y, size, colorOutline, Color.Black, outer);
            FontManager.DrawSkinMainOutlined(title, x, y, size, colorOutline, colorOutline, inner);
            // くっきりした字と SDF の字は、作り方の違いで少しずれるので、見える字の真ん中どうしを合わせる
            //   12/21 たけらい「（フィードバックとクレジットで）白のところが違う…クとか比べたら」：
            //   前は文字列まるごとの真ん中で合わせていたので、長い名前（フィードバック）は字の送り幅の差が積もって、
            //   はしの字（ク）の白が縁から左上にずれていた → 1文字ずつ、SDF の字の位置に合わせて置く
            var chars = System.Globalization.StringInfo.GetTextElementEnumerator(title);
            while (chars.MoveNext())
            {
                string ch = chars.GetTextElement();
                Rectangle sdfInk = FontManager.MeasureSkinMainInk(ch, size);
                Rectangle sharpInk = FontManager.MeasureSkinMainInkSharp(ch, size);
                if (sdfInk.Width <= 0f || sharpInk.Width <= 0f) continue;   // 空白など
                float left = x + FontManager.MeasureSkinMain(title[..chars.ElementIndex], size).X;
                float sx = left + (sdfInk.X + sdfInk.Width / 2f) - (sharpInk.X + sharpInk.Width / 2f);
                float sy = y + (sdfInk.Y + sdfInk.Height / 2f) - (sharpInk.Y + sharpInk.Height / 2f);
                FontManager.DrawSkinMainSharp(ch, sx, sy, size, text);
            }
        }

        // 980×160 の板とタイトル。開いたときは土台だけ伸ばし、タイトルは原寸で上に置く
        private static void DrawEntryBar(Item item, int type, Rectangle area, float open)
        {
            Rectangle imageArea = new(area.X - 24, area.Y - 18, area.Width + 48, area.Height + 36);
            // 11/27 たけらい「ボックスの…黒淵の中の外がわの縁の色ついたやつ」のグラデーション：
            //   板の左右の縁は y 40〜105 で「白い光 → 濃い色」に変わる。上下 40px を残して伸ばすと、
            //   開いたときこのグラデが板の高さいっぱいに引き伸ばされて、白い筋が下まで垂れて見えていた。
            //   上は 110px を原寸で残し（光は上の角だけ）、伸ばすのは濃い色で一定の y 110〜120 だけにする
            MenuSkin.NPatch(EntryBarFolder + $"Bar/{type}.png", imageArea, 40, EntryBarTopKeep, 40, 40, Color.White);

            if (open <= 0f)
                MenuSkin.Whole(EntryBarFolder + "Overlay.png", imageArea, Color.White);
            else
            {
                // 閉じた板の白い帯を、開いた板の説明欄に伸ばす
                Rectangle plate = DescriptionPlate(area);
                if (plate.Height > 0)
                    MenuSkin.NPatchPart(EntryBarFolder + "Overlay.png", new Rectangle(93, 38, 794, 84), plate, 10, Color.White);

                if (plate.Height > 90)
                {
                    // 11/14 たけらい「ここのフォントは丸ごになってる。もう3つ目のやつで書いてる」：説明は細かい字のフォント（Default2）
                    //   TaikøNauts のスクショ（1920×1080）：1行目の真ん中 y 572・2行目 628（行の間 56px）、1行目の幅（縁こみ）347px、縁 3〜4px
                    if (type == 0)
                    {
                        OutlinedDetail("すきな曲や、むずかしさを", new Rectangle(plate.X + 20, plate.Y + 49, plate.Width - 40, 48), DescriptionSize, Color.White, DescriptionInk, 4f);
                        OutlinedDetail("えらんであそべるよ！", new Rectangle(plate.X + 20, plate.Y + 105, plate.Width - 40, 48), DescriptionSize, Color.White, DescriptionInk, 4f);
                    }
                    else
                    {
                        DrawDescription(item.Description, plate);   // 段位道場は3行（本家：行の間 55px くらい・白い字に黒い縁）
                    }
                }
            }

            // 開いた板の名前は 10px 下（11/14 TaikøNauts のスクショ：「演奏ゲーム」の字が本家より 10px 上だった。閉じた板は合っていた）
            float titleDrop = OpenTitleDrop * Math.Clamp(open, 0f, 1f);
            MenuSkin.Whole(EntryBarFolder + $"Title/{type}.png",
                new Rectangle(imageArea.X, imageArea.Y + titleDrop, imageArea.Width, 160), Color.White);
            if (type == 1)
                MenuSkin.Whole(EntryBarFolder + "1POnly.png",
                    new Rectangle(area.X - 80, area.Y - 35, 400, 70), Color.White);
        }

    }
}

