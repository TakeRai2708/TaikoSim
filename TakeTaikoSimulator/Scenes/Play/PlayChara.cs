using Raylib_cs;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.Scenes
{
    // 演奏画面のどんちゃん（左上。風船のときは判定枠の近く）
    //
    //   動き方は OpenTaiko の CActImplCharacter をそのまま移した。モーションの名前と速さは TaikøNauts（A-Style）のもの。
    //   ・アニメ1周を Config.json の「○○MotionBeat」拍で再生する（曲の BPM に合わせて動く）
    //       カウンター += (BPM ÷ 60 × 経過秒) ÷ 拍数、　コマ = カウンター × コマ数
    //   ・ループのアニメ（ふつう・ゴーゴー・クリア…）は今の状態で毎フレーム選び直す（カウンターは続ける）
    //   ・1回だけのアニメ（10コンボ・ゴーゴー開始・クリアになった…）は、最後まで行ったら
    //     ループのアニメに戻る（カウンターは 0 から）
    //
    //   ループのアニメの選び方（OpenTaiko の ReturnDefaultAnime と同じ順）
    //     ① 風船を叩いている途中 → balloon_breaking（風船の位置に出す）
    //     ② 曲の終わりでクリア失敗になった → failed_loop（そのあとはずっとこれ）
    //     ③ ゴーゴータイム       → gogo（不可が出ていても、ゴーゴー中はこっち）
    //     ④ 不可のあと           → 6回続けて不可なら failed_loop、それより少なければ miss_loop
    //     ⑤ ノルマクリア（魂ゲージMAXもふくむ）→ clear
    //     ⑥ それ以外             → normal
    //
    //   1回だけのアニメ（OpenTaiko で呼んでいるところと同じタイミング）
    //     ・10コンボごと（ゴーゴー中は出さない）→ 10combo、魂ゲージMAXなら 10combomax
    //     ・ゴーゴー開始               → gogostart
    //     ・ノルマクリアになった瞬間    → clearin、魂ゲージMAXになった瞬間 → soulin
    //     ・風船が割れた → balloon_broke、割れないで終わった → balloon_miss（どちらも風船の位置）
    //     ・不可のあと（miss_loop・failed_loop）に良か可を出した → combocut（立ち直る。OpenTaiko の Return と同じ。ゴーゴー中は出さない）
    //     ・曲の終わりでクリア失敗（段位は不合格）→ failed_down → そのまま failed_loop
    //
    //   ★ 11/8 の TaikøNauts の録画（2026-11-08 00-39-05.mp4、123〜恋がはじまる〜 かんたん）で確かめたこと
    //     ・不可を1つ出す → すぐ miss_loop（1回目の不可でも。コンボが0でも）
    //     ・不可が6回続く → 6回目で failed_loop（3回とも、不可の数を数えたらぴったり6回目）。あいだに failed_down は出ない
    //     ・そのあと良を出す → その瞬間に combocut（寝そべって手足をばたばた）→ normal。4回とも同じ
    //       （最初は「コンボが切れたとき」と思っていたけど、ちがった）
    //     ・ゴーゴー中は不可を出しても gogo のまま（OpenTaiko と同じ）
    //     ・ゲージがクリアになった瞬間と10コンボが同時のときは、10combo が勝つ（OpenTaiko もゲージ → コンボの順）
    //     ・風船：叩いている間は (212, -8) ×0.95、割れたら balloon_broke も同じ場所（1拍で終わる）
    //   ★ 11/9 風船の叩いている途中（balloon_breaking）を OpenTaiko と同じにした（たけらい「叩くたびに左右に動くのがいい」→ A）
    //     ・1回叩くたびに最初のコマからやりなおして、0.2秒で最後のコマまで進めて、最後のコマで止まる（ループしない）
    //       （OpenTaiko：CStage演奏画面共通 の風船を叩いたところで ChangeAnime(Balloon_Breaking, true)、nCharaBeat = 0.2、getNowCharaFrame は最後で止まる）
    //     ・前は叩くのと関係なく 0.65秒でループしていたので、ずっと左右にゆれていた
    //   failed_down は、この録画ではクリアしたので出なかった。曲の終わりのクリア失敗で出す、はまだ推測。
    //   Simple スキンにはどんちゃんがいないので、何も描かない。
    public sealed class PlayChara : IDisposable
    {
        private CharaStream? stream;
        private CharaConfig? config;
        private int fps = 60;            // 1秒に見せるコマ数（設定の「演奏中のどんちゃん」）

        private string anime = "normal";
        private bool oneShot;            // 1回だけのアニメの途中
        private double currentBpm = 120;
        private double counter;          // 0〜1 でアニメ1周
        private float beat = 4f;         // アニメ1周の拍数
        private bool timeBased;          // 拍ではなく秒で進める（拍数の設定が無いアニメ：failed_down）

        private const float BalloonBreakSeconds = 0.2f;   // 風船を1回叩いたときの動き（OpenTaiko の nCharaBeat 0.2）

        // 状態
        private bool goGo;
        /// <summary>オンラインで2人のときの、下のどんちゃん（スキンの 2P の場所に描く）</summary>
        public bool Second { get; init; }
        private bool cleared, maxed;
        private bool missing;            // 不可のあと、まだ良・可を出していない
        private int missStreak;          // 続けて出した不可の数
        private bool failed;             // 曲の終わりでクリア失敗になった
        private bool balloon;            // 風船を叩いている途中
        private bool donChan;            // どんちゃん・かつちゃん（風船のときの位置が、ほかのキャラとちがう）

        private const int MissDownCount = 6;   // 不可がこれだけ続いたら failed_loop（録画で確かめた。OpenTaiko の MissDown も 6）

        // 段位道場：ゲージがクリア・MAX になっても clear・clearin・soulin・10combomax は出さない
        //   11/8 の TaikøNauts の録画（十段をオート、2026-11-08 03-23-19.mp4）で、魂ゲージが 100%（虹）になっても
        //   最後まで normal のままで、10コンボも 10combo（MAX 用ではない）だった
        private bool dan;

        /// <summary>演奏画面に入るときに呼ぶ（焼けているアニメを読む）。isDan は段位道場のとき true</summary>
        public void Load(bool isDan = false)
        {
            Dispose();
            dan = isDan;
            // 動画を作るときは、軽くする設定を使わない
            PlayCharaMode mode = Video.VideoClock.Active ? PlayCharaMode.Normal : ConfigManager.Game.PlayChara;
            fps = mode == PlayCharaMode.Fps15 ? 15 : 60;
            if (mode == PlayCharaMode.Hidden) return;   // 読まない（stream が無ければ、動かさないし描かない）
            config = CharaBaker.Config;
            donChan = CharaBaker.SourceFolder is string source && CharaPositionPreset.IsDonChan(Path.GetFileName(Path.TrimEndingDirectorySeparator(source)));
            if (config == null || CharaBaker.CacheFolder == null) return;
            stream = new CharaStream(CharaBaker.CacheFolder, ahead: 6);
            foreach (string anim in CharaBaker.PlayAnims) stream.Has(anim);   // 焼けているものは先にテクスチャを作っておく
        }

        public void Dispose()
        {
            stream?.Dispose();
            stream = null;
        }

        /// <summary>最初から（段位の次の曲も。ゲージは続くので、そのときの状態から始める）</summary>
        public void Reset(bool isClear, bool isMax)
        {
            goGo = false;
            cleared = isClear && !dan;
            maxed = isMax && !dan;
            missing = false;
            missStreak = 0;
            failed = false;
            balloon = false;
            oneShot = false;
            counter = 0;
            anime = "";   // かならず選び直す（拍数も入れ直す）
            ReturnDefault(true);
        }

        // ===== 演奏から呼ぶ =====

        /// <summary>
        /// 良・可・不可が出た（見逃しの不可もふくむ）。combo は足したあとの数。
        /// isClear・isMax は、その音符のぶんをゲージに足したあとの状態（クリアになった → 10コンボ の順に動かすため）
        /// </summary>
        public void OnJudge(bool bad, int combo, bool noteInGoGo, bool isClear, bool isMax)
        {
            UpdateGauge(isClear, isMax);
            if (bad)
            {
                missStreak++;
                missing = true;
                return;
            }

            // 不可のあとの良・可：立ち直るアニメ（ゴーゴー中は出さない。OpenTaiko の Return と同じ）
            bool recovered = missing;
            missing = false;
            missStreak = 0;
            if (recovered && !goGo && !failed && !balloon) Play("combocut");

            // 10コンボごと（OpenTaiko：ゴーゴー中の音符では出さない。同じアニメの途中なら最初からにしない）
            if (combo > 0 && combo % 10 == 0 && !noteInGoGo)
            {
                string next = maxed ? "10combomax" : "10combo";
                if (!(oneShot && anime == next)) Play(next);
            }
        }

        /// <summary>毎フレーム：ゴーゴー・ゲージ・風船の状態を渡す</summary>
        public void SetState(bool isGoGo, bool isClear, bool isMax, bool balloonHitting)
        {
            if (isGoGo && !goGo) Play("gogostart", config?.GoGoStartMotionFromBeginning ?? true);
            goGo = isGoGo;

            UpdateGauge(isClear, isMax);

            if (balloonHitting && !balloon)
            {
                balloon = true;
                Change("balloon_breaking", true, false);
            }
            else if (!balloonHitting && balloon)
            {
                balloon = false;
                if (anime == "balloon_breaking") ReturnDefault(true);
            }
        }

        // ゲージがクリア・MAX になった瞬間のアニメ
        private void UpdateGauge(bool isClear, bool isMax)
        {
            if (dan) { isClear = false; isMax = false; }
            if (isMax && !maxed) Play("soulin");
            else if (isClear && !cleared) Play("clearin");
            maxed = isMax;
            cleared = isClear;
        }

        /// <summary>曲の終わりでクリア失敗になった（段位は不合格）</summary>
        public void OnFailed()
        {
            if (failed) return;
            failed = true;
            balloon = false;
            if (stream != null && stream.Has("failed_down")) Play("failed_down");
            else ReturnDefault(true);
        }

        /// <summary>風船を1回叩いた（どんちゃんの「吹く」動きを最初からやりなおす）</summary>
        public void OnBalloonHit()
        {
            if (balloon && anime == "balloon_breaking") counter = 0;
        }

        /// <summary>風船が割れた（true）・割れずに終わった（false）</summary>
        public void OnBalloonEnd(bool popped)
        {
            balloon = false;
            Play(popped ? "balloon_broke" : "balloon_miss");
        }

        // ===== アニメの切りかえ =====

        private void Play(string anim, bool fromBeginning = true)
        {
            if (stream == null || !stream.Has(anim)) return;   // そのアニメが無い（まだ焼けていない）なら変えない
            Change(anim, fromBeginning, true);
        }

        private void Change(string anim, bool resetCounter, bool isOneShot)
        {
            anime = anim;
            oneShot = isOneShot;
            if (resetCounter) counter = 0;
            timeBased = anim is "failed_down";
            beat = BeatOf(anim);
        }

        // ループのアニメに戻す（OpenTaiko の ReturnDefaultAnime）
        private void ReturnDefault(bool resetCounter)
        {
            string anim;
            if (balloon) anim = "balloon_breaking";
            else if (failed) anim = "failed_loop";
            else if (goGo) anim = "gogo";
            else if (missing) anim = missStreak >= MissDownCount ? "failed_loop" : "miss_loop";
            else if (cleared || maxed) anim = "clear";
            else anim = "normal";

            // そのアニメが無いスキン（まだ焼けていないときも）は、ふつうのアニメで代わりにする
            if (stream != null && !stream.Has(anim)) anim = "normal";
            if (anim != anime || oneShot) Change(anim, resetCounter, false);
        }

        private float BeatOf(string anim)
        {
            CharaConfig? c = config;
            if (c == null) return 4f;
            return anim switch
            {
                "normal" => c.NormalMotionBeat,
                "10combo" => c.Combo10MotionBeat,
                "10combomax" => c.Combo10MaxMotionBeat,
                "gogostart" => c.GoGoStartMotionBeat,
                "gogo" => c.GoGoMotionBeat,
                "clearin" => c.ClearInMotionBeat,
                "clear" => c.ClearMotionBeat,
                "soulin" => c.SoulInMotionBeat,
                "combocut" => c.ComboCutMotionBeat,
                "miss_loop" => c.MissLoopMotionBeat,
                "failed_loop" => c.FailedLoopMotionBeat,
                "balloon_broke" => c.BalloonBrokeMotionBeat,
                "balloon_miss" => c.BalloonMissMotionBeat,
                _ => 4f,
            };
        }

        // ===== 進める・描く =====

        /// <summary>bpm は今の BPM</summary>
        public void Update(float dt, double bpm)
        {
            if (stream == null) return;

            currentBpm = Math.Abs(bpm);
            if (anime == "balloon_breaking")
            {
                // 叩いてから 0.2秒で最後のコマまで進めて、そこで止まる（次に叩いたら OnBalloonHit で 0 から）
                counter = Math.Min(1.0, counter + dt / BalloonBreakSeconds);
                if (!oneShot) ReturnDefault(false);
                return;
            }

            if (timeBased)
            {
                // 拍数の設定が無いアニメは BPM と関係なく、元の 60fps のまま回す
                //   failed_down：175コマ → 約2.9秒
                int source = Math.Max(1, stream.SourceFrameCount(anime));
                counter += dt / (source / 60.0);
            }
            else
            {
                counter += Math.Abs(bpm) / 60.0 * dt / Math.Max(0.01f, beat);
            }

            if (counter >= 1)
            {
                if (oneShot) { oneShot = false; counter = 0; ReturnDefault(true); return; }
                counter = double.IsFinite(counter) ? counter % 1 : 0;
            }

            // ループのアニメは、状態が変わったらすぐ切りかえる（カウンターはそのまま）
            if (!oneShot) ReturnDefault(false);
        }

        /// <summary>ふつうの位置のどんちゃん（背景の上・レーンの下）</summary>
        public void DrawNormal()
        {
            if (!IsBalloonAnim) DrawAt(false);
        }

        /// <summary>風船のときのどんちゃん（音符の上）</summary>
        public void DrawBalloon()
        {
            if (IsBalloonAnim) DrawAt(true);
        }

        private bool IsBalloonAnim => CharaBaker.IsBalloonAnim(anime);

        private void DrawAt(bool balloonPlace)
        {
            if (stream == null || config == null || SkinManager.SystemSkin) return;
            int count = stream.FrameCount(anime);
            if (count <= 0) return;
            bool breaking = anime == "balloon_breaking";
            double seconds = breaking ? BalloonBreakSeconds : timeBased ? count / 60.0
                : 60.0 * Math.Max(0.01f, beat) / currentBpm;
            var frame = CharaFrames.At(count, seconds, counter, hold: breaking, fps: fps);

            float x = balloonPlace ? config.EnsoGameBalloonX[0] : config.EnsoGameX[0];
            float y = balloonPlace ? config.EnsoGameBalloonY[0] : config.EnsoGameY[0];
            if (Second && !balloonPlace)
            {
                // 2P の場所が書いていない（1P とほぼ同じ）スキンは、下の背景の同じ位置へ
                x = config.EnsoGameX[1];
                y = config.EnsoGameY[1] > config.EnsoGameY[0] + 270f ? config.EnsoGameY[1] : config.EnsoGameY[0] + 804f;
            }
            float scale = balloonPlace ? config.EnsoGameBalloonScale : config.EnsoGameNormalScale;
            // A-Style は風船の絵を右へ動かしている（PlayScene.DrawBalloonAnime）。キャラの口もそこへ合わせる
            //   ほかのキャラ：右 82・下 10（12/20 鬼の面のスクショで測った）
            //   どんちゃん・かつちゃん：右 18・下 14。口は絵の (476,402)＝画面の (665,374)、風船の付け根の真ん中は (683,388)
            //   （12/22 たけらい「風船の時のどんちゃんの座標がおかしい」。前は全員 82 で、風船が顔の左はしに付いていた）
            if (balloonPlace && SkinManager.StyleName == "A-Style")
            {
                (float dx, float dy) = donChan ? (18f, 14f) : (82f, 10f);
                x += dx;
                y += dy;
            }
            stream.Draw(anime, frame, x, y, scale, Color.White);
        }
    }
}
