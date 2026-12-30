namespace TakeTaikoSimulator.Configs;

// 設定・記録のファイルを、こわれにくいように読み書きする（12/22 レビューの③）
//   ・書く：となりに .tmp を作ってから入れかえる。書いている途中で落ちても、前の中身が残る
//   ・控え：ちゃんと読めた中身を .good に残しておき、こわれていたらそこから戻す
//   ・ほかのソフト（ウイルス対策・同期など）が使っている間は、少し待ってもう一度試す
public static class SafeFile
{
    private const int Tries = 5, WaitMs = 60;
    private static string? message;

    /// <summary>何も書かない（裏で動画を作る TakeTaiko。本体と同時に動くので、設定も記録も読むだけ）</summary>
    public static bool ReadOnly { get; set; }

    public static string GoodPath(string path) => path + ".good";
    public static string BrokenPath(string path) => path + ".bak";

    public static string Read(string path) => Retry(() =>
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <param name="flush">ディスクに届くまで待つか（記録用。停電でも残りやすいが、少し時間がかかる）</param>
    public static void Write(string path, string text, bool flush = false)
    {
        if (ReadOnly) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        Retry(() =>
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
                stream.Flush(flush);
            }
            File.Move(temporary, path, overwrite: true);
            return true;
        });
    }

    /// <summary>ちゃんと読めた中身を、控えに残す（残せなくても止めない）</summary>
    public static void KeepGood(string path, string text)
    {
        try { Write(GoodPath(path), text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Console.WriteLine($"[控え] {Path.GetFileName(path)} の控えを作れませんでした: {ex.Message}"); }
    }

    private static readonly HashSet<string> kept = new(StringComparer.OrdinalIgnoreCase);   // この起動で控えを作ったファイル

    /// <summary>
    /// JSON のファイルを読む。こわれていたら、控え（.good）から戻す（12/25：プレイヤーの名前・着せ替え・設定にも控えを付けた）。
    /// 控えも無い・読めないときは、元の JsonException をそのまま投げる（中身は書きかえない）
    /// </summary>
    /// <param name="parse">中身がおかしいときは JsonException を投げること</param>
    /// <param name="what">画面に出す名前（「データ1 の名前」など）</param>
    public static T ReadJson<T>(string path, Func<string, T> parse, string what)
    {
        string text = Read(path);
        try
        {
            T value = parse(text);
            if (kept.Add(path)) KeepGood(path, text);
            return value;
        }
        catch (System.Text.Json.JsonException)
        {
            string goodText;
            T good;
            try
            {
                if (!File.Exists(GoodPath(path))) throw;
                goodText = Read(GoodPath(path));
                good = parse(goodText);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[控え] {Path.GetFileName(path)} の控えを読めませんでした: {ex.Message}");
                throw new System.Text.Json.JsonException($"{what}が壊れていて、控えも読めませんでした", ex);
            }
            if (!ReadOnly) File.Copy(path, BrokenPath(path), overwrite: true);
            Write(path, goodText, flush: true);
            Tell($"{what}が破損していたため、前回起動時のバックアップから復元しました");
            return good;
        }
    }

    /// <summary>控えごと消す（初期化したデータが、控えから戻ってこないように）</summary>
    public static void Delete(string path)
    {
        if (ReadOnly) return;
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(GoodPath(path))) File.Delete(GoodPath(path));
        kept.Remove(path);
    }

    /// <summary>画面の右上に出すお知らせ（Game が取り出す）</summary>
    public static void Tell(string text)
    {
        Console.WriteLine($"[控え] {text}");
        message = text;
    }

    public static string? TakeMessage()
    {
        string? text = message;
        message = null;
        return text;
    }

    private static T Retry<T>(Func<T> action)
    {
        for (int i = 1; ; i++)
        {
            try { return action(); }
            catch (Exception ex) when (i < Tries && ex is (IOException or UnauthorizedAccessException)
                and not (FileNotFoundException or DirectoryNotFoundException))
            { Thread.Sleep(WaitMs); }
        }
    }
}
