using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// 特訓のメニュー（M キー）。縦書きの札を右から左へ並べる。色は UI のテーマ
public partial class PlayScene
{
    private enum TrainingItem { Close, Options, Flow, Branch, Section, Last, First, Jump, Unjump }
    private static readonly int TrainingItemCount = Enum.GetValues<TrainingItem>().Length;
    private bool trainingMenuOpen;
    private int trainingMenuCursor;

    private static readonly Rectangle TrainingMenuPanel = new(220, 120, 1480, 840);
    private static Rectangle TrainingMenuArea(int index) => new(TrainingMenuPanel.X + TrainingMenuPanel.Width - 44 - 136 - index * 157, 168, 136, 660);

    private void OpenTrainingMenu()
    {
        if (!trainingPaused) PauseTraining();
        trainingMenuOpen = true;
        trainingMenuCursor = 0;
        MenuSounds.Don();
        ClearTrainingInput();
    }

    private void UpdateTrainingMenu()
    {
        int move = (TrainingPressed(KeyboardKey.Left) ? 1 : 0) - (TrainingPressed(KeyboardKey.Right) ? 1 : 0);   // 右から左へ並ぶ
        if (move != 0)
        {
            trainingMenuCursor = (trainingMenuCursor + move + TrainingItemCount) % TrainingItemCount;
            MenuSounds.Ka();
        }
        bool decide = KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter)
            || InputManager.IsSystemPressed(SystemAction.TrainingPause);
        for (int i = 0; i < TrainingItemCount; i++)
            if (Gui.Clicked(TrainingMenuArea(i))) { trainingMenuCursor = i; decide = true; }
        if (InputManager.IsSystemPressed(SystemAction.TrainingMenu)) { trainingMenuOpen = false; MenuSounds.Ka(); return; }
        if (TrainingClearKey) ChooseTrainingItem(TrainingItem.Unjump);
        else if (decide) ChooseTrainingItem((TrainingItem)trainingMenuCursor);
    }

    private static bool TrainingPressed(KeyboardKey key) => KeyPresses.IsPressed(key) || AppWindow.IsKeyPressedRepeat(key);

    private void ChooseTrainingItem(TrainingItem item)
    {
        if (item != TrainingItem.Branch) MenuSounds.Don();
        switch (item)
        {
            case TrainingItem.Branch: CycleTrainingBranch(); return;          // メニューは開いたまま
            case TrainingItem.Unjump:
                if (trainingSection.Start != null) trainingMenuOpen = false;   // 外れたのが、後ろの画面で見えるように
                ClearTrainingSection();
                return;
            case TrainingItem.Section:
                if (trainingSection.Toggle()) return;
                trainingMenuOpen = false;
                OpenTrainingFlow(pick: true);   // まだ区間が無いので、先に決めてもらう
                return;
        }
        trainingMenuOpen = false;
        switch (item)
        {
            case TrainingItem.Options: trainingOptions.Open(); break;
            case TrainingItem.Flow: OpenTrainingFlow(pick: false); break;
            case TrainingItem.Jump: OpenTrainingFlow(pick: true); break;
            case TrainingItem.First: MoveTraining(0); break;
            case TrainingItem.Last: MoveTraining(int.MaxValue); break;
        }
    }

    private string TrainingItemText(TrainingItem item) => item switch
    {
        TrainingItem.Close => "とじる",
        TrainingItem.Options => "演奏オプションを設定",
        TrainingItem.Flow => "譜面の流れを見る",
        TrainingItem.Branch => $"譜面分岐：{(course?.HasBranch == true ? TrainingBranchName(trainingBranch) : "なし")}",
        TrainingItem.Section => $"区間演奏：{(trainingSection.Enabled ? "オン" : "オフ")}",
        TrainingItem.Last => "譜面の最後に進む",
        TrainingItem.First => "譜面の最初に戻る",
        TrainingItem.Jump => "ジャンプポイントの設定",
        _ => "ジャンプポイントを解除",
    };

    private string TrainingItemHelp(TrainingItem item) => item switch
    {
        TrainingItem.Close => "メニューを閉じます",
        TrainingItem.Options => "はやさ・ドロン・ランダム・音色などを変更します（通常の演奏の設定にも反映されます）",
        TrainingItem.Flow => "譜面を1行4小節で一覧表示します",
        TrainingItem.Branch => course?.HasBranch == true ? "決定を押すと、自動 → 普通 → 玄人 → 達人 の順に切り替わります" : "この譜面には分岐がありません",
        TrainingItem.Section => trainingSection.Ready
            ? $"ジャンプポイント（{trainingSection.Start + 1}〜{trainingSection.End + 1} 小節）の区間だけを演奏します"
            : "先にジャンプポイントの設定が必要です（決定を押すと設定画面へ）",
        TrainingItem.Last => "最後の小節へ移動します",
        TrainingItem.First => "最初の小節へ移動します",
        TrainingItem.Jump => "開始と終了の小節を選択します。選択すると、区間演奏がオンになります",
        _ => trainingSection.Ready ? $"ジャンプポイント（{trainingSection.Start + 1}〜{trainingSection.End + 1} 小節）を外して、曲全体の練習に戻します" : "ジャンプポイントは設定されていません",
    };

    private void DrawTrainingMenu()
    {
        if (!trainingMenuOpen) return;
        Raylib.DrawRectangle(0, 0, 1920, 1080, new Color(0, 0, 0, 150));
        SmoothShapes.Rectangle(TrainingMenuPanel, 24, Gui.PanelColor);
        SmoothShapes.Border(TrainingMenuPanel, 24, 4, Gui.SakuraColor);
        for (int i = 0; i < TrainingItemCount; i++)
        {
            Rectangle area = TrainingMenuArea(i);
            bool selected = i == trainingMenuCursor;
            SmoothShapes.Rectangle(area, 14, selected ? Gui.AccentColor : Gui.IsMouseOver(area) ? Gui.BoxHoverColor : Gui.BoxColor);
            SmoothShapes.Border(area, 14, selected ? 5 : 2, selected ? Gui.SakuraColor : Gui.BorderColor);
            DrawVertical(TrainingItemText((TrainingItem)i), area.X + area.Width / 2, area.Y + 30, 44, area.Height - 60,
                selected ? Gui.OnAccentColor : i == (int)TrainingItem.Unjump && trainingSection.Start == null ? Gui.MutedTextColor : Gui.TextColor);
        }
        Gui.DrawCentered(TrainingItemHelp((TrainingItem)trainingMenuCursor), new Rectangle(TrainingMenuPanel.X, 846, TrainingMenuPanel.Width, 54), 32, Gui.TextColor);
        Gui.DrawCentered(Platform.MobileHost.Active ? "タップ：決定　戻る：閉じる" : "← →：選択　Enter：決定　Esc：閉じる", new Rectangle(TrainingMenuPanel.X, 902, TrainingMenuPanel.Width, 40), 24, Gui.SubTextColor);
    }

    // 縦書き。1文字ずつ下に並べる（「：」は横に向け、小さい字は右上に寄せる）。長いときは縮める
    //   em は漢字1文字の見た目の大きさ。フォントの「大きさ」は行の高さで、字はその7割くらいしかないので、
    //   行の高さで並べると隙間が空く（12/31 たけらい「文字の隙間が空きすぎてみずらい」）
    private static void DrawVertical(string text, float centerX, float top, float em, float maxHeight, Color color)
    {
        em = Math.Min(em, maxHeight / (text.Length * 1.1f));
        float step = em * 1.1f, size = em * 100f / FontManager.Measure("設", 100f).X;
        for (int i = 0; i < text.Length; i++)
        {
            float middle = top + (i + .5f) * step;
            if (text[i] == '：')
            {
                SmoothShapes.Circle(new Vector2(centerX - em * .2f, middle), em * .08f, color);
                SmoothShapes.Circle(new Vector2(centerX + em * .2f, middle), em * .08f, color);
                continue;
            }
            string letter = text[i].ToString();
            float shift = "ャュョッァィゥェォゃゅょっ".Contains(text[i]) ? em * .12f : 0;
            FontManager.Draw(letter, centerX - FontManager.Measure(letter, size).X / 2 + shift, middle - size / 2 - shift, size, color);
        }
    }
}
