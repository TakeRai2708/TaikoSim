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
    static readonly Rectangle Dialog = new(420, 213, 1080, 654), SmallDialog = new(420, 250, 1080, 560);

    // 文字を打つ欄の場所（hidden：合言葉の欄）。描く所と、日本語入力の候補を出す所で使う
    Rectangle FieldArea(bool hidden) => page switch
    {
        Page.Home => new(104, 700, 556, 70),
        Page.Create => hidden ? new(600, 713, 850, 56) : new(470, 369, 980, 62),
        _ => hidden ? new(470, 560, 980, 62) : new(470, 410, 980, 62),
    };

    void Paste()
    {
        string text = AppWindow.GetClipboardText().Trim();
        if (text.Length is 0 or > MaxCode || text.Any(char.IsControl)) return;
        if (secret) password.Insert(text, 32);
        else if (page == Page.Create) input.Insert(text, 24);
        else input.Reset(text);   // ルーム ID・招待コードは、丸ごと入れかえる
    }

    // ===== 文字を打つ欄（打つ・描くのは、ほかの画面と同じ部品 UI/TextField.cs） =====

    const float EntryTextSize = 28f;
    static Rectangle Inner(Rectangle area) => new(area.X + 28, TextField.CenterY(area, EntryTextSize), area.Width - 56, EntryTextSize * 1.35f);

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
        TextField.Draw(field, area, Inner(area), EntryTextSize, focused, hidden, hint);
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
        Gui.TextAt("オンライン", 64, 76, 58, Gui.TextColor);
        DrawMessage(66, 136, 1200);
        Tabs(new(1332, 46, 524, 60), "オンライン", "LAN（準備中）", "LAN で遊ぶ機能は現在開発中です");

        Rectangle create = new(64, 170, 636, 350), join = new(64, 550, 636, 350), list = new(740, 170, 1116, 830);
        Panel(create, 36);
        Gui.TextAt("ルームを作る", 104, 224, 44, Gui.TextColor);
        Gui.TextAt("友だちを招待して、一緒に演奏できます（最大8人）", 104, 281, 24, Gui.SubTextColor);
        Panel(join, 36);
        Gui.TextAt("ID で参加", 104, 604, 44, Gui.TextColor);
        Gui.TextAt("ルーム ID または招待コードを入力します", 104, 661, 24, Gui.SubTextColor);
        Panel(list, 36);
        Gui.TextAt("公開ルーム", 780, 224, 36, Gui.TextColor);
        Gui.TextAt("※ オンラインでは記録されません", 984, 224, 22, Gui.SubTextColor);   // 12/23 たけらい「ルーム一覧のどっかに。文字だけでいい」

        FitText($"表示名：{PlayerName()}", 64, 1041, 340, 22, Gui.MutedTextColor);
        if (EosLogin.Status.Length > 0) FitText(EosLogin.Status, 420, 1041, 760, 22, Gui.MutedTextColor);
        Gui.TextAt("Esc：戻る", 1700, 1041, 22, Gui.MutedTextColor);
        if (Gui.Button(new(1220, 1016, 150, 50), "設定", 22)) Game.OpenSettingsPanel();
        if (EosLogin.CanRetry && Gui.Button(new(1400, 1016, 270, 50), "オンラインに再接続", 22)) EosLogin.Start();

        if (connector == null)
        {
            Gui.DrawCentered(waitingEos ? "オンラインに接続しています…" : "ルームの接続先が設定されていません",
                new(list.X, 520, list.Width, 60), 30, Gui.SubTextColor);
            Gui.DrawCentered(waitingEos ? "接続が完了すると、ルームの作成と参加ができます" : "中継サーバー、または EOS の設定が必要です",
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
        Gui.Glow(make, 14, Gui.AccentColor, 0.45f + 0.35f * MathF.Sin((float)AppWindow.GetTime() * 3f));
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
            Gui.DrawCentered("公開ルームの一覧は現在開発中です", new(list.X, 520, list.Width, 60), 30, Gui.SubTextColor);
            Gui.DrawCentered("ホストからルーム ID を教えてもらい、「ID で参加」に入力してください", new(list.X, 580, list.Width, 40), 22, Gui.MutedTextColor);
            return;
        }
        if (Gui.Button(new(1696, 199, 120, 50), "更新", 24)) { Refresh(); return; }
        if (rooms.Length == 0)
            Gui.DrawCentered("現在、公開ルームはありません。ID を知っている場合は「ID で参加」をご利用ください", new(list.X, 540, list.Width, 40), 24, Gui.MutedTextColor);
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
        FitText(room.Name, area.X + 32, area.Y + 42, 600, 32, Gui.TextColor);
        float x = Pill(room.State >= 6 ? "段位道場" : room.State >= 3 ? "バトンタッチ" : "仲良く演奏", area.X + 32, area.Y + 76, 34, true);
        Gui.TextAt((room.State % 3) switch { 1 => "準備中", 2 => "演奏中", _ => room.State >= 6 ? "段位を選んでいます" : "曲を選んでいます" }, x + 6, area.Y + 93, 22, Gui.SubTextColor);
        for (int i = 0; i < room.Max; i++)
        {
            System.Numerics.Vector2 at = new(area.X + 690 + i * 26, area.Y + 42);
            if (i < room.Count) SmoothShapes.Circle(at, 10, Gui.AccentColor);
            else SmoothShapes.Ring(at, 8.5f, 10, Gui.BorderColor);
        }
        Gui.TextAt($"{room.Count} / {room.Max} 人", area.X + 680, area.Y + 93, 22, Gui.SubTextColor);
        Rectangle enter = new(area.X + 908, area.Y + 35, 104, 60);
        if (room.Count >= room.Max) { Gui.DrawCentered("満室", enter, 24, Gui.MutedTextColor); return false; }
        if (!Gui.PrimaryButton(enter, "入る", 26)) return false;
        input.Reset(room.Id);
        Submit(false);
        return true;
    }

    // ===== ルームを作る =====

    // 遊ぶもの（仲良く演奏・バトンタッチ・段位道場）は、ルームの中で選ぶ（12/24 たけらい「ここで選べるなら、最初に選ぶ欄はなくす」）
    void DrawCreate()
    {
        Panel(Dialog, 40);
        Gui.TextAt("ルームを作る", 470, 274, 46, Gui.TextColor);
        DrawMessage(800, 274, 650);

        Gui.TextAt("ルーム名（24文字まで）", 470, 346, 24, Gui.SubTextColor);
        Field(false);
        Gui.TextAt("最大人数", 470, 474, 24, Gui.SubTextColor);
        createMax = 2 + Gui.Segmented("roomMax", new(470, 497, 980, 62), ["2", "3", "4", "5", "6", "7", "8"], createMax - 2);
        Gui.TextAt("入れる人", 470, 602, 24, Gui.SubTextColor);
        int chosen = Gui.Segmented("roomMode", new(470, 625, 980, 62), Labels, mode);
        if (chosen != mode) { mode = chosen; secret = mode == 1; }
        if (mode == 1)
        {
            Gui.TextAt("合言葉", 470, 741, 24, Gui.SubTextColor);
            Field(true, "ここに合言葉を入力");
        }
        else
        {
            secret = false;
            Gui.TextAt(mode == 2 ? "ルーム内で発行する「招待コード」を受け取った人だけが参加できます（1人につき1つ）"
                : connector?.CanList == true ? "公開ルームの一覧に表示され、だれでも参加できます" : "ルーム ID を知っている人なら、だれでも参加できます", 470, 741, 24, Gui.MutedTextColor);
        }

        if (Gui.Button(new(860, 787, 260, 60), "キャンセル（Esc）", 24)) { Back(); return; }
        if (Gui.PrimaryButton(new(1140, 787, 310, 60), "作る", 30)) Submit(true);
    }

    // ===== 合言葉のいるルームに入る =====

    void DrawJoin()
    {
        Panel(SmallDialog, 40);
        Gui.TextAt("ルームに参加", 470, 311, 46, Gui.TextColor);
        Gui.TextAt("ルーム ID・招待コード", 470, 387, 24, Gui.SubTextColor);
        Field(false);
        Gui.TextAt("合言葉（必要なとき）", 470, 537, 24, Gui.SubTextColor);
        Field(true);
        DrawMessage(470, 660, 960);
        if (Gui.Button(new(860, 724, 260, 60), "キャンセル（Esc）", 24)) { Back(); return; }
        if (Gui.PrimaryButton(new(1140, 724, 310, 60), "参加する", 28)) Submit(false);
    }

    // ===== 1対1対戦（中継サーバーのときだけ） =====

    void DrawDuel()
    {
        Panel(SmallDialog, 40);
        Gui.TextAt("1対1対戦", 470, 311, 46, Gui.TextColor);
        Gui.TextAt("対戦相手と同じ合言葉を入力してください（8文字以上）", 470, 537, 24, Gui.SubTextColor);
        Field(true);
        DrawMessage(470, 660, 960);
        if (Gui.Button(new(860, 724, 260, 60), "キャンセル（Esc）", 24)) { Back(); return; }
        if (!Gui.PrimaryButton(new(1140, 724, 310, 60), "曲を選ぶ", 28)) return;
        CommitIme();
        if (connector?.DuelServer is not Uri server) { message = "この接続方法では、1対1対戦を利用できません"; return; }
        Duel = DuelRoom.FromPassphrase(server, password.Text);
        if (Duel == null) message = "合言葉は8文字以上で入力してください";
        else { password.Reset(""); Open = false; }
    }
}
