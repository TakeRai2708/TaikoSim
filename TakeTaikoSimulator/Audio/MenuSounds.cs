using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.Audio
{
    // メニュー(モード選択・選曲画面)で鳴らす音。スキンのドン・カッをそのまま使う
    //   ドン … 決定、カッ … カーソルを動かす
    // スキンを切り替えたとき・音を準備し直したときは読み直す
    public static class MenuSounds
    {
        private const string DonFile = "Sound/Taiko/0.Taiko/don.ogg";
        private const string KaFile = "Sound/Taiko/0.Taiko/ka.ogg";
        private const string SkipFile = "Sound/SongSelect/Skip.ogg";     // 選曲画面で7曲まとめて飛ぶとき(TaikøNauts の A-Style と同じ場所)
        private const string CancelFile = "Sound/Cancel.ogg";          // 曲・難易度の画面から戻る音
        private const string UraFlipFile = "Sound/SongSelect/UraFlip.ogg"; // おに ⇔ 裏おにを切り替えたとき

        private const string RandomFile = "Sound/SongSelect/Random.ogg";   // 「ランダムにえらぶ」で曲が変わるたび（短い音。好きな音に差し替える用）

        private const string RandomRollFile = "Sound/SongSelect/RandomRoll.ogg"; // 「ランダムにえらぶ」で回り始めてから決まるまで続く、1本の音（約1.67秒）
        private const string RandomStopFile = "Sound/SongSelect/RandomStop.ogg"; // 決まった瞬間（無ければドン）
        // スキンに無い音の、本体に入っている代わり（自作。A-Style・R-Style の分）。並びはスキンと同じ
        private static readonly string BundledFolder = Configs.DataPaths.Data("Assets", "SkinSounds");   // DataPaths.WriteBundled が取り出す所（Windows は exe の横、macOS は書類/TakeTaiko）

        private static SoundEffect? don, ka, skip, uraFlip, cancel, random, randomRoll, randomStop;
        private static int loadedSkin = -1;
        private static int loadedAudio = -1;

        public static void Don()
        {
            Ensure();
            don?.Play(Volume);
        }

        public static void Ka()
        {
            Ensure();
            ka?.Play(Volume);
        }

        // 戻る音。素材の無いスキンはカッで知らせる。
        public static void Cancel()
        {
            Ensure();
            (cancel ?? ka)?.Play(Volume);
        }

        // 7曲まとめて飛ぶ音(スキンに無ければカッ)
        public static void Skip()
        {
            Ensure();
            (skip ?? ka)?.Play(Volume);
        }

        // 「ランダムにえらぶ」が回り始めたとき。スキンに RandomRoll.ogg があれば、決まるまで続く1本の音を鳴らす
        //   （12/24 たけらい「シンプルスキンは0.1秒じゃなくて開ききるまで？を作ってほしい」）。このスキンでは RandomTick は鳴らさない
        public static void RandomRollStart()
        {
            Ensure();
            randomRoll?.Play(Volume);
        }

        // 曲が決まった瞬間：「決まった」音だけ（12/25 たけらい「決まった後のどんいらないかも」。前はドンを重ねていた）
        //   「決まった」音が無いスキンでは、何も鳴らないと分かりにくいので、今までどおりドン
        public static void RandomDecided()
        {
            Ensure();
            if (randomStop != null) randomStop.Play(Volume);
            else don?.Play(Volume);
        }

        // 途中で決めた・やめたとき
        public static void RandomRollStop() => randomRoll?.Stop();

        // 「ランダムにえらぶ」で回っている間、曲が変わるたびの音。スキンに Random.ogg が無ければ、小さいカッ（12/24 たけらい「A」）
        //   1/15秒ごとに鳴るので、ふつうの大きさのカッだとうるさい
        private const float RollKaVolume = 0.4f;

        public static void RandomTick()
        {
            Ensure();
            if (randomRoll != null) return;
            if (random != null) random.Play(Volume);
            else ka?.Play(Volume * RollKaVolume);
        }

        // オプションの板を開く音はドン。
        //   12/6 TaikøNauts の録画で確かめたら、A-Style に Sound/SongSelect/Option.ogg があっても鳴らしていなかった
        //   （ドンだけ。Option.ogg の一致はほぼ 0）。Option.ogg は途中でいったん小さくなってまた大きくなる音で、
        //   たけらい「ドンがフェードインしながら鳴ってる気がする」の正体だった。
        public static void Option() => Don();

        // おに ⇔ 裏おにの切り替えの音(スキンに無ければドン)
        public static void UraFlip()
        {
            Ensure();
            (uraFlip ?? don)?.Play(Volume);
        }

        private static float Volume => (float)ConfigManager.Sound.GetFinalVolume(ConfigManager.Sound.SeVolume);

        private static void Ensure()
        {
            if (loadedSkin == SkinManager.Generation && loadedAudio == AudioManager.Generation) return;

            // 音を準備し直したあとの古い音は、もう使えない(片付けもしない)
            if (loadedAudio == AudioManager.Generation)
            {
                don?.Dispose();
                ka?.Dispose();
                skip?.Dispose();
                uraFlip?.Dispose();
                cancel?.Dispose();
                random?.Dispose();
                randomRoll?.Dispose();
                randomStop?.Dispose();
            }
            don = ka = skip = uraFlip = cancel = random = randomRoll = randomStop = null;
            loadedSkin = SkinManager.Generation;
            loadedAudio = AudioManager.Generation;

            string? skin = SkinManager.CurrentPath;
            if (skin == null || !AudioManager.IsAvailable) return;
            don = SoundEffect.Load(Path.Combine(skin, DonFile), out _, trimHead: true);
            ka = SoundEffect.Load(Path.Combine(skin, KaFile), out _, trimHead: true);
            skip = SoundEffect.Load(Path.Combine(skin, SkipFile), out _);
            uraFlip = SoundEffect.Load(Path.Combine(skin, UraFlipFile), out _);
            cancel = SoundEffect.Load(Path.Combine(skin, CancelFile), out _);
            random = SoundEffect.Load(Path.Combine(skin, RandomFile), out _);
            // スキンの音 → 本体に入っている、そのスキン用の音。スキンに Random.ogg（1曲ごとの音）を置いた人には、本体の音は使わない
            string bundled = Path.Combine(BundledFolder, SkinManager.CurrentName);
            SoundEffect? LoadRandom(string file) => SoundEffect.Load(Path.Combine(skin, file), out _, 1)
                ?? (random == null ? SoundEffect.Load(Path.Combine(bundled, file), out _, 1) : null);
            randomRoll = LoadRandom(RandomRollFile);
            randomStop = LoadRandom(RandomStopFile);
        }
    }
}

