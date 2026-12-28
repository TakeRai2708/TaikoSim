using System.Collections.Concurrent;
using Raylib_cs;

namespace TakeTaikoSimulator.Graphics
{
    // 画像の先読み係（演奏画面に入るときの読み込みを速くする）
    //
    //   12/3 たけらい「難易度選んで演奏画面行くまでが長いし切り替えがスムーズじゃない」：
    //   12/3 のログで、演奏画面の準備 1.1 秒のうち、踊り子の画像だけで約 0.85 秒（500×500 の PNG 1枚 約20ms）。
    //   1枚ずつ「PNG をほどく → ふちの色を埋める（AlphaBleed）→ GPU に送る」を、メインのスレッドで順番にやっていた。
    //   GPU に送る所だけはメインのスレッドでしかできないが、その前の2つは画像ごとに別々にできる。
    //   使う画像を先に決めて、ほどく・色を埋めるまでを CPU の複数のスレッドで同時にやっておく（ここ）。
    //   読む側（SkinManager・PlayDancers）は、用意できた画像があれば GPU に送るだけにする。
    internal static class ImagePrefetch
    {
        private readonly record struct Prepared(Image Image, string? ContentKey);
        private static readonly ConcurrentDictionary<string, Prepared> ready = new(StringComparer.OrdinalIgnoreCase);

        // 用意しておく。同じ画像が何回あってもよい。終わるまで待つ（メインのスレッドから呼ぶ）
        public static void Prefetch(IEnumerable<string> fullPaths)
        {
            string[] list = fullPaths.Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(path => !ready.ContainsKey(path) && File.Exists(path)).ToArray();
            if (list.Length == 0) return;
            var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
            Parallel.ForEach(list, options, path =>
            {
                if (Decode(path, out string? key) is Image image && !ready.TryAdd(path, new Prepared(image, key)))
                    Raylib.UnloadImage(image);
            });
        }

        // 用意してあれば取り出す（取り出した画像の片付けは、取り出した側で）
        public static bool TryTake(string fullPath, out Image image) => TryTake(fullPath, out image, out _);

        public static bool TryTake(string fullPath, out Image image, out string? key)
        {
            bool found = ready.TryRemove(Normalize(fullPath), out Prepared prepared);
            image = prepared.Image;
            key = prepared.ContentKey;
            return found;
        }

        // 同じ絵を使う踊り子のフレームをまとめる。先読み時のデータを使い、描画側で PNG を読み直さない。
        internal static string ContentKey(byte[] bytes) =>
            bytes.Length + ":" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes));

        // 使わなかった画像を捨てる
        public static void Clear()
        {
            foreach (string key in ready.Keys)
                if (ready.TryRemove(key, out Prepared prepared)) Raylib.UnloadImage(prepared.Image);
        }

        // 画像ファイルを1枚ほどく（どのスレッドからでもよい。GPU は使わない）。読めなければ null
        //   踊り子の画像は、透明な所の色を埋めておく（SkinManager と同じ決まり）
        public static Image? Decode(string fullPath) => Decode(fullPath, out _);

        private static Image? Decode(string fullPath, out string? key)
        {
            key = null;
            try
            {
                byte[] data = File.ReadAllBytes(fullPath);
                Image image = Raylib.LoadImageFromMemory(Path.GetExtension(fullPath).ToLowerInvariant(), data);
                if (image.Width <= 0 || image.Height <= 0)
                {
                    Raylib.UnloadImage(image);
                    return null;
                }
                if (NeedsBleed(fullPath))
                {
                    key = ContentKey(data);
                    AlphaBleed.Apply(ref image);
                }
                return image;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // 踊り子の画像は動きながら半端な場所に描かれるので、ふちの黒いにじみが目立つ（Graphics/AlphaBleed.cs）
        //   名札の絵も、大きくしたり小さくしたりして描くので同じ（12/28。着せ替えの 1.4 倍で、絵のまわりに灰色の線が見えた）
        public static bool NeedsBleed(string fullPath)
        {
            string path = fullPath.Replace('\\', '/');
            return path.Contains("/Dancer/", StringComparison.OrdinalIgnoreCase) || path.Contains("/NamePlate/Plates/", StringComparison.OrdinalIgnoreCase);
        }

        // aup2（AviUtl2 のプロジェクト）が使う画像の場所。読む側（PlayBackground.Aup2Clip）と同じく、
        //   作者の PC の場所は使わず、プロジェクトと同じフォルダの同じ名前の画像にする
        public static IEnumerable<string> Aup2Images(string aup2FullPath)
        {
            if (!File.Exists(aup2FullPath)) yield break;
            string folder = Path.GetDirectoryName(aup2FullPath) ?? "";
            foreach (string line in ReadLines(aup2FullPath))
            {
                if (!line.StartsWith("ファイル=", StringComparison.Ordinal)) continue;
                string file = line["ファイル=".Length..].Replace('\\', '/');
                string name = file[(file.LastIndexOf('/') + 1)..];
                string extension = Path.GetExtension(name).ToLowerInvariant();
                if (name.Length > 0 && extension is ".png" or ".jpg" or ".jpeg" or ".bmp")
                    yield return Path.Combine(folder, name);
            }
        }

        private static string[] ReadLines(string path)
        {
            try { return File.ReadAllLines(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        private static string Normalize(string path)
        {
            try { return Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
        }
    }
}
