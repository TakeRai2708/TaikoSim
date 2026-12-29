using System.Globalization;
using System.Text;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;

namespace TakeTaikoSimulator.UI;

// 文字を打つ欄の共通の部品（12/22 たけらい「名前とか称号変えるときカーソル使えないしクリックしてもそこから入力できない」「入力系ちょっと見直して」）
//   前は欄ごとに別々に作っていて、後ろに足す・後ろから消すしかできない欄が残っていた。どの欄でも、同じ操作にそろえる：
//     ←→・Home・End・クリックでカーソルを動かす／その場所に入る／Backspace・Delete／Ctrl+V で貼り付け
//     変換中の字は、色と下線で見分ける。長いときは、カーソルが見えるところまで左へ送る
//   使う所：名前・称号・プリセット名（PlayerNameInput）、ルーム名・合言葉・ID・チャット（RoomPanel）、設定・演奏オプションの数字（TypeNumber）
//   曲の検索（SongSelectScene）とフィードバック（複数行）は、描き方が違うので自前。操作は同じ
internal static class TextField
{
    public static bool Hit(KeyboardKey key) => KeyPresses.IsPressed(key) || AppWindow.IsKeyPressedRepeat(key);
    public static bool Enter => KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter);

    // 伏せる欄（合言葉）は、1文字を●1つにして見せる
    private static string Shown(string text, bool hidden) => hidden ? new string('●', new StringInfo(text).LengthInTextElements) : text;

    // 変換中の字の中の、カーソルの場所
    public static int CompositionCaret
    {
        get
        {
            string composition = WindowsIme.CompositionText;
            int cursor = Math.Clamp(WindowsIme.CompositionCursor, 0, composition.Length);
            return cursor > 0 && cursor < composition.Length && char.IsLowSurrogate(composition[cursor]) ? cursor - 1 : cursor;
        }
    }

    // 欄の左はしからカーソルまでの幅（変換中なら、変換の中のカーソルまで）
    private static float CaretX(TextInputBuffer field, float size, bool hidden) =>
        FontManager.Measure(Shown(field.Text[..field.Caret], hidden) + WindowsIme.CompositionText[..CompositionCaret], size).X;

    private static float Scroll(TextInputBuffer field, Rectangle inner, float size, bool hidden) =>
        Math.Max(0f, CaretX(field, size, hidden) - inner.Width + 8f);

    // Ctrl+V が押されたら、貼り付ける文字（押されていなければ null）。lines が false なら、改行は空白にする
    public static string? Pasted(bool lines = false)
    {
        if (!AppWindow.IsKeyDown(KeyboardKey.LeftControl) && !AppWindow.IsKeyDown(KeyboardKey.RightControl) || !KeyPresses.IsPressed(KeyboardKey.V)) return null;
        string text = AppWindow.GetClipboardText().Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ');
        return lines ? text : text.Trim().Replace('\n', ' ');
    }

    /// <summary>打った文字（日本語も）とカーソルのキーを field に入れる。Update で毎フレーム呼ぶ</summary>
    /// <param name="area">欄の場所（変換の候補は、ここに重ならないように出る）</param>
    /// <param name="inner">字を描く所。Draw と同じものを渡す</param>
    /// <param name="ime">日本語入力を使うか（ルーム ID のような英数字だけの欄は false）</param>
    /// <returns>そのキーを自分で使ったか。変換中・変換を確定したフレームは false（Enter を決定と数えない）</returns>
    public static bool Type(TextInputBuffer field, int max, Rectangle area, Rectangle inner, float size, bool hidden = false, bool ime = true, bool paste = true)
    {
        bool composing = WindowsIme.IsComposing;
        for (int c; (c = AppWindow.GetCharPressed()) > 0;)
            if (!composing && Rune.IsValid(c) && !Rune.IsControl(new Rune(c))) field.Insert(char.ConvertFromUtf32(c), max);
        string result = WindowsIme.TakeResultText();
        field.Insert(result, max);
        bool own = !composing && result.Length == 0;
        if (own)
        {
            if (paste && Pasted() is string text) field.Insert(text, max);
            MoveKeys(field);
        }
        if (ime) WindowsIme.RequestTextInput(area, new(inner.X + CaretX(field, size, hidden) - Scroll(field, inner, size, hidden), inner.Y), hidden ? null : field);
        return own && !WindowsIme.IsComposing;
    }

    private static void MoveKeys(TextInputBuffer field)
    {
        if (Hit(KeyboardKey.Left)) field.MoveLeft();
        if (Hit(KeyboardKey.Right)) field.MoveRight();
        if (Hit(KeyboardKey.Home)) field.MoveHome();
        if (Hit(KeyboardKey.End)) field.MoveEnd();
        if (Hit(KeyboardKey.Backspace)) field.Backspace();
        if (Hit(KeyboardKey.Delete)) field.Delete();
    }

    /// <summary>字が area の上下のまん中に見える Y（12/30 たけらい「その文字ずれてね？ちょっと上寄り」：行の高さでそろえると、字は約5px 上に見えていた）</summary>
    public static float CenterY(Rectangle area, float size) => MathF.Round(area.Y + area.Height / 2 - Gui.InkMiddle(size));

    /// <summary>1行の欄の中身を描く（箱は呼んだ側で描く）。押した所へカーソルも動かす</summary>
    public static void Draw(TextInputBuffer field, Rectangle area, Rectangle inner, float size, bool focused, bool hidden = false, string hint = "", bool click = true)
    {
        string composition = focused ? WindowsIme.CompositionText : "";
        if (field.Text.Length == 0 && composition.Length == 0 && hint.Length > 0)
            FontManager.Draw(hint, inner.X + 6, inner.Y + Gui.InkMiddle(size) - Gui.InkMiddle(size - 2), size - 2, Gui.MutedTextColor);
        float scroll = focused ? Scroll(field, inner, size, hidden) : 0f, x = inner.X - scroll;
        if (click && focused && composition.Length == 0 && Gui.Clicked(area))
            field.MoveToNearest(Screen.GetMousePosition().X - x, text => FontManager.Measure(Shown(text, hidden), size).X);
        string before = Shown(field.Text[..field.Caret], hidden), after = Shown(field.Text[field.Caret..], hidden);
        float beforeWidth = FontManager.Measure(before, size).X, compositionWidth = FontManager.Measure(composition, size).X;

        Screen.BeginScissorMode((int)inner.X - 2, (int)area.Y + 2, (int)inner.Width + 6, (int)area.Height - 4);
        FontManager.Draw(before, x, inner.Y, size, Gui.TextColor);
        if (composition.Length > 0) DrawComposition(composition, x + beforeWidth, inner.Y, size);
        FontManager.Draw(after, x + beforeWidth + compositionWidth, inner.Y, size, Gui.TextColor);
        if (focused && CaretVisible)
            SmoothShapes.Rectangle(new(x + CaretX(field, size, hidden), inner.Y + Gui.InkMiddle(size) - size * 0.58f, 2, size * 1.16f), 0f, Gui.TextColor);
        Screen.EndScissorMode();
    }

    public static bool CaretVisible => AppWindow.GetTime() % 1 < 0.6;

    public static void DrawComposition(string text, float x, float y, float size)
    {
        FontManager.Draw(text, x, y, size, Gui.SakuraColor);
        SmoothShapes.Rectangle(new(x, y + size * 1.15f, FontManager.Measure(text, size).X, 2), 0f, Gui.SakuraColor);
    }

    /// <summary>数字だけの欄（日本語入力は使わない）。selectAll は、全部選んでいる状態か（打つと入れかわる）。中身が変わったら true</summary>
    public static bool TypeNumber(TextInputBuffer field, ref bool selectAll, int digits, bool minus, bool point)
    {
        bool changed = false;
        for (int c; (c = AppWindow.GetCharPressed()) > 0;)
        {
            bool digit = c is >= '0' and <= '9', dot = point && (c is '.' or ','), sign = minus && c == '-';
            if (!digit && !dot && !sign) continue;
            if (selectAll) { field.Reset(""); selectAll = false; changed = true; }
            bool beforeSign = field.Caret == 0 && field.Text.StartsWith('-');   // 「-」より前には入れない
            if (beforeSign || digit && field.Text.Count(char.IsAsciiDigit) >= digits || dot && field.Text.Contains('.') || sign && field.Caret != 0) continue;
            changed |= field.Insert(dot ? "." : ((char)c).ToString(), digits + 2);
        }
        if (selectAll)
        {
            // 全部選んでいるとき：消すキーは全部消す。←は先頭、→は末尾から直せるようにする
            if (Hit(KeyboardKey.Backspace) || Hit(KeyboardKey.Delete)) { field.Reset(""); selectAll = false; return true; }
            if (Hit(KeyboardKey.Left) || Hit(KeyboardKey.Home)) { field.MoveHome(); selectAll = false; }
            else if (Hit(KeyboardKey.Right) || Hit(KeyboardKey.End)) { field.MoveEnd(); selectAll = false; }
            return changed;
        }
        string old = field.Text;
        MoveKeys(field);
        return changed || field.Text != old;
    }
}
