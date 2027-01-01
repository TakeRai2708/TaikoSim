using System.Numerics;
using System.Text.Json;
using Raylib_cs;
using TakeTaikoSimulator.Diagnostics;

namespace TakeTaikoSimulator.Graphics
{
    // 演奏画面の下で踊るダンサー（TaikøNauts の Image/04.EnsoGame/Dancer/）
    //   11/19 たけらい「背景のダンサー表示」。作りは TaikøNauts の説明書（TAIKONAUTS-SPEC.md の 8. Dancer）どおり：
    //   ・Dancer/[組]/MainConfig.json … dancerShowCount（何人）、dancerTypeLock（その場所に出す個体。-1 でランダム）、
    //     dancerGaugePercent（魂ゲージが何%で出てくるか）
    //   ・Dancer/[組]/[個体]/Config.json … 登場・ループ・退場の長さ（小節）、場所（dancerInX/Y・LoopX/Y・OutX/Y）、基準点(BasePoint)、使う画像の順番
    //   ・In … 連番画像。Loop … Anime.aup2（あれば。無ければ連番画像）。Out … useSameMotionForInOut なら In の逆再生
    //   場所の数字は、連番画像なら基準点(7 = 下のまん中)の場所、aup2 ならキャンバスの左上（A-Style の 0番：
    //   In は (960,1080) を下のまん中にした 540×630、Loop は 550×630 のキャンバスの左上が (685,450) で、ちょうど重なる）
    //   ゲージが下がって条件を割ったら退場、また上がったら登場する（推測なんだけど、OpenTaiko も同じ動き）
    //   重さ対策：連番は1コマおきに読み、まわりの透明を切り取り、同じ中身のファイルは1枚にまとめる
    public sealed class PlayDancers
    {
        private const string Root = "Image/04.EnsoGame/Dancer/";

        // ===== スキンから読んだもの（曲ごとにランダムで選び直す） =====
        private sealed class Frame
        {
            public Texture2D Texture;
            public float OffsetX, OffsetY;   // 切り取る前の画像の左上から、残した部分の左上まで
            public float Width, Height;      // 切り取る前の画像の大きさ
        }

        private sealed class DancerType
        {
            public Frame?[] In = Array.Empty<Frame?>();     // dancerInMotionIndex の順（読まなかったコマは null）
            public Frame?[] Out = Array.Empty<Frame?>();
            public Frame?[] Loop = Array.Empty<Frame?>();
            public PlayBackground.Aup2Clip? LoopClip;
            public PlayBackground.Aup2Clip? InClip, OutClip;   // In/Anime.aup2・Out/Anime.aup2（R-Style はこれでジャンプして出てくる）
            public bool OutReversesIn = true;   // useSameMotionForInOut：退場は登場の逆再生
            public float InMeasures = 1, LoopMeasures = 4, OutMeasures = 1;
            public int InBase = 7, LoopBase = 7, OutBase = 7;
            public float[] InX = Array.Empty<float>(), InY = Array.Empty<float>();
            public float[] LoopX = Array.Empty<float>(), LoopY = Array.Empty<float>();
            public float[] OutX = Array.Empty<float>(), OutY = Array.Empty<float>();
        }

        private static DancerType?[] slotTypes = Array.Empty<DancerType?>();
        private static float[] slotPercent = Array.Empty<float>();
        private static bool still;   // 静止画：踊りの1枚だけを出す（登場・退場の動きも無し）
        private static readonly List<Texture2D> loaded = new();
        internal static IReadOnlyList<Texture2D> LoadedTextures => loaded;   // 演奏の前に GPU で準備しておく用（SkinManager.WarmTextures）
        internal static int LoadCount { get; private set; }   // 捨てた絵の番号は使い回されるので、読み直した回数で見分ける

        // ===== 1曲ぶんの動き =====
        private enum State { Hidden, In, Loop, Out }
        private State[] state = Array.Empty<State>();
        private double[] progress = Array.Empty<double>(); // 登場・退場の進み具合(0〜1)
        // おどりのくり返しは全員で同じ時計を使う(TaikøNauts は全員が同じポーズでそろっている)
        private bool loopStarted;
        private double sharedMeasures;

        public static void Unload()
        {
            foreach (Texture2D texture in loaded) Raylib.UnloadTexture(texture);
            loaded.Clear();
            LoadCount++;
            slotTypes = Array.Empty<DancerType?>();
            slotPercent = Array.Empty<float>();
        }

        // 出す組と個体を決めたもの（まだ読んでいない）
        public sealed record Plan(string Set, int[] Types, float[] Percents);

        // 組を1つ選んで、出す個体を決めて読み込む（PlayBackground.Randomize から。曲の読み込み中）
        public static void Randomize(string? set) => Load(Choose(set));

        // 出す個体を決める（画像はまだ読まない）。出さないなら null
        public static Plan? Choose(string? set)
        {
            if (set == null) return null;
            try
            {
                JsonElement main = ReadJson(set + "/MainConfig.json");
                if (main.ValueKind != JsonValueKind.Object) return null;
                int count = Math.Clamp(ReadInt(main, "dancerShowCount", 0), 0, 16);
                int[] locks = ReadInts(main, "dancerTypeLock");
                float[] percents = ReadFloats(main, "dancerGaugePercent");
                string full = PlayBackground.FullPath(set);
                int[] available = Directory.EnumerateDirectories(full)
                    .Select(path => int.TryParse(Path.GetFileName(path), out int n) ? n : -1)
                    .Where(n => n >= 0).OrderBy(n => n).ToArray();
                if (available.Length == 0 || count == 0) return null;
                var types = new int[count];
                for (int i = 0; i < count; i++)
                {
                    int want = i < locks.Length ? locks[i] : -1;
                    types[i] = want >= 0 && available.Contains(want) ? want : available[Random.Shared.Next(available.Length)];
                }
                return new Plan(set, types, Enumerable.Range(0, count).Select(i => i < percents.Length ? percents[i] : 0f).ToArray());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
            {
                Console.WriteLine($"[Dancer] 読み込みに失敗しました: {ex.Message}");
                return null;
            }
        }

        // 決めた個体が使う画像（先読み用。Graphics/ImagePrefetch.cs）。読む所（LoadType）と同じ決まりで集める
        public static IEnumerable<string> ImagePaths(Plan? plan, bool still = false)
        {
            if (plan == null) yield break;
            foreach (int type in plan.Types.Distinct())
            {
                string folder = plan.Set + "/" + type;
                JsonElement config = ReadJson(folder + "/Config.json");
                if (config.ValueKind != JsonValueKind.Object) continue;
                bool sameImage = ReadBool(config, "useSameImageForInOut", true);
                bool sameMotion = ReadBool(config, "useSameMotionForInOut", true);
                string outFolder = folder + (sameImage ? "/In" : "/Out");
                if (still)
                {
                    string clip = PlayBackground.FullPath(folder + "/Loop/Anime.aup2");
                    foreach (string path in File.Exists(clip) ? ImagePrefetch.Aup2Images(clip)
                        : SequencePaths(folder + "/Loop", ReadInts(config, "dancerLoopMotionIndex")).Where(File.Exists).Take(1)) yield return path;
                    continue;
                }
                foreach (string path in SequencePaths(folder + "/In", ReadInts(config, "dancerInMotionIndex"))) yield return path;
                if (!sameMotion)
                    foreach (string path in SequencePaths(outFolder, ReadInts(config, "dancerOutMotionIndex"))) yield return path;
                foreach (string path in ImagePrefetch.Aup2Images(PlayBackground.FullPath(folder + "/In/Anime.aup2"))) yield return path;
                if (!sameMotion)
                    foreach (string path in ImagePrefetch.Aup2Images(PlayBackground.FullPath(outFolder + "/Anime.aup2"))) yield return path;
                string loopClip = PlayBackground.FullPath(folder + "/Loop/Anime.aup2");
                if (File.Exists(loopClip))
                    foreach (string path in ImagePrefetch.Aup2Images(loopClip)) yield return path;
                else
                    foreach (string path in SequencePaths(folder + "/Loop", ReadInts(config, "dancerLoopMotionIndex"))) yield return path;
            }
        }

        // 決めた個体を読み込む（前に読んだものは捨てる）
        public static void Load(Plan? plan, bool stillImage = false)
        {
            Unload();
            still = stillImage;
            if (plan == null) return;
            try
            {
                var cache = new Dictionary<int, DancerType?>();
                var types = new DancerType?[plan.Types.Length];
                for (int i = 0; i < types.Length; i++)
                {
                    int type = plan.Types[i];
                    if (!cache.TryGetValue(type, out DancerType? dancer))
                    {
                        dancer = LoadType(plan.Set + "/" + type);
                        cache[type] = dancer;
                    }
                    types[i] = dancer;
                }
                slotTypes = types;
                slotPercent = plan.Percents;
                if (DebugLog.Active)
                    DebugLog.Event("踊り子", $"{plan.Set} 個体番号（表示順）={string.Join(",", plan.Types)}");
                Console.WriteLine($"[Dancer] {plan.Set}（{types.Length}人・画像 {loaded.Count}枚）");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
            {
                Console.WriteLine($"[Dancer] 読み込みに失敗しました: {ex.Message}");
                Unload();
            }
        }

        private static DancerType? LoadType(string folder)
        {
            JsonElement config = ReadJson(folder + "/Config.json");
            if (config.ValueKind != JsonValueKind.Object) return null;
            var dancer = new DancerType
            {
                InMeasures = Math.Max(0.01f, ReadFloat(config, "inMotionMeasureCount", 1)),
                LoopMeasures = Math.Max(0.01f, ReadFloat(config, "loopMotionMeasureCount", 4)),
                OutMeasures = Math.Max(0.01f, ReadFloat(config, "outMotionMeasureCount", 1)),
                InBase = ReadInt(config, "inMotionBasePoint", 7),
                LoopBase = ReadInt(config, "loopMotionBasePoint", 7),
                OutBase = ReadInt(config, "outMotionBasePoint", 7),
                InX = ReadFloats(config, "dancerInX"), InY = ReadFloats(config, "dancerInY"),
                LoopX = ReadFloats(config, "dancerLoopX"), LoopY = ReadFloats(config, "dancerLoopY"),
                OutX = ReadFloats(config, "dancerOutX"), OutY = ReadFloats(config, "dancerOutY"),
            };
            bool sameImage = ReadBool(config, "useSameImageForInOut", true);
            bool sameMotion = ReadBool(config, "useSameMotionForInOut", true);
            var files = new Dictionary<string, Frame?>();

            if (still)
            {
                dancer.LoopClip = LoadClip(folder + "/Loop/Anime.aup2");
                if (dancer.LoopClip != null) return dancer;
                // 絵が無い・何も写っていないコマは飛ばして、最初に見える1枚
                foreach (int number in ReadInts(config, "dancerLoopMotionIndex").Distinct())
                {
                    dancer.Loop = LoadSequence(folder + "/Loop", [number], files);
                    if (dancer.Loop[0] != null) break;
                }
                return dancer;
            }

            dancer.In = LoadSequence(folder + "/In", ReadInts(config, "dancerInMotionIndex"), files);
            dancer.OutReversesIn = sameMotion;
            if (!sameMotion) dancer.Out = LoadSequence(folder + (sameImage ? "/In" : "/Out"), ReadInts(config, "dancerOutMotionIndex"), files);
            // 11/22：In・Out にも Anime.aup2 があれば、そっちで動かす（R-Style の donko：下から跳ねて出てきて着地する 25コマ）。
            //   前は連番の dancerInMotionIndex（[0] の1枚だけ）を出していて、パッと出てくるだけだった
            dancer.InClip = LoadClip(folder + "/In/Anime.aup2");
            if (!sameMotion) dancer.OutClip = LoadClip(folder + (sameImage ? "/In" : "/Out") + "/Anime.aup2");

            dancer.LoopClip = LoadClip(folder + "/Loop/Anime.aup2");
            if (dancer.LoopClip == null) dancer.Loop = LoadSequence(folder + "/Loop", ReadInts(config, "dancerLoopMotionIndex"), files);
            return dancer;
        }

        private static PlayBackground.Aup2Clip? LoadClip(string relative)
        {
            if (!File.Exists(PlayBackground.FullPath(relative))) return null;
            try { return PlayBackground.Aup2Clip.Load(relative, 0, still); }
            catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or OverflowException)
            {
                Console.WriteLine($"[Dancer] {relative}: {ex.Message}");
                return null;
            }
        }

        // 連番画像を読む。同じ中身のファイルは1枚にまとめる。
        // 使う画像がたくさん(60枚より多い)ときだけ1コマおきに読む（A-Style の大きい連番の重さ対策）。
        // 11/22：少ない連番(R-Style は9枚)まで1コマおきにしていて、動きがカクカクしていた
        private static Frame?[] LoadSequence(string folder, int[] order, Dictionary<string, Frame?> files)
        {
            var frames = new Frame?[order.Length];
            var byContent = new Dictionary<string, Frame?>();
            foreach ((int i, string path) in SequenceFrames(folder, order))
            {
                if (files.TryGetValue(path, out Frame? frame)) { frames[i] = frame; continue; }
                frame = null;
                if (ImagePrefetch.TryTake(path, out Image ready, out string? preparedKey))
                {
                    if (preparedKey != null && byContent.TryGetValue(preparedKey, out frame))
                        Raylib.UnloadImage(ready);
                    else
                    {
                        frame = LoadFrame(ready, bled: preparedKey != null);
                        if (preparedKey != null) byContent[preparedKey] = frame;
                    }
                }
                else if (File.Exists(path))
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    string key = ImagePrefetch.ContentKey(bytes);
                    if (!byContent.TryGetValue(key, out frame))
                    {
                        frame = LoadFrame(bytes);
                        byContent[key] = frame;
                    }
                }
                files[path] = frame;
                frames[i] = frame;
            }
            return frames;
        }

        // 連番のうち読むコマ（何番目・ファイルの場所）。使う画像がたくさん(60枚より多い)ときだけ1コマおき
        private static IEnumerable<(int Index, string Path)> SequenceFrames(string folder, int[] order)
        {
            int step = order.Distinct().Count() > 60 ? 2 : 1;
            for (int i = 0; i < order.Length; i += step)
                yield return (i, PlayBackground.FullPath($"{folder}/{order[i]}.png"));
        }

        private static IEnumerable<string> SequencePaths(string folder, int[] order) =>
            SequenceFrames(folder, order).Select(frame => frame.Path);

        private static Frame? LoadFrame(byte[] bytes)
        {
            Image image = Raylib.LoadImageFromMemory(".png", bytes);
            return LoadFrame(image, bled: false);
        }

        // image は、ここで片付ける。bled：透明な所の色をもう埋めてあるか
        private static Frame? LoadFrame(Image image, bool bled)
        {
            if (image.Width <= 0) { Raylib.UnloadImage(image); return null; }
            float width = image.Width, height = image.Height;
            // 11/19 たけらい：ダンサーの足もとに、ダンサー3人ぶんの幅の黒い線が出た。切り取った画像のはしと同じ高さだったので、
            //   まわりの透明を切り取るのをやめた（何も写っていないコマだけ読まない）。重さは「1コマおき・同じ中身はまとめる」で減らす
            Rectangle box = Raylib.GetImageAlphaBorder(image, 0f);
            if (box.Width <= 0 || box.Height <= 0) { Raylib.UnloadImage(image); return null; } // まだ何も写っていないコマ
            box = new Rectangle(0, 0, width, height);
            if (!bled) AlphaBleed.Apply(ref image);   // 透明な所の色を、となりの絵の色で埋める（なめらかに描いたとき、ふちに黒い線が出ないように）
            Texture2D texture = Raylib.LoadTextureFromImage(image);
            Raylib.UnloadImage(image);
            Raylib.SetTextureFilter(texture, TextureFilter.Bilinear);
            // 11/19 たけらい「ダンサーの上に微妙に黒線ある」：くり返し(Repeat)のままだと、なめらかにするときに
            //   上のはしが下のはしの色を拾って線になる。はしの色をそのまま使う(Clamp)
            Raylib.SetTextureWrap(texture, TextureWrap.Clamp);
            loaded.Add(texture);
            return new Frame { Texture = texture, OffsetX = box.X, OffsetY = box.Y, Width = width, Height = height };
        }

        // ===== 動き =====
        public void Reset()
        {
            state = new State[slotTypes.Length];
            progress = new double[slotTypes.Length];
            loopStarted = false;
            sharedMeasures = 0;
        }

        public void Update(float dt, float gaugePercent, double measureSeconds)
        {
            if (state.Length != slotTypes.Length) Reset();
            double measures = Math.Max(0f, dt) / Math.Max(0.1, measureSeconds);
            // 登場中から時計を進めると、着地した瞬間に踊りの途中のポーズへ飛ぶ。
            // 最初の着地を0コマ目とし、後から参加する踊り子は同じ時計に合流する。
            if (loopStarted) sharedMeasures += measures;
            for (int i = 0; i < state.Length; i++)
            {
                DancerType? type = slotTypes[i];
                if (type == null) continue;
                bool wanted = gaugePercent >= slotPercent[i];
                State before = state[i];
                if (still) { state[i] = wanted ? State.Loop : State.Hidden; continue; }   // ゲージに合わせて出る・消えるのは同じ
                switch (before)
                {
                    case State.Hidden:
                        if (wanted) { state[i] = State.In; progress[i] = 0; }
                        break;
                    case State.In:
                        progress[i] += measures / type.InMeasures;
                        if (progress[i] >= 1)
                        {
                            state[i] = wanted ? State.Loop : State.Out;
                            if (wanted) loopStarted = true;
                            progress[i] = 0;
                        }
                        break;
                    case State.Loop:
                        if (!wanted) { state[i] = State.Out; progress[i] = 0; }
                        break;
                    case State.Out:
                        progress[i] += measures / type.OutMeasures;
                        if (progress[i] >= 1) { state[i] = State.Hidden; progress[i] = 0; }
                        break;
                }
                if (DebugLog.Active && state[i] != before)
                    DebugLog.Event("踊り子", $"{i + 1}人目 {before} → {state[i]}", gaugePercent);
            }
        }

        /// <summary>出ている踊り子（1人1ビット）。静止画のとき、絵をまとめ直すかどうかを見る用</summary>
        internal int ShownMask
        {
            get
            {
                int mask = 0;
                for (int i = 0; i < state.Length; i++) if (state[i] != State.Hidden) mask |= 1 << i;
                return mask;
            }
        }

        public void Draw()
        {
            for (int i = 0; i < state.Length; i++)
            {
                DancerType? type = slotTypes[i];
                if (type == null || state[i] == State.Hidden) continue;
                switch (state[i])
                {
                    case State.In:
                        if (type.InClip is PlayBackground.Aup2Clip inClip)
                            DrawClip(inClip, progress[i], At(type.InX, i), At(type.InY, i));
                        else DrawSequence(type.In, progress[i], type.InBase, At(type.InX, i), At(type.InY, i));
                        break;
                    case State.Out:
                        // 退場：Out の aup2 → 登場の aup2 の逆再生 → 連番（同じ考え方）
                        if (type.OutClip is PlayBackground.Aup2Clip outClip)
                            DrawClip(outClip, progress[i], At(type.OutX, i), At(type.OutY, i));
                        else if (type.OutReversesIn && type.InClip is PlayBackground.Aup2Clip backClip)
                            DrawClip(backClip, 1 - progress[i], At(type.OutX, i), At(type.OutY, i));
                        else if (type.OutReversesIn) DrawSequence(type.In, 1 - progress[i], type.OutBase, At(type.OutX, i), At(type.OutY, i));
                        else DrawSequence(type.Out, progress[i], type.OutBase, At(type.OutX, i), At(type.OutY, i));
                        break;
                    case State.Loop:
                        // 出てきた時刻に関係なく、みんなの時計で何周目かを決める → 全員同じ動きになる
                        double loops = sharedMeasures / Math.Max(0.001, type.LoopMeasures);
                        double phase = loops - Math.Floor(loops);
                        if (type.LoopClip is PlayBackground.Aup2Clip clip)
                            clip.DrawFrame(phase * clip.FrameCount, At(type.LoopX, i), At(type.LoopY, i), 1f);
                        else
                            DrawSequence(type.Loop, phase, type.LoopBase, At(type.LoopX, i), At(type.LoopY, i));
                        break;
                }
            }
        }

        // aup2 を progress(0〜1)のコマで描く。x・y はキャンバスの左上
        private static void DrawClip(PlayBackground.Aup2Clip clip, double progress, float x, float y)
        {
            double frame = Math.Clamp(progress * clip.FrameCount, 0, Math.Max(0, clip.FrameCount - 1));
            clip.DrawFrame(frame, MathF.Round(x), MathF.Round(y), 1f);
        }

        private static float At(float[] values, int index) => index < values.Length ? values[index] : 0f;

        // progress(0〜1)のコマを、基準点(0〜8：0 左上 … 4 中心 … 7 下のまん中 … 8 右下)に合わせて描く
        private static void DrawSequence(Frame?[] frames, double progress, int basePoint, float x, float y)
        {
            if (frames.Length == 0) return;
            int index = Math.Clamp((int)(progress * frames.Length), 0, frames.Length - 1);
            // 1コマおきに読んだ連番は、読んでいないコマ(null)の代わりに1つ前のコマを出す
            while (index > 0 && frames[index] == null) index--;
            Frame? frame = frames[index];
            if (frame == null) return;
            float ax = basePoint % 3 * 0.5f, ay = Math.Clamp(basePoint, 0, 8) / 3 * 0.5f;
            // 半端な位置だと、はしがにじんで線に見えるので、ピクセルにそろえる
            Vector2 at = new(MathF.Round(x - frame.Width * ax + frame.OffsetX), MathF.Round(y - frame.Height * ay + frame.OffsetY));
            Raylib.DrawTextureV(frame.Texture, at, Color.White);
        }

        // ===== JSON =====
        private static JsonElement ReadJson(string relative)
        {
            string path = PlayBackground.FullPath(relative);
            if (!File.Exists(path)) return default;
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.Clone();
        }

        private static int ReadInt(JsonElement e, string key, int fallback) =>
            e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : fallback;

        private static float ReadFloat(JsonElement e, string key, float fallback) =>
            e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? (float)v.GetDouble() : fallback;

        private static bool ReadBool(JsonElement e, string key, bool fallback) =>
            e.TryGetProperty(key, out JsonElement v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

        private static int[] ReadInts(JsonElement e, string key) =>
            e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToArray()
                : Array.Empty<int>();

        private static float[] ReadFloats(JsonElement e, string key) =>
            e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => (float)x.GetDouble()).ToArray()
                : Array.Empty<float>();
    }
}
