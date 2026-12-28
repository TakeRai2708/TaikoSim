using System.Text.RegularExpressions;

namespace TakeTaikoSimulator.Configs;

public static class DataPaths
{
    public const string FolderName = "TakeTaikoSimulator";
    public static string AppFolder => AppContext.BaseDirectory;
    // データ(設定・曲・スキン・ログ)を置く場所
    //   Windows … exe の横(今までどおり)
    //   macOS   … 書類(~/Documents)の TakeTaiko。.app の中は書き換えられない(署名がこわれる)ので外に出す。曲を入れやすいように書類にした
    //   そのほか … exe の横
    public static string Root { get; } = OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TakeTaiko") + Path.DirectorySeparatorChar
        : AppFolder;
    public static string Data(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

    private const string BundledPrefix = "Bundled/";

    // exe の中に入れてあるファイル（ランダム選曲の音・もちリーフ）を、無ければ exe の横へ取り出す。あるものは書きかえない
    //   ZIP に入れると、前の版の自動更新が受け取れないため（csproj の EmbeddedResource。12/24）
    public static void WriteBundled(string root)
    {
        var exe = typeof(DataPaths).Assembly;
        foreach (string name in exe.GetManifestResourceNames().Where(n => n.StartsWith(BundledPrefix, StringComparison.Ordinal)))
        {
            // Windows でビルドすると、途中のフォルダの区切りが \ になる
            string path = Path.Combine(root, Path.Combine(name[BundledPrefix.Length..].Split('/', '\\')));
            if (File.Exists(path)) continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + ".tmp";   // 途中で止まっても、こわれたファイルを残さない
                using (Stream from = exe.GetManifestResourceStream(name)!)
                using (var to = File.Create(temp)) from.CopyTo(to);
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[データ] {Path.GetFileName(path)} を取り出せませんでした: {ex.Message}");
            }
        }
    }

    // 設定で指定したフォルダの場所（曲・スキン）。空なら exe の横の name フォルダ
    //   "..\\Songs" のように書いたら exe のフォルダから見た場所。%USERPROFILE% なども使える。前後の " は取る（パスのコピーで付くため）
    public static string Folder(string? setting, string name)
    {
        string text = (setting ?? "").Trim().Trim('"').Trim();
        if (text.Length == 0) return Data(name);
        try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(text), Root); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            Console.WriteLine($"[データ] フォルダの指定 {text} を読めないので、いつもの {name} を使います: {ex.Message}");
            return Data(name);
        }
    }

    // 設定ファイルのフォルダの所に、エクスプローラーのパス（D:\曲\太鼓）をそのまま書いても読めるようにする
    //   JSON の決まりでは \ を \\ と書かないといけない。そのまま読むと「壊れている」ことになって、設定が全部初期値に戻ってしまう
    //   ゲームが書いた \\ や、日本語の \u66F2 の形はそのまま
    internal static string FixFolderText(string json) => Regex.Replace(json, "(\"(?:SongsFolder|SkinsFolder)\"\\s*:\\s*\")([^\"\\r\\n]*)(\")", match =>
    {
        string value = match.Groups[2].Value;
        bool typed = Regex.Matches(value, @"(\\+)(u[0-9a-fA-F]{4})?").Any(run => run.Groups[1].Length % 2 == 1 && !run.Groups[2].Success);
        return match.Groups[1].Value + (typed ? value.Replace("\\", "\\\\") : value) + match.Groups[3].Value;
    });

    // ログは引き継がない（前のフォルダーに残っている。12/24）
    private static readonly string[] LegacyFolders = ["Config", "Songs", "Skins", "Cache", "Screenshots", "HitSounds"];

    // コピー中の窓に出す名前（12/25 たけらい「内部で何してるか表示するんじゃなかったっけ？」）
    private static string LabelOf(string folder) => folder switch
    {
        "Config" => "設定・記録",
        "Songs" => "曲",
        "Skins" => "スキン",
        "Cache" => "読み込み用のデータ",
        "Screenshots" => "スクリーンショット",
        "HitSounds" => "打音",
        _ => folder,
    };

    private const string StagePrefix = ".take-taiko-import-";

    // コピーの進み具合（画面に出すのは Updates/UpdateDialog.Copying）
    internal sealed class ImportProgress
    {
        private long copied, total;
        public long Copied => Interlocked.Read(ref copied);
        public long Total => Interlocked.Read(ref total);
        // 今していること（「曲をコピー中（2 / 5）」）。まだ調べている間は null
        public string? Stage { get => stage; set => stage = value; }
        private volatile string? stage;
        public void SetTotal(long bytes) => Interlocked.Exchange(ref total, bytes);
        public void Add(long bytes) => Interlocked.Add(ref copied, bytes);
    }

    // 新しいフォルダーで初めて起動したとき：前の保存先（ドキュメント）から曲・設定・記録をコピーする
    //   曲が多いと長くかかる。前は何も出ず、固まって見えた（12/24 たけらい「初回起動長い」）→ すぐ終わらなければ進み具合を出す
    public static void Prepare()
    {
        // macOS：データは書類/TakeTaiko。アプリのスキン・音色をコピーするだけで、Windows の前の保存先からの引きつぎはしない
        if (!string.Equals(Path.GetFullPath(Root), Path.GetFullPath(AppFolder), StringComparison.OrdinalIgnoreCase))
        {
            CopyBundled();
            return;
        }
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(documents)) return;
        string source = Path.Combine(documents, FolderName);
        if (!NeedsImport(source, AppFolder)) return;

        var progress = new ImportProgress();
        Task<string?> copy = Task.Run(() => ImportLegacy(source, AppFolder, progress));
        try
        {
            if (!copy.Wait(700)) Updates.UpdateDialog.Copying(copy, progress);
        }
        // 進み具合の窓を出せなくても、コピーが終わるまで待って起動する
        catch (Exception ex) when (!copy.IsFaulted) { Console.WriteLine($"[データ] 進み具合の画面を出せませんでした: {ex.Message}"); }
        if (copy.GetAwaiter().GetResult() is not { } error) return;
        Console.WriteLine($"[データ] ドキュメントのデータをコピーできませんでした: {error}");
        try
        {
            Updates.UpdateDialog.Notice("以前のデータをコピーできませんでした",
                $"{error}\n\n以前のデータは {source} に残っています。このままゲームを開始します。次回の起動時に、もう一度コピーを行います。");
        }
        catch (Exception ex) { Console.WriteLine($"[データ] お知らせを出せませんでした: {ex.Message}"); }
    }

    private const string MarkerName = ".documents-data-imported";

    internal static bool NeedsImport(string source, string destination) =>
        !File.Exists(Path.Combine(destination, MarkerName)) && Directory.Exists(source) && !string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)), StringComparison.OrdinalIgnoreCase);

    // うまくいけば null、だめなら理由
    internal static string? ImportLegacy(string source, string destination, ImportProgress? progress = null)
    {
        if (!NeedsImport(source, destination)) return null;
        try
        {
            // 前にコピーの途中で強制終了したときの、作りかけを片付ける
            foreach (string left in Directory.GetDirectories(destination, StagePrefix + "*"))
                Directory.Delete(left, recursive: true);

            var folders = LegacyFolders
                .Select(name => (Old: Path.Combine(source, name), Target: Path.Combine(destination, name)))
                .Where(f => Directory.Exists(f.Old) && !Directory.Exists(f.Target) && !File.Exists(f.Target)
                    && (File.GetAttributes(f.Old) & FileAttributes.ReparsePoint) == 0)
                .Select(f => (f.Old, f.Target, Files: FilesIn(f.Old))).ToArray();
            progress?.SetTotal(folders.Sum(f => f.Files.Sum(file => file.Length)));

            for (int i = 0; i < folders.Length; i++)
            {
                var (old, target, files) = folders[i];
                if (progress != null) progress.Stage = $"{LabelOf(Path.GetFileName(target))}をコピー中（{i + 1} / {folders.Length}）";
                // コピー途中のフォルダーを通常のデータとして読み込まない。
                string staged = Path.Combine(destination, StagePrefix + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staged);
                try
                {
                    CopyFiles(old, staged, files, progress);
                    Directory.Move(staged, target);
                }
                finally
                {
                    if (Directory.Exists(staged))
                        Directory.Delete(staged, recursive: true);
                }
            }
            File.WriteAllText(Path.Combine(destination, MarkerName), "");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions.All(e => e is IOException or UnauthorizedAccessException))
        {
            return ex.Flatten().InnerExceptions[0].Message;
        }
    }

    private static FileInfo[] FilesIn(string folder) => new DirectoryInfo(folder).GetFiles("*", new EnumerationOptions
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false,
    });

    // 小さいファイルが何千個もあるので、4つずつ同時に
    private static void CopyFiles(string source, string destination, FileInfo[] files, ImportProgress? progress) =>
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4 }, file =>
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            file.CopyTo(target);
            progress?.Add(file.Length);
        });

    // データの場所が exe の横でないとき(macOS)：アプリに入れて配った Simple スキンと音色を、無ければデータの場所へコピーする
    //   上書きはしない(自分で変えたものを消さないように)。新しい版のスキンは、あとで更新のしくみで届ける
    private static readonly string[] BundledFolders = [Path.Combine("Skins", "TaikoSim-Simple"), "HitSounds"];

    private static void CopyBundled()
    {
        try
        {
            Directory.CreateDirectory(Root);
            foreach (string name in BundledFolders)
            {
                string source = Path.Combine(AppFolder, name);
                string target = Path.Combine(Root, name);
                if (!Directory.Exists(source) || Directory.Exists(target)) continue;
                CopyFolder(source, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[データ] アプリのスキン・音色をコピーできませんでした: {ex.Message}");
        }
    }

    private static void CopyFolder(string source, string destination)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (string file in Directory.EnumerateFiles(source, "*", options))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
