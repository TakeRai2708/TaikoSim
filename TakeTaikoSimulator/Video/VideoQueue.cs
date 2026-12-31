using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Platform;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Video;

public enum VideoJobState { Waiting, Preparing, Rendering, Finishing, Done, Failed, Cancelled }

/// <summary>頼まれた動画1本</summary>
internal sealed class VideoJob
{
    public required ReplayData Replay { get; init; }
    public required string Song { get; init; }
    public required int Side { get; init; }
    public required int KeySet { get; init; }
    public required int Profile { get; init; }
    public required int SongsPlayed { get; init; }
    public required VideoOptions Options { get; init; }

    public VideoJobState State { get; internal set; }
    public float Progress { get; internal set; }
    public double VideoSeconds { get; internal set; }
    public double ExpectedSeconds { get; internal set; }
    public double? RemainingSeconds { get; internal set; }
    public string Error { get; internal set; } = "";
    public string? FilePath { get; internal set; }   // スマホでは、「写真」の中の名前（content://…）
    public string FileName { get; internal set; } = "";
    public long FileBytes { get; internal set; }
    internal string TemporaryFile = "";

    public bool Finished => State is VideoJobState.Done or VideoJobState.Failed or VideoJobState.Cancelled;
    public bool Is(ReplayData replay) => Replay.PlayedAt == replay.PlayedAt && Replay.Key == replay.Key && Replay.Profile == replay.Profile;

    public string RemainingText => RemainingSeconds switch
    {
        null => "",
        < 10 => "残り 約10秒以内",
        < 60 and double s => $"残り 約{Math.Ceiling(s / 10) * 10:0}秒",
        double s => $"残り 約{Math.Ceiling(s / 60):0}分",
    };
}

// 動画作りの係（12/31 たけらい「バックグラウンド処理にしない？動画作成」「画面の端で進行状態表示させたい」）
//   動画は、画面に出ないもう1つの TakeTaiko（VideoWorker）が作る。こちらは、順番に起動して、進み具合を受け取るだけ。
//   ・1本ずつ、頼まれた順に作る
//   ・演奏・タイミング調整の間は止める（グラフィックボードと CPU を演奏に使う）
//   ・本体を閉じるときは、最後まで待つか、やめるかを聞く（Overlays/VideoExitPrompt.cs）
//   ・スマホは、もう1つ起動できないので、このアプリの中で作る（inside）。リプレイの一覧のポップアップを開いている間だけ進む
//   呼ぶのは全部メインのスレッドから。裏の TakeTaiko からの行だけ、別のスレッドで受けて inbox に入れる
internal static class VideoQueue
{
    public const float ResultShowSeconds = 8f;   // 「動画ができました」を端に出しておく長さ

    /// <summary>試験用：裏の TakeTaiko の起動のしかたを差しかえる</summary>
    internal static Func<ProcessStartInfo>? TestStart;

    private static readonly List<VideoJob> jobs = new();
    private static readonly ConcurrentQueue<(VideoJob Job, string Line)> inbox = new();
    private static VideoJob? current;
    private static Process? process;
    private static string replayFile = "";
    private static bool pauseSent, previewSent;
    private static float exitedFor;         // 裏の TakeTaiko が終わってからの秒（最後の行が、少し遅れて届くことがある）
    private static byte[]? previewPixels;   // 届いたばかりの絵（まだ GPU に送っていない）
    private static Texture2D preview;
    private static VideoJob? previewOf;     // どの動画の絵か（できたあとも、次を作り始めるまで出しておく）
    internal const string ReplayPrefix = "TakeTaiko_";
    private static float previewWanted;     // ポップアップが見ている間だけ、絵を送ってもらう

    private static ReplayVideo? inside;     // スマホ：このアプリの中で作っているもの（できたあとも、絵を出すために残す）

    public static bool Available => ReplayVideo.Available;
    /// <summary>「（場所）に保存されました」</summary>
    public static string SavedText(VideoJob job) => Inside ? "「写真」に保存されました" : $"{Path.GetDirectoryName(job.FilePath)} に保存されました";
    /// <summary>このアプリの中で作るか（スマホ）</summary>
    public static bool Inside => MobileHost.Active;
    public static VideoJob? Current => current;
    public static bool Busy => jobs.Any(j => !j.Finished);
    public static int WaitingCount => jobs.Count(j => j.State == VideoJobState.Waiting);
    /// <summary>最後に終わったもの（端のお知らせ用）と、終わってからの秒</summary>
    public static VideoJob? LastFinished { get; private set; }
    public static float SinceFinished { get; private set; }

    public static VideoJob? Find(ReplayData replay) => jobs.FindLast(j => j.Is(replay) && j.State != VideoJobState.Cancelled);

    // ===== 頼む・やめる =====

    public static VideoJob Add(ReplayData replay, string song, VideoOptions options)
    {
        int side = LocalSession.Controller;
        jobs.RemoveAll(j => j.Finished && j.Is(replay));
        var job = new VideoJob
        {
            Replay = replay, Song = song, Side = side, KeySet = LocalSession.KeySets[side], Profile = SongHistory.ActiveProfile, SongsPlayed = LocalSession.SongsPlayed, Options = options,
        };
        jobs.Add(job);
        return job;
    }

    public static void Cancel(VideoJob job)
    {
        if (job.Finished) return;
        job.State = VideoJobState.Cancelled;
        if (job == current) StopProcess();
        jobs.Remove(job);
    }

    public static void CancelAll()
    {
        foreach (VideoJob job in jobs.Where(j => !j.Finished).ToArray()) Cancel(job);
    }

    // ===== 毎フレーム =====

    /// <param name="playing">演奏中（動画作りを止める）</param>
    public static void Update(float dt, bool playing)
    {
        if (LastFinished != null) SinceFinished += playing ? 0 : dt;   // 演奏中に数えない（終わったのを見のがさないように）
        if (Inside && current is { } mine && inside != null && !playing) StepInside(mine, inside);
        while (inbox.TryDequeue(out var item)) if (item.Job == current) Receive(item.Job, item.Line);
        if (current is { } job && process is { } running)
        {
            if (job.Finished) StopProcess();
            else if (HasExited(running) && (exitedFor += Math.Min(dt, 0.1f)) > 1f) Fail(job, "動画を作る TakeTaiko が、途中で終了しました");
            else
            {
                if (playing != pauseSent) Command((pauseSent = playing) ? "pause" : "resume");
                bool want = previewWanted > 0;
                if (want != previewSent) Command((previewSent = want) ? "preview on" : "preview off");
            }
        }
        previewWanted -= dt;
        if (current == null && !playing && jobs.Find(j => j.State == VideoJobState.Waiting) is { } next) Start(next);
    }

    /// <summary>今作っている所の絵（ポップアップが毎フレーム呼ぶ。呼ばれなくなったら、送ってもらうのをやめる）</summary>
    public static unsafe Texture2D? Preview(VideoJob job)
    {
        if (job != previewOf) return null;
        if (inside != null) return inside.Preview;
        if (job == current) previewWanted = 0.5f;
        if (Interlocked.Exchange(ref previewPixels, null) is { } pixels)
            fixed (byte* data = pixels)
            {
                if (preview.Id == 0)
                {
                    preview = Raylib.LoadTextureFromImage(new Image { Data = data, Width = VideoWorker.PreviewWidth, Height = VideoWorker.PreviewHeight, Mipmaps = 1, Format = PixelFormat.UncompressedR8G8B8 });
                    Raylib.SetTextureFilter(preview, TextureFilter.Bilinear);
                }
                else Raylib.UpdateTexture(preview, data);
            }
        return preview.Id == 0 ? null : preview;
    }

    // ===== 裏の TakeTaiko =====

    private static void Start(VideoJob job)
    {
        current = job;
        job.State = VideoJobState.Preparing;
        pauseSent = previewSent = false;
        exitedFor = 0;
        previewPixels = null;
        if (preview.Id != 0) Raylib.UnloadTexture(preview);
        (preview, previewOf) = (default, job);
        if (Inside)
        {
            inside?.Dispose();
            inside = new ReplayVideo(job.Replay, job.Song, job.Options);
            return;
        }
        try
        {
            // 今の設定（スキン・音量・着せ替え）で作るように、先に保存しておく。リプレイは、途中で消されてもいいように写しを渡す
            ConfigManager.SaveAll();
            replayFile = Path.Combine(Path.GetTempPath(), $"{ReplayPrefix}{Guid.NewGuid():N}{ReplayStore.Extension}");
            using (FileStream file = File.Create(replayFile)) job.Replay.Write(file);

            var (genre, color) = SongCounter.GenreInfo(job.Song);
            var request = new VideoRequest(replayFile, job.Song, job.Side, job.KeySet, job.Profile, job.SongsPlayed, genre, color, job.Options);
            ProcessStartInfo start = TestStart?.Invoke() ?? new ProcessStartInfo(Environment.ProcessPath!) { WorkingDirectory = AppContext.BaseDirectory };
            foreach (string argument in request.ToArguments()) start.ArgumentList.Add(argument);
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
            start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;

            process = new Process { StartInfo = start };
            process.OutputDataReceived += (_, e) => Take(job, e.Data);
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) Console.WriteLine($"[動画：エラー] {e.Data}"); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Console.WriteLine($"[動画] 裏で作り始めました：{job.Replay.Title}（プロセス {process.Id}）");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.WriteLine($"[動画] 始められませんでした：{ex.Message}");
            Fail(job, "動画の作成を始められませんでした");
        }
    }

    private static void StepInside(VideoJob job, ReplayVideo video)
    {
        video.Step();
        (job.Progress, job.VideoSeconds, job.ExpectedSeconds, job.RemainingSeconds) = (video.Progress, video.VideoSeconds, video.ExpectedSeconds, video.RemainingSeconds);
        switch (video.State)
        {
            case ReplayVideo.Phase.Done:
                (job.FilePath, job.FileName, job.FileBytes, job.Progress) = (video.FilePath, video.FileName, video.FileBytes, 1f);
                Finish(job, VideoJobState.Done);
                break;
            case ReplayVideo.Phase.Failed: Fail(job, video.Error); break;
            case ReplayVideo.Phase.Rendering: job.State = VideoJobState.Rendering; break;
            case ReplayVideo.Phase.Finishing: job.State = VideoJobState.Finishing; break;
        }
    }

    /// <summary>スマホ：ポップアップを閉じた。まだ途中ならやめて、作っていたものを片付ける</summary>
    public static void CloseInside()
    {
        if (!Inside) return;
        CancelAll();
        inside?.Dispose();
        (inside, previewOf) = (null, null);
    }

    // 裏の TakeTaiko から1行届いた（別のスレッド）
    private static void Take(VideoJob job, string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        if (line[0] != VideoWorker.Mark) { Console.WriteLine($"[動画：裏] {line}"); return; }
        if (!line.StartsWith(VideoWorker.Mark + "P\t")) { inbox.Enqueue((job, line[1..])); return; }
        try
        {
            byte[] pixels = Convert.FromBase64String(line[3..]);
            if (job == previewOf && pixels.Length == VideoWorker.PreviewWidth * VideoWorker.PreviewHeight * 3) Interlocked.Exchange(ref previewPixels, pixels);
        }
        catch (FormatException) { }
    }

    private static void Receive(VideoJob job, string line)
    {
        string[] f = line.Split('\t');
        double Number(int i) => i < f.Length && double.TryParse(f[i], CultureInfo.InvariantCulture, out double v) ? v : 0;
        switch (f[0])
        {
            case "S" when f.Length >= 7:
                if (Enum.TryParse(f[1], out VideoJobState state) && state is VideoJobState.Preparing or VideoJobState.Rendering or VideoJobState.Finishing) job.State = state;
                (job.Progress, job.VideoSeconds, job.ExpectedSeconds) = ((float)Number(2), Number(3), Number(4));
                job.RemainingSeconds = Number(5) is >= 0 and var left ? left : null;
                job.TemporaryFile = f[6];
                break;
            case "D" when f.Length >= 4:
                (job.FilePath, job.FileName, job.FileBytes, job.VideoSeconds, job.Progress, job.TemporaryFile) = (f[1], Path.GetFileName(f[1]), (long)Number(2), Number(3), 1f, "");
                Finish(job, VideoJobState.Done);
                break;
            case "F":
                Fail(job, f.Length > 1 ? f[1] : "動画を作れませんでした");
                break;
        }
    }

    private static void Fail(VideoJob job, string error)
    {
        job.Error = error;
        Finish(job, VideoJobState.Failed);
    }

    private static void Finish(VideoJob job, VideoJobState state)
    {
        job.State = state;
        (LastFinished, SinceFinished) = (job, 0);
        Console.WriteLine($"[動画] {(state == VideoJobState.Done ? $"できました：{job.FilePath}" : $"作れませんでした：{job.Error}")}");
        StopProcess();
    }

    private static void Command(string text)
    {
        try { process?.StandardInput.WriteLine(text); process?.StandardInput.Flush(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }   // もう終わっている。Update が気づく
    }

    private static bool HasExited(Process p) { try { return p.HasExited; } catch (InvalidOperationException) { return true; } }

    // 裏の TakeTaiko を終わらせて、作りかけのファイルを片付ける（待つのは裏で）
    private static Task cleaning = Task.CompletedTask;
    private static void StopProcess()
    {
        VideoJob? job = current;
        (Process? old, string replay, string temporary) = (process, replayFile, job?.TemporaryFile ?? "");
        if (old != null) Command("quit");
        (current, process, replayFile) = (null, null, "");
        cleaning = Task.WhenAll(cleaning, Task.Run(() =>
        {
            if (old != null)
            {
                try
                {
                    old.StandardInput.Close();
                    if (!old.WaitForExit(8000)) { old.Kill(); old.WaitForExit(2000); }
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { }
                old.Dispose();
            }
            foreach (string file in new[] { replay, temporary })
                try { if (file.Length > 0) File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine($"[動画] 途中のファイルを消せませんでした：{ex.Message}"); }
        }));
    }

    /// <summary>本体が終わるとき：残りをやめて、片付くまで待つ</summary>
    public static void Shutdown()
    {
        CancelAll();
        CloseInside();
        if (preview.Id != 0) Raylib.UnloadTexture(preview);
        preview = default;
        cleaning.Wait(12000);
    }
}
