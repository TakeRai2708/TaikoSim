using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// 段位リザルト（みんなで段位・個別ゲージ）：カッで、友達の結果に切り替える
//   12/24 たけらい「仲良く演奏みたいに友達のを見れるようにしてほしい」
//   左のカッ＝前の人、右のカッ＝次の人。上の名前を押しても切り替わる。
//   友達の数字は、演奏中から届いている課題曲ごとの成績（DanTeam.Pack）を使う。まだ叩いている人は、届くたびに数字が進む
public sealed partial class DanResultScene
{
    internal List<ResultRival>? Mates { get; init; }

    private sealed class MateView
    {
        public DanPlay Dan = null!;
        public DanResultType Result;       // None：まだ演奏中・切断（スタンプを出さない）
        public MatchRival? From;           // どの報告から作ったか
        public DanResultAStyle? Style;
    }
    private readonly Dictionary<int, MateView> mateViews = new();
    private MateView? own;
    private int viewing;                   // 0 = 自分、1〜 = Mates の順
    private float sinceSwitch = -1f;       // 最後に切り替えてから何秒か（-1 ならまだ）

    private bool CanSwitch => Online != null && Mode == DanMode.Own && Mates is { Count: > 0 };
    private bool Switched => sinceSwitch >= 0f;
    private ResultRival? Viewed => viewing == 0 ? null : Mates![viewing - 1];
    private MatchRival? MatchOf(ResultRival mate) => Online!.Rivals.FirstOrDefault(r => r.No == mate.No);

    private MateView ViewOf(ResultRival mate)
    {
        if (!mateViews.TryGetValue(mate.No, out MateView? view))
            mateViews[mate.No] = view = new MateView { Dan = new DanPlay(dan.Course) };
        if (MatchOf(mate) is not { } now || ReferenceEquals(now, view.From)) return view;
        // 報告は0.2秒ごとに届く。中身が同じなら作り直さない（12/28：毎回スタンプなどの絵を読み直していて、見ている間カクついた）
        bool same = view.From is { } old && old.Done == now.Done && old.Dropped == now.Dropped && old.Stats == now.Stats
            && old.Detail.ToString() == now.Detail.ToString();
        view.From = now;
        if (same) return view;
        view.Dan = DanTeam.Unpack(dan.Course, now.Detail.Hits, now.Done);
        view.Result = now.Dropped ? DanResultType.None : (DanResultType)(now.Detail.Branch % 4);
        view.Style?.Unload();
        view.Style = null;
        return view;
    }

    private void ShowPlayer(int next)
    {
        own ??= new MateView { Dan = dan, Result = result, Style = aStyle };
        viewing = next;
        sinceSwitch = 0f;
        MenuSounds.Ka();
        ApplyView();
    }

    // いま見ている人の成績を、描くところ（dan・result・aStyle）に入れる。演出は、スタンプが出るところから
    private void ApplyView()
    {
        if (!Switched) return;
        DanResultType before = result;
        MateView view = Viewed is { } mate ? ViewOf(mate) : own!;
        if (own!.Style != null && view.Style == null)
        {
            view.Style = new DanResultAStyle(view.Dan, view.Result);
            if (view.Result != DanResultType.None) view.Style.Load();
        }
        (dan, result, aStyle) = (view.Dan, view.Result, view.Style);
        if (before == DanResultType.None && result != before) sinceSwitch = 0f;   // 見ている間に合否が決まった：スタンプを押す
        LoadShodan();
        age = StampAt + sinceSwitch;
    }

    private void UnloadMates()
    {
        foreach (MateView view in mateViews.Values) view.Style?.Unload();
        mateViews.Clear();
        if (own != null) aStyle = own.Style;   // 自分の分は、Exit がいつもどおり片づける
    }

    // 切り替えたら true
    private bool UpdateSwitch()
    {
        if (!CanSwitch || !Switched && age < FullyShownAt) return false;
        int count = Mates!.Count + 1;
        int step = (InputManager.IsDrumPressed(DrumPart.RightKa) || KeyPresses.IsPressed(KeyboardKey.Right) ? 1 : 0)
            - (InputManager.IsDrumPressed(DrumPart.LeftKa) || KeyPresses.IsPressed(KeyboardKey.Left) ? 1 : 0);
        if (step != 0) { ShowPlayer((viewing + step + count) % count); return true; }
        if (!AppWindow.IsMouseButtonPressed(MouseButton.Left)) return false;
        for (int i = 0; i < count; i++)
            if (Raylib.CheckCollisionPointRec(Screen.GetMousePosition(), MateTab(i, count)))
            {
                if (i != viewing) ShowPlayer(i);
                return true;
            }
        return false;
    }

    // 上の空いているところに、名前と合否を横に並べる（段位の板は y=88 から下）
    private static Rectangle MateTab(int index, int count)
    {
        float step = Math.Min(300f, 1260f / count);
        return new(1100f - step * count / 2f + index * step + 4f, 10f, step - 8f, 68f);
    }

    private void DrawMates()
    {
        if (!CanSwitch || !Switched && age < StampAt) return;
        int count = Mates!.Count + 1;
        Rectangle first = MateTab(0, count), last = MateTab(count - 1, count);
        Rectangle back = new(first.X - 104f, 10f, last.X + last.Width - first.X + 208f, 68f);
        UiTheme.FillPanel(back, 34, 0.94f);
        SmoothShapes.Border(back, 34, 1.5f, Gui.AccentColor);
        Gui.DrawCentered("◀ カッ", new(back.X + 6f, back.Y, 96f, back.Height), 22, Gui.SakuraColor);
        Gui.DrawCentered("カッ ▶", new(back.X + back.Width - 102f, back.Y, 96f, back.Height), 22, Gui.SakuraColor);
        for (int i = 0; i < count; i++)
        {
            Rectangle tab = MateTab(i, count);
            Rectangle inside = new(tab.X, tab.Y + 5f, tab.Width, tab.Height - 10f);
            bool shown = i == viewing;
            SmoothShapes.Rectangle(inside, 16, shown ? Gui.BoxHoverColor : Gui.BoxColor);
            SmoothShapes.Border(inside, 16, shown ? 3f : 1.5f, shown ? Gui.AccentColor : Gui.BorderColor);

            string name = "あなた";
            DanResultType verdict = own?.Result ?? result;
            bool dropped = false;
            if (i > 0)
            {
                ResultRival mate = Mates[i - 1];
                MatchRival? now = MatchOf(mate);
                name = mate.Plate.Name;
                dropped = now?.Dropped == true;
                verdict = (DanResultType)((now?.Detail.Branch ?? 0) % 4);
            }
            float wide = FontManager.Measure(name, 22).X, room = tab.Width - 20f;
            Gui.DrawCentered(name, new(inside.X, inside.Y + 2f, inside.Width, 28f), wide > room ? 22 * room / wide : 22, Gui.TextColor);
            (string text, Color color) = dropped ? ("切断", Gui.MutedTextColor)
                : verdict == DanResultType.None ? ("演奏中", Gui.SubTextColor)
                : (Verdict(verdict), verdict switch { DanResultType.Gold => new Color(255, 205, 70, 255), DanResultType.Red => new Color(255, 120, 120, 255), _ => Gui.SubTextColor });
            Gui.DrawCentered(text, new(inside.X, inside.Y + 28f, inside.Width, 28f), 22, color);
        }
    }
}
