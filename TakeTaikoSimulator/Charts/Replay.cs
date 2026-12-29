using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Charts;

// リプレイ1打ぶん
//   JudgeMs   … 判定した時刻（譜面の時刻。演奏したときの値そのまま）
//   AdvanceMs … その打を処理する前に、見逃しと分岐をどこまで進めてあったか。ふつうは JudgeMs と同じ。
//               キーは1コマ遅れて届くことがあり、そのときは JudgeMs より後ろになる。これが無いと、見逃しの境目でまれに結果が変わる
public readonly record struct ReplayHit(DrumPart Part, double JudgeMs, double AdvanceMs);

// 演奏1回ぶんのリプレイ（12/29 たけらい「リプレイ作ってそこから動画化すればよくない？」）
//   動画ではなく「どこを・いつ叩いたか」だけを残す。判定は叩いた時刻と譜面だけで決まるので、同じ演奏になる
public sealed class ReplayData
{
    // 曲
    public string Title = "";
    public string Key = "";                 // SongHistory.KeyFor（Songs からの場所）
    public byte[] ChartHash = [];           // .tja の SHA-256。書きかえられた譜面では再生しない
    public CourseType Course;
    public int Level;

    // だれが・いつ
    public DateTime PlayedAt;
    public int Profile;
    public string Player = "";

    // 結果（再生した結果と比べるのにも使う）
    public long Score;
    public int Good, Ok, Bad, Roll, MaxCombo;
    public PlayResult Result;
    public bool NotSaved;                   // 記録に残らない演奏だった（遅い演奏・ゲスト）
    public SongBestRecord Before;           // 演奏する前の自己ベスト（「ベストスコア更新」を同じ所で出すため）

    // 演奏オプション
    public double PlaySpeed = 1;
    public float HiSpeed = 1;
    public bool Doron, Abekobe;
    public NoteRandom Random;

    // 中身
    public bool[] IsKa = [];                // 音符ごと：カッか（あべこべ・ランダムで入れかわったあとの並び）
    public List<ReplayHit> Hits = [];

    // 消さない印（保護）
    public bool Protected;

    public bool IsNewBest => !NotSaved && Score > Before.Score;

    /// <summary>演奏したときのオプション（札を出す用）</summary>
    public GameConfig Options() => new()
    {
        HiSpeed = HiSpeed, Doron = Doron, Abekobe = Abekobe, Random = Random, PlaySpeed = (float)PlaySpeed, AutoPlay = false,
    };

    // ===== 譜面 =====

    public static byte[] HashOf(string chartPath) => SHA256.HashData(File.ReadAllBytes(chartPath));

    /// <summary>今の音符の並びを残す</summary>
    public static bool[] NoteColors(Course course) => course.Notes.Select(n => n.Type is NoteType.Ka or NoteType.BigKa).ToArray();

    /// <summary>残した並びに戻す（あべこべ・ランダム）。音符の数が違えば false</summary>
    public bool ApplyColors(Course course)
    {
        if (IsKa.Length != course.Notes.Count) return false;
        bool changed = false;
        for (int i = 0; i < IsKa.Length; i++)
        {
            Note note = course.Notes[i];
            NoteType type = note.Type switch
            {
                NoteType.Don or NoteType.Ka => IsKa[i] ? NoteType.Ka : NoteType.Don,
                NoteType.BigDon or NoteType.BigKa => IsKa[i] ? NoteType.BigKa : NoteType.BigDon,
                _ => note.Type,
            };
            changed |= type != note.Type;
            note.Type = type;
        }
        if (changed) SeNotes.Assign(course);
        return true;
    }

    // ===== ファイル（.ttr） =====
    //   "TTRP" 版(1) 保護(1) ｜ 見出し（一覧で使う。ここまでは圧縮しない） ｜ 中身（圧縮）
    //   保護の印は、いつも頭から5バイト目。付け外しで、ほかの所を書き直さなくてよい
    private static ReadOnlySpan<byte> Magic => "TTRP"u8;
    private const byte Version = 1;
    public const int ProtectedOffset = 5;
    private const int MaxHits = 1_000_000, MaxNotes = 1_000_000;

    public void Write(Stream stream)
    {
        using var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(Version);
        w.Write(Protected);
        w.Write(Title); w.Write(Key);
        w.Write((byte)ChartHash.Length); w.Write(ChartHash);
        w.Write((byte)Course); w.Write(Level);
        w.Write(PlayedAt.ToUniversalTime().Ticks); w.Write(Profile); w.Write(Player);
        w.Write(Score); w.Write(Good); w.Write(Ok); w.Write(Bad); w.Write(Roll); w.Write(MaxCombo);
        w.Write((byte)Result); w.Write(NotSaved);
        w.Write((int)Before.Clear); w.Write(Before.Score); w.Write(Before.Rank);
        w.Write(PlaySpeed); w.Write(HiSpeed); w.Write(Doron); w.Write(Abekobe); w.Write((byte)Random);
        w.Flush();

        using var zip = new DeflateStream(stream, CompressionLevel.Optimal, leaveOpen: true);
        using var body = new BinaryWriter(zip);
        body.Write(IsKa.Length);
        foreach (bool ka in IsKa) body.Write(ka);
        body.Write(Hits.Count);
        foreach (ReplayHit hit in Hits)
        {
            bool late = hit.AdvanceMs != hit.JudgeMs;
            body.Write((byte)((int)hit.Part | (late ? 0x80 : 0)));
            body.Write(hit.JudgeMs);
            if (late) body.Write(hit.AdvanceMs);
        }
    }

    /// <summary>読む。body が false なら見出しだけ（一覧用）。形が違えば InvalidDataException・EndOfStreamException</summary>
    public static ReplayData Read(Stream stream, bool body = true)
    {
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (!r.ReadBytes(4).AsSpan().SequenceEqual(Magic)) throw new InvalidDataException("リプレイのファイルではありません");
        if (r.ReadByte() is var version && version != Version) throw new InvalidDataException($"このバージョンでは読めないリプレイです（形式 {version}）");
        var data = new ReplayData
        {
            Protected = r.ReadBoolean(),
            Title = r.ReadString(), Key = r.ReadString(),
            ChartHash = r.ReadBytes(r.ReadByte()),
            Course = (CourseType)r.ReadByte(), Level = r.ReadInt32(),
            PlayedAt = Time(r.ReadInt64()), Profile = r.ReadInt32(), Player = r.ReadString(),
            Score = r.ReadInt64(), Good = r.ReadInt32(), Ok = r.ReadInt32(), Bad = r.ReadInt32(), Roll = r.ReadInt32(), MaxCombo = r.ReadInt32(),
            Result = (PlayResult)r.ReadByte(), NotSaved = r.ReadBoolean(),
            Before = new SongBestRecord((SongClearType)r.ReadInt32(), r.ReadInt64(), r.ReadInt32()),
            PlaySpeed = r.ReadDouble(), HiSpeed = r.ReadSingle(), Doron = r.ReadBoolean(), Abekobe = r.ReadBoolean(), Random = (NoteRandom)r.ReadByte(),
        };
        if (!Enum.IsDefined(data.Course) || !Enum.IsDefined(data.Result) || !Enum.IsDefined(data.Random)
            || !(data.PlaySpeed is >= 0.1 and <= 10) || !(data.HiSpeed is > 0 and <= 100))
            throw new InvalidDataException("リプレイの中身が正しくありません");
        if (!body) return data;

        using var zip = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
        using var b = new BinaryReader(zip);
        data.IsKa = new bool[Count(b, MaxNotes)];
        for (int i = 0; i < data.IsKa.Length; i++) data.IsKa[i] = b.ReadBoolean();
        int hits = Count(b, MaxHits);
        for (int i = 0; i < hits; i++)
        {
            byte part = b.ReadByte();
            double judge = b.ReadDouble(), advance = (part & 0x80) != 0 ? b.ReadDouble() : judge;
            if ((part & 0x7f) > (int)DrumPart.P2RightKa || !double.IsFinite(judge) || !double.IsFinite(advance))
                throw new InvalidDataException("リプレイの中身が正しくありません");
            data.Hits.Add(new ReplayHit((DrumPart)(part & 0x7f), judge, advance));
        }
        return data;

        static int Count(BinaryReader r, int max) => r.ReadInt32() is var n && n >= 0 && n <= max ? n
            : throw new InvalidDataException("リプレイの中身が正しくありません");
        static DateTime Time(long ticks) => ticks >= 0 && ticks <= DateTime.MaxValue.Ticks ? new DateTime(ticks, DateTimeKind.Utc).ToLocalTime()
            : throw new InvalidDataException("リプレイの日時が正しくありません");
    }
}

// リプレイの置き場所（Replays フォルダ）
//   新しい 50 件を残す。保護したもの・その曲と難易度でいちばん点の高いものは、数に入れずに残す
public static class ReplayStore
{
    public const string Extension = ".ttr";
    public const int KeepCount = 50;

    public static string Folder => DataPaths.Data("Replays");

    public sealed record Entry(string Path, ReplayData Data);

    private static readonly object gate = new();
    private static Task saving = Task.CompletedTask;

    /// <summary>裏で保存する（リザルトへ行くときに画面を止めないため）</summary>
    public static void SaveInBackground(ReplayData data)
    {
        lock (gate)
            saving = saving.ContinueWith(_ =>
            {
                try
                {
                    Save(data);
                    Prune();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Console.WriteLine($"[リプレイ] 保存できませんでした: {ex.Message}"); }
            }, TaskScheduler.Default);
    }

    /// <summary>終わるとき・一覧を開くとき：書いている途中のものを待つ</summary>
    public static void WaitForSave()
    {
        Task current;
        lock (gate) current = saving;
        try { current.Wait(5000); } catch (AggregateException) { }
    }

    public static string Save(ReplayData data)
    {
        Directory.CreateDirectory(Folder);
        string path = System.IO.Path.Combine(Folder, $"{data.PlayedAt:yyyyMMdd_HHmmss_fff}{Extension}");
        string temporary = path + ".tmp";   // 途中で止まっても、こわれたファイルを残さない
        using (FileStream file = File.Create(temporary)) data.Write(file);
        File.Move(temporary, path, overwrite: true);
        return path;
    }

    public static ReplayData Load(string path)
    {
        using FileStream file = File.OpenRead(path);
        return ReplayData.Read(file);
    }

    /// <summary>見出しだけの一覧（新しい順）。読めないファイルは出さない・さわらない</summary>
    public static List<Entry> List()
    {
        var list = new List<Entry>();
        if (!Directory.Exists(Folder)) return list;
        foreach (string path in Directory.EnumerateFiles(Folder, "*" + Extension))
        {
            try
            {
                using FileStream file = File.OpenRead(path);
                list.Add(new Entry(path, ReplayData.Read(file, body: false)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or FormatException)
            { Console.WriteLine($"[リプレイ] {System.IO.Path.GetFileName(path)} を読めません: {ex.Message}"); }
        }
        return list.OrderByDescending(e => e.Data.PlayedAt).ToList();
    }

    /// <summary>その曲・難易度・プレイヤーで、いちばん点の高いリプレイ</summary>
    public static HashSet<string> BestPaths(IEnumerable<Entry> list) => list.Where(e => !e.Data.NotSaved)
        .GroupBy(e => (e.Data.Profile, e.Data.Key.ToUpperInvariant(), e.Data.Course))
        .Select(g => g.OrderByDescending(e => e.Data.Score).ThenByDescending(e => e.Data.PlayedAt).First().Path)
        .ToHashSet();

    public static void SetProtected(string path, bool on)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        file.Position = ReplayData.ProtectedOffset;
        file.WriteByte(on ? (byte)1 : (byte)0);
    }

    // 多くなったぶんを、古いものから消す
    internal static void Prune()
    {
        List<Entry> list = List();
        HashSet<string> best = BestPaths(list);
        foreach (Entry old in list.Where(e => !e.Data.Protected && !best.Contains(e.Path)).Skip(KeepCount)) File.Delete(old.Path);
    }
}
