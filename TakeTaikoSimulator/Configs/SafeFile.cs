namespace TakeTaikoSimulator.Configs;

// 設定・記録のファイルを、こわれにくいように読み書きする（12/22 レビューの③）
//   ・書く：となりに .tmp を作ってから入れかえる。書いている途中で落ちても、前の中身が残る
//   ・控え：ちゃんと読めた中身を .good に残しておき、こわれていたらそこから戻す
//   ・ほかのソフト（ウイルス対策・同期など）が使っている間は、少し待ってもう一度試す
public static class SafeFile
{
    private const int Tries = 5, WaitMs = 60;
    private static string? message;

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
