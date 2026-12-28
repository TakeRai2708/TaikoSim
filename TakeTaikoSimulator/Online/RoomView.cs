using System.Globalization;
using System.Numerics;
using System.Text;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Online;

// ルームの中の画面（12/22 たけらい「シンプルスタイルそれで決定！」）
//   ・色は UI のテーマ（ダーク／さくら／くれない）。枠・ボタンはプログラムで描く
//     （A-Style を調べたら、オンライン用の絵と音は1つも入っていなかった。どのスキンでも同じ形になるようにする）
//   ・曲名が出るところ：背景は box.def の色の板（選曲画面と同じ）、難易度のマークと ★ はスキンの札（SongSelectScene.DrawChip）
//   ・ネームプレートもスキンの絵（NamePlate）
internal sealed partial class RoomPanel
{
    // ルームにいる人（No：入った順の番号。Picker：曲を選べる人。Course：選んだ難易度。まだなら -1）
    sealed record RoomMember(int No, bool Host, bool Picker, bool Me, int Course, bool Ok, NamePlateConfig Plate);
    // 席の AUTO（No：-1、-2…。Course：演奏に参加している難易度。まだなら -1）
    sealed record RoomAuto(int No, BotLevel Level, int Course, string Name);
    // チャットの1つ（Notice：「入りました」などのお知らせ）
    sealed record ChatLine(bool Notice, bool Me, string Name, List<string> Lines);

    RoomMember[] members = [];
    RoomAuto[] autos = [];
    int botSlot = -1;                                    // AUTO の上手さを選んでいる空きの席（選んでいなければ -1）
    readonly Dictionary<int, double> joinedAt = new();   // 入ってきたときの動き用（番号 → 画面に出た時刻）
    readonly List<ChatLine> chat = new();
    int lastChat;                                        // 受け取ったチャットの、いちばん新しい番号
    readonly TextInputBuffer chatInput = new();
    bool chatting;                                       // チャットを打っているか
    bool showId;                                         // ルーム ID を見せているか（ふだんは配信などに映らないように隠す）
    int roomMax = RoomCore.MaxMembers;                   // このルームに入れる人数
    PlayStyle style = PlayStyle.Default;                 // 遊び方（仲良く演奏・バトンタッチ）
    bool rotate;                                         // 選曲担当を1曲ごとに交代するか
    bool offering;                                       // 自分（選曲担当）が曲を配っている途中か
    readonly RoomLeaveHold leaveHold = new();
    bool leaving;
    public void CancelLeaveHold() => leaveHold.Cancel();

    const float JoinSeconds = 0.35f;                     // 人が入ってきたときの動きの長さ
    const float ChatTextSize = 25f, ChatWrap = 400f;     // チャットの字の大きさと、折り返す幅

    void ResetRoom()
    {
        members = [];
        autos = [];
        botSlot = -1;
        joinedAt.Clear();
        chat.Clear();
        lastChat = 0;
        chatInput.Reset("");
        chatting = showId = rotate = offering = leaving = false;
        leaveHold.Cancel();
        roomMax = RoomCore.MaxMembers;
        style = PlayStyle.Default;
        danCustom = false;
    }

    // status の行から、ルームにいる人とチャットを読む（RoomCore の MemberLines・ChatLines）
    void ReadRoom(string[][] lines)
    {
        bool could = CanPick, known = members.Length > 0;
        if (lines.FirstOrDefault(p => p.Length == 3 && p[0] == "R") is { } rule)
        {
            rotate = rule[1] == "1";
            roomMax = int.TryParse(rule[2], out int max) ? Math.Clamp(max, 2, RoomCore.MaxMembers) : RoomCore.MaxMembers;
        }
        // 自分が変えている途中なら、古い様子で戻さない
        if (!Busy && lines.FirstOrDefault(p => p.Length == 2 && p[0] == "S") is { } play) style = PlayStyle.Parse(play[1]);
        members = lines.Where(p => p.Length == 11 && p[0] == "M").Select(p =>
        {
            var plate = new NamePlateConfig
            {
                Name = p[5], Title = p[6], Rank = p[7], IsRankGold = p[8] == "1", NamePlateId = p[9],
                RankType = int.TryParse(p[10], out int type) ? type : 0,
            };
            bool named = plate.Name.Length > 0;
            plate.Fix(PlayerDataStore.GuestSlot);
            if (!named) plate.Name = "参加中…";
            // 相手のプレートを、自分のスキンに持っていないときは「おまかせ」のプレート
            if (!NamePlate.Exists(plate.NamePlateId)) plate.NamePlateId = "";
            return new RoomMember(int.TryParse(p[1], out int no) ? no : 0, p[2].Contains('H'), p[2].Contains('P'), p[2].Contains('Y'),
                int.TryParse(p[3], out int course) ? course : -1, p[4] == "1", plate);
        }).ToArray();
        if (known && !could && CanPick) message = "あなたが選曲担当になりました！";
        autos = ReadAutos(lines);
        foreach (int no in members.Select(m => m.No).Concat(autos.Select(a => a.No))) joinedAt.TryAdd(no, AppWindow.GetTime());

        foreach (var p in lines)
        {
            if (p.Length != 5 || p[0] != "C" || !int.TryParse(p[1], out int no) || no <= lastChat) continue;
            lastChat = no;
            chat.Add(new ChatLine(p[2] == "S", p[2] == "Y", p[3], Wrap(p[4], ChatTextSize, ChatWrap)));
            if (chat.Count > 60) chat.RemoveAt(0);
        }
    }

    // status の行から、席の AUTO を読む（RoomCore の AutoLines）
    static RoomAuto[] ReadAutos(IEnumerable<string[]> lines) => lines.Where(p => p.Length == 3 && p[0] == "A")
        .Select(p => (Numbers: p[1].Split(' ').Select(n => int.TryParse(n, out int value) ? value : 0).ToArray(), Name: p[2]))
        .Where(a => a.Numbers.Length == 3)
        .Select(a => new RoomAuto(a.Numbers[0], (BotLevel)Math.Clamp(a.Numbers[1], 0, 3), a.Numbers[2], a.Name)).ToArray();

    // 幅に入るように折り返す（絵文字・濁点の途中では切らない）
    static List<string> Wrap(string text, float size, float width)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        for (var e = StringInfo.GetTextElementEnumerator(text); e.MoveNext();)
        {
            string next = e.GetTextElement();
            if (line.Length > 0 && FontManager.Measure(line + next, size).X > width)
            {
                lines.Add(line.ToString());
                line.Clear();
            }
            line.Append(next);
        }
        lines.Add(line.ToString());
        return lines;
    }

    // ===== チャットの入力 =====

    void UpdateChatInput()
    {
        if (!chatting || !Open || !Member) return;
        Rectangle field = ChatField(ChatArea);
        if (!TextField.Type(chatInput, RoomCore.ChatLimit, field, ChatInner(field), 24) || !TextField.Enter) return;
        string text = chatInput.Text.Trim();
        // 上限は、サーバーでは「文字コードの数」で数える（絵文字は1つで2つ以上になる）
        if (text.Length > RoomCore.ChatLimit) { message = $"チャットは {RoomCore.ChatLimit} 文字までです（絵文字は2文字以上として数えます）"; return; }
        chatInput.Reset("");
        if (text.Length == 0) { chatting = false; return; }
        var room = client!;
        Run(async () => { await room.Chat(text); return () => next = 0; });
    }

    // チャットの場所：曲が決まる前は右の列、準備中は右下に重ねて開く
    static readonly Rectangle ChatColumn = new(1290, 176, 566, 856), ChatPopup = new(1254, 470, 602, 570);
    Rectangle ChatArea => matchState is "gathering" or "playing" ? ChatPopup : ChatColumn;
    static Rectangle ChatInner(Rectangle field) => new(field.X + 24, field.Y + 15, field.Width - 48, 32);
    static Rectangle ChatField(Rectangle area) => new(area.X + 30, area.Y + area.Height - 82, area.Width - 60, 56);

    void DrawChat(Rectangle area, bool popup)
    {
        if (popup) SmoothShapes.Rectangle(area, 32, Gui.BackgroundColor);   // 後ろの字が透けて読みにくくならないように
        Panel(area, 32);
        FontManager.Draw("チャット", area.X + 34, area.Y + 24, 28, Gui.SubTextColor);
        if (popup) FontManager.Draw("Esc で閉じる", area.X + area.Width - 170, area.Y + 30, 20, Gui.MutedTextColor);

        // 新しいものを下から積む。入りきらない古いものは出さない
        Rectangle field = ChatField(area);
        float bottom = field.Y - 18, top = area.Y + 72;
        const float lineHeight = 32f;
        for (int i = chat.Count - 1; i >= 0; i--)
        {
            ChatLine line = chat[i];
            float box = line.Lines.Count * lineHeight + 18;
            float height = line.Notice ? line.Lines.Count * 28 + 10 : box + (line.Me ? 10 : 34);
            if (bottom - height < top) break;
            bottom -= height;
            if (line.Notice)
            {
                for (int k = 0; k < line.Lines.Count; k++)
                    Gui.DrawCentered(line.Lines[k], new(area.X + 30, bottom + k * 28, area.Width - 60, 28), 20, Gui.MutedTextColor);
                continue;
            }
            float width = line.Lines.Max(t => FontManager.Measure(t, ChatTextSize).X) + 40;
            float x = line.Me ? area.X + area.Width - 30 - width : area.X + 30, y = bottom;
            if (!line.Me)
            {
                FontManager.Draw(line.Name, x + 6, y, 18, Gui.MutedTextColor);
                y += 24;
            }
            SmoothShapes.Rectangle(new(x, y, width, box), 20, line.Me ? Gui.AccentColor : Gui.BoxHoverColor);
            for (int k = 0; k < line.Lines.Count; k++)
                FontManager.Draw(line.Lines[k], x + 20, y + 9 + k * lineHeight, ChatTextSize, line.Me ? Gui.OnAccentColor : Gui.TextColor);
        }

        SmoothShapes.Rectangle(field, 28, Gui.BoxColor);
        SmoothShapes.Border(field, 28, chatting ? 2f : 1.5f, chatting ? Gui.AccentColor : Gui.BorderColor);
        if (chatting) TextField.Draw(chatInput, field, ChatInner(field), 24, true);
        else FontManager.Draw("メッセージ（Enter で送信）", field.X + 24, field.Y + 16, 22, Gui.MutedTextColor);
        if (Gui.Clicked(field)) chatting = true;
    }

    // 準備中：下の細い欄（いちばん新しい1つを見せる）。押すと開く
    void DrawChatBar(Rectangle area)
    {
        bool hover = Gui.IsMouseOver(area);
        SmoothShapes.Rectangle(area, area.Height / 2, Gui.BoxColor);
        SmoothShapes.Border(area, area.Height / 2, 1.5f, hover ? Gui.AccentColor : Gui.BorderColor);
        string text = chat.Count == 0 ? "チャット（クリックで開く）"
            : chat[^1].Notice ? chat[^1].Lines[0] : $"{chat[^1].Name}：{string.Concat(chat[^1].Lines)}";
        FitText(text, area.X + 28, area.Y + 16, area.Width - 56, 24, chat.Count == 0 ? Gui.MutedTextColor : Gui.TextColor);
        if (Gui.Clicked(area)) chatting = true;
    }

    // ===== 部品 =====

    static void FitText(string text, float x, float y, float width, float size, Color color)
    {
        float w = FontManager.Measure(text, size).X;
        FontManager.Draw(text, x, y, w > width ? size * width / w : size, color);
    }

    static void Panel(Rectangle area, float radius)
    {
        UiTheme.FillPanel(area, radius, 0.85f);
        SmoothShapes.Border(area, radius, 1.5f, Gui.BorderColor);
    }

    // 小さい札（公開・人数・準備中など）
    static float Pill(string text, float x, float y, float height, bool accent)
    {
        float size = height * 0.62f, width = FontManager.Measure(text, size).X + height;
        Rectangle area = new(x, y, width, height);
        SmoothShapes.Rectangle(area, height / 2, accent ? Gui.AccentColor : Gui.BoxColor);
        if (!accent) SmoothShapes.Border(area, height / 2, 1.5f, Gui.BorderColor);
        Gui.DrawCentered(text, area, size, accent ? Gui.OnAccentColor : Gui.SubTextColor);
        return x + width + 14;
    }

    // 終わりの分からない読み込み中の線（左から右へ光が流れる）
    static void Loading(string text, float centerX, float y)
    {
        Gui.DrawCentered(text, new(centerX - 450, y, 900, 48), 32, Gui.TextColor);
        Rectangle track = new(centerX - 300, y + 66, 600, 12);
        SmoothShapes.Rectangle(track, 6, Gui.TrackColor);
        float x = (float)(AppWindow.GetTime() * 520 % 760) - 160;
        float left = Math.Max(0, x), right = Math.Min(600, x + 160);
        if (right - left < 12) return;
        Rectangle light = new(track.X + left, track.Y, right - left, 12);
        Gui.Glow(light, 6, Gui.AccentColor, 0.8f);
        SmoothShapes.Rectangle(light, 6, Gui.AccentColor);
    }

    // オンライン専用の背景：テーマの斜めグラデーション＋細かい点＋ゆっくり流れる線
    // 3人で演奏するときの後ろにも使う（PlayScene.Band.cs）
    internal static void DrawBackground(Rectangle screen)
    {
        UiTheme.FillBackground(screen);
        Color dot = Gui.WithAlpha(Gui.TextColor, 0.07f), wave = Gui.WithAlpha(Gui.AccentColor, 0.16f);
        for (int y = 24; y < 1080; y += 48)
            for (int x = 24; x < 1920; x += 48) Raylib.DrawRectangle(x, y, 2, 2, dot);
        float time = (float)(AppWindow.GetTime() % 3600);
        for (int k = 0; k < 6; k++)
        {
            float Y(float x) => 640 + k * 58 + 80 * MathF.Sin(x / 280f + k * 0.6f + time * 0.25f) + 24 * MathF.Sin(x / 110f - time * 0.4f + k);
            Vector2 from = new(0, Y(0));
            for (int x = 32; x <= 1920; x += 32)
            {
                Vector2 to = new(x, Y(x));
                Raylib.DrawLineEx(from, to, 2f, wave);
                from = to;
            }
        }
    }

    // ===== 曲名の板 =====

    // offer の曲名は「ジャンル　曲名」（SharedSong.Describe）
    (string Genre, string Title) OfferName()
    {
        string[] parts = (offer.Length == 4 ? offer[3] : "").Split('　', 2);
        return (parts.Length == 2 ? parts[0] : "", parts[^1]);
    }

    int LevelOf(int course) => boxSong?.Courses.Find(c => (int)c.Type == course).Level ?? 0;

    // 背景は box.def の色の板（選曲画面と同じ絵）。course を選んでいれば、左にその難易度の札（スキンのマークと ★）
    void DrawSongBoard(Rectangle area, int course)
    {
        var (genre, title) = OfferName();
        SongCategory category = Box(genre);
        float middle = area.Y + area.Height / 2f;
        if (SongSelectScene.GenreBar(SongSelectScene.CategoryBarType(category), category.Color) is Texture2D bar)
        {
            Raylib.DrawTextureNPatch(bar, new NPatchInfo
            {
                Source = new(0, 0, bar.Width, bar.Height), Left = 40, Top = 40, Right = 40, Bottom = 40, Layout = NPatchLayout.NinePatch,
            }, new(area.X, area.Y - 1, area.Width + 6, area.Height + 9), Vector2.Zero, 0f, Color.White);   // 絵の右と下の影のぶん（選曲画面と同じ）
            middle += 2;   // 板の絵は上のふちが少し太い
        }
        else
        {
            SmoothShapes.Rectangle(area, 18, category.Color);
            SmoothShapes.Border(area, 18, 2f, Gui.WithAlpha(Color.White, 0.35f));
        }
        float left = area.X + 40, right = area.X + area.Width - 40;
        if (course >= 0 && boxSong != null)
        {
            SongSelectScene.DrawChip((CourseType)course, LevelOf(course), new(left, middle - 43, 176, 86), 1f);
            left += 176 + 24;
        }
        // 曲名は、字の見えている部分を板のど真ん中に（フォントの余白で上下にずれないように）
        float size = 50 * Math.Min(1f, (right - left) / Math.Max(1f, MenuDraw.Measure(title, 50).X));
        Rectangle ink = FontManager.MeasureSkinMainInk(title, size);
        MenuDraw.OutlinedAt(title, (left + right - ink.Width) / 2f - ink.X, middle - ink.Height / 2f - ink.Y, size, Color.White, Color.Black);
    }

    // この曲にある難易度の札を横に並べる（まだ曲を持っていなければ何も出さない）
    void DrawCourses(float centerX, float y)
    {
        if (boxSong == null) return;
        var courses = boxSong.Courses.Where(c => (int)c.Type is >= 0 and <= 4).ToArray();
        float x = centerX - (courses.Length * 182 - 6) / 2f;
        foreach (var (type, level) in courses)
        {
            SongSelectScene.DrawChip(type, level, new(x, y, 176, 86), 1f);
            x += 182;
        }
    }

    // ===== 画面 =====

    void DrawInside()
    {
        // 選曲担当が曲を変えて配り直している間は、「つぎの曲」の画面で待つ
        bool match = matchState is "gathering" or "playing" && !offering;
        // 準備中にチャットを重ねて開いている間は、後ろのボタンを押せないようにする
        bool popup = match && chatting;
        // チャットの外を押したら、入力をやめる
        if (chatting && Gui.Clicked(new(0, 0, 1920, 1080)) && !Gui.IsMouseOver(ChatArea)) chatting = false;
        if (popup || leaving) Gui.SetClip(new(-10, -10, 1, 1));
        DrawHeader();
        // 画面を離れた・ルームを出たときは、その先を描かない
        if (leaving) Gui.SetClip(new(-10, -10, 1, 1));
        if (Member && Open) { if (match) DrawMatch(); else DrawLobby(); }
        Gui.ResetClip();
        if (popup && Member && Open) DrawChat(ChatPopup, true);
    }

    // 上：ルーム名・公開などの札・人数・お知らせ、右にルーム ID と長押しの解散
    void DrawHeader()
    {
        RoomClient room = client!;
        FitText(room.Name, 64, 34, 1060, 54, Gui.TextColor);
        if (Gui.Button(new(1146, 46, 124, 60), "設定", 23)) Game.OpenSettingsPanel();
        float x = Pill(Labels[Math.Max(0, Array.IndexOf(Modes, room.Mode))], 64, 110, 36, true);
        x = Pill($"{count} / {roomMax} 人", x, 110, 36, false);
        // 公開ルームなのに一覧に載せられていないときは、理由を出す（ID を教えれば入れる）
        string notice = message.Length == 0 && room.Host && room.Mode == "public" ? connector!.ListProblem : message;
        FitText(notice, x + 10, 114, 1260 - x, 24, Gui.SakuraColor);

        Rectangle id = new(1290, 46, 310, 60);
        if (room.Mode == "invite")
        {
            // 招待制：ID の代わりに、1回だけ使えるコード（出せるのはホストだけ）
            if (room.Host && Gui.Button(id, "招待コードをコピー", 24))
                Run(async () =>
                {
                    string code = connector!.Share(await room.Invite());
                    return () => { AppWindow.SetClipboardText(code); message = "招待コードをコピーしました（1人のみ有効です。再度コピーすると、前のコードは無効になります）"; };
                });
        }
        else
        {
            Rectangle copy = new(id.X + id.Width - 96, id.Y + 8, 86, 44), body = new(id.X, id.Y, id.Width - 100, id.Height);
            SmoothShapes.Rectangle(id, 30, Gui.BoxColor);
            SmoothShapes.Border(id, 30, 1.5f, Gui.IsMouseOver(body) ? Gui.AccentColor : Gui.BorderColor);
            FitText(showId ? connector!.Share(room.Id) : "ID ●●●●●●", id.X + 26, id.Y + (showId ? 22 : 16), id.Width - 136, showId ? 20 : 26, Gui.SubTextColor);
            if (Gui.Clicked(body)) showId = !showId;
            if (Gui.Button(copy, "コピー", 20))
            {
                AppWindow.SetClipboardText(connector!.Share(room.Id));
                message = "ルーム ID をコピーしました。参加する人に送ってください";
            }
        }
        DrawLeave(new(1620, 46, 236, 60));
    }

    // 長押しで解散・退出（まちがって押しても、すぐには終わらない）
    void DrawLeave(Rectangle area)
    {
        bool hover = Gui.IsMouseOver(area);
        string text = client!.Host
            ? (hover ? "1.5秒長押しで解散" : "Esc 1.5秒で解散")
            : (hover ? "1.5秒長押しで退出" : "Esc 1.5秒で退出");
        bool allowed = Open && !leaving && !Game.IsSettingsOpen && !SceneManager.IsBlocking
            && AppWindow.IsWindowFocused() && !chatting && botSlot < 0 && !WindowsIme.IsComposing;
        double now = AppWindow.GetTime();
        if (allowed && Gui.Clicked(area)) leaveHold.Begin(now, byKey: false);
        var action = leaveHold.Update(now, allowed, AppWindow.IsKeyDown(KeyConfig.BackKey),
            AppWindow.IsMouseButtonDown(MouseButton.Left) && hover);
        if (action == RoomLeaveHold.Action.Back) RoomBack();
        SmoothShapes.Rectangle(area, 30, hover ? Gui.BoxHoverColor : Gui.BoxColor);
        SmoothShapes.Border(area, 30, 1.5f, hover ? Gui.AccentColor : Gui.BorderColor);
        Vector2 ring = new(area.X + 36, area.Y + area.Height / 2);
        SmoothShapes.Ring(ring, 13, 18, Gui.TrackColor);
        float part = leaveHold.Progress;
        if (part > 0f) Raylib.DrawRing(ring, 13, 18, -90f, -90f + 360f * part, 48, Gui.AccentColor);
        Gui.DrawCentered(text, new(area.X + 58, area.Y, area.Width - 70, area.Height), 20, Gui.TextColor);
        if (action == RoomLeaveHold.Action.Leave) QueueLeave(client);
    }

    void QueueLeave(RoomClient room)
    {
        Run(async () =>
        {
            bool told = true;
            try { await room.Leave(); }
            // 参加者は、ホストから答えがなくても自分だけ抜ける。ホストのゲームが落ちると、何度やっても出られなかった（12/22 レビュー）
            //   ルームに残っている名前は、ホスト（サーバー）が 90秒で外す（RoomCore.MemberTimeoutMs）
            //   ルームが無い（404）などの答えがあったときと、ホストの解散の失敗は、今までどおり Update で知らせる
            catch (Exception e) when (!room.Host && (e is HttpRequestException { StatusCode: null } or OperationCanceledException or IOException))
            {
                told = false;
            }
            return () =>
            {
                // 解散の通信に失敗してルームに残った場合は、同じ AUTO で演奏を続ける。
                bots?.Stop();
                connector!.Closed(room);
                Outside();
                if (connector.CanList) Refresh();
                if (!told) message = "ホストから応答がなかったため、ルームから退出しました";
            };
        });
        leaving = true;
        message = room.Host ? "ルームを解散しています…" : "ルームから退出しています…";   // 答えを待つ間（最大8秒ほど）、止まって見えないように
    }

    // 曲が決まっていないとき：つぎの曲・プレイヤー・チャット
    void DrawLobby()
    {
        RoomClient room = client!;
        Rectangle card = new(64, 176, 1186, 424);
        const float middle = 657f;
        Panel(card, 36);
        bool again = matchState == "finished" && offer.Length == 4 && DanOffer == style.IsDan;   // 遊び方を変えたら、選び直し
        string thing = style.IsDan ? "段位" : "曲";
        FontManager.Draw(again ? "さっきの" + thing : "つぎの" + thing, 104, 206, 26, Gui.SubTextColor);
        DrawBatonRule();
        DrawPlayStyle(new(778, 196, 448, 48));
        string picker = members.FirstOrDefault(m => m.Picker)?.Plate.Name ?? "ホスト";

        if (danCustom) { DrawDanCustom(); DrawPlayers(); return; }
        if (offering) Loading(style.IsDan ? "課題曲を送信しています…" : "曲を送信しています…", middle, 350);
        else if (again)
        {
            DrawSongBoard(new(104, 262, 1106, 124), -1);
            if (!style.IsDan) DrawCourses(middle, 402);
            if (CanPick)
            {
                if (Gui.PrimaryButton(new(337, 506, 310, 72), thing + "を選ぶ", 30)) { Open = false; return; }
                // 配布中の曲で、もう一度準備を始める
                if (Gui.Button(new(667, 506, 310, 72), $"同じ{thing}でもう一度", 28) && !Busy)
                    Run(async () =>
                    {
                        await room.StartMatch(digest);
                        return () => { next = 0; message = ""; };
                    });
            }
            else if (room.Host)
            {
                Gui.DrawCentered($"{picker} が次の{thing}を選んでいます", new(104, 510, 660, 60), 28, Gui.SakuraColor);
                TakeBack(new(790, 510, 400, 60));
            }
            else Gui.DrawCentered($"{picker} が次の{thing}を選んでいます", new(104, 510, 1106, 60), 28, Gui.SakuraColor);
        }
        else
        {
            Gui.DrawCentered("まだ選ばれていません", new(104, 286, 1106, 76), 50, Gui.TextColor);
            Gui.DrawCentered(CanPick ? $"選曲担当：{picker}（あなた）" : $"選曲担当：{picker}", new(104, 370, 1106, 44), 28, Gui.SakuraColor);
            if (CanPick)
            {
                Rectangle button = new(457, 440, 400, 90);
                Gui.Glow(button, 14, Gui.AccentColor, 0.5f + 0.4f * MathF.Sin((float)AppWindow.GetTime() * 3f));
                if (Gui.PrimaryButton(button, thing + "を選ぶ", 38)) { Open = false; return; }
                Gui.DrawCentered("曲を持っていない人には自動で送信されます。共有が許可されている曲のみ使用してください", new(104, 548, 1106, 34), 20, Gui.MutedTextColor);
            }
            else
            {
                Gui.DrawCentered($"{thing}が決まるまで、しばらくお待ちください", new(104, 440, 1106, 44), 24, Gui.SubTextColor);
                if (room.Host) TakeBack(new(457, 506, 400, 64));
            }
        }

        DrawPlayers();
    }

    void DrawPlayers()
    {
        RoomClient room = client!;
        FontManager.Draw("プレイヤー", 64, 628, 28, Gui.SubTextColor);
        if (room.Host)
        {
            // 選曲担当の決め方（ホストだけ）
            FontManager.Draw("カードを押すと、選曲担当を変更できます", 222, 634, 20, Gui.MutedTextColor);
            if (Gui.Button(new(650, 614, 250, 50), "ランダムで決める", 24)) SetPicker(0);
            bool on = Gui.Checkbox(new(930, 616, 312, 46), "1曲ごとに交代", rotate);
            if (on != rotate)
            {
                rotate = on;
                Run(async () => { await room.Rotate(on); return () => next = 0; });
            }
        }
        else if (rotate) FontManager.Draw("選曲担当は、参加した順に1曲ごとに交代します", 222, 634, 20, Gui.MutedTextColor);
        for (int i = 0; i < roomMax; i++)
        {
            Rectangle slot = new(64 + i % 4 * 298, 676 + i / 4 * 176, 282, 160);
            if (i < members.Length) DrawSeat(slot, members[i]);
            else if (i - members.Length < autos.Length) DrawAutoSeat(slot, autos[i - members.Length]);
            else DrawEmptySeat(slot, i);
        }
        DrawChat(ChatColumn, false);
    }

    // 選曲担当を決める（ホストだけ。no は入った順の番号、0 ならランダム）
    void SetPicker(int no)
    {
        if (Busy) return;
        var room = client!;
        Run(async () => { await room.Pick(no); return () => { next = 0; message = ""; }; });
    }

    // ホストが選曲担当を取り戻すボタン
    void TakeBack(Rectangle area)
    {
        if (Gui.Button(area, "選曲担当を自分に戻す", 26) && members.FirstOrDefault(m => m.Me) is { } me) SetPicker(me.No);
    }

    // 遊び方の切り替え（選曲担当かホスト）
    //   決まり（12/22 たけらい）：曲を選べるのは、どの遊び方でも選曲担当だけ。
    //   難易度は、仲良く演奏ならひとりずつ選べる。バトンタッチ演奏と段位道場は、選曲担当が決めたものに全員そろえる
    void DrawPlayStyle(Rectangle area)
    {
        SmoothShapes.Rectangle(area, area.Height / 2, Gui.BoxColor);
        SmoothShapes.Border(area, area.Height / 2, 1.5f, Gui.BorderColor);
        string[] kinds = ["仲良く演奏", "バトンタッチ", "段位道場"];
        int now = style.IsDan ? 2 : style.Baton ? 1 : 0;
        float width = (area.Width - 8) / kinds.Length;
        for (int i = 0; i < kinds.Length; i++)
        {
            Rectangle box = new(area.X + 4 + i * width, area.Y + 4, width, area.Height - 8);
            string text = kinds[i];
            bool on = i == now;
            if (on) SmoothShapes.Rectangle(box, box.Height / 2, Gui.AccentColor);
            Gui.DrawCentered(text, box, 21, on ? Gui.OnAccentColor : Gui.IsMouseOver(box) && CanStyle ? Gui.TextColor : Gui.SubTextColor);
            if (on || !Gui.Clicked(box)) continue;
            if (CanStyle)
            {
                danCustom = false;
                SetStyle(i == 2 ? style.WithDan(DanMode.Shared) : style.WithDan(DanMode.None) with { Baton = i == 1 });
            }
            else message = "遊び方を変更できるのは、選曲担当とホストのみです";
        }
    }

    bool CanStyle => CanPick || client!.Host;

    void SetStyle(PlayStyle value)
    {
        if (value == style || offering) return;
        style = value;
        var room = client!;
        Run(async () => { await room.Style(value); return () => { next = 0; message = ""; }; });
    }

    // バトンタッチの決まり：何小節ごとに交代するか・順番・次の人を隠すか（曲の板の上の1行）
    void DrawBatonRule()
    {
        if (!style.Baton && !style.IsDan) return;
        if (!CanStyle)
        {
            FitText(StyleText(style), 226, 208, 536, 23, Gui.SakuraColor);
            return;
        }
        float x = 222;
        if (style.IsDan)
        {
            // 段位の遊び方：押すたびに バトンタッチ → ゲージ共有 → 個別ゲージ
            if (Gui.Button(new(x, 197, 150, 46), DanModeNames[(int)style.Dan], 21)) SetStyle(style.WithDan((DanMode)((int)style.Dan % 3 + 1)));
            x += 158;
            if (style.Dan == DanMode.Shared)
            {
                if (Gui.Button(new(x, 197, 190, 46), $"難しさ：{style.LevelName}", 20)) NextLevel();
                if (Gui.Button(new(x + 198, 197, 180, 46), "倍率を設定する", 18)) danCustom = !danCustom;
            }
            if (!style.Baton) return;
        }
        // 段位のときは、左に遊び方のボタンがある分だけつめる
        float bars = style.IsDan ? 62 : 80, order = style.IsDan ? 116 : 150;
        if (Gui.Button(new(x, 197, 38, 46), "−", 26)) SetStyle(style with { Bars = Math.Max(1, style.Bars - 1) });
        Gui.DrawCentered($"{style.Bars}小節", new(x + 38, 197, bars, 46), style.IsDan ? 19 : 22, Gui.TextColor);
        if (Gui.Button(new(x + 38 + bars, 197, 38, 46), "＋", 26)) SetStyle(style with { Bars = Math.Min(PlayStyle.MaxBars, style.Bars + 1) });
        x += 84 + bars;
        if (Gui.Button(new(x, 197, order, 46), PlayStyle.OrderNames[style.Order], style.IsDan ? 17 : 21)) SetStyle(style with { Order = (style.Order + 1) % PlayStyle.OrderNames.Length });
        x += order + 8;
        if (style.IsDan)   // 場所がせまいので、押して切り替えるボタン
        {
            if (Gui.Button(new(x, 197, 770 - x, 46), style.HideNext ? "次：隠す" : "次：見せる", 17)) SetStyle(style with { HideNext = !style.HideNext });
            return;
        }
        bool hide = Gui.Checkbox(new(x, 197, 772 - x, 46), "次の担当を隠す", style.HideNext);
        if (hide != style.HideNext) SetStyle(style with { HideNext = hide });
    }

    static readonly string[] DanModeNames = ["", "バトンタッチ", "ゲージ共有", "個別ゲージ"];
    bool danCustom;   // ゲージ共有の倍率を決める板を出しているか

    // ノーマル → ハード → ベリーハード → ノーマル（自分で決めた数字のときは、ノーマルへ）
    void NextLevel()
    {
        var level = PlayStyle.Levels[(Array.FindIndex(PlayStyle.Levels, l => l.Name == style.LevelName) + 1) % PlayStyle.Levels.Length];
        SetStyle(style with { Need = level.Need, Allow = level.Allow });
    }

    // ゲージ共有の倍率を自分で決める（0.10〜10.00倍）
    void DrawDanCustom()
    {
        if (!style.IsDan || style.Dan != DanMode.Shared || !CanStyle) { danCustom = false; return; }
        void Row(string title, string note, float y, int value, Func<int, PlayStyle> set)
        {
            FontManager.Draw(title, 124, y, 26, Gui.TextColor);
            FontManager.Draw(note, 124, y + 36, 20, Gui.MutedTextColor);
            (string Text, int Step)[] steps = [("−0.50", -50), ("−0.05", -5), ("＋0.05", 5), ("＋0.50", 50)];
            for (int i = 0; i < steps.Length; i++)
                if (Gui.Button(new(620 + i * 118 + (i >= 2 ? 118 : 0), y + 4, 110, 54), steps[i].Text, 22))
                    SetStyle(set(Math.Clamp(value + steps[i].Step, PlayStyle.MinRate, PlayStyle.MaxRate)));
            Gui.DrawCentered($"×{value / 100.0:0.00}", new(856, y + 4, 110, 54), 30, Gui.SakuraColor);
        }
        Row("必要な数（良・連打・スコアなど）", "大きいほど難しくなります", 274, style.Need, v => style with { Need = v });
        Row("許容される数（可・不可）", "小さいほど難しくなります", 374, style.Allow, v => style with { Allow = v });
        Gui.DrawCentered("「元の条件 × 人数」に、この倍率を掛けます。良・叩けた数の上限は、音符の数です", new(104, 462, 1106, 34), 20, Gui.MutedTextColor);
        if (Gui.PrimaryButton(new(517, 512, 280, 64), "決定", 28)) danCustom = false;
    }

    static string DanText(PlayStyle style) => style.Dan switch
    {
        DanMode.Baton => "段位・" + BatonText(style),
        DanMode.Shared => $"段位・ゲージ共有　{style.LevelName}"
            + (style.LevelName == "カスタム" ? $"（必要な数 ×{style.Need / 100.0:0.00}・許容される数 ×{style.Allow / 100.0:0.00}）" : ""),
        _ => "段位・個別ゲージ　1人ずつ合否を判定します",
    };

    static string StyleText(PlayStyle style) => style.IsDan ? DanText(style) : BatonText(style);

    static string BatonText(PlayStyle style) =>
        $"バトンタッチ　{style.Bars}小節ごと・{PlayStyle.OrderNames[style.Order]}{(style.HideNext ? "・次の担当は直前に表示" : "")}";

    // 人が入ってきたときの動き：下から上がってきて、少し行きすぎて戻る（0 → 1）
    float JoinMotion(int no)
    {
        float t = joinedAt.TryGetValue(no, out double at) ? (float)(AppWindow.GetTime() - at) / JoinSeconds : 1f;
        if (t >= 1f) return 1f;
        float u = t - 1f;
        return 1f + 2.7f * u * u * u + 1.7f * u * u;
    }

    // 「ホスト」（ふちだけの札）と「選曲担当」（色の付いた札）。どちらでもなければ何も描かず false
    static bool Roles(RoomMember member, float x, float y, float height)
    {
        if (member.Host) x = Pill("ホスト", x, y, height, false);
        if (member.Picker) Pill("選曲担当", x, y, height, true);
        return member.Host || member.Picker;
    }

    // AUTO の1マス：ホストは「外す」を押せる
    void DrawAutoSeat(Rectangle slot, RoomAuto auto)
    {
        slot.Y += 44f * (1f - JoinMotion(auto.No));
        SmoothShapes.Rectangle(slot, 26, Gui.BoxColor);
        SmoothShapes.Border(slot, 26, 1.5f, Gui.BorderColor);
        NamePlate.Draw(PlayerDataStore.GuestSlot, 0, slot.X + 6, slot.Y + 22, 0.8f, 1f, new NamePlateConfig { Name = auto.Name });
        Pill("AUTO", slot.X + 18, slot.Y + 106, 30, false);
        if (client!.Host && Gui.Button(new(slot.X + 184, slot.Y + 100, 80, 42), "外す", 20)) RemoveAuto(auto.No);
    }

    // 空きの1マス：ホストは、押して AUTO を入れられる（12/22 たけらい「ここらへんでぼっとの追加できるようにしたい」）
    void DrawEmptySeat(Rectangle slot, int index)
    {
        if (!client!.Host)
        {
            SmoothShapes.Border(slot, 26, 1.5f, Gui.BorderColor);
            Gui.DrawCentered("空き", slot, 26, Gui.MutedTextColor);
            return;
        }
        if (botSlot != index)
        {
            SmoothShapes.Border(slot, 26, 1.5f, Gui.BorderColor);
            Gui.DrawCentered("空き", new(slot.X, slot.Y + 16, slot.Width, 50), 22, Gui.MutedTextColor);
            if (Gui.Button(new(slot.X + 36, slot.Y + 76, 210, 54), "＋ AUTO を追加", 21)) botSlot = index;
            return;
        }
        SmoothShapes.Rectangle(slot, 26, Gui.BoxColor);
        SmoothShapes.Border(slot, 26, 2f, Gui.AccentColor);
        Gui.DrawCentered("AUTO の精度", new(slot.X, slot.Y + 6, slot.Width, 34), 19, Gui.SubTextColor);
        for (int i = 0; i < BotLevels.Length; i++)
        {
            if (!Gui.Button(new(slot.X + 14 + i % 2 * 130, slot.Y + 44 + i / 2 * 54, 124, 46), BotSkill.Name(BotLevels[i]), 20)) continue;
            AddAuto(BotLevels[i]);
            botSlot = -1;
            return;
        }
        if (Gui.Clicked(new(0, 0, 1920, 1080)) && !Gui.IsMouseOver(slot)) botSlot = -1;   // 外を押したら閉じる
    }

    // プレイヤーの1マス：ネームプレートと、ホスト・選曲担当の札
    void DrawSeat(Rectangle slot, RoomMember member)
    {
        slot.Y += 44f * (1f - JoinMotion(member.No));
        // ホストは、カードを押してその人を選曲担当にできる（自分のカードなら取り戻す）
        bool canGive = client!.Host && !member.Picker && !offering, hover = canGive && Gui.IsMouseOver(slot);
        if (canGive && Gui.Clicked(slot)) SetPicker(member.No);
        SmoothShapes.Rectangle(slot, 26, hover ? Gui.BoxHoverColor : Gui.BoxColor);
        SmoothShapes.Border(slot, 26, member.Me ? 3f : 1.5f, member.Me || hover ? Gui.AccentColor : Gui.BorderColor);
        NamePlate.Draw(PlayerDataStore.GuestSlot, 0, slot.X + 6, slot.Y + 22, 0.8f, 1f, member.Plate);
        if (hover)
        {
            Gui.DrawCentered("選曲担当にする", new(slot.X + 10, slot.Y + 98, slot.Width - 20, 46), 23, Gui.SakuraColor);
            return;
        }
        if (!Roles(member, slot.X + 18, slot.Y + 106, 30))
            FontManager.Draw(member.Me ? "あなた" : "参加中", slot.X + 24, slot.Y + 110, 22, Gui.SubTextColor);
        if (!member.Picker) return;
        // 点滅する丸：外へ広がりながら消える輪
        Vector2 at = new(slot.X + slot.Width - 34, slot.Y + 121);
        float wave = (float)(AppWindow.GetTime() % 1.6 / 1.6);
        SmoothShapes.Ring(at, 6 + 14 * wave, 8 + 14 * wave, Gui.WithAlpha(Gui.AccentColor, 0.7f * (1f - wave)));
        SmoothShapes.Circle(at, 7, Gui.AccentColor);
    }

    // 準備の画面の1行：ネームプレート・選んだ難易度（スキンの札）・準備のようす
    //   member は、AUTO のとき null（auto に番号）。ホストは、準備OKを押すまで AUTO を外せる。
    //   ホスト・選曲担当の札は、右はしの準備のようすの上に出す
    void DrawReady(int index, RoomMember? member, NamePlateConfig plate, int course, bool ok, int auto = 0)
    {
        bool me = member?.Me == true;
        Rectangle area = new(260 + index % 2 * 708, 470 + index / 2 * 92, 692, 82);
        if (ok) Gui.Glow(area, 20, Gui.AccentColor, 0.3f);
        SmoothShapes.Rectangle(area, 20, Gui.BoxColor);
        SmoothShapes.Border(area, 20, me || ok ? 2.5f : 1.5f, me || ok ? Gui.AccentColor : Gui.BorderColor);
        NamePlate.Draw(PlayerDataStore.GuestSlot, 0, area.X + 14, area.Y + 7, 0.85f, 1f, plate);
        bool roles = member != null && Roles(member, area.X + 494, area.Y + 8, 26);
        float stateY = roles ? area.Y + 32 : area.Y, stateHeight = roles ? 48 : area.Height;
        bool removable = auto != 0 && client!.Host && !readyOk;
        if (removable && Gui.Button(new(area.X + 536, area.Y + 19, 90, 44), "外す", 21)) RemoveAuto(auto);
        if (auto != 0 && DanOffer)
        {
            Gui.DrawCentered("段位には参加しません", new(area.X + 306, area.Y, 226, area.Height), 21, Gui.MutedTextColor);
            return;
        }
        if (course < 0 && auto != 0)
        {
            Gui.DrawCentered("ホストと同じ難易度", new(area.X + 306, area.Y, 220, area.Height), 21, Gui.MutedTextColor);
            return;
        }
        if (course < 0)
        {
            Gui.DrawCentered(DanOffer ? "課題曲を受信しています…" : "曲・難易度を選んでいます…", new(area.X + 316, stateY, 362, stateHeight), 23, Gui.MutedTextColor);
            return;
        }
        if (DanOffer) { }   // 段位は難易度を選ばない
        else if (boxSong != null) SongSelectScene.DrawChip((CourseType)course, LevelOf(course), new(area.X + 330, area.Y + 7, 139, 68), 1f);
        else Gui.DrawCentered(Chart.GetCourseName((CourseType)course), new(area.X + 330, area.Y, 139, area.Height), 24, SongSelectScene.CourseColor((CourseType)course));
        if (removable) return;
        Gui.DrawCentered(ok ? "準備OK！" : "準備中…", new(area.X + 484, stateY, 194, stateHeight), 28, ok ? UiTheme.P.Success : Gui.SubTextColor);
    }

    // 曲が決まってから演奏が始まるまで：曲を受け取る → 難易度（SongSelectScene）→ 準備OK
    void DrawMatch()
    {
        RoomClient room = client!;
        Panel(new(220, 184, 1480, 764), 36);
        bool playing = matchState == "playing";
        string tag = playing ? "演奏中" : "準備中";
        Pill(tag, 960 - (FontManager.Measure(tag, 46 * 0.62f).X + 46) / 2, 161, 46, true);
        FontManager.Draw(OfferName().Genre, 266, 208, 22, Gui.SakuraColor);
        if (style.Baton || style.IsDan)
        {
            string rule = StyleText(style);
            FontManager.Draw(rule, 1654 - FontManager.Measure(rule, 22).X, 208, 22, Gui.SakuraColor);
        }
        DrawSongBoard(new(260, 238, 1400, 120), readyCourse);
        if (playing)
        {
            if (DanOffer) DrawDanSongs(960, 404); else DrawCourses(960, 400);
            Gui.DrawCentered(matchMe && returned != matchId ? "まもなく始まります！" : "演奏中です。終了までお待ちください", new(260, 580, 1400, 70), 42, Gui.TextColor);
            DrawChatBar(new(460, 972, 1000, 60));
            return;
        }

        // 曲名の下の段：選ぶ前は、この曲の難易度。選んだあとは、ホストだけ AUTO を入れるボタン
        if (DanOffer) DrawDanSongs(960, 376);
        else if (readyCourse < 0) DrawCourses(960, 372);
        else if (room.Host && !readyOk && members.Length + autos.Length < roomMax) DrawAddBot();

        int index = 0;
        foreach (var member in members.Take(roomMax)) DrawReady(index++, member, member.Plate, member.Course, member.Ok);
        foreach (var auto in autos.Take(roomMax - index))
            DrawReady(index++, null, new NamePlateConfig { Name = auto.Name }, auto.Course, auto.Course >= 0, auto.No);

        // 次にすること
        Rectangle prompt = new(610, 854, 700, 74);
        if (readyCourse < 0)
        {
            if (songPath == null && receiving == null && receiveFor == digest)
            {
                if (Gui.PrimaryButton(prompt, "再受信する", 32)) { receiveFor = ""; message = ""; }
            }
            else if (songPath == null || openDifficulty || SongList.ScanRequested || SongList.IsScanning)
                Loading(songPath != null ? "曲を準備しています…" : DanOffer ? "課題曲を受信しています…" : "曲を受信しています…", 960, 848);
            else if (DanOffer) Loading("段位を準備しています…", 960, 848);
            else if (!CanChooseCourse) Loading("選曲担当が難易度を選んでいます…", 960, 848);
            else if (GlowButton(prompt, "ドンで難易度を選ぶ")) openDifficulty = true;
        }
        else if (readyOk) Gui.DrawCentered("準備OK！　ほかの人を待っています", prompt, 32, Gui.TextColor);
        else if (GlowButton(prompt, "ドンで準備OK！")) SetOk(true);

        // 下の段
        float x = 220;
        bool Small(string text)
        {
            bool clicked = Gui.Button(new(x, 972, 220, 60), text, 24);
            x += 236;
            return clicked;
        }
        // 準備OKのまま選曲に行くと、選んでいる間に始まってしまうので、取り消すまで出さない
        if (CanPick && !readyOk && Small(style.IsDan ? "段位を変更" : "曲を変える")) { Open = false; return; }
        if (room.Host && !CanPick && !readyOk && Small("選曲担当を自分に戻す") && members.FirstOrDefault(m => m.Me) is { } mine) SetPicker(mine.No);
        // 準備をやめて、曲を選ぶ前の画面へ（12/22 たけらい「この状態から戻れない」）
        if ((CanPick || room.Host) && !readyOk && Small("準備を取り消す")) CancelMatch();
        if (readyCourse >= 0 && CanChooseCourse && Small("難易度を変更")) { Reselect(); return; }
        // 受け取れない人などがいても始められるように（ホストだけ）
        if (room.Host && readyOk && members.Any(m => !m.Ok) && Small("待たずに始める"))
        {
            string id = matchId;
            Run(async () => { await room.Go(id); return () => next = 0; });
        }
        DrawChatBar(new(x, 972, 1700 - x, 60));
    }

    // 段位の課題曲（隠してある曲は ？？？）と、合格ゲージ
    DanCourse? danShown;
    string danShownFor = "";
    void DrawDanSongs(float centerX, float y)
    {
        if (songPath == null) return;
        if (danShownFor != songPath)
        {
            danShownFor = songPath;
            danShown = LoadDan(songPath);
        }
        if (danShown == null) return;
        string songs = string.Join("　", danShown.Songs.Select((s, i) => $"{i + 1}. {(s.IsHidden ? "？？？" : s.Title)}"));
        float size = 28 * Math.Min(1f, 1360 / Math.Max(1f, FontManager.Measure(songs, 28).X));
        Gui.DrawCentered(songs, new(centerX - 700, y, 1400, 40), size, Gui.TextColor);
        if (danShown.Gauge.Red > 0) Gui.DrawCentered($"合格ゲージ {danShown.Gauge.Red}% 以上", new(centerX - 700, y + 44, 1400, 32), 22, Gui.SubTextColor);
    }

    // 受け取った段位を読む（曲名・★・音符の数も入れる）。遊べなければ null
    internal static DanCourse? LoadDan(string json)
    {
        DanCourse dan = DanJson.ReadCourse(json);
        DanList.FillSongInfo(dan);
        return dan.Playable ? dan : null;
    }

    static bool GlowButton(Rectangle area, string text)
    {
        Gui.Glow(area, 14, Gui.AccentColor, 0.55f + 0.45f * MathF.Sin((float)AppWindow.GetTime() * 4f));
        return Gui.PrimaryButton(area, text, 36);
    }

    // AUTO を入れる（ホストだけ）。難易度はホストと同じ。入れた AUTO は席に残る
    void DrawAddBot()
    {
        FontManager.Draw("AUTO を追加", 540, 398, 24, Gui.SubTextColor);
        for (int i = 0; i < BotLevels.Length; i++)
            if (Gui.Button(new(740 + i * 162, 386, 150, 52), BotSkill.Name(BotLevels[i]))) AddAuto(BotLevels[i]);
    }
}
