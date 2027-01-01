using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// 「ランダムにえらぶ」の条件の板（1/2 たけらい「ランダム難易度追加」）
//   ・初めのカーソルは「ランダムに選ぶ」。前と同じ条件なら、ドンをもう1回でよい。条件は GameConfig に残る
//   ・太鼓：カッで動く、ドンで決める。条件の行はドンで「変える」に入って、カッで変えて、ドンで終わる
//   ・キーボード：↑↓ で動く、←→ で変える。マウス・タッチは直接
public partial class SongSelectScene
{
    private const int RandomGo = 3, RandomCancel = 4, RandomRows = 5;
    private static readonly string[] RandomCourses = ["すべて", "かんたん", "ふつう", "むずかしい", "おに", "おに（裏）"];
    private static readonly string[] RandomStars = Enumerable.Range(1, RandomFilter.Max).Select(n => n.ToString()).ToArray();

    private bool randomSetup;            // 板が出ているか
    private RandomFilter randomFilter;
    private int randomCursor, randomCount;
    private bool randomEditing;          // 太鼓で、条件を変えている途中
    private float randomAge;

    private static bool RandomPhone => Platform.MobileHost.Active;
    private static Rectangle RandomPanel => RandomPhone ? new(190, 110, 1540, 860) : new(360, 210, 1200, 660);
    private static float RandomX => RandomPanel.X + 60;
    private static float RandomWidth => RandomPanel.Width - 120;

    private void OpenRandomSetup()
    {
        GameConfig game = ConfigManager.Game;
        MenuSounds.Don();
        randomSetup = true;
        randomFilter = RandomFilter.From(game.RandomCourse, game.RandomLow, game.RandomHigh);
        randomCursor = RandomGo;
        randomEditing = false;
        randomAge = 0f;
        randomCount = RandomCandidates().Count;
    }

    private void CloseRandomSetup()
    {
        randomSetup = false;
        MenuSounds.Cancel();
    }

    // 選ぶ元の曲：開いているジャンルの中か、全部のジャンル。条件に合うものだけ
    private List<Item> RandomCandidates()
    {
        bool Ok(SongEntry s) => !s.HasError && s.Courses.Count > 0 && (randomFilter == RandomFilter.All || randomFilter.Fits(s.Courses));
        if (inSongs) return songs.Where(s => s.Kind == Kind.Song && Ok(s.Song!)).ToList();
        return SongList.Categories.SelectMany(c => c.Songs.Where(Ok).Select(s =>
            new Item { Kind = Kind.Song, Song = s, Title = s.Title, Color = c.Color, CategoryTitle = c.Title, Category = c })).ToList();
    }

    private void SetRandomFilter(RandomFilter to)
    {
        if (to == randomFilter) return;
        randomFilter = to;
        randomCount = RandomCandidates().Count;
        MenuSounds.Ka();
    }

    private void GoRandom()
    {
        List<Item> candidates = RandomCandidates();
        if (candidates.Count == 0) { MenuSounds.Ka(); ShowToast("条件に合う曲がありません"); return; }
        GameConfig game = ConfigManager.Game;
        (int Course, int Low, int High) want = (randomFilter.Course is CourseType c ? (int)c : -1, randomFilter.Low, randomFilter.High);
        if (want != (game.RandomCourse, game.RandomLow, game.RandomHigh))
        {
            (game.RandomCourse, game.RandomLow, game.RandomHigh) = want;
            ConfigManager.SaveAll();
        }
        randomSetup = false;
        MenuSounds.Don();
        RandomFilter filter = randomFilter;
        bool inside = inSongs;
        StartRoll(candidates[random.Next(candidates.Count)], () => candidates[random.Next(candidates.Count)], pick =>
        {
            CourseType? course = filter.Pick(pick.Song!.Courses, lastCourse);
            if (inside) CommitRandomInGenre(pick, course);
            else CommitRandomFromAll(pick, course);
        });
    }

    // 板が出ている間は true（後ろの選曲は動かさない）
    private bool UpdateRandomSetup(float dt)
    {
        if (!randomSetup) return false;
        skipGesture.Reset();
        randomAge += dt;
        if (randomAge < RollDebounce) return true;   // 両手で叩いたドンの2打目で、すぐ決まらないように

        bool decide = InputManager.IsDonPressed() || KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter);
        int ka = (InputManager.IsDrumPressed(DrumPart.RightKa) ? 1 : 0) - (InputManager.IsDrumPressed(DrumPart.LeftKa) ? 1 : 0);
        int row = (KeyPressed(KeyboardKey.Down) ? 1 : 0) - (KeyPressed(KeyboardKey.Up) ? 1 : 0);
        int side = (KeyPressed(KeyboardKey.Right) ? 1 : 0) - (KeyPressed(KeyboardKey.Left) ? 1 : 0);
        if (decide)
        {
            if (randomCursor == RandomGo) GoRandom();
            else if (randomCursor == RandomCancel) CloseRandomSetup();
            else { randomEditing = !randomEditing; MenuSounds.Don(); }
            return true;
        }
        if (row == 0 && !randomEditing) row = ka;
        else if (row == 0 && side == 0) side = ka;
        if (row != 0)
        {
            randomEditing = false;
            randomCursor = Mod(randomCursor + row, RandomRows);
            MenuSounds.Ka();
        }
        else if (side != 0)
        {
            if (randomCursor >= RandomGo) { randomCursor = side > 0 ? RandomCancel : RandomGo; MenuSounds.Ka(); return true; }
            int course = Math.Clamp((randomFilter.Course is CourseType c ? (int)c + 1 : 0) + side, 0, RandomCourses.Length - 1);
            SetRandomFilter(randomCursor switch
            {
                0 => randomFilter with { Course = course == 0 ? null : (CourseType)(course - 1) },
                1 => randomFilter.WithLow(randomFilter.Low + side),
                _ => randomFilter.WithHigh(randomFilter.High + side),
            });
        }
        return true;
    }

    private void DrawRandomSetup()
    {
        if (!randomSetup) return;
        bool phone = RandomPhone;
        float ease = 1f - MathF.Pow(1f - Math.Min(1f, randomAge / 0.18f), 3f);
        Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, new Color(0, 0, 0, (int)(150 * ease)));
        Gui.SetClip(active && randomAge >= RollDebounce ? RandomPanel : NoClickArea);
        Rlgl.PushMatrix();
        Rlgl.Translatef(0, 24f * (1f - ease), 0);
        UiTheme.FillPanel(RandomPanel, 22);
        SmoothShapes.Border(RandomPanel, 22, 1.5f, Gui.BorderColor);
        FontManager.Draw("ランダムにえらぶ", RandomX, RandomPanel.Y + 30, phone ? 50 : 40, Gui.SakuraColor);
        string from = inSongs ? "開いているジャンルの曲から選びます" : "すべてのジャンルの曲から選びます";
        FontManager.Draw(from, RandomX, RandomPanel.Y + (phone ? 98 : 86), phone ? 30 : 23, Gui.SubTextColor);

        RandomFilter f = randomFilter;
        int course = RandomRow(0, "難易度", RandomCourses, f.Course is CourseType now ? (int)now + 1 : 0);
        int low = RandomRow(1, "★ いくつから", RandomStars, f.Low - 1) + 1;
        int high = RandomRow(2, "★ いくつまで", RandomStars, f.High - 1) + 1;
        if (course != (f.Course is CourseType was ? (int)was + 1 : 0)) SetRandomFilter(f with { Course = course == 0 ? null : (CourseType)(course - 1) });
        else if (low != f.Low) SetRandomFilter(f.WithLow(low));
        else if (high != f.High) SetRandomFilter(f.WithHigh(high));

        float height = phone ? 112 : 72, gap = 16, half = (RandomWidth - gap) / 2, bottom = RandomPanel.Y + RandomPanel.Height - height - 40;
        string stars = randomFilter is { Low: 1, High: RandomFilter.Max } ? "★すべて"
            : randomFilter.Low == randomFilter.High && randomFilter.High < RandomFilter.Max ? $"★{randomFilter.Low}"
            : $"★{randomFilter.Low}〜{(randomFilter.High == RandomFilter.Max ? "" : randomFilter.High)}";
        FontManager.Draw($"{RandomCourses[randomFilter.Course is CourseType c ? (int)c + 1 : 0]}　{stars}　：　{randomCount}曲", RandomX, bottom - (phone ? 76 : 58), phone ? 40 : 30,
            randomCount == 0 ? Gui.SubTextColor : Gui.TextColor);
        Rectangle go = new(RandomX, bottom, half, height), cancel = new(RandomX + half + gap, bottom, half, height);
        if (Gui.PrimaryButton(go, "ランダムに選ぶ", phone ? 38 : 28)) { randomCursor = RandomGo; GoRandom(); }
        if (Gui.Button(cancel, "キャンセル", phone ? 38 : 28)) CloseRandomSetup();
        if (randomCursor >= RandomGo)
        {
            Rectangle on = randomCursor == RandomGo ? go : cancel;
            SmoothShapes.Border(new(on.X - 6, on.Y - 6, on.Width + 12, on.Height + 12), 18, 4, new Color(255, 214, 60, 255));
        }
        Rlgl.PopMatrix();
        Gui.ResetClip();
    }

    private int RandomRow(int row, string label, string[] names, int selected)
    {
        bool phone = RandomPhone, on = row == randomCursor;
        float left = phone ? 300 : 240, height = phone ? 96 : 64, size = phone ? 36 : 27;
        Rectangle area = new(RandomX + left, RandomPanel.Y + (phone ? 170 : 148) + row * (phone ? 130 : 96), RandomWidth - left, height);
        FontManager.Draw(label, RandomX, area.Y + (height - size) / 2 - 2, size, on ? Gui.TextColor : Gui.SubTextColor);
        int picked = Gui.Segmented($"random:{row}", area, names, selected);
        if (picked != selected) { randomCursor = row; randomEditing = false; }
        // 選んでいる行は黄色の枠。太鼓で変えている途中は、枠を太くして、左右に矢印
        if (on)
        {
            SmoothShapes.Border(new(area.X - 6, area.Y - 6, area.Width + 12, area.Height + 12), 18, randomEditing ? 6 : 3, new Color(255, 214, 60, 255));
            if (randomEditing)
                foreach (float d in new[] { -1f, 1f })
                {
                    float x = d < 0 ? area.X - 16 : area.X + area.Width + 16, y = area.Y + height / 2;
                    Vector2 tip = new(x + d * 16, y), a = new(x, y - 14), b = new(x, y + 14);
                    if (d < 0) Raylib.DrawTriangle(tip, b, a, new Color(255, 214, 60, 255));
                    else Raylib.DrawTriangle(tip, a, b, new Color(255, 214, 60, 255));
                }
        }
        return picked < 0 ? selected : picked;
    }
}
