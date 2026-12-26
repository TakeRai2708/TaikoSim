using Raylib_cs;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// 特訓のスマホ用の操作（12/25 たけらいが見本を見て OK）。止めている間だけ、画面の下に大きいボタンを出す
//   止める・つづける・もどるは、横の黒い所（mobile/Game/TouchDrum.cs）。演奏中は、ここに下の太鼓が出る
public partial class PlayScene
{
    private enum TouchButton { None, PreviousSection, PreviousBar, NextBar, NextSection, Slower, Faster, Auto, Branch, Menu }

    // 横のボタン用：板やメニューが出ているか
    internal bool TrainingPanelOpen => trainingOptions.IsOpen || trainingFlowOpen || trainingMenuOpen;

    // 案内の文に書く、始めるボタンの名前
    private static string TrainingStartName => Platform.MobileHost.Active ? "「つづける」" : TrainingKey(SystemAction.TrainingPause);

    private static Rectangle TouchArea(TouchButton button) => button switch
    {
        <= TouchButton.NextSection => new(524 + ((int)button - 1) * 347, 642, 327, 126),
        TouchButton.Slower => new(1204, 788, 240, 126),
        TouchButton.Faster => new(1652, 788, 240, 126),
        _ => new(524 + ((int)button - (int)TouchButton.Auto) * 463, 934, 442, 122),
    };

    private TouchButton TrainingTouched()
    {
        if (!Platform.MobileHost.Active || !trainingPaused) return TouchButton.None;
        for (TouchButton b = TouchButton.PreviousSection; b <= TouchButton.Menu; b++)
            if (TouchUsable(b) && Gui.Clicked(TouchArea(b))) return b;
        return TouchButton.None;
    }

    private bool TouchUsable(TouchButton button) => button switch
    {
        TouchButton.Branch => course?.HasBranch == true,
        TouchButton.Slower => trainingTimeline!.SpeedTenths > 5,
        TouchButton.Faster => trainingTimeline!.SpeedTenths < 10,
        _ => true,
    };

    private void DrawTrainingTouch()
    {
        if (!trainingPaused) return;
        Rectangle speed = new(524, 788, 1368, 126);
        SmoothShapes.Rectangle(speed, 24, Gui.PanelColor);
        // 左は「曲のはやさ」。知らせることがあるときは、下に小さく出す
        string note = audioMessage.Length > 0 ? audioMessage : trainingNotice.Length > 0 ? trainingNotice
            : trainingSection.Ready ? $"区間演奏 {(trainingSection.Enabled ? "オン" : "オフ")}（{trainingSection.Start + 1}〜{trainingSection.End + 1}）" : "";
        TrainingText("曲のはやさ", speed.X + 36, speed.Y + (note.Length > 0 ? 22 : 42), 36, Gui.TextColor);
        if (note.Length > 0) TrainingText(note, speed.X + 36, speed.Y + 74, 26, audioMessage.Length > 0 ? Color.Orange : Gui.SakuraColor, 620);
        Gui.DrawCentered($"×{PlaybackRate:0.0}", new Rectangle(1444, speed.Y, 208, speed.Height), 46, Gui.TextColor);

        Touch(TouchButton.PreviousSection, "1区間もどる"); Touch(TouchButton.PreviousBar, "1小節もどる");
        Touch(TouchButton.NextBar, "1小節すすむ"); Touch(TouchButton.NextSection, "1区間すすむ");
        Touch(TouchButton.Slower, "おそく"); Touch(TouchButton.Faster, "はやく");
        Touch(TouchButton.Auto, $"オート：{(autoPlay ? "オン" : "オフ")}", autoPlay);
        Touch(TouchButton.Branch, $"分岐：{(course!.HasBranch ? TrainingBranchName(trainingBranch) : "なし")}");
        Touch(TouchButton.Menu, "メニュー");

        void Touch(TouchButton button, string text, bool on = false)
        {
            Rectangle area = TouchArea(button);
            bool usable = TouchUsable(button);
            SmoothShapes.Rectangle(area, 24, on ? Gui.AccentColor : Gui.BoxColor);
            SmoothShapes.Border(area, 24, 2, Gui.BorderColor);
            Gui.DrawCentered(text, area, 34, on ? Gui.OnAccentColor : usable ? Gui.TextColor : Gui.MutedTextColor);
        }
    }
}
