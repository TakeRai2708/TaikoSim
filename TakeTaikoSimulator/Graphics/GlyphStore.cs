using System.IO.Compression;
using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Graphics
{
    // 計算した文字の絵（距離の画像）を、ファイルに残しておく所。フォント1つにつき1つ（12/30）
    //   S25 で、選曲に入るときに 1280 文字の計算で 1.1 秒、スキンの読み込みで 1.8 秒止まっていた。計算は1回だけにして、次からは読むだけにする
    //   今はスマホだけで使う。読めない・こわれているときは、そこから先を捨てて、いつもどおり計算する
    //   どのスレッドから使ってもよい
    internal sealed class GlyphStore
    {
        // 文字1つ分。Pixels が null なら絵の無い文字（空白など）。Absent はフォントに無い文字
        internal sealed class Item
        {
            public int Codepoint, Width, Height;
            public float OffsetX, OffsetY, Advance;
            public byte[]? Pixels;
            public bool Absent;
        }

        private const int Magic = 0x31474B54;    // TKG1。文字の作り方（DynamicFont の大きさ・すき間の埋め方など）を変えたら、変える
        private const int MaxItems = 8000;       // 縮めて1文字 1〜3KB くらい
        private const int MaxSide = 1024;

        private readonly object gate = new();
        private readonly Dictionary<int, byte[]> packed = new();   // 縮めたまま持っておく
        private readonly string? path;
        public int Count { get { lock (gate) return packed.Count; } }

        public GlyphStore(string fontPath)
        {
            try
            {
                var info = new FileInfo(fontPath);
                string key = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
                string name = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..24];
                path = Path.Combine(DataPaths.Data("Cache"), "Glyphs", name + ".bin");
                Read();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine($"[Font] 残した文字を読めませんでした：{ex.Message}"); }
        }

        // ファイル：Magic のあとに「長さ・確かめる数・縮めた中身」が並ぶ
        private void Read()
        {
            if (!File.Exists(path)) return;
            byte[] all = File.ReadAllBytes(path!);
            int at = 4, good = 0;
            if (all.Length >= 4 && BitConverter.ToInt32(all, 0) == Magic)
            {
                good = 4;
                while (at + 12 <= all.Length)
                {
                    int code = BitConverter.ToInt32(all, at), length = BitConverter.ToInt32(all, at + 4);
                    if (length <= 0 || length > all.Length - at - 12) break;
                    ReadOnlySpan<byte> body = all.AsSpan(at + 12, length);
                    if (BitConverter.ToUInt32(all, at + 8) != Check(code, body)) break;
                    packed[code] = body.ToArray();
                    good = at += 12 + length;
                }
            }
            if (good == all.Length) return;
            Console.WriteLine($"[Font] 残した文字の {all.Length - good} バイトがこわれていたので捨てました");
            using FileStream file = new(path!, FileMode.Open, FileAccess.Write);
            file.SetLength(good);
        }

        private static uint Check(int code, ReadOnlySpan<byte> body)
        {
            uint hash = 2166136261u ^ (uint)code;
            foreach (byte b in body) hash = (hash ^ b) * 16777619u;
            return hash;
        }

        public bool Has(int code) { lock (gate) return packed.ContainsKey(code); }

        // 残してある文字を取り出す。無い文字は rest に入れる
        public List<Item> Take(int[] codes, out int[] rest)
        {
            var found = new List<(int Code, byte[] Data)>();
            var missing = new List<int>();
            lock (gate)
                foreach (int code in codes)
                    if (packed.TryGetValue(code, out byte[]? data)) found.Add((code, data)); else missing.Add(code);
            var items = new Item?[found.Count];
            if (found.Count < 8) for (int i = 0; i < items.Length; i++) items[i] = Unpack(found[i].Code, found[i].Data);
            else Parallel.For(0, items.Length, i => items[i] = Unpack(found[i].Code, found[i].Data));
            for (int i = 0; i < items.Length; i++) if (items[i] == null) missing.Add(found[i].Code);
            rest = missing.ToArray();
            return items.OfType<Item>().ToList();
        }

        // 新しく作った文字を足して、ファイルにも書く（呼んだスレッドで縮めて書くので、裏で呼ぶ）
        public void Add(IEnumerable<Item> items)
        {
            var added = new List<(int Code, byte[] Data)>();
            foreach (Item item in items) added.Add((item.Codepoint, Pack(item)));
            lock (gate)
            {
                added.RemoveAll(a => packed.Count >= MaxItems || !packed.TryAdd(a.Code, a.Data));
                if (added.Count == 0 || path == null) return;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var buffer = new MemoryStream();
                    using var write = new BinaryWriter(buffer);
                    using FileStream file = new(path, FileMode.Append, FileAccess.Write);
                    if (file.Position == 0) write.Write(Magic);
                    foreach (var (code, data) in added) { write.Write(code); write.Write(data.Length); write.Write(Check(code, data)); write.Write(data); }
                    write.Flush();
                    file.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine($"[Font] 文字を残せませんでした：{ex.Message}"); }
            }
        }

        private static byte[] Pack(Item item)
        {
            using var to = new MemoryStream();
            using (var write = new BinaryWriter(to, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                write.Write((byte)(item.Absent ? 2 : item.Pixels == null ? 1 : 0));
                write.Write(item.Width); write.Write(item.Height);
                write.Write(item.OffsetX); write.Write(item.OffsetY); write.Write(item.Advance);
            }
            if (item.Pixels != null)
                using (var zip = new DeflateStream(to, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(item.Pixels);
            return to.ToArray();
        }

        private static Item? Unpack(int code, byte[] data)
        {
            try
            {
                using var from = new MemoryStream(data);
                using var read = new BinaryReader(from);
                byte kind = read.ReadByte();
                var item = new Item { Codepoint = code, Absent = kind == 2, Width = read.ReadInt32(), Height = read.ReadInt32(),
                    OffsetX = read.ReadSingle(), OffsetY = read.ReadSingle(), Advance = read.ReadSingle() };
                if (kind != 0) return item;
                if (item.Width is <= 0 or > MaxSide || item.Height is <= 0 or > MaxSide) return null;
                item.Pixels = new byte[item.Width * item.Height];
                using var zip = new DeflateStream(from, CompressionMode.Decompress);
                zip.ReadExactly(item.Pixels);
                return item;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { return null; }
        }
    }
}
