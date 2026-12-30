using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Graphics;

// 音符（ノーツ）の絵の着せ替え（12/30 たけらい「入れ替えるんじゃなくて、選べるようにしたい」「二つあったら設定側で出るように」）
//   置き場所（フォルダ1つで1種類。名前はフォルダ名）
//     スキンの中   …… スキン/Image/04.EnsoGame/Notes/名前/        そのスキンだけで選べる
//     どのスキンでも …… exe の横の Global/Notes/名前/
//   中身：スキンと同じ番号の PNG（0 ドン・1 カッ・2 大ドン・3 大カッ・4 連打・7 大連打・10 風船 など）
//     名前/0.png のようにそのまま置く。コンボで顔を変えたいときは、名前/0/・名前/1/・名前/2/ に分ける
//     足りない番号は、スキンの絵を使う
//   選んだものは SkinConfig.NoteImage に入れる（空ならスキンの絵。スキンの中のものは「skin/名前」）
public static class NoteImages
{
    public const string NotesFolder = "Image/04.EnsoGame/Notes/";
    public const string NotesRoot = NotesFolder + "Normal/";
    private const string InSkin = "skin/";
    private static readonly string[] SkinOwn = ["Normal", "Flying"];   // スキンがもともと使っている名前

    public sealed record Choice(string Key, string Name);

    private static string GlobalFolder => DataPaths.Data("Global", "Notes");
    private static string SkinFolder(string skinPath) => Path.Combine(skinPath, NotesFolder.Replace('/', Path.DirectorySeparatorChar));

    private static string? listedSkin;
    private static List<Choice>? listed;

    // フォルダを入れ直したとき・設定を開いたときに、一覧を作り直す
    public static void Refresh() => listed = null;

    /// <summary>選べるもの。先頭はいつも「スキンの絵」なので、2つ以上なら選べる種類がある</summary>
    public static List<Choice> Choices(string? skinPath)
    {
        if (listed != null && listedSkin == skinPath) return listed;
        List<Choice> list = [new("", "スキンの絵")];
        if (skinPath != null)
            foreach (string id in Sets(SkinFolder(skinPath)).Where(id => !SkinOwn.Contains(id, StringComparer.OrdinalIgnoreCase)))
                list.Add(new(InSkin + id, id));
        foreach (string id in Sets(GlobalFolder))
            list.Add(new(id, list.Any(c => c.Name == id) ? id + "（共通）" : id));
        listedSkin = skinPath;
        return listed = list;
    }

    private static IEnumerable<string> Sets(string folder) =>
        CosmeticCatalog.Folders(folder, "0.png").Concat(CosmeticCatalog.Folders(folder, Path.Combine("0", "0.png")))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal);

    /// <summary>音符の絵（NotesRoot + "顔/番号.png"）を、選んだ種類のファイルにする。音符でない・その番号が無いときは null（スキンの絵を使う）</summary>
    public static string? Find(string relativePath, string? skinPath, string? key)
    {
        if (string.IsNullOrEmpty(key) || !relativePath.StartsWith(NotesRoot, StringComparison.Ordinal)) return null;
        bool inSkin = key.StartsWith(InSkin, StringComparison.Ordinal);
        string id = inSkin ? key[InSkin.Length..] : key;
        if (!CosmeticCatalog.SafeId(id) || inSkin && skinPath == null) return null;
        string[] part = relativePath[NotesRoot.Length..].Split('/');
        if (part.Length != 2) return null;
        string set = Path.Combine(inSkin ? SkinFolder(skinPath!) : GlobalFolder, id);
        foreach (string file in new[] { Path.Combine(set, part[0], part[1]), Path.Combine(set, part[1]), Path.Combine(set, "0", part[1]) })
            if (File.Exists(file)) return file;
        return null;
    }
}
