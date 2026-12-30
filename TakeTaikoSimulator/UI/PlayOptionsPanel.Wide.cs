using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.UI
{
    // 演奏オプションの、クリック用の横長の板（12/25 たけらい「クリックしたらクリック用の画面になるっていうのは？」「a-styleとかでつかえようにしたい」）
    //   ・マウスで「オプション」を押して開いたとき。縦の板を開いているときに、板の中をクリックしても切り替わる
    //   ・12項目を1画面に並べる。「しない・する」などは、選びたいものを直接押す
    //   ・絵は縦の板と同じ Option/ の5つ（板・帯・値の箱・矢印・1P の印）を並べ直すだけなので、どのスキンでもその絵で出る
    //   ・キーや太鼓でも同じように動く（使ったときだけ、選んでいる帯に枠を出す）
    public sealed partial class PlayOptionsPanel
    {
        private const float WideX = 350f, WideTop = 250f, WideWidth = 1220f, WideHeight = 580f;
        private const float WideRowX = 44f, WideRowTop = 106f, WideRowStepX = 572f, WideRowStepY = 72f, WideRowWidth = 560f, WideRowHeight = 60f;
        // 板の中の並び（左右・左右…の順）。数字は items の番号
        private static readonly int[] WideOrder = { 0, 8, 1, 2, 3, 4, 5, 6, 7, 10, 9, 11 };
        // 板の左上から
        private static readonly Rectangle WideMark = new(44, 32, 54, 54);
        private static readonly Rectangle WideResetButton = new(824, 38, 190, 40), WideCloseButton = new(1034, 38, 126, 40);
        // 帯の左上から
        private static readonly Rectangle WideLeftArrow = new(318, 12, 32, 36), WideValue = new(364, 10, 140, 40), WideRightArrow = new(518, 12, 32, 36);
        private const int WideMaxChoices = 3;   // 選ぶものがこれより多いときは、◀ 値 ▶

        // スマホ：板のまん中が、画面のまん中の少し上に来るように 1.5倍にする。押せる所は、帯の高さいっぱいに広げる
        private static bool Phone => Platform.MobileHost.Active;
        private const float PhoneScale = 1.5f;
        private static readonly Vector2 PhoneShift = new(960 - (WideX + WideWidth / 2) * PhoneScale, 510 - (WideTop + WideHeight / 2) * PhoneScale);

        private bool wide;             // クリック用の板か
        private bool wideKeys;         // キーか太鼓を使った（選んでいる帯に枠を出す）
        private Action<GameConfig>? undoReset;   // 「最初に戻す」の前の値（ほかの所を変えるまで、取り消せる）

        // 縦の板をクリックした：下から少し上がって、クリック用の板に変わる
        private void SwitchToWide(int row)
        {
            FinishEdit();
            inputScheduler.Reset();
            if (items[row].Kind != Kind.Disabled) cursor = row;
            wide = true;
            wideKeys = false;
            openTime = RiseSeconds - 0.05f;
            PlayOptionSound(don: false);
        }

        private static Rectangle WideRow(int place, Rectangle panel) => new(
            panel.X + WideRowX + place % 2 * WideRowStepX, panel.Y + WideRowTop + place / 2 * WideRowStepY, WideRowWidth, WideRowHeight);

        private void DrawWide(Rectangle panel, Vector2 mouse, bool input, bool pressed)
        {
            bool Over(Rectangle r) => input && Raylib.CheckCollisionPointRec(mouse, r);
            bool Click(Rectangle r) => pressed && Raylib.CheckCollisionPointRec(mouse, r);

            DrawPanelAndMark(panel, WideMark);
            Outlined("演奏オプション", panel.X + 114f, panel.Y + 59f, 34f, Color.White, Ink, centerX: false);

            Rectangle reset = Offset(WideResetButton, panel), close = Offset(WideCloseButton, panel);
            WideButton(reset, undoReset != null ? "元の値に戻す" : "初期値に戻す", chosen: false, Over(reset));
            WideButton(close, "閉じる", chosen: true, Over(close));

            // 入力中に、値の箱の外を押したら決定する。そのまま、押した所の操作もする
            if (pressed && editRow >= 0 && !Raylib.CheckCollisionPointRec(mouse, Offset(WideValue, WideRow(Array.IndexOf(WideOrder, editRow), panel))))
                FinishEdit();

            Rectangle Finger(Rectangle r, float y, float height) => Phone ? new(r.X - 3f, y, r.Width + 6f, height) : r;
            if (Click(Finger(close, panel.Y + 8f, 92f))) { Close(); return; }
            if (Click(Finger(reset, panel.Y + 8f, 92f))) ResetOptions();

            for (int place = 0; place < WideOrder.Length; place++)
            {
                int i = WideOrder[place];
                Item item = items[i];
                Rectangle row = WideRow(place, panel);
                float middle = row.Y + row.Height / 2f;
                bool disabled = item.Kind == Kind.Disabled;
                Color rowTint = disabled ? DisabledRowTint : new Color(255, 255, 255, 140);
                if (!MenuSkin.NPatch(Folder + "Option_Base.png", row, 20, rowTint)) SmoothShapes.Rounded(row, 0.3f, 8, rowTint);
                if (disabled)
                {
                    Color gray = DisabledInk, dark = Ink;
                    Outlined(item.Label, row.X + 16f, middle, LabelSize, gray, dark, centerX: false);
                    Outlined("準備中", row.X + 434f, middle, 22f, gray, dark, centerX: true);
                    continue;
                }
                if (wideKeys && i == cursor) SmoothShapes.Border(row, 10f, 4f, new Color(255, 120, 0, 255));
                Outlined(item.Label, row.X + 16f, middle, LabelSize, Color.White, Ink, centerX: false);

                string[]? choices = item.Kind == Kind.Toggle ? ToggleTexts
                    : item.Kind == Kind.Choice && item.Choices.Length <= WideMaxChoices ? item.Choices : null;
                if (choices != null)
                {
                    const float Gap = 6f;
                    float width = choices.Length > 2 ? 112f : 118f, x = row.X + 550f - choices.Length * width - (choices.Length - 1) * Gap;
                    int now = item.Kind == Kind.Toggle ? (item.GetBool() ? 1 : 0) : item.GetInt();
                    for (int k = 0; k < choices.Length; k++)
                    {
                        Rectangle box = new(x + k * (width + Gap), row.Y + 10f, width, 40f);
                        WideButton(box, choices[k], k == now, Over(box));
                        if (!Click(Finger(box, row.Y - 5f, row.Height + 10f))) continue;
                        cursor = i;
                        Choose(i, k);
                    }
                    continue;
                }

                Rectangle left = Offset(WideLeftArrow, row), right = Offset(WideRightArrow, row), value = Offset(WideValue, row);
                bool editing = editRow == i;
                DrawArrow(left, flip: false);
                DrawArrow(right, flip: true);
                string text = editing ? editInput.Text : ValueText(item);
                if (editing) DrawEditing(value, text);
                else WideButton(value, text, chosen: false, Over(value));

                // 矢印は、絵より少し広い所を押せる
                if (Click(new(left.X - 8, row.Y, left.Width + 18, row.Height))) { cursor = i; Change(i, -1); }
                else if (Click(new(right.X - 10, row.Y, right.Width + 18, row.Height))) { cursor = i; Change(i, +1); }
                else if (Click(Finger(value, row.Y - 5f, row.Height + 10f)))
                {
                    cursor = i;
                    if (editing) MoveCaret(value, text, mouse.X);
                    else if (Phone || NoTyping(item.Kind)) Change(i, +1);   // スマホは、数字を打たずに1つずつ変える
                    else BeginEdit(i, selectAll: true);
                }
            }
        }

        private static readonly string[] ToggleTexts = { "しない", "する" };

        // 値の箱の絵を使ったボタン。選んでいるものは黄色
        private static void WideButton(Rectangle area, string text, bool chosen, bool over)
        {
            Color tint = chosen ? SelectedRowTint : over ? new Color(205, 235, 255, 255) : Color.White;
            if (!MenuSkin.NPatch(Folder + "Option_Value_Base.png", area, 20, tint)) SmoothShapes.Rounded(area, 1f, 12, tint);
            float size = Math.Min(24f, 24f * (area.Width - 18f) / Math.Max(1f, MeasureSkin(text, 24f).X));   // 長い音色の名前もはみ出さない
            Outlined(text, area.X + area.Width / 2f, area.Y + area.Height / 2f, size, Color.White, Ink, centerX: true);
        }

        // 「しない・する」などを、直接選ぶ
        private void Choose(int row, int choice)
        {
            Item item = items[row];
            if (item.Kind == Kind.Toggle)
            {
                if (item.GetBool() != (choice == 1)) Change(row, +1);
                return;
            }
            if (item.GetInt() == choice) return;
            item.SetInt(choice);
            undoReset = null;
            SaveOptions();
            PlayOptionSound(don: false);
        }

        // 全部の項目を最初の値に戻す。もう一度押すと、押す前の値に戻る
        private void ResetOptions()
        {
            Action<GameConfig>? undo = undoReset;
            undoReset = undo == null ? CopyOptions(Cfg) : null;
            (undo ?? CopyOptions(new GameConfig()))(Cfg);
            autoNoticeAge = -1f;
            SaveOptions();
            PlayOptionSound(don: true);
        }

        // この板の項目の値だけを写す
        private static Action<GameConfig> CopyOptions(GameConfig from)
        {
            var (speed, doron, swap, random, voice, sound, auto) = (from.HiSpeed, from.Doron, from.Abekobe, from.Random, from.ComboVoice, from.HitSound, from.AutoPlay);
            var (playSpeed, board, roll, same) = (from.PlaySpeed, from.ShowScoreboard, from.AutoRollPerSecond, from.AutoFixedPattern);
            return to =>
            {
                (to.HiSpeed, to.Doron, to.Abekobe, to.Random, to.ComboVoice, to.HitSound, to.AutoPlay) = (speed, doron, swap, random, voice, sound, auto);
                (to.PlaySpeed, to.ShowScoreboard, to.AutoRollPerSecond, to.AutoFixedPattern) = (playSpeed, board, roll, same);
            };
        }
    }
}
