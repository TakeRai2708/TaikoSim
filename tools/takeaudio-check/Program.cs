// TakeAudio の復帰の試験（Windows。本物の BASS と、偽の出力機器を使うので、音の出る機器がなくても動く）
//   演奏の途中で 機器が抜ける・既定の出力先が変わる・サンプルレートが違う機器になる・曲の読み込みが止まる を起こして、
//   曲が正しい位置から戻るか・譜面が止まらないか・叩いた音が続けて使えるかを、出てきた波そのもので確かめる
//   使い方：dotnet run --project tools/takeaudio-check -p:GameOut=<本体をビルドしたフォルダ>
using System.Diagnostics;
using System.Runtime.InteropServices;
using TakeAudio;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;

int bad = 0;
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) bad++; }
string folder = Directory.CreateTempSubdirectory("takeaudio-check-").FullName;

// 曲：左の波が、曲の位置そのもの（0秒=0 → 20秒=0.8）。右は同じ。聞こえた値から、曲のどこが鳴ったか分かる
const double SongMs = 20000;
float[] ramp = new float[(int)(48 * SongMs) * 2];
for (int i = 0; i < ramp.Length / 2; i++) ramp[i * 2] = ramp[i * 2 + 1] = (float)(0.8 * i / (ramp.Length / 2));
string songFile = Path.Combine(folder, "song.wav"), hitFile = Path.Combine(folder, "don.wav"), cleanFile = Path.Combine(folder, "ka.wav");
File.WriteAllBytes(songFile, HeadTrim.ToWav(ramp, 2, 48000));
// 打音：頭に 5ms の無音 → 100ms 鳴る。もう1つは無音なし
float[] hit = new float[48 * 105 * 2];
for (int i = 48 * 5; i < hit.Length / 2; i++) hit[i * 2] = hit[i * 2 + 1] = 0.1f;
File.WriteAllBytes(hitFile, HeadTrim.ToWav(hit, 2, 48000));
File.WriteAllBytes(cleanFile, HeadTrim.ToWav(hit.AsSpan(48 * 5 * 2), 2, 48000));

FakeEngine? now = null;
int rate = 48000, refuse = 0;
string endpoint = "A";
TakeAudioOutput.TestEngine = () => { if (refuse > 0) { refuse--; return now = new FakeEngine(rate, endpoint, broken: true); } return now = new FakeEngine(rate, endpoint); };
TakeAudioOutput.TestDefaultDevice = () => endpoint;
ConfigManager.Sound.OutputType = AudioOutputType.TakeAudioEngine;
AudioManager.Init();
Check(AudioManager.CurrentType == AudioOutputType.TakeAudioEngine && TakeAudioOutput.IsRunning, $"始まる：{AudioManager.Status}");
if (bad > 0) return 1;

// ----- 打音の頭の無音 -----
SoundEffect trimmed = SoundEffect.Load(hitFile, out _, 1, trimHead: true)!, raw = SoundEffect.Load(hitFile, out _, 1)!, clean = SoundEffect.Load(cleanFile, out _, 1, trimHead: true)!;
Check(HeadTrim.Load(cleanFile) == null, "無音のない音は、そのまま使う");
double Head(SoundEffect sound)
{
    Thread.Sleep(250);
    // ブロックの頭から何フレーム目で鳴り始めたか（鳴らすのは必ずブロックの頭から）
    long from = now!.Rendered;
    sound.Play(1f);
    Thread.Sleep(150);
    float[] wave = now.Copy(from);
    int first = Array.FindIndex(wave, v => v > 0.02f);
    return first < 0 ? -1 : first % (FakeEngine.PeriodMs * now.Rate / 1000) * 1000.0 / now.Rate;
}
double rawHead = Head(raw), trimmedHead = Head(trimmed), cleanHead = Head(clean);
Check(rawHead is > 4.9 and < 5.1 && trimmedHead is >= 0 and < 0.2 && cleanHead is >= 0 and < 0.05, $"打音の鳴り始め：そのまま {rawHead:0.00}ms → 飛ばす {trimmedHead:0.00}ms（無音なしの音 {cleanHead:0.00}ms）");

// ----- 演奏（PlayScene.UpdateSongSync と同じ合わせ方で、譜面の時計を進める） -----
(double WorstChart, double WorstHeard, double SilentMs, int Resumed) Play(double speed, double seconds, Action<double> at)
{
    Song song = Song.Load(songFile, out string error, forPlay: true) ?? throw new Exception(error);
    song.SetPlaybackRate(speed);
    song.SetVolume(1f);
    if (!song.TryPlay(0, out error)) throw new Exception(error);
    double nowMs = 0; int resumed = 0;
    var points = new List<(long Ticks, double NowMs)>();
    long begin = Stopwatch.GetTimestamp(), last = begin, settled = 0; double offset = 0, worst = 0;
    FakeEngine.Heard.Clear();
    while (true)
    {
        Thread.Sleep(2);
        long ticks = Stopwatch.GetTimestamp();
        double elapsed = Stopwatch.GetElapsedTime(begin, ticks).TotalSeconds;
        nowMs += Stopwatch.GetElapsedTime(last, ticks).TotalMilliseconds * speed; last = ticks;
        if (song.TryGetPlayingPositionMs(out double heard)) { double diff = heard - nowMs; nowMs += Math.Abs(diff) > 50 ? diff : diff * 0.1; }
        else if (nowMs < song.LengthMs - 500 && song.TryResume(nowMs)) resumed++;
        points.Add((ticks, nowMs));
        // 始まって 0.8 秒たったら、譜面は実際の時間と同じ速さで進み続けるはず（音に何があっても）
        double line = Stopwatch.GetElapsedTime(begin, ticks).TotalMilliseconds * speed;
        if (elapsed > 0.8) { if (settled == 0) { settled = ticks; offset = nowMs - line; } worst = Math.Max(worst, Math.Abs(nowMs - line - offset)); }
        at(elapsed);
        if (elapsed > seconds) break;
    }
    Check(TakeAudioOutput.ShortQueue && now!.ShortQueue, "　演奏中は短い先読み");
    song.Dispose();
    Check(!TakeAudioOutput.ShortQueue && !now!.ShortQueue, "　終わったら元の長さ");
    // 聞こえた波から、その時刻に鳴っていた曲の位置を読んで、譜面の時計と比べる
    double worstHeard = 0, silent = 0;
    foreach ((long ticks, float value) in FakeEngine.Heard.ToArray())
    {
        if (ticks < settled || ticks > points[^1].Ticks) continue;
        int k = points.BinarySearch((ticks, 0), Comparer<(long Ticks, double NowMs)>.Create((a, b) => a.Ticks.CompareTo(b.Ticks)));
        if (k < 0) k = Math.Min(~k, points.Count - 1);
        double chart = points[k].NowMs - Stopwatch.GetElapsedTime(ticks, points[k].Ticks).TotalMilliseconds * speed;
        if (value < 0.001f) continue;
        silent++;
        worstHeard = Math.Max(worstHeard, Math.Abs(value / 0.8 * SongMs - chart));
    }
    silent = Stopwatch.GetElapsedTime(settled, points[^1].Ticks).TotalMilliseconds - silent;   // 曲が聞こえていなかった長さ
    return (worst, worstHeard, silent, resumed);
}
void Report(string name, (double WorstChart, double WorstHeard, double SilentMs, int Resumed) r, int resumes, double maxSilent) =>
    Check(r.WorstChart < 6 && r.WorstHeard < 6 && r.Resumed == resumes && r.SilentMs <= maxSilent + 30,
        $"{name}：譜面の乱れ {r.WorstChart:0.0}ms・曲と譜面のズレ 最大 {r.WorstHeard:0.0}ms・無音 {r.SilentMs:0}ms・鳴らし直し {r.Resumed}回");

bool done = false;
void Once(double t, double when, Action act) { if (!done && t > when) { done = true; act(); } }

Report("何も起きない", Play(1, 2.5, _ => { }), 0, 0);

done = false; int before = TakeAudioOutput.Recoveries;
Report("機器が抜ける → 同じ種類の機器", Play(1, 4, t => Once(t, 1.5, () => now!.Kill())), 1, 900);
Check(TakeAudioOutput.Recoveries == before + 1 && AudioManager.TakeMessage() is { } told && told.Contains("変わった"), "出口を1回だけ作り直して、お知らせを出す");

done = false;
Report("44100Hz の機器に変わる・1.5倍", Play(1.5, 4, t => Once(t, 1.5, () => { rate = 44100; now!.Kill(); })), 1, 900);
Check(TakeAudioOutput.SampleRate == 44100 && Head(trimmed) is >= 0 and < 0.3, "レートが違っても、前に読み込んだ打音が鳴る");

done = false; FakeEngine old = now!;
Report("既定の出力先を切り替える・48000Hz に戻る", Play(1, 5.5, t => Once(t, 1.5, () => { rate = 48000; endpoint = "B"; })), 1, 900);
Check(now != old && old.Stopped && TakeAudioOutput.Info!.EndpointId == "B" && Head(clean) is >= 0 and < 0.05, "新しい出力先へ移って、打音も鳴る");

done = false; _ = AudioManager.TakeMessage();
string? lost = null;
Report("しばらく出力先が無い", Play(1, 6, t => { Once(t, 1.5, () => { refuse = 2; now!.Kill(); }); lost ??= AudioManager.TakeMessage(); }), 1, 3000);
Check(lost?.Contains("見つかりません") == true, $"見つからない間のお知らせ：{lost}");

done = false; int stall = 0;
TakeAudioSong.TestFeed = () => { if (Interlocked.Exchange(ref stall, 0) == 1) Thread.Sleep(700); };
Report("曲の読み込みが 0.7 秒止まる", Play(1, 4, t => Once(t, 1.5, () => stall = 1)), 1, 1200);
TakeAudioSong.TestFeed = null;

trimmed.Dispose(); raw.Dispose(); clean.Dispose();
AudioManager.Free();
Check(TakeAudioOutput.Engine == null && now!.Stopped, "片付けたら、出口も止まる");
Directory.Delete(folder, true);
Console.WriteLine(bad == 0 ? "全部PASS" : $"{bad} 個 FAIL");
return bad == 0 ? 0 : 1;

// 10ms ごとに音を取りに来る、偽の機器。取った音が聞こえるのは 20ms 後
sealed class FakeEngine(int rate, string endpoint, bool broken = false) : OutputEngine, TakeAudioOutput.ITestEngine
{
    public const int PeriodMs = 10, DelayMs = 20;
    public static readonly System.Collections.Concurrent.ConcurrentQueue<(long Ticks, float Value)> Heard = new();
    private readonly List<float> all = new();
    private volatile bool dead;
    public int Rate => rate;
    public long Rendered { get { lock (all) return all.Count; } }
    public bool Stopped => Completion.IsCompleted;
    public float[] Copy(long from) { lock (all) return all.Skip((int)from).ToArray(); }
    public void Kill() => dead = true;

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);

    public void Run(CancellationToken cancel) => RunOnce(cancel, 1f, () =>
    {
        if (broken) throw new COMException("機器がありません（試験）");
        if (OperatingSystem.IsWindows()) timeBeginPeriod(1);
        int frames = rate * PeriodMs / 1000;
        var pcm = new PcmMixer(rate, maxBlockFrames: frames);
        var clock = new OutputClock(rate, (ulong)rate * 256);
        Volatile.Write(ref outputClock, clock);
        Volatile.Write(ref mixer, pcm);
        SetReady(new OutputInfo(endpoint, rate, 2, 32, frames * 2, PeriodMs, 0, null, false, false, clock.Frequency) { QueueTargetFrames = frames * 2, Api = "試験の機器" });
        float[] block = new float[frames * 2];
        long began = Stopwatch.GetTimestamp(), submitted = 0;
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                if (dead) throw new COMException("GetCurrentPadding が失敗しました（試験：機器が抜けた）", unchecked((int)0x88890004));
                double elapsed = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                if (elapsed < submitted * 1000.0 / rate) { Thread.Sleep(1); continue; }
                double played = Math.Max(0, elapsed - DelayMs) * rate / 1000;
                ulong qpc = SongClock.NowQpc100ns();
                clock.Publish((ulong)(played * 256), qpc);
                pcm.Render(block, submitted, new ClockSample((ulong)(played * 256), qpc));
                pcm.CommitRender();
                lock (all) for (int i = 0; i < frames; i++) all.Add(block[i * 2]);
                // 1ms ごとに、聞こえる時刻と値を残す
                for (int i = 0; i < frames; i += rate / 1000)
                    Heard.Enqueue((began + (long)(((submitted + i) * 1000.0 / rate + DelayMs) * Stopwatch.Frequency / 1000), block[i * 2]));
                submitted += frames;
            }
        }
        finally { Interlocked.Exchange(ref mixer, null)?.Close(); }
    });
}
