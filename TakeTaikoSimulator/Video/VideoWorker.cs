using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using ManagedBass;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Diagnostics;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Platform;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Video;

/// <summary>裏で動画を作るときに、本体から渡すもの</summary>
internal sealed record VideoRequest(string ReplayFile, string Song, int Side, int KeySet, int Profile, int SongsPlayed, string Genre, Color GenreColor, VideoOptions Options)
{
    public IEnumerable<string> ToArguments() =>
        [VideoWorker.Mode, ReplayFile, Song, .. new[] { Side, KeySet, Profile, SongsPlayed }.Select(n => n.ToString(CultureInfo.InvariantCulture)),
            Genre, $"{GenreColor.R:X2}{GenreColor.G:X2}{GenreColor.B:X2}", Options.ToText()];

    public static VideoRequest? From(string[] args)
    {
        if (args.Length != 10 || args[0] != VideoWorker.Mode) return null;
        int[] numbers = new int[4];
        for (int i = 0; i < 4; i++) if (!int.TryParse(args[3 + i], CultureInfo.InvariantCulture, out numbers[i])) return null;
        if (numbers[0] is < 0 or > 1 || numbers[1] is < 0 or > 1 || !int.TryParse(args[8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int color) || VideoOptions.Parse(args[9]) is not { } options) return null;
        return new(args[1], args[2], numbers[0], numbers[1], numbers[2], numbers[3], args[7], new Color((byte)(color >> 16), (byte)(color >> 8), (byte)color, (byte)255), options);
    }
}

// 動画だけを作る、画面に出ない TakeTaiko（12/31 たけらい「バックグラウンド処理にしない？動画作成」）
//   本体（VideoQueue）が、同じ exe を「--make-video …」で起動する。1つの動画を作ったら終わる。
//   ・設定・記録・スキンは読むだけ（SafeFile.ReadOnly）。音は鳴らさない。更新の確認・Discord・オンラインは動かさない
//   ・本体 → こちら：標準入力に「pause」「resume」「preview」「quit」。閉じたら（本体が落ちても）やめて片付ける
//   ・こちら → 本体：標準出力に、頭が Mark の行。それ以外の行はログ
internal static class VideoWorker
{
    public const string Mode = "--make-video";
    public const char Mark = '\u0001';
    public const int PreviewWidth = 800, PreviewHeight = 450;
    private const int ReportMs = 100, PreviewMs = 250, IdlePreviewMs = 3000;   // 見ていない間も、できたときに出す絵をたまに送る
    private const double CharaWaitSeconds = 90;

    /// <summary>この TakeTaiko が、動画だけを作る方か</summary>
    public static bool Active { get; private set; }
    /// <summary>曲名の下の札に出すジャンル（曲の一覧は読まないので、本体から受け取る）</summary>
    public static (string Name, Color Color) Genre { get; private set; } = ("", Color.White);

    private static volatile bool paused, quit, wantPreview;

    public static int Run(string[] args)
    {
        Active = true;
        SafeFile.ReadOnly = true;
        Console.SetOut(new Output());
        CrashLog.Install();
        if (VideoRequest.From(args) is not { } request) { Send("F", "動画の作成を始められませんでした"); return 2; }
        new Thread(Listen) { IsBackground = true, Name = "VideoCommands" }.Start();
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; }   // 遊んでいる方を優先する
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) { }

        try
        {
            ReplayData replay = ReplayStore.Load(request.ReplayFile);
            if (Path.GetFileName(request.ReplayFile).StartsWith(VideoQueue.ReplayPrefix)) File.Delete(request.ReplayFile);   // 本体が作った写し。もう要らない
            if (!Open()) { Send("F", "動画を作るための画面を準備できませんでした"); return 3; }
            Genre = (request.Genre, request.GenreColor);
            LocalSession.Reset();
            SongHistory.SelectProfile(request.Profile);
            LocalSession.Join(request.Side, request.KeySet, request.Profile);
            LocalSession.SongsPlayed = request.SongsPlayed;
            if (LoadSkin()) Make(replay, request.Song, request.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[動画] 準備できませんでした：{ex}");
            Send("F", $"動画を作る準備ができませんでした（{ex.Message}）");
        }
        finally { Close(); }
        return 0;
    }

    // 本体からの合図を待つ（裏のスレッド）
    private static void Listen()
    {
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput());
            while (input.ReadLine() is { } line)
                switch (line)
                {
                    case "pause": paused = true; break;
                    case "resume": paused = false; break;
                    case "preview on": wantPreview = true; break;
                    case "preview off": wantPreview = false; break;
                    case "quit": quit = true; return;
                }
        }
        catch (IOException) { }
        quit = true;   // 本体が終わった
    }

    // 標準出力。本体が落ちて受け取る相手がいなくなっても、エラーにせず、やめて片付けに入る
    private sealed class Output : TextWriter
    {
        private readonly StreamWriter to = new(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        private readonly Lock gate = new();
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) => Put(value.ToString());
        public override void Write(string? value) => Put(value ?? "");
        public override void WriteLine(string? value) => Put(value + "\n");
        public override void WriteLine() => Put("\n");
        private void Put(string text)
        {
            lock (gate)
                try { to.Write(text); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { quit = true; }
        }
    }

    private static void Send(params string[] fields) =>
        Console.Out.WriteLine(Mark + string.Join('\t', fields.Select(f => f.ReplaceLineEndings(" ").Replace('\t', ' '))));
    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    // 画面に出ない窓・文字・音（鳴らさない）
    private static bool Open()
    {
        ConfigManager.LoadAll();
        GraphicsBackend.Select(ConfigManager.Game.GraphicsBackend);
        RaylibLog.Start();
        RaylibLog.QuietAfterStartup();
        Raylib.SetConfigFlags(ConfigFlags.HiddenWindow);
        AppWindow.Init(WindowSystemType.Raylib, 320, 180, "TakeTaiko（動画）");
        if (!AppWindow.IsWindowReady()) return false;
        Raylib.SetTargetFPS(0);
        Screen.Init();
        FontManager.Init();
        AudioManager.InitSilent();
        return true;
    }

    private static bool LoadSkin()
    {
        foreach (var _ in SkinManager.ReloadSteps()) if (quit) return false;
        // どんちゃんの絵は、本体が作り置きしたものを使う。まだ作っている途中なら、少し待つ
        var watch = Stopwatch.StartNew();
        while (CharaBaker.IsWorking && !quit && watch.Elapsed.TotalSeconds < CharaWaitSeconds) Thread.Sleep(50);
        return !quit;
    }

    private static void Make(ReplayData replay, string song, VideoOptions options)
    {
        using var video = new ReplayVideo(replay, song, options);
        var report = Stopwatch.StartNew();
        var preview = Stopwatch.StartNew();
        RenderTexture2D small = Raylib.LoadRenderTexture(PreviewWidth, PreviewHeight);
        while (!quit)
        {
            bool stop = paused;
            video.Pause(stop);
            if (stop) Thread.Sleep(30);
            else video.Step();

            ReplayVideo.Phase state = video.State;
            if (state == ReplayVideo.Phase.Done)
            {
                Send("D", video.FilePath!, video.FileBytes.ToString(CultureInfo.InvariantCulture), Number(video.VideoSeconds));
                break;
            }
            if (state == ReplayVideo.Phase.Failed) { Send("F", video.Error); break; }
            if (report.ElapsedMilliseconds >= ReportMs)
            {
                report.Restart();
                Send("S", state.ToString(), Number(video.Progress), Number(video.VideoSeconds), Number(video.ExpectedSeconds),
                    Number(video.RemainingSeconds ?? -1), video.TemporaryFile);
            }
            if (!stop && preview.ElapsedMilliseconds >= (wantPreview ? PreviewMs : IdlePreviewMs) && video.Preview is { } picture)
            {
                preview.Restart();
                SendPreview(picture, small);
            }
            if (state is ReplayVideo.Phase.Preparing or ReplayVideo.Phase.Finishing) Thread.Sleep(10);
            // 窓の合図を受け取る（しないと、Windows に「応答なし」と思われる）
            Raylib.PollInputEvents();
        }
        Raylib.UnloadRenderTexture(small);
    }

    // 今作っている所の絵を、小さくして本体へ送る（ポップアップを開いている間だけ）
    private static unsafe void SendPreview(Texture2D picture, RenderTexture2D small)
    {
        Raylib.BeginTextureMode(small);
        // 透明度は 1 とは限らないので、色だけを写す（Screen.DrawToWindow と同じ）
        Rlgl.SetBlendFactorsSeparate(Rlgl.ONE, 0, 0, Rlgl.ONE, Rlgl.FUNC_ADD, Rlgl.FUNC_ADD);
        Raylib.BeginBlendMode(BlendMode.CustomSeparate);
        Raylib.DrawTexturePro(picture, new(0, 0, picture.Width, picture.Height), new(0, 0, PreviewWidth, PreviewHeight), Vector2.Zero, 0f, Color.White);
        Raylib.EndBlendMode();
        Raylib.EndTextureMode();
        Image image = Raylib.LoadImageFromTexture(small.Texture);
        Raylib.ImageFormat(ref image, PixelFormat.UncompressedR8G8B8);
        var pixels = new ReadOnlySpan<byte>(image.Data, PreviewWidth * PreviewHeight * 3);
        long light = 0;
        for (int i = 0; i < pixels.Length; i += 97) light += pixels[i];
        string? text = light * 97 / pixels.Length < 8 ? null : Convert.ToBase64String(pixels);   // 暗転している間は送らない（最後の絵が真っ黒にならないように）
        Raylib.UnloadImage(image);
        if (text != null) Send("P", text);
    }

    private static void Close()
    {
        if (!AppWindow.IsWindowReady()) return;
        CharaBaker.Stop();
        AudioManager.Free();
        AppWindow.CloseWindow();
    }
}
