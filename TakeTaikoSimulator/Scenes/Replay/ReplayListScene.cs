using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Platform;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// リプレイの一覧（モード選択の「リプレイ」から）
//   12/30 たけらい「リプレイ見れるモードとか管理画面とか作るか。モード選択にそれ追加してもいいかも。選んだら管理画面で押したらリプレイ見れる」
//   左：一覧（すべて・自己ベスト・ロック中）　右：選んでいるものの結果と、再生・ロック・削除
//   今のデータ（1P）のリプレイだけを出す。再生が終わったら、同じ所へ戻ってくる
//   カッ・↑↓：選ぶ　←→：絞りこみ　ドン・Enter：再生　F2：ロック　F4：複数選択　Delete：削除　Esc：もどる
public sealed partial class ReplayListScene : Scene
{
    public override string? MenuBgmFile => MenuBgm.EntryFile;

    private static readonly string[] Tabs = { "すべて", "自己ベスト", "ロック中" };

    // スマホは、字もボタンも約1.35倍にする（12/30 たけらいのスクショ：PC の大きさのままで、小さくて読みにくい・押しにくい）
    private static bool Phone => MobileHost.Active;
    private const float FooterTop = 1008;
    private static float HeaderHeight => Phone ? 132 : 112;
    private static float RowHeight => Phone ? 148 : 112;
    private static float RowStep => Phone ? 162 : 124;
    private static Rectangle View => Phone ? new(36, 156, 1056, 896) : new(64, 144, 1152, 832);
    private static Rectangle Detail => Phone ? new(1130, 156, 754, 896) : new(1256, 144, 600, 832);
    private static Rectangle Dialog => Phone ? new(410, 290, 1100, 480) : new(560, 380, 800, 320);

    // 戻ってきたときのために覚えておく
    private static int tab;
    private static string selectedPath = "";
    private static float scroll;

    private Task<List<ReplayStore.Entry>>? loading;
    private List<ReplayStore.Entry> all = new(), shown = new();
    private HashSet<string> best = new();
    private readonly Dictionary<string, (string Name, Color Color)> genres = new();   // 曲（Key）→ ジャンルの名前と色
    private int cursor;
    private float scrollTarget;
    private ReplayData? optionsOf;   // options は、このリプレイの演奏オプション
    private GameConfig? options;
    private float grab = -1;          // スクロールバーのつまみの、つかんだ所
    private bool confirming, confirmDelete;
    private bool leaving;
    private string notice = "";
    private float noticeTimer;

    private ReplayStore.Entry? Current => cursor >= 0 && cursor < shown.Count ? shown[cursor] : null;
    private float MaxScroll => Math.Max(0, shown.Count * RowStep - (RowStep - RowHeight) - View.Height);

    // リザルトからリプレイを見て、そのまま一覧に来たとき（1/2 たけらい「リザルトからリプレイ行ったとき、管理画面行けるようなボタンほしい」）
    //   focus … 見ていたリプレイ（一覧でそれを選んでおく）。一覧から戻る先は、モード選択ではなく選曲
    private ReplayData? focus;
    private static bool backToSelect;

    public static ReplayListScene FromMode() { backToSelect = false; return new(); }
    internal static ReplayListScene FromPlay(ReplayData replay, bool returnToSelect)
    {
        backToSelect = returnToSelect;
        return new() { focus = replay };
    }

    public override void Enter()
    {
        Gui.Reset();
        // 裏で読む（ファイルが多いときや、保存の途中でも、画面を止めない）
        loading = Task.Run(() =>
        {
            ReplayStore.WaitForSave();
            return ReplayStore.List();
        });
    }

    public override void OnBack()
    {
        if (SetupBack() || VideoBack()) return;
        if (confirming) { confirming = false; MenuSounds.Ka(); return; }
        if (picking) { StopPicking(); return; }
        if (leaving) return;
        leaving = true;
        SceneManager.Simple(backToSelect ? new SongSelectScene(afterPlay: true) : new ModeSelectScene());
    }

    // ===== 一覧 =====

    private void TakeLoaded()
    {
        if (loading is not { IsCompleted: true } done) return;
        loading = null;
        if (!done.IsCompletedSuccessfully)
        {
            Console.WriteLine($"[リプレイ] 一覧を読めませんでした: {done.Exception?.GetBaseException().Message}");
            Say("リプレイを読み込めませんでした");
            return;
        }
        all = done.Result.Where(e => e.Data.Profile == SongHistory.ActiveProfile).ToList();
        FontManager.Preload(all.Select(e => e.Data.Title));
        FindGenres();
        FindBest();
        if (focus is { } seen)
        {
            focus = null;
            // ファイルに残っていない（ゲスト・数の上限で消えた）なら、ふつうに開く
            if (all.Find(e => e.Data.Key == seen.Key && e.Data.Score == seen.Score && Math.Abs((e.Data.PlayedAt - seen.PlayedAt).TotalSeconds) < 1) is { } found)
                (tab, selectedPath) = (0, found.Path);
        }
        Filter(keepScroll: true);
    }

    // 曲のジャンル（1/2 たけらい「どのジャンルだったか表示が欲しい」）。場所が変わった曲は、曲名で探す。今は無い曲には出さない
    private void FindGenres()
    {
        var byPath = new Dictionary<string, SongCategory>(StringComparer.OrdinalIgnoreCase);
        var byTitle = new Dictionary<string, SongCategory>();
        foreach (SongCategory category in SongList.Categories)
            foreach (SongEntry song in category.Songs) { byPath.TryAdd(song.TjaPath, category); byTitle.TryAdd(song.Title, category); }
        genres.Clear();
        foreach (ReplayData data in all.Select(e => e.Data))
            if (!genres.ContainsKey(data.Key) && (byPath.TryGetValue(SongPath(data), out SongCategory? found) || byTitle.TryGetValue(data.Title, out found)))
                genres[data.Key] = SongCounter.GenreInfo(found);
        FontManager.Preload(genres.Values.Select(g => g.Name));
    }

    private static string SongPath(ReplayData replay) => Path.IsPathRooted(replay.Key) ? replay.Key : Path.Combine(SongList.SongsFolder, replay.Key);

    // 残っているリプレイの中でいちばん高くても、記録のほうが高ければ「自己ベスト」とは書かない
    private void FindBest()
    {
        best = ReplayStore.BestPaths(all);
        foreach (ReplayStore.Entry e in all)
            if (e.Data.Score < SongHistory.GetRecord(e.Data.Key, e.Data.Course).Score) best.Remove(e.Path);
    }

    private void Filter(bool keepScroll = false)
    {
        shown = all.Where(e => tab == 0 || tab == 1 && best.Contains(e.Path) || tab == 2 && e.Data.Protected).ToList();
        picked.IntersectWith(shown.Select(e => e.Path));   // 見えていないものは、選んだままにしない
        cursor = Math.Max(0, shown.FindIndex(e => e.Path == selectedPath));
        if (!keepScroll) scroll = 0;
        scroll = scrollTarget = Math.Clamp(scroll, 0, MaxScroll);
        Select(cursor);
        scroll = scrollTarget;
    }

    private void Select(int index)
    {
        cursor = Math.Clamp(index, 0, Math.Max(0, shown.Count - 1));
        if (Current is not { } entry) return;
        selectedPath = entry.Path;
        // 選んでいる行が見えるところまで動かす
        float top = cursor * RowStep;
        scrollTarget = Math.Clamp(scrollTarget, Math.Max(0, top + RowHeight - View.Height), top);
    }

    private void PickTab(int next)
    {
        next = Math.Clamp(next, 0, Tabs.Length - 1);
        if (next == tab) return;
        tab = next;
        MenuSounds.Ka();
        Filter();
    }

    // ===== 入力 =====

    public override void Update(float dt)
    {
        noticeTimer = Math.Max(0, noticeTimer - dt);
        TakeLoaded();
        if (leaving) return;

        bool decide = InputManager.IsDonPressed() || KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter);
        int side = (InputManager.IsDrumPressed(DrumPart.RightKa) ? 1 : 0) - (InputManager.IsDrumPressed(DrumPart.LeftKa) ? 1 : 0);
        int across = (Hit(KeyboardKey.Right) ? 1 : 0) - (Hit(KeyboardKey.Left) ? 1 : 0);
        if (UpdateSetup(dt, decide, side + across) || UpdateVideo(dt, decide, side + across)) return;
        if (confirming)
        {
            if (side + across != 0) { confirmDelete = side + across > 0; MenuSounds.Ka(); }
            else if (decide) FinishConfirm(confirmDelete);
            return;
        }

        UpdateScroll(dt);
        if (UpdatePicking(decide)) return;
        int move = side + (Hit(KeyboardKey.Down) ? 1 : 0) - (Hit(KeyboardKey.Up) ? 1 : 0);
        if (move != 0 && shown.Count > 0)
        {
            int before = cursor;
            Select(cursor + move);
            if (cursor != before) MenuSounds.Ka();
        }
        else if (across != 0) PickTab(tab + across);
        else if (decide) Play();
        else if (KeyPresses.IsPressed(KeyboardKey.F2)) ToggleProtect();
        else if (KeyPresses.IsPressed(KeyboardKey.F3)) MakeVideo();
        else if (KeyPresses.IsPressed(KeyboardKey.F4) && shown.Count > 0) StartPicking();
        else if (KeyPresses.IsPressed(KeyboardKey.Delete)) AskDelete();
    }

    private static bool Hit(KeyboardKey key) => KeyPresses.IsPressed(key) || AppWindow.IsKeyPressedRepeat(key);

    private void UpdateScroll(float dt)
    {
        Vector2 mouse = Screen.GetMousePosition();
        if (!AppWindow.IsMouseButtonDown(MouseButton.Left)) grab = -1;
        if (MaxScroll > 0)
        {
            var (bar, thumb) = ScrollBar();
            if (AppWindow.IsMouseButtonPressed(MouseButton.Left) && Raylib.CheckCollisionPointRec(mouse, new(bar.X - 8, bar.Y, bar.Width + 16, bar.Height)))
                grab = Raylib.CheckCollisionPointRec(mouse, new(thumb.X - 8, thumb.Y, thumb.Width + 16, thumb.Height)) ? mouse.Y - thumb.Y : thumb.Height / 2;
            if (grab >= 0) scroll = scrollTarget = Math.Clamp((mouse.Y - bar.Y - grab) / (bar.Height - thumb.Height), 0, 1) * MaxScroll;
            else if (Raylib.CheckCollisionPointRec(mouse, View)) scrollTarget -= AppWindow.GetMouseWheelMove() * RowStep;
        }
        scrollTarget = Math.Clamp(scrollTarget, 0, MaxScroll);
        scroll += (scrollTarget - scroll) * Math.Min(1, dt * 18);
        if (Math.Abs(scrollTarget - scroll) < 0.5f) scroll = scrollTarget;
    }

    private (Rectangle Bar, Rectangle Thumb) ScrollBar()
    {
        Rectangle bar = new(View.X + View.Width + 14, View.Y, 10, View.Height);
        float height = Math.Max(60, View.Height * View.Height / (shown.Count * RowStep));
        return (bar, new(bar.X, bar.Y + (bar.Height - height) * (MaxScroll > 0 ? scroll / MaxScroll : 0), bar.Width, height));
    }

    // ===== すること =====

    private void Say(string text)
    {
        notice = text;
        noticeTimer = Gui.NoticeSeconds;
    }

    // 選んでいるリプレイと、その曲を開く。だめなら、知らせを出して null
    private (ReplayData Replay, string Song)? OpenSelected()
    {
        if (Current is not { } entry) return null;
        ReplayData replay;
        string? song;
        try
        {
            replay = ReplayStore.Load(entry.Path);
            song = FindSong(replay, out bool changed);
            if (song == null)
            {
                MenuSounds.Ka();
                Say(changed ? "演奏したあとに譜面が変更されているため、再生できません" : "この曲が見つからないため、再生できません");
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.WriteLine($"[リプレイ] {Path.GetFileName(entry.Path)} を開けません: {ex.Message}");
            MenuSounds.Ka();
            Say("このリプレイは読み込めません");
            return null;
        }
        return (replay, song);
    }

    private void Play()
    {
        if (OpenSelected() is not (var replay, var song)) return;
        MenuSounds.Don();
        leaving = true;
        SceneManager.ToPlayWithLoading(PlayScene.ForReplay(replay, song, returnToSelect: false, fromList: true), replay.Title, "");
    }

    /// <summary>演奏したときと同じ譜面を探す。場所が変わっていたら、同じ曲名で中身も同じものを使う</summary>
    internal static string? FindSong(ReplayData replay, out bool changed)
    {
        changed = false;
        string path = SongPath(replay);
        if (File.Exists(path))
        {
            if (Same(path)) return path;
            changed = true;
        }
        return SongList.Categories.SelectMany(c => c.Songs).Where(s => s.Title == replay.Title).Select(s => s.TjaPath).Distinct()
            .FirstOrDefault(p => File.Exists(p) && Same(p));

        bool Same(string file)
        {
            try { return ReplayData.HashOf(file).AsSpan().SequenceEqual(replay.ChartHash); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    private void ToggleProtect()
    {
        if (Current is not { } entry) return;
        bool on = !entry.Data.Protected;
        try { ReplayStore.SetProtected(entry.Path, on); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[リプレイ] ロックを変えられません: {ex.Message}");
            Say("ロックを変更できませんでした");
            return;
        }
        entry.Data.Protected = on;
        MenuSounds.Don();
        Say(on ? "ロックしました" : "ロックを解除しました");
        if (tab == 2) Refresh();   // 「ロック中」では、外したものが一覧から消える
    }

    // 選んでいたものが無くなったとき：同じ場所の、次のものを選ぶ
    private void Refresh()
    {
        int at = cursor;
        Filter(keepScroll: true);
        if (!shown.Any(e => e.Path == selectedPath) || Current?.Path != selectedPath || at != cursor) Select(at);
    }

    private void AskDelete()
    {
        if (Current == null) return;
        MenuSounds.Ka();
        if (Current.Data.Protected) { Say("ロック中のリプレイは削除できません"); return; }
        confirming = true;
        confirmDelete = false;   // はじめは「キャンセル」
    }

    private void FinishConfirm(bool delete)
    {
        confirming = false;
        if (picking) { if (delete) DeletePicked(); else MenuSounds.Ka(); return; }
        if (!delete || Current is not { } entry) { MenuSounds.Ka(); return; }
        try
        {
            if (RecycleBin.Available) RecycleBin.Send(entry.Path);
            else File.Delete(entry.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[リプレイ] 削除できません: {ex.Message}");
            Say("削除できませんでした");
            return;
        }
        MenuSounds.Don();
        int at = cursor;
        all.Remove(entry);
        FindBest();
        selectedPath = "";
        Filter(keepScroll: true);
        Select(at);
        Say(RecycleBin.Available ? "ごみ箱に移動しました" : "削除しました");
    }

    // ===== 描画 =====

    public override void Draw()
    {
        Raylib.ClearBackground(Gui.BackgroundColor);
        UiTheme.FillBackground(new Rectangle(0, 0, Screen.Width, Screen.Height));
        Gui.BeginFrame();
        // 確認の板が出ている間は、うしろを押せない
        if (confirming || leaving || VideoOpen) Gui.SetClip(new Rectangle(0, 0, 0, 0));

        DrawHeader();
        if (loading != null) Gui.DrawCentered("読み込んでいます", View, 30, Gui.SubTextColor);
        else if (shown.Count == 0) DrawEmpty();
        else
        {
            DrawRows();
            if (picking) DrawPicked();
            else DrawDetail();
        }
        DrawFooter();
        if (confirming) DrawConfirm();
        DrawVideo();
        DrawSetup();
        if (noticeTimer > 0) Gui.Notice(notice, noticeTimer);
    }

    private void DrawHeader()
    {
        Raylib.DrawRectangleRec(new(0, 0, Screen.Width, HeaderHeight), Gui.PanelColor);
        Raylib.DrawRectangleRec(new(0, HeaderHeight - 2, Screen.Width, 2), Gui.BorderColor);
        float title = Phone ? 54 : 44;
        FontManager.Draw("リプレイ", View.X, Phone ? 48 : 46, title, Gui.SakuraColor);   // 左上の FPS の下に来るように
        // 絞り込みは、1つずつのボタンにして、件数も出す（1/2 たけらい「上のボタンたちが見ずらいｗ」）
        float x = Phone ? 300 : 284, y = Phone ? 22 : 30, wide = Phone ? 316 : 214, tall = Phone ? 88 : 62, size = Phone ? 32 : 25, gap = 12;
        int[] counts = [all.Count, all.Count(e => best.Contains(e.Path)), all.Count(e => e.Data.Protected)];
        for (int i = 0; i < Tabs.Length; i++, x += wide + gap)
        {
            Rectangle area = new(x, y, wide, tall);
            string text = loading == null ? $"{Tabs[i]}　{counts[i]}" : Tabs[i];
            if (i == tab ? Gui.PrimaryButton(area, text, size) : Gui.Button(area, text, size)) PickTab(i);
        }
        // できた動画の置き場所（12/31 たけらい「動画フォルダを見るみたいなボタンほしい」）。スマホは「写真」に入るので出さない
        if (!Phone && Video.VideoQueue.Available && Gui.Button(new(1656, y, 200, tall), "動画フォルダ", size)) OpenVideoFolder();
        Rectangle pick = Phone ? new(1564, y, 320, tall) : new(1656 - 212, y, 200, tall);
        if (shown.Count == 0) return;
        if (picking ? Gui.PrimaryButton(pick, "選択を終わる", size) : Gui.Button(pick, "複数選択", size)) { if (picking) StopPicking(); else StartPicking(); }
    }

    private void DrawEmpty()
    {
        var (title, text) = tab switch
        {
            1 => ("自己ベストのリプレイはまだありません", "自己ベストを出した演奏が、ここに表示されます"),
            2 => ("ロック中のリプレイはありません", "残しておきたいリプレイをロックすると、自動で削除されません"),
            _ when SongHistory.IsGuest => ("ゲストのリプレイは保存されません", "データを選んで演奏すると、自動で保存されます"),
            _ => ("リプレイはまだありません", "演奏ゲームで1曲最後まで演奏すると、自動で保存されます"),
        };
        Gui.DrawCentered(title, new(0, 470, Screen.Width, 60), Phone ? 46 : 36, Gui.TextColor);
        Gui.DrawCentered(text, new(0, Phone ? 550 : 540, Screen.Width, 40), Phone ? 34 : 26, Gui.SubTextColor);
    }

    private void DrawRows()
    {
        Rectangle clip = confirming || leaving || VideoOpen ? new(0, 0, 0, 0) : View;
        Gui.SetClip(clip);
        // 光が左右に少しはみ出すので、切り取りは広めにする
        Screen.BeginScissorMode((int)View.X - 16, (int)View.Y - 4, (int)View.Width + 28, (int)View.Height + 8);
        int first = Math.Max(0, (int)(scroll / RowStep)), clicked = -1;
        for (int i = first; i < shown.Count; i++)
        {
            Rectangle row = new(View.X, MathF.Round(View.Y + i * RowStep - scroll), View.Width, RowHeight);
            if (row.Y > View.Y + View.Height) break;
            DrawRow(shown[i], row, i == cursor);
            if (grab < 0 && Gui.Clicked(row)) clicked = i;
        }
        Screen.EndScissorMode();
        if (!confirming && !leaving && !VideoOpen) Gui.ResetClip();

        if (MaxScroll > 0)
        {
            var (bar, thumb) = ScrollBar();
            SmoothShapes.Rectangle(bar, 5, Gui.TrackColor);
            SmoothShapes.Rectangle(thumb, 5, grab >= 0 || Gui.IsMouseOver(thumb) ? Gui.AccentColor : Gui.MutedTextColor);
        }
        // 1回押すと選ぶ、選んでいるものをもう1回押すと再生（モード選択と同じ）
        if (clicked < 0) return;
        if (ClickPicking(clicked)) return;
        if (clicked == cursor) Play();
        else { Select(clicked); MenuSounds.Ka(); }
    }

    private void DrawRow(ReplayStore.Entry entry, Rectangle row, bool selected)
    {
        ReplayData data = entry.Data;
        float hover = Gui.Approach($"replay:{entry.Path}", !selected && Gui.IsMouseOver(row) ? 1 : 0, 18);
        if (selected) Gui.Glow(row, 14, Gui.AccentColor, 0.5f);
        SmoothShapes.Rectangle(row, 14, selected ? Gui.BoxHoverColor : Gui.Lerp(Gui.BoxColor, Gui.BoxHoverColor, hover));
        SmoothShapes.Border(row, 14, selected ? 3 : 1.5f, selected ? Gui.AccentColor : Gui.Lerp(Gui.BorderColor, Gui.AccentColor, hover * 0.6f));

        float titleSize = Phone ? 42 : 30, dateSize = Phone ? 28 : 21, scoreSize = Phone ? 48 : 36;
        Rectangle course = Phone ? new(row.X + 24, row.Y + 45, 176, 58) : new(row.X + 24, row.Y + 34, 136, 44);
        if (picking)
        {
            DrawCheck(new(row.X + 22, row.Y + (row.Height - CheckSize) / 2, CheckSize, CheckSize), picked.Contains(entry.Path));
            course.X += CheckSize + 18;
        }
        DrawCourse(data, course);

        // 右から：点数・札
        string score = data.Score.ToString();
        float right = row.X + row.Width - 28;
        FontManager.Draw(score, right - FontManager.Measure(score, scoreSize).X, row.Y + (Phone ? 22 : 34), scoreSize, Gui.TextColor);
        // スマホは、札を日付の行に置く（曲名の幅を残す）
        float tagY = row.Y + (Phone ? 86 : 37), titleRight = right - (Phone ? 210 : 172);
        right = Phone ? right : titleRight;
        if (data.Protected) right = DrawTag("ロック中", right, tagY, false);
        if (best.Contains(entry.Path)) right = DrawTag("自己ベスト", right, tagY, true);
        if (!Phone) titleRight = right;

        // 王冠：クリア・フルコンボ・ドンダフルコンボ。クリアしていなければ輪郭だけ（12/31 たけらい）
        float crownHeight = Phone ? 72 : 56;
        Rectangle crown = new(course.X + course.Width + 14, row.Y + (row.Height - crownHeight) / 2, crownHeight * 1.25f, crownHeight);
        SongRecordPanel.DrawCrown((SongClearType)(int)data.Result, crown, Gui.SubTextColor);

        float x = crown.X + crown.Width + 14;
        FontManager.Draw(Fit(data.Title, titleRight - x - 20, titleSize), x, row.Y + (Phone ? 24 : 20), titleSize, Gui.TextColor);
        // 曲名の下：ジャンルの札（選曲の板と同じ色）→ 日付
        float below = row.Y + (Phone ? 90 : 64);
        string date = DateText(data.PlayedAt);
        x += DrawGenre(data, x, below - (Phone ? 4 : 2), Phone ? 40 : 30, Phone ? 26 : 19, right - x - FontManager.Measure(date, dateSize).X - 24);
        FontManager.Draw(date, x, below, dateSize, Gui.SubTextColor);
    }

    // ジャンルの札。room に入るように名前を切る。次に描く物までの幅を返す（ジャンルが無ければ 0）
    private float DrawGenre(ReplayData data, float x, float y, float height, float size, float room)
    {
        if (!genres.TryGetValue(data.Key, out var genre) || genre.Name.Length == 0) return 0;
        string name = Fit(genre.Name, room - 24, size);
        if (name == "…") return 0;
        Rectangle chip = new(x, y, FontManager.Measure(name, size).X + 24, height);
        SmoothShapes.Rectangle(chip, 8, genre.Color);
        bool bright = genre.Color.R * 0.299f + genre.Color.G * 0.587f + genre.Color.B * 0.114f > 150f;
        Gui.DrawCentered(name, chip, size, bright ? new Color(30, 20, 26, 255) : Color.White);
        return chip.Width + 12;
    }

    private static void DrawCourse(ReplayData data, Rectangle area)
    {
        SmoothShapes.Rectangle(area, 8, Raylib.ColorBrightness(SongSelectScene.CourseColor(data.Course), -0.22f));
        Gui.DrawCentered(Chart.GetCourseName(data.Course), area, Phone ? 30 : 22, Color.White);
    }

    // 札。right が右はし。次の札の右はしを返す
    private static float DrawTag(string text, float right, float y, bool gold)
    {
        float size = Phone ? 28 : 20, width = FontManager.Measure(text, size).X + 28;
        Rectangle area = new(right - width, y, width, Phone ? 46 : 38);
        if (gold) SmoothShapes.Rectangle(area, 8, new Color(255, 201, 60, 255));
        else SmoothShapes.Border(area, 8, 2, Gui.SakuraColor);
        Gui.DrawCentered(text, area, size, gold ? new Color(43, 26, 0, 255) : Gui.SakuraColor);
        return area.X - 12;
    }

    private static bool Light => UiTheme.Current == UiThemeKind.Pink;   // 明るい背景では、黄色と水色の字を濃くする

    private void DrawDetail()
    {
        if (Current is not { } entry) return;
        ReplayData data = entry.Data;
        UiTheme.FillPanel(Detail, 18);
        SmoothShapes.Border(Detail, 18, 1.5f, Gui.BorderColor);
        float x = Detail.X + 36, y = Detail.Y + (Phone ? 26 : 32), width = Detail.Width - 72;
        float cellHeight = Phone ? 112 : 92;

        FontManager.Draw(Fit(data.Title, width, Phone ? 48 : 36), x, y, Phone ? 48 : 36, Gui.TextColor);
        DrawCourse(data, Phone ? new(x, y + 70, 176, 54) : new(x, y + 56, 136, 40));
        // 難易度・★・ジャンル。日付は、同じ行に入らなければ次の行（1/2 たけらい「右の詳細にもジャンルほしい」）
        float small = Phone ? 30 : 22, at = x + (Phone ? 192 : 150), line = y + (Phone ? 78 : 63);
        string star = $"★{data.Level}", date = DateText(data.PlayedAt);
        FontManager.Draw(star, at, line, small, Gui.SubTextColor);
        at += FontManager.Measure(star, small).X + 16;
        at += DrawGenre(data, at, y + (Phone ? 72 : 58), Phone ? 50 : 36, Phone ? 28 : 21, x + width - at);
        if (at + FontManager.Measure(date, small).X > x + width) { (at, line) = (x, line + (Phone ? 52 : 42)); y += Phone ? 36 : 34; }
        FontManager.Draw(date, at, line, small, Gui.SubTextColor);
        y += Phone ? 142 : 120;

        FontManager.Draw(data.Score.ToString(), x, y, Phone ? 80 : 68, Gui.TextColor);
        string result = data.Result switch
        {
            PlayResult.DondaFullCombo => "全良", PlayResult.FullCombo => "フルコンボ", PlayResult.Clear => "クリア", _ => "クリア失敗",
        };
        DrawTag(result, Detail.X + Detail.Width - 36, y + 22, data.Result is PlayResult.FullCombo or PlayResult.DondaFullCombo);
        y += Phone ? 108 : 100;

        // 良・可・不可／連打・最大コンボ
        float cell = (width - 24) / 3;
        DrawCount("良", data.Good, new(x, y, cell, cellHeight), Light ? new Color(160, 96, 0, 255) : new Color(255, 201, 60, 255));
        DrawCount("可", data.Ok, new(x + cell + 12, y, cell, cellHeight), Gui.TextColor);
        DrawCount("不可", data.Bad, new(x + (cell + 12) * 2, y, cell, cellHeight), Light ? new Color(40, 84, 190, 255) : new Color(140, 180, 255, 255));
        y += cellHeight + 12;
        float half = (width - 12) / 2;
        DrawCount("最大コンボ", data.MaxCombo, new(x, y, half, cellHeight), Gui.SubTextColor);
        DrawCount("連打数", data.Roll, new(x + half + 12, y, half, cellHeight), Gui.SubTextColor);
        y += cellHeight + (Phone ? 14 : 20);

        FontManager.Draw("演奏オプション", x, y, Phone ? 26 : 20, Gui.SubTextColor);
        // 札はスキンの絵（演奏画面・リザルトと同じ）。12/30 たけらい「演奏オプションだけは素材使お」
        if (optionsOf != data) (optionsOf, options) = (data, data.Options());
        if (OptionBadges.DrawGrid(options!, x, y + (Phone ? 38 : 32), 1.5f, int.MaxValue) == 0) FontManager.Draw("なし", x, y + (Phone ? 38 : 32), Phone ? 32 : 24, Gui.TextColor);

        float bottom = Detail.Y + Detail.Height - (Phone ? 26 : 36), low = Phone ? 92 : 66, big = Phone ? 104 : 78, text = Phone ? 34 : 24;
        bool canVideo = Video.VideoQueue.Available;
        float play = canVideo ? width * 0.6f : width;
        if (Gui.PrimaryButton(new(x, bottom - low - 14 - big, play, big), "再生する", Phone ? 42 : 32)) Play();
        if (canVideo && Gui.Button(new(x + play + 12, bottom - low - 14 - big, width - play - 12, big), VideoButtonText(data), Phone ? 36 : 28)) MakeVideo();
        if (Gui.Button(new(x, bottom - low, half, low), data.Protected ? "ロックを解除" : "ロックする", text)) ToggleProtect();
        if (Gui.Button(new(x + half + 12, bottom - low, half, low), "削除", text)) AskDelete();
    }

    private static void DrawCount(string name, int value, Rectangle area, Color color)
    {
        SmoothShapes.Rectangle(area, 12, Gui.BoxColor);
        FontManager.Draw(name, area.X + 18, area.Y + 12, Phone ? 28 : 20, color);
        FontManager.Draw(value.ToString(), area.X + 18, area.Y + (Phone ? 50 : 42), Phone ? 44 : 32, Gui.TextColor);
    }

    private static string DateText(DateTime time) => time.ToString(time.Year == DateTime.Now.Year ? "M月d日 H:mm" : "yyyy年M月d日 H:mm");

    private void DrawFooter()
    {
        if (Phone) return;   // 下の帯をやめて、その分、一覧と右の板を大きくする
        Raylib.DrawRectangleRec(new(0, FooterTop, Screen.Width, Screen.Height - FooterTop), Gui.PanelColor);
        FontManager.Draw(picking ? "ドン・Enter：選ぶ・外す　Shift＋クリック：まとめて選ぶ　Ctrl＋A：すべて　F2：ロック　Delete：削除　Esc：選択を終わる"
            : $"カッ・↑↓：選ぶ　←→：絞り込み　ドン・Enter：再生　F2：ロック　{(Video.VideoQueue.Available ? "F3：動画にする　" : "")}F4：複数選択　Delete：削除　Esc：戻る", 64, FooterTop + 23, 22, Gui.SubTextColor);
        string note = $"新しい{ReplayStore.KeepCount}件を自動で保存。ロック中と自己ベストは消えません";
        FontManager.Draw(note, 1856 - FontManager.Measure(note, 20).X, FooterTop + 25, 20, Gui.MutedTextColor);
    }

    private void DrawConfirm()
    {
        if (!picking && Current == null) return;
        var (question, about) = picking ? PickedQuestion() : ("このリプレイを削除しますか？", $"{Current!.Data.Title}　{DateText(Current.Data.PlayedAt)}");
        Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, new Color(0, 0, 0, 150));
        Gui.SetClip(Dialog);
        UiTheme.FillPanel(Dialog, 22);
        SmoothShapes.Border(Dialog, 22, 1.5f, Gui.BorderColor);
        Gui.DrawCentered(question, new(Dialog.X, Dialog.Y + (Phone ? 50 : 36), Dialog.Width, 48), Phone ? 48 : 34, Gui.TextColor);
        Gui.DrawCentered(Fit(about, Dialog.Width - 100, Phone ? 34 : 24), new(Dialog.X, Dialog.Y + (Phone ? 134 : 96), Dialog.Width, 36), Phone ? 34 : 24, Gui.SubTextColor);
        Gui.DrawCentered(RecycleBin.Available ? "ごみ箱に移動します。スコアの記録は消えません" : "元に戻せません。スコアの記録は消えません",
            new(Dialog.X, Dialog.Y + (Phone ? 196 : 138), Dialog.Width, 36), Phone ? 30 : 22, Gui.MutedTextColor);
        Rectangle cancel = Phone ? new(Dialog.X + 60, Dialog.Y + 310, 470, 112) : new(Dialog.X + 60, Dialog.Y + 212, 330, 70);
        Rectangle delete = Phone ? new(Dialog.X + 570, Dialog.Y + 310, 470, 112) : new(Dialog.X + 410, Dialog.Y + 212, 330, 70);
        float text = Phone ? 36 : 26;
        bool no = confirmDelete ? Gui.Button(cancel, "キャンセル", text) : Gui.PrimaryButton(cancel, "キャンセル", text);
        bool yes = confirmDelete ? Gui.PrimaryButton(delete, "削除する", text) : Gui.Button(delete, "削除する", text);
        Gui.ResetClip();
        if (no || yes) FinishConfirm(yes);
    }

    // 幅に入るまで後ろを切って「…」を付ける
    private static string Fit(string text, float width, float size)
    {
        if (FontManager.Measure(text, size).X <= width) return text;
        int[] at = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        for (int i = at.Length - 1; i > 0; i--)
            if (text[..at[i]] + "…" is var cut && FontManager.Measure(cut, size).X <= width) return cut;
        return "…";
    }
}
