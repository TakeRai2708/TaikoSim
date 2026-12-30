using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;
using TakeTaikoSimulator.Video;

namespace TakeTaikoSimulator.Overlays;

// ゲームを閉じるとき、動画を作っている途中だったら出す（12/31）。最後まで作ってから閉じるか、やめて閉じるか
internal static class VideoExitPrompt
{
    private static readonly Rectangle Panel = new(560, 330, 800, 420);

    /// <summary>作り終わるか、やめると決まるまで戻らない</summary>
    public static void Run()
    {
        if (!VideoQueue.Busy) return;
        bool waiting = false, stop = false, choice = false;   // choice：true なら「やめて閉じる」を選んでいる
        Gui.Reset();
        Gui.SetMouseInputEnabled(true);
        while (VideoQueue.Busy && !stop)
        {
            Platform.MobileHost.BeforeUpdate?.Invoke();   // 試験用
            float dt = AppWindow.GetFrameTime();
            KeyPresses.BeginFrame();
            VideoQueue.Update(dt, playing: false);
            if (!waiting)
            {
                int side = (InputManager.IsDrumPressed(DrumPart.RightKa) || KeyPresses.IsPressed(KeyboardKey.Right) ? 1 : 0)
                    - (InputManager.IsDrumPressed(DrumPart.LeftKa) || KeyPresses.IsPressed(KeyboardKey.Left) ? 1 : 0);
                if (side != 0) { choice = side > 0; MenuSounds.Ka(); }
                else if (InputManager.IsDonPressed() || KeyPresses.IsPressed(KeyboardKey.Enter)) { MenuSounds.Don(); if (choice) stop = true; else waiting = true; }
            }
            // もう一度×を押したら、やめて閉じる
            if (AppWindow.WindowShouldClose()) stop = true;

            Screen.BeginCanvas();
            Raylib.ClearBackground(Gui.BackgroundColor);
            UiTheme.FillBackground(new Rectangle(0, 0, Screen.Width, Screen.Height));
            Gui.BeginFrame();
            stop |= Draw(ref waiting, choice);
            Screen.EndCanvas();
            AppWindow.BeginDrawing();
            Raylib.ClearBackground(Color.Black);
            Screen.DrawToWindow();
            AppWindow.EndDrawing();
        }
    }

    // true：やめて閉じる
    private static bool Draw(ref bool waiting, bool choice)
    {
        UiTheme.FillPanel(Panel, 22);
        SmoothShapes.Border(Panel, 22, 1.5f, Gui.BorderColor);
        float x = Panel.X + 56, width = Panel.Width - 112;
        FontManager.Draw(waiting ? "できたら、自動で閉じます" : "動画を作っている途中です", x, Panel.Y + 40, 36, Gui.SakuraColor);

        VideoJob? job = VideoQueue.Current;
        int more = VideoQueue.WaitingCount;
        string title = (job?.Replay.Title ?? "") + (more > 0 ? $"　ほか{more}本" : "");
        while (title.Length > 1 && FontManager.Measure(title, 24).X > width) title = title[..^2] + "…";
        FontManager.Draw(title, x, Panel.Y + 98, 24, Gui.TextColor);
        float progress = Gui.Approach("videoExit", job?.Progress ?? 0f, 8f);
        Rectangle track = new(x, Panel.Y + 158, width - 100, 14);
        SmoothShapes.Rectangle(track, 7, Gui.TrackColor);
        if (progress > 0.002f) SmoothShapes.Rectangle(track with { Width = Math.Max(14, track.Width * progress) }, 7, Gui.AccentColor);
        string percent = $"{(int)((job?.Progress ?? 0) * 100)}%";
        FontManager.Draw(percent, x + width - FontManager.Measure(percent, 32).X, Panel.Y + 148, 32, Gui.TextColor);
        FontManager.Draw(job?.RemainingText ?? "", x, Panel.Y + 186, 22, Gui.SubTextColor);
        FontManager.Draw("やめると、途中まで作った動画は消えます。リプレイは残ります", x, Panel.Y + 226, 20, Gui.MutedTextColor);

        float y = Panel.Y + Panel.Height - 106, half = (width - 14) / 2;
        if (waiting) return Gui.Button(new(x + width / 4, y, width / 2, 66), "やめて閉じる", 26);
        Rectangle left = new(x, y, half, 66), right = new(x + half + 14, y, half, 66);
        if (choice ? Gui.Button(left, "作り終わってから閉じる", 26) : Gui.PrimaryButton(left, "作り終わってから閉じる", 26)) waiting = true;
        return choice ? Gui.PrimaryButton(right, "やめて閉じる", 26) : Gui.Button(right, "やめて閉じる", 26);
    }
}
