using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// フィードバックを書く画面（モード選択の「フィードバック」から）
//   11/26 たけらい「UIダサい」→ ②B：Windows のウィンドウ（UpdateWindow）をやめて、ゲームの中の画面にした
//   見た目は設定画面と同じ（Gui.cs の色・角丸・光）。書いた内容は GitHub の投稿画面（ブラウザ）に渡して、そこで送る
//   Enter：送信画面へ　Shift+Enter：改行　Esc：もどる（書いた内容はゲームを閉じるまで残す）
public sealed class FeedbackScene : Scene
{
    private const int MaxLength = 1400;
    private const string IssueUrl = "https://github.com/TakeRai2708/TaikoSim/issues/new";
    private static readonly TextInputBuffer draft = new() { Multiline = true };

    // スマホは、画面いっぱいに大きく出す（12/30 たけらいのスクショ：PC の大きさのままで小さい）
    private static bool Phone => Platform.MobileHost.Active;
    private static Rectangle Panel => Phone ? new(40, 30, 1840, 1020) : new(360, 170, 1200, 740);
    private static Rectangle Box => Phone ? new(100, 200, 1720, 530) : new(420, 330, 1080, 380);
    private static Rectangle NoteCard => Phone ? new(100, 756, 1720, 88) : new(420, 736, 1080, 64);
    private static Rectangle BackButton => Phone ? new(1000, 880, 340, 120) : new(1080, 830, 190, 56);
    private static Rectangle SendButton => Phone ? new(1370, 880, 450, 120) : new(1290, 830, 210, 56);
    private static float TextSize => Phone ? 42 : 30;
    private static float LineHeight => Phone ? 62 : 44;
    private const float TextPad = 24;

    private int confirmGuard = 2;
    private string error = "";

    public override bool CanOpenSettings => false;
    public override bool IsWaitingKey => true;   // 字を打っている間は、スクショなどのキーを使わない

    public override void Enter()
    {
        while (AppWindow.GetCharPressed() != 0) { }
        WindowsIme.TakeResultText();
        Gui.Reset();
    }

    public override void OnBack()
    {
        if (WindowsIme.IsComposing) return;   // 変換中の Esc は変換の取り消し
        SceneManager.Simple(new ModeSelectScene());
    }

    public override void Update(float dt)
    {
        bool composing = WindowsIme.IsComposing;
        string old = draft.Text;
        for (int c; (c = AppWindow.GetCharPressed()) > 0;)
            if (!composing && Rune.IsValid(c) && !Rune.IsControl(new Rune(c))) draft.Insert(char.ConvertFromUtf32(c), MaxLength);
        string result = WindowsIme.TakeResultText();
        draft.Insert(result, MaxLength);
        bool own = !composing && result.Length == 0;
        if (own) MoveKeys();
        if (draft.Text != old) error = "";

        // 変換の候補は、カーソルのある行の下に出す
        Vector2 caret = CaretPosition();
        WindowsIme.RequestTextInput(new Rectangle(Box.X, caret.Y, Box.Width, LineHeight), caret, draft);

        if (!own) confirmGuard = 2;
        if (confirmGuard > 0) { confirmGuard--; return; }
        if (!TextField.Enter) return;
        if (AppWindow.IsKeyDown(KeyboardKey.LeftShift) || AppWindow.IsKeyDown(KeyboardKey.RightShift)) draft.Insert("\n", MaxLength);
        else Send();
    }

    // カーソルのキー。↑↓は、同じくらいの横の位置で行を移る。Home・End は、その行の先頭・末尾
    private void MoveKeys()
    {
        if (TextField.Pasted(lines: true) is string text) draft.Insert(text, MaxLength);
        if (TextField.Hit(KeyboardKey.Left)) draft.MoveLeft();
        if (TextField.Hit(KeyboardKey.Right)) draft.MoveRight();
        if (TextField.Hit(KeyboardKey.Backspace)) draft.Backspace();
        if (TextField.Hit(KeyboardKey.Delete)) draft.Delete();

        List<Line> lines = Layout(draft.Text);
        int row = RowOf(lines, draft.Caret);
        int move = (TextField.Hit(KeyboardKey.Down) ? 1 : 0) - (TextField.Hit(KeyboardKey.Up) ? 1 : 0);
        if (move != 0)
        {
            float x = FontManager.Measure(draft.Text[lines[row].Start..draft.Caret], TextSize).X;
            if (row + move < 0) draft.MoveHome();
            else if (row + move >= lines.Count) draft.MoveEnd();
            else MoveTo(lines, row + move, x);
        }
        else if (TextField.Hit(KeyboardKey.Home)) draft.SetCaret(lines[row].Start);
        else if (TextField.Hit(KeyboardKey.End)) MoveTo(lines, row, float.MaxValue);
    }

    // row 行目の、横の位置 x にいちばん近い字の間へ
    private static void MoveTo(List<Line> lines, int row, float x)
    {
        Line line = lines[row];
        int best = line.Start;
        float left = 0;
        foreach (string ch in TextElements(line.Text))
        {
            float right = FontManager.Measure(line.Text[..(best - line.Start + ch.Length)], TextSize).X;
            if (x <= (left + right) / 2f) break;
            best += ch.Length;
            left = right;
        }
        // 折り返した行の末尾は、次の行の先頭と同じ場所なので、1文字手前にする
        bool next = row + 1 < lines.Count && lines[row + 1].Start == best && best > line.Start;
        draft.SetCaret(best);
        if (next) draft.MoveLeft();
    }

    private static int Count(string text) => StringInfo.ParseCombiningCharacters(text).Length;

    private void Send()
    {
        draft.Insert(WindowsIme.Commit(), MaxLength);   // 変換の途中でボタンを押しても、消えないように
        if (string.IsNullOrWhiteSpace(draft.Text)) { error = "内容を入力してください"; return; }
        string url = IssueUrl + "?title=" + Uri.EscapeDataString("TakeTaiko フィードバック") + "&body=" + Uri.EscapeDataString(draft.Text);
        try
        {
            if (Platform.MobileHost.Open is { } open) open(url);
            else using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { }
            SceneManager.Simple(new ModeSelectScene());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            error = "送信画面を開けませんでした。入力した内容は保持されています";
        }
    }

    // ===== 描画 =====

    // 箱の幅で折り返した1行。Start は、文の何文字目から始まるか
    private readonly record struct Line(int Start, string Text);
    private static string? laidOut;
    private static List<Line> layout = new();

    // 箱の幅で折り返す（改行もそのまま）。同じ文なら、前の結果を使う
    private static List<Line> Layout(string text)
    {
        if (laidOut == text) return layout;
        var lines = new List<Line>();
        float max = Box.Width - TextPad * 2;
        int at = 0;
        foreach (string paragraph in text.Split('\n'))
        {
            int start = at;
            var line = new StringBuilder();
            foreach (string ch in TextElements(paragraph))
            {
                if (line.Length > 0 && FontManager.Measure(line + ch, TextSize).X > max)
                {
                    lines.Add(new Line(start, line.ToString()));
                    start += line.Length;
                    line.Clear();
                }
                line.Append(ch);
            }
            lines.Add(new Line(start, line.ToString()));
            at += paragraph.Length + 1;
        }
        (laidOut, layout) = (text, lines);
        return lines;
    }

    // 文字の場所 → 何行目か
    private static int RowOf(List<Line> lines, int caret)
    {
        int row = 0;
        for (int i = 1; i < lines.Count && lines[i].Start <= caret; i++) row = i;
        return row;
    }

    private static IEnumerable<string> TextElements(string text)
    {
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext()) yield return e.GetTextElement();
    }

    private static int VisibleLines => (int)((Box.Height - TextPad * 2) / LineHeight);

    private static int firstRow;   // いちばん上に見せている行

    // 変換中の字も入れた文と、その中のカーソルの場所
    private static (string Text, int Caret) Shown() => (draft.Text.Insert(draft.Caret, WindowsIme.CompositionText), draft.Caret + TextField.CompositionCaret);

    // カーソルの場所（画面の座標）。カーソルのある行が見えるように、見せる行もずらす
    private static Vector2 CaretPosition()
    {
        var (text, caret) = Shown();
        List<Line> lines = Layout(text);
        int row = RowOf(lines, caret);
        firstRow = Math.Clamp(firstRow, Math.Max(0, row - VisibleLines + 1), row);
        firstRow = Math.Min(firstRow, Math.Max(0, lines.Count - VisibleLines));
        return new Vector2(Box.X + TextPad + FontManager.Measure(text[lines[row].Start..caret], TextSize).X, Box.Y + TextPad + (row - firstRow) * LineHeight);
    }

    // 箱の中の文とカーソル。押した所へカーソルも動かす
    private static void DrawText()
    {
        string composition = WindowsIme.CompositionText;
        if (composition.Length == 0 && Gui.Clicked(Box))
        {
            Vector2 mouse = Screen.GetMousePosition();
            List<Line> now = Layout(draft.Text);
            int row = Math.Clamp(firstRow + (int)MathF.Floor((mouse.Y - Box.Y - TextPad) / LineHeight), 0, now.Count - 1);
            MoveTo(now, row, mouse.X - Box.X - TextPad);
        }
        Vector2 caret = CaretPosition();
        List<Line> lines = Layout(Shown().Text);
        int from = draft.Caret, to = from + composition.Length;
        for (int i = firstRow; i < lines.Count && i < firstRow + VisibleLines; i++)
        {
            Line line = lines[i];
            float x = Box.X + TextPad, y = Box.Y + TextPad + (i - firstRow) * LineHeight;
            // この行に入っている、変換中の字の範囲
            int a = Math.Clamp(from - line.Start, 0, line.Text.Length), b = Math.Clamp(to - line.Start, 0, line.Text.Length);
            if (a >= b) { FontManager.Draw(line.Text, x, y, TextSize, Gui.TextColor); continue; }
            FontManager.Draw(line.Text[..a], x, y, TextSize, Gui.TextColor);
            TextField.DrawComposition(line.Text[a..b], x + FontManager.Measure(line.Text[..a], TextSize).X, y, TextSize);
            FontManager.Draw(line.Text[b..], x + FontManager.Measure(line.Text[..b], TextSize).X, y, TextSize, Gui.TextColor);
        }
        if (TextField.CaretVisible) Raylib.DrawRectangle((int)caret.X, (int)caret.Y + 4, 2, (int)TextSize + 6, Gui.SakuraColor);
    }

    public override void Draw()
    {
        Raylib.ClearBackground(Gui.BackgroundColor);
        UiTheme.FillBackground(new Rectangle(0, 0, Screen.Width, Screen.Height));   // 11/26 背景も斜めのグラデーション
        Gui.BeginFrame();

        SmoothShapes.Rectangle(new Rectangle(Panel.X, Panel.Y + 8, Panel.Width, Panel.Height), 24, new Color(0, 0, 0, 90));
        UiTheme.FillPanel(Panel, 24);
        SmoothShapes.Border(Panel, 24, 1.5f, Gui.BorderColor);

        // 見出し：左に手紙の札、右に字数
        float small = Phone ? 32 : 24;
        Rectangle tile = Phone ? new(100, 70, 100, 100) : new(420, 220, 76, 76);
        SmoothShapes.Rectangle(tile, 18, Gui.BoxHoverColor);
        DrawEnvelope(tile);
        FontManager.Draw("フィードバック", Phone ? 230 : 520, Phone ? 64 : 220, Phone ? 56 : 44, Gui.SakuraColor);
        FontManager.Draw("ご意見・不具合をお聞かせください", Phone ? 232 : 522, Phone ? 132 : 274, small, Gui.SubTextColor);
        string count = $"{Count(draft.Text)} / {MaxLength}";
        float countWidth = FontManager.Measure(count, small).X;
        FontManager.Draw(count, Box.X + Box.Width - countWidth, Phone ? 132 : 274, small, Count(draft.Text) >= MaxLength ? Gui.AccentColor : Gui.SubTextColor);

        // 入力の箱
        Gui.Glow(Box, 14, Gui.AccentColor, 0.6f);
        SmoothShapes.Rectangle(Box, 14, Gui.BoxColor);
        SmoothShapes.Border(Box, 14, 2f, Gui.AccentColor);
        if (draft.Text.Length == 0 && WindowsIme.CompositionText.Length == 0)
            FontManager.Draw("例：選曲画面でフォルダを開いたとき、一瞬ちらつくことがあります", Box.X + TextPad, Box.Y + TextPad, TextSize, Gui.MutedTextColor);
        DrawText();

        // 送り方のメモ
        SmoothShapes.Rectangle(NoteCard, 12, Gui.BoxColor);
        SmoothShapes.Border(NoteCard, 12, 1f, Gui.BorderColor);
        FontManager.Draw("次の画面（GitHub）で送信します。投稿内容は公開されます", NoteCard.X + 24, NoteCard.Y + (Phone ? 26 : 18), small, Gui.SubTextColor);

        // 下：操作の説明・エラー・ボタン
        if (error.Length > 0) FontManager.Draw(error, Box.X, Phone ? 922 : 846, Phone ? 34 : 26, UiTheme.P.Error);
        else if (!Phone) FontManager.Draw(Platform.MobileHost.Hint("Enter：送信画面へ　Shift+Enter：改行　Esc：戻る"), 420, 848, 24, Gui.MutedTextColor);
        if (Gui.Button(BackButton, "戻る", Phone ? 38 : 26)) OnBack();
        if (Gui.PrimaryButton(SendButton, "送信画面へ", Phone ? 38 : 26)) Send();
    }

    // 手紙のしるし（札のまん中）
    private static void DrawEnvelope(Rectangle tile)
    {
        Rectangle body = new(tile.X + 18, tile.Y + 24, tile.Width - 36, tile.Height - 48);
        SmoothShapes.Border(body, 4, 3f, Gui.SakuraColor);
        Vector2 left = new(body.X + 2, body.Y + 2), right = new(body.X + body.Width - 2, body.Y + 2), mid = new(body.X + body.Width / 2, body.Y + body.Height * 0.6f);
        SmoothShapes.Line(left, mid, 3, Gui.SakuraColor);
        SmoothShapes.Line(mid, right, 3, Gui.SakuraColor);
    }
}
