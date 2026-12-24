using System.Security.Cryptography;
using System.Text;
using TakeTaikoSimulator.Charts;

namespace TakeTaikoSimulator.Online;

// Only two files are permitted. No remote folder names or archives are extracted.
internal static class SharedSong
{
    internal const int ChartLimit = 1024 * 1024, AudioLimit = 32 * ChartLimit;
    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    internal static string Wave(byte[] chart)
    {
        var names = ChartText.Decode(chart).Split('\n')
            .Select(l => l.Split("//", 2)[0].Split(':', 2))
            .Where(p => p.Length == 2 && p[0].Trim().Equals("WAVE", StringComparison.OrdinalIgnoreCase))
            .Select(p => p[1].Trim()).Distinct().ToArray();
        if (names.Length != 1) throw new InvalidDataException();
        string name = names[0];
        if (name.Length > 120 || name.Any(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c))
            || Path.GetExtension(name).ToLowerInvariant() is not (".ogg" or ".wav" or ".mp3" or ".flac")
            || System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d) *\.", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidDataException();
        return name;
    }

    internal static byte[] Read(string path, int limit)
    {
        var file = new FileInfo(path);
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length <= 0 || file.Length > limit)
            throw new InvalidDataException();
        using var input = file.OpenRead();
        byte[] bytes = new byte[file.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    public static byte[] Pack(string tja, string genre)
    {
        byte[] chart = Read(tja, ChartLimit);
        byte[] audio = Read(Path.Combine(Path.GetDirectoryName(tja)!, Wave(chart)), AudioLimit);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(genre);
        writer.Write(chart.Length);
        writer.Write(chart);
        writer.Write(audio);
        return stream.ToArray();
    }

    public static string[] Describe(byte[] data)
    {
        using var reader = new BinaryReader(new MemoryStream(data));
        string genre = reader.ReadString();
        int length = reader.ReadInt32();
        if (length is <= 0 or > ChartLimit || genre.Length is 0 or > 64 || genre.Any(char.IsControl)) throw new InvalidDataException();
        byte[] chart = reader.ReadBytes(length);
        // 12/21 たけらい「オンラインなんだけど曲名がフォルダのローマ字表記になってる」：
        //   TITLE: だけを見ていたので、TITLEJA:（日本語の曲名）がある譜面ではローマ字の方が出ていた。選曲画面と同じく TITLEJA: を優先する（TjaParser）
        string[] lines = ChartText.Decode(chart).Split('\n');
        string? Tag(string key) => lines
            .Select(line => line.TrimStart())
            .FirstOrDefault(line => line.StartsWith(key, StringComparison.OrdinalIgnoreCase))?[key.Length..].Trim();
        string title = Tag("TITLEJA:") is { Length: > 0 } ja ? ja : Tag("TITLE:") is { Length: > 0 } plain ? plain : "無題";
        if (title.Length > 64) title = title[..64];
        var audio = data.AsSpan((int)reader.BaseStream.Position);
        return [chart.Length.ToString(), Hash(chart), Convert.ToHexString(SHA256.HashData(audio)), $"{genre}　{title}"];
    }

    public static bool Owned(IEnumerable<string> library, string[] info) => Find(library, info) != null;

    // 配布の情報（Describe の4つ）と同じ譜面・音源を持っていれば、その TJA の場所。無ければ null（12/16 A：みんなで演奏で使う）
    public static string? Find(IEnumerable<string> library, string[] info)
    {
        if (info.Length != 4 || !int.TryParse(info[0], out int length) || length is <= 0 or > ChartLimit)
            throw new InvalidDataException();
        foreach (string path in library)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length != length) continue;
                byte[] chart = Read(path, ChartLimit);
                if (Hash(chart) != info[1]) continue;
                if (Hash(Read(Path.Combine(file.DirectoryName!, Wave(chart)), AudioLimit)) == info[2]) return path;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return null;
    }

    static string Category(string root, string genre)
    {
        if (genre.Length is 0 or > 64 || genre.Any(char.IsControl) || genre != genre.Trim())
            throw new InvalidDataException();
        var folders = new Stack<string>();
        folders.Push(root);
        while (folders.TryPop(out var dir))
        {
            if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) continue;
            string box = Path.Combine(dir, "box.def");
            if (File.Exists(box))
            {
                var lines = ChartText.Read(box).Split('\n').Select(l => l.Split(':', 2)).Where(p => p.Length == 2);
                string? Tag(string key) => lines.LastOrDefault(p => p[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))?[1].Trim();
                string? label = Tag("#GENRE");
                if (string.IsNullOrEmpty(label)) label = Tag("#TITLE") ?? Path.GetFileName(dir);
                if (genre.Equals(label, StringComparison.OrdinalIgnoreCase)) return dir;
                continue;
            }
            foreach (string child in Directory.EnumerateDirectories(dir)) folders.Push(child);
        }
        string created = Path.Combine(root, "Online-" + Hash(Encoding.UTF8.GetBytes(genre))[..16]);
        if (Directory.Exists(created)) throw new IOException();
        Directory.CreateDirectory(created);
        using var output = new StreamWriter(new FileStream(Path.Combine(created, "box.def"), FileMode.CreateNew));
        output.WriteLine($"#TITLE:{genre}\n#GENRE:{genre}");
        return created;
    }

    public static bool Save(string root, IEnumerable<string> library, byte[] data, string expected)
    {
        if (Hash(data) != expected) throw new InvalidDataException();
        using var reader = new BinaryReader(new MemoryStream(data));
        string genre = reader.ReadString();
        int length = reader.ReadInt32();
        if (length is <= 0 or > ChartLimit) throw new InvalidDataException();
        byte[] chart = reader.ReadBytes(length);
        string wave = Wave(chart);
        int size = data.Length - (int)reader.BaseStream.Position;
        if (size is <= 0 or > AudioLimit) throw new InvalidDataException();
        byte[] audio = reader.ReadBytes(size);
        if (Owned(library, Describe(data))) return false;

        Directory.CreateDirectory(root);
        string folder = Category(root, genre);
        string destination = Path.Combine(folder, expected);
        if (Directory.Exists(destination))
        {
            if (Owned([Path.Combine(destination, "chart.tja")], Describe(data))) return false;
            throw new IOException();
        }
        string temp = Path.Combine(folder, ".receive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            File.WriteAllBytes(Path.Combine(temp, wave), audio);
            File.WriteAllBytes(Path.Combine(temp, "chart.tja"), chart);
            Directory.Move(temp, destination);
            return true;
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
}
