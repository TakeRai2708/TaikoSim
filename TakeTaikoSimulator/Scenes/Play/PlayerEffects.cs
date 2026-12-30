using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Charts;

namespace TakeTaikoSimulator.Scenes
{
    // 演奏画面の演出(光る・ミニ太鼓・コンボ数・ゴーゴー)をまとめた係
    // 動きは OpenTaiko が基本。ただし同じスキン(A-Style)を使っている TaikoNauts の動画を 1/60秒ずつ測って、
    // 見た目が違うところ(光の強さ・顔のマーク・コンボの数字の大きさ)は TaikoNauts に合わせている
    // 位置は OpenTaiko の初期スキン(1280×720)の値を 1.5倍したもの(TaikoNauts の動画で測って直したところもある)
    //
    // 使い方(PlayScene から)
    //   ・毎フレーム Update(dt) と SetGoGo(ゴーゴー中か)
    //   ・叩いたら OnDrumHit、音符を良・可で叩けたら OnNoteHit、コンボが変わったら SetCombo
    //   ・描く順番：レーン → 顔 → 音符 → 左パネル → 判定花火 → ミニ太鼓 → 飛ぶ音符 → ポップアップ
    public class PlayEffects
    {
        // ===== 画像(スキンの Image/04.EnsoGame/) =====
        private const string Dir = "Image/04.EnsoGame/";
        private const string LaneRedImage = Dir + "Lane/Red.png";          // ドンを叩いたとき
        private const string LaneBlueImage = Dir + "Lane/Blue.png";        // カッを叩いたとき
        private const string LaneYellowImage = Dir + "Lane/Yellow.png";    // 音符を良・可で叩けたとき
        private const string LaneGoGoImage = Dir + "Lane/GoGo.png";        // ゴーゴー中のレーン
        private const string HitExplosionImage = Dir + "Effects/Hit_Explosion.png";       // 光の輪(横にコマ、縦に 良・可・大良・大可)
        private const string HitExplosionBigImage = Dir + "Effects/Hit_Explosion_Big.png"; // 大音符の光の線(縦に 良・可)
        private const string HitFaceImage = Dir + "Effects/Hit_Effects.png";             // 判定枠の中の顔(横に 良・可・大良・大可)
        private const string GoGoSplashImage = Dir + "Effects/GoGoSplash.png";            // ゴーゴー開始の火花(横10×縦3コマ)
        private const string GoGoFireImage = Dir + "Lane/GoGoSoul.png";                   // ゴーゴー中の判定枠の炎(横に8コマ。1コマ 480×600)
        private const string MiniTaikoImage = Dir + "MiniTaiko/MiniTaiko.png";            // ミニ太鼓(縦に5コマ)
        private const string ComboNumberImage = Dir + "MiniTaiko/Combo_Number.png";       // コンボの数字(縦に 白・銀・金)
        private const string ComboTextImage = Dir + "MiniTaiko/Combo_MiniText.png";       // 「コンボ」
        private const string ComboSparkleImage = Dir + "MiniTaiko/Effect.png";             // コンボの数字のキラキラ(小さい星)
        private const string NoteFlushImage = Dir + "Effects/Note_Flush.png";
        private const string FireWorksImage = Dir + "Effects/FireWorks.png";

        // ===== 位置(1920×1080) =====
        private readonly float judgeX;                        // 判定枠の真ん中(TestPlayScene からもらう)
        private readonly float judgeY;

        // ===== 判定枠の顔（Hit_Effects.png は 810×195px） =====
        // 画像は横4等分ではない。各絵の透明でない領域を切り取る。
        // 画像の並び: 小・良（黄）/ 小・可（白）/ 大・良（黄）/ 大・可（白）
        // ここでの「良・可」は判定結果で、ドン・カッの違いではない。
        // CropX/Y: 切り取り範囲の左上、CropWidth/Height: 幅と高さ（元画像のpx）
        // OffsetX/Y: 判定枠中央からの補正（＋Xは右、＋Yは下、1920×1080基準）
        // Scale: 表示倍率（1f=切り取ったままの大きさ、0.9f=90％）
        // 小・良（黄色）
        private const float FaceSmallGoodCropX = 32f, FaceSmallGoodCropY = 30f;
        private const float FaceSmallGoodCropWidth = 137f, FaceSmallGoodCropHeight = 137f;
        private const float FaceSmallGoodOffsetX = 0f, FaceSmallGoodOffsetY = 0f, FaceSmallGoodScale = 1f;
        // 小・可（白色）
        private const float FaceSmallOkCropX = 227f, FaceSmallOkCropY = 30f;
        private const float FaceSmallOkCropWidth = 137f, FaceSmallOkCropHeight = 137f;
        private const float FaceSmallOkOffsetX = 0f, FaceSmallOkOffsetY = 0f, FaceSmallOkScale = 1f;
        // 大・良（黄色）
        private const float FaceBigGoodCropX = 396f, FaceBigGoodCropY = 3f;
        private const float FaceBigGoodCropWidth = 188f, FaceBigGoodCropHeight = 188f;
        private const float FaceBigGoodOffsetX = 0f, FaceBigGoodOffsetY = 0f, FaceBigGoodScale = 1f;
        // 大・可（白色）
        private const float FaceBigOkCropX = 593f, FaceBigOkCropY = 5f;
        private const float FaceBigOkCropWidth = 184f, FaceBigOkCropHeight = 184f;
        private const float FaceBigOkOffsetX = 0f, FaceBigOkOffsetY = 0f, FaceBigOkScale = 1f;

        private const float LaneX = 494, LaneY = 276;         // PlayScene のレーン背景と左上をそろえる
        private const float MiniTaikoX = 310, MiniTaikoY = 308; // 比較動画のミニ太鼓の左上

        // 2・3けたは調整済み。4けたは横だけ0.8倍、縦は元の高さで下端410px。
        private const float ComboX = 400;
        private const float ComboBaseBottomY = 410;
        private static readonly float[] ComboPadding = { 52, 52, 40 };   // 2けたは 12/25 の TaikøNauts の録画で、数字の中心が x 374・426（前は 51）
        private static readonly float[] ComboScale = { 1f, 1f, 0.8f };
        private const float ComboTextX = 405, ComboTextY = 449;   // 12/25 の録画と重ねて 1px 下へ
        private const int MinShownCombo = 10;                 // これ以上で出す(OpenTaiko の初期値)
        // コンボの数字のキラキラ(OpenTaiko の showComboEffect と同じ。TaikøNauts の動画でも50コンボの銀の数字から光っていた)
        //   0〜35 の36段(1段16ms)で1周。まんなか(0〜12段)→ 右(8〜22段)→ 左(17〜31段)の順に、少しずつ上がりながら光る
        private const int ComboSparkleFrom = 50;
        private const float ComboSparkleStep = 0.016f;
        private const int ComboSparkleSteps = 36;
        //   銀・金に分かれて見えるのは数字の方(Combo_Number.png の2段目・3段目。100コンボで金)。
        //   **星は銀の数字でも金の数字でも白のまま**(11/5 の六段の動画の 99→100→103 コンボで確かめた)。
        //   A-Style の Effect.png は「真ん中が白・十字の腕が黄色」の 30×30 で、そのまま加算すると金の数字の上で金色に見えていた
        //   → 色だけ白にした星(透明度はそのまま。うすい光もうすいまま)を加算する。
        //   ふちの暗いところがある星(シンプル。明るい銀の数字でも見えるように灰色のふち付き)は、ふつうの重ね方でそのまま描く
        //   (10/27 に「白くして色をかけた」ときはボヤけた。今回は加算のまま色だけ変えるので、うすい光は白くならない)

        // ゴーゴー開始の火花の位置(下の真ん中)と傾き。OpenTaiko の Game_Effect_GoGoSplash_X/Y
        private static readonly float[] SplashX = { 180, 450, 780, 1140, 1470, 1740 };
        private static readonly float[] SplashY = { 1110, 1095, 1080, 1080, 1095, 1110 };
        private static readonly float[] SplashAngle = { -16f, -8f, 0f, 0f, 8f, 16f }; // 度(OpenTaiko は ±0.279, ±0.140 ラジアン)

        // ===== 時間(OpenTaiko と同じ) =====
        // レーンの光：元の16%から13%に少し暗くする。時間は変更しない
        // ※ 13%はスクショ確認用の仮調整値。実機で比べて最終調整する
        private const float LaneFlashSeconds = 0.150f;
        private const float LaneFlashHoldSeconds = 0.080f;
        private const float LaneFlashStrength = 0.15f;   // 11/25：TaikøNauts のレーンの光は 0.13 のときより約15%明るかった
        // ゴーゴーのレーン：TaikoNauts の動画で測った値(加算合成で約50%の強さ)
        private const float GoGoLaneStrength = 0.5f;
        // 判定枠の中の顔：TaikoNauts の動画で測った値(150ms そのまま → 300ms で消える)
        private const float FaceSeconds = 0.300f;
        private const float FaceHoldSeconds = 0.150f;
        private const float ExplosionFrameSeconds = 0.025f; // 光の輪1コマ(25ms)
        // 大音符：TaikøNauts の動画(60fps)で測った値
        //   点々の輪は小さい音符よりゆっくり(1コマ40ms × 5コマ ＝ 約0.2秒)
        //   光の線は、点々の輪が終わるころ(叩いて0.17秒後)から出て、0.16秒かけて外に広がりながら消える
        // 11/25 R-Style で「123〜恋がはじまる〜」の大ドンを TaikøNauts と並べて1/60秒ずつ測り直した：
        //   ・点々の輪が明るいのが TaikøNauts は約0.05秒長い → 1コマ 40 → 48ms
        //   ・細い光の線は叩いて約0.03秒後から出ていて、0.33秒ごろまで残る(前は 0.17秒から 0.16秒だけで、うすかった)
        private const float BigExplosionFrameSeconds = 0.048f;
        private const float BigRaysStart = 0.03f, BigRaysSeconds = 0.30f;
        private const float BigRaysScaleFrom = 0.85f, BigRaysScaleTo = 1.10f;
        // 光の線の濃さ：TaikøNauts は細く薄く見えたので、最大60%。だんだん濃くなって(前半)、だんだん消える(後半)
        private const float BigRaysMaxAlpha = 0.60f;
        private const float HitRingStrength = 0.80f; // 加算時に背景色の余地を残す
        // ミニ太鼓が光る時間（叩いてからの秒 → 濃さ）。11/26 TaikøNauts の録画（30fps）を1コマずつ見た：
        //   3コマ（0.1秒）まっ白 → 4コマ目 約0.5 → 5コマ目 約0.15 → 6コマ目で消える。コマとコマの間は直線でつないだ（30fps なので細かい形は推測）
        //   前は OpenTaiko と同じ「20ms × 8段（不透明度 = 段 × 73）」で、0.1秒から 0.06秒で消えていた（4・5コマ目が少し暗かった）
        //   12/23 本家（アーケード）の 60fps の録画で測り直した：6コマ（〜0.083秒）そのまま → 0.75・0.5・0.25 とまっすぐ薄くなって、0.15秒で消える。ドンもカッも同じ
        private static readonly (float Time, float Alpha)[] MiniTaikoCurve = { (0f, 1f), (0.083f, 1f), (0.150f, 0f) };
        private const float MiniTaikoSeconds = 0.150f;
        private const float ComboBumpStep = 0.012f;     // コンボの数字が伸び縮みする1段(12ms)
        private const float GoGoStepSeconds = 0.018f;   // ゴーゴーが始まってからの動き1段(18ms × 18段)
        // ゴーゴーの炎(TaikøNauts の「愛をこめて花束を」の動画を測った値)
        //   ・炎の玉の中心(1コマの中の 243,297)を判定枠の中心に合わせて、0.9倍で描く(玉の半径が約83px)
        //   ・加算合成(レーンの上で明るいオレンジになる。動画の色と合った)
        //   ・TaikøNauts はレーンの外(魂ゲージの上)を切っていたが、本家と同じく切らずに描く
        //   ・始まったときは大きく出て、小さくなる(OpenTaiko の倍率 × 18段)
        //   ・コマを進める速さは動画では測れなかったので、OpenTaiko と同じ 50ms
        private const float FireScale = 0.9f;
        private const float FireCenterX = 243f / 480f, FireCenterY = 297f / 600f; // 1コマの中の、炎の玉の中心(割合)
        private const float FireFrameSeconds = 0.05f;
        private static readonly float[] FirePop = { 0.8f, 1.2f, 1.7f, 2.5f, 2.3f, 2.2f, 2.0f, 1.8f, 1.7f, 1.6f, 1.6f, 1.5f, 1.5f, 1.4f, 1.3f, 1.2f, 1.1f, 1.0f };
        private const int GoGoSteps = 18;
        private const float SplashFrameSeconds = 0.018f; // 火花1コマ(18ms × 30コマ)
        private const int SplashColumns = 10, SplashRows = 3;

        // コンボが増えたときに数字を縦に伸ばす量(OpenTaiko の ComboScale)
        private static readonly float[] ComboBump = { 0.000f, 0.042f, 0.120f, 0.160f, 0.180f, 0.120f, 0.110f, 0.095f, 0.086f, 0.044f, 0.032f, 0.011f, 0.000f };

        // ===== 状態 =====
        private float redFlash = -1f, blueFlash = -1f, yellowFlash = -1f; // 光ってからの時間(-1 なら光っていない)

        // 最新の輪と、残っている大音符の光線
        private struct Explosion
        {
            public float Time;  // 出てからの時間
            public bool Good;   // 良なら true、可なら false
            public bool Big;    // 大音符か
            public bool RaysOnly;
        }
        private readonly List<Explosion> explosions = new();

        // 判定枠の中の顔(最後に良・可で叩いたもの)
        private float faceTime = -1f; // 出てからの時間(-1 なら出ていない)
        private int faceFrame = 0;    // 0:小・良 1:小・可 2:大・良 3:大・可

        // ミニ太鼓の明るさ(左縁・左面・右面・右縁。DrumPart と同じ並び)
        private readonly float[] drumLight = new float[4];

        private int combo = 0;
        private float comboBumpTime = 99f;
        private int scrollCombo;
        private float scrollAge;
        // 12/20 たけらいの TaikøNauts の録画（2026-12-20 16-23-31、60fps）を1コマずつ数えた：出てから消えるまで 106コマ
        private const float ScrollDuration = 106f / 60f;
        public int VisibleMilestone => scrollCombo;
        private float comboSparkleTime = 0f;

        private bool goGo = false;
        private float goGoTime = 0f;    // ゴーゴーが始まってからの時間
        private float splashTime = -1f; // 火花が出てからの時間(-1 なら出ていない)

        // 魂に飛んでいく音符と、着いたときの演出：TaikøNauts の動画(60fps)で測った値
        //   (2回目の比べ：全体が1〜2コマ早かったので、少しずつ長くした)
        //   飛ぶ時間：叩いてから約0.5秒で魂に着く
        //   花びらの輪：着いた瞬間に白で出て、黄色(0.075秒)→オレンジ→赤(0.22秒)と色が変わりながら外に広がる。
        //               0.22秒から薄くなって、0.33秒で消える
        //   音符：白い光(Note_Flush)が0.17秒かけて重なって真っ白になり、そのあと0.15秒で消える
        private const float FlightSeconds = 0.50f;
        // 飛ぶ道：円の弧の上を、同じ速さで回る（12/30 たけらい「ノーツが飛んでいく軌道が微妙に違うわ」）
        //   録画 2026-12-30 01-03-13.mkv（60fps）の 11個・169点を測ると、中心 (1271.4, 686.3)・半径 719・1コマ 3.89度・30コマで、ずれは最大 1.6px。
        //   前は「まっすぐ＋sin の山」で、途中で最大 75px ずれていた（右へ早く進みすぎ・山が低い）
        //   下の数字は、音符の絵(195×195)の真ん中を置く場所（絵の丸の中心は、真ん中から右へ 0.5・上へ 1.5px ずれている）
        private const float ArcX = 1271.4f, ArcY = 688.3f, ArcRadius = 719f, ArcFrom = 205.08f, ArcTurn = 116.70f;
        // 魂の場所・山なりの高さ（マイナスなら下へ）・着いたときの大きさ。ふだんは1人で遊ぶときの値
        //   オンラインの3〜4人では、ほかの人の段を通らないように低く飛ばす（12/22 たけらい。PlayScene.Band.cs の BandFlight）
        public const float SoulX = 1836.5f, SoulY = 243.5f;
        private float soulX = SoulX, soulY = SoulY, soulScale = 1f;
        private float? flightHeight;   // null なら円の弧（魂が判定枠より下なら、上下を逆にした弧）
        public void SetFlight(float x, float y, float? height, float scale) => (soulX, soulY, flightHeight, soulScale) = (x, y, height, scale);
        private const float ArrivalSeconds = 0.33f;
        private const float SoulRingYellowAt = 0.075f, SoulRingRedAt = 0.22f;
        private const float SoulRingFadeStart = 0.22f, SoulRingFadeEnd = 0.33f;
        private const float SoulRingRadiusFrom = 0.72f, SoulRingRadiusTo = 1.08f;
        private const float SoulFlushPeak = 0.17f, SoulFlushEnd = 0.32f;
        // 粒自体も輪と同じ比率で拡大する。半径だけ変えると外側で隙間が開く。
        private struct FlyingNote
        {
            public float Age;
            public bool Don, Big;
            public int LastTrailTick;
        }
        private readonly List<FlyingNote> flyingNotes = new(128);
        private readonly List<FlyingNote> arrivals = new(128);
        private struct Firework
        {
            public Vector2 Position;
            public float Age;
        }
        private readonly List<Firework> fireworks = new(128);
        private sealed class RollHeat
        {
            public float Level, Hold;
        }
        private readonly Dictionary<Note, RollHeat> rollHeat = new();
        public event Action? SoulArrived;

        public PlayEffects(float judgeX, float judgeY)
        {
            this.judgeX = judgeX;
            this.judgeY = judgeY;
        }

        // 最初から(クイックリスタート)
        public void Reset()
        {
            redFlash = blueFlash = yellowFlash = -1f;
            explosions.Clear();
            faceTime = -1f;
            Array.Clear(drumLight);
            combo = 0;
            comboBumpTime = 99f;
            scrollCombo = 0;
            scrollAge = 0;
            goGo = false;
            goGoTime = 0f;
            splashTime = -1f;
            flyingNotes.Clear();
            arrivals.Clear();
            fireworks.Clear();
            rollHeat.Clear();
        }

        // ===== 知らせてもらう =====

        // 叩いた(当たっても空振りでも)：ミニ太鼓と、レーンの赤・青の光
        public void OnDrumHit(DrumPart part)
        {
            drumLight[(int)part] = MiniTaikoSeconds;   // 残りの秒
            if (KeyConfig.IsDon(part)) redFlash = 0f;
            else blueFlash = 0f;
        }

        // 60打/秒制限で捨てた打：ミニ太鼓だけ光らせる（押したのに光らないと、カクついて見えるため。12/24）
        public void OnDrumLight(DrumPart part) => drumLight[(int)part] = MiniTaikoSeconds;

        // 音符を良・可で叩けた：光の輪・大音符の光の線・顔のマーク・レーンの黄色の光
        public void OnNoteHit(bool good, bool big)
        {
            // 同じ位置の輪を加算し続けない。大音符の光線だけは次の小音符の間も残す。
            if (big) explosions.Clear();
            else if (explosions.Count > 0 && !explosions[^1].Big) explosions.RemoveAt(explosions.Count - 1);
            if (explosions.Count > 0)
            {
                Explosion previous = explosions[0];
                previous.RaysOnly = true;
                explosions[0] = previous;
            }
            explosions.Add(new Explosion { Time = 0f, Good = good, Big = big });
            faceTime = 0f;
            faceFrame = (big ? 2 : 0) + (good ? 0 : 1);
            yellowFlash = 0f;
        }

        // 通常音符と連打は1打ごと、風船は割れたときに呼ぶ。色・大きさをそのまま運ぶ。
        public void StartFlyingNote(bool don, bool big, float age = 0f)
        {
            FlyingNote note = new FlyingNote { Don = don, Big = big, Age = Math.Max(0f, age), LastTrailTick = (int)(age / 0.04f) };
            if (note.Age >= FlightSeconds)
            {
                note.Age -= FlightSeconds;
                AddArrival(note);
                return;
            }
            if (flyingNotes.Count >= 128) flyingNotes.RemoveAt(0);
            flyingNotes.Add(note);
        }

        public void OnRollHit(Note note)
        {
            if (!note.IsRoll) return;
            if (!rollHeat.TryGetValue(note, out RollHeat? heat))
            {
                heat = new RollHeat();
                rollHeat.Add(note, heat);
            }
            heat.Level = Math.Min(100f, heat.Level + 10f);
            heat.Hold = heat.Level >= 100f ? 1.5f : 0.15f;
        }

        public float GetRollHeat(Note note) => rollHeat.TryGetValue(note, out RollHeat? heat) ? heat.Level / 100f : 0f;

        // コンボの数が変わった(増えたときだけ数字がぴょこっと伸びる)
        // 節目の表示用。ボイスの設定や音声ファイルの有無とは独立させる。
        public event Action<int>? ComboMilestone;

        public void SetCombo(int value, bool carryOver = false)
        {
            bool increased = value > combo;
            if (increased) comboBumpTime = 0f;
            combo = value;
            if (!carryOver && increased && (value == 50 || (value >= 100 && value % 100 == 0)))
            {
                scrollCombo = value;
                scrollAge = 0;
                ComboMilestone?.Invoke(value);
            }
        }

        // ゴーゴー中か(毎フレーム)。始まった瞬間に火花を出す
        public void SetGoGo(bool active)
        {
            if (active && !goGo)
            {
                goGoTime = 0f;
                splashTime = 0f;
            }
            goGo = active;
        }

        // ===== 毎フレーム =====

        public void Update(float dt)
        {
            UpdateFlyingNotes(dt);
            foreach (RollHeat heat in rollHeat.Values)
            {
                float decay = Math.Max(0f, dt - Math.Max(0f, heat.Hold));
                heat.Hold = Math.Max(0f, heat.Hold - dt);
                heat.Level = Math.Max(0f, heat.Level - decay * 100f);
            }
            if (redFlash >= 0f) redFlash = Advance(redFlash, dt, LaneFlashSeconds);
            if (blueFlash >= 0f) blueFlash = Advance(blueFlash, dt, LaneFlashSeconds);
            if (yellowFlash >= 0f) yellowFlash = Advance(yellowFlash, dt, LaneFlashSeconds);

            for (int i = explosions.Count - 1; i >= 0; i--)
            {
                Explosion e = explosions[i];
                e.Time += dt;
                float life = e.Big
                    ? Math.Max(ExplosionFrameCount() * BigExplosionFrameSeconds, BigRaysStart + BigRaysSeconds)
                    : ExplosionFrameCount() * ExplosionFrameSeconds;
                if (e.Time >= life) explosions.RemoveAt(i);
                else explosions[i] = e;
            }

            if (faceTime >= 0f) faceTime = Advance(faceTime, dt, FaceSeconds);

            for (int i = 0; i < drumLight.Length; i++)
            {
                if (drumLight[i] > 0f) drumLight[i] = Math.Max(0f, drumLight[i] - dt);
            }

            comboBumpTime += dt;
            if (scrollCombo != 0 && (scrollAge += dt) >= ScrollDuration) scrollCombo = 0;
            comboSparkleTime = (comboSparkleTime + dt) % (ComboSparkleStep * ComboSparkleSteps);
            if (goGo) goGoTime += dt;

            if (splashTime >= 0f)
            {
                splashTime += dt;
                if (splashTime >= SplashColumns * SplashRows * SplashFrameSeconds) splashTime = -1f;
            }
        }

        private void UpdateFlyingNotes(float dt)
        {
            for (int i = fireworks.Count - 1; i >= 0; i--)
            {
                Firework effect = fireworks[i];
                effect.Age += dt;
                if (effect.Age >= 0.26f) fireworks.RemoveAt(i);
                else fireworks[i] = effect;
            }
            for (int i = arrivals.Count - 1; i >= 0; i--)
            {
                FlyingNote note = arrivals[i];
                note.Age += dt;
                if (note.Age >= ArrivalSeconds) arrivals.RemoveAt(i);
                else arrivals[i] = note;
            }
            for (int i = flyingNotes.Count - 1; i >= 0; i--)
            {
                FlyingNote note = flyingNotes[i];
                note.Age += dt;
                if (note.Big)
                {
                    // 大音符は軌道に花火を残す。フレーム数ではなく経過時間で発生させる。
                    int first = Math.Max(2, note.LastTrailTick + 1);
                    int last = (int)(Math.Min(note.Age, FlightSeconds) / 0.04f);
                    for (int tick = first; tick <= last; tick++)
                    {
                        float age = note.Age - tick * 0.04f;
                        if (age >= 0.26f) continue;
                        if (fireworks.Count >= 128) fireworks.RemoveAt(0);
                        fireworks.Add(new Firework { Position = FlightPosition(tick * 0.04f), Age = age });
                    }
                    note.LastTrailTick = last;
                }
                if (note.Age >= FlightSeconds)
                {
                    flyingNotes.RemoveAt(i);
                    note.Age -= FlightSeconds;
                    AddArrival(note);
                }
                else flyingNotes[i] = note;
            }
        }

        private void AddArrival(FlyingNote note)
        {
            if (note.Age >= ArrivalSeconds) return;
            // 手前と一つ前の輪まで。低FPSで複数同時に届いても新しい音符を手前に置く。
            int at = arrivals.Count;
            while (at > 0 && arrivals[at - 1].Age < note.Age) at--;
            arrivals.Insert(at, note);
            if (arrivals.Count > 2) arrivals.RemoveAt(0);
            SoulArrived?.Invoke();
        }

        private Vector2 FlightPosition(float age)
        {
            float progress = Math.Clamp(age / FlightSeconds, 0f, 1f);
            if (flightHeight is not float height)
            {
                float angle = (ArcFrom + ArcTurn * progress) * MathF.PI / 180f;
                float y = ArcY + MathF.Sin(angle) * ArcRadius;
                if (soulY > judgeY) y = judgeY + (judgeY - y) * (soulY - judgeY) / (judgeY - SoulY);
                return new Vector2(ArcX + MathF.Cos(angle) * ArcRadius, y);
            }
            return new Vector2(judgeX + (soulX - judgeX) * progress,
                judgeY + (soulY - judgeY) * progress - MathF.Sin(progress * MathF.PI) * height);
        }

        // 通常音符も連打も同じ軌道。魂の到着演出は飛翔が終わった瞬間に開始する。
        public void DrawFlyingNotes()
        {
            if (SkinManager.GetTexture(FireWorksImage) is Texture2D firework)
            {
                float size = firework.Height;
                int frames = Math.Max(1, (int)(firework.Width / size));
                Raylib.BeginBlendMode(BlendMode.Additive);
                foreach (Firework effect in fireworks)
                {
                    int frame = Math.Min(frames - 1, (int)(effect.Age / 0.02f));
                    DrawCentered(firework, new Rectangle(frame * size, 0, size, size), effect.Position, 1f, Color.White);
                }
                Raylib.EndBlendMode();
            }
            foreach (FlyingNote note in flyingNotes) DrawMovingNote(note, FlightPosition(note.Age),
                1f + (soulScale - 1f) * Math.Clamp(note.Age / FlightSeconds, 0f, 1f));
            if (arrivals.Count == 0) return;
            // 輪と中央の光をフェードしても、キャンバス自体のAを下げない。
            Rlgl.SetBlendFactorsSeparate(Rlgl.SRC_ALPHA, Rlgl.ONE_MINUS_SRC_ALPHA,
                Rlgl.ONE, Rlgl.ONE_MINUS_SRC_ALPHA, Rlgl.FUNC_ADD, Rlgl.FUNC_ADD);
            Raylib.BeginBlendMode(BlendMode.CustomSeparate);
            for (int iNote = 0; iNote < arrivals.Count; iNote++)
            {
                FlyingNote note = arrivals[iNote];
                Vector2 center = new Vector2(soulX, soulY);
                float ringProgress = Math.Clamp(note.Age / ArrivalSeconds, 0f, 1f);
                float ringAlpha = 1f - Math.Clamp((note.Age - SoulRingFadeStart)
                    / (SoulRingFadeEnd - SoulRingFadeStart), 0f, 1f);
                if (ringAlpha > 0f && SkinManager.GetSoulExplosionDot() is Texture2D dot)
                {
                    float scale = (SoulRingRadiusFrom + (SoulRingRadiusTo - SoulRingRadiusFrom) * ringProgress) * soulScale;
                    float radius = SkinManager.SoulExplosionRadius * scale;
                    float rotation = (-27f + 82f * ringProgress) * MathF.PI / 180f;
                    // 色：白 → 黄色(青を減らす) → 赤(緑を減らす)
                    float blue = 1f - Math.Clamp(note.Age / SoulRingYellowAt, 0f, 1f);
                    float green = 1f - Math.Clamp((note.Age - SoulRingYellowAt) / (SoulRingRedAt - SoulRingYellowAt), 0f, 1f);
                    Color tint = new Color(255, (int)(255f * green), (int)(255f * blue), (int)(255f * ringAlpha));
                    Rectangle source = new Rectangle(0, 0, dot.Width, dot.Height);
                    for (int i = 0; i < SkinManager.SoulExplosionDotCount; i++)
                    {
                        float angle = -MathF.PI / 2f + rotation + MathF.Tau * i / SkinManager.SoulExplosionDotCount;
                        Vector2 position = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
                        DrawCentered(dot, source, position, scale, tint);
                    }
                }
                // 前の音符の白い光が次の音符に透けて重ならないようにする。
                if (iNote != arrivals.Count - 1) continue;
                // 音符は真っ白になるまで描く(そのあとは白い光だけが消えていく)
                if (note.Age < SoulFlushPeak) DrawMovingNote(note, center, soulScale);
                if (SkinManager.GetTexture(NoteFlushImage) is Texture2D flush)
                {
                    float size = flush.Height;
                    float alpha = note.Age < SoulFlushPeak
                        ? note.Age / SoulFlushPeak
                        : 1f - (note.Age - SoulFlushPeak) / (SoulFlushEnd - SoulFlushPeak);
                    DrawCentered(flush, new Rectangle(note.Big ? size : 0, 0, size, size), center, soulScale,
                        Raylib.ColorAlpha(Color.White, Math.Clamp(alpha, 0f, 1f)));
                }
            }
            Raylib.EndBlendMode();
        }

        private static void DrawMovingNote(FlyingNote note, Vector2 center, float scale)
        {
            string file = (note.Big ? note.Don ? "2.png" : "3.png" : note.Don ? "0.png" : "1.png");
            Texture2D? image = SkinManager.GetTexture(Dir + "Notes/Normal/1/" + file)
                ?? SkinManager.GetTexture(Dir + "Notes/Normal/0/" + file);
            if (image is Texture2D texture)
                DrawCentered(texture, new Rectangle(0, 0, texture.Width, texture.Height), center, scale, Color.White);
            else SmoothShapes.Circle(center, (note.Big ? 72 : 48) * scale, note.Don ? Color.Red : Color.SkyBlue);
        }

        private static void DrawCentered(Texture2D texture, Rectangle source, Vector2 center, float scale, Color tint,
            float rotation = 0f)
        {
            float w = source.Width * scale, h = source.Height * scale;
            Raylib.DrawTexturePro(texture, source, new Rectangle(center.X, center.Y, w, h),
                new Vector2(w / 2f, h / 2f), rotation, tint);
        }

        // 時間を進めて、終わったら -1
        private static float Advance(float time, float dt, float length)
        {
            time += dt;
            return time >= length ? -1f : time;
        }

        // ===== 描く =====

        // ゴーゴーの炎だけを、魂ゲージより先に描く（ゲージの下になる）
        //   11/6 たけらい：ゲーセンの太鼓では、判定枠の炎は魂ゲージの下だった（ゲージが炎にかぶさる）
        public void DrawFireLayer()
        {
            Raylib.BeginBlendMode(BlendMode.Additive);
            DrawGoGoFire();
            Raylib.EndBlendMode();
        }

        // レーンの上(判定枠より下)：ゴーゴーのレーン・レーンの光
        // ※ 判定枠より先に描くので、光っていても判定枠は見える
        public void DrawLaneLayer()
        {
            // 光は重ねると明るくなる(加算合成)。TaikoNauts の見え方もこれと同じだった
            Raylib.BeginBlendMode(BlendMode.Additive);
            DrawGoGoLane();   // 炎は DrawFireLayer で、魂ゲージより先に描く
            DrawLaneFlash(LaneRedImage, redFlash);
            DrawLaneFlash(LaneBlueImage, blueFlash);
            DrawLaneFlash(LaneYellowImage, yellowFlash);
            Raylib.EndBlendMode();
        }

        // 判定枠の顔だけを音符より先に描く。
        public void DrawBehindNotes() => DrawFace();

        // 音符と左パネルを描いた後で、花火全体を一度だけ描く。境界で切らない。
        public void DrawHitEffects()
        {
            Raylib.BeginBlendMode(BlendMode.Additive);
            for (int i = 0; i < explosions.Count; i++)
            {
                DrawExplosion(explosions[i]);
            }
            Raylib.EndBlendMode();
        }

        // 巻物の見え方（出てからの秒 → 絵の段・巻物の濃さ・数字と文字の濃さ）
        //   12/20 たけらいの TaikøNauts の録画（60fps）を1コマずつ数えた。出たときを0コマ目、全部で106コマ：
        //     0〜1コマ   閉じた巻物が透明から現れる（2コマ）
        //     2コマ〜    一気に開く（「開きかけ」の段は録画では見えなかったので使わない）
        //     6〜11コマ  数字と「コンボ!」が現れる
        //     終わりの15〜11コマ前  数字と文字が消える。そのあと空の巻物
        //     終わりの4コマ前〜     閉じた巻物になり、透明になって消える
        //   段：0 = 閉じた巻物、2 = 開いた巻物（Combo_Base.png の縦3段のうち）
        public static (int Row, float PaperAlpha, float TextAlpha) MilestoneLook(float age)
        {
            float frame = age * 60f, left = (ScrollDuration - age) * 60f;
            if (frame < 0 || left <= 0) return (0, 0f, 0f);
            bool closed = frame < 2f || left <= 4f;
            float paper = Math.Clamp(MathF.Min((frame + 1f) / 2f, left / 4f), 0f, 1f);
            float text = Math.Clamp(MathF.Min((frame - 5f) / 6f, (left - 11f) / 4f), 0f, 1f);
            return (closed ? 0 : 2, paper, closed ? 0f : text);
        }

        // 左のパネルの上：ミニ太鼓とコンボ数
        // 50、以降100ごとの巻物。スキンの左列が1P、縦に閉・開き途中・開の3段。
        public void DrawMilestone()
        {
            if (scrollCombo == 0) return;
            const string path = "Image/04.EnsoGame/Popup/Combo_";
            var (row, paperAlpha, alpha) = MilestoneLook(scrollAge);
            Color tint = new Color(255, 255, 255, (int)(alpha * 255));
            if (SkinManager.GetTexture(path + "Base.png") is not Texture2D paper ||
                SkinManager.GetTexture(path + "Number.png") is not Texture2D digits ||
                SkinManager.GetTexture(path + "Text.png") is not Texture2D label)
            {
                if (alpha <= 0) return;
                string text = $"{scrollCombo} コンボ!";
                float x = 670 - FontManager.Measure(text, 52).X / 2;
                Raylib.DrawRectangle((int)x - 12, 78, (int)((670 - x) * 2) + 24, 80, new Color(30, 23, 20, (int)(alpha * 220)));
                FontManager.Draw(text, x, 88, 52, tint);
                return;
            }
            float h = paper.Height / 3f;
            Raylib.DrawTexturePro(paper, new Rectangle(0, row * h, paper.Width / 2f, h),
                new Rectangle(432, 13, 540, 230), Vector2.Zero, 0, Raylib.ColorAlpha(Color.White, paperAlpha));
            if (alpha <= 0) return;

            // 数字の中心は固定。4桁以上は横幅だけ縮め、右の文字と重ねない。
            Span<char> buffer = stackalloc char[10];
            if (!scrollCombo.TryFormat(buffer, out int count)) return;
            float step = MathF.Min(65f, 198f / count);
            float width = MathF.Min(76f, step + 10f);
            float cell = digits.Width / 10f;
            for (int i = 0; i < count; i++)
            {
                float x = 618 + (i - (count - 1) * 0.5f) * step;
                Raylib.DrawTexturePro(digits, new Rectangle((buffer[i] - '0') * cell, 0, cell, digits.Height / 2f),
                    new Rectangle(MathF.Round(x - width / 2), 75, width, 90), Vector2.Zero, 0, tint);
            }
            Raylib.DrawTexturePro(label, new Rectangle(0, 0, label.Width, label.Height),
                new Rectangle(720, 124, 117, 46), Vector2.Zero, 0, tint);
        }

        public void DrawPanel()
        {
            DrawMiniTaiko();
            DrawCombo();
        }

        // 一番上：ゴーゴー開始の火花
        public void DrawFront()
        {
            DrawGoGoSplash();
        }

        // ----- レーンの光(80ms そのまま、150ms で消える。加算合成で薄く) -----
        private void DrawLaneFlash(string image, float time)
        {
            if (time < 0f || SkinManager.GetTexture(image) is not Texture2D texture) return;

            float fade = time <= LaneFlashHoldSeconds ? 1f
                : 1f - (time - LaneFlashHoldSeconds) / (LaneFlashSeconds - LaneFlashHoldSeconds);
            float strength = LaneFlashStrength * Math.Clamp(fade, 0f, 1f);
            Raylib.DrawTexture(texture, (int)LaneX, (int)LaneY, Raylib.ColorAlpha(Color.White, strength));
        }

        // ----- 判定枠の中の顔（良・可 × 小・大の4種類を個別に切り抜く） -----
        private void DrawFace()
        {
            if (faceTime < 0f || SkinManager.GetTexture(HitFaceImage) is not Texture2D texture) return;

            float fade = faceTime <= FaceHoldSeconds ? 1f
                : 1f - (faceTime - FaceHoldSeconds) / (FaceSeconds - FaceHoldSeconds);

            // 4種類の画像は横幅も高さも違うため、それぞれ専用の切り取り範囲を使う
            Rectangle source;
            float offsetX, offsetY, scale;
            switch (faceFrame)
            {
                case 0: // 小・良（黄色）
                    source = new Rectangle(FaceSmallGoodCropX, FaceSmallGoodCropY, FaceSmallGoodCropWidth, FaceSmallGoodCropHeight);
                    offsetX = FaceSmallGoodOffsetX;
                    offsetY = FaceSmallGoodOffsetY;
                    scale = FaceSmallGoodScale;
                    break;
                case 1: // 小・可（白色）
                    source = new Rectangle(FaceSmallOkCropX, FaceSmallOkCropY, FaceSmallOkCropWidth, FaceSmallOkCropHeight);
                    offsetX = FaceSmallOkOffsetX;
                    offsetY = FaceSmallOkOffsetY;
                    scale = FaceSmallOkScale;
                    break;
                case 2: // 大・良（黄色）
                    source = new Rectangle(FaceBigGoodCropX, FaceBigGoodCropY, FaceBigGoodCropWidth, FaceBigGoodCropHeight);
                    offsetX = FaceBigGoodOffsetX;
                    offsetY = FaceBigGoodOffsetY;
                    scale = FaceBigGoodScale;
                    break;
                case 3: // 大・可（白色）
                    source = new Rectangle(FaceBigOkCropX, FaceBigOkCropY, FaceBigOkCropWidth, FaceBigOkCropHeight);
                    offsetX = FaceBigOkOffsetX;
                    offsetY = FaceBigOkOffsetY;
                    scale = FaceBigOkScale;
                    break;
                default:
                    return;
            }

            // 切り取り幅・高さと表示倍率は正の数を指定する
            if (source.Width <= 0f || source.Height <= 0f || scale <= 0f) return;

            // 切り取った顔の絵そのものを判定枠の中央に置き、種類ごとの補正を足す
            float drawWidth = source.Width * scale;
            float drawHeight = source.Height * scale;
            Rectangle dest = new Rectangle(
                judgeX - drawWidth / 2f + offsetX,
                judgeY - drawHeight / 2f + offsetY,
                drawWidth, drawHeight);
            Raylib.DrawTexturePro(texture, source, dest, Vector2.Zero, 0f,
                Raylib.ColorAlpha(Color.White, Math.Clamp(fade, 0f, 1f)));
        }

        // ----- 光の輪 -----
        private int ExplosionFrameCount()
        {
            // 横のコマ数 = 横幅 ÷ 1コマの大きさ(1コマは正方形。縦に4段)
            if (SkinManager.GetTexture(HitExplosionImage) is not Texture2D texture) return 0;
            float size = texture.Height / 4f;
            return Math.Max(1, (int)(texture.Width / size));
        }

        private void DrawExplosion(Explosion e)
        {
            // 光の輪(縦に 良・可・大良・大可)
            if (!e.RaysOnly && SkinManager.GetTexture(HitExplosionImage) is Texture2D texture)
            {
                int frames = ExplosionFrameCount();
                int frame = (int)(e.Time / (e.Big ? BigExplosionFrameSeconds : ExplosionFrameSeconds));
                if (frame < frames)
                {
                    float size = texture.Height / 4f;
                    int row = (e.Big ? 2 : 0) + (e.Good ? 0 : 1);
                    Rectangle source = new Rectangle(frame * size, row * size, size, size);
                    Rectangle dest = new Rectangle(judgeX - size / 2f, judgeY - size / 2f, size, size);
                    Raylib.DrawTexturePro(texture, source, dest, Vector2.Zero, 0f, Raylib.ColorAlpha(Color.White, HitRingStrength));
                }
            }

            // 大音符の光の線(縦に 良・可)。点々の輪が終わるころから、広がりながら消える
            if (e.Big && SkinManager.GetTexture(HitExplosionBigImage) is Texture2D big)
            {
                float t = (e.Time - BigRaysStart) / BigRaysSeconds; // 0 → 1
                if (t >= 0f && t < 1f)
                {
                    float scale = BigRaysScaleFrom + (BigRaysScaleTo - BigRaysScaleFrom) * t;
                    float alpha = BigRaysMaxAlpha * (t < 0.5f ? t / 0.5f : (1f - t) / 0.5f);
                    float frameHeight = big.Height / 2f;
                    Rectangle source = new Rectangle(0, e.Good ? 0 : frameHeight, big.Width, frameHeight);
                    float w = big.Width * scale, h = frameHeight * scale;
                    Rectangle dest = new Rectangle(judgeX - w / 2f, judgeY - h / 2f, w, h);
                    Raylib.DrawTexturePro(big, source, dest, Vector2.Zero, 0f,
                        Raylib.ColorAlpha(Color.White, Math.Clamp(alpha, 0f, 1f)));
                }
            }
        }

        // ----- ミニ太鼓(縦に5コマ：太鼓・右面・左面・右縁・左縁) -----
        private static readonly int[] MiniTaikoKaTop = { (int)DrumPart.RightDon, (int)DrumPart.LeftDon, (int)DrumPart.RightKa, (int)DrumPart.LeftKa };   // カッが上（12/25 の録画で、4つ同時に光った13コマを24とおりの順と比べて、いちばん合った順）
        private static readonly int[] MiniTaikoDonTop = { (int)DrumPart.LeftKa, (int)DrumPart.RightKa, (int)DrumPart.LeftDon, (int)DrumPart.RightDon };
        private void DrawMiniTaiko()
        {
            if (SkinManager.GetTexture(MiniTaikoImage) is not Texture2D texture) return;

            float frameHeight = texture.Height / 5f;
            DrawMiniTaikoFrame(texture, 0, frameHeight, 1f); // 太鼓

            // DrumPart(左縁・左面・右面・右縁) → コマの番号
            int[] frameOf = { 4, 2, 1, 3 };
            // 左右で同じ順に描く（どちらを上にするかは設定。初めはカッが上）。前は 左縁・左面・右面・右縁 の順だったので、4つ同時に叩くと、
            //   左は面が上・右は縁が上になって、左右で見た目がちがった（12/23 たけらい「4つ同時に押した時を見て」）
            foreach (int part in ConfigManager.Game.MiniTaikoKaOnTop ? MiniTaikoKaTop : MiniTaikoDonTop)
            {
                float alpha = MiniTaikoLight(part);
                if (alpha <= 0f) continue;
                // 自分の側はそのまま。まん中をこえたにじみは、反対側の同じ所（面どうし・縁どうし）が光っている分だけ引っこめる
                bool right = part is (int)DrumPart.RightDon or (int)DrumPart.RightKa;
                DrawMiniTaikoHalf(texture, frameOf[part], frameHeight, right, alpha);
                DrawMiniTaikoHalf(texture, frameOf[part], frameHeight, !right, alpha - MiniTaikoLight(3 - part));
            }
        }

        // いまの光の濃さ（光っていなければ 0）。DrumPart は左右対称の並び（左縁・左面・右面・右縁）なので、反対側は 3 − 番号
        private float MiniTaikoLight(int part) =>
            drumLight[part] <= 0f ? 0f : MiniTaikoAlpha(MiniTaikoSeconds - drumLight[part]) * MiniTaikoLightMax;

        // 光のいちばん濃いところ（12/21 たけらい「A-styleは80でrは１００かな」：サンプルで見くらべて決めた）
        //   A-Style の MiniTaiko.png の光は不透明（255）で、下の太鼓の点々が見えない → 8割にして少し透けさせる
        //   12/25 R-Style：TaikøNauts の録画と絵を重ねたら、4か所とも絵の濃さ × 0.90 だった → 0.9
        private static float MiniTaikoLightMax => SkinManager.StyleName switch { "A-Style" => 0.8f, "R-Style" => 0.9f, _ => 1f };

        // 叩いてからの秒 → 濃さ（MiniTaikoCurve を直線でつなぐ）
        private static float MiniTaikoAlpha(float t)
        {
            for (int i = 1; i < MiniTaikoCurve.Length; i++)
            {
                var (t1, a1) = MiniTaikoCurve[i];
                if (t > t1) continue;
                var (t0, a0) = MiniTaikoCurve[i - 1];
                return a0 + (a1 - a0) * Math.Clamp((t - t0) / Math.Max(1e-4f, t1 - t0), 0f, 1f);
            }
            return 0f;
        }

        // 光の絵はまわりがぼけていて、太鼓のまん中の線を 8px くらいこえて、反対側にうすくにじむ。TaikøNauts も同じなので、片側だけのときは切らない
        //   （12/23 に一度まん中で切ったが、12/25 の録画で、にじみの濃さが絵のとおりだったので戻した）
        //   12/29 たけらい「中心の交わるところが微妙に重なっててそこだけ色が濃くなっちゃう」→ 左右が両方光るときは、にじみが相手に重なって
        //   まん中の約 20px だけ濃くなっていた。半分ずつに分けて描き、相手が光っている分だけにじみを引っこめる
        private static void DrawMiniTaikoFrame(Texture2D texture, int frame, float frameHeight, float alpha)
        {
            Rectangle source = new Rectangle(0, frame * frameHeight, texture.Width, frameHeight);
            Rectangle dest = new Rectangle(MiniTaikoX, MiniTaikoY, texture.Width, frameHeight);
            Raylib.DrawTexturePro(texture, source, dest, Vector2.Zero, 0f, Raylib.ColorAlpha(Color.White, alpha));
        }

        // 光の絵の、太鼓のまん中から右半分／左半分だけを描く
        private static void DrawMiniTaikoHalf(Texture2D texture, int frame, float frameHeight, bool right, float alpha)
        {
            if (alpha <= 0f) return;
            float half = texture.Width / 2, x = right ? half : 0f, width = right ? texture.Width - half : half;
            Rectangle source = new Rectangle(x, frame * frameHeight, width, frameHeight);
            Rectangle dest = new Rectangle(MiniTaikoX + x, MiniTaikoY, width, frameHeight);
            Raylib.DrawTexturePro(texture, source, dest, Vector2.Zero, 0f, Raylib.ColorAlpha(Color.White, alpha));
        }

        // ----- コンボ数(ミニ太鼓の中) -----
        private int cachedCombo = -1;
        private string cachedComboText = "";

        private void DrawCombo()
        {
            if (combo < MinShownCombo) return;

            if (cachedCombo != combo)
            {
                cachedComboText = combo.ToString();
                cachedCombo = combo;
            }
            string digits = cachedComboText;
            int count = digits.Length;

            // 色：50 まで白、100 まで銀、それ以上は金(OpenTaiko は 50・100・300 で画像が変わる)
            int row = combo < 50 ? 0 : combo < 100 ? 1 : 2;

            // けた数で、大きさ・間隔を変える(0:2けたまで 1:3けた 2:4けた以上)
            int size = count <= 2 ? 0 : count == 3 ? 1 : 2;
            float padding = ComboPadding[size];
            float scale = ComboScale[size];

            // 一番右の数字の位置(全体が ComboX を真ん中にして並ぶように)
            float rightX = ComboX + padding * (count - 1) / 2f;

            int bumpIndex = (int)(comboBumpTime / ComboBumpStep);
            float bump = bumpIndex < ComboBump.Length ? ComboBump[bumpIndex] : 0f;

            if (SkinManager.GetTexture(ComboNumberImage) is Texture2D numbers)
            {
                float w = numbers.Width / 10f;
                float h = numbers.Height / 3f;
                float drawW = w * scale;
                float verticalScale = count >= 4 ? 1f : scale;
                float drawH = h * (verticalScale + bump); // 叩いたときは下端を固定して上に伸びる
                // 拡大率が変わっても、伸びていないときの数字の中心を2けた表示と同じ高さにする
                float bottomY = ComboBaseBottomY - h * (1f - verticalScale) / 2f;

                // 右の数字から順に(i = 0 が一の位)
                for (int i = 0; i < count; i++)
                {
                    int d = digits[count - 1 - i] - '0';
                    float centerX = rightX - padding * i;
                    Rectangle source = new Rectangle(d * w, row * h, w, h);
                    Rectangle dest = new Rectangle(centerX - drawW / 2f, bottomY - drawH, drawW, drawH);
                    Raylib.DrawTexturePro(numbers, source, dest, Vector2.Zero, 0f, Color.White);
                }
                if (combo >= ComboSparkleFrom) DrawComboSparkles(rightX, padding, count, w * scale, h * verticalScale, bottomY);
            }
            else
            {
                float width = FontManager.Measure(digits, 64).X;
                FontManager.Draw(digits, ComboX - width / 2f, ComboBaseBottomY - 72, 64, Color.White);
            }

            // 「コンボ」
            if (SkinManager.GetTexture(ComboTextImage) is Texture2D text)
            {
                Raylib.DrawTexture(text, (int)(ComboTextX - text.Width / 2f), (int)(ComboTextY - text.Height), Color.White);
            }
        }

        // コンボの数字のキラキラ(けたごとに、まんなか → 右 → 左 の順に1つずつ)
        //   TaikøNauts の動画(10/29。金の 133 コンボを1/60秒ずつ)を測った値：
        //   ・どのけたにも同時に1つずつ出る。1つが出ている間は約8コマ(0.13秒)で、ふくらんでしぼむ
        //   ・横：まんなかは数字の中心、右は +17px、左は −11px(数字の幅 66px のとき)
        //   ・高さ：3つとも数字の下から 53px 上(数字の高さ 78px のとき)。そこから1コマに 1px ずつ上がる
        //   ・色は真っ白(画像の黄色い腕も白く光って見える → 加算合成で描く)
        //   (前は OpenTaiko の式で、右と左が 12〜15px 下に出ていた。大きさも変わらなかった)
        private static readonly (int Start, float OffsetX)[] SparkleSlots = { (2, 0f), (10, 17f / 66f), (18, -11f / 66f) };
        private const int SparkleLife = 8;                  // 1つが出ている段の数(1段 16ms)
        private const float SparkleHeight = 53f / 78f;      // 数字の下からの高さ(数字の高さに対する割合)
        private const float SparkleRise = 1.05f;            // 1段で上がる px(OpenTaiko と同じ)
        private const float SparkleScale = 0.55f;           // 星の大きさ（画像の 0.55倍。TN の録画の光る面積に合わせた）

        // 星の画像から作った「色だけ白にした星」と、ふちの暗いところがあるか(元の画像ごとに1回だけ調べる)
        private static (uint Id, int Generation) sparkleSource;   // 番号は、スキンを読み直すと使い回される
        private static Texture2D sparkleWhite;
        private static bool sparkleHasOutline;

        private static Texture2D PrepareSparkle(Texture2D star)
        {
            if (sparkleSource == (star.Id, SkinManager.Generation)) return sparkleHasOutline ? star : sparkleWhite;
            if (sparkleWhite.Id != 0) Raylib.UnloadTexture(sparkleWhite);
            sparkleSource = (star.Id, SkinManager.Generation);
            sparkleWhite = default;
            sparkleHasOutline = false;
            Image image = Raylib.LoadImageFromTexture(star);
            Raylib.ImageFormat(ref image, PixelFormat.UncompressedR8G8B8A8);
            Color[] pixels = new Color[image.Width * image.Height];
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                    pixels[y * image.Width + x] = Raylib.GetImageColor(image, x, y);
            // ある程度こい(透明度 25%以上)のに暗い(明るさ 55%未満)点があれば「ふち付き」とみなす
            //   （A-Style の星は白と黄色だけで暗い点が無い。シンプルの星はうすい灰色のふち）
            foreach (Color c in pixels)
                if (c.A > 64 && (c.R + c.G + c.B) / 3 < 140) { sparkleHasOutline = true; break; }
            if (!sparkleHasOutline)
            {
                for (int y = 0; y < image.Height; y++)
                    for (int x = 0; x < image.Width; x++)
                        Raylib.ImageDrawPixel(ref image, x, y, new Color((byte)255, (byte)255, (byte)255, pixels[y * image.Width + x].A));
                sparkleWhite = Raylib.LoadTextureFromImage(image);
                Raylib.SetTextureFilter(sparkleWhite, TextureFilter.Bilinear);
            }
            Raylib.UnloadImage(image);
            return sparkleHasOutline || sparkleWhite.Id == 0 ? star : sparkleWhite;
        }

        private void DrawComboSparkles(float rightX, float padding, int count, float digitWidth, float digitHeight, float bottomY)
        {
            if (SkinManager.GetTexture(ComboSparkleImage) is not Texture2D source) return;
            // 11/26 たけらい「数字の中に描画してるように見える」：A-Style の 20:18 の録画（I444）で、星は「白い芯だけ」が
            //   数字のふちあたりに小さく見えていた（黄色い腕は金の数字に溶けて見えない）。色を白にすると30pxの白い十字が数字に乗る
            //   → 元の色のまま加算する（白くするのはやめた。ふち付きの星は今まで通り）
            // 11/28 たけらいの TN の録画（70コンボ）と 1.0.22.1 の録画（80コンボ）をコマごとに比べた：
            //   位置・出る順番・上がり方はほぼ同じ（ずれ 1〜2px）。違ったのは大きさと色だけ
            //   ・TN の星は白く光る所が 約44px（7px 角くらい）でほぼ一定。うちは ふくらんで最大 145px（3倍）→ 数字の中に乗って見えていた
            //   ・TN は真っ白。うちは黄色い腕がうっすら見えていた（縁で (251,252,196)）
            //   → 白い星を 0.55倍で描き、すぐ大きくなって そのまましばらく保つ（ふくらんでしぼむ形をやめる）
            Texture2D star = PrepareSparkle(source);
            int v = (int)(comboSparkleTime / ComboSparkleStep) % ComboSparkleSteps;
            float within = comboSparkleTime / ComboSparkleStep % 1f; // 段の中の進み具合(ふくらみをなめらかにする)
            Raylib.BeginBlendMode(sparkleHasOutline ? BlendMode.Alpha : BlendMode.Additive);
            foreach (var (start, offsetX) in SparkleSlots)
            {
                int age = v - start;
                if (age < 0 || age >= SparkleLife) continue;
                float t = (age + within) / SparkleLife;           // 0 → 1
                float scale = SparkleScale * MathF.Min(1f, 2f * MathF.Sin(MathF.PI * t));   // すぐ大きくなって、最後にしぼむ
                float centerY = bottomY - digitHeight * SparkleHeight - SparkleRise * age;
                for (int i = 0; i < count; i++)
                {
                    float centerX = rightX - padding * i + digitWidth * offsetX;
                    float size = star.Width * scale;
                    Raylib.DrawTexturePro(star, new Rectangle(0, 0, star.Width, star.Height),
                        new Rectangle(centerX - size / 2f, centerY - size / 2f, size, size), Vector2.Zero, 0f, Color.White);
                }
            }
            Raylib.EndBlendMode();
        }

        // ----- ゴーゴー -----

        // ゴーゴーが始まってから何段目か(0〜17)
        private int GoGoStep() => Math.Min(GoGoSteps - 1, (int)(goGoTime / GoGoStepSeconds));

        // レーンが赤〜ピンクに光る(始まった直後は、真ん中から上下に広がる。加算合成で50%の強さ)
        private void DrawGoGoLane()
        {
            if (!goGo || SkinManager.GetTexture(LaneGoGoImage) is not Texture2D texture) return;

            // OpenTaiko：段 0〜4 → 高さ0.2倍(下に54)、5 → 0.4倍(40)、6 → 0.6倍(26)、7〜8 → 0.8倍(13)、それ以降 → 1倍
            int step = GoGoStep();
            (float scaleY, float offset) = step switch
            {
                <= 4 => (0.2f, 81f),
                5 => (0.4f, 60f),
                6 => (0.6f, 39f),
                <= 8 => (0.8f, 19.5f),
                _ => (1f, 0f),
            };

            Rectangle source = new Rectangle(0, 0, texture.Width, texture.Height);
            Rectangle dest = new Rectangle(LaneX, LaneY + offset, texture.Width, texture.Height * scaleY);
            Raylib.DrawTexturePro(texture, source, dest, Vector2.Zero, 0f, Raylib.ColorAlpha(Color.White, GoGoLaneStrength));
        }

        // ゴーゴー中の判定枠の炎(横に並んだコマを、くり返す)
        private void DrawGoGoFire()
        {
            if (!goGo || SkinManager.GetTexture(GoGoFireImage) is not Texture2D texture) return;

            // 1コマは 縦:横 = 5:4(480×600)。コマの数は画像の横幅から決める
            int frames = Math.Max(1, (int)MathF.Round(texture.Width / (texture.Height * 0.8f)));
            float w = texture.Width / (float)frames, h = texture.Height;
            int frame = (int)(goGoTime / FireFrameSeconds) % frames;
            float scale = FireScale * FirePop[GoGoStep()];

            Rectangle source = new Rectangle(frame * w, 0, w, h);
            Rectangle dest = new Rectangle(judgeX - w * FireCenterX * scale, judgeY - h * FireCenterY * scale, w * scale, h * scale);
            Raylib.DrawTexturePro(texture, source, dest, Vector2.Zero, 0f, Color.White);
        }

        // ゴーゴー開始の火花(画面の下から6か所、30コマ)
        private void DrawGoGoSplash()
        {
            if (splashTime < 0f || SkinManager.GetTexture(GoGoSplashImage) is not Texture2D texture) return;

            int frame = (int)(splashTime / SplashFrameSeconds);
            if (frame >= SplashColumns * SplashRows) return;

            float w = texture.Width / (float)SplashColumns;
            float h = texture.Height / (float)SplashRows;
            Rectangle source = new Rectangle(frame % SplashColumns * w, frame / SplashColumns * h, w, h);

            Raylib.BeginBlendMode(BlendMode.Additive);
            for (int i = 0; i < SplashX.Length; i++)
            {
                // 下の真ん中を合わせて、絵の真ん中を中心に傾ける
                Vector2 center = new Vector2(SplashX[i], SplashY[i] - h / 2f);
                Rectangle dest = new Rectangle(center.X, center.Y, w, h);
                Raylib.DrawTexturePro(texture, source, dest, new Vector2(w / 2f, h / 2f), SplashAngle[i], Color.White);
            }
            Raylib.EndBlendMode();
        }
    }
}