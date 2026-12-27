using Raylib_cs;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.UI
{
    // 設定の説明文(初回セットアップと設定パネルで同じ文を使う)
    // 説明を直したいときは、ここだけ書き換えればOK
    public static class SettingTexts
    {
        // ===== 説明文 =====

        public const string Window = "ウィンドウで表示します。ほかの作業をしながら遊びたい人向け。";

        public const string UiTheme = "設定画面・初期設定・お知らせ（トースト）などの色です。ダークは黒っぽい落ち着いた色、さくらは明るいさくら色にこげ茶の字、くれないは深い紅にうすいピンクの字。ゲームの画面（選曲・演奏など）はスキンの絵なので変わりません。";
        public const string Fullscreen = "モニターいっぱいの本物のフルスクリーンで表示します。画面合成（DWM）を通さないので、PCによっては遅れやカクつきが減ります。かわりに Alt＋Tab が少し遅くなります。";
        public const string FullscreenNote = "※ 解像度はモニターのままです（切り替えません）";

        public const string WindowSystem = "窓・キー・マウスを動かす部品です。ふつうは raylib（初期値）。SDL3 は試験中で、垂直同期が画面にそろい、日本語の変換中の文字も見えます。起動できなかったときは、自動で raylib で起動します。変えたら再起動すると反映されます。";
        public const string GraphicsBackend = "画面の描き方です。ふつうは OpenGL（初期値）を使ってください。DirectX 11 と Vulkan は ANGLE で変換して描きます。PC によってはキーが効かない・起動中に応答なしになることがあり、そのときは次の起動から自動で OpenGL にもどります。変えたら再起動すると反映されます。";
        public const string VSync = "画面のちらつきを防ぎます。かわりに少し遅延が増えることがあります。";

        public static readonly string TargetFps = OperatingSystem.IsMacOS()
            ? "0 でおまかせ（モニターの速さに合わせて自動で決めます）。垂直同期オンのときは、モニターのリフレッシュレート（Hz）に合わせます。"
            : "0 で無制限。垂直同期オンのときは、モニターのリフレッシュレート（Hz）に合わせます。";

        // ===== 折り返して描く =====

        // 行の頭に来ないようにする文字(「。」が次の行の先頭に来ると読みにくいので)
        private const string NoLineStart = "。、，．）」』！？ー";

        // 一度折り返した結果を覚えておく(毎フレーム計算しなくていいように)
        private static readonly Dictionary<string, List<string>> wrapCache = new();

        // 幅に収まるように、1文字ずつ見て行を分ける
        public static List<string> Wrap(string text, float width, float size)
        {
            string cacheKey = $"{size}|{width}|{text}";
            if (wrapCache.TryGetValue(cacheKey, out List<string>? cached)) return cached;

            List<string> lines = new();
            string line = "";

            foreach (char c in text)
            {
                string next = line + c;
                bool canBreak = line.Length > 0 && !NoLineStart.Contains(c);

                if (canBreak && FontManager.Measure(next, size).X > width)
                {
                    lines.Add(line);
                    line = c == ' ' ? "" : c.ToString(); // 行の頭の空白は消す
                }
                else
                {
                    line = next;
                }
            }
            if (line.Length > 0) lines.Add(line);

            wrapCache[cacheKey] = lines;
            return lines;
        }

        // 折り返して描いて、使った高さを返す
        public static float DrawWrapped(string text, float x, float y, float width, float size, Color color, float lineHeight)
        {
            List<string> lines = Wrap(text, width, size);
            for (int i = 0; i < lines.Count; i++)
            {
                FontManager.Draw(lines[i], x, y + i * lineHeight, size, color);
            }
            return lines.Count * lineHeight;
        }
    }
}
