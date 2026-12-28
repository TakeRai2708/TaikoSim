namespace TakeTaiko.Mobile;

// 準備の画面（素材の取り出しと、パソコンから送った曲・スキンのコピー）の中身と絵。12/26 たけらい「コピーの時のuiもかえて」
//   Android の部品は使わずに書いて、手元の試しでも同じ絵が見られるようにしてある（つなぐのは StartActivity.ScreenView）
internal enum StartState { Waiting, Now, Done, Failed }

internal sealed class StartItem(string name, string kind, long size, bool isFolder = false)
{
    public readonly string Name = name, Kind = kind;   // Kind：Songs・Skins（ゲームの素材は空）
    public readonly bool IsFolder = isFolder;
    public readonly long Size = Math.Max(1, size);
    public volatile StartState State;
    public volatile float Part;                        // 0〜1
    public volatile string Note = "";
    public double Bytes => State == StartState.Done ? Size : State == StartState.Waiting ? 0 : Size * (double)Part;
    public string Title => Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? Name[..^4] : Name;
}

internal sealed class StartProgress
{
    // 裏のスレッドが足して、画面が読む。足すときは新しい配列に入れかえる
    public volatile StartItem[] Items = [];
    public volatile List<string> Problems = [];
    public volatile bool Finished;
    private readonly long started = System.Diagnostics.Stopwatch.GetTimestamp();
    public double Seconds => System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;

    public StartItem Add(string name, string kind, long size, bool isFolder = false)
    {
        var item = new StartItem(name, kind, size, isFolder);
        Items = [.. Items, item];
        return item;
    }
    public void Problem(string name, string reason) => Problems = [.. Problems, $"{name}：{reason}"];
}

internal static class StartScreen
{
    public interface IPainter
    {
        void Box(float x, float y, float w, float h, float radius, uint color);
        float Measure(string text, float size, bool bold);
        void Text(string text, float x, float y, float size, uint color, bool bold);
        void Icon(float x, float y, float size);
    }

    // 色は設定の「くれない」と同じ
    private const uint Back = 0xFF18090F, Side = 0xFF280C17, Card = 0xFF2A1A21, Track = 0xFF4A3039, Pink = 0xFFE63960,
        White = 0xFFFFFFFF, Sub = 0xFFD9B9C4, Muted = 0xFF9C7F89, Green = 0xFF8FE3A8, Orange = 0xFFFFB45C;
    private const float SideWidth = 620, RowHeight = 92;
    private const int Rows = 5;

    // 縦は 1080、横は画面に合わせて w
    public static void Draw(IPainter p, StartProgress now, float w, string version)
    {
        p.Box(0, 0, w, 1080, 0, Back);
        p.Box(0, 0, SideWidth, 1080, 0, Side);
        p.Icon((SideWidth - 240) / 2, 250, 240);
        Center(p, "TakeTaiko", 0, SideWidth, 540, 64, White, true);
        Center(p, version, 0, SideWidth, 630, 32, Sub, false);

        StartItem[] items = now.Items;
        float x = SideWidth + 90, width = w - x - 110;
        bool failed = now.Finished && now.Problems.Count > 0;
        // すぐ終わるときに、一瞬だけ出て消えないように
        if (items.Length == 0 && !failed || now.Seconds < 0.4) { p.Text("準備しています", x, 480, 56, White, true); return; }

        double total = items.Sum(i => (double)i.Size), done = items.Sum(i => i.Bytes);
        int finished = items.Count(i => i.State == StartState.Done), at = Array.FindIndex(items, i => i.State == StartState.Now);
        StartItem? current = at >= 0 ? items[at] : null;
        string title = failed ? "追加できなかったファイルがあります" : current?.Kind switch
        { "Songs" => "曲を追加しています", "Skins" => "スキンを追加しています", _ => "ゲームの準備をしています" };
        p.Text(title, x, 78, 56, White, true);

        if (failed)
        {
            float y = 180;
            foreach (string problem in now.Problems.Take(Rows))
            {
                p.Box(x, y, width, RowHeight, 20, Card);
                Fit(p, problem, x + 32, y + 28, 32, width - 64, Orange);
                y += RowHeight + 12;
            }
            if (now.Problems.Count > Rows) p.Text($"ほか {now.Problems.Count - Rows}件", x, y + 4, 30, Sub, false);
            p.Text("元のファイルは残っているため、もう一度お試しいただけます", x, 758, 32, Sub, false);
            var (again, begin) = Buttons(w);
            Button(again, "再試行", Pink); Button(begin, "このまま始める", Card);
            return;
        }

        string percent = $"{(int)Math.Min(99, done * 100 / Math.Max(1, total))}%";
        p.Text(percent, x + width - p.Measure(percent, 96, true), 48, 96, White, true);
        p.Box(x, 184, width, 32, 16, Track);
        p.Box(x, 184, Math.Max(32, (float)(width * done / Math.Max(1, total))), 32, 16, Pink);
        p.Text($"{finished} / {items.Length}件　　{Size(done)} / {Size(total)}", x, 240, 34, Sub, false);
        string left = Left(now.Seconds, done, total);
        p.Text(left, x + width - p.Measure(left, 34, false), 240, 34, Sub, false);

        // 今のものが真ん中あたりに来るように並べる
        int first = Math.Clamp((at < 0 ? finished : at) - 1, 0, Math.Max(0, items.Length - Rows));
        for (int i = first; i < Math.Min(items.Length, first + Rows); i++)
        {
            StartItem item = items[i];
            float y = 326 + (i - first) * (RowHeight + 14);
            bool active = item.State == StartState.Now;
            p.Box(x, y, width, RowHeight, 20, active ? 0xFF4A1D2C : Card);
            string state = item.State switch
            {
                StartState.Done => "完了", StartState.Failed => "失敗", StartState.Waiting => "待機中",
                _ => item.Note.Length > 0 ? item.Note : $"{(int)(item.Part * 100)}%",
            };
            uint color = item.State switch { StartState.Done => Green, StartState.Failed => Orange, StartState.Waiting => Muted, _ => White };
            float stateWidth = p.Measure(state, 32, active);
            p.Text(state, x + width - 32 - stateWidth, y + 28, 32, color, active);
            string size = Size(item.Size);
            float sizeAt = x + width - 32 - Math.Max(200, stateWidth) - 200;
            p.Text(size, sizeAt + 150 - p.Measure(size, 28, false), y + 31, 28, Muted, false);
            Fit(p, item.Title, x + 32, y + 26, 36, sizeAt - x - 60, item.State == StartState.Waiting ? Sub : White);
        }
        p.Text("完了するまで、このままお待ちください。途中で閉じた場合は、次回の起動時に続きから再開します", x, 930, 30, Sub, false);

        void Button((float X, float Y, float W, float H) b, string text, uint color)
        {
            p.Box(b.X, b.Y, b.W, b.H, 24, color);
            Center(p, text, b.X, b.W, b.Y + 42, 40, White, true);
        }
    }

    // 1：もう一度　2：このまま始める　0：ボタンの外
    public static int Hit(StartProgress now, float w, float x, float y)
    {
        if (!now.Finished || now.Problems.Count == 0) return 0;
        var (again, begin) = Buttons(w);
        return In(again) ? 1 : In(begin) ? 2 : 0;
        bool In((float X, float Y, float W, float H) b) => x >= b.X && x <= b.X + b.W && y >= b.Y && y <= b.Y + b.H;
    }

    private static ((float X, float Y, float W, float H) Again, (float X, float Y, float W, float H) Begin) Buttons(float w)
    {
        float x = SideWidth + 90, width = (w - x - 110 - 30) / 2;
        return ((x, 840, width, 126), (x + width + 30, 840, width, 126));
    }

    private static void Center(IPainter p, string text, float x, float w, float y, float size, uint color, bool bold) =>
        p.Text(text, x + (w - p.Measure(text, size, bold)) / 2, y, size, color, bold);

    // 長い名前は、はみ出さないように「…」で切る
    private static void Fit(IPainter p, string text, float x, float y, float size, float width, uint color)
    {
        if (p.Measure(text, size, false) > width)
        {
            int n = text.Length;
            while (n > 1 && p.Measure(text[..n] + "…", size, false) > width) n--;
            text = text[..n] + "…";
        }
        p.Text(text, x, y, size, color, false);
    }

    private static string Size(double bytes) => bytes >= 1e9 ? $"{bytes / 1e9:0.0} GB" : $"{bytes / 1e6:0} MB";

    private static string Left(double seconds, double done, double total)
    {
        if (seconds < 4 || done < total * 0.02) return "";
        double left = seconds * (total - done) / done;
        return left < 60 ? $"残り約 {Math.Max(5, (int)(left / 5) * 5)}秒" : $"残り約 {(int)Math.Ceiling(left / 60)}分";
    }
}
