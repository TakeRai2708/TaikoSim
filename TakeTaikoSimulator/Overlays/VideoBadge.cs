using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;
using TakeTaikoSimulator.Video;

namespace TakeTaikoSimulator.Overlays;

// 画面の端に小さく出す、動画の進み具合（12/31 たけらい「画面の端で進行状態表示させたい」）
//   メニューの間だけ。演奏中は、作るのを止めているので出さない
internal static class VideoBadge
{
    private const float Height = 58f, PadX = 18f, TextSize = 21f, DetailSize = 16f, Dot = 6f;
    private static float shown;       // 出始め・消え始め
    private static float clock;
    private static string text = "", detail = "";   // detail：下の小さい字（できた動画の場所）
    private static float progress = -1f;
    private static Color dotColor;

    /// <summary>いつもの場所（右上）。right：右はし、top：上</summary>
    public static readonly Vector2 DefaultPlace = new(1904f, 16f);

    public static void Update(float dt)
    {
        clock += dt;
        string? now = Describe();
        if (now != null) text = now;
        shown = Math.Clamp(shown + (now != null ? dt : -dt) / 0.2f, 0f, 1f);
    }

    private static string? Describe()
    {
        // できた・だめだった は、次を作り始めていても、しばらく出す
        if (VideoQueue.LastFinished is { } last && VideoQueue.SinceFinished < VideoQueue.ResultShowSeconds)
        {
            bool done = last.State == VideoJobState.Done;
            progress = -1f;
            detail = done ? VideoQueue.SavedText(last) : "";
            dotColor = done ? new(110, 220, 130, 255) : new(255, 120, 100, 255);
            return done ? "動画ができました" : "動画を作れませんでした";
        }
        if (VideoQueue.Current is not { } job) return VideoQueue.Busy ? text.Length > 0 ? text : null : null;
        dotColor = Gui.AccentColor;
        detail = "";
        progress = job.Progress;
        string more = VideoQueue.WaitingCount is > 0 and var n ? $"　あと{n}本" : "";
        return job.State switch
        {
            VideoJobState.Rendering => $"動画 {(int)(job.Progress * 100)}%{(job.RemainingText.Length > 0 ? "　" + job.RemainingText : "")}{more}",
            VideoJobState.Finishing => $"動画を仕上げています{more}",
            _ => $"動画を準備しています{more}",
        };
    }

    /// <summary>描く。出していなければ null、出していれば場所を返す（押せるようにする画面用）</summary>
    public static Rectangle? Draw(Vector2 place)
    {
        if (shown <= 0f || text.Length == 0) return null;
        float ease = 1f - MathF.Pow(1f - shown, 3f);
        float width = Math.Max(FontManager.Measure(text, TextSize).X, detail.Length > 0 ? FontManager.Measure(detail, DetailSize).X : 0) + PadX * 2 + Dot * 2 + 12f;
        Rectangle box = new(place.X - width, place.Y - 8f * (1f - ease), width, Height);
        SmoothShapes.Rectangle(box, 14f, new Color(18, 14, 20, (int)(214 * ease)));
        SmoothShapes.Border(box, 14f, 1.5f, new Color(255, 255, 255, (int)(46 * ease)));
        bool bar = progress >= 0f;
        float textY = box.Y + (detail.Length > 0 ? 6f : bar ? 11f : (Height - TextSize) / 2f - 3f);
        float pulse = progress >= 0f ? 0.65f + 0.35f * MathF.Sin(clock * 3.2f) : 1f;
        SmoothShapes.Circle(new Vector2(box.X + PadX + Dot, textY + TextSize / 2f + 3f), Dot, Gui.WithAlpha(dotColor, ease * pulse));
        FontManager.Draw(text, box.X + PadX + Dot * 2 + 12f, textY, TextSize, new Color(255, 255, 255, (int)(255 * ease)));
        if (detail.Length > 0) FontManager.Draw(detail, box.X + PadX + Dot * 2 + 12f, box.Y + 33f, DetailSize, new Color(205, 205, 205, (int)(255 * ease)));
        if (!bar) return box;
        Rectangle track = new(box.X + PadX, box.Y + Height - 13f, box.Width - PadX * 2, 5f);
        SmoothShapes.Rectangle(track, 2.5f, new Color(255, 255, 255, (int)(56 * ease)));
        float fill = track.Width * Gui.Approach("videoBadge", Math.Clamp(progress, 0f, 1f), 8f);
        if (fill > 5f) SmoothShapes.Rectangle(track with { Width = fill }, 2.5f, Gui.WithAlpha(Gui.AccentColor, ease));
        return box;
    }
}
