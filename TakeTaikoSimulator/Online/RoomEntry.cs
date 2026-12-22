using System.Globalization;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Online;

// 公開ルームの一覧の1つ（State：0 曲を選んでいる・1 準備中・2 演奏中）
internal sealed record PublicRoom(string Id, int Count, int Max, int State, string Name);

// ルームに入る前の画面（12/22 たけらい「入り口、ルーム作成、はオッケー」。シンプルスタイル）
//   入口（作る・ID で参加・公開ルームの一覧）・ルームを作る・合言葉を入れる・1対1対戦
//   見本にあってまだ動かないもの：LAN と段位道場は「準備中」の札で出す。観戦・背景の動画の設定は、できてから足す
internal sealed partial class RoomPanel
{
    static readonly Rectangle Dialog = new(420, 110, 1080, 870), SmallDialog = new(420, 250, 1080, 560);

    // 文字を打つ欄の場所（hidden：合言葉の欄）。描く所と、日本語入力の候補を出す所で使う
    Rectangle FieldArea(bool hidden) => page switch
    {
        Page.Home => new(104, 700, 556, 70),
        Page.Create => hidden ? new(600, 826, 850, 56) : new(470, 482, 980, 62),
        _ => hidden ? new(470, 560, 980, 62) : new(470, 410, 980, 62),
    };

    void Paste()
    {
        string text = (Raylib.GetClipboardText_() ?? "").Trim();
        if (text.Length is 0 or > MaxCode || text.Any(char.IsControl)) return;
        if (secret) password.Insert(text, 32);
        else if (page == Page.Create) input.Insert(text, 24);
        else input.Reset(text);   // ルーム ID・招待コードは、丸ごと入れかえる
    }

    // ===== 文字を打つ欄（ルーム名・ID・合言葉・チャットで同じもの。12/22 たけらい「IME対応してー」） =====
    //   カーソルの場所に入る・変換中の字は色と下線で見分ける・長いときはカーソルが見えるところまで左へ送る

    const float EntryTextSize = 28f;
    static Rectangle Inner(Rectangle area) => new(area.X + 28, area.Y + (area.Height - EntryTextSize * 1.35f) / 2, area.Width - 56, EntryTextSize * 1.35f);

    // 合言葉は、1文字を●1つにして見せる
    static string Shown(string text, bool hidden) => hidden ? new string('●', new StringInfo(text).LengthInTextElements) : text;

    // 欄の左はしからカーソルまでの幅（変換中なら、変換の中のカーソルまで）
    static float CaretX(TextInputBuffer field, float size, bool hidden)
    {
        string composition = WindowsIme.CompositionText;
        int cursor = Math.Clamp(WindowsIme.CompositionCursor, 0, composition.Length);
        if (cursor > 0 && cursor < composition.Length && char.IsLowSurrogate(composition[cursor])) cursor--;
        return FontManager.Measure(Shown(field.Text[..field.Caret], hidden) + composition[..cursor], size).X;
    }

    static float InputScroll(TextInputBuffer field, Rectangle inner, float size, bool hidden) =>
        Math.Max(0f, CaretX(field, size, hidden) - inner.Width + 8f);

    static void DrawInput(TextInputBuffer field, Rectangle area, Rectangle inner, float size, bool focused, bool hidden = false, string hint = "")
    {
        string composition = focused ? WindowsIme.CompositionText : "";
        if (field.Text.Length == 0 && composition.Length == 0 && hint.Length > 0)
            FontManager.Draw(hint, inner.X + 6, inner.Y, size - 2, Gui.MutedTextColor);
        float scroll = focused ? InputScroll(field, inner, size, hidden) : 0f, x = inner.X - scroll;
        // 押した所の、いちばん近い字の間へカーソルを動かす
        if (focused && composition.Length == 0 && Gui.Clicked(area))
            field.MoveToNearest(Screen.GetMousePosition().X - x, text => FontManager.Measure(Shown(text, hidden), size).X);
        string before = Shown(field.Text[..field.Caret], hidden), after = Shown(field.Text[field.Caret..], hidden);
        float beforeWidth = FontManager.Measure(before, size).X, compositionWidth = FontManager.Measure(composition, size).X;

        Screen.BeginScissorMode((int)inner.X - 2, (int)area.Y + 2, (int)inner.Width + 6, (int)area.Height - 4);
        FontManager.Draw(before, x, inner.Y, size, Gui.TextColor);
        if (composition.Length > 0)
        {
            FontManager.Draw(composition, x + beforeWidth, inner.Y, size, Gui.SakuraColor);
            SmoothShapes.Rectangle(new(x + beforeWidth, inner.Y + size * 1.3f, compositionWidth, 2), 0f, Gui.SakuraColor);
        }
        FontManager.Draw(after, x + beforeWidth + compositionWidth, inner.Y, size, Gui.TextColor);
        if (focused && Raylib.GetTime() % 1 < 0.6)
            SmoothShapes.Rectangle(new(x + CaretX(field, size, hidden), inner.Y + 3, 2, size * 1.15f), 0f, Gui.TextColor);
        Screen.EndScissorMode();
    }

    void Field(bool hidden, string hint = "")
    {
        Rectangle area = FieldArea(hidden);
        var field = hidden ? password : input;
        bool focused = secret == hidden;
        float radius = area.Height / 2;
        if (focused) Gui.Glow(area, radius, Gui.AccentColor, 0.5f);
        SmoothShapes.Rectangle(area, radius, Gui.BoxColor);
        SmoothShapes.Border(area, radius, 1.5f, focused ? Gui.AccentColor : Gui.BorderColor);
        if (Gui.Clicked(area) && !focused)
        {
            CommitIme();   // 変換中の字は、前の欄に入れてから移る
            secret = hidden;
            focused = true;
        }
        DrawInput(field, area, Inner(area), EntryTextSize, focused, hidden, hint);
    }

    // 2つに分かれた切り替え。右はまだ選べない
    void Tabs(Rectangle area, string left, string right, string soon)
    {
        Rectangle a = new(area.X + 4, area.Y + 4, area.Width / 2 - 4, area.Height - 8);
        Rectangle b = new(area.X + area.Width / 2, area.Y + 4, area.Width / 2 - 4, area.Height - 8);
        SmoothShapes.Rectangle(area, area.Height / 2, Gui.BoxColor);
        SmoothShapes.Border(area, area.Height / 2, 1.5f, Gui.BorderColor);
        SmoothShapes.Rectangle(a, a.Height / 2, Gui.AccentColor);
        Gui.DrawCentered(left, a, 26, Gui.OnAccentColor);
        Gui.DrawCentered(right, b, 22, Gui.MutedTextColor);
        if (Gui.Clicked(b)) message = soon;
    }

    static string DefaultRoomName()
    {
        const string tail = " のルーム";
        string name = PlayerName(), kept = "";
        for (var e = StringInfo.GetTextElementEnumerator(name); e.MoveNext() && kept.Length + e.GetTextElement().Length + tail.Length <= 24;)
            kept += e.GetTextElement();
        return kept + tail;
    }

    public void Draw()
    {
        Gui.ResetClip();
        DrawBackground(new(0, 0, 1920, 1080));
        if (Member) { DrawInside(); return; }
        if (Busy) Gui.SetClip(new(-10, -10, 1, 1));   // 通信している間は、ボタンを押せないようにする
        switch (page)
        {
            case Page.Create: DrawCreate(); break;
            case Page.Join: DrawJoin(); break;
            case Page.Match: DrawDuel(); break;
            default: DrawHome(); break;
        }
        Gui.ResetClip();
    }

    // お知らせの1行（通信中なら、そのことを出す）
    void DrawMessage(float x, float y, float width) => FitText(Busy ? "通信中…" : message, x, y, width, 24, Gui.SakuraColor);

    // ===== 入口 =====

    void DrawHome()
    {
        FontManager.Draw("オンライン", 64, 42, 58, Gui.TextColor);
        DrawMessage(66, 122, 1200);
        Tabs(new(1332, 46, 524, 60), "オンライン", "LAN（準備中）", "LAN で遊ぶ機能は、まだ作っている途中です");

        Rectangle create = new(64, 170, 636, 350), join = new(64, 550, 636, 350), list = new(740, 170, 1116, 830);
        Panel(create, 36);
        FontManager.Draw("ルームを作る", 104, 206, 44, Gui.TextColor);
        FontManager.Draw("友だちを呼んで、同じ曲を叩こう（8人まで）", 104, 270, 24, Gui.SubTextColor);
        Panel(join, 36);
        FontManager.Draw("ID で参加", 104, 586, 44, Gui.TextColor);
        FontManager.Draw("もらったルーム ID か招待コードを入れる", 104, 650, 24, Gui.SubTextColor);
        Panel(list, 36);
        FontManager.Draw("公開ルーム", 780, 204, 36, Gui.TextColor);

        FontManager.Draw($"表示名：{PlayerName()}", 64, 1034, 22, Gui.MutedTextColor);
        if (EosLogin.Status.Length > 0) FitText(EosLogin.Status, 420, 1034, 760, 22, Gui.MutedTextColor);
        FontManager.Draw("Esc：もどる", 1700, 1034, 22, Gui.MutedTextColor);
        if (Gui.Button(new(1220, 1016, 150, 50), "設定", 22)) Game.OpenSettingsPanel();
        if (EosLogin.CanRetry && Gui.Button(new(1400, 1016, 270, 50), "オンラインに再接続", 22)) EosLogin.Start();

        if (connector == null)
        {
            Gui.DrawCentered(waitingEos ? "オンラインにつないでいます…" : "ルームの接続先が、まだ設定されていません",
                new(list.X, 520, list.Width, 60), 30, Gui.SubTextColor);
            Gui.DrawCentered(waitingEos ? "つながると、ルームを作ったり入ったりできます" : "中継サーバー、または EOS の設定が必要です",
                new(list.X, 580, list.Width, 40), 22, Gui.MutedTextColor);
            return;
        }

        if (connector.DuelServer != null && Gui.Button(new(1090, 46, 220, 60), "1対1対戦"))
        {
            Form(Page.Match);
            secret = true;
            return;
        }
        Rectangle make = new(104, 410, 556, 80);
        Gui.Glow(make, 14, Gui.AccentColor, 0.45f + 0.35f * MathF.Sin((float)Raylib.GetTime() * 3f));
        if (Gui.PrimaryButton(make, "＋ 作る", 34)) { Form(Page.Create, DefaultRoomName()); return; }
        Field(false, "ここに貼り付け（Ctrl+V）");
        bool typed = input.Text.Trim().Length > 0;
        if (Gui.Button(new(104, 800, 556, 70), typed ? "参加する" : "貼り付け", 30))
        {
            if (typed) Submit(false);
            else Paste();
            return;
        }

        if (!connector.CanList)
        {
            Gui.DrawCentered("公開ルームの一覧は、まだ作っている途中です", new(list.X, 520, list.Width, 60), 30, Gui.SubTextColor);
            Gui.DrawCentered("ルームを作った人から ID をもらって、「ID で参加」に入れてね", new(list.X, 580, list.Width, 40), 22, Gui.MutedTextColor);
            return;
        }
        if (Gui.Button(new(1696, 196, 120, 50), "更新", 24)) { Refresh(); return; }
        if (rooms.Length == 0)
            Gui.DrawCentered("今は公開ルームがありません。見つからないときは、ID で参加してね", new(list.X, 540, list.Width, 40), 24, Gui.MutedTextColor);
        const int perPage = 4;
        for (int i = 0; i < perPage && offset + i < rooms.Length; i++)
            if (DrawRoomRow(rooms[offset + i], new(780, 270 + i * 150, 1036, 130))) return;
        if (offset > 0 && Gui.Button(new(780, 900, 160, 56), "前へ")) offset -= perPage;
        if (offset + perPage < rooms.Length && Gui.Button(new(1656, 900, 160, 56), "次へ")) offset += perPage;
    }

    // 押して入ろうとしたら true
    bool DrawRoomRow(PublicRoom room, Rectangle area)
    {
        SmoothShapes.Rectangle(area, 26, Gui.BoxColor);
        SmoothShapes.Border(area, 26, 1.5f, Gui.IsMouseOver(area) ? Gui.AccentColor : Gui.BorderColor);
        FitText(room.Name, area.X + 32, area.Y + 22, 600, 32, Gui.TextColor);
        float x = Pill("仲良く演奏", area.X + 32, area.Y + 76, 34, true);
        FontManager.Draw(room.State switch { 1 => "準備中", 2 => "演奏中", _ => "曲を選んでいます" }, x + 6, area.Y + 79, 22, Gui.SubTextColor);
        for (int i = 0; i < room.Max; i++)
        {
            System.Numerics.Vector2 at = new(area.X + 690 + i * 26, area.Y + 42);
            if (i < room.Count) SmoothShapes.Circle(at, 10, Gui.AccentColor);
            else SmoothShapes.Ring(at, 8.5f, 10, Gui.BorderColor);
        }
        FontManager.Draw($"{room.Count} / {room.Max} 人", area.X + 680, area.Y + 72, 22, Gui.SubTextColor);
        Rectangle enter = new(area.X + 908, area.Y + 35, 104, 60);
        if (room.Count >= room.Max) { Gui.DrawCentered("満室", enter, 24, Gui.MutedTextColor); return false; }
        if (!Gui.PrimaryButton(enter, "入る", 26)) return false;
        input.Reset(room.Id);
        Submit(false);
        return true;
    }

    // ===== ルームを作る =====

    void DrawCreate()
    {
        Panel(Dialog, 40);
        FontManager.Draw("ルームを作る", 470, 148, 46, Gui.TextColor);
        DrawMessage(800, 168, 650);

        FontManager.Draw("遊ぶもの（あとから変えられません）", 470, 230, 24, Gui.SubTextColor);
        PlayKind(new(470, 266, 480, 150), "通常演奏", "曲を選んで、みんなで同じ曲を叩く", true);
        if (PlayKind(new(970, 266, 480, 150), "段位道場（準備中）", "みんなで段位に挑戦する", false)) message = "段位道場は、まだ作っている途中です";

        FontManager.Draw("ルーム名（24文字まで）", 470, 446, 24, Gui.SubTextColor);
        Field(false);
        FontManager.Draw("最大人数", 470, 574, 24, Gui.SubTextColor);
        createMax = 2 + Gui.Segmented("roomMax", new(470, 610, 980, 62), ["2", "3", "4", "5", "6", "7", "8"], createMax - 2);
        FontManager.Draw("入れる人", 470, 702, 24, Gui.SubTextColor);
        int chosen = Gui.Segmented("roomMode", new(470, 738, 980, 62), Labels, mode);
        if (chosen != mode) { mode = chosen; secret = mode == 1; }
        if (mode == 1)
        {
            FontManager.Draw("合言葉", 490, 838, 26, Gui.SubTextColor);
            Field(true, "入る人に教える言葉");
        }
        else
        {
            secret = false;
            FontManager.Draw(mode == 2 ? "ルームの中で出す「招待コード」を渡した人だけ入れます（1人に1つ）"
                : connector?.CanList == true ? "公開ルームの一覧に出て、だれでも入れます" : "ルーム ID を知っている人なら、だれでも入れます", 490, 838, 24, Gui.MutedTextColor);
        }

        if (Gui.Button(new(860, 900, 260, 60), "やめる（Esc）", 24)) { Back(); return; }
        if (Gui.PrimaryButton(new(1140, 900, 310, 60), "作る", 30)) Submit(true);
    }

    static bool PlayKind(Rectangle area, string title, string text, bool on)
    {
        SmoothShapes.Rectangle(area, 26, on ? Gui.Lerp(Gui.BoxColor, Gui.AccentColor, 0.14f) : Gui.BoxColor);
        SmoothShapes.Border(area, 26, on ? 3f : 1.5f, on ? Gui.AccentColor : Gui.BorderColor);
        FitText(title, area.X + 30, area.Y + 28, area.Width - 110, 38, on ? Gui.TextColor : Gui.MutedTextColor);
        FontManager.Draw(text, area.X + 30, area.Y + 92, 22, on ? Gui.SubTextColor : Gui.MutedTextColor);
        System.Numerics.Vector2 at = new(area.X + area.Width - 36, area.Y + 38);
        SmoothShapes.Ring(at, 12, 15, on ? Gui.AccentColor : Gui.BorderColor);
        if (on) SmoothShapes.Circle(at, 7, Gui.AccentColor);
        return Gui.Clicked(area);
    }

    // ===== 合言葉のいるルームに入る =====

    void DrawJoin()
    {
        Panel(SmallDialog, 40);
        FontManager.Draw("ルームに参加", 470, 288, 46, Gui.TextColor);
        FontManager.Draw("ルーム ID・招待コード", 470, 374, 24, Gui.SubTextColor);
        Field(false);
        FontManager.Draw("合言葉（必要なとき）", 470, 524, 24, Gui.SubTextColor);
        Field(true);
        DrawMessage(490, 648, 940);
        if (Gui.Button(new(860, 724, 260, 60), "やめる（Esc）", 24)) { Back(); return; }
        if (Gui.PrimaryButton(new(1140, 724, 310, 60), "参加する", 28)) Submit(false);
    }

    // ===== 1対1対戦（中継サーバーのときだけ） =====

    void DrawDuel()
    {
        Panel(SmallDialog, 40);
        FontManager.Draw("1対1対戦", 470, 288, 46, Gui.TextColor);
        FontManager.Draw("対戦する相手と同じ合言葉を入れてください（8文字以上）", 470, 524, 24, Gui.SubTextColor);
        Field(true);
        DrawMessage(490, 648, 940);
        if (Gui.Button(new(860, 724, 260, 60), "やめる（Esc）", 24)) { Back(); return; }
        if (!Gui.PrimaryButton(new(1140, 724, 310, 60), "曲を選ぶ", 28)) return;
        CommitIme();
        if (connector?.DuelServer is not Uri server) { message = "この接続では1対1対戦は使えません"; return; }
        Duel = DuelRoom.FromPassphrase(server, password.Text);
        if (Duel == null) message = "合言葉は8文字以上必要です";
        else { password.Reset(""); Open = false; }
    }
}
