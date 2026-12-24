using System.Text;
using System.Text.Json;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Online;

// みんなで段位（12/24）：段位1つぶん（条件と、課題曲ぜんぶの譜面・音源）をまとめて配る
//   ・送るのは中身だけ。フォルダの名前・画像・解禁条件は送らない。受け取った側が、決まった名前のファイルに書き直す
//   ・選んだ人も、配ったものと同じファイルで遊ぶ（全員が同じ譜面になるように）
//   ・置き場所は「データのフォルダ/OnlineDan/中身のハッシュ/」。曲の一覧・段位の一覧には出ない
internal static class SharedDan
{
    public const int MaxSongs = 8;
    const int Keep = 5;   // 取っておく段位の数（古いものから消す）
    static readonly byte[] Magic = "TTDAN1"u8.ToArray();
    static string DefaultRoot => DataPaths.Data("OnlineDan");

    // 大きすぎて配れない（合計が SongLimit をこえた・曲が多すぎる）
    internal sealed class TooLargeException : Exception;

    public static bool Is(byte[] data) => data.AsSpan().StartsWith(Magic);

    public static bool IsOffer(string[] offer) => offer.Length == 4 && offer[0] == "dan";

    sealed record Song(CourseType Course, string Genre, bool Hidden, byte[] Chart, byte[] Audio);
    sealed record Data(string Title, int Index, DanThreshold Gauge, DanExam[] Exams, Song[] Songs);

    public static byte[] Pack(DanCourse course)
    {
        if (course.Songs.Count is 0 or > MaxSongs) throw new TooLargeException();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Magic);
        writer.Write(Clean(course.Title, "段位"));
        writer.Write(course.DanIndex);
        writer.Write(course.Gauge.Red);
        writer.Write(course.Gauge.Gold);
        writer.Write(course.Exams.Count);
        foreach (DanExam exam in course.Exams)
        {
            writer.Write((int)exam.Type);
            writer.Write(exam.Thresholds.Length);
            foreach (DanThreshold t in exam.Thresholds) { writer.Write(t.Red); writer.Write(t.Gold); }
        }
        writer.Write(course.Songs.Count);
        foreach (DanSong song in course.Songs)
        {
            byte[] chart = SharedSong.Read(song.FullPath, SharedSong.ChartLimit);
            byte[] audio = SharedSong.Read(Path.Combine(Path.GetDirectoryName(song.FullPath)!, SharedSong.Wave(chart)), SharedSong.AudioLimit);
            writer.Write((int)song.Course);
            writer.Write(Clean(song.Genre, ""));
            writer.Write(song.IsHidden);
            writer.Write(chart.Length);
            writer.Write(chart);
            writer.Write(audio.Length);
            writer.Write(audio);
            if (stream.Length > RoomCore.SongLimit) throw new TooLargeException();
        }
        return stream.ToArray();
    }

    static string Clean(string text, string empty)
    {
        string clean = new string(text.Where(c => !char.IsControl(c)).Take(64).ToArray()).Trim();
        return clean.Length > 0 ? clean : empty;
    }

    // 相手から来たものなので、数・長さを全部確かめながら読む。おかしければ InvalidDataException
    static Data Read(byte[] data)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data));
            static void Check(bool ok) { if (!ok) throw new InvalidDataException(); }
            static bool Plain(string text) => text.Length <= 64 && !text.Any(char.IsControl);
            Check(reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic));
            string title = reader.ReadString();
            Check(Plain(title) && title.Length > 0);
            int index = reader.ReadInt32();
            var gauge = new DanThreshold(reader.ReadInt64(), reader.ReadInt64());
            Check(gauge.Red is >= 0 and <= 100 && gauge.Gold is >= 0 and <= 100);
            int count = reader.ReadInt32();
            Check(count is >= 0 and <= 16);
            var exams = new DanExam[count];
            for (int i = 0; i < count; i++)
            {
                int type = reader.ReadInt32(), length = reader.ReadInt32();
                Check(Enum.IsDefined((DanExamType)type) && length is >= 1 and <= MaxSongs);
                var thresholds = new DanThreshold[length];
                for (int k = 0; k < length; k++)
                {
                    thresholds[k] = new(reader.ReadInt64(), reader.ReadInt64());
                    Check(thresholds[k].Red is >= 0 and <= 100_000_000 && thresholds[k].Gold is >= 0 and <= 100_000_000);
                }
                exams[i] = new DanExam { Type = (DanExamType)type, Thresholds = thresholds };
            }
            count = reader.ReadInt32();
            Check(count is >= 1 and <= MaxSongs);
            var songs = new Song[count];
            for (int i = 0; i < count; i++)
            {
                int course = reader.ReadInt32();
                string genre = reader.ReadString();
                Check(course is >= 0 and <= 4 && Plain(genre));
                bool hidden = reader.ReadBoolean();
                byte[] Blob(int limit)
                {
                    int length = reader.ReadInt32();
                    Check(length > 0 && length <= limit && length <= reader.BaseStream.Length - reader.BaseStream.Position);
                    return reader.ReadBytes(length);
                }
                songs[i] = new Song((CourseType)course, genre, hidden, Blob(SharedSong.ChartLimit), Blob(SharedSong.AudioLimit));
                SharedSong.Wave(songs[i].Chart);   // 音源の名前が安全か
            }
            Check(reader.BaseStream.Position == reader.BaseStream.Length && exams.All(e => e.Thresholds.Length == 1 || e.Thresholds.Length == count));
            return new Data(title, index, gauge, exams, songs);
        }
        catch (Exception e) when (e is IOException or ArgumentException or FormatException) { throw new InvalidDataException(); }
    }

    // 配布の情報（SharedSong.Describe と同じ4つ）：「dan」・中身のハッシュ・曲の数・「段位道場　題名」
    public static string[] Describe(byte[] data)
    {
        Data dan = Read(data);
        return ["dan", SharedSong.Hash(data), dan.Songs.Length.ToString(), $"段位道場　{dan.Title}"];
    }

    static bool IsHash(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigitUpper);

    // もう受け取ってあれば、その dan.json の場所
    public static string? Find(string[] info, string? root = null)
    {
        if (!IsOffer(info) || !IsHash(info[1])) throw new InvalidDataException();
        string path = Path.Combine(root ?? DefaultRoot, info[1], DanJson.JsonName);
        return File.Exists(path) ? path : null;
    }

    // 保存して、dan.json の場所を返す
    public static string Save(byte[] data, string expected, string? root = null)
    {
        if (!IsHash(expected) || SharedSong.Hash(data) != expected) throw new InvalidDataException();
        root ??= DefaultRoot;
        Data dan = Read(data);
        string folder = Path.Combine(root, expected), json = Path.Combine(folder, DanJson.JsonName);
        if (File.Exists(json)) return json;
        string temp = Path.Combine(root, ".receive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            for (int i = 0; i < dan.Songs.Length; i++)
            {
                string place = Path.Combine(temp, (i + 1).ToString());
                Directory.CreateDirectory(place);
                File.WriteAllBytes(Path.Combine(place, SharedSong.Wave(dan.Songs[i].Chart)), dan.Songs[i].Audio);
                File.WriteAllBytes(Path.Combine(place, "chart.tja"), dan.Songs[i].Chart);
            }
            WriteJson(Path.Combine(temp, DanJson.JsonName), dan);
            Directory.Move(temp, folder);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
        Prune(root, folder);
        return json;
    }

    static void WriteJson(string path, Data dan)
    {
        using var file = File.Create(path);
        using var json = new Utf8JsonWriter(file);
        void Threshold(DanThreshold t) { json.WriteStartObject(); json.WriteNumber("red", t.Red); json.WriteNumber("gold", t.Gold); json.WriteEndObject(); }
        json.WriteStartObject();
        json.WriteString("title", dan.Title);
        json.WriteNumber("danIndex", dan.Index);
        json.WriteStartArray("danSongs");
        for (int i = 0; i < dan.Songs.Length; i++)
        {
            json.WriteStartObject();
            json.WriteString("path", $"{i + 1}/chart.tja");
            json.WriteNumber("difficulty", (int)dan.Songs[i].Course);
            json.WriteString("genre", dan.Songs[i].Genre);
            json.WriteBoolean("isHidden", dan.Songs[i].Hidden);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WritePropertyName("conditionGauge");
        Threshold(dan.Gauge);
        json.WriteStartArray("conditions");
        foreach (DanExam exam in dan.Exams)
        {
            json.WriteStartObject();
            json.WriteString("type", exam.Type.ToString().ToLowerInvariant());
            json.WritePropertyName("threshold");
            if (exam.PerSong) json.WriteStartArray();
            foreach (DanThreshold t in exam.Thresholds) Threshold(t);
            if (exam.PerSong) json.WriteEndArray();
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    // 古い段位を消す。自分で作ったフォルダ（名前がハッシュ）だけ。消せなくても、遊ぶのには困らない
    static void Prune(string root, string current)
    {
        try
        {
            foreach (var old in new DirectoryInfo(root).EnumerateDirectories().Where(d => IsHash(d.Name) && d.FullName != Path.GetFullPath(current))
                .OrderByDescending(d => d.CreationTimeUtc).Skip(Keep - 1).ToArray()) old.Delete(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
