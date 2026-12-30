using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.Charts;

int passed = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    passed++;
}
var bestRecord = new SongBestRecord(SongClearType.None, 0, 0);
var update = bestRecord.Improve(SongClearType.Cleared, 700000, 2);
Check(update.IsNewBest && update.ClearImproved, "初クリアと自己ベスト");
bestRecord = update.After;
update = bestRecord.Improve(SongClearType.FullCombo, 650000, 1);
Check(!update.IsNewBest && update.ClearImproved, "スコアが低くてもフルコンに昇格");
Check(update.After.Score == 700000 && update.After.Rank == 2, "スコアとランクは下げない");
var totals = SongRecordSummary.From(new[] { update.After });
Check(totals.Cleared == 0 && totals.FullCombo == 1 && totals.DondaFullCombo == 0, "クリアからフルコンへ数を移す");
bestRecord = update.After;
update = bestRecord.Improve(SongClearType.AllPerfect, 800000, 4);
totals = SongRecordSummary.From(new[] { update.After });
Check(totals.Cleared == 0 && totals.FullCombo == 0 && totals.DondaFullCombo == 1, "ドンダフルとFCを重複させない");
Check(totals.Ranks.Sum() == 1 && totals.Ranks[3] == 1, "最高ランクだけ1つ数える");
bestRecord = update.After;
update = bestRecord.Improve(SongClearType.None, 850000, 5);
Check(update.IsNewBest && !update.ClearImproved && update.After.Clear == SongClearType.AllPerfect, "失敗でもスコアだけ更新できる");
bestRecord = update.After;
update = bestRecord.Improve(SongClearType.Cleared, 850000, 5);
Check(!update.IsNewBest && !update.ClearImproved && update.After == bestRecord, "同点では更新しない");
Check(bestRecord.Improve(SongClearType.None, 1, 0).After == bestRecord, "低い結果で記録を落とさない");
var anotherDifficulty = new SongBestRecord(SongClearType.Cleared, 1, 1);
totals = SongRecordSummary.From(new[] { bestRecord, anotherDifficulty });
Check(totals.Cleared == 1 && totals.DondaFullCombo == 1 && totals.Ranks.Sum() == 2, "難易度ごとの独立記録");
// ゲームと同じデータの場所を使い、前のファイルがあれば最後に戻す（Mac は書類/TakeTaiko。本物を触らないように run-checks.sh から流す）。
string historyPath = Path.Combine(ConfigManager.ConfigFolder, SongHistory.FileName);
var extraBackups = new Dictionary<string, byte[]?>();
foreach (int slot in new[] { 2, 3 })
{
    string path = SongHistory.ProfilePath(slot);
    extraBackups[path] = File.Exists(path) ? File.ReadAllBytes(path) : null;
}
byte[]? previous = File.Exists(historyPath) ? File.ReadAllBytes(historyPath) : null;
try
{
    Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);
    File.WriteAllText(historyPath, """
        {"Records":[
          {"Key":"test.tja","Course":0,"Clear":1,"Score":600000,"Rank":1},
          {"Key":"test.tja","Course":3,"Clear":1,"Score":700000,"Rank":2},
          {"Key":"test.tja","Course":4,"Clear":2,"Score":800000,"Rank":4}
        ]}
        """);
    var oni = SongHistory.GetSummary(CourseType.Oni);
    Check(oni.Cleared == 1 && oni.FullCombo == 1 && oni.Ranks.Sum() == 2, "おに・裏おにの集計");
    Check(ReferenceEquals(oni, SongHistory.GetSummary(CourseType.Edit)), "表裏は同じ集計パネル");
    Check(SongHistory.GetSummary(CourseType.Easy).Ranks.Sum() == 1, "かんたんは別に集計");
    Check(SongHistory.GetSummary(CourseType.Normal).Ranks.Sum() == 0, "未プレイの難易度は0");
    var saved = SongHistory.SaveRecord("test.tja", CourseType.Oni, SongClearType.AllPerfect, 900000, 6);
    oni = SongHistory.GetSummary(CourseType.Oni);
    Check(saved.Saved && oni.Cleared == 0 && oni.FullCombo == 1 && oni.DondaFullCombo == 1, "保存後に集計を更新し、王冠を移す");
    Check(oni.Ranks[1] == 0 && oni.Ranks[5] == 1, "前のランクの数も残さない");
    // 表示用の5集計を、実際に保存した難易度別記録から確認する。
    SongHistory.SaveRecord("test.tja", CourseType.Normal, SongClearType.Cleared, 1000, 1);
    SongHistory.SaveRecord("test.tja", CourseType.Hard, SongClearType.FullCombo, 2000, 2);
    var groupEasy = SongHistory.GetSummary(TakeTaikoSimulator.Configs.RecordGroup.Easy);
    var groupNormal = SongHistory.GetSummary(TakeTaikoSimulator.Configs.RecordGroup.Normal);
    var groupHard = SongHistory.GetSummary(TakeTaikoSimulator.Configs.RecordGroup.Hard);
    var groupOni = SongHistory.GetSummary(TakeTaikoSimulator.Configs.RecordGroup.Oni);
    var groupBoth = SongHistory.GetSummary(TakeTaikoSimulator.Configs.RecordGroup.OniAndUra);
    Check(groupEasy.Cleared == 1 && groupEasy.Ranks.Sum() == 1, "かんたんだけの集計");
    Check(groupNormal.Cleared == 1 && groupNormal.Ranks.Sum() == 1, "ふつうだけの集計");
    Check(groupHard.FullCombo == 1 && groupHard.Ranks.Sum() == 1, "むずかしいだけの集計");
    Check(groupOni.DondaFullCombo == 1 && groupOni.FullCombo == 0 && groupOni.Ranks.Sum() == 1, "おにだけに裏を混ぜない");
    Check(groupBoth.DondaFullCombo == 1 && groupBoth.FullCombo == 1 && groupBoth.Ranks.Sum() == 2, "おに＋裏は2譜面を合算");
    SongHistory.SaveRecord("test.tja", CourseType.Normal, SongClearType.AllPerfect, 5000, 3);
    Check(SongHistory.GetSummary(TakeTaikoSimulator.Configs.RecordGroup.Normal).DondaFullCombo == 1
        && SongHistory.GetSummary(TakeTaikoSimulator.Configs.RecordGroup.Normal).Cleared == 0, "保存後は5集計のキャッシュも更新");
    // 段位の条件ごとの自己ベスト：不合格でも残る。可・不可は少ない方、ほかは多い方。合格の印は付かない
    SongHistory.SaveDanBest("test/dan.json", [("Gauge", 100, false), ("Good", 146, true), ("Roll:0", 200, false)]);
    SongHistory.SaveDanBest("test/dan.json", [("Gauge", 60, false), ("Good", 180, true), ("Roll:0", 344, false)]);
    SongHistory.SelectProfile(SongHistory.ActiveProfile);   // 読み直しても残るか
    var danBest = SongHistory.GetDanBest("test/dan.json");
    Check(danBest?["Gauge"] == 100 && danBest["Good"] == 146 && danBest["Roll:0"] == 344, "段位の自己ベストは条件ごとに良い方");
    Check(SongHistory.GetDanRecord("test/dan.json") is { Gold: false, Combo: SongClearType.None }
        && SongHistory.GetEarnedDanRanks(SongHistory.ActiveProfile).Count == 0, "自己ベストだけでは合格にならない");
    // まだフォルダの無いデータ枠の初回保存。テスト前のフォルダは丸ごと戻す。
    string thirdFolder = Path.GetDirectoryName(SongHistory.ProfilePath(3))!;
    string thirdBackup = thirdFolder + ".record-check-" + Guid.NewGuid().ToString("N");
    bool hadThird = Directory.Exists(thirdFolder);
    if (hadThird) Directory.Move(thirdFolder, thirdBackup);
    try
    {
        SongHistory.SelectProfile(3);
        var initial = SongHistory.SaveRecord("fresh.tja", CourseType.Hard, SongClearType.FullCombo, 32100, 1);
        Check(initial.Saved && File.Exists(SongHistory.ProfilePath(3)), "新規データ枠のフォルダを作って保存");
        SongHistory.SelectProfile(1);
        Check(SongHistory.GetRecord(3, "fresh.tja", CourseType.Hard).Score == 32100 && SongHistory.ActiveProfile == 1, "他の枠の記録を参照しても操作中の枠を変えない");
    }
    finally
    {
        if (Directory.Exists(thirdFolder)) Directory.Delete(thirdFolder, true);
        if (hadThird) Directory.Move(thirdBackup, thirdFolder);
        SongHistory.SelectProfile(1);
    }
    foreach (string path in extraBackups.Keys)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");
    }
    SongHistory.SelectProfile(2);
    Check(SongHistory.GetSummary().Ranks.Sum() == 0, "新しい枠に他人の記録を混ぜない");
    SongHistory.SaveRecord("test.tja", CourseType.Oni, SongClearType.FullCombo, 300000, 1);
    Check(SongHistory.GetSummary(TakeTaikoSimulator.Configs.RecordGroup.Oni, 1).DondaFullCombo == 1
        && SongHistory.GetSummary(TakeTaikoSimulator.Configs.RecordGroup.Oni, 2).FullCombo == 1
        && SongHistory.ActiveProfile == 2, "左右の集計をデータ枠別に取得しても切り替えない");
    Check(SongHistory.GetRecord(1, "test.tja", CourseType.Oni).Score == 900000
        && SongHistory.GetRecord(2, "test.tja", CourseType.Oni).Score == 300000, "左右の自己ベストを混ぜない");
    SongHistory.ToggleFavorite("second.tja");
    SongHistory.AddPlayed("second.tja");
    Check(SongHistory.PreviewProfile(1).DondaFullCombo == 1 && SongHistory.ActiveProfile == 2, "プレビューしても操作中のプレイヤーは変わらない");
    SongHistory.SelectProfile(3);
    Check(SongHistory.GetSummary(CourseType.Oni).Ranks.Sum() == 0 && SongHistory.Favorites.Count == 0, "3枠目も独立");
    SongHistory.SelectProfile(2);
    Check(SongHistory.IsFavorite("second.tja") && SongHistory.Recent.Contains("second.tja"), "お気に入りと最近の曲も枠ごとに読み戻せる");
    SongHistory.SelectProfile(3);
    string good2 = SongHistory.ProfilePath(2) + ".good";
    File.Delete(good2);
    File.WriteAllText(SongHistory.ProfilePath(2), "broken json");
    try { SongHistory.SelectProfile(2); Check(false, "壊れた記録を選べてしまった"); }
    catch (System.Text.Json.JsonException) { Check(SongHistory.ActiveProfile == 3, "読めない記録では現在の枠を変えない"); }
    // 保存済みの2枠目を復元して、再読み込みも確認する。
    File.WriteAllText(SongHistory.ProfilePath(2), "{\"Records\":[{\"Key\":\"test.tja\",\"Course\":3,\"Clear\":2,\"Score\":300000,\"Rank\":1}]}");
    SongHistory.SelectProfile(2);
    Check(SongHistory.GetRecord("test.tja", CourseType.Oni).Score == 300000, "プレイヤー別のスコアを読み戻せる");
    // 12/22：控えがあれば、壊れた記録を戻す
    File.WriteAllText(good2, "{\"Records\":[{\"Key\":\"kept.tja\",\"Course\":3,\"Clear\":1,\"Score\":12345,\"Rank\":1}]}");
    File.WriteAllText(SongHistory.ProfilePath(2), "{\"Records\":[{\"Key\":\"te");
    SongHistory.SelectProfile(3);
    SongHistory.SelectProfile(2);
    Check(SongHistory.GetRecord("KEPT.tja", CourseType.Oni).Score == 12345, "壊れた記録を控えから戻す");
    Check(File.ReadAllText(SongHistory.ProfilePath(2)).Contains("kept.tja")
        && File.ReadAllText(SongHistory.ProfilePath(2) + ".bak").EndsWith("te"), "戻した記録を書き、壊れたほうも残す");
    SongHistory.SaveRecord("added.tja", CourseType.Hard, SongClearType.Cleared, 77, 1);
    Check(SongHistory.GetRecord("added.tja", CourseType.Hard).Score == 77 && SongHistory.GetRecord("added.tja", CourseType.Oni).Score == 0
        && SongHistory.GetRecord("kept.tja", CourseType.Oni).Score == 12345, "足した記録も、難易度ごとにすぐ引ける");
    SongHistory.ClearProfile(2, records: true, danRecords: false, favorites: false, recent: false);
    Check(!File.Exists(good2) && SongHistory.GetRecord("kept.tja", CourseType.Oni).Score == 0, "初期化した記録は控えからも消す");
    // 読めないまま遊んでも、元のファイルを空で上書きしない
    SongHistory.ClearProfile(2, true, true, true, true);   // 覚えている中身を捨てる
    File.WriteAllText(SongHistory.ProfilePath(2), "broken again");
    SongHistory.AddPlayed("x.tja");
    Check(File.ReadAllText(SongHistory.ProfilePath(2)) == "broken again"
        && !SongHistory.SaveRecord("x.tja", CourseType.Oni, SongClearType.Cleared, 1, 1).Saved, "読めなかった記録を上書きしない");
    File.Delete(SongHistory.ProfilePath(2) + ".bak");
    File.WriteAllText(SongHistory.ProfilePath(2), "{}");
    // 12/25：ゲストの記録は、ほかのデータを選んで戻っても残り（2人プレイのあと）、エントリーに戻ると消える
    SongHistory.SelectProfile(PlayerDataStore.GuestSlot);
    SongHistory.SaveRecord("guest.tja", CourseType.Oni, SongClearType.Cleared, 555, 1);
    SongHistory.SelectProfile(3);
    SongHistory.SelectProfile(PlayerDataStore.GuestSlot);
    Check(SongHistory.GetRecord("guest.tja", CourseType.Oni).Score == 555, "ゲストの記録が、2人プレイのあとも残る");
    PlayerSettings.Deactivate();
    Check(SongHistory.GetRecord("guest.tja", CourseType.Oni).Score == 0 && SongHistory.Recent.Count == 0, "エントリーに戻るとゲストの記録は消える");
    SongHistory.SelectProfile(2);
    // 設定：書きかけで切れたら控えから戻す。ほかのソフトが使っている間は、落ちずに、上書きもしない
    {
        var configs = TakeTaikoSimulator.Configs.ConfigManager.ConfigFolder;
        string gamePath = Path.Combine(configs, TakeTaikoSimulator.Configs.GameConfig.FileName);
        ConfigManager.LoadAll();
        ConfigManager.Game.AudioOffsetMs = 33;
        ConfigManager.SaveAll();
        ConfigManager.LoadAll();
        string text = File.ReadAllText(gamePath);
        File.WriteAllText(gamePath, text[..(text.Length / 2)]);
        ConfigManager.LoadAll();
        Check(ConfigManager.Game.AudioOffsetMs == 33 && File.ReadAllText(gamePath) == text, "壊れた設定を控えから戻す");
        using (var locked = new FileStream(gamePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            ConfigManager.LoadAll();
            Check(ConfigManager.Game.AudioOffsetMs == 33, "使用中の設定ファイルでも、控えで起動できる");
            ConfigManager.Game.AudioOffsetMs = 5;
            Check(!ConfigManager.SaveAll(), "保存できないことが分かる");
        }
        Check(File.ReadAllText(gamePath) == text, "読めなかった設定を上書きしない");
        ConfigManager.LoadAll();
    }
    SongHistory.SelectProfile(1);
    Check(SongHistory.GetRecord("test.tja", CourseType.Oni).Score == 900000, "従来の記録を1枠目として維持");
    Check(SongHistory.GetSummary(CourseType.Oni).DondaFullCombo == 1, "切り替え後の集計キャッシュも独立");
    bool invalid = false;
    try { SongHistory.SelectProfile(4); } catch (ArgumentOutOfRangeException) { invalid = true; }
    Check(invalid && SongHistory.ActiveProfile == 1, "4枠目は作らない");
}
finally
{
    foreach (var pair in extraBackups)
    {
        if (pair.Value == null) File.Delete(pair.Key);
        else File.WriteAllBytes(pair.Key, pair.Value);
    }
    if (previous == null) File.Delete(historyPath);
    else File.WriteAllBytes(historyPath, previous);
}
Console.WriteLine($"PASS: {passed} best-record checks");


// 画面やネイティブ音声なしで、参加・キー移行・設定の分離を確認する。
var sharedConfig = TakeTaikoSimulator.Configs.ConfigManager.Game;
LocalSession.Reset();
LocalSession.Join(0, 0, 1);
Check(LocalSession.Count == 1 && sharedConfig.LastProfile == 1, "前回のプレイヤーを保存");
LocalSession.MoveSide(0, 1);
Check(LocalSession.Controller == 1 && sharedConfig.LastSide == 1 && sharedConfig.LastKeySet == 0, "移動先とキーの組を保存");
LocalSession.Join(0, 1, 2);
Check(LocalSession.Count == 2 && sharedConfig.LastProfile == 1 && sharedConfig.LastSide == 1, "途中参加で前回のプレイヤーを上書きしない");
LocalSession.Reset();
LocalSession.Join(sharedConfig.LastSide, sharedConfig.LastKeySet, sharedConfig.LastProfile);
Check(LocalSession.Controller == 1 && LocalSession.Profiles[1] == 1 && LocalSession.KeySets[1] == 0, "爆速起動時の参加状態");
LocalSession.Reset();
LocalSession.Join(0, 0);
LocalSession.Join(1, 1);
bool invalidSide = false;
try { LocalSession.Join(2, 0); } catch (ArgumentOutOfRangeException) { invalidSide = true; }
Check(invalidSide && TakeTaikoSimulator.Scenes.LocalSession.Count == 2, "不正な側を参加させない");
var localOptions = TakeTaikoSimulator.Scenes.LocalSession.Options;
Check(!ReferenceEquals(localOptions[0], localOptions[1]) && !ReferenceEquals(localOptions[0], sharedConfig), "両側のオプションを共有しない");
localOptions[0].HiSpeed = 1.5f;
localOptions[1].HiSpeed = 2.5f;
float sharedSpeed = sharedConfig.HiSpeed;
TakeTaikoSimulator.Scenes.LocalSession.WithOptions(1, () =>
{
    Check(TakeTaikoSimulator.Configs.ConfigManager.Game.HiSpeed == 2.5f && TakeTaikoSimulator.Scenes.LocalSession.MenuPlayer == 1, "2P更新中は2Pの設定と入力");
    TakeTaikoSimulator.Scenes.LocalSession.WithOptions(0, () => Check(TakeTaikoSimulator.Configs.ConfigManager.Game.HiSpeed == 1.5f, "入れ子でも側別設定を使う"));
    Check(TakeTaikoSimulator.Configs.ConfigManager.Game.HiSpeed == 2.5f, "入れ子を抜けると外側へ戻る");
});
Check(sharedConfig.HiSpeed == sharedSpeed && TakeTaikoSimulator.Scenes.LocalSession.OptionsContext == null, "画面更新後は共通設定へ戻す");
try { TakeTaikoSimulator.Scenes.LocalSession.WithOptions(0, () => throw new InvalidOperationException()); } catch (InvalidOperationException) { }
Check(sharedConfig.HiSpeed == sharedSpeed && TakeTaikoSimulator.Scenes.LocalSession.OptionsContext == null && TakeTaikoSimulator.Scenes.LocalSession.InputOverride == null, "例外が起きても共通設定と入力を復元");
int sharedOffset = sharedConfig.AudioOffsetMs;
sharedConfig.AudioOffsetMs = 37;
TakeTaikoSimulator.Scenes.LocalSession.WithOptions(1, () => Check(TakeTaikoSimulator.Configs.ConfigManager.Game.AudioOffsetMs == 37, "エントリー後の共通オフセット変更も反映"));
sharedConfig.AudioOffsetMs = sharedOffset;
var oldKeys = System.Text.Json.JsonSerializer.Deserialize("""
{"DrumKeys":{"LeftKa":[68],"LeftDon":[70],"RightDon":[74],"RightKa":[75]}}
""", KeyCheckContext.Default.KeyConfig)!;
oldKeys.Fix();
Check(!oldKeys.NeedsSetup() && oldKeys.DrumKeys.Count == 8, "旧1P設定を保ちセットアップを強制しない");
Check(oldKeys.DrumKeys[TakeTaikoSimulator.Configs.DrumPart.P2LeftKa].Count == 0, "旧ファイルの未定義の2Pキーは空のまま");
Check(!oldKeys.TryAddDrumKey(TakeTaikoSimulator.Configs.DrumPart.P2LeftDon, Raylib_cs.KeyboardKey.F, out _), "両側で同じキーの登録を拒否");
Check(oldKeys.TryReplaceDrumKey(TakeTaikoSimulator.Configs.DrumPart.P2LeftDon, Raylib_cs.KeyboardKey.B, out _), "2P独立キーを登録できる");
string keyJson = System.Text.Json.JsonSerializer.Serialize(oldKeys, KeyCheckContext.Default.KeyConfig);
var restored = System.Text.Json.JsonSerializer.Deserialize(keyJson, KeyCheckContext.Default.KeyConfig)!;
restored.Fix();
Check(restored.DrumKeys[TakeTaikoSimulator.Configs.DrumPart.P2LeftDon].Single() == Raylib_cs.KeyboardKey.B, "2PキーをJSONで往復保存できる");
var defaults = new TakeTaikoSimulator.Configs.KeyConfig();
Check(defaults.DrumKeys.Values.All(keys => keys.Count == 0), "登録前の1P・2Pキーは空");
Check(!oldKeys.TryReplaceDrumKey(TakeTaikoSimulator.Configs.DrumPart.P2LeftDon, Raylib_cs.KeyboardKey.F, out _)
    && oldKeys.DrumKeys[TakeTaikoSimulator.Configs.DrumPart.P2LeftDon].Single() == Raylib_cs.KeyboardKey.B, "衝突で変更を拒否しても元のキーを残す");
Check(TakeTaikoSimulator.Configs.ConfigManager.Copy(oldKeys).DrumKeys[TakeTaikoSimulator.Configs.DrumPart.P2LeftDon].Single() == Raylib_cs.KeyboardKey.B, "本番AOT用JSONでも2Pキーを往復できる");
oldKeys.DrumKeys[TakeTaikoSimulator.Configs.DrumPart.LeftKa] = new() { Raylib_cs.KeyboardKey.C };
oldKeys.Fix();
Check(oldKeys.DrumKeys[TakeTaikoSimulator.Configs.DrumPart.LeftKa].Contains(Raylib_cs.KeyboardKey.C)
    && oldKeys.DrumKeys[TakeTaikoSimulator.Configs.DrumPart.P2LeftKa].Count == 0, "旧1Pのキーを2P初期値で奪わない");
foreach (var group in Enum.GetValues<TakeTaikoSimulator.Configs.RecordGroup>())
{
    var settings = new TakeTaikoSimulator.Configs.GameConfig { RecordGroup = group };
    Check(TakeTaikoSimulator.Configs.ConfigManager.Copy(settings).RecordGroup == group, "集計設定をAOT用JSONで往復できる：" + group);
}
var invalidGroupConfig = new TakeTaikoSimulator.Configs.GameConfig { RecordGroup = (TakeTaikoSimulator.Configs.RecordGroup)99 };
invalidGroupConfig.Fix();
Check(invalidGroupConfig.RecordGroup == TakeTaikoSimulator.Configs.RecordGroup.OniAndUra, "未知の集計設定は従来の表裏合算へ戻す");
// BASSを呼ばず、実際のBGM制御を偽の再生先で動かす。
var musicLoads = new List<string>();
var musicTracks = new List<FakeMenuBgm>();
using (var music = new TakeTaikoSimulator.Audio.MenuBgmPlayer(file =>
{
    musicLoads.Add(file);
    if (file == "missing.ogg") return null;
    var track = new FakeMenuBgm(); musicTracks.Add(track); return track;
}))
{
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.EntryFile, 1, 1, false, .8f, .016f);
    var entryMusic = musicTracks.Last();
    Check(entryMusic.Plays == 1 && entryMusic.Loop && entryMusic.Volume == .8f, "エントリーBGMをループ再生");
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.EntryFile, 1, 1, false, .7f, 5);
    Check(musicLoads.Count == 1 && entryMusic.Plays == 1 && entryMusic.Stops == 0, "モード選択へ移っても同じBGMを読み直し・停止・巻き戻ししない");
    entryMusic.IsPlaying = false;
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.EntryFile, 1, 1, false, .7f, .016f);
    Check(entryMusic.Plays == 2 && entryMusic.LastPositionMs == 0, "停止したエントリーBGMを再開する");
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.SongSelectFile, 1, 1, false, .6f, .016f, 4060);
    var selectMusic = musicTracks.Last();
    Check(entryMusic.Disposes == 1 && selectMusic.Plays == 1 && !selectMusic.Loop, "選曲へ移ったらエントリーBGMを片付けて選曲BGMへ");
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.SongSelectFile, 1, 1, false, .6f, 3.1f, 4060);
    Check(selectMusic.Plays == 1, "選曲ジングルが終わっても測定周期までは繰り返さない");
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.SongSelectFile, 1, 1, false, .6f, 1, 4060);
    Check(selectMusic.Plays == 2, "選曲BGMは約4.06秒周期で繰り返す");
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.SongSelectFile, 1, 1, true, .6f, .016f, 4060);
    Check(selectMusic.Stops == 1 && selectMusic.Volume == 0, "曲のプレビュー中はBGMを止める");
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.SongSelectFile, 1, 1, true, .6f, 10, 4060);
    Check(selectMusic.Plays == 2 && selectMusic.Stops == 1, "プレビュー中にBGMを繰り返さない");
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.SongSelectFile, 1, 1, false, .4f, .016f, 4060);
    Check(selectMusic.Plays == 3 && selectMusic.Volume == .4f && musicLoads.Count == 2, "戻るにカーソルが乗ったら選曲BGMを頭から再開し再読込しない");
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.SongSelectFile, 2, 1, false, .4f, .016f, 4060);
    Check(selectMusic.Disposes == 1 && musicLoads.Count == 3, "スキン変更で現在のBGMを差し替える");
    var oldDeviceMusic = musicTracks.Last();
    music.Update(TakeTaikoSimulator.Audio.MenuBgm.SongSelectFile, 2, 2, false, .4f, .016f, 4060);
    Check(oldDeviceMusic.Disposes == 0 && musicLoads.Count == 4, "音の再初期化後は古いハンドルに触らず読み直す");
    var currentDeviceMusic = musicTracks.Last();
    music.Update(null, 2, 2, false, .4f, .016f);
    Check(currentDeviceMusic.Disposes == 1, "演奏やリザルトではメニューBGMを終了");
    music.Update("missing.ogg", 2, 2, false, .4f, .016f);
    int attempts = musicLoads.Count;
    music.Update("missing.ogg", 2, 2, false, .4f, 5);
    Check(musicLoads.Count == attempts, "無いBGMを毎フレーム読み直さない");
    music.Update("missing.ogg", 3, 2, false, .4f, .016f);
    Check(musicLoads.Count == attempts + 1, "スキン変更後は無かったBGMも再確認");
}
using (var introMusic = new TakeTaikoSimulator.Audio.MenuBgmPlayer(_ => { var t = new FakeMenuBgm(); musicTracks.Add(t); return t; }))
{
    introMusic.Update("select.ogg", 1, 1, false, 1, .016f, introMs: 1000);
    var track = musicTracks.Last();
    track.IsPlaying = false;
    introMusic.Update("select.ogg", 1, 1, false, 1, .2f, introMs: 1000);
    Check(track.Plays == 2 && track.LastPositionMs == 1000, "途中停止したBGMはイントロ後から繰り返す");
}
using (var mutedMusic = new TakeTaikoSimulator.Audio.MenuBgmPlayer(_ => { var t = new FakeMenuBgm(); musicTracks.Add(t); return t; }))
{
    mutedMusic.Update("select.ogg", 1, 1, true, 1, .016f, 4060);
    var track = musicTracks.Last();
    Check(track.Plays == 0 && track.Volume == 0, "プレビューから入った画面でBGMを一瞬鳴らさない");
    mutedMusic.Update("select.ogg", 1, 1, false, 1, .016f, 4060);
    Check(track.Plays == 1, "最初は消音だったBGMも戻るで再生できる");
}
var previewState = new TakeTaikoSimulator.Audio.SongPreview();
previewState.Request("no-such-chart-for-menu-check.tja", true);
Check(previewState.HasPlaybackRequest, "曲の読み込み待ちではBGMを鳴らさない");
previewState.Request(null, false);
Check(!previewState.HasPlaybackRequest, "戻るへの移動でプレビュー要求を解除しBGMへ戻す");
previewState.Request("no-such-chart-for-menu-check.tja", true);
for (int i = 0; i < 1000 && previewState.HasPlaybackRequest; i++)
{
    previewState.Update(.2f);
    await Task.Delay(1);
}
Check(!previewState.HasPlaybackRequest, "読めないプレビューでBGMを消したままにしない");
previewState.Dispose();
// リプレイのファイル（12/29）
{
    var replay = new ReplayData
    {
        Title = "曲名 ☆", Key = "曲/a.tja", ChartHash = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray(), Course = CourseType.Edit, Level = 10,
        PlayedAt = new DateTime(2026, 12, 29, 15, 26, 1, 234), Profile = 2, Player = "たけらい", Score = 997170, Good = 612, Ok = 6, Bad = 0, Roll = 48, MaxCombo = 618,
        Result = PlayResult.FullCombo, Before = new SongBestRecord(SongClearType.Cleared, 900000, 5), PlaySpeed = 1.1, HiSpeed = 2.5f, Doron = true,
        Random = NoteRandom.Kimagure, IsKa = [true, false, true],
        Hits = [new(DrumPart.LeftDon, 1000.1, 1000.1), new(DrumPart.RightKa, 1234.5678901234, 1250.25)],
    };
    using var file = new MemoryStream();
    replay.Write(file);
    file.Position = 0;
    ReplayData back = ReplayData.Read(file);
    Check(back.Title == replay.Title && back.Player == replay.Player && back.PlayedAt == replay.PlayedAt && back.Before == replay.Before
        && back.Course == replay.Course && back.PlaySpeed == replay.PlaySpeed && back.HiSpeed == replay.HiSpeed && back.Doron && !back.Abekobe
        && back.Random == replay.Random && back.ChartHash.SequenceEqual(replay.ChartHash), "リプレイの見出しが同じに戻る");
    Check(back.Hits.SequenceEqual(replay.Hits) && back.IsKa.SequenceEqual(replay.IsKa), "リプレイの打が1つも変わらない");
    byte[] bytes = file.ToArray();
    bytes[ReplayData.ProtectedOffset] = 1;
    Check(ReplayData.Read(new MemoryStream(bytes), body: false).Protected, "保護の印は決まった場所の1バイト");
    foreach (byte[] broken in new[] { [], bytes[..20], bytes[..^12], "これはリプレイではない"u8.ToArray() })
    {
        bool refused = false;
        try { ReplayData.Read(new MemoryStream(broken)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { refused = true; }
        Check(refused, "こわれたリプレイは読まない");
    }
}
// 自動スクショ：4つの設定は、それぞれ自分の条件だけを見る
{
    SongRecordUpdate Update(long before, long now) => new SongBestRecord(SongClearType.Cleared, before, 1).Improve(SongClearType.Cleared, now, 1) with { Saved = true };
    bool Shot(bool best, bool full, bool donda, bool every, PlayResult result, SongRecordUpdate? update = null, bool fair = true) => ResultScene.WantsShot(
        new GameConfig { ResultShotBest = best, ResultShotFullCombo = full, ResultShotDonda = donda, ResultShotEvery = every },
        new PlayResultData { Result = result, RecordUpdate = update, Fair = fair });
    var up = Update(700000, 800000);
    Check(Shot(true, false, false, false, PlayResult.Clear, up), "自己ベスト更新で撮る");
    Check(!Shot(true, false, false, false, PlayResult.Clear, Update(0, 800000)) && !Shot(true, false, false, false, PlayResult.Clear, Update(900000, 800000)), "初めて・更新なしは撮らない");
    Check(!Shot(false, true, true, false, PlayResult.Clear, up), "自己ベストがオフなら、更新しても撮らない");
    Check(Shot(false, true, false, false, PlayResult.FullCombo) && !Shot(false, true, false, false, PlayResult.DondaFullCombo), "フルコンボだけ");
    Check(Shot(false, false, true, false, PlayResult.DondaFullCombo) && !Shot(false, false, true, false, PlayResult.FullCombo), "ドンダフルコンボだけ");
    Check(!Shot(false, true, true, false, PlayResult.FullCombo, fair: false) && !Shot(false, true, true, false, PlayResult.DondaFullCombo, fair: false), "オート・遅い演奏のフルコンボは撮らない");
    Check(Shot(false, false, false, true, PlayResult.Failed, fair: false) && !Shot(false, false, false, false, PlayResult.DondaFullCombo, up), "すべて・全部オフ");
}
Console.WriteLine($"PASS: {passed} total record/local-player checks");

[System.Text.Json.Serialization.JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(TakeTaikoSimulator.Configs.KeyConfig))]
internal partial class KeyCheckContext : System.Text.Json.Serialization.JsonSerializerContext { }
