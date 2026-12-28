using System.Text.Json;
using TakeTaikoSimulator;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Scenes;
using System.Reflection;

int passed = 0;
void Check(bool value, string name) { if (!value) throw new Exception(name); passed++; }
string folder = ConfigManager.ConfigFolder;
string backup = folder + ".nameplate-test-" + Guid.NewGuid().ToString("N");
bool existed = Directory.Exists(folder);
if (existed) Directory.Move(folder, backup);
try
{
    PlayerDataStore.Reload();
    Check(!PlayerDataStore.HasName(1), "未作成のデータは名前入力の対象");
    Check(PlayerDataStore.NamePlate(2).Name == "プレイヤー2", "データ枠ごとの初期名");
    Directory.CreateDirectory(folder);
    string history = Path.Combine(folder, "SongHistory.json");
    File.WriteAllText(history, "{\"Records\":[{\"Key\":\"keep.tja\",\"Course\":3,\"Score\":900000}]}");
    byte[] oldHistory = File.ReadAllBytes(history);
    Directory.CreateDirectory(PlayerDataStore.Folder(1));
    string json = """{"name":"テスト🌸","title":"称号テスト","rank":"6段","isRankGold":true,"namePlateId":"01","rankType":2,"futureSetting":123}""";
    File.WriteAllText(PlayerDataStore.NamePath(1), json);
    PlayerDataStore.Reload();
    var plate = PlayerDataStore.NamePlate(1);
    Check(plate.Name == "テスト🌸" && plate.Title == "称号テスト", "camelCaseの名前と称号を読み込める");
    Check(plate.Rank == "6段" && plate.IsRankGold && plate.RankType == 2, "金合格と虹の枠は独立");
    Check(plate.NamePlateId == "01", "プレートIDの先頭ゼロを維持");
    Check(PlayerDataStore.HasName(1), "既存設定では再度名前を聞かない");
    var copy = PlayerDataStore.Copy(plate); copy.Name = "別名";
    Check(plate.Name == "テスト🌸", "プレビューの編集は適用前の値を変えない");
    copy.NamePlateId = "58"; PlayerDataStore.Save(1, copy);
    using (var doc = JsonDocument.Parse(File.ReadAllText(PlayerDataStore.NamePath(1))))
    {
        Check(doc.RootElement.GetProperty("futureSetting").GetInt32() == 123, "未知のJSON設定を保存時に消さない");
        Check(doc.RootElement.GetProperty("rank").GetString() == "6段", "着せ替えで段位を変えない");
        Check(doc.RootElement.GetProperty("name").GetString() == "別名", "名前の保存はcamelCase");
    }
    PlayerDataStore.Save(2, new NamePlateConfig { Name = "2Pの人", NamePlateId = "02" });
    PlayerDataStore.Save(3, new NamePlateConfig { Name = "3番目" });
    PlayerDataStore.Reload();
    Check(PlayerDataStore.DisplayName(1) == "別名" && PlayerDataStore.DisplayName(2) == "2Pの人", "1P/2Pのデータが独立");
    Check(PlayerDataStore.DisplayName(3) == "3番目", "3つ目のデータも独立");
    Check(File.ReadAllBytes(history).SequenceEqual(oldHistory), "既存スコア記録を移動・変更しない");
    Check(SongHistory.ProfilePath(1) == history, "データ1の既存記録パスを維持");
    File.WriteAllText(PlayerDataStore.AppearancePath(1), """{"donchanType":1,"isUsePuchiChara":true,"puchiCharaType":2,"isShowScore":false}""");
    PlayerDataStore.Reload();
    var appearance = PlayerDataStore.Copy(PlayerDataStore.Appearance(1));
    Check(appearance.DonchanType == 1 && appearance.PuchiCharaType == 2, "旧インデックス形式も読み込める");
    appearance.DonchanId = "02.KatsuChan"; appearance.PuchiCharaId = "01.Sample";
    PlayerDataStore.Save(1, appearance); PlayerDataStore.Reload();
    Check(PlayerDataStore.Appearance(1).DonchanId == "02.KatsuChan", "キャラの選択を再起動後も復元");
    using (var doc = JsonDocument.Parse(File.ReadAllText(PlayerDataStore.AppearancePath(1))))
        Check(!doc.RootElement.GetProperty("isShowScore").GetBoolean(), "他アプリのプレイヤー設定を削除しない");
    Check(!PlayerDataStore.Appearance(2).IsUsePuchiChara, "別プレイヤーへ着せ替えが漏れない");
    // 12/25：前に読めた控えがあれば、壊れた名前・着せ替え・設定をそこから戻す
    {
        string name3 = PlayerDataStore.NamePath(3), wear1 = PlayerDataStore.AppearancePath(1);
        string before = File.ReadAllText(name3);
        File.WriteAllText(name3, new string('\0', 200));   // 停電のときによくある、中身が全部 0 のファイル
        File.WriteAllText(wear1, "{\"donchan");
        PlayerDataStore.Reload();
        Check(PlayerDataStore.NamePlate(3).Name == "3番目" && File.ReadAllText(name3) == before
            && File.ReadAllText(name3 + ".bak")[0] == '\0', "壊れた名前を控えから戻し、壊れたほうも残す");
        Check(PlayerDataStore.Appearance(1).DonchanType == 1, "壊れた着せ替えを控えから戻す（控えは、起動して最初に読めたときの中身）");
        PlayerSettingsFile own = PlayerSettings.ForNewData();
        own.HiSpeed = 2.5f;
        PlayerSettings.Save(3, own);
        PlayerSettings.Load(3);
        File.WriteAllText(PlayerSettings.PathFor(3), "null");
        Check(PlayerSettings.Load(3).HiSpeed == 2.5f, "壊れた設定を控えから戻す");
        PlayerDataReset.Run(3, PlayerDataParts.Name | PlayerDataParts.Settings);
        Check(!PlayerDataStore.HasName(3) && !File.Exists(name3 + ".good") && !File.Exists(PlayerSettings.PathFor(3) + ".good"),
            "初期化したデータは控えからも消す");
        PlayerDataStore.Save(3, new NamePlateConfig { Name = "3番目" });
    }
    // 12/27：入口で変えた音量は、次に入った人へ引きつぐ（前の音量に戻さない）。変えていなければ、その人の音量になる
    {
        SoundConfig sound = ConfigManager.Sound;
        void Master(int slot, int value)
        {
            PlayerSettingsFile file = PlayerSettings.ForNewData();
            file.MasterVolume = value;
            PlayerSettings.Save(slot, file);
        }
        Master(1, 10); Master(2, 40);
        PlayerSettings.Deactivate();
        PlayerSettings.Activate(1);
        Check(sound.MasterVolume == 10, "入口で音量を変えていなければ、その人の音量になる");
        PlayerSettings.Deactivate();
        sound.MasterVolume = 0;
        ConfigManager.SaveSound();
        Check(PlayerSettings.Load(1).MasterVolume == 10, "だれも入っていない間は、人のデータを変えない");
        Check(File.ReadAllText(Path.Combine(folder, SoundConfig.FileName)).Contains("\"VolumeChangedAtEntry\": true"),
            "入口で変えた印をファイルに残す（再起動しても引きつぐ）");
        PlayerSettings.Activate(1);
        Check(sound.MasterVolume == 0 && PlayerSettings.Load(1).MasterVolume == 0, "入口で変えた音量のまま入り、その人のデータにも書く");
        Check(!File.ReadAllText(Path.Combine(folder, SoundConfig.FileName)).Contains("\"VolumeChangedAtEntry\": true"),
            "引きついだら印を消す");
        sound.MasterVolume = 25;
        ConfigManager.SaveSound();
        PlayerSettings.Deactivate();
        PlayerSettings.Activate(2);
        Check(sound.MasterVolume == 40, "遊んでいる間に変えた音量は、次の人へ移らない");
        Check(PlayerSettings.Load(1).MasterVolume == 25, "遊んでいる間に変えた音量は、その人に残る");
        PlayerSettings.Deactivate();

        // 起動し直したとき（印の無い、前の版のファイル）：共通の音量が最後の人と違えば、入口で変えた分として引きつぐ
        string soundPath = Path.Combine(folder, SoundConfig.FileName), gamePath = Path.Combine(folder, GameConfig.FileName);
        void Restart(string? soundJson, int last)
        {
            if (soundJson == null) File.Delete(soundPath); else File.WriteAllText(soundPath, soundJson);
            File.WriteAllText(gamePath, $"{{\"LastProfile\":{last}}}");
            typeof(PlayerSettings).GetField("entryVolume", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);   // 起動し直すと、覚えていた値も消える
            ConfigManager.LoadAll();
            PlayerSettings.Migrate();
        }
        Master(1, 10); Master(2, 40);
        Restart("{\"MasterVolume\":0}", 1);
        PlayerSettings.Activate(1);
        Check(ConfigManager.Sound.MasterVolume == 0 && PlayerSettings.Load(1).MasterVolume == 0, "前の版で入口の音量だけ変えて終わっても、起動し直して引きつぐ");
        PlayerSettings.Deactivate();
        Restart("{\"MasterVolume\":0}", 1);
        PlayerSettings.Activate(2);
        Check(ConfigManager.Sound.MasterVolume == 40, "食い違いが無ければ、別の人はその人の音量になる");
        PlayerSettings.Deactivate();
        Master(1, 10);
        Restart(null, 1);
        PlayerSettings.Activate(1);
        Check(ConfigManager.Sound.MasterVolume == 10, "音の設定が無いときは、初期値の音量で人の音量を上書きしない");
        PlayerSettings.Deactivate();
    }
    // 12/28：オフセットの土台を −12／0 から −14／+1 に変えた。合わせてあった人の実際のずれは変えない
    {
        string gameFile = Path.Combine(folder, GameConfig.FileName);
        (int, int, int, int) Offsets(string json)
        {
            File.WriteAllText(gameFile, json); ConfigManager.LoadAll();
            GameConfig g = ConfigManager.Game;
            return (g.AudioOffsetMs, g.ChartOffsetMs, g.EffectiveAudioOffsetMs, g.EffectiveChartOffsetMs);
        }
        const string old = "\"AudioOffsetRelativeMigrated\":true";
        Check(Offsets("{" + old + ",\"AudioOffsetMs\":-2,\"ChartOffsetMs\":1}") == (0, 0, -14, 1), "リリース版の −2／+1 が、新しい土台の ±0 になる");
        Check(Offsets("{" + old + ",\"AudioOffsetMs\":5,\"ChartOffsetMs\":-3}") == (7, -4, -7, -3), "合わせてあった人の、実際のずれは変わらない");
        Check(Offsets("{" + old + "}") == (0, 0, -14, 1), "合わせていない人は、新しい土台になる");
        Check(Offsets("{" + old + ",\"OffsetBase1228Migrated\":true,\"AudioOffsetMs\":-2,\"ChartOffsetMs\":1}") == (-2, 1, -16, 2), "直すのは一度だけ");
        File.Delete(gameFile);
    }
    File.WriteAllText(PlayerDataStore.NamePath(3), "{invalid");
    PlayerDataStore.Reload();
    bool rejected = false;
    try { PlayerDataStore.NamePlate(3); } catch (JsonException) { rejected = true; }
    Check(rejected && File.ReadAllText(PlayerDataStore.NamePath(3)) == "{invalid", "壊れた名前設定を初期値で上書きしない");
    Check(PlayerDataStore.DisplayName(3) == "プレイヤー3", "描画用の表示名は安全に代替する");
    foreach (int invalid in new[] { 0, 4 })
    {
        bool bad = false; try { PlayerDataStore.NamePath(invalid); } catch (ArgumentOutOfRangeException) { bad = true; }
        Check(bad, "データ枠の範囲を検証");
    }
    foreach (string invalid in new[] { "../01", "..", "C:secret", "a/b", "a\\b", "" })
        Check(!CosmeticCatalog.SafeId(invalid), "フォルダ外を参照するIDを拒否");
    Check(CosmeticCatalog.Choose(new[] { "01.Don", "02.Katsu" }, "02.Katsu") == "02.Katsu", "フォルダ名による選択");
    Check(CosmeticCatalog.Choose(new[] { "01.Don", "02.Katsu" }, "missing", 1) == "02.Katsu", "無いIDは旧インデックスへ代替");
    Check(NamePlateConfig.CleanText(" あ\nい ", 24) == "あい", "名前の制御文字を除去");
    Check(NamePlateConfig.CleanText("Take ", 24, false) == "Take ", "入力中は空白を保持");
    Check(NamePlateConfig.CleanText("🌸🌸🌸", 2) == "🌸🌸", "文字数制限でサロゲートを切らない");
    Check(PlayerDataStore.RankIndex("6段") == PlayerDataStore.RankIndex("六段"), "数字表記の既存段位と比較可能");
    var rank = new NamePlateConfig { Name = "残す名前", Title = "残す称号", NamePlateId = "01" };
    Check(PlayerDataStore.Promote(rank, 10, false, SongClearType.Cleared) && rank.Rank == "六段" && rank.RankType == 0, "通常合格で銀枠");
    Check(PlayerDataStore.Promote(rank, 10, true, SongClearType.FullCombo) && rank.IsRankGold && rank.RankType == 1, "同段位で金合格と金枠へ改善");
    Check(PlayerDataStore.Promote(rank, 10, false, SongClearType.AllPerfect) && rank.IsRankGold && rank.RankType == 2, "全良で虹枠、金合格を維持");
    Check(!PlayerDataStore.Promote(rank, 10, false, SongClearType.Cleared) && rank.IsRankGold && rank.RankType == 2, "同段位の低い結果で格下げしない");
    Check(!PlayerDataStore.Promote(rank, 9, true, SongClearType.AllPerfect) && rank.Rank == "六段", "下位段位の合格で格下げしない");
    Check(PlayerDataStore.Promote(rank, 11, false, SongClearType.Cleared) && rank.Rank == "七段" && !rank.IsRankGold && rank.RankType == 0, "上位段位はその段位の状態で更新");
    Check(rank.Name == "残す名前" && rank.Title == "残す称号" && rank.NamePlateId == "01", "昇段しても名前・称号・プレートを維持");
    Check(!PlayerDataStore.Promote(rank, 19, true, SongClearType.AllPerfect), "上下関係の無い外伝は腕前を書き換えない");
    // 12/28：名札ごとの、称号の字の大きさと場所（Config/PlateText.json）
    {
        var auto = new PlateText { Size = 26, X = 199, Y = 20, Width = 248 };
        var mine = new PlateText { Size = 17, X = 165, Y = 24, Width = 200 };
        Check(PlateTextStore.Get("A", "04") == null && !PlateTextStore.Dirty, "名札の文字は、はじめは自動");
        PlateTextStore.Set("A", "04", mine);
        Check(PlateTextStore.Dirty && PlateTextStore.Get("A", "04") == mine && !File.Exists(PlateTextStore.FilePath), "動かしている間はファイルに書かない");
        PlateTextStore.Revert();
        Check(!PlateTextStore.Dirty && PlateTextStore.Get("A", "04") == null, "保存せずに戻ると元どおり");
        PlateTextStore.Set("A", "04", mine); PlateTextStore.Save();
        PlateTextStore.Set("A", "04", mine with { Size = 30 }); PlateTextStore.Set("A", "05", mine); PlateTextStore.Revert();
        Check(PlateTextStore.Get("A", "04") == mine && PlateTextStore.Get("A", "05") == null, "保存した値をファイルから読み直せる");
        Check(PlateTextStore.Get("B", "04") == null, "別のスキンの同じ番号には効かない");
        PlateTextStore.Set("A", "04", mine);
        Check(!PlateTextStore.Dirty, "同じ値なら、変えたことにしない");
        PlateTextStore.Set("A", "04", null); PlateTextStore.Save();
        PlateTextStore.Set("A", "09", mine); PlateTextStore.Revert();
        Check(PlateTextStore.Get("A", "04") == null, "自動に戻したことも保存する");
        Check(new PlateText { Size = 900, X = -5, Y = float.NaN, Width = 0 }.Fixed(auto) == new PlateText { Size = 32, X = 80, Y = 20, Width = 248 }, "手で書いた変な値は、出せる範囲に直す");
        SafeFile.Delete(PlateTextStore.FilePath);
        File.WriteAllText(PlateTextStore.FilePath, "{broken");
        PlateTextStore.Set("A", "09", mine); PlateTextStore.Revert();
        PlateTextStore.Set("A", "04", mine);
        bool stopped = false;
        try { PlateTextStore.Save(); } catch (JsonException) { stopped = true; }
        Check(stopped && File.ReadAllText(PlateTextStore.FilePath) == "{broken", "壊れたファイルを上書きしない");
        File.Delete(PlateTextStore.FilePath); PlateTextStore.Revert();
    }
    // 保存失敗でメモリ上だけ設定が変わるのを防ぐ。
    string path = PlayerDataStore.NamePath(2);
    string previousName = PlayerDataStore.DisplayName(2);
    File.Delete(path); Directory.CreateDirectory(path);
    bool failed = false;
    try { PlayerDataStore.Save(2, new NamePlateConfig { Name = "保存失敗" }); } catch (IOException) { failed = true; }
    Check(failed && PlayerDataStore.DisplayName(2) == previousName, "保存失敗時に適用値を変えない");
    // 実画像の無い小さいスキンで、キャラの割り当てだけを検証する。描画や音声は呼ばない。
    string skin = Path.Combine(folder, "FakeSkin");
    foreach (var item in new[] { ("01.DonChan", "Don"), ("02.KatsuChan", "Katsu") })
    {
        string pathToConfig = Path.Combine(skin, "Image", "99.Common", "Chara", item.Item1);
        Directory.CreateDirectory(pathToConfig);
        File.WriteAllText(Path.Combine(pathToConfig, "Config.json"), "{\"name\":\"" + item.Item2 + "\"}");
    }
    CharaBaker.Start(skin, "_NamePlateCheck");
    Check(CharaBaker.ConfigFor(1)?.Name == "Katsu", "データ1のキャラIDを読み込む");
    Check(CharaBaker.ConfigFor(2)?.Name == "Don", "別データのキャラは独立");
    Check(CharaBaker.CacheFor(2) == CharaBaker.CacheFor(3), "同じキャラのキャッシュを共有");
    Check(CharaBaker.CacheFor(1) != CharaBaker.CacheFor(2), "異なるキャラのキャッシュを混ぜない");
    CharaBaker.Stop();
    // データ選択（Scenes/Entry/PlayerJoin.cs）の、本物の確定・移動の処理を呼ぶ。画面は描かない。
    //   12/22：前は、もう無い「人数を決める → データを選ぶ」の手順を確かめていて、コンパイルもできなかった
    Directory.Delete(path);
    PlayerDataStore.Save(2, new NamePlateConfig { Name = "2Pの人" });
    if (File.Exists(PlayerDataStore.NamePath(3))) File.Delete(PlayerDataStore.NamePath(3));
    FieldInfo Field(string name) => typeof(PlayerJoin).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
    object? Call(PlayerJoin join, string name, params object[] values) =>
        typeof(PlayerJoin).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!.Invoke(join, values);
    foreach (int slot in new[] { 1, 2 })
    {
        LocalSession.Reset();
        SongHistory.SelectProfile(slot == 1 ? 2 : 1);
        var join = new PlayerJoin();
        join.Open(0, 0, Array.Empty<int>(), overlay: false);
        Field("cursor").SetValue(join, slot - 1);
        Call(join, "Decide");
        Check((float)Field("communication").GetValue(join)! < 0, "開いた直後の決定は受け付けない");
        Field("opened").SetValue(join, .3f);
        Call(join, "Decide");
        Check((float)Field("communication").GetValue(join)! == 0 && join.Busy, "確定時に通信演出を開始");
        Check(SongHistory.ActiveProfile == slot, "最初に入る人のデータを、今のデータにする");
        Field("cursor").SetValue(join, 2 - slot);
        Call(join, "Decide");
        Check(SongHistory.ActiveProfile == slot, "演出中の再決定は無効");
        Check(!join.Back() && join.Busy, "演出中の戻るは無効");
    }
    // ほかの人が使っているデータは選べない
    {
        LocalSession.Reset();
        var join = new PlayerJoin();
        join.Open(1, 1, new[] { 1 }, overlay: false);
        Field("opened").SetValue(join, .3f);
        Field("cursor").SetValue(join, 0);
        Call(join, "Decide");
        Check(!join.Busy && (string)Field("error").GetValue(join)! != "", "使用中のデータは断る");
    }
    // 未作成のデータへカーソルを移しても、作成や入力画面を始めない
    {
        LocalSession.Reset();
        var join = new PlayerJoin();
        join.Open(0, 0, Array.Empty<int>(), overlay: false);
        Field("opened").SetValue(join, .3f);
        Field("cursor").SetValue(join, 1);
        Call(join, "Move", 1);
        Check((int)Field("cursor").GetValue(join)! == 2, "未作成のデータ枠へ移動できる");
        Call(join, "Decide");
        Check(!join.Naming && !join.Busy, "選択移動と同じフレームの決定は受け付けない");
        Check(!PlayerDataStore.HasName(3), "選択しただけではデータを作らない");
        PlayerDataStore.Save(3, new NamePlateConfig { Name = "3番目" });
        Field("selectionChanged").SetValue(join, false);
        Call(join, "Decide");
        Check(join.Busy && SongHistory.ActiveProfile == 3, "次の入力で決定した場合は確定する");
    }
    LocalSession.Reset();
    // コンフィグの表示段位だけでは解禁しない。合格記録から、プレイヤー別に選ぶ。
    SongHistory.SelectProfile(1);
    Check(SongHistory.GetEarnedDanRanks(1).Count == 0, "コンフィグで付けた段位は獲得済みにしない");
    SongHistory.SaveDanRecord("earned-new/dan.json", new(true, SongClearType.FullCombo), 10);
    var earned = SongHistory.GetEarnedDanRanks(1);
    Check(earned.Count == 1 && earned[0] == new EarnedDanRank(10, true, 1), "金合格・フルコンの獲得状態を読む");
    SongHistory.SaveDanRecord("earned-new/dan.json", new(false, SongClearType.Cleared), 10);
    Check(SongHistory.GetEarnedDanRanks(1)[0] == earned[0], "低い合格で獲得状態を失わない");
    SongHistory.SaveDanRecord("another-year/dan.json", new(false, SongClearType.AllPerfect), 10);
    Check(SongHistory.GetEarnedDanRanks(1).Single() == new EarnedDanRank(10, true, 2), "同じ段位の別年度の記録は良い状態を集める");
    SongHistory.SaveDanRecord("failed/dan.json", new(true, SongClearType.None), 18);
    SongHistory.SaveDanRecord("gaiden/dan.json", new(true, SongClearType.AllPerfect), 19);
    Check(SongHistory.GetEarnedDanRanks(1).Count == 1, "未合格と外伝は通常段位の選択肢にしない");
    string legacyDan = Path.Combine(folder, "legacy-dan.json");
    File.WriteAllText(legacyDan, "{\"danIndex\":5}");
    SongHistory.SaveDanRecord(legacyDan, new(false, SongClearType.Cleared));
    Check(SongHistory.GetEarnedDanRanks(1).Any(r => r.Index == 5), "旧記録は残っているdan.jsonから番号を引き継ぐ");
    File.WriteAllText(legacyDan, "{\"danIndex\":\"bad\"}");
    Check(SongHistory.GetEarnedDanRanks(1).Count == 1, "不正な旧段位番号から五級を捏造しない");
    SongHistory.SelectProfile(2);
    Check(SongHistory.GetEarnedDanRanks(2).Count == 0, "他プレイヤーの段位を解禁しない");
    Check(SongHistory.GetEarnedDanRanks(1).Single().RankType == 2 && SongHistory.ActiveProfile == 2, "参照だけで使用中のデータを変えない");
    SongHistory.SelectProfile(1);
    Check(SongHistory.GetEarnedDanRanks(1).Single().Gold, "新しい段位番号は保存・再読込後も残る");

    SongHistory.SelectProfile(2);
    var courseForUnlock = new DanCourse { JsonPath = Path.Combine(folder, "removed-after-play/dan.json"), DanIndex = 5, Gauge = new(80, 100) };
    var resultForUnlock = new DanPlay(courseForUnlock) { Gauge = 90, AutoPlayed = true };
    resultForUnlock.Current.Great = 100; resultForUnlock.Current.Miss = 1;
    resultForUnlock.SaveRecord();
    Check(SongHistory.GetEarnedDanRanks(2).Count == 0, "オートでは段位を解禁しない");
    resultForUnlock.AutoPlayed = false; resultForUnlock.Quit = true; resultForUnlock.SaveRecord();
    Check(SongHistory.GetEarnedDanRanks(2).Count == 0, "途中終了では段位を解禁しない");
    resultForUnlock.Quit = false; resultForUnlock.Gauge = 0; resultForUnlock.SaveRecord();
    Check(SongHistory.GetEarnedDanRanks(2).Count == 0, "不合格では段位を解禁しない");
    resultForUnlock.Gauge = 90; resultForUnlock.SaveRecord();
    Check(SongHistory.GetEarnedDanRanks(2).Single() == new EarnedDanRank(5, false, 0), "実際の手動合格の保存経路から解禁");
    SongHistory.SelectProfile(1);

    LocalSession.Reset(); LocalSession.Join(0, 0); LocalSession.Profiles[0] = 1;
    var dressing = new DressingScene(); dressing.Enter();
    var choices = (System.Collections.IDictionary)typeof(DressingScene).GetField("rankChoices", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dressing)!;
    Check(((Array)choices[1]!).Length == 7, "獲得した金合格・虹までと非表示だけを選択肢にする");
    var draftType = typeof(DressingScene).GetNestedType("Draft", BindingFlags.NonPublic)!;
    var draft = Activator.CreateInstance(draftType, new object[] { 1 })!;
    var plateField = draftType.GetField("Plate")!;
    var dirty = draftType.GetProperty("Dirty")!;
    var draftPlate = (NamePlateConfig)plateField.GetValue(draft)!;
    string originalName = PlayerDataStore.DisplayName(1);
    draftPlate.Name = "着せ替えで変更";
    Check((bool)dirty.GetValue(draft)! && PlayerDataStore.DisplayName(1) == originalName, "名前変更は未保存として追跡、適用までは反映しない");
    draftType.GetMethod("Saved")!.Invoke(draft, null);
    draftPlate.Rank = "六段"; draftPlate.IsRankGold = true; draftPlate.RankType = 2;
    Check((bool)dirty.GetValue(draft)!, "段位・金合格・色の変更も未保存として追跡");
    var drafts = (System.Collections.IDictionary)typeof(DressingScene).GetField("drafts", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dressing)!;
    drafts[1] = draft;
    var apply = typeof(DressingScene).GetMethod("Apply", BindingFlags.NonPublic | BindingFlags.Instance)!;
    Check((bool)apply.Invoke(dressing, null)!, "着せ替えの適用に成功");
    var applied = PlayerDataStore.NamePlate(1);
    Check(applied.Name == "着せ替えで変更" && applied.Rank == "六段" && applied.IsRankGold && applied.RankType == 2, "名前と獲得状態を適用時に保存");
    Check(applied.Title == "称号テスト" && applied.Extra!["futureSetting"].GetInt32() == 123, "名前変更でも称号・未知の設定は保持");
    Check(!(bool)dirty.GetValue(draft)! && (float)typeof(DressingScene).GetField("appliedAge", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dressing)! == 0, "保存成功時だけ未保存を解除して通知を開始");
    var mode = new ModeSelectScene(); Game.ShouldExit = false; mode.OnBack();
    var waiting = typeof(SceneManager).GetField("waiting", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);
    Check(waiting is EntryScene && !Game.ShouldExit, "モードのEscは終了せずエントリーへ戻す");
    Console.WriteLine($"PASS: {passed} nameplate/profile/cosmetic/rank checks");
}
finally
{
    CharaBaker.Start(null, "");
    if (Directory.Exists(folder)) Directory.Delete(folder, true);
    if (existed) Directory.Move(backup, folder);
    PlayerDataStore.Reload();
}
