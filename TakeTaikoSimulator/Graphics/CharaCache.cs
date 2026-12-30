using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Raylib_cs;
using TakeTaikoSimulator.Configs;

namespace TakeTaikoSimulator.Graphics
{
    // どんちゃんのコマを「小さくした PNG」にして exe の横の Cache フォルダに焼いておく係
    //
    //   A-Style のどんちゃんは 1コマ 820×599 で、演奏画面だけで 3185コマある（15アニメ）。
    //   全部を画像として持つと、余白を切って 0.81倍にしても 627MB になる（GPU のメモリ）。
    //   なので「焼く」→「見せるコマだけ、そのつど読む」にした（読む方は CharaStream.cs）。
    //
    //   焼くときにやること（初回だけ。2回目からはすぐ使える）
    //     ① コマ間引き  …… 時間が決まったものは60fps相当、拍に合わせるものは再生時に選ぶ
    //     ② 余白カット  …… 中身は 820×599 のうち 350×300 くらいしかない（アニメごとに、残すコマを全部見て決める）
    //     ③ 縮小        …… 画面に出す倍率(演奏なら 0.81、風船は 0.95)で焼いてしまう
    //   → 1コマ 30〜50KB くらいの PNG になる。置き場所は Cache/Chara/<スキン>/<キャラ>/<アニメ>/<番号>.png
    //
    //   Raylib の Image 系(LoadImage / ImageCrop / ImageResize / ExportImage)は CPU だけで動くので、別スレッドでやれる。
    public static class CharaCache
    {
        private const int MetaVersion = 3;

        // 余白を切るときのアルファのしきい値と、まわりに足す余裕(縮小のにじみ対策)
        private const float AlphaThreshold = 0.02f;
        private const int TrimMargin = 2;

        public static string CacheRoot => Configs.DataPaths.Data("Cache", "Chara");

        // そのキャラのキャッシュの置き場所(スキンごとに分ける)
        public static string FolderFor(string skinName, string charaFolder) =>
            Path.Combine(CacheRoot, Safe(skinName), Safe(charaFolder));

        private static string Safe(string name)
        {
            foreach (char bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
            return name.Length == 0 ? "_" : name;
        }

        public static string MetaPath(string cacheFolder, string animName) => Path.Combine(cacheFolder, animName + ".json");
        public static string FramePath(string cacheFolder, string animName, int index) =>
            Path.Combine(cacheFolder, animName, index + ".png");

        /// <summary>
        /// コマPNGの入ったフォルダから、小さくしたコマを焼く。すでに新しいキャッシュがあれば何もしない。
        /// やめたいときは cancel を true にする。焼けた（焼けていた）ら true。
        /// </summary>
        public static bool BuildIfNeeded(string sourceFolder, string cacheFolder, string animName,
                                         float scale, int loopMs, Func<bool>? cancel = null, Action<float>? progress = null)
        {
            // 着せ替えの試着（CharaBaker.BuildLoop）と、いつもの準備が、同じ場所に同時に書かないように順番にする
            //   待っている間も cancel を見る（見ないと、CharaBaker.Stop が3秒待たされて画面が止まる）
            object gate = building.GetOrAdd(MetaPath(cacheFolder, animName), _ => new object());
            while (!Monitor.TryEnter(gate, 50))
                if (cancel?.Invoke() == true) return false;
            try { return Build(sourceFolder, cacheFolder, animName, scale, loopMs, cancel, progress); }
            finally { Monitor.Exit(gate); }
        }
        private static readonly ConcurrentDictionary<string, object> building = new();

        private static long? waitFrom;   // 裏で動画を作る方：待ち始めた時刻

        private static bool Build(string sourceFolder, string cacheFolder, string animName,
                                  float scale, int loopMs, Func<bool>? cancel, Action<float>? progress)
        {
            if (!Directory.Exists(sourceFolder)) return false;
            scale = Math.Clamp(scale, 0.05f, 4f);

            int sourceCount = CountFrames(sourceFolder);
            if (sourceCount == 0) return false;
            int keep = CharaFrames.Samples(sourceCount, loopMs / 1000.0);
            long stamp = SourceStamp(sourceFolder, sourceCount);
            string metaPath = MetaPath(cacheFolder, animName);

            // すでにある？(元が差し替わっていたら作り直す)
            if (ReadMeta(metaPath) is { } have
                && have.Version == MetaVersion && have.SourceFrameCount == sourceCount
                && have.SourceStamp == stamp && Math.Abs(have.Scale - scale) < 0.0001f
                && have.FrameCount == keep && AllFramesExist(cacheFolder, animName, have.FrameCount))
                return true;

            // 裏で動画を作る方は、作らない（本体と同じ所に書くと、こわれる）。本体が作り終わるのを待つ
            if (Video.VideoWorker.Active)
            {
                if (cancel?.Invoke() == true) return false;
                if (Stopwatch.GetElapsedTime(waitFrom ??= Stopwatch.GetTimestamp()).TotalSeconds > 60) return false;
                Thread.Sleep(200);
                return Build(sourceFolder, cacheFolder, animName, scale, loopMs, cancel, progress);
            }

            // 作り直すときは、古いメタを先に消す（途中でやめたら「焼けていない」になるように。メタは最後に書く）
            try { if (File.Exists(metaPath)) File.Delete(metaPath); } catch { }
            string frameFolder = Path.Combine(cacheFolder, animName);
            Directory.CreateDirectory(frameFolder);

            string SourcePath(int k) => Path.Combine(sourceFolder, (long)k * sourceCount / keep + ".png");

            // ① 残すコマを全部見て「中身の入っている範囲」を求める
            //    一部だけ見て決めると、見ていないコマがはみ出して切れるので、ここは手を抜かない
            Rectangle box = default;
            bool any = false;
            int srcW = 0, srcH = 0;
            for (int k = 0; k < keep; k++)
            {
                if (cancel?.Invoke() == true) return false;
                progress?.Invoke(k / (keep * 2f));   // ① の調べる分が前半、② の書き出しが後半
                Image img = Raylib.LoadImage(SourcePath(k));
                if (img.Width <= 0) continue;
                if (srcW == 0) { srcW = img.Width; srcH = img.Height; }
                Rectangle b = Raylib.GetImageAlphaBorder(img, AlphaThreshold);
                if (b.Width > 0 && b.Height > 0) { box = any ? Union(box, b) : b; any = true; }
                Raylib.UnloadImage(img);
            }
            if (!any || srcW <= 0 || srcH <= 0) return false;

            // 余裕を足して、元画像からはみ出さないように丸める
            int trimX = Math.Max(0, (int)box.X - TrimMargin);
            int trimY = Math.Max(0, (int)box.Y - TrimMargin);
            int trimW = Math.Min(srcW - trimX, (int)box.Width + TrimMargin * 2);
            int trimH = Math.Min(srcH - trimY, (int)box.Height + TrimMargin * 2);
            if (trimW <= 0 || trimH <= 0) return false;

            int cellW = Math.Max(1, (int)MathF.Round(trimW * scale));
            int cellH = Math.Max(1, (int)MathF.Round(trimH * scale));

            // ②③ 切って縮めて、1コマずつ PNG にする（どのコマも同じ大きさ）
            Rectangle crop = new(trimX, trimY, trimW, trimH);
            for (int k = 0; k < keep; k++)
            {
                if (cancel?.Invoke() == true) return false;
                progress?.Invoke(0.5f + k / (keep * 2f));
                Image img = Raylib.LoadImage(SourcePath(k));
                if (img.Width != srcW || img.Height != srcH)
                {
                    // 読めない・大きさが違うコマは透明にしておく（数がずれると動きがずれるので、抜かない）
                    if (img.Width > 0) Raylib.UnloadImage(img);
                    img = Raylib.GenImageColor(cellW, cellH, new Color(0, 0, 0, 0));
                }
                else
                {
                    Raylib.ImageCrop(ref img, crop);
                    Raylib.ImageResize(ref img, cellW, cellH);
                }
                Raylib.ImageFormat(ref img, PixelFormat.UncompressedR8G8B8A8);
                Raylib.ExportImage(img, FramePath(cacheFolder, animName, k));
                Raylib.UnloadImage(img);
            }

            WriteMeta(metaPath, new CharaCacheMeta
            {
                Version = MetaVersion,
                FrameCount = keep,
                SourceFrameCount = sourceCount,
                CellWidth = cellW,
                CellHeight = cellH,
                Scale = scale,
                TrimX = trimX,
                TrimY = trimY,
                TrimWidth = trimW,
                TrimHeight = trimH,
                SourceWidth = srcW,
                SourceHeight = srcH,
                SourceStamp = stamp,
            });
            return true;
        }

        // 0.png から続いているコマの数(途中で抜けていたらそこまで)
        public static int CountFrames(string folder)
        {
            int n = 0;
            while (File.Exists(Path.Combine(folder, n + ".png"))) n++;
            return n;
        }

        // 元フォルダが差し替わったか見るための印(1コマ目と最後のコマの更新時刻＋大きさ)
        private static long SourceStamp(string folder, int count)
        {
            long v = count;
            foreach (int i in new[] { 0, count - 1 })
            {
                FileInfo fi = new(Path.Combine(folder, i + ".png"));
                if (!fi.Exists) continue;
                v = v * 31 + fi.LastWriteTimeUtc.Ticks;
                v = v * 31 + fi.Length;
            }
            return v;
        }

        private static Rectangle Union(Rectangle a, Rectangle b)
        {
            float x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
            return new Rectangle(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
        }

        private static bool AllFramesExist(string cacheFolder, string animName, int count)
        {
            if (count <= 0) return false;
            // 全部見ると遅いので、最初と最後だけ
            return File.Exists(FramePath(cacheFolder, animName, 0)) && File.Exists(FramePath(cacheFolder, animName, count - 1));
        }

        public static CharaCacheMeta? ReadMeta(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                CharaCacheMeta? meta = JsonSerializer.Deserialize(File.ReadAllText(path), AppJsonContext.Default.CharaCacheMeta);
                return meta != null && meta.Version == MetaVersion && meta.FrameCount > 0 ? meta : null;
            }
            catch { return null; }
        }

        private static void WriteMeta(string path, CharaCacheMeta meta)
        {
            try { File.WriteAllText(path, JsonSerializer.Serialize(meta, AppJsonContext.Default.CharaCacheMeta)); }
            catch { /* 書けなくても次回また焼くだけ */ }
        }
    }

    // 焼いたアニメのメタ情報(キャッシュの <アニメ名>.json)
    public sealed class CharaCacheMeta
    {
        public int Version { get; set; }
        public int FrameCount { get; set; }        // キャッシュに入っているコマ数(間引き後)
        public int SourceFrameCount { get; set; }  // 元のコマ数
        public int CellWidth { get; set; }         // 焼いた1コマの大きさ
        public int CellHeight { get; set; }
        public float Scale { get; set; } = 1f;     // 焼いた倍率
        public int TrimX { get; set; }             // 元画像(820×599)の中で、切り出した範囲
        public int TrimY { get; set; }
        public int TrimWidth { get; set; }
        public int TrimHeight { get; set; }
        public int SourceWidth { get; set; }
        public int SourceHeight { get; set; }
        public long SourceStamp { get; set; }
    }

    // スキンを読んだら、裏でどんちゃんのコマを焼きはじめる係
    //   初回だけ1分くらいかかる（画面は止まらない。焼けたアニメから使える）。
    //   焼けていないアニメは描かない（演奏画面では、焼けていなければどんちゃんが出ないだけ）。
    public static class CharaBaker
    {
        // 演奏画面のアニメ（焼く順。よく出るものから）
        public static readonly string[] PlayAnims =
        {
            "normal", "10combo", "gogostart", "gogo", "clearin", "clear", "soulin", "10combomax",
            "combocut", "miss_loop", "failed_down", "failed_loop", "balloon_breaking", "balloon_broke", "balloon_miss",
        };
        public static bool IsBalloonAnim(string anim) => anim.StartsWith("balloon_", StringComparison.Ordinal);

        // メニューの画面のアニメ（モード選択・選曲・段位選択は songselect_loop、リザルトは result_*）
        public static readonly string[] MenuAnims =
        {
            "songselect_loop", "entry_loop", "result_loop", "result_clear_loop", "result_failed_in", "result_failed_loop",
        };

        // メニューのアニメの1周の長さ（ミリ秒。コマを間引く量を決めるのに使う）。時間が決まっていないものは 0
        private static int LoopMsFor(CharaConfig config, string anim) => anim switch
        {
            "songselect_loop" => Math.Max(config.SongSelectLoopTime, config.DanSelectLoopTime),
            "entry_loop" => config.EntryLoopPlaySideTime,
            "result_loop" => config.ResultLoopTime,
            "result_clear_loop" => config.ResultClearLoopTime,
            "result_failed_in" => config.ResultFailedInTime,
            "result_failed_loop" => config.ResultFailedLoopTime,
            _ => 0,
        };

        public static bool IsResultAnim(string anim) => anim.StartsWith("result_", StringComparison.Ordinal);

        // 曲を決めたときのジャンプに使うアニメ
        //   11/8 の録画（2026-11-08 00-39-05.mp4 の 141.5 秒〜）で、止まったポーズが 10combo の 66コマめとぴったり一致した（ずれ 0.003）。
        //   Config.json の songSelectSongStartJumpIndex（66）と songSelectSongStartTime（360ms）は「10combo を 360ms で 66コマめまで進めて止める」という意味
        public const string SongStartAnim = "10combo";

        // モード・曲を決めたときの、くるっと1回転するアニメ
        //   12/25 の録画（TaikøNauts の R-Style。2026-12-25 13-26-53.mkv）を 1/60 秒ずつ素材と重ねた：
        //     モード：entryModeDecideLoopTime（1秒）で最後のコマまで進めて、そのポーズで止まる
        //     曲（難易度の板が開くとき）：songSelectDecideTime（1秒）で1回だけ → songselect_loop に戻る
        public const string DecideAnim = "10combomax";

        // 焼く順：選曲のどんちゃん（起動してすぐ見る）→ 演奏 → リザルト
        private static IEnumerable<string> BakeOrder =>
            new[] { "songselect_loop", "entry_loop", DecideAnim }.Concat(PlayAnims).Concat(MenuAnims).Distinct();


        private sealed record Bake(CharaConfig Config, string Source, string Cache);
        private static Thread? worker;
        private static CancellationTokenSource? cancellation;
        private static readonly Dictionary<int, Bake> profiles = new();
        private static readonly ConcurrentDictionary<string, bool> ready = new();
        public static int Generation { get; private set; }
        private static int CurrentProfile => TakeTaikoSimulator.Scenes.LocalSession.Count > 0
            ? TakeTaikoSimulator.Scenes.LocalSession.Profiles[TakeTaikoSimulator.Scenes.LocalSession.MenuPlayer]
            : TakeTaikoSimulator.Charts.SongHistory.ActiveProfile;
        public static CharaConfig? Config => ConfigFor(CurrentProfile);
        public static string? SourceFolder => profiles.GetValueOrDefault(CurrentProfile)?.Source;
        public static string? CacheFolder => CacheFor(CurrentProfile);
        public static CharaConfig? ConfigFor(int slot) => profiles.GetValueOrDefault(slot)?.Config;
        public static string? CacheFor(int slot) => profiles.GetValueOrDefault(slot)?.Cache;
        public static bool IsReady(string folder, string anim) => ready.ContainsKey(folder + "/" + anim);
        public static float PlayScale(string anim) => Config == null ? 1 : IsBalloonAnim(anim) ? Config.EnsoGameBalloonScale : Config.EnsoGameNormalScale;
        public static float BakeScale(string anim) => ScaleFor(Config, anim);
        private static float ScaleFor(CharaConfig? config, string anim) => config == null ? 1
            : anim is "songselect_loop" or "entry_loop" ? Math.Max(config.SongSelectScale, config.EntryScale)
            : anim is SongStartAnim or DecideAnim ? Math.Max(config.EnsoGameNormalScale, config.SongSelectScale)
            : IsResultAnim(anim) ? config.ResultScale
            : IsBalloonAnim(anim) ? config.EnsoGameBalloonScale : config.EnsoGameNormalScale;

        // 同じキャラのキャッシュは共有し、1P/2Pで異なるキャラも焼けるようにする。
        public static void Start(string? skinPath, string skinName)
        {
            Stop(); profiles.Clear(); ready.Clear(); Generation++;
            if (skinPath == null) return;
            string root = Path.Combine(skinPath, "Image", "99.Common", "Chara");
            string[] ids = CosmeticCatalog.Folders(root, "Config.json");
            var unique = new Dictionary<string, Bake>(StringComparer.Ordinal);
            for (int slot = PlayerDataStore.GuestSlot; slot <= 3; slot++)   // 0 はゲスト（初期値のどんちゃん）
            {
                PlayerAppearanceConfig appearance;
                try { appearance = PlayerDataStore.Appearance(slot); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                { Console.WriteLine($"[Chara] データ{slot}：{ex.Message}"); appearance = new(); }
                string id = CosmeticCatalog.Choose(ids, appearance.DonchanId, appearance.DonchanType);
                if (id.Length == 0) continue;
                if (!unique.TryGetValue(id, out var bake))
                {
                    string folder = Path.Combine(root, id);
                    if (CharaConfig.Load(Path.Combine(folder, "Config.json")) is not CharaConfig config) continue;
                    unique[id] = bake = new(config, folder, CharaCache.FolderFor(skinName, id));
                }
                profiles[slot] = bake;
            }
            var jobs = unique.Values.ToArray();
            cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            worker = new Thread(() => Run(jobs, token)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "CharaBaker" };
            worker.Start();
        }
        /// <summary>まだ選んでいないキャラの、選曲で踊る動きを用意する（着せ替えの試着。裏の流れで呼ぶ）。用意できたら置き場所と、1周の秒数</summary>
        public static (string Cache, double Seconds)? BuildLoop(string skinPath, string skinName, string id, Func<bool> cancel)
        {
            const string anim = "songselect_loop";
            string folder = Path.Combine(skinPath, "Image", "99.Common", "Chara", id), cache = CharaCache.FolderFor(skinName, id);
            if (CharaConfig.Load(Path.Combine(folder, "Config.json")) is not CharaConfig config) return null;
            if (!CharaCache.BuildIfNeeded(Path.Combine(folder, anim), cache, anim, ScaleFor(config, anim), LoopMsFor(config, anim), cancel)) return null;
            ready[cache + "/" + anim] = true;
            return (cache, Math.Max(.05, config.SongSelectLoopTime / 1000.0));
        }

        /// <summary>まだ用意している途中か</summary>
        public static bool IsWorking => worker?.IsAlive == true;

        public static void Stop()
        {
            cancellation?.Cancel();
            worker?.Join(3000);
            worker = null;
        }
        /// <summary>
        /// 演奏中は焼くのを止める（PlayScene が true にする）
        ///   11/13 たけらい「連打がまた同時押しみたいな感じ」：推測なんだけど、どんちゃんを焼き直している間は
        ///   大きな PNG を次々に読むので、ゲーム全体のメモリの片づけ（GC）が増えて、演奏画面が一瞬止まる。
        ///   止まっている間に叩いた分がまとめて処理されるので、同時押しのように感じる。
        ///   → 演奏画面にいる間は、焼くのを待たせる（メニューに戻ったら続きから焼く）
        /// </summary>
        public static volatile bool Paused;

        // いま作っているもの（画面の右下に出す。作っていないときは null）
        //   11/26 たけらい「ちゃんとなんでロードしてるか表示したいね」
        //   作り置きがあるアニメはすぐ終わるので出さない。本当に作り直しているときだけ出る
        public static volatile string? Status;
        public static volatile float StatusProgress;   // 全体の進み（0〜1）

        private static bool WaitWhilePaused(CancellationToken token)
        {
            while (Paused && !token.IsCancellationRequested) Thread.Sleep(100);
            return token.IsCancellationRequested;
        }

        private static void Run(Bake[] jobs, CancellationToken token)
        {
            string[] order = BakeOrder.ToArray();
            int total = order.Length * Math.Max(1, jobs.Length), done = 0;
            try
            {
                foreach (string anim in order)
                foreach (Bake job in jobs)
                {
                    if (WaitWhilePaused(token)) return;
                    try
                    {
                        string source = Path.Combine(job.Source, anim);
                        string who = job.Config.Name.Length > 0 ? job.Config.Name : Path.GetFileName(job.Source);
                        int index = done;
                        if (CharaCache.BuildIfNeeded(source, job.Cache, anim,
                            ScaleFor(job.Config, anim), LoopMsFor(job.Config, anim), () => WaitWhilePaused(token),
                            p =>
                            {
                                Status = $"{who}の動き（{anim}）を準備中";
                                StatusProgress = (index + p) / total;
                            })) ready[job.Cache + "/" + anim] = true;
                    }
                    catch (Exception ex) { Console.WriteLine($"[Chara] {anim} を焼けませんでした：{ex.Message}"); }
                    done++;
                }
            }
            finally { Status = null; }
        }
    }
}
