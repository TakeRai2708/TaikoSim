using System.Collections.Concurrent;
using System.Security.Cryptography;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Platform;

namespace TakeTaikoSimulator.Manage;

// 曲・スキンの管理画面の中身（12/28。画面は Overlays/ManageOverlay.cs）
//   使用中のフォルダ（設定で選んだ場所）と、TakeTaiko の中のフォルダ（exe の横の Songs・Skins）を見比べて、1つずつ状態を付ける。
//   設定で場所を選んでいなければ2つは同じ場所なので、「使用中」か「読み込みエラー」だけになる
//
//   守ること：
//   ・同じ名前のものがあったら、上書きしないで断る
//   ・別のドライブへの移動は、コピーして中身が同じか確かめてから、元を消す
//   ・「重複」は、ごみ箱に入れる直前に、中身を全部見比べる（一覧を作るときは、名前と大きさと譜面だけ見る）
//   ・段位道場のフォルダ（dan.def・dan.json）は一覧に出さない・さわらない
internal enum ItemState { Only, Duplicate, Different, Broken, Used, Standard }

// 1か所に置いてある、曲1つ・スキン1つ分
internal sealed class ItemCopy
{
    public required string Root;
    public required string Folder;
    public bool WholeFolder = true;             // false：ほかの曲と同じフォルダに入っている（Files だけがこの曲）
    public required List<(string Name, long Size)> Files;   // Folder から見た名前
    public required long Size;
    public required DateTime Date;
    public string Content = "";                 // 譜面の中身の目印（スキンは空）
    public string Title = "", Subtitle = "", Genre = "", Broken = "", Tja = "";
    public bool SoundOutside;                   // 音が、曲のフォルダの外にある（動かすと鳴らなくなる）
    public string? CategoryFolder;              // box.def があるフォルダ（無ければ null）
    public List<string> Tags = new();

    public IEnumerable<string> Paths => WholeFolder ? [Folder] : Files.Select(f => Path.Combine(Folder, f.Name));
    public string Relative => WholeFolder ? Path.GetRelativePath(Root, Folder) : Path.GetRelativePath(Root, Tja);
}

internal sealed class ManageItem
{
    public required ItemState State;
    public ItemCopy? Used, Old;
    public required string Name, Kind;
    public ItemCopy Shown => Used ?? Old!;
    // ごみ箱に入れる方：未使用のフォルダにあれば、いつもそちら
    public ItemCopy Target => Old ?? Used!;
    public long Size => Target.Size;
    public string Id => $"{(Old != null ? "o" : "u")}|{Target.Folder}|{(Target.WholeFolder ? "" : Target.Tja)}";
    private string? searchKey;
    public string SearchKey => searchKey ??= SongSearch.Normalize($"{Name}\n{Shown.Subtitle}\n{Kind}\n{Target.Relative}");
}

internal sealed class Library
{
    public const string StandardSkin = "TaikoSim-Simple";
    // 別のドライブへコピーしている途中の名前。途中で終わって残っても、曲・スキンの一覧には出さない
    public const string MovingSuffix = ".taketaiko-moving";
    public static bool IsMoving(string name) => name.EndsWith(MovingSuffix, StringComparison.OrdinalIgnoreCase);

    public required bool Songs;
    public required string UsedRoot, OldRoot;
    public List<ManageItem> Items = new();
    public int UsedCount, OldCount;
    public long UsedSize, OldSize;
    // box.def の名前 → 使用中のフォルダの中の、そのジャンルの場所
    private Dictionary<string, string> usedCategories = new();

    public bool SameRoot => SamePath(UsedRoot, OldRoot);
    public static bool SamePath(string? a, string? b) => a != null && b != null
        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    // ===== 調べる（裏の流れで呼ぶ） =====

    public static Library Scan(bool songs, string usedRoot, string oldRoot, Action<int>? progress = null, CancellationToken cancel = default)
    {
        int found = 0;
        void Found() => progress?.Invoke(Interlocked.Increment(ref found));
        Library library = new() { Songs = songs, UsedRoot = usedRoot, OldRoot = oldRoot };
        List<ItemCopy> Read(string root) => songs ? ReadSongs(root, Found, cancel) : ReadSkins(root, Found, cancel);
        List<ItemCopy> used = Read(usedRoot), old = library.SameRoot || Inside(oldRoot, usedRoot) || Inside(usedRoot, oldRoot) ? new() : Read(oldRoot);
        (library.UsedCount, library.UsedSize) = (used.Count, used.Sum(c => c.Size));
        (library.OldCount, library.OldSize) = (old.Count, old.Sum(c => c.Size));
        foreach (ItemCopy copy in used)
            if (copy.CategoryFolder != null) library.usedCategories.TryAdd(SongSearch.Normalize(copy.Genre), copy.CategoryFolder);

        ILookup<string, ItemCopy> byContent = used.ToLookup(ContentKey), byPlace = used.ToLookup(c => c.Relative.ToLowerInvariant()),
            byTitle = used.ToLookup(TitleKey);
        HashSet<ItemCopy> paired = new();
        foreach (ItemCopy copy in old)
        {
            cancel.ThrowIfCancellationRequested();
            // スキンは名前がはっきりしているので、同じ名前のものがあれば、それとだけ見比べる
            ItemCopy? place = byPlace[copy.Relative.ToLowerInvariant()].FirstOrDefault();
            ItemCopy? same = (!songs && place != null ? [place] : byContent[ContentKey(copy)]).FirstOrDefault(c => ContentKey(c) == ContentKey(copy) && SameFiles(c, copy));
            if (!songs && copy.Title == StandardSkin) same = null;
            ItemCopy? near = same ?? place ?? byTitle[TitleKey(copy)].FirstOrDefault();
            if (near != null) paired.Add(near);
            ItemState state = !songs && copy.Title == StandardSkin ? ItemState.Standard : same != null ? ItemState.Duplicate
                : near != null ? ItemState.Different : copy.Broken.Length > 0 ? ItemState.Broken : ItemState.Only;
            library.Items.Add(new() { State = state, Used = near, Old = copy, Name = copy.Title, Kind = copy.Genre });
        }
        foreach (ItemCopy copy in used.Where(c => !paired.Contains(c)))
            library.Items.Add(new()
            {
                State = !songs && copy.Title == StandardSkin ? ItemState.Standard : copy.Broken.Length > 0 ? ItemState.Broken : ItemState.Used,
                Used = copy, Name = copy.Title, Kind = copy.Genre,
            });
        return library;
    }

    // 片方がもう片方の中にあるとき（TakeTaiko のフォルダごと指定しているなど）は、同じ曲を2回数えてしまうので見比べない
    private static bool Inside(string inner, string outer) =>
        Path.GetFullPath(inner).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(outer)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string TitleKey(ItemCopy c) => SongSearch.Normalize($"{c.Title}\n{c.Subtitle}");
    private static string ContentKey(ItemCopy c) => c.Content.Length > 0 ? c.Content : $"{c.Files.Count}|{c.Size}";

    private static bool SameFiles(ItemCopy a, ItemCopy b) => a.Files.Count == b.Files.Count
        && a.Files.Zip(b.Files).All(p => p.First.Size == p.Second.Size && string.Equals(p.First.Name, p.Second.Name, StringComparison.OrdinalIgnoreCase));

    private static List<ItemCopy> ReadSongs(string root, Action found, CancellationToken cancel)
    {
        List<(DirectoryInfo Folder, DirectoryInfo? Category, bool Whole, List<FileInfo> Tjas)> places = new();
        // 中に譜面があったか（下も）を返す
        bool Walk(DirectoryInfo folder, DirectoryInfo? category)
        {
            cancel.ThrowIfCancellationRequested();
            List<DirectoryInfo> children = new();
            List<FileInfo> tjas = new();
            bool box = false;
            try
            {
                foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos())
                {
                    if (IsMoving(entry.Name)) continue;
                    if (entry is DirectoryInfo child) children.Add(child);
                    else if (entry is FileInfo file)
                    {
                        if (Is(file.Name, DanJson.DefName) || Is(file.Name, DanJson.JsonName)) return true;   // 段位道場。上のフォルダごと動かさないように「あった」にする
                        if (Is(file.Name, "box.def")) box = true;
                        else if (Is(file.Extension, ".tja")) tjas.Add(file);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[管理] {folder.FullName} を開けませんでした: {ex.Message}");
                return true;
            }
            bool top = SamePath(folder.FullName, root);
            if (box && !top) category ??= folder;
            bool below = false;
            foreach (DirectoryInfo child in children) below |= Walk(child, category);
            if (tjas.Count > 0) places.Add((folder, category, !top && !box && !below, tjas));
            return below || tjas.Count > 0;
        }
        if (!Directory.Exists(root)) return new();
        Walk(new DirectoryInfo(root), null);

        ConcurrentDictionary<string, string> genres = new();
        ConcurrentBag<ItemCopy> result = new();
        Parallel.ForEach(places, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1), CancellationToken = cancel }, place =>
        {
            try
            {
                string genre = place.Category == null ? SongList.OthersTitle : genres.GetOrAdd(place.Category.FullName, BoxTitle);
                place.Tjas.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                List<Header> heads = place.Tjas.Select(ReadHeader).ToList();
                if (place.Whole) Add(place.Folder.EnumerateFiles("*", SearchOption.AllDirectories), heads);
                else
                    foreach (Header head in heads)
                    {
                        List<FileInfo> files = [head.File];
                        // 音は、この譜面だけが使っていて、同じフォルダの中にあるときだけ、いっしょに動かす
                        if (head.Wave is { Exists: true } wave && SamePath(wave.DirectoryName, place.Folder.FullName)
                            && heads.Count(h => SamePath(h.Wave?.FullName, wave.FullName)) == 1) files.Add(wave);
                        Add(files, [head]);
                    }

                void Add(IEnumerable<FileInfo> source, List<Header> own)
                {
                    List<FileInfo> files = source.ToList();
                    List<(string Name, long Size)> list = files.Select(f => (Path.GetRelativePath(place.Folder.FullName, f.FullName), f.Length)).ToList();
                    list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                    Header first = own[0];
                    ItemCopy copy = new()
                    {
                        Root = root, Folder = place.Folder.FullName, WholeFolder = place.Whole, Files = list, Size = list.Sum(f => f.Size),
                        Date = own.Max(h => h.File.LastWriteTime), Content = string.Join("|", own.Select(h => h.Hash).Order()),
                        Title = own.Count > 1 ? $"{first.Title} ほか{own.Count - 1}曲" : first.Title, Subtitle = first.Subtitle, Genre = genre,
                        Broken = own.Select(h => h.Broken).FirstOrDefault(b => b.Length > 0) ?? "", Tja = first.File.FullName,
                        CategoryFolder = place.Category?.FullName,
                        SoundOutside = own.Any(h => h.Wave is { Exists: true } w && !(place.Whole ? Inside(w.FullName, place.Folder.FullName) : files.Any(f => SamePath(f.FullName, w.FullName)))), Tags = first.Courses,
                    };
                    if (copy.Broken.Length > 0) copy.Tags = [.. copy.Tags, copy.Broken];
                    result.Add(copy);
                    found();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[管理] {place.Folder.FullName} を読み込めませんでした: {ex.Message}");
            }
        });
        return result.OrderBy(c => c.Tja, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private sealed record Header(FileInfo File, string Hash, string Title, string Subtitle, FileInfo? Wave, List<string> Courses, string Broken);

    private static Header ReadHeader(FileInfo file)
    {
        string title = "", subtitle = "", wave = "", course = "Oni", broken = "";
        List<(int Order, string Text)> courses = new();
        int level = 0;
        bool started = false;
        string hash = "";
        FileInfo? sound = null;
        try
        {
            hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName)));
            foreach (string raw in ChartText.Read(file.FullName).Split('\n', '\r'))
            {
                string line = raw.Trim();
                if (line.StartsWith("#START", StringComparison.OrdinalIgnoreCase))
                {
                    started = true;
                    (int order, string name) = CourseName(course);
                    if (!courses.Any(c => c.Order == order)) courses.Add((order, $"{name} ★{level}"));
                    continue;
                }
                int colon = line.IndexOf(':');
                if (colon <= 0 || line[0] == '#' || line[0] == '/') continue;
                string value = line[(colon + 1)..];
                int comment = value.IndexOf("//", StringComparison.Ordinal);
                value = (comment >= 0 ? value[..comment] : value).Trim();
                switch (line[..colon].Trim().ToUpperInvariant())
                {
                    case "TITLE": if (title.Length == 0) title = value; break;
                    case "SUBTITLE": if (subtitle.Length == 0) subtitle = value.TrimStart('-', '+'); break;
                    case "WAVE": if (wave.Length == 0) wave = value; break;
                    case "COURSE": course = value; break;
                    case "LEVEL": level = int.TryParse(value.Split('.')[0], out int n) ? n : 0; break;
                }
            }
            if (wave.Length > 0) sound = new FileInfo(Path.Combine(file.DirectoryName!, wave.Replace('\\', Path.DirectorySeparatorChar)));
            broken = !started ? "譜面データなし" : wave.Length > 0 && !sound!.Exists ? "音声ファイルなし" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            broken = "読み込めないファイル";
            Console.WriteLine($"[管理] {file.FullName} を読み込めませんでした: {ex.Message}");
        }
        return new(file, hash, title.Length > 0 ? title : Path.GetFileNameWithoutExtension(file.Name), subtitle, sound,
            courses.OrderBy(c => c.Order).Select(c => c.Text).ToList(), broken);
    }

    private static (int Order, string Name) CourseName(string course) => course.Trim().ToLowerInvariant() switch
    {
        "easy" or "0" => (0, "かんたん"), "normal" or "1" => (1, "ふつう"), "hard" or "2" => (2, "むずかしい"),
        "edit" or "ura" or "4" => (4, "裏おに"), "tower" or "5" => (5, "タワー"), "dan" or "6" => (6, "段位"), _ => (3, "おに"),
    };

    private static string BoxTitle(string folder)
    {
        try
        {
            foreach (string line in ChartText.Read(Path.Combine(folder, "box.def")).Split('\n', '\r'))
                if (line.Trim().StartsWith("#TITLE:", StringComparison.OrdinalIgnoreCase) && line.Trim()[7..].Trim() is { Length: > 0 } title) return title;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Path.GetFileName(folder);
    }

    private static readonly string[] ImageTypes = [".png", ".jpg", ".jpeg", ".bmp", ".webp"], SoundTypes = [".ogg", ".wav", ".mp3", ".flac", ".m4a"];

    private static List<ItemCopy> ReadSkins(string root, Action found, CancellationToken cancel)
    {
        List<ItemCopy> result = new();
        if (!Directory.Exists(root)) return result;
        foreach (DirectoryInfo folder in new DirectoryInfo(root).EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            cancel.ThrowIfCancellationRequested();
            if (IsMoving(folder.Name) || !Configs.SkinConfig.IsSkinFolder(folder.FullName)) continue;
            try
            {
                List<(string Name, long Size)> files = new();
                int images = 0, sounds = 0;
                DateTime date = folder.LastWriteTime;
                foreach (FileInfo file in folder.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    files.Add((Path.GetRelativePath(folder.FullName, file.FullName), file.Length));
                    if (ImageTypes.Contains(file.Extension.ToLowerInvariant())) images++;
                    else if (SoundTypes.Contains(file.Extension.ToLowerInvariant())) sounds++;
                    if (file.LastWriteTime > date) date = file.LastWriteTime;
                }
                files.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                bool notes = File.Exists(Path.Combine(folder.FullName, "Image", "04.EnsoGame", "Notes", "JudgementFrame.png"))
                    || Directory.Exists(Path.Combine(folder.FullName, "Image", "04.EnsoGame", "Notes"));
                string broken = images == 0 ? "画像ファイルなし" : notes ? "" : "演奏画面の画像なし";
                ItemCopy copy = new()
                {
                    Root = root, Folder = folder.FullName, Files = files, Size = files.Sum(f => f.Size), Date = date,
                    Title = folder.Name, Genre = $"画像 {images:N0}・音声 {sounds:N0}", Broken = broken,
                };
                if (broken.Length > 0) copy.Tags.Add(broken);
                result.Add(copy);
                found();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[管理] {folder.FullName} を読み込めませんでした: {ex.Message}");
            }
        }
        return result;
    }

    // ===== 動かす（裏の流れで呼ぶ） =====

    // 1回の操作でしたこと（［元に戻す］で逆にたどる）
    public sealed class Done
    {
        public readonly List<(string From, string To)> Moved = new();
        public readonly List<string> Trashed = new();
        public readonly List<string> Problems = new();
        public int Count;
        public bool Empty => Moved.Count == 0 && Trashed.Count == 0;
        public Done? Left;   // 元に戻せなかった分（もう一度［元に戻す］を押せるように）
    }

    /// <summary>「未追加」のものを、使用中のフォルダに移す</summary>
    public Done Move(IReadOnlyList<ManageItem> items, Action<int>? progress = null)
    {
        Done done = new();
        for (int i = 0; i < items.Count; i++)
        {
            ManageItem item = items[i];
            int before = done.Moved.Count;
            try
            {
                if (item.State != ItemState.Only) throw new IOException("移動できるのは「未追加」の項目のみです");
                if (!Directory.Exists(UsedRoot)) throw new IOException("使用中のフォルダが見つかりません");
                ItemCopy copy = item.Old!;
                if (copy.SoundOutside) throw new IOException("音声ファイルをほかの曲と共有しているため、移動できません");
                string folder = Destination(copy);
                if (copy.WholeFolder) { MoveSafely(copy.Folder, folder); done.Moved.Add((copy.Folder, folder)); }
                else
                {
                    List<(string From, string To)> pairs = copy.Files.Select(f => (Path.Combine(copy.Folder, f.Name), Path.Combine(folder, f.Name))).ToList();
                    if (pairs.Any(p => File.Exists(p.To))) throw new IOException("移動先に同じ名前のファイルがあります");
                    foreach (var pair in pairs) { MoveSafely(pair.From, pair.To); done.Moved.Add(pair); }
                }
                done.Count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 途中まで動いた分は戻す（譜面と音が別々のフォルダに分かれないように）
                while (done.Moved.Count > before)
                {
                    var (from, to) = done.Moved[^1];
                    try { MoveSafely(to, from); done.Moved.RemoveAt(done.Moved.Count - 1); }
                    catch (Exception again) when (again is IOException or UnauthorizedAccessException) { break; }
                }
                Problem(done, item, ex);
            }
            progress?.Invoke(i + 1);
        }
        return done;
    }

    // 移す先のフォルダ。使用中のフォルダに同じ名前のジャンルがあれば、その中へ。無ければ、ジャンルのフォルダと box.def を作る
    private string Destination(ItemCopy copy)
    {
        if (copy.CategoryFolder == null) return Path.Combine(UsedRoot, Path.GetRelativePath(copy.Root, copy.Folder));
        string rest = Path.GetRelativePath(copy.CategoryFolder, copy.Folder);
        string key = SongSearch.Normalize(copy.Genre);
        if (!usedCategories.TryGetValue(key, out string? category))
        {
            category = Path.Combine(UsedRoot, Path.GetRelativePath(copy.Root, copy.CategoryFolder));
            Directory.CreateDirectory(category);
            string box = Path.Combine(category, "box.def");
            if (!File.Exists(box)) File.Copy(Path.Combine(copy.CategoryFolder, "box.def"), box);
            usedCategories[key] = category;
        }
        return rest == "." ? category : Path.Combine(category, rest);
    }

    /// <summary>ごみ箱に入れる。2か所にあるものは、未使用のフォルダにある方だけ</summary>
    public Done Trash(IReadOnlyList<ManageItem> items, string? currentSkin, Action<int>? progress = null)
    {
        Done done = new();
        RecycleBin.ForgetDrives();
        for (int start = 0; start < items.Count; start += TrashTogether)
        {
            ManageItem[] group = items.Skip(start).Take(TrashTogether).ToArray();
            Exception?[] errors = new Exception?[group.Length];
            // 入れる前の確かめ（重複は、中身を全部見比べる）。4つずつ同時に
            Parallel.For(0, group.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                try { CheckTrash(group[i], currentSkin); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors[i] = ex; }
            });
            // フォルダごとのものは、まとめて入れる
            List<string> folders = group.Where((item, i) => errors[i] == null && item.Target.WholeFolder).Select(item => item.Target.Folder).ToList();
            Dictionary<string, Exception> failed = RecycleBin.SendAll(folders);
            for (int i = 0; i < group.Length; i++)
            {
                ManageItem item = group[i];
                try
                {
                    if (errors[i] is Exception error) throw error;
                    if (item.Target.WholeFolder)
                    {
                        if (failed.TryGetValue(item.Target.Folder, out Exception? reason)) throw reason;
                        done.Trashed.Add(item.Target.Folder);
                    }
                    // 譜面と音が別々のものは、譜面が入れられなかったら音を残すように、1つずつ
                    else foreach (string path in item.Target.Paths) { RecycleBin.Send(path); done.Trashed.Add(path); }
                    done.Count++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem(done, item, ex); }
            }
            progress?.Invoke(start + group.Length);
        }
        return done;
    }
    private const int TrashTogether = 32;   // 一度に入れる数。多すぎると、進み具合が長い間動かない

    private void CheckTrash(ManageItem item, string? currentSkin)
    {
        if (item.State == ItemState.Standard) throw new IOException("標準スキンのため、削除できません");
        if (!Songs && SamePath(item.Target.Folder, currentSkin)) throw new IOException("現在使用しているスキンのため、削除できません");
        if (item.State == ItemState.Duplicate && !SameBytes(item.Used!, item.Old!))
            throw new IOException("内容が完全には一致しないため、移動しませんでした");
    }

    /// <summary>したことを逆にたどって元に戻す。戻せなかったものは Problems と Left に入る</summary>
    public static Done Undo(Done last, string? currentSkin = null, Action<int>? progress = null)
    {
        Done done = new(), left = new();
        int step = 0;
        RecycleBin.ForgetIndex();   // ごみ箱の中身は、この1回の間だけ覚えておく
        foreach (var (from, to) in Enumerable.Reverse(last.Moved)) Try(from, () =>
        {
            if (SamePath(to, currentSkin)) throw new IOException("現在使用しているスキンのため、元に戻せません");
            MoveSafely(to, from);
        }, () => left.Moved.Insert(0, (from, to)));
        foreach (string path in Enumerable.Reverse(last.Trashed)) Try(path, () => RecycleBin.Restore(path), () => left.Trashed.Insert(0, path));
        RecycleBin.ForgetIndex();
        if (!left.Empty) done.Left = left;
        return done;

        void Try(string path, Action action, Action failed)
        {
            try { action(); done.Count++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { done.Problems.Add($"{Path.GetFileName(path)}：{ex.Message}"); failed(); }
            progress?.Invoke(++step);
        }
    }

    private static void Problem(Done done, ManageItem item, Exception ex)
    {
        Console.WriteLine($"[管理] {item.Target.Folder}: {ex.Message}");
        done.Problems.Add($"{item.Name}：{(ex is UnauthorizedAccessException ? "アクセスが許可されていません" : ex.Message)}");
    }

    /// <summary>ファイルかフォルダを移す。上書きはしない。別のドライブへは、コピーして確かめてから元を消す</summary>
    internal static void MoveSafely(string from, string to, bool forceCopy = false)
    {
        if (File.Exists(to) || Directory.Exists(to)) throw new IOException($"移動先に同じ名前の{(Directory.Exists(to) ? "フォルダ" : "ファイル")}があります");
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        bool folder = Directory.Exists(from);
        // Windows はドライブの文字で、同じ場所かが分かる。Mac・Linux は File.Move が自分でコピーに切りかえるが、フォルダはできないので試してから
        bool sameDrive = !forceCopy && string.Equals(Path.GetPathRoot(Path.GetFullPath(from)), Path.GetPathRoot(Path.GetFullPath(to)), StringComparison.OrdinalIgnoreCase);
        if (sameDrive)
        {
            if (!folder) { File.Move(from, to); return; }
            try { Directory.Move(from, to); return; }
            catch (IOException) when (!OperatingSystem.IsWindows() && Directory.Exists(from) && !Directory.Exists(to)) { }
        }

        string temp = to + MovingSuffix;   // 途中で止まっても、半分だけの曲が一覧に出ないように
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        else if (File.Exists(temp)) File.Delete(temp);
        try
        {
            if (folder)
            {
                Directory.CreateDirectory(temp);
                foreach (string sub in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
                    Directory.CreateDirectory(Path.Combine(temp, Path.GetRelativePath(from, sub)));
                foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                    CopyChecked(file, Path.Combine(temp, Path.GetRelativePath(from, file)));
                Directory.Move(temp, to);
            }
            else { CopyChecked(from, temp); File.Move(temp, to); }
        }
        catch
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            else if (File.Exists(temp)) File.Delete(temp);
            throw;
        }
        // ここまで来たら、移す先には全部そろっている。元が消せなくても（ほかのアプリが使っているなど）移動はできている
        try { if (folder) Directory.Delete(from, true); else File.Delete(from); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine($"[管理] 移動はできましたが、元のデータを消せませんでした: {from}: {ex.Message}"); }
    }

    private static void CopyChecked(string from, string to)
    {
        File.Copy(from, to);
        if (!SameBytes(from, to)) throw new IOException("コピーした内容を確認できませんでした");
    }

    internal static bool SameBytes(ItemCopy a, ItemCopy b) => SameFiles(a, b)
        && a.Files.Zip(b.Files).All(p => SameBytes(Path.Combine(a.Folder, p.First.Name), Path.Combine(b.Folder, p.Second.Name)));

    private static bool SameBytes(string a, string b)
    {
        using FileStream x = File.OpenRead(a), y = File.OpenRead(b);
        if (x.Length != y.Length) return false;
        byte[] p = new byte[1 << 17], q = new byte[1 << 17];
        while (true)
        {
            int n = x.ReadAtLeast(p, p.Length, false), m = y.ReadAtLeast(q, q.Length, false);
            if (n != m || !p.AsSpan(0, n).SequenceEqual(q.AsSpan(0, m))) return false;
            if (n == 0) return true;
        }
    }

    // ===== 内容の違い =====

    /// <summary>2か所のファイルを見比べて、違うものだけを返す</summary>
    public static List<(string Name, string Used, string Old)> Compare(ItemCopy used, ItemCopy old)
    {
        Dictionary<string, long> left = used.Files.ToDictionary(f => f.Name, f => f.Size, StringComparer.OrdinalIgnoreCase),
            right = old.Files.ToDictionary(f => f.Name, f => f.Size, StringComparer.OrdinalIgnoreCase);
        List<(string, string, string)> result = new();
        foreach (string name in left.Keys.Union(right.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            bool l = left.TryGetValue(name, out long a), r = right.TryGetValue(name, out long b);
            string pathA = Path.Combine(used.Folder, name), pathB = Path.Combine(old.Folder, name);
            if (l && r && a == b && SameBytes(pathA, pathB)) continue;
            result.Add((name, l ? Describe(pathA, a) : "なし", r ? Describe(pathB, b) : "なし"));
        }
        return result;
    }
    private static string Describe(string path, long size) => $"{SizeText(size)}　{File.GetLastWriteTime(path):yyyy/MM/dd HH:mm}";

    public static string SizeText(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB"
        : bytes >= 10L << 20 ? $"{bytes / (double)(1L << 20):0} MB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.0} MB" : $"{Math.Max(bytes > 0 ? 1 : 0, bytes >> 10)} KB";

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
