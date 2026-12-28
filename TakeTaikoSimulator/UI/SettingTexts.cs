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

        public const string Window = "ウィンドウで表示します。ほかの作業をしながら遊ぶ場合におすすめです。";

        public const string UiTheme = "設定画面・初期設定・通知などの配色を変更します。ダークは落ち着いた黒、さくらは明るい桜色、くれないは深い紅色です。選曲や演奏などの画面はスキンの画像を使用しているため、変わりません。";
        public const string Fullscreen = "モニター全体にフルスクリーンで表示します。Windows の画面合成（DWM）を経由しないため、PC によっては遅延やカクつきが軽減されます。Alt＋Tab での切り替えには、少し時間がかかります。";
        public const string FullscreenNote = "※ モニターの解像度は変更されません";

        public const string WindowSystem = "ウィンドウ表示と、キー・マウス入力の方式です。通常は raylib（初期値）を使用してください。SDL3 は試験中の機能で、垂直同期が画面の更新に合い、日本語の変換中の文字も表示されます。起動できなかった場合は、自動的に raylib で起動します。変更は再起動後に反映されます。";
        public const string GraphicsBackend = "画面の描画方式です。通常は OpenGL（初期値）を使用してください。DirectX 11 と Vulkan は、ANGLE で変換して描画します。PC によっては、キーが反応しない、または起動中に応答しなくなることがあります。その場合は、次回の起動から自動的に OpenGL に戻ります。変更は再起動後に反映されます。";
        public const string VSync = "画面のちらつきを防ぎます。遅延がわずかに増えることがあります。";

        public static readonly string TargetFps = OperatingSystem.IsMacOS()
            ? "0 にすると自動で設定します（モニターの性能に合わせます）。垂直同期オンのときは、モニターのリフレッシュレート（Hz）に合わせます。"
            : "0 にすると無制限になります。垂直同期オンのときは、モニターのリフレッシュレート（Hz）に合わせます。";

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
