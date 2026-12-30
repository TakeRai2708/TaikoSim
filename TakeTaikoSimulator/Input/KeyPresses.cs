using Raylib_cs;

namespace TakeTaikoSimulator.Input
{
    // このフレームに押されたキー（12/26）
    //   Raylib.IsKeyPressed は「前のフレームは離れていて、今は押されている」しか見ない。
    //   1フレームの間に押して離すと（画面が引っかかったときに起きやすい）、押したことが無くなっていた。
    //   raylib は押した瞬間を別の列（GetKeyPressed）にも残すので、フレームの最初に全部受け取って、どの画面もここを見る。
    //   メインのスレッドだけで使う。
    public static class KeyPresses
    {
        private static readonly List<int> pressed = new();
        private static int next;

        /// <summary>毎フレーム、画面の Update より前に1回だけ呼ぶ</summary>
        public static void BeginFrame()
        {
            pressed.Clear();
            next = 0;
            int key;
            while ((key = AppWindow.GetKeyPressed()) != 0) pressed.Add(key);
        }

        /// <summary>このフレームに押されたか（Raylib.IsKeyPressed の代わり。短く押したものも数える）</summary>
        public static bool IsPressed(KeyboardKey key) => !Video.VideoClock.Active && (AppWindow.IsKeyPressed(key) || key != KeyboardKey.Null && pressed.Contains((int)key));

        /// <summary>このフレームに、何かのキーが押されたか</summary>
        public static bool Any => pressed.Count > 0;

        /// <summary>押された順に1つずつ取り出す。無ければ 0（Raylib.GetKeyPressed の代わり）。取り出しても IsPressed は変わらない</summary>
        public static int Next() => !Video.VideoClock.Active && next < pressed.Count ? pressed[next++] : 0;
    }
}
