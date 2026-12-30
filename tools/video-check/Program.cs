// 動画のファイル作りの試験（Windows だけ）：1秒ごとに「画面が白く光る」のと「ピッ」が同時に出る動画を作る。中身は check.py で調べる
//   video-check.exe <できあがりの mp4> [秒] [hw]
using TakeTaikoSimulator.Video;

int seconds = args.Length > 1 ? int.Parse(args[1]) : 6;
bool hardware = args.Contains("hw");
byte[] rgba = new byte[1920 * 1080 * 4], nv12 = new byte[1920 * 1080 * 3 / 2];
var clock = System.Diagnostics.Stopwatch.StartNew();
try
{
    using var writer = new MediaFoundationWriter(args[0], hardware);
    long audio = 0;
    for (int frame = 0; frame < seconds * VideoClock.Fps; frame++)
    {
        Draw(frame);
        unsafe { fixed (byte* p = rgba) Nv12.Convert(p, 1920, 1080, nv12); }
        writer.Video(nv12, frame);
        long end = (frame + 1L) * VideoAudio.Rate / VideoClock.Fps;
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

// raylib と同じ「下から上」の並び。ふだんは 左上＝赤・右上＝緑・左下＝青・右下＝灰、1秒ごとに3コマだけ白
void Draw(int frame)
{
    bool flash = frame % 60 < 3;
    Parallel.For(0, 1080, y =>
    {
        bool top = y >= 540;
        for (int x = 0, at = y * 1920 * 4; x < 1920; x++, at += 4)
        {
            bool left = x < 960;
            (rgba[at], rgba[at + 1], rgba[at + 2]) = flash ? ((byte)255, (byte)255, (byte)255) : top ? left ? ((byte)220, (byte)30, (byte)30) : ((byte)30, (byte)200, (byte)30) : left ? ((byte)30, (byte)30, (byte)220) : ((byte)128, (byte)128, (byte)128);
            rgba[at + 3] = 255;
        }
    });
}

namespace TakeTaikoSimulator.Video
{
    internal static class VideoClock { public const int Fps = 60; }
    internal static class VideoAudio { public const int Rate = 48000, Channels = 2; }
}
