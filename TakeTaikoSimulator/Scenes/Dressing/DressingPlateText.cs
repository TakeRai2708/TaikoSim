using System.Numerics;
using Raylib_cs;
using Layout = TakeTaikoSimulator.UI.LayoutAdjustments.Dressing;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// 着せ替えの「ネームプレート」のタブ：選んでいる名札の、称号の字の大きさと場所を変える（12/28 たけらい「作り始めて」）
//   スライダーのほかに、見本の名札の称号を、マウスでつかんでも動かせる。変えた値は「適用」で保存（Configs/PlateTextStore.cs）
public sealed partial class DressingScene
{
    private Vector2 grabMouse;
    private PlateText? grabbed;   // つかんだときの値（null = つかんでいない）

    private bool CanEditPlateText => category == 2 && !SkinManager.SystemSkin && SkinManager.GetTexture(NamePlate.Root + "NamePlate_Base.png") != null;
    // スライダーを←→で動かしている間は、←→で種類を変えない
    private bool EditingPlateText => CanEditPlateText && Gui.IsSliderFocused;

    // 見本の名札の左上と倍率。字を合わせるタブでは、見やすいように大きくする（真ん中はどんちゃんと同じ）
    private (Vector2 At, float Scale) PreviewPlatePlace => CanEditPlateText
        ? (new(Layout.CharacterCenterX - 169 * Layout.PlateTextScale, Layout.PlatePosition.Y), Layout.PlateTextScale) : (Layout.PlatePosition, 1);

    // 称号が空のときは、見本の字を入れて見せる
    private NamePlateConfig PreviewPlate()
    {
        if (!CanEditPlateText || Current.Plate.Title.Length > 0) return Current.Plate;
        var sample = PlayerDataStore.Copy(Current.Plate);
        sample.Title = "称号の見本";
        return sample;
    }

    private void DrawPlateText(bool active)
    {
        if (!CanEditPlateText) { grabbed = null; return; }
        string id = NamePlate.ResolveId(Current.Plate.NamePlateId, side), skin = SkinManager.CurrentName;
        PlateText now = NamePlate.TitleText(id), next = now;

        Rectangle panel = Layout.PlateTextPanel;
        UiTheme.FillPanel(panel, 18);
        SmoothShapes.Border(panel, 18, 1.5f, Gui.BorderColor);
        FontManager.Draw($"称号の文字（{id}）", panel.X + 24, panel.Y + 22, 28, Gui.TextColor);

        int Row(int row, string name, float value, int min, int max)
        {
            float y = panel.Y + 74 + row * 84;
            FontManager.Draw(name, panel.X + 24, y, 22, Gui.SubTextColor);
            int old = (int)MathF.Round(value);
            return Gui.Slider("plate-text:" + row, new(panel.X + 30, y + 32, 250, 34), new(panel.X + 304, y + 27, 72, 42), old, min, max, row: new(panel.X + 8, y - 6, panel.Width - 16, 80));
        }
        // 触った項目だけを変える（自動の半端な値を、触っていないのに丸めて「変えた」ことにしない）
        float Pick(int value, float before) => value == (int)MathF.Round(before) ? before : value;
        if (active)
        {
            next = next with { Size = Pick(Row(0, "大きさ", now.Size, PlateText.MinSize, PlateText.MaxSize), now.Size) };
            next = next with { X = Pick(Row(1, "左右の位置", now.X, PlateText.MinX, PlateText.MaxX), now.X) };
            next = next with { Y = Pick(Row(2, "上下の位置", now.Y, PlateText.MinY, PlateText.MaxY), now.Y) };
            next = next with { Width = Pick(Row(3, "幅（収まらない文字は小さくなります）", now.Width, PlateText.MinWidth, PlateText.MaxWidth), now.Width) };
        }

        // 見本の名札の称号をつかんで動かす
        Vector2 mouse = Screen.GetMousePosition();
        var (at, scale) = PreviewPlatePlace;
        Rectangle band = new(at.X + 60 * scale, at.Y, 270 * scale, 36 * scale);
        if (active && Gui.Clicked(band)) { grabbed = now; grabMouse = mouse; }
        if (!active || !AppWindow.IsMouseButtonDown(MouseButton.Left)) grabbed = null;
        if (grabbed is PlateText start && mouse != grabMouse)
            next = now with
            {
                X = Math.Clamp(MathF.Round(start.X + (mouse.X - grabMouse.X) / scale), PlateText.MinX, PlateText.MaxX),
                Y = Math.Clamp(MathF.Round(start.Y + (mouse.Y - grabMouse.Y) / scale), PlateText.MinY, PlateText.MaxY),
            };
        if (active && (grabbed != null || Gui.IsMouseOver(band)))
            Raylib.DrawRectangleLinesEx(new(at.X + (now.X - now.Width / 2) * scale, at.Y + (now.Y - 14) * scale, now.Width * scale, 28 * scale), 1, Gui.AccentColor);

        if (next != now) { PlateTextStore.Set(skin, id, next); appliedAge = -1; }

        bool changed = PlateTextStore.Get(skin, id) != null;
        Rectangle reset = new(panel.X + 24, panel.Y + 418, 200, 52);
        if (changed)
        {
            if (Gui.Button(reset, "自動に戻す", 24) && active) { PlateTextStore.Set(skin, id, null); appliedAge = -1; MenuSounds.Ka(); }
        }
        else FontManager.Draw("今は自動で決めています", reset.X, reset.Y + 14, 24, Gui.MutedTextColor);
        FontManager.Draw("名札の称号をドラッグしても動かせます", at.X, at.Y + 80 * scale + 14, 22, Gui.SubTextColor);
        FontManager.Draw("スライダーにマウスを乗せると、←→で1ずつ動かせます", at.X, at.Y + 80 * scale + 46, 22, Gui.SubTextColor);
    }
}
