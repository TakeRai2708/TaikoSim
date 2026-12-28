using Raylib_cs;

namespace TakeTaikoSimulator.Graphics
{
    // メニューの画面（モード選択・選曲・段位選択・リザルト）のどんちゃん
    //
    //   演奏画面とちがって、こっちは BPM ではなく「1周○ミリ秒」で回す（Config.json の ○○LoopTime。TaikøNauts のドキュメントのとおり）。
    //   11/8 に TaikøNauts を録画して、コマを1枚ずつ照らし合わせて確かめた（ずれはほぼ 0）：
    //     ・モード選択・選曲：songselect_loop（236コマ）を 1000ms で1周。位置 (-185, 436)、1倍。放っておいても wait_loop にはならない
    //       （songselect_wait_loop は2人で遊ぶときの「相手待ち」。OpenTaiko の WAIT と同じ）
    //     ・段位選択：songselect_loop を (-190, 445)、1倍。右側はパネルに隠れる
    //     ・リザルト：result_loop（117コマ）を 500ms で1周、(-70, 538)、0.75倍。
    //       吹き出し（クリアだドン！）が出たら、クリアは result_clear_loop（156コマ・700ms）
    //       失敗は result_failed_in（200ms）→ result_failed_loop（500ms）※失敗のほうはまだ録画で見ていない
    //     ・曲を決めたとき：10combo を 360ms で元の66コマめまで進めて、そこで止める（PlayHold。songSelectSongStartTime・JumpIndex）
    //   まだやっていない：段位リザルト
    public sealed class MenuChara : IDisposable
    {
        private CharaStream? stream;
        private readonly Dictionary<int, CharaStream> otherStreams = new();
        private int generation = -1;
        private string anim = "";
        private double loopSeconds = 1;
        private double clock;
        private string? next;          // 1回だけのアニメのあとに続けるアニメ
        private double nextLoopSeconds = 1;
        private int holdAt = -1;       // 0以上なら、元のコマ番号 holdAt まで進めて止める（PlayHold）

        public CharaConfig? Config => CharaBaker.Config;

        public void Load()
        {
            Dispose();
            generation = CharaBaker.Generation;
            if (CharaBaker.Config == null || CharaBaker.CacheFolder == null) return;
            stream = new CharaStream(CharaBaker.CacheFolder);
            // まだ何のアニメも決まっていなければ、画面のふだんの動きにする
            //   11/14 たけらい「スキン変えてまた戻すと曲選択画面でどんちゃん消える」：
            //   どんちゃんのいないスキンで画面に入ると、そのときは動きを決められない（Config が無い）ので、空のままだった。
            //   そのあと画面を出ずにスキンを戻すと、どんちゃんは読み直されるけど動きが空なので、何も描かれていなかった
            if (anim.Length == 0 && idleMs != null && CharaBaker.Config is CharaConfig config) Loop(idleAnim, idleMs(config));
        }

        private string idleAnim = "";
        private Func<CharaConfig, int>? idleMs;

        /// <summary>
        /// 画面のふだんの動きを決める（今どんちゃんがいなくても覚えておいて、スキンが戻ってどんちゃんが出たときに使う）。
        /// 1周の長さは Config.json から決めるので、関数でもらう
        /// </summary>
        public void SetIdle(string name, Func<CharaConfig, int> loopMs)
        {
            idleAnim = name;
            idleMs = loopMs;
            if (CharaBaker.Config is CharaConfig config) Loop(name, loopMs(config));
        }

        /// <summary>そのアニメが焼けていて出せるか（シンプルなど、どんちゃんがいないスキンでは false）</summary>
        public bool HasAnim(string name) => stream != null && !SkinManager.SystemSkin && stream.Has(name);

        public void Dispose()
        {
            stream?.Dispose();
            stream = null;
            foreach (var other in otherStreams.Values) other.Dispose();
            otherStreams.Clear();
        }

        /// <summary>くり返すアニメにする（同じアニメなら続きから）</summary>
        public void Loop(string name, int loopMs)
        {
            if (anim == name && next == null && holdAt < 0) return;
            anim = name;
            loopSeconds = Math.Max(0.05, loopMs / 1000.0);
            clock = 0;
            next = null;
            holdAt = -1;
        }

        /// <summary>今のアニメを、最初のコマからやり直す</summary>
        public void Restart() => clock = 0;

        /// <summary>name を最初から、元のコマ番号 holdIndex まで toMs で進めて、そこで止める（曲を決めたときのジャンプ）</summary>
        public void PlayHold(string name, int toMs, int holdIndex)
        {
            anim = name;
            loopSeconds = Math.Max(0.05, toMs / 1000.0);
            clock = 0;
            next = null;
            holdAt = Math.Max(0, holdIndex);
        }

        /// <summary>name を最初から最後のコマまで toMs で進めて、そこで止める（モードを決めたときの1回転）</summary>
        public void PlayToEnd(string name, int toMs) => PlayHold(name, toMs, int.MaxValue);

        /// <summary>first を1回だけ（firstMs で）出して、そのあと then をくり返す</summary>
        public void PlayThen(string first, int firstMs, string then, int thenMs)
        {
            anim = first;
            loopSeconds = Math.Max(0.05, firstMs / 1000.0);
            clock = 0;
            next = then;
            nextLoopSeconds = Math.Max(0.05, thenMs / 1000.0);
            holdAt = -1;
        }

        public void Update(float dt)
        {
            clock += dt;
            if (next != null && clock >= loopSeconds)
            {
                // 引くのは、終わったほうの長さ（次の長さを引くと、次の動きが途中から始まることがある。12/28）
                clock -= loopSeconds;
                anim = next;
                loopSeconds = nextLoopSeconds;
                next = null;
            }
        }

        public void DrawPlayers(float[] xs, float[] ys, float scale, IReadOnlyList<int> players)
        {
            if (generation != CharaBaker.Generation) Load();
            bool entry = ReferenceEquals(xs, Config?.EntryX);
            foreach (int side in players)
            {
                int slot = TakeTaikoSimulator.Scenes.LocalSession.Profiles[side];
                CharaConfig? config = CharaBaker.ConfigFor(slot);
                if (config == null || CharaBaker.CacheFor(slot) is not string cache) continue;
                CharaStream? own = stream;
                if (slot != TakeTaikoSimulator.Scenes.LocalSession.Profiles[TakeTaikoSimulator.Scenes.LocalSession.Controller])
                {
                    if (!otherStreams.TryGetValue(slot, out own)) otherStreams[slot] = own = new CharaStream(cache);
                }
                if (own == null) continue;
                float[] px = entry ? config.EntryX : config.SongSelectX;
                float[] py = entry ? config.EntryY : config.SongSelectY;
                float ownScale = entry ? config.EntryScale : config.SongSelectScale;
                float x = px[0], y = py[0];
                if (side == 1)
                {
                    x = px.Length > 1 && px[1] != px[0] ? px[1] : 1920 - px[0] - own.SourceWidth(anim) * ownScale;
                    y = py.Length > 1 ? py[1] : py[0];
                }
                DrawStream(own, x, y, ownScale, side == 1, config);
            }
        }

        /// <summary>(x, y) は元の絵（820×599）の左上、scale は倍率（Config.json の値）</summary>
        /// <summary>今のアニメの絵の中身がある範囲（元の絵の中）。まだ無ければ null（12/20）</summary>
        public Rectangle? ContentArea() => stream != null && anim.Length > 0 ? stream.ContentArea(anim) : null;

        public void Draw(float x, float y, float scale, bool flip = false, float alpha = 1f)
        {
            if (generation != CharaBaker.Generation) Load();
            if (stream != null) DrawStream(stream, x, y, scale, flip, null, alpha);
        }

        private void DrawStream(CharaStream stream, float x, float y, float scale, bool flip, CharaConfig? timing = null, float alpha = 1f)
        {
            Color tint = Raylib.ColorAlpha(Color.White, Math.Clamp(alpha, 0f, 1f));
            if (SkinManager.SystemSkin || anim.Length == 0) return;
            int count = stream.FrameCount(anim);
            if (count <= 0) return;
            double duration = timing != null && anim == "songselect_loop" ? Math.Max(.05, timing.SongSelectLoopTime / 1000.0) : loopSeconds;
            // 曲を決めたときのジャンプだけ、止める所と長さがキャラごとに違う
            bool songStart = timing != null && holdAt >= 0 && anim == CharaBaker.SongStartAnim;
            int hold = songStart ? timing!.SongSelectSongStartJumpIndex : holdAt;
            if (hold >= 0)
            {
                double seconds = songStart ? Math.Max(.05, timing!.SongSelectSongStartTime / 1000.0) : loopSeconds;
                int last = Math.Min(hold, count - 1);
                var jump = CharaFrames.At(last + 1, seconds, clock / seconds, hold: true);
                stream.Draw(anim, jump, x, y, scale, tint, flip);
                return;
            }
            double phase = next != null ? Math.Min(clock / duration, 0.9999) : clock / duration % 1.0;
            var frame = CharaFrames.At(count, duration, phase);
            stream.Draw(anim, frame, x, y, scale, tint, flip);
        }
    }
}

