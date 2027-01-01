using System.Text.Json;
using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Charts
{
    // 遊んだ曲とお気に入りの記録(Config フォルダの SongHistory.json に保存する)
    // 曲は「Songs フォルダから見た .tja の場所」(SongEntry.Key)で覚える
    public static class SongHistory
    {
        public const string FileName = "SongHistory.json";

        // 「最近遊んだ曲」に残す数
        public const int RecentMax = 30;

        private static SongHistoryFile? data;
        private static SongRecordSummary? summary;
        private static readonly Dictionary<int, SongRecordSummary> courseSummaries = new();

        private static readonly Dictionary<int, SongHistoryFile> profileViews = new();
        private static readonly Dictionary<(int Profile, RecordGroup Group), SongRecordSummary> groupSummaries = new();

        private static void InvalidateGroups(int slot)
        {
            foreach (var key in groupSummaries.Keys.Where(k => k.Profile == slot).ToArray()) groupSummaries.Remove(key);
        }

        private static SongHistoryFile ProfileView(int slot)
        {
            if (slot == ActiveProfile) return Data;
            if (!profileViews.TryGetValue(slot, out var file)) profileViews[slot] = file = ReadProfile(slot);
            return file;
        }

        public static int ActiveProfile { get; private set; } = 1;
        public static string ProfileName(int slot) => PlayerDataStore.DisplayName(slot);
        /// <summary>今のデータがゲストか（記録は残さない。Configs/PlayerDataStore.cs）</summary>
        public static bool IsGuest => PlayerDataStore.IsGuest(ActiveProfile);
        public static string ProfilePath(int slot)
        {
            if (PlayerDataStore.IsGuest(slot)) throw new InvalidOperationException("ゲストには記録のファイルがありません");
            if (slot < 1 || slot > 3) throw new ArgumentOutOfRangeException(nameof(slot));
            // 1枠目は従来の保存先を使う。移動や上書きなしで記録を引き継ぐ。
            return slot == 1 ? Path.Combine(ConfigManager.ConfigFolder, FileName)
                : Path.Combine(ConfigManager.ConfigFolder, "PlayerData", slot.ToString(), FileName);
        }
        private static string FilePath => ProfilePath(ActiveProfile);

        // ゲストの記録（遊んでいる間だけ）。2人プレイのあと、データを選び直しても消えないように、ここで持つ（12/25）
        private static SongHistoryFile? guest;

        /// <summary>エントリーに戻ったとき：ゲストの記録を忘れる（PlayerSettings.Deactivate から）</summary>
        public static void ForgetGuest()
        {
            guest = null;
            profileViews.Remove(PlayerDataStore.GuestSlot);
            InvalidateGroups(PlayerDataStore.GuestSlot);
            if (!IsGuest) return;
            data = null;
            summary = null;
            courseSummaries.Clear();
        }

        private static SongHistoryFile ReadProfile(int slot)
        {
            if (PlayerDataStore.IsGuest(slot)) return guest ??= new SongHistoryFile();   // ゲスト：ファイルは無い。遊んでいる間だけ覚える
            string path = ProfilePath(slot);
            if (!File.Exists(path)) return new SongHistoryFile();
            string text = SafeFile.Read(path);
            SongHistoryFile loaded;
            try { loaded = Parse(text); }
            catch (JsonException) when (ReadGood(path) is { } good)
            {
                // 壊れていたら、前に起動したときの控えから戻す。壊れたほうは .bak に残す（12/22）
                if (!SafeFile.ReadOnly) File.Copy(path, SafeFile.BrokenPath(path), overwrite: true);
                SafeFile.Write(path, good.Text, flush: true);
                SafeFile.Tell($"データ{slot} の記録ファイルが破損していたため、前回起動時のバックアップから復元しました");
                return good.File;
            }
            // 控えは、1回の起動で1つ。記録が空のときは作らない（前の控えを空で消さないように）
            if ((loaded.Records.Count > 0 || loaded.DanRecords.Count > 0) && kept.Add(slot)) SafeFile.KeepGood(path, text);
            return loaded;
        }

        private static readonly HashSet<int> kept = new();   // この起動で控えを作ったデータ

        private static (string Text, SongHistoryFile File)? ReadGood(string path)
        {
            try
            {
                if (!File.Exists(SafeFile.GoodPath(path))) return null;
                string text = SafeFile.Read(SafeFile.GoodPath(path));
                return (text, Parse(text));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Console.WriteLine($"[History] 記録の控えも読めませんでした: {ex.Message}");
                return null;
            }
        }

        private static SongHistoryFile Parse(string text)
        {
            var loaded = JsonSerializer.Deserialize(text, AppJsonContext.Default.SongHistoryFile)
                ?? throw new JsonException("プレイヤーの記録が空です");
            if (loaded.Records == null || loaded.DanRecords == null || loaded.Recent == null || loaded.Favorites == null
                || loaded.Records.Any(e => e == null) || loaded.DanRecords.Any(e => e == null))
                throw new JsonException("プレイヤーの記録の形式が不正です");
            loaded.AddedPlays ??= new();
            loaded.AddedPlays.RemoveAll(e => e?.Key == null);
            return loaded;
        }

        public static void SelectProfile(int slot)
        {
            // 読み取りに失敗したら、現在のプレイヤーも記録も変えない。
            SongHistoryFile loaded = ReadProfile(slot);
            ActiveProfile = slot;
            data = loaded;
            loadFailed = false;
            profileViews[slot] = loaded;
            InvalidateGroups(slot);
            summary = null;
            courseSummaries.Clear();
        }

        public static SongRecordSummary PreviewProfile(int slot, RecordGroup group = RecordGroup.OniAndUra)
        {
            var file = ReadProfile(slot);
            profileViews[slot] = file;
            InvalidateGroups(slot);
            return Summarize(file, group);
        }

        private static SongRecordSummary Summarize(SongHistoryFile file, RecordGroup group) => SongRecordSummary.From(
            file.Records.Where(e => group == RecordGroup.OniAndUra ? e.Course is 3 or 4 : e.Course == (int)group)
                .Select(e => new SongBestRecord((SongClearType)e.Clear, e.Score, e.Rank)));

        public static SongRecordSummary GetSummary(RecordGroup group, int? profile = null)
        {
            int slot = profile ?? ActiveProfile;
            if (!groupSummaries.TryGetValue((slot, group), out var result))
                groupSummaries[(slot, group)] = result = Summarize(ProfileView(slot), group);
            return result;
        }

        public static (SongClearType Clear, long Score, int Rank) GetRecord(int profile, string key, CourseType course)
        {
            var entry = ProfileView(profile).Find(key, course);
            return entry == null ? (SongClearType.None, 0L, 0) : ((SongClearType)entry.Clear, entry.Score, entry.Rank);
        }

        private static SongHistoryFile Data => data ??= Load();

        // 最近遊んだ曲(新しい順)
        public static IReadOnlyList<string> Recent => Data.Recent;

        // お気に入りか
        public static bool IsFavorite(string key) => Data.Favorites.Contains(key, StringComparer.OrdinalIgnoreCase);

        // お気に入り(入れた順)
        public static IReadOnlyList<string> Favorites => Data.Favorites;

        // 遊んだ曲を記録する(一番上に入れる。同じ曲が前にあったら消す)
        //   added：曲を開くところを通らないときだけ、SongEntry.AddedStamp を渡して、開いた回数にも数える（ルームで受け取った曲・2人プレイの相手）
        public static void AddPlayed(string key, long added = 0)
        {
            SongHistoryFile file = Data;
            file.Recent.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            file.Recent.Insert(0, key);
            if (file.Recent.Count > RecentMax) file.Recent.RemoveRange(RecentMax, file.Recent.Count - RecentMax);
            if (added > 0) CountAddedOpen(file, key, added);
            Save();
        }

        // ===== 「最近追加された曲」は、3回開いたら外す。NEW の印は、1回開いたら消す =====
        //   11/27 たけらい「最近追加された曲は３プレーしたらリセットしよ」→ 12/22「最近追加した曲は3回開いたら消えるようにしたい」
        //   NEW は 12/22「その曲を選んだらそのあとはもう表示消すか」
        //   （遊んだ回数ではなく、難易度をえらぶ画面を開いた回数。前に数えた分はそのまま引きつぐ）
        //   曲ごとに「何回開いたか」と「追加の目印」（SongEntry.AddedStamp）を覚える。目印が変わったら、また 0回から数える
        public const int AddedPlayLimit = 3;
        private const int AddedPlaysMax = 1000;   // 覚えておく曲の数（古いものから消す）

        /// <summary>曲を開いた（難易度をえらぶ画面へ行った）</summary>
        public static void CountOpened(string key, long added)
        {
            if (added <= 0 || !ShowInAdded(key, added)) return;
            CountAddedOpen(Data, key, added);
            Save();
        }

        private static void CountAddedOpen(SongHistoryFile file, string key, long writeTime)
        {
            AddedPlayEntry? entry = file.AddedPlays.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
            if (entry == null || entry.WriteTime != writeTime)
            {
                if (entry != null) file.AddedPlays.Remove(entry);
                entry = new AddedPlayEntry { Key = key, WriteTime = writeTime };
                file.AddedPlays.Add(entry);
            }
            entry.Count++;
            if (file.AddedPlays.Count > AddedPlaysMax) file.AddedPlays.RemoveRange(0, file.AddedPlays.Count - AddedPlaysMax);
        }

        /// <summary>「最近追加された曲」に出すか（今の .tja のまま、もう 3回開いていたら出さない）</summary>
        public static bool ShowInAdded(string key, long added) => OpenedCount(key, added) < AddedPlayLimit;

        /// <summary>追加されてから何回開いたか（NEW の印は 0 のときだけ）</summary>
        public static int OpenedCount(string key, long added)
        {
            AddedPlayEntry? entry = Data.AddedPlays.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
            return entry == null || entry.WriteTime != added ? 0 : entry.Count;
        }

        // お気に入りを切り替える。切り替えたあとの状態を返す(true = お気に入りに入った)
        public static bool ToggleFavorite(string key)
        {
            SongHistoryFile file = Data;
            int removed = file.Favorites.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) file.Favorites.Add(key);
            Save();
            return removed == 0;
        }

        // ===== クリア記録 =====
        //   段位の解禁条件(requirements.json の songClear / songScore / songRank / danClear)を
        //   判定するのに要る。曲は「ファイル＋難易度」ごと、段位は dan.json ごとに、一番良い記録だけ残す。

        /// <summary>フルパスを記録のキー(Songs フォルダからの相対パス)にする。
        /// Songs の外のファイルは、そのままのパスをキーにする</summary>
        public static string KeyFor(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return "";
            try
            {
                string relative = Path.GetRelativePath(SongList.SongsFolder, fullPath);
                return relative.StartsWith("..", StringComparison.Ordinal) ? fullPath : relative;
            }
            catch
            {
                return fullPath;
            }
        }

        /// <summary>曲1つの記録。遊んだことがなければ全部 0</summary>
        public static (SongClearType Clear, long Score, int Rank) GetRecord(string key, CourseType course)
        {
            SongRecordEntry? e = FindRecord(key, course);
            return e == null ? (SongClearType.None, 0L, 0) : ((SongClearType)e.Clear, e.Score, e.Rank);
        }

        /// <summary>曲1つの記録を残す。前の記録より良いところだけ上書きする</summary>
        public static SongRecordUpdate SaveRecord(string key, CourseType course, SongClearType clear, long score, int rank)
        {
            if (string.IsNullOrWhiteSpace(key)) return default;
            SongRecordEntry? e = FindRecord(key, course);
            bool created = e == null;
            if (e == null)
            {
                e = new SongRecordEntry { Key = key, Course = (int)course };
                Data.Records.Add(e);
            }
            var before = new SongBestRecord((SongClearType)e.Clear, e.Score, e.Rank);
            SongRecordUpdate update = before.Improve(clear, score, rank);
            e.Clear = (int)update.After.Clear;
            e.Score = update.After.Score;
            e.Rank = update.After.Rank;
            bool saved = Save();
            summary = null;
            courseSummaries.Clear();
            InvalidateGroups(ActiveProfile);
            if (!saved)
            {
                // 保存できなかったときは、次に遊んだとき再挑戦できるようにメモリ上も戻す。
                if (created) Data.Records.Remove(e);
                else { e.Clear = (int)before.Clear; e.Score = before.Score; e.Rank = before.Rank; }
            }
            return update with { Saved = saved };
        }

        /// <summary>今のプレイヤーの、曲の記録を全部（「おすすめ曲」の実力を測るのに使う）</summary>
        public static IEnumerable<(string Key, CourseType Course, SongClearType Clear)> AllRecords() =>
            Data.Records.Where(e => e.Key != null).Select(e => (e.Key, (CourseType)e.Course, (SongClearType)e.Clear));

        /// <summary>その日の「おすすめ曲」。まだ選んでいなければ null</summary>
        public static List<ChallengePick>? GetChallenge(string day) =>
            Data.Challenge is { Songs: { Count: > 0 } songs } saved && saved.Day == day
                ? songs.Where(s => s?.Key != null).Select(s => new ChallengePick(s.Key, (CourseType)s.Course, s.Above, s.Odds)).ToList() : null;

        public static void SetChallenge(string day, IEnumerable<ChallengePick> picks)
        {
            Data.Challenge = new ChallengeDay { Day = day, Songs = picks.Select(p => new ChallengeEntry { Key = p.Key, Course = (int)p.Course, Above = p.Above, Odds = p.Odds }).ToList() };
            Save();
        }

        public static bool HasRecord(string key, CourseType course) => FindRecord(key, course) != null;

        // 保存済みの最高記録から数え直すので、昇格時に旧状態が残ったり重複加算されたりしない。
        public static SongRecordSummary GetSummary() => summary ??= SongRecordSummary.From(
            Data.Records.Select(e => new SongBestRecord((SongClearType)e.Clear, e.Score, e.Rank)));

        // おに・裏おには、お手本の2つの印が付いたパネルでまとめて数える。
        public static SongRecordSummary GetSummary(CourseType course)
        {
            int group = Math.Clamp((int)course, 0, 3);
            if (!courseSummaries.TryGetValue(group, out SongRecordSummary? result))
            {
                result = SongRecordSummary.From(Data.Records
                    .Where(e => group == 3 ? e.Course == 3 || e.Course == 4 : e.Course == group)
                    .Select(e => new SongBestRecord((SongClearType)e.Clear, e.Score, e.Rank)));
                courseSummaries[group] = result;
            }
            return result;
        }

        /// <summary>段位1つの記録。挑戦したことがなければ「不合格でも何でもない」が返る</summary>
        public static DanClearRecord GetDanRecord(string key)
        {
            DanRecordEntry? e = Data.DanRecords.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
            return e == null ? new DanClearRecord(false, SongClearType.None) : new DanClearRecord(e.Gold, (SongClearType)e.Combo);
        }

        // 表示用のコンフィグではなく、そのプレイヤーが合格した記録だけを選択肢にする。
        public static IReadOnlyList<EarnedDanRank> GetEarnedDanRanks(int profile)
        {
            var ranks = new Dictionary<int, EarnedDanRank>();
            foreach (var entry in ProfileView(profile).DanRecords)
            {
                if (entry.Combo < (int)SongClearType.Cleared || entry.Combo > (int)SongClearType.AllPerfect) continue;
                int index = entry.DanIndex;
                // 古い記録には番号が無い。同じdan.jsonが残っていれば、その番号だけを読む。
                if (index == -1)
                {
                    try
                    {
                        string path = Path.IsPathRooted(entry.Key) ? entry.Key : Path.Combine(SongList.SongsFolder, entry.Key);
                        using var doc = JsonDocument.Parse(File.ReadAllText(path));
                        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("danIndex", out var value)
                            || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out index)) continue;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                    { continue; }
                }
                if (index is < 0 or > 18) continue;
                int type = entry.Combo == (int)SongClearType.AllPerfect ? 2 : entry.Combo == (int)SongClearType.FullCombo ? 1 : 0;
                if (ranks.TryGetValue(index, out var old)) ranks[index] = new(index, old.Gold || entry.Gold, Math.Max(old.RankType, type));
                else ranks[index] = new(index, entry.Gold, type);
            }
            return ranks.Values.OrderBy(r => r.Index).ToArray();
        }

        /// <summary>段位1つの記録を残す。金かどうかとコンボの種別を、それぞれ良い方で上書きする</summary>
        public static void SaveDanRecord(string key, DanClearRecord record, int danIndex = -1)
        {
            if (key.Length == 0) return;
            DanRecordEntry? e = Data.DanRecords.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
            if (e == null)
            {
                e = new DanRecordEntry { Key = key };
                Data.DanRecords.Add(e);
            }
            e.Gold |= record.Gold;
            e.Combo = Math.Max(e.Combo, (int)record.Combo);
            if (danIndex is >= 0 and <= 19) e.DanIndex = danIndex;
            Save();
        }

        /// <summary>段位の、条件ごとの自己ベスト。最後まで受けたことがなければ null</summary>
        public static IReadOnlyDictionary<string, long>? GetDanBest(string key) =>
            Data.DanRecords.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase))?.Best;

        /// <summary>条件ごとに、良い方（可・不可は少ない方、ほかは多い方）だけ上書きする。不合格でも残す</summary>
        public static void SaveDanBest(string key, IEnumerable<(string Key, long Value, bool Less)> values)
        {
            if (key.Length == 0) return;
            DanRecordEntry? e = Data.DanRecords.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
            if (e == null)
            {
                e = new DanRecordEntry { Key = key };
                Data.DanRecords.Add(e);
            }
            e.Best ??= new();
            foreach (var (name, value, less) in values)
                if (!e.Best.TryGetValue(name, out long old) || (less ? value < old : value > old)) e.Best[name] = value;
            Save();
        }

        /// <summary>
        /// プレイヤーデータの初期化：選んだ物だけ消して保存する（設定画面から。Configs/PlayerSettings.cs の PlayerDataReset）。
        /// 全部消すときは、ファイルごと消す（中身が壊れていて読めないデータも初期化できるように）
        /// </summary>
        public static void ClearProfile(int slot, bool records, bool danRecords, bool favorites, bool recent)
        {
            if (!records && !danRecords && !favorites && !recent) return;
            if (PlayerDataStore.IsGuest(slot)) return;
            string path = ProfilePath(slot);
            if (records && danRecords && favorites && recent)
            {
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(SafeFile.GoodPath(path))) File.Delete(SafeFile.GoodPath(path));
            }
            else if (File.Exists(path))
            {
                SongHistoryFile file = ReadProfile(slot);
                if (records) { file.Records.Clear(); file.Challenge = null; }   // 「おすすめ曲」も、消した記録から選んだものなので選び直す
                if (danRecords) file.DanRecords.Clear();
                if (favorites) file.Favorites.Clear();
                if (recent) { file.Recent.Clear(); file.AddedPlays.Clear(); }
                SafeFile.Write(path, JsonSerializer.Serialize(file, AppJsonContext.Default.SongHistoryFile), flush: true);
                // 消した記録が、控えから戻ってこないように
                if (File.Exists(SafeFile.GoodPath(path))) File.Delete(SafeFile.GoodPath(path));
            }
            kept.Remove(slot);
            // 覚えている中身を捨てる（次に使うとき、ファイルから読み直す）
            profileViews.Remove(slot);
            InvalidateGroups(slot);
            if (slot == ActiveProfile)
            {
                data = null;
                summary = null;
                courseSummaries.Clear();
            }
        }

        private static SongRecordEntry? FindRecord(string key, CourseType course) =>
            Data.Find(key, course);

        // 記録を読めなかったとき true。空のまま動かすが、保存はしない（前の記録を空で上書きしないように。12/22）
        private static bool loadFailed;

        private static SongHistoryFile Load()
        {
            loadFailed = false;
            try { return ReadProfile(ActiveProfile); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                loadFailed = true;
                SafeFile.Tell($"記録を読み込めませんでした（この状態で演奏した記録は保存されません）：{ex.Message}");
                return new SongHistoryFile();
            }
        }

        private static bool Save()
        {
            // ゲスト：遊んでいる間は覚えておくが、ファイルには書かない（エントリーに戻ると消える）
            if (IsGuest) return true;
            if (loadFailed) return false;
            try
            {
                SafeFile.Write(FilePath, JsonSerializer.Serialize(Data, AppJsonContext.Default.SongHistoryFile), flush: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"[History] 保存できませんでした: {ex.Message}");
                return false;
            }
        }
    }

    internal sealed class SongHistoryFile
    {
        public List<string> Recent { get; set; } = new();
        public List<string> Favorites { get; set; } = new();
        // クリア記録(段位の解禁条件の判定に使う)
        public List<SongRecordEntry> Records { get; set; } = new();
        public List<DanRecordEntry> DanRecords { get; set; } = new();
        // 「最近追加された曲」から外すための、曲ごとの遊んだ回数
        public List<AddedPlayEntry> AddedPlays { get; set; } = new();
        // その日の「おすすめ曲」（1/2）。前の記録には無い
        public ChallengeDay? Challenge { get; set; }

        // 曲の場所と難易度から、すぐ引ける表（12/22：選曲画面が毎フレーム、板1枚ごとに全部の記録を探していた。5000件で 4.7ms）
        //   Records に足した・消したときは、数が変わるので作り直す
        private Dictionary<string, SongRecordEntry?[]>? index;
        private int indexed;

        public SongRecordEntry? Find(string key, CourseType course)
        {
            if (index == null || indexed != Records.Count)
            {
                index = new(StringComparer.OrdinalIgnoreCase);
                foreach (SongRecordEntry e in Records)
                {
                    if (e.Key == null || e.Course is < 0 or > (int)CourseType.Dan) continue;
                    if (!index.TryGetValue(e.Key, out var row)) index[e.Key] = row = new SongRecordEntry?[(int)CourseType.Dan + 1];
                    row[e.Course] ??= e;   // 同じものが2つあれば、先のほう（前と同じ）
                }
                indexed = Records.Count;
            }
            return index.TryGetValue(key, out var found) && (int)course is >= 0 and <= (int)CourseType.Dan ? found[(int)course] : null;
        }
    }

    // 「最近追加された曲」の曲を、今の .tja で何回遊んだか
    internal sealed class AddedPlayEntry
    {
        public string Key { get; set; } = "";
        public long WriteTime { get; set; }     // 数えはじめたときの .tja の更新日時（変わったら数え直す）
        public int Count { get; set; }
    }

    // 曲1つ＋難易度1つぶんの一番良い記録
    internal sealed class SongRecordEntry
    {
        public string Key { get; set; } = "";   // Songs フォルダから見た .tja の場所
        public int Course { get; set; }         // CourseType
        public int Clear { get; set; }          // SongClearType
        public long Score { get; set; }
        public int Rank { get; set; }           // スコアランク(1〜7)
    }

    // 段位1つぶんの一番良い記録
    internal sealed class DanRecordEntry
    {
        public string Key { get; set; } = "";   // Songs フォルダから見た dan.json の場所
        public bool Gold { get; set; }          // 金合格したことがあるか
        public int Combo { get; set; }          // SongClearType(クリア／フルコン／全良)
        public int DanIndex { get; set; } = -1; // 新しい合格記録は譜面を移動しても段位を選べるようにする
        public Dictionary<string, long>? Best { get; set; }   // 条件ごとの自己ベスト（DanPlay.BestKey → 数）。前の記録には無い
    }

    public readonly record struct EarnedDanRank(int Index, bool Gold, int RankType);
}


