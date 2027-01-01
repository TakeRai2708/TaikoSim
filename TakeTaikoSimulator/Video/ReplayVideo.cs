using System.Collections.Concurrent;
using System.Diagnostics;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Platform;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Video;

// リプレイを mp4 にする（12/31 たけらい「リプレイのやつを録画にする機能は？」「ポップアップで動画化の進捗具合を表示したい」）
//   画面を録画するのではなく、演奏画面とリザルトを 1コマ分ずつ進めて、1コマずつ描いて書く。
//   PC が重くても、動画の中のコマは抜けない。絵を描くのはメインのスレッド、mp4 にするのは裏のスレッド。
//   Step を毎フレーム呼ぶ。1回に少しずつ進めるので、作っている間もポップアップは動く
internal sealed class ReplayVideo : IDisposable
{
    public enum Phase { Preparing, Rendering, Finishing, Done, Failed }

    private const double StepMs = 26;              // 1回の Step で使う時間（ポップアップが 30 FPS くらいで動く）
    private const int QueueFrames = 6;             // 書くのを待つコマ（1コマ 8MB。4K は 33MB）
    private const float FadeInSeconds = 0.4f;
    private const double ResultSeconds = 8.6;      // リザルトのだいたいの長さ（進み具合の計算だけに使う）

    /// <summary>動画を作れるか（Windows と Android。Android は、始まるときに CreateWriter を入れる）</summary>
    public static bool Available => CreateWriter != null || OperatingSystem.IsWindows() && !MobileHost.Active;
    /// <summary>mp4 を書く係を差しかえる（Android の MediaCodecWriter・試験）</summary>
    internal static Func<string, bool, VideoOptions, IVideoWriter>? CreateWriter;
    /// <summary>作る場所を差しかえる（Android は、アプリの中の一時の場所。できたら「写真」へ移す）</summary>
    internal static string? OtherFolder;
    public static string Folder => OtherFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "TakeTaiko");

    private readonly ReplayData replay;
    private readonly string song;
    private readonly VideoOptions options;
    private readonly Stopwatch clock = new();
    private string temporary = "";
    private Scene? scene;
    private bool entered;
    private VideoAudio? audio;
    private RenderTexture2D target;
    private Nv12Shader? shader;      // 動画の色にする所（使えなければ null で、CPU がする）
    private long drawTicks, readTicks, waitTicks, convertTicks, encodeTicks;   // どこに時間がかかったか（できたときにログへ）
    private long frame, audioFrames;
    private int waited;
    private double expectedSeconds = 60;
    private float shownProgress;

    private sealed record Item(Image Picture, bool Ready, long Frame, short[] Sound, long FirstSound);
    private BlockingCollection<Item>? queue;
    private Task? writing;
    private Task<string?>? saving;   // スマホ：「写真」に入れている所
    private volatile Exception? writeError;
    private volatile bool cancelled;
    private bool hardware = true, usedHardware;

    public Phase State { get; private set; }
    public string Error { get; private set; } = "";
    public string? FilePath { get; private set; }
    public string FileName { get; private set; } = "";
    public long FileBytes { get; private set; }
    public float Progress => State == Phase.Done ? 1f : shownProgress;
    public double VideoSeconds => frame / (double)options.Fps;
    public double ExpectedSeconds => Math.Max(expectedSeconds, VideoSeconds);
    public Texture2D? Preview => target.Id != 0 && frame > 0 ? target.Texture : null;

    /// <summary>残りのめやす（秒）。まだ分からなければ null</summary>
    public double? RemainingSeconds
    {
        get
        {
            double used = clock.Elapsed.TotalSeconds;
            return State != Phase.Rendering || used < 2 || shownProgress < 0.01f ? null : used / shownProgress * (1 - shownProgress);
        }
    }

    public ReplayVideo(ReplayData replay, string song, VideoOptions options)
    {
        this.replay = replay;
        this.song = song;
        this.options = options;
        PlayBackground.BeginPrepare(still: false);   // 背景の絵は、裏で読み始めておく
    }

    /// <summary>作りかけのファイル（無ければ空）</summary>
    public string TemporaryFile => temporary;

    /// <summary>止めている時間を、残り時間の計算に入れない</summary>
    public void Pause(bool on)
    {
        if (on) clock.Stop();
        else if (State is Phase.Rendering or Phase.Finishing && !clock.IsRunning) clock.Start();
    }

    // ===== 進める =====

    /// <summary>描画の外（Update）で、毎フレーム呼ぶ</summary>
    public void Step()
    {
        try
        {
            if (writeError is { } failed && State is Phase.Rendering or Phase.Finishing) { Fall(failed); return; }
            switch (State)
            {
                case Phase.Preparing:
                    if (++waited > 12) Begin();   // 先にポップアップを出してから、演奏画面を準備する（ここで少し止まる）
                    break;
                case Phase.Rendering:
                    var watch = Stopwatch.StartNew();
                    while (State == Phase.Rendering && queue!.Count < QueueFrames && watch.Elapsed.TotalMilliseconds < StepMs) RenderFrame();
                    shownProgress = Math.Max(shownProgress, (float)Math.Clamp(VideoSeconds / ExpectedSeconds, 0, 0.99));
                    break;
                case Phase.Finishing when saving != null ? saving.IsCompleted : writing!.IsCompleted:
                    if (saving != null) Saved(); else Complete();
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or VideoException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            Fall(ex);
        }
    }

    private void Begin()
    {
        VideoClock.Fps = options.Fps;
        Directory.CreateDirectory(Folder);
        DeleteLeftovers();
        temporary = Path.Combine(Folder, $"作成中_{Environment.ProcessId}_{Guid.NewGuid():N}.mp4");
        frame = audioFrames = 0;
        writeError = null;
        audio = new VideoAudio();
        if (target.Id == 0) target = Raylib.LoadRenderTexture(options.Width, options.Height);
        shader ??= Nv12Shader.Create(options.Width, options.Height);
        drawTicks = readTicks = waitTicks = convertTicks = encodeTicks = 0;
        PlayScene play = PlayScene.ForReplay(replay, song, returnToSelect: false);
        InClock(() => { scene = play; entered = true; play.Enter(); });
        if (play.VideoSeconds is not double length) throw new VideoException("譜面を読めないので、動画にできません");
        expectedSeconds = length + (options.Result ? ResultSeconds : 0);
        CheckSpace();

        queue = new BlockingCollection<Item>(QueueFrames + 1);
        BlockingCollection<Item> items = queue;
        bool gpu = hardware;
        string path = temporary;
        usedHardware = false;
        writing = Task.Factory.StartNew(() => Write(items, path, gpu), TaskCreationOptions.LongRunning);
        clock.Restart();
        State = Phase.Rendering;
    }

    // 前に作っている途中で落ちて、残っているファイルを消す（名前に、作っていたプロセスの番号が入っている）
    private static void DeleteLeftovers()
    {
        try
        {
            foreach (string file in Directory.GetFiles(Folder, "作成中_*.mp4"))
            {
                if (!int.TryParse(Path.GetFileName(file).Split('_')[1], out int id) || id == Environment.ProcessId) continue;
                try { using (Process.GetProcessById(id)) continue; }
                catch (ArgumentException) { File.Delete(file); }   // もう動いていない
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    private void CheckSpace()
    {
        try
        {
            string full = Path.GetFullPath(Folder);
            if ((OperatingSystem.IsWindows() ? Path.GetPathRoot(full) : full) is { Length: > 0 } root   // Windows 以外は、その場所そのものの空きを見る
                && new DriveInfo(root).AvailableFreeSpace < (long)(expectedSeconds * options.BytesPerSecond * 1.1) * (MobileHost.SaveVideo != null ? 2 : 1) + 200_000_000)
                throw new VideoException("保存先の空き容量が足りません");
        }
        catch (ArgumentException) { }   // ネットワークの場所など、空きが分からないときは、そのまま進める
    }

    // 1コマ：進める → 描く → 絵と音を、書く係に渡す
    private void RenderFrame()
    {
        bool ended = false;
        long at = Stopwatch.GetTimestamp();
        InClock(() =>
        {
            scene!.Update(frame == 0 ? 0f : VideoClock.FrameSeconds);
            if (VideoClock.Next is not { } next) return;
            VideoClock.Next = null;
            scene.Exit();
            entered = false;
            if (next is not ResultScene || !options.Result) { ended = true; return; }   // リザルトから次の画面へ行く所で終わり（リザルトを入れないなら、演奏が終わった所で）
            scene = next;
            entered = true;
            next.Enter();
            next.Update(0f);
        });
        short[] sound = audio!.MixTo(VideoSeconds);
        if (ended) { End(sound); return; }

        InClock(() => Screen.DrawTo(target, () =>
        {
            scene!.Draw();
            float dark = 1f - (float)VideoSeconds / FadeInSeconds;
            if (dark > 0f) Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, Raylib.ColorAlpha(Color.Black, dark));
        }));
        Lap(ref drawTicks, ref at);
        Image picture = shader != null ? shader.Convert(target.Texture) : Raylib.LoadImageFromTexture(target.Texture);
        Lap(ref readTicks, ref at);
        queue!.Add(new Item(picture, shader != null, frame, sound, audioFrames));
        Lap(ref waitTicks, ref at);
        audioFrames += sound.Length / VideoAudio.Channels;
        frame++;
    }

    private static void Lap(ref long total, ref long at)
    {
        long now = Stopwatch.GetTimestamp();
        total += now - at;
        at = now;
    }

    private void End(short[] sound)
    {
        queue!.Add(new Item(default, false, frame, sound, audioFrames));
        queue.CompleteAdding();
        ReleaseScene();
        State = Phase.Finishing;
        shownProgress = Math.Max(shownProgress, 0.99f);
    }

    // 動画の中の画面を動かす・描く間だけ、時計を動画のものにする
    private void InClock(Action action)
    {
        VideoClock.Enter(VideoSeconds, audio!);
        OptionBadges.ReplayOptions = replay.Options();
        // 音量と板は、動画の設定のものにする。BGM（リザルトの曲）は曲と、声は打音と同じ割合で変える
        SoundConfig sound = ConfigManager.Sound;
        GameConfig game = ConfigManager.Game;
        var keep = (sound.MusicVolume, sound.SeVolume, sound.BgmVolume, sound.VoiceVolume, game.ShowScoreboard);
        static int Along(int volume, int from, int to) => from <= 0 ? volume : Math.Clamp((int)Math.Round(volume * (double)to / from), 0, 100);
        (sound.MusicVolume, sound.SeVolume, sound.BgmVolume, sound.VoiceVolume, game.ShowScoreboard) =
            (options.Music, options.Se, Along(keep.BgmVolume, keep.MusicVolume, options.Music), Along(keep.VoiceVolume, keep.SeVolume, options.Se), options.Scoreboard);
        try { action(); }
        finally
        {
            (sound.MusicVolume, sound.SeVolume, sound.BgmVolume, sound.VoiceVolume, game.ShowScoreboard) = keep;
            VideoClock.Leave();
            OptionBadges.ReplayOptions = null;
        }
    }

    // ===== 書く（裏のスレッド） =====

    private unsafe void Write(BlockingCollection<Item> items, string path, bool gpu)
    {
        try
        {
            using IVideoWriter writer = Open(path, gpu);
            usedHardware = writer.Hardware;
            Console.WriteLine($"[動画] 書き始めました（{(writer.Hardware ? "グラフィックボードも使う" : "CPU だけ")}）");
            byte[] nv12 = new byte[options.Width * options.Height * 3 / 2];
            foreach (Item item in items.GetConsumingEnumerable())
            {
                try
                {
                    if (cancelled) continue;
                    writer.Audio(item.Sound, item.FirstSound);
                    if (item.Picture.Data == null) continue;
                    if (item.Picture.Format != PixelFormat.UncompressedR8G8B8A8) throw new VideoException($"画面の絵の形式が違います（{item.Picture.Format}）");
                    long at = Stopwatch.GetTimestamp();
                    if (item.Ready) new ReadOnlySpan<byte>(item.Picture.Data, nv12.Length).CopyTo(nv12);
                    else Nv12.Convert((byte*)item.Picture.Data, options.Width, options.Height, nv12);
                    Lap(ref convertTicks, ref at);
                    writer.Video(nv12, item.Frame);
                    Lap(ref encodeTicks, ref at);
                }
                finally { if (item.Picture.Data != null) Raylib.UnloadImage(item.Picture); }
            }
            if (!cancelled) writer.Finish();
        }
        catch (Exception ex)
        {
            writeError = ex;
            foreach (Item item in items.GetConsumingEnumerable())   // 残りの絵を捨てる（メインのスレッドが待たないように）
                if (item.Picture.Data != null) Raylib.UnloadImage(item.Picture);
        }
    }

    private IVideoWriter Open(string path, bool gpu)
    {
        if (CreateWriter != null) return CreateWriter(path, gpu, options);
        if (!gpu) return new MediaFoundationWriter(path, false, options);
        try { return new MediaFoundationWriter(path, true, options); }
        catch (VideoException ex)
        {
            Console.WriteLine($"[動画] グラフィックボードでは作れないので、CPU だけで作ります：{ex.Message}");
            return new MediaFoundationWriter(path, false, options);
        }
    }

    // ===== 終わり =====

    private void Complete()
    {
        ReleaseWriter();
        if (writeError is { } failed) { Fall(failed); return; }
        string name = $"{Screen.FileNamePart(replay.Title)}_{Chart.GetCourseName(replay.Course)}_{replay.Score}", to = Path.Combine(Folder, name + ".mp4");
        for (int i = 2; File.Exists(to); i++) to = Path.Combine(Folder, $"{name} ({i}).mp4");
        File.Move(temporary, to);
        temporary = to;
        FileName = Path.GetFileName(to);
        FileBytes = new FileInfo(to).Length;
        if (MobileHost.SaveVideo is { } save) { saving = Task.Run(() => save(to)); return; }   // 大きいファイルを写すので、裏で
        Finished(to);
    }

    private void Saved()
    {
        string? to = saving!.IsCompletedSuccessfully ? saving.Result : null;
        saving = null;
        if (to == null) { Fall(new VideoException("動画を「写真」に保存できませんでした")); return; }
        Finished(to);
    }

    private void Finished(string to)
    {
        temporary = "";
        FilePath = to;
        State = Phase.Done;
        Console.WriteLine($"[動画] {FileName}　{options.Width}×{options.Height}・{options.Fps}fps・{options.Mbps}Mbps　{VideoSeconds:0.0}秒・{FileBytes / 1048576.0:0.0}MB を {clock.Elapsed.TotalSeconds:0.0}秒で作りました");
        double Each(long ticks) => ticks * 1000.0 / Stopwatch.Frequency / Math.Max(1, frame);
        Console.WriteLine($"[動画] 1コマあたり：描く {Each(drawTicks):0.00}ms・読み返す {Each(readTicks):0.00}ms・待つ {Each(waitTicks):0.00}ms ／ 裏：色 {Each(convertTicks):0.00}ms・書く {Each(encodeTicks):0.00}ms（色の変換は{(shader != null ? "グラフィックボード" : "CPU")}）");
    }

    // だめだったとき。グラフィックボードを使っていたら、CPU だけで最初から1回だけやり直す
    private void Fall(Exception ex)
    {
        Console.WriteLine($"[動画] 作れませんでした（{frame}コマ目）：{ex.GetType().Name} {ex.Message}");
        bool again = hardware && usedHardware && ex is VideoException;
        Clean();
        if (again)
        {
            Console.WriteLine("[動画] CPU だけで、最初から作り直します");
            hardware = false;
            waited = 0;
            shownProgress = 0;
            State = Phase.Preparing;
            return;
        }
        Error = ex switch
        {
            DllNotFoundException or EntryPointNotFoundException => "この Windows には、動画を作る機能（メディア機能）が入っていません",
            UnauthorizedAccessException => "「ビデオ」フォルダに保存できませんでした",
            VideoException { Message: var text } when !text.Contains("0x") => text,
            _ => $"動画を作れませんでした（{ex.Message}）",
        };
        State = Phase.Failed;
    }

    private void ReleaseScene()
    {
        if (scene != null && entered) InClock(scene.Exit);
        scene = null;
        entered = false;
        VideoClock.Next = null;
        audio?.Dispose();
        audio = null;
    }

    private void ReleaseWriter()
    {
        if (queue is { IsAddingCompleted: false }) queue.CompleteAdding();
        writing?.Wait();
        writing = null;
        queue?.Dispose();
        queue = null;
    }

    private void Clean()
    {
        cancelled = true;
        ReleaseWriter();
        cancelled = false;
        saving?.ContinueWith(_ => { }).Wait();   // 「写真」に入れている途中なら、終わるまで待つ
        saving = null;
        ReleaseScene();
        if (temporary.Length == 0) return;
        try { File.Delete(temporary); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine($"[動画] 途中のファイルを消せませんでした：{ex.Message}"); }
        temporary = "";
    }

    /// <summary>やめる・片付ける（途中のファイルは消す。できあがった動画は残る）</summary>
    public void Dispose()
    {
        Clean();
        if (target.Id != 0) Raylib.UnloadRenderTexture(target);
        target = default;
        shader?.Dispose();
        shader = null;
    }
}
