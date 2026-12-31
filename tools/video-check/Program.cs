// 動画のファイル作りの試験（Windows だけ）：1秒ごとに「画面が白く光る」のと「ピッ」が同時に出る動画を作る。中身は check.py で調べる
//   video-check.exe <できあがりの mp4> [秒] [hw] [fps=60] [mbps=12] [height=1080]
using TakeTaikoSimulator.Video;

int seconds = args.Length > 1 ? int.Parse(args[1]) : 6;
bool hardware = args.Contains("hw");
int Option(string name, int normal) => args.FirstOrDefault(a => a.StartsWith(name + "=")) is { } a ? int.Parse(a[(name.Length + 1)..]) : normal;
var options = new VideoOptions(Option("fps", 60), Option("mbps", 12), Option("height", 1080), 100, 100, true, true);
int width = options.Width, height = options.Height, fps = options.Fps;
byte[] rgba = new byte[width * height * 4], nv12 = new byte[width * height * 3 / 2];
var clock = System.Diagnostics.Stopwatch.StartNew();
try
{
    using var writer = new MediaFoundationWriter(args[0], hardware, options);
    long audio = 0;
    for (int frame = 0; frame < seconds * fps; frame++)
    {
        Draw(frame);
        unsafe { fixed (byte* p = rgba) Nv12.Convert(p, width, height, nv12); }
        writer.Video(nv12, frame);
        long end = (frame + 1L) * VideoAudio.Rate / fps;
        short[] sound = new short[(end - audio) * 2];
        for (int i = 0; i < sound.Length / 2; i++)
        {
            long at = (audio + i) % VideoAudio.Rate;
            sound[i * 2] = sound[i * 2 + 1] = at < 2400 ? (short)(16000 * Math.Sin(at * 2 * Math.PI * 1000 / VideoAudio.Rate)) : (short)0;
        }
        writer.Audio(sound, audio);
        audio = end;
    }
    writer.Finish();
}
catch (VideoException e) { Console.WriteLine($"FAIL {(hardware ? "ハードウェア" : "CPU")}：{e.Message}"); return 1; }
Console.WriteLine($"PASS {(hardware ? "ハードウェア" : "CPU")}で {seconds}秒の動画を {clock.Elapsed.TotalSeconds:0.0}秒で作れた（{new FileInfo(args[0]).Length / 1024} KB）");
return 0;

// raylib と同じ「下から上」の並び。ふだんは 左上＝赤・右上＝緑・左下＝青・右下＝灰、1秒ごとに 1/20秒だけ白
void Draw(int frame)
{
    bool flash = frame % fps < Math.Max(1, fps / 20);
    Parallel.For(0, height, y =>
    {
        bool top = y >= height / 2;
        for (int x = 0, at = y * width * 4; x < width; x++, at += 4)
        {
            bool left = x < width / 2;
            (rgba[at], rgba[at + 1], rgba[at + 2]) = flash ? ((byte)255, (byte)255, (byte)255) : top ? left ? ((byte)220, (byte)30, (byte)30) : ((byte)30, (byte)200, (byte)30) : left ? ((byte)30, (byte)30, (byte)220) : ((byte)128, (byte)128, (byte)128);
            rgba[at + 3] = 255;
        }
    });
}

namespace TakeTaikoSimulator.Video
{
    internal static class VideoAudio { public const int Rate = 48000, Channels = 2; }
}
