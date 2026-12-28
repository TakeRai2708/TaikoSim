using Raylib_cs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.Scenes;

// 着せ替えの右に出すキャラを、選曲画面と同じ踊り（songselect_loop）で動かす（12/28）
//   まだ使ったことのないキャラは、動きのコマを裏で用意してから動き出す（1回用意すれば、次からはすぐ）
//   一覧を速く動かしているときに1人ずつ用意しないように、少し止まってから始める。別のキャラに移ったらやめる
internal sealed class DressingDance : IDisposable
{
    private const string Anim = "songselect_loop";
    private const double WaitSeconds = 0.2;

    private string id = "", skin = "";
    private double since, started;
    private CancellationTokenSource? cancel;
    private Task<(string Cache, double Seconds)?>? building;
    private CharaStream? stream;
    private double seconds = 1;

    /// <summary>(x, y) は元の絵の左上。まだ動かせないとき・動きが無いキャラは false（呼んだ側で止まった絵を出す）</summary>
    public bool Draw(string chara, float x, float y, float scale)
    {
        string? path = SkinManager.CurrentPath;
        if (path == null) return false;
        double now = AppWindow.GetTime();
        if (id != chara || skin != path)
        {
            Dispose();
            (id, skin, since) = (chara, path, now);
        }
        if (stream == null && building == null && since >= 0 && now - since >= WaitSeconds)
        {
            since = -1;   // このキャラは1回だけ
            string name = SkinManager.CurrentName;
            CancellationToken token = (cancel = new()).Token;
            building = Task.Run(() => CharaBaker.BuildLoop(path, name, chara, () => token.IsCancellationRequested));
        }
        if (building is { IsCompleted: true } done)
        {
            building = null;
            if (done.IsFaulted) Console.WriteLine($"[着せ替え] {chara} の動きを用意できませんでした: {done.Exception?.GetBaseException().Message}");
            else if (done.Result is (string cache, double loop))
            {
                stream = new CharaStream(cache);
                (seconds, started) = (loop, now);
            }
        }
        if (stream == null) return false;
        int count = stream.FrameCount(Anim);
        if (count <= 0) return false;
        return stream.Draw(Anim, CharaFrames.At(count, seconds, (now - started) / seconds % 1.0), x, y, scale, Color.White);
    }

    public void Dispose()
    {
        cancel?.Cancel();
        cancel = null;
        building = null;
        stream?.Dispose();
        stream = null;
        id = skin = "";
    }
}
