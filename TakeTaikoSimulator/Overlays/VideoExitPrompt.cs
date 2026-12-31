using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.UI;
using TakeTaikoSimulator.Video;

namespace TakeTaikoSimulator.Overlays;

// ゲームを閉じるとき、動画を作っている途中だったら出す（12/31）
//   最後まで作ってから閉じる・やめて閉じる・閉じない（12/31 たけらい「うん」：まちがえて×を押したときに、ゲームへ戻れるように）
internal static class VideoExitPrompt
{
    private static readonly Rectangle Panel = new(470, 330, 980, 420);
    private enum Choice { Wait, Stop, Stay }

    /// <summary>閉じてよければ true、ゲームに戻るなら false。決まるまで戻らない</summary>
    /// <param name="canStay">「閉じない」を選べるか（画面を片付けたあとや、止められない演奏中は選べない）</param>
    public static bool Run(bool canStay)
    {
        if (!VideoQueue.Busy) return true;
        Choice cursor = Choice.Wait;
        Choice? answer = null;
        int last = canStay ? (int)Choice.Stay : (int)Choice.Stop;
        Gui.Reset();
        Gui.SetMouseInputEnabled(true);
        while (VideoQueue.Busy)
        {
            Platform.MobileHost.BeforeUpdate?.Invoke();   // 試験用
            float dt = AppWindow.GetFrameTime();
            KeyPresses.BeginFrame();
            VideoQueue.Update(dt, playing: false);
            if (canStay)
            {
                // 戻ってきたときに、オンラインの部屋から切れていないように
                Online.EosLogin.Tick();
                SceneManager.Current?.UpdateBehindSettings();
            }
            bool waiting = answer == Choice.Wait;
            // 「作り終わってから閉じる」を選んだあとは、残りの2つから選ぶ
            int first = waiting ? (int)Choice.Stop : 0;
            if ((int)cursor < first) cursor = canStay ? Choice.Stay : Choice.Stop;
            int side = (InputManager.IsDrumPressed(DrumPart.RightKa) || KeyPresses.IsPressed(KeyboardKey.Right) ? 1 : 0)
                - (InputManager.IsDrumPressed(DrumPart.LeftKa) || KeyPresses.IsPressed(KeyboardKey.Left) ? 1 : 0);
            if (side != 0 && Math.Clamp((int)cursor + side, first, last) is var next && next != (int)cursor) { cursor = (Choice)next; MenuSounds.Ka(); }
            else if (InputManager.IsDonPressed() || KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter)) { MenuSounds.Don(); answer = cursor; }
            else if (canStay && KeyPresses.IsPressed(KeyboardKey.Escape)) { MenuSounds.Ka(); answer = Choice.Stay; }
            // もう一度×を押したら、やめて閉じる
            if (AppWindow.WindowShouldClose()) answer = Choice.Stop;

            Screen.BeginCanvas();
            Raylib.ClearBackground(Gui.BackgroundColor);
            UiTheme.FillBackground(new Rectangle(0, 0, Screen.Width, Screen.Height));
            Gui.BeginFrame();
            answer = Draw(answer == Choice.Wait, cursor, canStay) ?? answer;
            Screen.EndCanvas();
            AppWindow.BeginDrawing();
            Raylib.ClearBackground(Color.Black);
            Screen.DrawToWindow();
            AppWindow.EndDrawing();

            if (answer == Choice.Stop) { VideoQueue.CancelAll(); return true; }
            if (answer == Choice.Stay)
            {
                Gui.Reset();
                InputManager.ResetEscape();
                KeyPresses.BeginFrame();   // 決めたキーを、戻った画面の操作に使わない
                return false;
            }
        }
        return true;
    }

    // 押されたボタン（無ければ null）
    private static Choice? Draw(bool waiting, Choice cursor, bool canStay)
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

        const float gap = 14f;
        float y = Panel.Y + Panel.Height - 106, left = x;
        Choice? pressed = null;
        void Button(Choice choice, string text, float w)
        {
            Rectangle area = new(left, y, w, 66);
            left += w + gap;
            if (choice == cursor ? Gui.PrimaryButton(area, text, 26) : Gui.Button(area, text, 26)) pressed = choice;
        }
        int rest = canStay ? 2 : 1;
        float wide = waiting ? 0f : 380f, each = (width - (waiting ? 0f : wide + gap) - gap * (rest - 1)) / rest;
        if (!waiting) Button(Choice.Wait, "作り終わってから閉じる", wide);
        Button(Choice.Stop, "やめて閉じる", each);
        if (canStay) Button(Choice.Stay, "閉じない", each);
        return pressed;
    }
}
