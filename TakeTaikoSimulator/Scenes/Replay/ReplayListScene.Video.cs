using System.Diagnostics;
using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Platform;
using TakeTaikoSimulator.UI;
using TakeTaikoSimulator.Video;

namespace TakeTaikoSimulator.Scenes;

// リプレイの一覧：「動画にする」と、進み具合のポップアップ（12/31）
//   作るのは裏の TakeTaiko（Video/VideoQueue.cs）。ポップアップを閉じても、ほかの画面へ行っても、作り続ける
//   スマホは、このアプリの中で作る。作っている間はポップアップを出したまま（閉じるとやめる）。できたら「写真」に入る
public sealed partial class ReplayListScene
{
    private VideoJob? video;         // ポップアップに出しているもの
    private bool videoStopping;      // 「やめますか？」を出している
    private bool videoStopChoice;    // true：やめる
    private float videoShown;        // ポップアップの出始め

    private static Rectangle VideoPanel => Phone ? new(380, 34, 1160, 1012) : new(500, 150, 920, 780);
    private static Rectangle VideoPicture => Phone ? new(470, 172, 1020, 574) : new(560, 262, 800, 450);
    private static float VideoText(float size) => Phone ? MathF.Round(size * 1.4f) : size;   // スマホは字を大きく
    private bool VideoWorking => video is { Finished: false };

    // スマホ：作っている間は、設定を開けない（スキンや音が変わると、動画の途中から変わってしまう）
    public override bool CanOpenSettings => !(Phone && VideoOpen) && base.CanOpenSettings;
    public override void Exit() { if (Phone) CloseVideo(); }

    // 端の進み具合は、右上の絞り込みに重ならないように、その左に出す
    public override Vector2? VideoBadgePlace => new(1290, 27);
    public override bool VideoBadgeHidden => VideoOpen;   // ポップアップに、同じことが出ている
    public override void VideoBadgePressed() { if (!VideoOpen && !confirming && !leaving && (VideoQueue.Current ?? VideoQueue.LastFinished) is { } job) { MenuSounds.Don(); ShowVideo(job); } }

    // 選んでいるリプレイの動画：まだなら設定を出す。頼んであれば、ポップアップを出す
    private void MakeVideo()
    {
        if (!VideoQueue.Available || VideoOpen || Current is not { } entry) return;
        if (VideoQueue.Find(entry.Data) is { State: not VideoJobState.Failed } made && (made.State != VideoJobState.Done || Phone || File.Exists(made.FilePath)))
        {
            MenuSounds.Don();
            ShowVideo(made);
            return;
        }
        if (OpenSelected() is not { } opened) return;
        MenuSounds.Don();
        OpenSetup(opened.Replay, opened.Song);   // まず設定（ReplayListScene.VideoSetup.cs）
    }

    // 「動画にする」のボタンの文字
    private string VideoButtonText(ReplayData replay) => VideoQueue.Find(replay) switch
    {
        { State: VideoJobState.Waiting } => "順番待ち",
        { State: VideoJobState.Preparing or VideoJobState.Finishing } => "作成中",
        { State: VideoJobState.Rendering } job => $"作成中 {(int)(job.Progress * 100)}%",
        { State: VideoJobState.Done } => "動画を見る",
        _ => "動画にする",
    };

    private void ShowVideo(VideoJob job)
    {
        video = job;
        videoStopping = false;
        videoShown = 0f;
    }

    // ポップアップが出ている間は true（一覧は操作させない）
    private bool UpdateVideo(float dt, bool decide, int side)
    {
        if (video == null) return false;
        videoShown = Math.Min(1f, videoShown + dt / 0.18f);
        if (video.Finished) videoStopping = false;
        if (videoStopping)
        {
            if (side != 0) { videoStopChoice = side > 0; MenuSounds.Ka(); }
            else if (decide) AnswerStop(videoStopChoice);
        }
        else if (decide && video.State == VideoJobState.Done) OpenVideo(select: false);   // いちばん左のボタンと同じ
        else if (decide && Phone && VideoWorking) AskStop();
        else if (decide) { MenuSounds.Don(); CloseVideo(); }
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
        if (!stop || video == null) { MenuSounds.Ka(); return; }
        MenuSounds.Don();
        VideoQueue.Cancel(video);
        CloseVideo();
        Say("動画の作成をやめました");
    }

    private void CloseVideo()
    {
        video = null;
        if (Phone) VideoQueue.CloseInside();
    }

    // Esc：「やめますか？」なら続ける。そうでなければ、ポップアップを閉じる（作るのは続く。スマホは、やめるか聞く）
    private bool VideoBack()
    {
        if (video == null) return false;
        if (videoStopping) AnswerStop(false);
        else if (Phone && VideoWorking) AskStop();
        else { MenuSounds.Ka(); CloseVideo(); }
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

        VideoJobState state = video.State;
        ReplayData replay = video.Replay;
        string title = state switch
        {
            VideoJobState.Waiting => "順番を待っています",
            VideoJobState.Preparing => "動画を準備しています",
            VideoJobState.Finishing => "動画を仕上げています",
            VideoJobState.Done => "動画ができました",
            VideoJobState.Failed => "動画を作れませんでした",
            _ => "動画を作っています",
        };
        float x = VideoPicture.X, width = VideoPicture.Width;
        FontManager.Draw(title, x, VideoPanel.Y + 28, Phone ? 46 : 36, state == VideoJobState.Failed ? Gui.TextColor : Gui.SakuraColor);
        FontManager.Draw(Fit($"{replay.Title}　{Chart.GetCourseName(replay.Course)}　{replay.Score}　{DateText(replay.PlayedAt)}", width, VideoText(22)), x, VideoPanel.Y + (Phone ? 88 : 74), VideoText(22), Gui.SubTextColor);

        DrawVideoPicture();
        DrawVideoProgress(x, VideoPicture.Y + VideoPicture.Height + 22, width);
        DrawVideoButtons(x, VideoPanel.Y + VideoPanel.Height - (Phone ? 128 : 98), width);
        Rlgl.PopMatrix();
        Gui.ResetClip();
    }

    // 今作っている所の絵
    private void DrawVideoPicture()
    {
        Raylib.DrawRectangleRec(VideoPicture, Color.Black);
        if (VideoQueue.Preview(video!) is { } picture && Phone)
        {
            // 動画に入れる絵そのもの。上下が逆で、透明度も 1 とは限らないので、色だけを写す（Screen.DrawToWindow と同じ）
            Rlgl.SetBlendFactorsSeparate(Rlgl.ONE, 0, 0, Rlgl.ONE, Rlgl.FUNC_ADD, Rlgl.FUNC_ADD);
            Raylib.BeginBlendMode(BlendMode.CustomSeparate);
            Raylib.DrawTexturePro(picture, new(0, 0, picture.Width, -picture.Height), VideoPicture, Vector2.Zero, 0f, Color.White);
            Raylib.EndBlendMode();
        }
        else if (VideoQueue.Preview(video!) is { } small) Raylib.DrawTexturePro(small, new(0, 0, small.Width, small.Height), VideoPicture, Vector2.Zero, 0f, Color.White);
        else Gui.DrawCentered(video!.State switch
        {
            VideoJobState.Waiting => "前の動画ができたら、作り始めます",
            VideoJobState.Done or VideoJobState.Failed => "",
            _ => "準備しています",
        }, VideoPicture, VideoText(26), Gui.MutedTextColor);
        SmoothShapes.Border(new(VideoPicture.X - 1, VideoPicture.Y - 1, VideoPicture.Width + 2, VideoPicture.Height + 2), 2, 1.5f, Gui.BorderColor);

        if (!videoStopping) return;
        Raylib.DrawRectangleRec(VideoPicture, new Color(0, 0, 0, 200));
        Gui.DrawCentered("動画の作成をやめますか？", new(VideoPicture.X, VideoPicture.Y + 170, VideoPicture.Width, 44), VideoText(34), Color.White);
        Gui.DrawCentered("途中まで作った動画は消えます。リプレイは残ります", new(VideoPicture.X, VideoPicture.Y + (Phone ? 250 : 226), VideoPicture.Width, 34), VideoText(22), new Color(210, 210, 210, 255));
    }

    private void DrawVideoProgress(float x, float y, float width)
    {
        switch (video!.State)
        {
            case VideoJobState.Failed:
                FontManager.Draw(Fit(video.Error, width, VideoText(24)), x, y + 8, VideoText(24), Gui.TextColor);
                return;
            case VideoJobState.Done:
                FontManager.Draw(Fit(video.FileName, width, VideoText(24)), x, y, VideoText(24), Gui.TextColor);
                FontManager.Draw(Fit($"{VideoTime(video.VideoSeconds)}　{video.FileBytes / 1048576.0:0} MB　{VideoQueue.SavedText(video)}", width, VideoText(20)), x, y + VideoText(34), VideoText(20), Gui.SubTextColor);
                return;
        }
        float progress = Gui.Approach("video:progress", video.Progress, 10f);
        Rectangle track = new(x, y + (Phone ? 14 : 4), width - VideoText(100), Phone ? 20 : 14);
        SmoothShapes.Rectangle(track, track.Height / 2, Gui.TrackColor);
        if (progress > 0.002f)
        {
            Rectangle fill = track with { Width = Math.Max(track.Height, track.Width * progress) };
            SmoothShapes.Rectangle(fill, track.Height / 2, Gui.AccentColor);
        }
        string percent = $"{(int)(video.Progress * 100)}%";
        FontManager.Draw(percent, x + width - FontManager.Measure(percent, VideoText(32)).X, y - 6, VideoText(32), Gui.TextColor);
        if (video.ExpectedSeconds > 0) FontManager.Draw($"{VideoTime(video.VideoSeconds)} / {VideoTime(video.ExpectedSeconds)}{(Phone ? "　できるまで、このまま開いておいてください" : "")}", x, y + (Phone ? 50 : 32), Phone ? 28 : 22, Gui.SubTextColor);
        string left = video.RemainingText;
        FontManager.Draw(left, x + (Phone ? width : track.Width) - FontManager.Measure(left, Phone ? 28 : 22).X, y + (Phone ? 50 : 32), Phone ? 28 : 22, Gui.SubTextColor);
    }

    private void DrawVideoButtons(float x, float y, float width)
    {
        const float gap = 14;
        float height = Phone ? 100 : 66, text = VideoText(26);
        float half = (width - gap) / 2, quarter = (width - gap * 3) / 4;
        switch (video!.State)
        {
            case VideoJobState.Done:
                if (Gui.PrimaryButton(new(x, y, quarter, height), "動画を見る", text)) OpenVideo(select: false);
                if (Gui.Button(new(x + quarter + gap, y, quarter, height), Phone ? "共有" : "フォルダを開く", text)) OpenVideo(select: true);
                if (Gui.Button(new(x + (quarter + gap) * 2, y, quarter, height), "作り直す", text)) { RemakeVideo(); return; }
                if (Gui.Button(new(x + (quarter + gap) * 3, y, quarter, height), "閉じる", text)) { MenuSounds.Ka(); CloseVideo(); }
                return;
            case VideoJobState.Failed:
                if (Gui.Button(new(x + half + gap, y, half, height), "設定を変えて作り直す", text)) { RemakeVideo(); return; }
                if (Gui.PrimaryButton(new(x, y, half, height), "閉じる", text)) { MenuSounds.Ka(); CloseVideo(); }
                return;
        }
        if (videoStopping)
        {
            Rectangle go = new(x, y, half, height), stop = new(x + half + gap, y, half, height);
            bool keep = videoStopChoice ? Gui.Button(go, "続ける", text) : Gui.PrimaryButton(go, "続ける", text);
            bool quit = videoStopChoice ? Gui.PrimaryButton(stop, "やめる", text) : Gui.Button(stop, "やめる", text);
            if (keep || quit) AnswerStop(quit);
        }
        else
        {
            if (Phone) { if (Gui.Button(new(x + width / 4, y, width / 2, height), "やめる", text)) AskStop(); return; }
            if (Gui.PrimaryButton(new(x, y, half, height), "裏で続ける", text)) { MenuSounds.Ka(); CloseVideo(); }
            if (Gui.Button(new(x + half + gap, y, half, height), "やめる", text)) AskStop();
        }
    }

    private static string VideoTime(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    // ビデオの TakeTaiko フォルダを開く。まだ1本も作っていなくても、フォルダを作って開く
    private void OpenVideoFolder()
    {
        MenuSounds.Don();
        try
        {
            Directory.CreateDirectory(ReplayVideo.Folder);
            using (Process.Start(new ProcessStartInfo(ReplayVideo.Folder) { UseShellExecute = true })) { }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[動画] フォルダを開けません：{ex.Message}");
            Say("動画フォルダを開けませんでした");
        }
    }

    private void OpenVideo(bool select)
    {
        MenuSounds.Don();
        if (video?.FilePath is not { } file) return;
        if (MobileHost.OpenVideo is { } open) { open(file, select); return; }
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
