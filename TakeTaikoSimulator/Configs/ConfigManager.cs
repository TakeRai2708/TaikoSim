using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TakeTaikoSimulator.Configs
{
    // 全部の設定をまとめて読み込み・保存するクラス
    //
    // JSON の読み書きは、Native AOT でも動くように AppJsonContext(ソース生成)を使う。
    //   型ごとに AppJsonContext.Default.GameConfig のような「設計図」(JsonTypeInfo)を渡す。
    public static class ConfigManager
    {
        // 設定ファイルを置くフォルダ(exeと同じ場所の Config フォルダ)
        public static string ConfigFolder => DataPaths.Data("Config");

        // 読み込んだ設定(どこからでも ConfigManager.Sound.BgmVolume みたいに使える)
        public static SoundConfig Sound { get; private set; } = new();
        public static GameConfig Game { get; private set; } = new();
        public static KeyConfig Key { get; private set; } = new();
        public static SkinConfig Skin { get; private set; } = new();

        // ===== 全画面の設定画面で、適用前の値を本番の設定から分けて持つ =====
        //   JSON にして読み直すことで、まるごとコピーする(中の Dictionary なども別物になる)
        //   型ごとに同じことをするので、オーバーロードで4種類ぶん用意する(呼ぶ側は今までどおり Copy(xxx) でOK)
        public static GameConfig Copy(GameConfig value) => Clone(value, AppJsonContext.Default.GameConfig);
        public static SoundConfig Copy(SoundConfig value) => Clone(value, AppJsonContext.Default.SoundConfig);
        public static KeyConfig Copy(KeyConfig value) => Clone(value, AppJsonContext.Default.KeyConfig);
        public static SkinConfig Copy(SkinConfig value) => Clone(value, AppJsonContext.Default.SkinConfig);

        public static bool Same(GameConfig a, GameConfig b) => SameJson(a, b, AppJsonContext.Default.GameConfig);
        public static bool Same(SoundConfig a, SoundConfig b) => SameJson(a, b, AppJsonContext.Default.SoundConfig);
        public static bool Same(KeyConfig a, KeyConfig b) => SameJson(a, b, AppJsonContext.Default.KeyConfig);
        public static bool Same(SkinConfig a, SkinConfig b) => SameJson(a, b, AppJsonContext.Default.SkinConfig);

        private static T Clone<T>(T value, JsonTypeInfo<T> info) =>
            JsonSerializer.Deserialize(JsonSerializer.Serialize(value, info), info)!;

        private static bool SameJson<T>(T left, T right, JsonTypeInfo<T> info) =>
            JsonSerializer.Serialize(left, info) == JsonSerializer.Serialize(right, info);

        /// <returns>ファイルにも保存できたか</returns>
        public static bool Replace(GameConfig game, SoundConfig sound, KeyConfig key, SkinConfig skin)
        {
            Game = game;
            UI.UiTheme.Apply(game);
            Sound = sound;
            Key = key;
            Skin = skin;
            return SaveAll();
        }

        /// <summary>音の設定をファイルから読めたか（false = 無い・壊れていて初期値。その音量は人へ引きつがない）</summary>
        public static bool SoundWasRead { get; private set; }

        // 全部の設定を読み込む(起動時に1回呼ぶ)
        public static void LoadAll()
        {
            unreadable.Clear();
            bool hadSound = File.Exists(Path.Combine(ConfigFolder, SoundConfig.FileName));
            Sound = Load(SoundConfig.FileName, AppJsonContext.Default.SoundConfig);
            SoundWasRead = hadSound && !unreadable.Contains(SoundConfig.FileName);
            Game = Load(GameConfig.FileName, AppJsonContext.Default.GameConfig);
            Key = Load(KeyConfig.FileName, AppJsonContext.Default.KeyConfig);
            Skin = Load(SkinConfig.FileName, AppJsonContext.Default.SkinConfig);
            Presets = Load(PresetConfig.FileName, AppJsonContext.Default.PresetConfig);   // 無ければ、下の Fix で3つとも今の値で作る

            // おかしな値(音量が200とか)を直す
            Sound.Fix();
            Game.Fix();
            Key.Fix();
            Skin.Fix();
            Presets.Fix(Game, Sound, Key);
            UI.UiTheme.Apply(Game);

            // 12/9：描画方式を一度だけ OpenGL にする（GameConfig.GraphicsOpenGLMigrated。DirectX 11 でキーが効かない PC があった）
            if (!Game.GraphicsOpenGLMigrated)
            {
                if (Game.GraphicsBackend != Graphics.GraphicsBackendType.OpenGL)
                    Console.WriteLine($"[Graphics] 描画方式を {Graphics.GraphicsBackend.Name(Game.GraphicsBackend)} から OpenGL にしました（一度だけ。設定でまた選べます）");
                Game.GraphicsBackend = Graphics.GraphicsBackendType.OpenGL;
                Game.GraphicsOpenGLMigrated = true;
            }

            // 12/20：音オフセットを「土台からの調整分」に変えたので、前の値を一度だけ 0 にする（GameConfig.AudioOffsetRelativeMigrated）
            if (!Game.AudioOffsetRelativeMigrated)
            {
                if (Game.AudioOffsetMs != GameConfig.DefaultAudioOffsetMs)
                    Console.WriteLine($"[Config] 音オフセットを {Game.AudioOffsetMs} ms から ±0 ms（土台 {GameConfig.BaseAudioOffsetMs} ms のまま）にしました（一度だけ。設定でまた変えられます）");
                Game.AudioOffsetMs = GameConfig.DefaultAudioOffsetMs;
                foreach (AudioPreset p in Presets.Audio) p.AudioOffsetMs = GameConfig.DefaultAudioOffsetMs;
                Game.AudioOffsetRelativeMigrated = true;
            }

            // 12/28：土台を −12／0 から −14／+1 に変えたので、自分で合わせてあった値を一度だけ直す（GameConfig.OffsetBase1228Migrated）
            if (!Game.OffsetBase1228Migrated)
            {
                static int NewAudio(int value) => GameConfig.FromOldBase(value, -12, GameConfig.BaseAudioOffsetMs);
                static int NewChart(int value) => GameConfig.FromOldBase(value, 0, GameConfig.BaseChartOffsetMs);
                Console.WriteLine($"[Config] オフセットの基準値を変えました（音 -12 → {GameConfig.BaseAudioOffsetMs}、譜面 0 → {GameConfig.BaseChartOffsetMs}）：設定は 音 {Game.AudioOffsetMs} → {NewAudio(Game.AudioOffsetMs)}、譜面 {Game.ChartOffsetMs} → {NewChart(Game.ChartOffsetMs)}");
                Game.AudioOffsetMs = NewAudio(Game.AudioOffsetMs);
                Game.ChartOffsetMs = NewChart(Game.ChartOffsetMs);
                // 設定のファイルを読めなかった起動では、印を保存できず、次の起動でもう一度ここに来る。プリセットだけ二重に直さない
                if (!unreadable.Contains(GameConfig.FileName))
                    foreach (AudioPreset p in Presets.Audio) { p.AudioOffsetMs = NewAudio(p.AudioOffsetMs); p.ChartOffsetMs = NewChart(p.ChartOffsetMs); }
                Game.OffsetBase1228Migrated = true;
            }

            // 12/25：ミニ太鼓の光の重なりを、一度だけ「カッが上」にする（GameConfig.MiniTaikoOrderMigrated）
            if (!Game.MiniTaikoOrderMigrated)
            {
                Game.MiniTaikoKaOnTop = true;
                Game.MiniTaikoOrderMigrated = true;
            }

            // 直した値や、新しく増えた項目をファイルに反映
            SaveAll();
        }

        // 全部の設定を保存する。保存できなくても、ゲームは止めない（右上にお知らせを出す）
        public static bool SaveAll()
        {
            try
            {
                SaveFiles();
                return unreadable.Count == 0;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SafeFile.Tell($"設定を保存できませんでした：{ex.Message}");
                return false;
            }
        }

        private static void SaveFiles()
        {
            PlayerSettings.NoteEntryVolume();
            Save(SoundConfig.FileName, Sound, AppJsonContext.Default.SoundConfig);
            Save(GameConfig.FileName, Game, AppJsonContext.Default.GameConfig);
            Save(KeyConfig.FileName, Key, AppJsonContext.Default.KeyConfig);
            Save(SkinConfig.FileName, Skin, AppJsonContext.Default.SkinConfig);
            SavePresets();
            PlayerSettings.SaveActive();   // 今遊んでいる人のデータにも書く（Configs/PlayerSettings.cs）
        }

        // スキンの設定だけ、すぐ保存する(設定パネルでスキンやスキンフォルダを変えたとき)
        public static void SaveSkin()
        {
            try
            {
                Save(SkinConfig.FileName, Skin, AppJsonContext.Default.SkinConfig);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 保存できなくても、ゲームは止めない(パネルを閉じたとき・終了したときにもう一度保存する)
                Console.WriteLine($"[Config] {SkinConfig.FileName} を保存できませんでした: {ex.Message}");
            }
        }

        // プリセット（PresetConfig.cs）：今の値を、今選んでいるプリセットに写して保存する
        public static PresetConfig Presets { get; private set; } = new();
        public static void SavePresets()
        {
            Presets.Capture(Game, Sound, Key);
            try { Save(PresetConfig.FileName, Presets, AppJsonContext.Default.PresetConfig); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            { Console.WriteLine($"[Config] {PresetConfig.FileName} を保存できませんでした: {ex.Message}"); }
        }

        // ゲームの設定だけ、すぐ保存する(設定パネルでデバッグのカテゴリを出し入れしたとき。11/26)
        public static void SaveGame()
        {
            try
            {
                Save(GameConfig.FileName, Game, AppJsonContext.Default.GameConfig);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"[Config] {GameConfig.FileName} を保存できませんでした: {ex.Message}");
            }
        }

        // 音の設定だけ、すぐ保存する(設定パネルで［音量を適用］を押したとき)
        public static void SaveSound()
        {
            try
            {
                PlayerSettings.NoteEntryVolume();
                Save(SoundConfig.FileName, Sound, AppJsonContext.Default.SoundConfig);
                PlayerSettings.SaveActive();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"[Config] {SoundConfig.FileName} を保存できませんでした: {ex.Message}");
            }
        }

        // 1つの設定ファイルを読み込む(共通処理)
        private static T Load<T>(string fileName, JsonTypeInfo<T> info) where T : class, new()
        {
            Directory.CreateDirectory(ConfigFolder);
            string path = Path.Combine(ConfigFolder, fileName);

            // ファイルが無い → 初期値で作る
            if (!File.Exists(path))
            {
                Console.WriteLine($"[Config] {fileName} が無いので初期値で作成します");
                return new T();
            }

            try
            {
                string json = SafeFile.Read(path);
                T loaded = Parse(json, info);
                SafeFile.KeepGood(path, json);   // 読めた中身を控えに残す（次にこわれていたら、ここから戻す）
                return loaded;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // ほかのソフトが使っているなどで読めない → 控え（無ければ初期値）で動かす。
                //   中身は無事かもしれないので、今回の起動では上書きしない
                unreadable.Add(fileName);
                SafeFile.Tell($"{fileName} を読み込めませんでした（今回の起動中は、この設定を保存しません）：{ex.Message}");
                return LoadGood(path, info) ?? new T();
            }
            catch (Exception ex) when (ex is JsonException || ex is NotSupportedException)
            {
                // ファイルが壊れてる → .bak に退避して、控えから戻す（控えも無ければ初期値）
                try { if (!SafeFile.ReadOnly) File.Copy(path, SafeFile.BrokenPath(path), true); }
                catch (Exception copy) when (copy is IOException || copy is UnauthorizedAccessException)
                { Console.WriteLine($"[Config] {fileName} を退避できませんでした: {copy.Message}"); }
                Console.WriteLine($"[Config] {fileName} が壊れていました。理由: {ex.Message}");
                T? good = LoadGood(path, info);
                SafeFile.Tell($"{fileName} が破損していたため、{(good != null ? "前回起動時のバックアップから復元しました" : "初期設定に戻しました")}");
                return good ?? new T();
            }
        }

        // 起動したときに読めなかった設定ファイル（中身を消さないように、この起動では保存しない）
        private static readonly HashSet<string> unreadable = new();

        private static T Parse<T>(string json, JsonTypeInfo<T> info) where T : class =>
            JsonSerializer.Deserialize(DataPaths.FixFolderText(json), info) ?? throw new JsonException("中身が空です");

        private static T? LoadGood<T>(string path, JsonTypeInfo<T> info) where T : class
        {
            try { return File.Exists(SafeFile.GoodPath(path)) ? Parse(SafeFile.Read(SafeFile.GoodPath(path)), info) : null; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is NotSupportedException)
            {
                Console.WriteLine($"[Config] {Path.GetFileName(path)} の控えも読めませんでした: {ex.Message}");
                return null;
            }
        }

        // 1つの設定ファイルを保存する(共通処理)
        private static void Save<T>(string fileName, T config, JsonTypeInfo<T> info)
        {
            if (unreadable.Contains(fileName)) return;
            SafeFile.Write(Path.Combine(ConfigFolder, fileName), JsonSerializer.Serialize(config, info));
        }
    }
}
