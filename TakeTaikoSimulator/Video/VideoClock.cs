using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Video;

// 動画を作っている間だけ使う時計（12/31）
//   ふつうの画面（演奏・リザルト）を、本当の時間とは関係なく、1コマ分（1/60秒など）ずつ進めて1コマずつ描く。
//   Active は、動画の中の画面を動かしている・描いている間だけ true（ReplayVideo.Step の中だけ）。その間は：
//     ・AppWindow.GetTime / GetFrameTime は、動画の時間を返す
//     ・キー・マウスは押されていないことになる（動画を作っている間の操作が、動画の中に入らない）
//     ・SceneManager.ChangeScene は、本当の画面を変えずに Next に入れる
//     ・音のオフセットは 0（スピーカーから聞こえるまでの遅れが無いので、曲と音符をぴったり合わせる）
//     ・曲と効果音は鳴らさずに VideoAudio に入れる
internal static class VideoClock
{
    /// <summary>今作っている動画の、1秒のコマ数（ReplayVideo が、作り始めるときに入れる）</summary>
    public static int Fps { get; set; } = 60;
    public static float FrameSeconds => 1f / Fps;

    public static bool Active { get; private set; }
    public static double Time { get; private set; }
    public static VideoAudio? Audio { get; private set; }
    public static Scene? Next { get; set; }

    public static void Enter(double time, VideoAudio audio) => (Active, Time, Audio) = (true, time, audio);
    public static void Leave() => (Active, Audio) = (false, null);
}
