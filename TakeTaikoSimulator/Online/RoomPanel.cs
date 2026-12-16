using System.Text;
using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.Online;

internal sealed class RoomPanel
{
    enum Page { Home, Create, Join, Match, Inside }
    Page page;
    readonly TextInputBuffer input = new(), password = new();
    bool secret;
    static readonly string[] Modes = ["public", "password", "invite"];
    static readonly string[] Labels = ["公開", "合言葉", "招待制"];
    int mode, offset;
    string[] rooms = [], offer = [];
    string message = "", digest = "", count = "";
    RoomClient? client;
    Task<Action>? pending;
    long next;
    public bool Open { get; private set; }
    public DuelRoom? Duel { get; private set; }
    public bool Member => page == Page.Inside;

    public void Show()
    {
        Open = true;
        Duel = null;
        if (Member) return;
        try
        {
            client = new RoomClient(OnlineSettings.Relay());
            Refresh();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or UriFormatException or ArgumentException)
        {
            message = "ルーム・対戦用の中継サーバーが未設定です";
            client = null;
        }
    }

    void Refresh()
    {
        Run(async () =>
        {
            var list = (await client!.List()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(' ', 3)).Where(p => p.Length == 3 && p[0].Length == 32)
                .Select(p => p[0] + " " + p[1] + "/8  " + p[2]).ToArray();
            return () => { rooms = list; offset = 0; };
        });
    }

    void Run(Func<Task<Action>> work)
    {
        if (pending == null) pending = Task.Run(work);
    }

    void Form(Page target, string value = "")
    {
        page = target;
        input.Reset(value);
        password.Reset("");
        secret = false;
        message = "";
    }

    public void Back()
    {
        if (pending != null && page != Page.Home) return;
        if (page is Page.Join or Page.Create or Page.Match) Form(Page.Home);
        else if (!Member) Open = false;
        else message = client!.Host ? "ルームを終了するには「解散」を押してください" : "「退出」でルームを抜けます";
    }

    public void Exit()
    {
        if (Member) _ = client!.Leave();
    }

    public void Update()
    {
        if (pending is { IsCompleted: true } result)
        {
            pending = null;
            try { result.GetAwaiter().GetResult()(); }
            catch (HttpRequestException e)
            {
                if (Member && e.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized)
                    Form(Page.Home);
                message = (int?)e.StatusCode switch
                {
                    401 => "合言葉・招待コードまたは参加資格を確認してください",
                    404 => "ルームが見つかりません",
                    409 => "満室またはサーバーが混雑しています",
                    _ => "サーバーに接続できませんでした"
                };
            }
            catch (Exception) { message = "処理に失敗しました。譜面・音源・保存先を確認してください"; }
        }
        if (pending != null) return;
        if (Member && Environment.TickCount64 >= next)
        {
            next = Environment.TickCount64 + 5000;
            Run(async () =>
            {
                string[] state = (await client!.Status()).Split('\n');
                string[] info = state.Length == 3 && state[2].Length > 0
                    ? Encoding.UTF8.GetString(Convert.FromBase64String(state[2])).Split('\n') : [];
                return () => { count = state[0]; digest = state[1]; offer = info; };
            });
        }
        if (!Open || page is not (Page.Create or Page.Join or Page.Match)) return;
        var field = secret ? password : input;
        int max = secret ? 32 : page == Page.Create ? 24 : 65;
        bool composing = WindowsIme.IsComposing;
        WindowsIme.RequestTextInput(new Rectangle(540, secret ? 535 : 330, 840, 64), new(552, secret ? 546 : 342));
        for (int c; (c = Raylib.GetCharPressed()) > 0;)
            if (!composing && Rune.IsValid(c) && !Rune.IsControl(new Rune(c))) field.Insert(char.ConvertFromUtf32(c), max);
        string ime = WindowsIme.TakeResultText();
        field.Insert(ime, max);
        if (!composing && ime.Length == 0 && (Raylib.IsKeyPressed(KeyboardKey.Backspace) ||
            Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace))) field.Backspace();
    }

    static void Label(string text, int y, int size = 30)
    {
        float width = FontManager.Measure(text, size).X;
        FontManager.Draw(text, 540, y, width > 840 ? size * 840 / width : size, Color.White);
    }

    void Field(TextInputBuffer field, int y, bool hidden)
    {
        Rectangle area = new(540, y, 840, 62);
        Raylib.DrawRectangleRec(area, new Color(34, 51, 73, 255));
        if (Gui.Clicked(area)) secret = hidden;
        string text = hidden ? new string('*', field.Text.Length) : field.Text;
        if (secret == hidden) text += WindowsIme.CompositionText + "│";
        Label(text, y + 12);
    }

    void Submit(bool create)
    {
        string name = input.Text.Trim(), pass = password.Text;
        if (name.Length == 0 || create && name.Length > 24) { message = "入力内容を確認してください"; return; }
        if (create && mode == 1 && string.IsNullOrWhiteSpace(pass)) { message = "合言葉を入力してください"; return; }
        Run(async () =>
        {
            await client!.Enter(create, name, Modes[mode], pass);
            return () =>
            {
                Form(Page.Inside);
                count = ""; digest = ""; next = 0;
                message = create ? "ルーム作成完了" : "ルームに参加しました";
            };
        });
    }

    public void Draw(SongEntry? song, string genre)
    {
        Raylib.ClearBackground(new Color(20, 38, 64, 255));
        Gui.ResetClip();
        Raylib.DrawRectangle(0, 0, 1920, 1080, new Color(0, 0, 0, 170));
        Raylib.DrawRectangle(470, 142, 980, 796, new Color(16, 28, 49, 252));
        Label(page switch { Page.Create => "ルームを作る", Page.Join => "ルームに参加",
            Page.Match => "1対1対戦", Page.Inside => $"{client!.Name}　{count} / 8", _ => "オンライン" }, 190, 44);
        Label(message, 770, 26);
        if (page == Page.Home)
        {
            if (EosLogin.Status.Length > 0) Label(EosLogin.Status, 900, 22);
            if (EosLogin.CanRetry && Gui.Button(new(1090, 834, 290, 58), "EOSに再接続")) EosLogin.Start();
        }
        if (!Member && Gui.Button(new(540, 834, 260, 58), "戻る")) { Back(); return; }
        if (pending != null) { Label("通信中…", 370); return; }
        if (Member && client!.Host && Gui.Button(new(540, 834, 310, 58), "曲を選ぶ"))
        {
            Open = false;
            return;
        }
        if (client == null)
        {
            if (EosLogin.Available) Label("EOSのログイン状態は画面下部に表示されます。", 400);
            Label("ルーム・対戦には中継サーバーの設定が必要です。", 470, 26);
            return;
        }
        if (page == Page.Match)
        {
            Label("対戦相手と同じ合言葉を入力してください（8文字以上）", 430, 26);
            Field(password, 535, true);
            if (Gui.PrimaryButton(new(980, 834, 400, 58), "曲を選ぶ"))
            {
                Duel = DuelRoom.FromPassphrase(client.Server, password.Text);
                if (Duel == null) message = "合言葉は8文字以上必要です";
                else { password.Reset(""); Open = false; }
            }
            return;
        }
        if (page == Page.Home && Gui.Button(new(1090, 180, 290, 62), "1対1対戦"))
        {
            Form(Page.Match);
            secret = true;
            return;
        }
        if (page == Page.Home)
        {
            if (Gui.PrimaryButton(new(540, 275, 400, 64), "ルームを作る")) Form(Page.Create);
            if (Gui.Button(new(980, 275, 400, 64), "ID・招待コードで参加")) Form(Page.Join);
            Label("公開ルーム", 376);
            if (Gui.Button(new(1120, 361, 260, 55), "更新")) Refresh();
            foreach (var (line, i) in rooms.Skip(offset).Take(4).Select((v, i) => (v, i)))
                if (Gui.Button(new(540, 430 + i * 65, 840, 58), line[33..]))
                {
                    Form(Page.Join, line[..32]);
                    Submit(false);
                }
            if (offset > 0 && Gui.Button(new(540, 695, 160, 52), "前へ")) offset -= 4;
            if (offset + 4 < rooms.Length && Gui.Button(new(1220, 695, 160, 52), "次へ")) offset += 4;
        }
        else if (page is Page.Create or Page.Join or Page.Match)
        {
            bool create = page == Page.Create;
            Label(create ? "ルーム名（24文字まで）" : "ルームID または 招待コード", 276);
            Field(input, 330, false);
            if (create)
            {
                for (int i = 0; i < 3; i++)
                {
                    Rectangle area = new(540 + i * 285, 415, 270, 58);
                    if (mode == i ? Gui.PrimaryButton(area, Labels[i]) : Gui.Button(area, Labels[i]))
                    { mode = i; secret = mode == 1; }
                }
            }
            else if (Gui.Button(new(540, 410, 300, 55), "貼り付け"))
            {
                string code = (Raylib.GetClipboardText_() ?? "").Trim();
                if (code.Length <= 65 && !code.Any(char.IsControl)) input.Reset(code);
            }
            if (!create || mode == 1)
            {
                Label(create ? "合言葉" : "合言葉（必要な場合）", 492);
                Field(password, 535, true);
            }
            if (Gui.PrimaryButton(new(980, 834, 400, 58), create ? "作成" : "参加")) Submit(create);
        }
        else
        {
            Label(Labels[Array.IndexOf(Modes, client.Mode)], 270);
            if (client.Mode != "invite" && Gui.Button(new(540, 335, 420, 62), "ルームIDをコピー"))
            { Raylib.SetClipboardText(client.Id); message = "IDをコピーしました"; }
            if (client.Host && client.Mode == "invite" && Gui.Button(new(540, 335, 600, 62), "使い切り招待コードを発行・コピー"))
                Run(async () =>
                {
                    string code = await client.Invite();
                    return () => { Raylib.SetClipboardText(code); message = "コピー完了。再発行すると前のコードは無効です"; };
                });
            if (client.Host)
            {
                Label(song == null ? "「曲を選ぶ」で曲を決定してください" : $"{genre}　{song.Title}", 460);
                Label("配布許可のある曲だけを共有してください", 530, 26);
                if (song != null && Gui.PrimaryButton(new(540, 608, 540, 64), "選択曲を配布"))
                    Run(async () =>
                    {
                        await client.Upload(SharedSong.Pack(song.TjaPath, genre));
                        return () => message = "配布しました";
                    });
            }
            else if (digest.Length == 64 && offer.Length == 4)
            {
                Label(offer[3], 440);
                Label("受信すると Songs に保存されます", 515, 26);
                if (Gui.PrimaryButton(new(540, 608, 540, 64), "受信して保存"))
                {
                    var library = SongList.Categories.SelectMany(c => c.Songs).Select(s => s.TjaPath).ToArray();
                    string root = SongList.SongsFolder;
                    Run(async () =>
                    {
                        if (SharedSong.Owned(library, offer)) return () => message = "すでに持っている曲です";
                        byte[] data;
                        try { data = await client.Download(digest); }
                        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.BadRequest)
                        {
                            // 12/16：押す直前にホストが別の曲を配った（サーバーの曲が変わっていた）。すぐ表示を更新する
                            return () => { next = 0; message = "配布される曲が変わりました。表示が変わってから、もう一度押してください"; };
                        }
                        if (!SharedSong.Describe(data).SequenceEqual(offer)) throw new InvalidDataException();
                        bool saved = SharedSong.Save(root, library, data, digest);
                        return () =>
                        {
                            if (saved) SongList.StartScan();
                            message = saved ? "保存完了。曲の一覧を更新します" : "すでに持っている曲です";
                        };
                    });
                }
            }
            else Label("ホストからの配布を待っています", 460);
            if (Gui.Button(new(1110, 834, 270, 58), client.Host ? "解散" : "退出"))
                Run(async () => { await client.Leave(); return () => { Form(Page.Home); Refresh(); }; });
        }
    }
}
