using System.Runtime.InteropServices;
using System.Text;

namespace TakeTaikoSimulator.Platform;

// ごみ箱に入れる・ごみ箱から元の場所に戻す（曲・スキンの管理画面。12/28）
//   Windows：エクスプローラーの「削除」と同じ（SHFileOperation）。ごみ箱が使えない場所（USB メモリ・ネットワーク）では、
//            そのまま完全に消えてしまうので、入れずに断る
//   Mac　　：~/.Trash に移す
internal static class RecycleBin
{
    // 試験用：ごみ箱の代わりのフォルダ
    internal static string? TestFolder;

    private static string? MoveFolder => TestFolder ?? (OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash") : null);

    public static bool Available => MoveFolder != null || OperatingSystem.IsWindows();

    // Mac・試験：入れた先（元の場所 → ごみ箱の中の場所）
    private static readonly Dictionary<string, string> moved = new();

    /// <summary>path（ファイルかフォルダ）をごみ箱に入れる。だめなら IOException</summary>
    public static void Send(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path) && !Directory.Exists(path)) throw new IOException("ファイルが見つかりません");
        if (MoveFolder is string trash)
        {
            Directory.CreateDirectory(trash);
            string name = Path.GetFileName(path), to = Path.Combine(trash, name);
            for (int i = 2; File.Exists(to) || Directory.Exists(to); i++) to = Path.Combine(trash, $"{name} {i}");
            if (Directory.Exists(path)) Directory.Move(path, to); else File.Move(path, to);
            moved[path] = to;
            return;
        }
        if (!OperatingSystem.IsWindows()) throw new IOException("この OS ではごみ箱を使用できません");
        CheckWindows(path);

        var (code, aborted) = Delete([path]);
        if (code != 0 || aborted)
            throw new IOException(code is 0x20 or 0x21 ? "ほかのアプリが使用中です" : $"ごみ箱に移動できませんでした（{code}）");
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("ごみ箱に移動できませんでした");
    }

    /// <summary>いくつもまとめてごみ箱に入れる。だめだったものだけ、理由を返す（12/29：1つずつ頼むと、2800曲で約17分かかっていた）</summary>
    public static Dictionary<string, Exception> SendAll(IReadOnlyList<string> paths)
    {
        Dictionary<string, Exception> failed = new();
        if (MoveFolder == null && OperatingSystem.IsWindows() && paths.Count > 1)
        {
            // まとめて頼めるものだけ先に入れる。残ったもの（使用中・入れられない場所など）は、下で1つずつ入れて理由を調べる
            List<string> ready = new();
            foreach (string path in paths)
            {
                string full = Path.GetFullPath(path);
                try { CheckWindows(full); }
                catch (IOException) { continue; }
                if (File.Exists(full) || Directory.Exists(full)) ready.Add(full);
            }
            if (ready.Count > 0) Delete(ready);
            HashSet<string> sent = new(ready.Where(p => !File.Exists(p) && !Directory.Exists(p)), StringComparer.OrdinalIgnoreCase);
            paths = paths.Where(p => !sent.Contains(Path.GetFullPath(p))).ToList();
        }
        foreach (string path in paths)
        {
            try { Send(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed[path] = ex; }
        }
        return failed;
    }

    // ごみ箱があると分かったドライブ。調べるたびに、Windows がごみ箱の中身を全部数えるので、1回の操作の間は覚えておく（Library.Trash の始めに忘れる）
    private static readonly HashSet<string> drives = new(StringComparer.OrdinalIgnoreCase);
    public static void ForgetDrives() => drives.Clear();

    // ごみ箱に入れられる場所か
    private static void CheckWindows(string path)
    {
        string root = Path.GetPathRoot(path) ?? "";
        QueryInfo info = new() { Size = Marshal.SizeOf<QueryInfo>() };
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || !drives.Contains(root) && SHQueryRecycleBinW(root, ref info) != 0)
            throw new IOException("このドライブではごみ箱を使用できません");
        drives.Add(root);
        if (path.Length >= 259) throw new IOException("ファイルの場所が長すぎるため、ごみ箱に移動できません");
    }

    private static (int Code, bool Aborted) Delete(IReadOnlyList<string> paths)
    {
        IntPtr from = Marshal.StringToHGlobalUni(string.Join('\0', paths) + "\0");   // \0 で区切る。終わりの \0 は2つ要る
        try
        {
            FileOperation operation = new() { Function = DeleteFunction, From = from, Flags = AllowUndo | NoConfirmation | Silent | NoErrorUi | WantNukeWarning };
            int code = SHFileOperationW(ref operation);
            return (code, operation.Aborted != 0);
        }
        finally { Marshal.FreeHGlobal(from); }
    }

    /// <summary>ごみ箱に入れたものを、元の場所に戻す。見つからなければ IOException</summary>
    public static void Restore(string path)
    {
        path = Path.GetFullPath(path);
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("元の場所に、同じ名前のファイルがあります");
        string content;
        string? record = null;
        if (moved.TryGetValue(path, out string? known)) content = known;
        else (content, record) = OperatingSystem.IsWindows() ? FindInBin(path) : throw new IOException("ごみ箱に見つかりません");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (Directory.Exists(content)) Directory.Move(content, path); else File.Move(content, path);
        moved.Remove(path);
        index?.Remove(path);
        try { if (record != null) File.Delete(record); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine($"[管理] ごみ箱の記録を消せませんでした: {ex.Message}"); }
    }

    // Windows のごみ箱の中：D:\$Recycle.Bin\（ユーザーの番号）\ に、$I…（元の場所などの記録）と $R…（中身）が並んでいる
    //   $I の形：版 8・大きさ 8・消した日時 8・（版2だけ）文字数 4・元の場所（UTF-16）
    //   1つ戻すたびに全部読むと、何千も戻すときに終わらないので、1回読んだら覚えておく（Library.Undo の始めと終わりに忘れる）
    private static Dictionary<string, (string Content, string Record, long Time)>? index;
    private static readonly HashSet<string> indexedDrives = new(StringComparer.OrdinalIgnoreCase);
    public static void ForgetIndex() { index = null; indexedDrives.Clear(); }

    private static (string Content, string Record) FindInBin(string path)
    {
        index ??= new(StringComparer.OrdinalIgnoreCase);
        string drive = Path.GetPathRoot(path)!;
        if (indexedDrives.Add(drive)) ReadBin(Path.Combine(drive, "$Recycle.Bin"), index);
        return index.TryGetValue(path, out var found) && (File.Exists(found.Content) || Directory.Exists(found.Content))
            ? (found.Content, found.Record) : throw new IOException("ごみ箱に見つかりません");
    }

    // 同じ場所のものがいくつもあれば、いちばん新しく消したもの
    internal static void ReadBin(string bin, Dictionary<string, (string Content, string Record, long Time)> into)
    {
        EnumerationOptions all = new() { AttributesToSkip = 0, IgnoreInaccessible = true };
        foreach (string user in Directory.EnumerateDirectories(bin, "*", all))
            foreach (string record in Directory.EnumerateFiles(user, "$I*", all))
            {
                try
                {
                    byte[] data = ReadRecordFile(record);
                    if (ReadRecord(data) is not (string original, long time) || into.TryGetValue(original, out var known) && time <= known.Time) continue;
                    string content = Path.Combine(user, "$R" + Path.GetFileName(record)[2..]);
                    if (File.Exists(content) || Directory.Exists(content)) into[original] = (content, record, time);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
    }

    // 入れた直後は、ほかのソフト（ウイルス対策など）が記録を開いていて読めないことがある。飛ばすと「見つからない」になるので、少し待って読み直す
    private static byte[] ReadRecordFile(string record)
    {
        for (int tries = 0; ; tries++)
        {
            try { return File.ReadAllBytes(record); }
            catch (IOException ex) when (tries < 4 && ex is not FileNotFoundException) { Thread.Sleep(50); }
        }
    }

    internal static (string Path, long Time)? ReadRecord(byte[] data)
    {
        if (data.Length < 28) return null;
        long version = BitConverter.ToInt64(data, 0), time = BitConverter.ToInt64(data, 16);
        int start = version == 2 ? 28 : 24;
        return (Encoding.Unicode.GetString(data, start, (data.Length - start) & ~1).Split('\0')[0], time);
    }

    private const uint DeleteFunction = 3;
    private const ushort Silent = 0x4, NoConfirmation = 0x10, AllowUndo = 0x40, NoErrorUi = 0x400, WantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileOperation
    {
        public IntPtr Window;
        public uint Function;
        public IntPtr From, To;
        public ushort Flags;
        public int Aborted;
        public IntPtr NameMappings, Title;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInfo { public int Size; public long Bytes, Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref FileOperation operation);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string root, ref QueryInfo info);
}
