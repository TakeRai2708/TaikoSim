using System.Diagnostics;
using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;
using TakeTaikoSimulator.Video;

namespace TakeTaikoSimulator.Scenes;

// リプレイの一覧：「動画にする」と、進み具合のポップアップ（12/31）
public sealed partial class ReplayListScene
{
    private ReplayVideo? video;
    private string videoTitle = "", videoDetail = "";
    private bool videoStopping;      // 「やめますか？」を出している
    private bool videoStopChoice;    // true：やめる
    private float videoShown;        // ポップアップの出始め

    private static readonly Rectangle VideoPanel = new(500, 150, 920, 780);
    private static readonly Rectangle VideoPicture = new(560, 262, 800, 450);

    // 作っている間は、設定を開けない（スキンや音が変わると、動画の途中から変わってしまう）
    public override bool CanOpenSettings => video == null && base.CanOpenSettings;

    public override void Exit()
    {
        video?.Dispose();
        video = null;
    }

    private void MakeVideo()
    {
        if (!ReplayVideo.Available || video != null || OpenSelected() is not { } opened) return;
        MenuSounds.Don();
        ReplayData replay = opened.Replay;
        videoTitle = replay.Title;
        videoDetail = $"{Chart.GetCourseName(replay.Course)}　{replay.Score}　{DateText(replay.PlayedAt)}";
        videoStopping = false;
        videoShown = 0f;
        video = new ReplayVideo(replay, opened.Song);
    }

    // 作っている間は true（一覧は操作させない）
    private bool UpdateVideo(float dt, bool decide, int side)
    {
        if (video == null) return false;
        videoShown = Math.Min(1f, videoShown + dt / 0.18f);
        ReplayVideo.Phase before = video.State;
        video.Step();
        bool over = video.State is ReplayVideo.Phase.Done or ReplayVideo.Phase.Failed;
        if (over && before != video.State) { videoStopping = false; MenuSounds.Don(); }
        else if (over) { if (decide) CloseVideo(); }
        else if (videoStopping)
        {
            if (side != 0) { videoStopChoice = side > 0; MenuSounds.Ka(); }
            else if (decide) AnswerStop(videoStopChoice);
        }
        return true;
    }

    private void AskStop()
    {
        MenuSounds.Ka();
        videoStopping = true;
        videoStopChoice = false;   // はじめは「続ける」
    }

    private void AnswerStop(bool stop)
    {
        videoStopping = false;
        if (!stop) { MenuSounds.Ka(); return; }
        MenuSounds.Don();
        CloseVideo();
        Say("動画の作成をやめました");
    }

    private void CloseVideo()
    {
        video?.Dispose();
        video = null;
    }

    // Esc：作っている間は「やめますか？」、終わっていれば閉じる
    private bool VideoBack()
    {
        if (video == null) return false;
        if (video.State is ReplayVideo.Phase.Done or ReplayVideo.Phase.Failed) { MenuSounds.Ka(); CloseVideo(); }
        else if (videoStopping) AnswerStop(false);
        else AskStop();
        return true;
    }

    // ===== 描画 =====

    private void DrawVideo()
    {
        if (video == null) return;
        float ease = 1f - MathF.Pow(1f - videoShown, 3f);
        Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, new Color(0, 0, 0, (int)(170 * ease)));
        Gui.SetClip(videoShown >= 1f ? VideoPanel : new(0, 0, 0, 0));
        Rlgl.PushMatrix();
        Rlgl.Translatef(0, 24f * (1f - ease), 0);
        UiTheme.FillPanel(VideoPanel, 22);
        SmoothShapes.Border(VideoPanel, 22, 1.5f, Gui.BorderColor);

        ReplayVideo.Phase state = video.State;
        string title = state switch
        {
            ReplayVideo.Phase.Preparing => "動画を準備しています",
            ReplayVideo.Phase.Finishing => "動画を仕上げています",
            ReplayVideo.Phase.Done => "動画ができました",
            ReplayVideo.Phase.Failed => "動画を作れませんでした",
            _ => "動画を作っています",
        };
        float x = VideoPicture.X, width = VideoPicture.Width;
        FontManager.Draw(title, x, VideoPanel.Y + 28, 36, state == ReplayVideo.Phase.Failed ? Gui.TextColor : Gui.SakuraColor);
        FontManager.Draw(Fit($"{videoTitle}　{videoDetail}", width, 22), x, VideoPanel.Y + 74, 22, Gui.SubTextColor);

        DrawVideoPicture();
        DrawVideoProgress(x, VideoPicture.Y + VideoPicture.Height + 22, width);
        DrawVideoButtons(x, VideoPanel.Y + VideoPanel.Height - 98, width);
        Rlgl.PopMatrix();
        Gui.ResetClip();
    }

    // 今作っている所の絵
    private void DrawVideoPicture()
    {
        Raylib.DrawRectangleRec(VideoPicture, Color.Black);
        if (video!.Preview is { } picture)
        {
            // 描く先の絵は上下が逆で、透明度も 1 とは限らないので、色だけを写す（Screen.DrawToWindow と同じ）
            Rlgl.SetBlendFactorsSeparate(Rlgl.ONE, 0, 0, Rlgl.ONE, Rlgl.FUNC_ADD, Rlgl.FUNC_ADD);
            Raylib.BeginBlendMode(BlendMode.CustomSeparate);
            Raylib.DrawTexturePro(picture, new(0, 0, picture.Width, -picture.Height), VideoPicture, Vector2.Zero, 0f, Color.White);
            Raylib.EndBlendMode();
        }
        else Gui.DrawCentered("準備しています", VideoPicture, 26, Gui.MutedTextColor);
        SmoothShapes.Border(new(VideoPicture.X - 1, VideoPicture.Y - 1, VideoPicture.Width + 2, VideoPicture.Height + 2), 2, 1.5f, Gui.BorderColor);

        if (!videoStopping) return;
        Raylib.DrawRectangleRec(VideoPicture, new Color(0, 0, 0, 200));
        Gui.DrawCentered("動画の作成をやめますか？", new(VideoPicture.X, VideoPicture.Y + 170, VideoPicture.Width, 44), 34, Color.White);
        Gui.DrawCentered("途中まで作った動画は消えます。リプレイは残ります", new(VideoPicture.X, VideoPicture.Y + 226, VideoPicture.Width, 34), 22, new Color(210, 210, 210, 255));
    }

    private void DrawVideoProgress(float x, float y, float width)
    {
        switch (video!.State)
        {
            case ReplayVideo.Phase.Failed:
                FontManager.Draw(Fit(video.Error, width, 24), x, y + 8, 24, Gui.TextColor);
                return;
            case ReplayVideo.Phase.Done:
                FontManager.Draw(Fit(Path.GetFileName(video.FilePath)!, width, 24), x, y, 24, Gui.TextColor);
                FontManager.Draw($"{VideoTime(video.VideoSeconds)}　{video.FileBytes / 1048576.0:0} MB　「ビデオ」の TakeTaiko フォルダに保存しました", x, y + 34, 20, Gui.SubTextColor);
                return;
        }
        float progress = Gui.Approach("video:progress", video.Progress, 10f);
        Rectangle track = new(x, y + 4, width - 100, 14);
        SmoothShapes.Rectangle(track, 7, Gui.TrackColor);
        if (progress > 0.002f)
        {
            Rectangle fill = track with { Width = Math.Max(14, track.Width * progress) };
            SmoothShapes.Rectangle(fill, 7, Gui.AccentColor);
        }
        string percent = $"{(int)(video.Progress * 100)}%";
        FontManager.Draw(percent, x + width - FontManager.Measure(percent, 32).X, y - 6, 32, Gui.TextColor);
        FontManager.Draw($"{VideoTime(video.VideoSeconds)} / {VideoTime(video.ExpectedSeconds)}", x, y + 32, 22, Gui.SubTextColor);
        string left = video.RemainingSeconds switch
        {
            null => "",
            < 10 => "残り 約10秒以内",
            < 60 and double s => $"残り 約{Math.Ceiling(s / 10) * 10:0}秒",
            double s => $"残り 約{Math.Ceiling(s / 60):0}分",
        };
        FontManager.Draw(left, x + track.Width - FontManager.Measure(left, 22).X, y + 32, 22, Gui.SubTextColor);
    }

    private void DrawVideoButtons(float x, float y, float width)
    {
        const float height = 66, gap = 14;
        float half = (width - gap) / 2, third = (width - gap * 2) / 3;
        switch (video!.State)
        {
            case ReplayVideo.Phase.Done:
                if (Gui.PrimaryButton(new(x, y, third, height), "動画を見る", 26)) OpenVideo(select: false);
                if (Gui.Button(new(x + third + gap, y, third, height), "フォルダを開く", 26)) OpenVideo(select: true);
                if (Gui.Button(new(x + (third + gap) * 2, y, third, height), "閉じる", 26)) { MenuSounds.Ka(); CloseVideo(); }
                return;
            case ReplayVideo.Phase.Failed:
                if (Gui.PrimaryButton(new(x + width / 4, y, width / 2, height), "閉じる", 26)) { MenuSounds.Ka(); CloseVideo(); }
                return;
        }
        if (videoStopping)
        {
            Rectangle go = new(x, y, half, height), stop = new(x + half + gap, y, half, height);
            bool keep = videoStopChoice ? Gui.Button(go, "続ける", 26) : Gui.PrimaryButton(go, "続ける", 26);
            bool quit = videoStopChoice ? Gui.PrimaryButton(stop, "やめる", 26) : Gui.Button(stop, "やめる", 26);
            if (keep || quit) AnswerStop(quit);
        }
        else if (Gui.Button(new(x + width / 4, y, width / 2, height), "やめる（Esc）", 26)) AskStop();
    }

    private static string VideoTime(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    private void OpenVideo(bool select)
    {
        MenuSounds.Don();
        if (video?.FilePath is not { } file) return;
        try
        {
            ProcessStartInfo start = select && OperatingSystem.IsWindows()
                ? new("explorer.exe") { Arguments = $"/select,\"{file}\"", UseShellExecute = true }   // その動画を選んだ状態で開く
                : new(select ? Path.GetDirectoryName(file)! : file) { UseShellExecute = true };
            using (Process.Start(start)) { }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Console.WriteLine($"[動画] 開けません：{ex.Message}");
            Say("動画を開けませんでした");
        }
    }
}
