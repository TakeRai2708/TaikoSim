using System.Text.RegularExpressions;

namespace TakeTaikoSimulator.Configs;

public static class DataPaths
{
    public const string FolderName = "TakeTaikoSimulator";
    public static string AppFolder => AppContext.BaseDirectory;
    public static string Root => AppFolder;
    public static string Data(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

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

    private static readonly string[] LegacyFolders = ["Config", "Songs", "Skins", "Cache", "Logs", "Screenshots", "HitSounds"];

    public static void Prepare()
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrEmpty(documents))
            ImportLegacy(Path.Combine(documents, FolderName), AppFolder);
    }

    internal static void ImportLegacy(string source, string destination)
    {
        const string markerName = ".documents-data-imported";
        string marker = Path.Combine(destination, markerName);
        if (File.Exists(marker) || !Directory.Exists(source) || string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)), StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            foreach (string name in LegacyFolders)
            {
                string oldFolder = Path.Combine(source, name);
                string target = Path.Combine(destination, name);
                if (!Directory.Exists(oldFolder) || Directory.Exists(target) || File.Exists(target))
                    continue;
                if ((File.GetAttributes(oldFolder) & FileAttributes.ReparsePoint) != 0)
                    continue;

                // コピー途中のフォルダーを通常のデータとして読み込まない。
                string staged = Path.Combine(destination, ".take-taiko-import-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staged);
                try
                {
                    CopyFolder(oldFolder, staged);
                    Directory.Move(staged, target);
                }
                finally
                {
                    if (Directory.Exists(staged))
                        Directory.Delete(staged, recursive: true);
                }
            }
            File.WriteAllText(marker, "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[データ] ドキュメントのデータをコピーできませんでした: {ex.Message}");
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
