using System.Diagnostics;
using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Manage;
using TakeTaikoSimulator.Platform;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Overlays;

// 曲・スキンの管理画面（12/28。見本：claude.ai の「管理画面」。設定の「曲」「スキン」から開く）
//   たけらい「もっとちゃんとした管理画面がいいかも」「スキンと曲は別々がいいかな、各設定の一覧のところに追加って感じ」
//   設定（SettingsOverlay）の上に全画面で重ねる。閉じると設定に戻る。ファイルを動かす中身は Manage/Library.cs
//   調べる・動かすのは裏の流れでするので、画面は止まらない。終わるまで、ほかの操作は受け付けない
public sealed class ManageOverlay
{
    private const float HeaderBottom = 92, FooterTop = 984, LeftWidth = 322, RightX = 1508;
    private const float ListX = LeftWidth + 26, ListRight = RightX - 26, ListTop = 306, HeadHeight = 48, RowHeight = 56;
    private static readonly Rectangle SearchBox = new(ListX + 62, 236, 640, 52);
    private static Rectangle SearchInner => new(ListX + 80, TextField.CenterY(SearchBox, 24), 604, 34);
    private static readonly Rectangle NoClick = new(0, 0, 0, 0);

    // 状態の名前・説明・色（札の地と字、左の一覧の丸）
    private static (string Name, string Why, Color Chip, Color Ink, Color Dot) Look(ItemState state) => state switch
    {
        ItemState.Only => ("未追加", "使用中のフォルダにないため、ゲームに表示されていません。使用中のフォルダに移動すると表示されます。", Hex(0x6d2038), Hex(0xffd5dd), Hex(0xff8fa6)),
        ItemState.Duplicate => ("重複", "両方のフォルダに同じ内容のデータがあります。未使用のフォルダにあるデータは削除できます。", Hex(0x5b4a12), Hex(0xffe79a), Hex(0xffd84f)),
        ItemState.Different => ("内容が異なる", "名前は同じですが、内容が異なります。「重複をすべて選択」の対象には含まれません。", Hex(0x1e4666), Hex(0xc4e4ff), Hex(0x7cc4ff)),
        ItemState.Broken => ("読み込みエラー", "必要なファイルが見つからないか、読み込めません。", Hex(0x6a3a14), Hex(0xffdcb8), Hex(0xffab5e)),
        ItemState.Standard => ("標準スキン", "TakeTaiko に付属しているスキンです。ほかのスキンを読み込めない場合に使用するため、削除できません。", Hex(0x24492f), Hex(0xc3f2cf), Hex(0x7fdc98)),
        _ => ("使用中", "使用中のフォルダに保存されています。対応は必要ありません。", Hex(0x24492f), Hex(0xc3f2cf), Hex(0x7fdc98)),
    };
    private static readonly ItemState[] FilterStates = [ItemState.Only, ItemState.Duplicate, ItemState.Different, ItemState.Broken, ItemState.Used];
    private static readonly string[] SortNames = ["対応が必要な順", "名前順", "サイズの大きい順"];
    private static Color Hex(int rgb) => new(rgb >> 16, rgb >> 8 & 255, rgb & 255, 255);
    private static Color Success => UiTheme.P.Success;
    private static Color Error => UiTheme.P.Error;

    public bool IsOpen { get; private set; }
    // 字を打っている間は、F1 やスクショのキーを使わない
    public bool IsTyping => IsOpen && searching;

    // 設定の側でしてもらうこと（SettingsOverlay が受け取る）
    public bool PickFolderRequested;
    public string? UseSkinRequested;
    public SongEntry? ShowSongRequested;

    private bool songs = true;
    public bool ShowsSongs => songs;
    private Library? library;
    private List<ManageItem> shown = new();
    private readonly HashSet<string> selected = new();
    private readonly TextInputBuffer search = new();
    private string searched = "";
    private bool searching;
    private ItemState? filter;
    private int sort;
    private string currentId = "";
    private float scroll, scrollTarget, grab = -1;
    private string message = "";
    private Color messageColor;

    private Task<Library>? scanning;
    private Task<Library.Done>? working;
    private CancellationTokenSource? cancel;
    private int progress, progressTotal;
    private string workName = "";
    private bool undoing;
    private Library.Done? last;       // ［元に戻す］でたどるもの
    private bool lastSongs;
    private bool Busy => scanning != null || working != null;

    private enum Dialog { None, Trash, Problems, Compare }
    private Dialog dialog;
    private List<ManageItem> asked = new();
    private List<string> problems = new();
    private Task<List<(string Name, string Used, string Old)>>? comparing;
    private int openFrames;           // 開いたときのクリックを、中のボタンに使わない

    private readonly SongPreview preview = new();
    private string? previewTja;
    private readonly SkinPreview skinPreview = new();
    private string? previewSkin;
    // 試聴している間は、メニューの曲を消す（Audio/MenuBgm.cs が見る）
    public static bool Previewing { get; private set; }

    public void Open(bool songs)
    {
        IsOpen = true;
        openFrames = 2;
        dialog = Dialog.None;
        last = null;
        Switch(songs);
    }

    public void Close()
    {
        if (working != null) { Say("処理が完了するまでお待ちください", Gui.TextColor); return; }
        IsOpen = false;
        StopPreview();
        cancel?.Cancel();
        scanning = null;
        library = null;
        shown = new();
        searching = false;
        Gui.Reset();
    }

    // ルームの演奏が始まったときなど。ファイルを動かしている途中なら、裏で最後までやらせる
    public void ForceClose()
    {
        if (!IsOpen) return;
        working?.ContinueWith(_ => SongList.RequestScan());   // 終わったら、選曲画面の一覧に反映する
        working = null;
        Close();
    }

    private void Switch(bool toSongs)
    {
        songs = toSongs;
        selected.Clear();
        filter = null;
        search.Reset("");
        searched = currentId = "";
        searching = false;
        StopPreview();
        Rescan("項目を選択すると、まとめて移動や削除ができます", Gui.TextColor);
    }

    public void Rescan(string then, Color color)
    {
        Say(then, color);
        cancel?.Cancel();
        CancellationTokenSource own = cancel = new();
        progress = progressTotal = 0;
        library = null;
        shown = new();
        scroll = scrollTarget = 0;
        bool forSongs = songs;
        string used = songs ? SongList.SongsFolder : ConfigManager.Skin.GetSkinsFolderPath(), old = DataPaths.Data(songs ? "Songs" : "Skins");
        scanning = Task.Run(() => Library.Scan(forSongs, used, old, n => { if (!own.IsCancellationRequested) Volatile.Write(ref progress, n); }, own.Token));
    }

    public void Say(string text, Color color) => (message, messageColor) = (text, color);

    // ===== 更新 =====

    public void Update(float dt)
    {
        if (openFrames > 0) openFrames--;
        preview.Request(previewTja, previewTja != null);
        preview.Update(dt);
        Previewing = previewTja != null && preview.HasPlaybackRequest;

        if (scanning is { IsCompleted: true } scan)
        {
            scanning = null;
            if (scan.IsCompletedSuccessfully) { library = scan.Result; Refresh(); }
            else if (scan.IsFaulted)
            {
                Console.WriteLine($"[管理] 一覧を作れませんでした: {scan.Exception}");
                Say("フォルダを読み込めませんでした", Error);
            }
        }
        if (working is { IsCompleted: true } work) { working = null; Finish(work); }

        if (dialog != Dialog.None)
        {
            if (InputManager.IsBackPressed()) CloseDialog();
            return;
        }
        if (searching)
        {
            TextField.Type(search, 60, SearchBox, SearchInner, 24);
            if (InputManager.IsBackPressed()) { if (!WindowsIme.IsComposing) searching = false; return; }
            if (TextField.Enter && !WindowsIme.IsComposing) searching = false;
            if (search.Text != searched) { searched = search.Text; Refresh(); }
            return;
        }
        if (!InputManager.IsBackPressed()) return;
        if (Gui.IsPopupOpen) Gui.ClosePopup();
        else Close();
    }

    private void Finish(Task<Library.Done> work)
    {
        if (!work.IsCompletedSuccessfully)
        {
            Console.WriteLine($"[管理] 途中で止まりました: {work.Exception}");
            Rescan("処理を完了できませんでした", Error);
            return;
        }
        Library.Done done = work.Result;
        problems = done.Problems;
        bool wasUndo = undoing;
        if (wasUndo) last = done.Left;   // 戻せなかった分は、もう一度押せる
        else if (!done.Empty) (last, lastSongs) = (done, songs);
        selected.Clear();
        string text = wasUndo ? (problems.Count == 0 ? "元に戻しました" : "一部を元に戻せませんでした")
            : done.Count == 0 ? $"{workName}できませんでした"
            : $"{done.Count}{Unit}を{workName}しました" + (problems.Count > 0 ? $"（{problems.Count}件は{workName}できませんでした）" : "");
        if (problems.Count > 0) dialog = Dialog.Problems;
        if (songs && (wasUndo || done.Count > 0)) SongList.RequestScan();   // 選曲画面にも反映する
        Rescan(text, problems.Count > 0 ? Error : Success);
    }

    private string Unit => songs ? "曲" : "個";
    private string Noun => songs ? "曲" : "スキン";

    // 絞り込み・検索・並べ替えをやり直す
    private void Refresh()
    {
        if (library == null) return;
        string query = SongSearch.Normalize(search.Text);
        IEnumerable<ManageItem> list = library.Items.Where(i => Matches(i, filter) && SongSearch.Matches(i.SearchKey, query));
        shown = (sort switch
        {
            1 => list.OrderBy(i => i.Name, StringComparer.CurrentCulture),
            2 => list.OrderByDescending(i => i.Size),
            _ => list.OrderBy(i => i.State),
        }).ToList();
        if (shown.All(i => i.Id != currentId)) currentId = shown.FirstOrDefault()?.Id ?? "";
        scrollTarget = Math.Clamp(scrollTarget, 0, MaxScroll);
    }
    private static bool Matches(ManageItem item, ItemState? state) => state == null || item.State == state || state == ItemState.Used && item.State == ItemState.Standard;
    private float ListBottom => FooterTop;
    private float MaxScroll => Math.Max(0, shown.Count * RowHeight - (ListBottom - ListTop - HeadHeight));
    private ManageItem? Current => shown.FirstOrDefault(i => i.Id == currentId);
    private List<ManageItem> Selected => library?.Items.Where(i => i.State != ItemState.Standard && selected.Contains(i.Id)).ToList() ?? new();

    // ===== 操作 =====

    private void Work(string name, int total, Func<Action<int>, Library.Done> action, bool undo = false)
    {
        StopPreview();   // 試聴している曲はファイルを開いたままなので、先に放す
        (workName, progress, progressTotal, undoing) = (name, 0, total, undo);
        running = working = Task.Run(() => action(n => Volatile.Write(ref progress, n)));
    }

    // ゲームを終わるとき：動かしている途中のファイルがあれば、終わるまで待つ（Game が、窓を閉じたあとに呼ぶ）
    private static Task? running;
    public static void WaitForWork()
    {
        try { running?.Wait(); }
        catch (AggregateException ex) { Console.WriteLine($"[管理] 途中で止まりました: {ex.InnerException?.Message}"); }
    }

    private void Move(List<ManageItem> items)
    {
        List<ManageItem> target = items.Where(i => i.State == ItemState.Only).ToList();
        if (items.Count == 0) Say($"移動する{Noun}を選択してください", Error);
        else if (target.Count == 0) Say($"移動できるのは「未追加」の{Noun}のみです", Error);
        else { Library own = library!; Work("移動", target.Count, p => own.Move(target, p)); }
    }

    private void AskTrash(List<ManageItem> items)
    {
        if (!RecycleBin.Available) Say("この OS ではごみ箱を使用できません", Error);
        else if (items.Count == 0) Say($"ごみ箱に移動する{Noun}を選択してください", Error);
        else { asked = items; dialog = Dialog.Trash; Gui.Reset(); }
    }

    private void Undo()
    {
        if (last is not { } done) return;
        songs = lastSongs;
        string? skin = songs ? null : SkinManager.CurrentPath;
        Work("元に戻", done.Moved.Count + done.Trashed.Count, p => Library.Undo(done, skin, p), undo: true);
    }

    private void CloseDialog()
    {
        dialog = Dialog.None;
        comparing = null;
        Gui.Reset();
    }

    private void StopPreview()
    {
        previewTja = previewSkin = null;
        preview.Request(null, false);
        skinPreview.Unload();
        Previewing = false;
    }

    private void OpenFolder(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) { Say("フォルダが見つかりません", Error); return; }
            using (Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true })) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.WriteLine($"[管理] {folder} を開けませんでした: {ex.Message}");
            Say("フォルダを開けませんでした", Error);
        }
    }

    // ===== 描画 =====

    public void Draw()
    {
        Dialog shownDialog = dialog;   // 描いている途中で開いたダイアログは、次のフレームから
        UiTheme.FillBackground(new(0, 0, 1920, 1080));
        BackMotion.Draw();
        bool locked = shownDialog != Dialog.None || Busy || openFrames > 0;
        if (locked) Gui.SetClip(NoClick);
        DrawLeft();
        DrawCenter(locked);
        DrawRight();
        DrawFooter();
        Gui.ResetClip();
        if (shownDialog != Dialog.None || openFrames > 0) Gui.SetClip(NoClick);
        DrawHeader();   // 調べている間も、閉じる・切り替えはできる
        Gui.ResetClip();
        if (working != null) DrawProgress();
        if (shownDialog != Dialog.None) DrawDialog(shownDialog);
        else if (!locked) Gui.DrawPopups();
    }

    private void DrawHeader()
    {
        FontManager.Draw("管理", 34, 24, 36, Gui.TextColor);
        if (Tab(new(154, 18, 130, 56), "曲", songs) && !songs && working == null) Switch(true);
        if (Tab(new(292, 18, 160, 56), "スキン", !songs) && songs && working == null) Switch(false);
        if (Gui.Button(new(1650, 20, 170, 52), "再読み込み", 22) && !Busy)
        {
            if (songs) SongList.RequestScan();
            selected.Clear();
            Rescan("再読み込みしました", Success);
        }
        if (Gui.Button(new(1834, 20, 52, 52), "×", 26)) Close();
        Raylib.DrawRectangle(0, (int)HeaderBottom - 1, 1920, 1, Gui.BorderColor);
    }

    private static bool Tab(Rectangle area, string text, bool on) => on ? Gui.PrimaryButton(area, text, 24) : Gui.Button(area, text, 24);

    private void DrawLeft()
    {
        FontManager.Draw("状態で絞り込み", 32, 118, 20, Gui.SubTextColor);
        float y = 156;
        Row(null, "すべて", Gui.TextColor);
        foreach (ItemState state in FilterStates) Row(state, Look(state).Name, Look(state).Dot);

        Rectangle card = new(20, 790, LeftWidth - 40, 172);
        SmoothShapes.Rectangle(card, 14, UiTheme.P.Card);
        List<ManageItem> duplicates = library?.Items.Where(i => i.State == ItemState.Duplicate).ToList() ?? new();
        FontManager.Draw("削減できる容量", card.X + 20, card.Y + 16, 20, Gui.SubTextColor);
        FontManager.Draw(library == null ? "…" : duplicates.Count > 0 ? Library.SizeText(duplicates.Sum(i => i.Size)) : "なし", card.X + 20, card.Y + 44, 38, Gui.TextColor);
        if (Gui.Button(new(card.X + 16, card.Y + 106, card.Width - 32, 50), "重複をすべて選択", 22))
        {
            selected.Clear();
            foreach (ManageItem item in duplicates) selected.Add(item.Id);
            if (duplicates.Count > 0) { filter = ItemState.Duplicate; Refresh(); }
            Say(duplicates.Count > 0 ? "重複をすべて選択しました" : "重複はありません", Gui.TextColor);
        }

        void Row(ItemState? state, string name, Color dot)
        {
            Rectangle area = new(20, y, LeftWidth - 40, 54);
            bool on = filter == state;
            if (on || Gui.IsMouseOver(area)) SmoothShapes.Rectangle(area, 12, on ? Gui.BoxHoverColor : Gui.BoxColor);
            SmoothShapes.Circle(new Vector2(area.X + 22, area.Y + 27), 6, dot);
            FontManager.Draw(name, area.X + 42, area.Y + 14, 23, Gui.TextColor);
            string count = library == null ? "" : library.Items.Count(i => Matches(i, state)).ToString("N0");
            FontManager.Draw(count, area.X + area.Width - 16 - FontManager.Measure(count, 23).X, area.Y + 14, 23, Gui.TextColor);
            if (Gui.Clicked(area)) { filter = state; scroll = scrollTarget = 0; Refresh(); }
            y += 60;
        }
    }

    private void DrawCenter(bool locked)
    {
        // 2つのフォルダ
        string used = library?.UsedRoot ?? (songs ? SongList.SongsFolder : ConfigManager.Skin.GetSkinsFolderPath()), old = DataPaths.Data(songs ? "Songs" : "Skins");
        bool same = Library.SamePath(used, old);
        float half = (ListRight - ListX - 14) / 2;
        Rectangle left = new(ListX, 114, half, 106), right = new(ListX + half + 14, 114, half, 106);
        FolderCard(left, "使用中のフォルダ", Hex(0x7fdc98), used, library == null ? "" : $"{library.UsedCount:N0}{Unit}　{Library.SizeText(library.UsedSize)}", 210);
        if (Gui.Button(new(left.X + half - 200, left.Y + 27, 90, 52), "変更", 22)) PickFolderRequested = true;
        if (Gui.Button(new(left.X + half - 102, left.Y + 27, 86, 52), "開く", 22)) OpenFolder(used);
        FolderCard(right, same ? "TakeTaiko 内のフォルダ" : "TakeTaiko 内のフォルダ（未使用）", Hex(0xffab5e), old,
            library == null ? "" : same ? "使用中のフォルダと同じです" : library.OldCount > 0 ? $"{library.OldCount:N0}{Unit}　{Library.SizeText(library.OldSize)}" : "データはありません", 112);
        if (Gui.Button(new(right.X + half - 102, right.Y + 27, 86, 52), "開く", 22)) OpenFolder(old);

        // 検索・並べ替え
        FontManager.Draw("検索", ListX + 4, 250, 20, Gui.SubTextColor);
        if (searching) Gui.Glow(SearchBox, 10, Gui.AccentColor, 0.6f);
        SmoothShapes.Rectangle(SearchBox, 10, Gui.BoxColor);
        SmoothShapes.Border(SearchBox, 10, 1.5f, searching ? Gui.AccentColor : Gui.BorderColor);
        if (!locked && AppWindow.IsMouseButtonPressed(MouseButton.Left) && !Gui.IsPopupOpen)
        {
            bool inside = Raylib.CheckCollisionPointRec(Screen.GetMousePosition(), SearchBox);
            if (inside && !searching) { while (AppWindow.GetCharPressed() != 0) { } WindowsIme.TakeResultText(); }
            searching = inside;
        }
        TextField.Draw(search, SearchBox, SearchInner, 24, searching, hint: songs ? "曲名・ジャンルで検索" : "スキン名で検索", click: !locked);
        FontManager.Draw("並べ替え", SearchBox.X + SearchBox.Width + 26, 250, 20, Gui.SubTextColor);
        float sortX = SearchBox.X + SearchBox.Width + 118;
        int chosen = Gui.Dropdown("manageSort", new(sortX, SearchBox.Y, ListRight - sortX, 52), SortNames, sort);
        if (chosen != sort) { sort = chosen; scroll = scrollTarget = 0; Refresh(); }

        DrawList(locked);
    }

    private static void FolderCard(Rectangle area, string label, Color color, string folder, string info, float buttons)
    {
        SmoothShapes.Rectangle(area, 14, UiTheme.P.Card);
        FontManager.Draw(label, area.X + 20, area.Y + 12, 19, UiTheme.Current == UiThemeKind.Pink ? Gui.SubTextColor : color);
        FontManager.Draw(FitStart(folder, area.Width - 40 - buttons, 22), area.X + 20, area.Y + 38, 22, Gui.TextColor);
        FontManager.Draw(info, area.X + 20, area.Y + 71, 19, Gui.SubTextColor);
    }

    private static readonly float[] Columns = [0, 60, 432, 660, 850, 962];   // 選択・名前・種類・場所・サイズ・状態

    private void DrawList(bool locked)
    {
        Rectangle area = new(ListX, ListTop, ListRight - ListX, ListBottom - ListTop + 20);
        SmoothShapes.Rectangle(area, 14, UiTheme.P.Card);
        List<ManageItem> can = shown.Where(i => i.State != ItemState.Standard).ToList();
        bool all = can.Count > 0 && can.All(i => selected.Contains(i.Id));
        if (Check(new(ListX + 18, ListTop + 11, 26, 26), all))
            foreach (ManageItem item in can) { if (all) selected.Remove(item.Id); else selected.Add(item.Id); }
        string[] heads = ["", songs ? "曲名" : "スキン名", songs ? "ジャンル" : "内容", "保存場所", "サイズ", "状態"];
        for (int i = 1; i < heads.Length; i++)
            FontManager.Draw(heads[i], ListX + Columns[i] + (i == 4 ? 90 - FontManager.Measure(heads[i], 19).X : 0), ListTop + 13, 19, Gui.SubTextColor);
        Raylib.DrawRectangle((int)ListX, (int)(ListTop + HeadHeight) - 1, (int)area.Width, 1, Gui.BorderColor);

        Rectangle view = new(ListX, ListTop + HeadHeight, area.Width, ListBottom - ListTop - HeadHeight);
        if (scanning != null || library == null || shown.Count == 0)
        {
            string text = scanning != null ? $"フォルダを確認しています…　{Volatile.Read(ref progress):N0}{Unit}" : library == null ? "読み込めませんでした" : "該当する項目はありません";
            Gui.DrawCentered(text, new(view.X, view.Y + 60, view.Width, 60), 24, Gui.SubTextColor);
            return;
        }

        UpdateScroll(view, locked);
        Screen.BeginScissorMode((int)view.X, (int)view.Y, (int)view.Width, (int)view.Height);
        if (!locked) Gui.SetClip(view);
        int first = Math.Max(0, (int)(scroll / RowHeight));
        for (int i = first; i < shown.Count; i++)
        {
            float y = view.Y + i * RowHeight - scroll;
            if (y > view.Y + view.Height) break;
            DrawRow(shown[i], new(view.X, y, view.Width - 16, RowHeight));
        }
        if (!locked) Gui.ResetClip();
        Screen.EndScissorMode();

        if (MaxScroll <= 0) return;
        float thumb = Math.Max(60, view.Height * view.Height / (shown.Count * RowHeight));
        SmoothShapes.Rounded(new(view.X + view.Width - 12, view.Y + 4 + (view.Height - 8 - thumb) * scroll / MaxScroll, 8, thumb), 1f, 8, Gui.AccentColor);
    }

    private void DrawRow(ManageItem item, Rectangle row)
    {
        bool current = item.Id == currentId;
        if (current || Gui.IsMouseOver(row)) Raylib.DrawRectangleRec(row, current ? Gui.WithAlpha(Gui.AccentColor, 0.22f) : Gui.WithAlpha(Gui.BoxHoverColor, 0.7f));
        Raylib.DrawRectangle((int)row.X, (int)(row.Y + row.Height) - 1, (int)row.Width, 1, UiTheme.P.CardLine);
        float y = row.Y + 14;
        if (item.State != ItemState.Standard)
        {
            Rectangle box = new(row.X + 18, row.Y + 15, 26, 26);
            bool on = selected.Contains(item.Id);
            Check(box, on);
            // 四角のまわりも押せるようにする（小さくて押しにくいため）
            if (Gui.Clicked(new(row.X, row.Y, Columns[1] - 4, row.Height)))
            {
                if (on) selected.Remove(item.Id); else selected.Add(item.Id);
                currentId = item.Id;
            }
        }
        FontManager.Draw(FitEnd(item.Name, Columns[2] - Columns[1] - 16, 23), row.X + Columns[1], y - 1, 23, Gui.TextColor);
        FontManager.Draw(FitEnd(item.Kind, Columns[3] - Columns[2] - 14, 20), row.X + Columns[2], y + 1, 20, Gui.SubTextColor);
        string place = item.Old == null ? "使用中のフォルダ" : item.Used == null ? "TakeTaiko 内" : "両方のフォルダ";
        FontManager.Draw(place, row.X + Columns[3], y + 1, 20, Gui.SubTextColor);
        string size = Library.SizeText(item.Size);
        FontManager.Draw(size, row.X + Columns[4] + 90 - FontManager.Measure(size, 20).X, y + 1, 20, Gui.TextColor);
        var look = Look(item.State);
        Rectangle chip = new(row.X + Columns[5], row.Y + 12, FontManager.Measure(look.Name, 18).X + 22, 32);
        SmoothShapes.Rectangle(chip, 8, look.Chip);
        Gui.DrawCentered(look.Name, chip, 18, look.Ink);
        if (Gui.Clicked(new(row.X + Columns[1], row.Y, row.Width - Columns[1], row.Height)) && !current)
        {
            currentId = item.Id;
            StopPreview();
        }
    }

    private static bool Check(Rectangle box, bool on)
    {
        SmoothShapes.Rectangle(box, 6, on ? Gui.AccentColor : Gui.BoxColor);
        SmoothShapes.Border(box, 6, 1.5f, on || Gui.IsMouseOver(box) ? Gui.AccentColor : Gui.MutedTextColor);
        if (on)
        {
            SmoothShapes.Line(new(box.X + 6, box.Y + 13.5f), new(box.X + 11, box.Y + 19), 3, Gui.OnAccentColor);
            SmoothShapes.Line(new(box.X + 11, box.Y + 19), new(box.X + 20, box.Y + 8), 3, Gui.OnAccentColor);
        }
        return Gui.Clicked(box);
    }

    private void UpdateScroll(Rectangle view, bool locked)
    {
        Vector2 mouse = Screen.GetMousePosition();
        Rectangle bar = new(view.X + view.Width - 16, view.Y, 16, view.Height);
        if (!AppWindow.IsMouseButtonDown(MouseButton.Left)) grab = -1;
        if (!locked && !Gui.IsPopupOpen && MaxScroll > 0)
        {
            float thumb = Math.Max(60, view.Height * view.Height / (shown.Count * RowHeight)), travel = view.Height - 8 - thumb;
            if (AppWindow.IsMouseButtonPressed(MouseButton.Left) && Raylib.CheckCollisionPointRec(mouse, bar))
            {
                float top = view.Y + 4 + travel * scroll / MaxScroll;
                grab = mouse.Y >= top && mouse.Y <= top + thumb ? mouse.Y - top : thumb / 2;
            }
            if (grab >= 0) scroll = scrollTarget = Math.Clamp((mouse.Y - view.Y - 4 - grab) / travel, 0, 1) * MaxScroll;
            else if (Raylib.CheckCollisionPointRec(mouse, view)) scrollTarget -= AppWindow.GetMouseWheelMove() * RowHeight * 2;
        }
        scrollTarget = Math.Clamp(scrollTarget, 0, MaxScroll);
        scroll += (scrollTarget - scroll) * Math.Min(1, AppWindow.GetFrameTime() * 18);
        if (Math.Abs(scrollTarget - scroll) < 0.5f) scroll = scrollTarget;
    }

    // ===== 右：選んでいるものの詳しい中身 =====

    private void DrawRight()
    {
        Raylib.DrawRectangle((int)RightX, (int)HeaderBottom, 1, (int)(FooterTop - HeaderBottom), Gui.BorderColor);
        if (Current is not { } item) return;
        float x = RightX + 26, width = 1920 - x - 26, y = 114;
        FontManager.Draw(FitEnd(item.Kind, width, 20), x, y, 20, Gui.SubTextColor);
        y += 28;
        y += DrawLines(item.Name, x, y, width, 30, 40, 3, Gui.TextColor);
        if (item.Shown.Subtitle.Length > 0) { FontManager.Draw(FitEnd(item.Shown.Subtitle, width, 20), x, y + 2, 20, Gui.SubTextColor); y += 30; }
        y += 14;

        var look = Look(item.State);
        List<string> why = SettingTexts.Wrap(look.Why, width - 36, 19);
        Rectangle box = new(x, y, width, 56 + why.Count * 28);
        SmoothShapes.Rectangle(box, 14, look.Chip);
        FontManager.Draw(look.Name, x + 18, y + 12, 22, look.Ink);
        for (int i = 0; i < why.Count; i++) FontManager.Draw(why[i], x + 18, y + 44 + i * 28, 19, look.Ink);
        y += box.Height + 16;

        float tagX = x;
        foreach (string tag in item.Shown.Tags)
        {
            float w = FontManager.Measure(tag, 19).X + 22;
            if (tagX > x && tagX + w > x + width) { tagX = x; y += 42; }
            SmoothShapes.Rectangle(new(tagX, y, w, 34), 8, Gui.BoxHoverColor);
            Gui.DrawCentered(tag, new(tagX, y, w, 34), 19, Gui.TextColor);
            tagX += w + 8;
        }
        if (item.Shown.Tags.Count > 0) y += 50;

        bool same = library!.SameRoot;
        foreach (string line in same
            ? [$"更新日：{item.Shown.Date:yyyy/MM/dd}", $"場所：{item.Target.Relative}"]
            : new[] { $"使用中のフォルダ：{(item.Used != null ? "あり" : "なし")}", $"TakeTaiko 内のフォルダ：{(item.Old != null ? "あり" : "なし")}", $"更新日：{item.Shown.Date:yyyy/MM/dd}", $"場所：{item.Target.Relative}" })
        {
            FontManager.Draw(FitEnd(line, width, 20), x, y, 20, Gui.SubTextColor);
            y += 30;
        }

        if (!songs && previewSkin == item.Target.Folder)
        {
            Rectangle area = new(x, 984 - 26 - 62 * 3 - 12 - 90, width, 84);
            SmoothShapes.Rectangle(area, 12, Gui.BackgroundColor);
            if (!skinPreview.Draw(area)) Gui.DrawCentered("画像を読み込めませんでした", area, 20, Error);
        }

        // ボタン（下から3つ）
        float bottom = 984 - 26;
        if (Gui.Button(new(x, bottom - 54, width, 54), OperatingSystem.IsWindows() ? "エクスプローラーで開く" : "フォルダを開く", 22)) OpenFolder(item.Target.Folder);
        bool playing = previewTja == item.Target.Tja && previewTja != null;
        string tryText = songs ? (playing ? "試聴を停止" : "試聴する") : previewSkin == item.Target.Folder ? "プレビューを閉じる" : "プレビューを表示";
        if (Gui.Button(new(x, bottom - 118, width, 54), tryText, 22)) Try(item, playing);
        var (text, action) = MainAction(item);
        if (Gui.PrimaryButton(new(x, bottom - 184, width, 58), text, 23)) action();
    }

    private void Try(ManageItem item, bool playing)
    {
        if (!songs)
        {
            bool close = previewSkin == item.Target.Folder;
            previewSkin = close ? null : item.Target.Folder;
            if (close) skinPreview.Unload(); else skinPreview.Load(previewSkin);
        }
        else if (playing) StopPreview();
        else if (!AudioManager.IsAvailable) Say("音声を使用できないため、試聴できません", Error);
        else if (item.Target.Broken.Length > 0) Say("読み込みエラーのため、試聴できません", Error);
        else previewTja = item.Target.Tja;
    }

    private (string Text, Action Do) MainAction(ManageItem item)
    {
        void Use()
        {
            if (Library.SamePath(item.Shown.Folder, SkinManager.CurrentPath)) Say("現在使用しているスキンです", Gui.TextColor);
            else if (item.Used == null) Say("使用中のフォルダにないスキンは選択できません", Error);
            else UseSkinRequested = item.Name;
        }
        return item.State switch
        {
            ItemState.Only => ("使用中のフォルダに移動", () => Move([item])),
            ItemState.Duplicate => ("重複データをごみ箱に移動", () => AskTrash([item])),
            ItemState.Different => ("内容の違いを確認", () =>
            {
                asked = [item];
                (ItemCopy used, ItemCopy old) = (item.Used!, item.Old!);
                comparing = Task.Run(() => Library.Compare(used, old));
                dialog = Dialog.Compare;
                Gui.Reset();
            }),
            ItemState.Broken => ("ごみ箱に移動", () => AskTrash([item])),
            _ when songs => ("選曲画面で表示", () =>
            {
                SongEntry? song = SongList.Categories.SelectMany(c => c.Songs).FirstOrDefault(s => Library.SamePath(s.TjaPath, item.Shown.Tja));
                if (song == null) Say("曲の一覧を読み込んでいます。しばらくしてからお試しください", Error);
                else ShowSongRequested = song;
            }),
            _ => ("このスキンを使用する", Use),
        };
    }

    // ===== 下：まとめて操作 =====

    private void DrawFooter()
    {
        UiTheme.FillBackgroundPart(new(0, 0, 1920, 1080), new(0, FooterTop, 1920, 1080 - FooterTop));   // 一覧の下の角を隠す
        Raylib.DrawRectangle(0, (int)FooterTop, 1920, 1, Gui.BorderColor);
        List<ManageItem> chosen = Selected;
        float x = 34;
        if (chosen.Count > 0)
        {
            string count = $"{chosen.Count:N0}{Unit}を選択中　{Library.SizeText(chosen.Sum(i => i.Size))}";
            FontManager.Draw(count, x, FooterTop + 34, 24, Gui.TextColor);
            x += FontManager.Measure(count, 24).X + 34;
        }
        float buttons = last != null ? 1130 : 1310;
        FontManager.Draw(FitEnd(message, buttons - x - 20, 22), x, FooterTop + 36, 22, messageColor);
        if (last != null && Gui.Button(new(1130, FooterTop + 20, 168, 56), "元に戻す", 23)) Undo();
        if (Gui.Button(new(1310, FooterTop + 20, 320, 56), "使用中のフォルダに移動", 23)) Move(chosen);
        if (Gui.PrimaryButton(new(1642, FooterTop + 20, 244, 56), "ごみ箱に移動", 23)) AskTrash(chosen);
    }

    // ===== ダイアログ =====

    private void DrawProgress()
    {
        Rectangle panel = Panel(760, 220);
        int now = Volatile.Read(ref progress);
        FontManager.Draw(undoing ? "元に戻しています…" : $"{workName}しています…", panel.X + 44, panel.Y + 40, 30, Gui.TextColor);
        string count = $"{now:N0} / {progressTotal:N0}";
        FontManager.Draw(count, panel.X + panel.Width - 44 - FontManager.Measure(count, 24).X, panel.Y + 45, 24, Gui.SubTextColor);
        Rectangle bar = new(panel.X + 44, panel.Y + 104, panel.Width - 88, 14);
        SmoothShapes.Rounded(bar, 1, 8, Gui.TrackColor);
        if (progressTotal > 0 && now > 0) SmoothShapes.Rounded(new(bar.X, bar.Y, Math.Max(14, bar.Width * Math.Min(1, now / (float)progressTotal)), 14), 1, 8, Gui.AccentColor);
        FontManager.Draw("完了するまで、TakeTaiko を終了しないでください", panel.X + 44, panel.Y + 148, 22, Gui.SubTextColor);
    }

    private static Rectangle Panel(float width, float height)
    {
        Raylib.DrawRectangle(0, 0, 1920, 1080, new Color(0, 0, 0, 175));
        Rectangle panel = new((1920 - width) / 2, (1080 - height) / 2, width, height);
        UiTheme.FillPanel(panel, 20);
        SmoothShapes.Border(panel, 20, 1.5f, Gui.BorderColor);
        return panel;
    }

    private void DrawDialog(Dialog kind)
    {
        if (kind == Dialog.Trash) { DrawTrashDialog(); return; }
        bool compare = kind == Dialog.Compare;
        List<(string Name, string Used, string Old)>? rows = compare && comparing is { IsCompletedSuccessfully: true } ? comparing.Result : null;
        const int Most = 10;
        int count = compare ? rows?.Count ?? 1 : problems.Count, lines = Math.Min(count, Most) + (count > Most ? 1 : 0);
        Rectangle panel = Panel(1240, (compare ? 270 : 220) + Math.Max(1, lines) * 40);
        FontManager.Draw(compare ? "内容の違い" : "処理できなかった項目", panel.X + 44, panel.Y + 34, 32, Gui.TextColor);
        float y = panel.Y + 92, inner = panel.Width - 88;
        if (compare)
        {
            FontManager.Draw(FitEnd(asked[0].Name, inner, 23), panel.X + 44, y, 23, Gui.SubTextColor);
            y += 42;
            string wait = comparing is { IsFaulted: true } ? "ファイルを読み込めませんでした" : "ファイルを確認しています…";
            if (rows == null) FontManager.Draw(wait, panel.X + 44, y, 22, Gui.TextColor);
            else if (rows.Count == 0) FontManager.Draw("ファイルの内容は同じです。保存されているジャンルなどが異なります", panel.X + 44, y, 22, Gui.TextColor);
            else
            {
                FontManager.Draw("使用中のフォルダ", panel.X + 484, y, 20, Gui.SubTextColor);
                FontManager.Draw("TakeTaiko 内のフォルダ", panel.X + 844, y, 20, Gui.SubTextColor);
                y += 34;
                foreach (var (name, used, old) in rows.Take(Most))
                {
                    FontManager.Draw(FitStart(name, 420, 21), panel.X + 44, y, 21, Gui.TextColor);
                    FontManager.Draw(used, panel.X + 484, y, 21, used == "なし" ? Error : Gui.TextColor);
                    FontManager.Draw(old, panel.X + 844, y, 21, old == "なし" ? Error : Gui.TextColor);
                    y += 40;
                }
            }
        }
        else
            foreach (string line in problems.Take(Most)) { FontManager.Draw(FitEnd(line, inner, 22), panel.X + 44, y, 22, Gui.TextColor); y += 40; }
        if (count > Most) FontManager.Draw($"ほか {count - Most} 件", panel.X + 44, y, 21, Gui.SubTextColor);

        float bottom = panel.Y + panel.Height - 84;
        if (Gui.PrimaryButton(new(panel.X + panel.Width - 244, bottom, 200, 56), "閉じる", 24)) CloseDialog();
        if (compare && rows != null && Gui.Button(new(panel.X + 44, bottom, 460, 56), "未使用のフォルダのデータをごみ箱に移動", 22)) { CloseDialog(); AskTrash([asked[0]]); }
    }

    private void DrawTrashDialog()
    {
        int Count(params ItemState[] states) => asked.Count(i => states.Contains(i.State));
        List<(string Text, Color Color)> lines = new();
        if (Count(ItemState.Duplicate) is > 0 and int dup) lines.Add(($"重複 {dup:N0} 件：未使用のフォルダにあるデータのみ移動します。ゲームには引き続き表示されます。", Gui.TextColor));
        if (Count(ItemState.Different) is > 0 and int diff) lines.Add(($"内容が異なる {diff:N0} 件：未使用のフォルダにある、内容の異なるデータを移動します。", Gui.TextColor));
        if (Count(ItemState.Only, ItemState.Used, ItemState.Broken) is > 0 and int only) lines.Add(($"ほかにコピーがない {only:N0} 件：ゲームに表示されなくなります。", Error));
        lines.Add(("完全には削除されません。ごみ箱から元に戻せます。演奏記録とお気に入りは保持されます。", Gui.SubTextColor));
        float inner = 920 - 88, height = 180 + lines.Sum(l => SettingTexts.Wrap(l.Text, inner, 23).Count * 34 + 12);
        Rectangle panel = Panel(920, height);
        FontManager.Draw($"{asked.Count:N0}{Unit}（{Library.SizeText(asked.Sum(i => i.Size))}）をごみ箱に移動しますか？", panel.X + 44, panel.Y + 34, 30, Gui.TextColor);
        float y = panel.Y + 92;
        foreach (var (text, color) in lines) y += SettingTexts.DrawWrapped(text, panel.X + 44, y, inner, 23, color, 34) + 12;
        float bottom = panel.Y + panel.Height - 80;
        if (Gui.Button(new(panel.X + panel.Width - 504, bottom, 200, 56), "キャンセル", 24)) CloseDialog();
        if (Gui.PrimaryButton(new(panel.X + panel.Width - 288, bottom, 244, 56), "ごみ箱に移動", 24))
        {
            List<ManageItem> target = asked;
            Library own = library!;
            string? skin = SkinManager.CurrentPath;
            CloseDialog();
            Work("ごみ箱に移動", target.Count, p => own.Trash(target, skin, p));
        }
    }

    // ===== 文字の部品 =====

    private static float DrawLines(string text, float x, float y, float width, float size, float line, int most, Color color)
    {
        List<string> lines = SettingTexts.Wrap(text, width, size);
        for (int i = 0; i < Math.Min(most, lines.Count); i++)
            FontManager.Draw(i == most - 1 && lines.Count > most ? FitEnd(lines[i] + "…", width, size) : lines[i], x, y + i * line, size, color);
        return Math.Min(most, lines.Count) * line;
    }

    private static readonly Dictionary<(string, float, float, bool), string> fitted = new();
    private static string FitEnd(string text, float width, float size) => Fit(text, width, size, false);
    private static string FitStart(string text, float width, float size) => Fit(text, width, size, true);
    private static string Fit(string text, float width, float size, bool keepEnd)
    {
        if (fitted.TryGetValue((text, width, size, keepEnd), out string? known)) return known;
        if (fitted.Count > 2000) fitted.Clear();
        string cut = text;
        while (cut.Length > 1 && FontManager.Measure(cut == text ? cut : cut + "…", size).X > width)
        {
            int n = keepEnd ? char.IsHighSurrogate(cut[0]) ? 2 : 1 : char.IsLowSurrogate(cut[^1]) ? 2 : 1;
            cut = keepEnd ? cut[n..] : cut[..^n];
        }
        return fitted[(text, width, size, keepEnd)] = cut == text ? text : keepEnd ? "…" + cut : cut + "…";
    }
}
