using System.IO.Compression;

namespace TakeTaiko.Mobile;

// 素材や、置いてある曲・スキンの zip を取り出す（Android 版と iPhone・iPad 版で共通）
internal static class Unpacker
{
    public static volatile string Status = "準備しています";
    public static volatile int Percent;

    // S25 Ultra で、1回目だけ「もうある」と断られて、開き直したら通った。少し待って、残りを消してからやり直す
    private static bool Retry(string path)
    {
        Thread.Sleep(200);
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return true;
    }

    // single：zip の中がフォルダに入っていないとき（いきなり SkinConfig.json があるなど）、この名前のフォルダを作って入れる
    public static void Extract(Stream from, string to, string label, string? single = null)
    {
        using var zip = new ZipArchive(from, ZipArchiveMode.Read);
        if (single != null && zip.Entries.Any(e => e.Name.Length > 0 && e.Name != ".DS_Store" && !e.FullName.Contains('/') && !e.FullName.Contains('\\'))) to = Path.Combine(to, single);
        string root = Path.GetFullPath(to) + "/";
        long total = Math.Max(1, zip.Entries.Sum(e => e.Length)), done = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal)) continue;   // Mac で作った zip に入る、いらない物
            string path = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('\\', '/')));
            if (!path.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException("外のフォルダに書こうとしている zip です");
            if (entry.Name.Length == 0) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try { entry.ExtractToFile(path, overwrite: true); }
            catch (IOException) when (Retry(path)) { entry.ExtractToFile(path, overwrite: true); }
            done += entry.Length;
            Percent = (int)(done * 100 / total);
            Status = $"{label} を取り出しています　{Percent}%";
        }
    }
}
