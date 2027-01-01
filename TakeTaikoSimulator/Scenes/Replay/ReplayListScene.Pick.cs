using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Platform;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// リプレイの複数選択（1/2 たけらい「一つ選んでは消しての繰り返すのだるいから複数選択して消す、保護する。がいいと思う」）
//   始め方：「複数選択」のボタン・F4・Ctrl＋クリック・Shift＋クリック・Ctrl＋A
//   選んでいる間：行を押す・ドン・Enter・Space で、選ぶ・外す。Shift＋クリックで、前に押した行からまとめて。Esc で終わる
//   まとめて消すとき、ロック中のものは残す
public sealed partial class ReplayListScene
{
    private bool picking;
    private readonly HashSet<string> picked = new();   // ファイルの場所
    private int pickFrom;                              // Shift＋クリックの始まり
    private static float CheckSize => Phone ? 52 : 36;

    private static bool Ctrl => AppWindow.IsKeyDown(KeyboardKey.LeftControl) || AppWindow.IsKeyDown(KeyboardKey.RightControl);
    private static bool Shift => AppWindow.IsKeyDown(KeyboardKey.LeftShift) || AppWindow.IsKeyDown(KeyboardKey.RightShift);
    private List<ReplayStore.Entry> Picked => all.Where(e => picked.Contains(e.Path)).ToList();

    private void StartPicking()
    {
        picking = true;
        picked.Clear();
        pickFrom = cursor;
        MenuSounds.Don();
    }

    private void StopPicking()
    {
        picking = false;
        picked.Clear();
        MenuSounds.Ka();
    }

    private void Toggle(int index)
    {
        if (index < 0 || index >= shown.Count) return;
        string path = shown[index].Path;
        if (!picked.Remove(path)) picked.Add(path);
        pickFrom = index;
        MenuSounds.Ka();
    }

    private void PickAll(bool on)
    {
        picked.Clear();
        if (on) picked.UnionWith(shown.Select(e => e.Path));
        MenuSounds.Ka();
    }

    // 複数選択のキー。使ったら true
    private bool UpdatePicking(bool decide)
    {
        if (shown.Count > 0 && Ctrl && KeyPresses.IsPressed(KeyboardKey.A))
        {
            if (!picking) StartPicking();
            PickAll(true);
            return true;
        }
        if (!picking) return false;
        if (decide || KeyPresses.IsPressed(KeyboardKey.Space)) Toggle(cursor);
        else if (KeyPresses.IsPressed(KeyboardKey.F2)) LockPicked(Picked.Any(e => !e.Data.Protected));   // ロックしていないものがあれば、全部ロック
        else if (KeyPresses.IsPressed(KeyboardKey.Delete)) AskDeletePicked();
        else if (KeyPresses.IsPressed(KeyboardKey.F4)) StopPicking();
        else return KeyPresses.IsPressed(KeyboardKey.F3);   // 動画は1つずつなので、選んでいる間は使わない
        return true;
    }

    // 行を押したとき。複数選択として使ったら true
    private bool ClickPicking(int index)
    {
        bool shift = Shift && !Phone;
        if (!picking)
        {
            if (Phone || !shift && !Ctrl) return false;
            StartPicking();
        }
        if (shift)
        {
            for (int i = Math.Min(pickFrom, index); i <= Math.Max(pickFrom, index) && i < shown.Count; i++) picked.Add(shown[i].Path);
            MenuSounds.Ka();
        }
        else Toggle(index);
        Select(index);
        return true;
    }

    private void LockPicked(bool on)
    {
        List<ReplayStore.Entry> targets = Picked.Where(e => e.Data.Protected != on).ToList();
        if (picked.Count == 0) { MenuSounds.Ka(); Say("リプレイが選ばれていません"); return; }
        int done = 0;
        foreach (ReplayStore.Entry entry in targets)
        {
            try { ReplayStore.SetProtected(entry.Path, on); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[リプレイ] ロックを変えられません: {ex.Message}");
                continue;
            }
            entry.Data.Protected = on;
            done++;
        }
        MenuSounds.Don();
        Say(done < targets.Count ? $"{targets.Count - done}件は変更できませんでした" : targets.Count == 0 ? $"すべて{(on ? "ロック済み" : "ロックされていません")}です" : on ? $"{done}件をロックしました" : $"{done}件のロックを解除しました");
        if (tab == 2) Refresh();
    }

    private void AskDeletePicked()
    {
        MenuSounds.Ka();
        if (picked.Count == 0) { Say("リプレイが選ばれていません"); return; }
        if (Picked.All(e => e.Data.Protected)) { Say("ロック中のリプレイは削除できません"); return; }
        confirming = true;
        confirmDelete = false;
    }

    private (string, string) PickedQuestion()
    {
        int locked = Picked.Count(e => e.Data.Protected);
        return ($"{picked.Count - locked}件のリプレイを削除しますか？", locked > 0 ? $"ロック中の{locked}件は残ります" : "選んだリプレイをまとめて削除します");
    }

    private void DeletePicked()
    {
        string[] paths = Picked.Where(e => !e.Data.Protected).Select(e => e.Path).ToArray();
        HashSet<string> failed = new();
        if (RecycleBin.Available) failed.UnionWith(RecycleBin.SendAll(paths).Keys);
        else
            foreach (string path in paths)
            {
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(path); }
            }
        MenuSounds.Don();
        int at = cursor, gone = all.RemoveAll(e => paths.Contains(e.Path) && !failed.Contains(e.Path));
        FindBest();
        selectedPath = Current is { } now && all.Contains(now) ? now.Path : "";
        Filter(keepScroll: true);
        if (selectedPath.Length == 0 || Current?.Path != selectedPath) Select(Math.Min(at, shown.Count - 1));
        if (failed.Count > 0) { Say($"{failed.Count}件は削除できませんでした"); return; }   // 残ったものは選んだまま
        picking = false;
        picked.Clear();
        Say(RecycleBin.Available ? $"{gone}件をごみ箱に移動しました" : $"{gone}件を削除しました");
    }

    // ===== 描画 =====

    private static void DrawCheck(Rectangle box, bool on)
    {
        SmoothShapes.Rectangle(box, 9, on ? Gui.AccentColor : Gui.BackgroundColor);
        SmoothShapes.Border(box, 9, 2.5f, on ? Gui.AccentColor : UiTheme.P.ButtonBorder);
        if (!on) return;
        float k = box.Width / 36f;
        System.Numerics.Vector2 a = new(box.X + 9 * k, box.Y + 19 * k), b = new(box.X + 15.5f * k, box.Y + 25.5f * k), c = new(box.X + 27.5f * k, box.Y + 11.5f * k);
        SmoothShapes.Line(a, b, 4 * k, Gui.OnAccentColor);
        SmoothShapes.Line(b, c, 4 * k, Gui.OnAccentColor);
    }

    // 右の板：選んだ数と、まとめてすること
    private void DrawPicked()
    {
        UiTheme.FillPanel(Detail, 18);
        SmoothShapes.Border(Detail, 18, 1.5f, Gui.BorderColor);
        float x = Detail.X + 36, y = Detail.Y + (Phone ? 30 : 36), width = Detail.Width - 72, half = (width - 12) / 2;
        float note = Phone ? 30 : 23, tall = Phone ? 100 : 74, text = Phone ? 36 : 27;
        FontManager.Draw("複数選択", x, y, Phone ? 44 : 34, Gui.SakuraColor);
        y += Phone ? 70 : 58;
        FontManager.Draw($"{picked.Count}件", x, y, Phone ? 92 : 76, Gui.TextColor);
        int locked = Picked.Count(e => e.Data.Protected);
        y += Phone ? 116 : 98;
        FontManager.Draw(picked.Count == 0 ? "左の行を押すと選べます" : locked > 0 ? $"うちロック中 {locked}件（削除しても残ります）" : "ロック中のものはありません", x, y, note, Gui.SubTextColor);

        float bottom = Detail.Y + Detail.Height - 36, step = tall + 14;
        if (Gui.Button(new(x, bottom - step * 4 + 14, half, tall), "すべて選ぶ", text)) PickAll(true);
        if (Gui.Button(new(x + half + 12, bottom - step * 4 + 14, half, tall), "すべて外す", text)) PickAll(false);
        if (Gui.Button(new(x, bottom - step * 3 + 14, half, tall), "ロックする", text)) LockPicked(true);
        if (Gui.Button(new(x + half + 12, bottom - step * 3 + 14, half, tall), "ロックを解除", text)) LockPicked(false);
        if (Gui.PrimaryButton(new(x, bottom - step * 2 + 14, width, tall), picked.Count - locked > 0 ? $"{picked.Count - locked}件を削除" : "削除", text)) AskDeletePicked();
        if (Gui.Button(new(x, bottom - step + 14, width, tall), "選択を終わる", text)) StopPicking();
    }
}
