using Raylib_cs;

namespace TakeTaikoSimulator.Graphics
{
    // aup2 の画像を、使う少し前に裏で読んで、使い終わったら捨てる（デモ画面用。12/30）
    //   A-Style のデモの1本目は 1920×1080 の画像を148枚使う。全部いっぺんに読むと約1.2GBになるので、近いうちに使う分だけ持つ
    //   StartStreaming を呼んだときだけこの読み方になる。ほかの画面（段位の入りなど）は今までどおり
    public sealed partial class Aup2
    {
        private sealed class Use
        {
            public required string Name;
            public int First = int.MaxValue, Last = -1;   // 初めて出るコマと、最後に出るコマ
            public Task<Image?>? Decoding;
            public bool Uploaded;
        }

        private const float AheadFrames = 75f;    // どのくらい先まで読んでおくか（60コマ = 1秒）
        private const float ReadyFrames = 12f;    // 始める前に、ここまで読めていればよい
        private static readonly int MaxDecoding = Math.Clamp(Environment.ProcessorCount - 2, 2, 4);

        private List<Use>? uses;

        /// <summary>1つでも画像のファイルがあるか（素材が無いデモを出さないため）</summary>
        public bool HasAnyImage => items.Any(i => i.Image != null && File.Exists(Path.Combine(folder, i.Image)));

        public void StartStreaming()
        {
            uses = items.Where(i => i.Image != null && File.Exists(Path.Combine(folder, i.Image)))
                .GroupBy(i => i.Image!, StringComparer.OrdinalIgnoreCase)
                .Select(g => new Use { Name = g.Key, First = g.Min(i => i.Start), Last = g.Max(i => i.End) })
                .OrderBy(u => u.First).ToList();
        }

        /// <summary>毎フレーム呼ぶ（メインのスレッド）。frame のすぐ先まで画像がそろっていれば true。
        /// shown は今描いているコマ（次の絵が間に合わないときは前のコマのまま待つので、その絵は捨てない）</summary>
        public bool UpdateStreaming(float frame, float shown)
        {
            if (uses == null) return true;
            shown = MathF.Floor(Math.Min(shown, frame));
            frame = MathF.Floor(frame);   // 描くときと同じコマで見る（1コマだけの画像を、そのコマの途中で捨てないように）
            int decoding = uses.Count(u => u.Decoding is { IsCompleted: false });
            int spare = 1; bool ready = true;
            foreach (Use use in uses)
            {
                if (use.Last < shown) { Release(use); continue; }
                if (use.Last < frame && !use.Uploaded) continue;   // もう間に合わない
                if (use.First > frame + AheadFrames) break;   // 早く使う順に並んでいる
                if (use.Uploaded) continue;
                if (use.Decoding == null && decoding < MaxDecoding)
                {
                    string path = Path.Combine(folder, use.Name);
                    use.Decoding = Task.Run(() => ImagePrefetch.Decode(path));
                    decoding++;
                }
                // GPU に送るのは、急がないものは1フレームに1枚だけ（1枚 8MB あるので、まとめて送るとカクッとする）
                bool now = use.First <= frame + 2f;
                if (use.Decoding is { IsCompleted: true } done && (now || spare-- > 0))
                    Upload(use, done);
                if (!use.Uploaded && use.First <= frame + ReadyFrames) ready = false;
            }
            return ready;
        }

        /// <summary>そのコマに出る画像が全部そろっているか</summary>
        public bool CanDraw(float frame)
        {
            if (uses == null) return true;
            int whole = (int)MathF.Floor(frame);
            foreach (Use use in uses)
            {
                if (use.First > whole) break;
                if (use.Last >= whole && !use.Uploaded) return false;
            }
            return true;
        }

        private void Upload(Use use, Task<Image?> done)
        {
            use.Uploaded = true;
            use.Decoding = null;
            if (!done.IsCompletedSuccessfully || done.Result is not Image image) { textures[use.Name] = default; return; }
            Texture2D texture = Raylib.LoadTextureFromImage(image);
            Raylib.UnloadImage(image);
            if (texture.Id != 0) Raylib.SetTextureFilter(texture, TextureFilter.Bilinear);
            textures[use.Name] = texture;
        }

        private void Release(Use use)
        {
            // 読んでいる途中のものは、終わってから捨てる
            use.Decoding?.ContinueWith(t => { if (t.IsCompletedSuccessfully && t.Result is Image image) Raylib.UnloadImage(image); });
            use.Decoding = null;
            if (!use.Uploaded) { use.Uploaded = true; return; }
            if (textures.Remove(use.Name, out Texture2D texture) && texture.Id != 0) Raylib.UnloadTexture(texture);
        }

        private void StopStreaming()
        {
            if (uses == null) return;
            foreach (Use use in uses)
            {
                use.Decoding?.ContinueWith(t => { if (t.IsCompletedSuccessfully && t.Result is Image image) Raylib.UnloadImage(image); });
                use.Decoding = null;
            }
            uses = null;
        }
    }
}
