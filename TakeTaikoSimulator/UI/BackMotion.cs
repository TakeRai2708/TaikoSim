using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.UI;

// 設定・着せ替え・管理・オンラインの画面の、後ろで動くもの（設定 → 画面 →「背景の動き」。12/28）
//   はじめはオンラインの「流れる線」だけだった。たけらい「設定とか着せ替えにもほしい」「いろんな波追加して、〇で広がる感じとか」
//   「でもあまり主張が強すぎないように」→ どれも、いちばん濃い所で 16〜20% くらいまで
//   形は時刻だけから決めるので、覚えておくものは無い（どの画面でも同じ所から続く）
public enum BackMotionKind { Lines, Ripples, Dots, Lights, Cycle, Off }   // 設定ファイルの値

public static class BackMotion
{
    public static readonly string[] Names = ["流れる線", "波紋", "点の波", "光の粒", "順番に切り替え", "なし"];
    public static BackMotionKind Current { get; set; }

    public static BackMotionKind Parse(string? name) =>
        Enum.TryParse(name, true, out BackMotionKind kind) && Enum.IsDefined(kind) ? kind : BackMotionKind.Lines;

    private const float CycleSeconds = 20, FadeSeconds = 2;   // 「順番に切り替え」：1つを見せる長さと、入れ替わる長さ

    public static void Draw() => Draw(Current, (float)(AppWindow.GetTime() % 36000));

    internal static void Draw(BackMotionKind kind, float time)
    {
        if (kind == BackMotionKind.Off) return;
        if (kind != BackMotionKind.Cycle) { DrawOne(kind, time, 1); return; }
        int index = (int)(time / CycleSeconds) % 4;
        float next = Math.Clamp((time % CycleSeconds - (CycleSeconds - FadeSeconds)) / FadeSeconds, 0, 1);
        DrawOne((BackMotionKind)index, time, 1 - next);
        if (next > 0) DrawOne((BackMotionKind)((index + 1) % 4), time, next);
    }

    private static void DrawOne(BackMotionKind kind, float time, float alpha)
    {
        if (alpha <= 0) return;
        switch (kind)
        {
            case BackMotionKind.Lines: DrawGrid(alpha); DrawLines(time, alpha); break;
            case BackMotionKind.Ripples: DrawGrid(alpha); DrawRipples(time, alpha); break;
            case BackMotionKind.Dots: DrawDots(time, alpha); break;
            case BackMotionKind.Lights: DrawLights(time, alpha); break;
        }
    }

    // 細かい点（動かない）
    private static void DrawGrid(float alpha)
    {
        Color dot = Gui.WithAlpha(Gui.TextColor, 0.07f * alpha);
        for (int y = 24; y < 1080; y += 48)
            for (int x = 24; x < 1920; x += 48) Raylib.DrawRectangle(x, y, 2, 2, dot);
    }

    // ゆっくり流れる6本の線
    private static void DrawLines(float time, float alpha)
    {
        Color color = Gui.WithAlpha(Gui.AccentColor, 0.16f * alpha);
        for (int k = 0; k < 6; k++)
        {
            float Y(float x) => 640 + k * 58 + 80 * MathF.Sin(x / 280f + k * 0.6f + time * 0.25f) + 24 * MathF.Sin(x / 110f - time * 0.4f + k);
            Vector2 from = new(0, Y(0));
            for (int x = 32; x <= 1920; x += 32)
            {
                Vector2 to = new(x, Y(x));
                Raylib.DrawLineEx(from, to, 2f, color);
                from = to;
            }
        }
    }

    // 〇が広がって消える。5つの場所が、時間をずらして順に広がる。1つにつき、少し遅れて3重の〇
    private static void DrawRipples(float time, float alpha)
    {
        const int Count = 5;
        const float Life = 9, Speed = 62;
        for (int k = 0; k < Count; k++)
        {
            float t = time / Life + k / (float)Count;
            int turn = (int)t;
            float age = (t - turn) * Life;
            Vector2 center = new(140 + 1640 * Random(k, turn), 120 + 840 * Random(k + 40, turn));
            for (int ring = 0; ring < 3; ring++)
            {
                float own = age - ring * 0.9f;
                if (own <= 0) continue;
                float life = own / (Life - ring * 0.9f), radius = own * Speed;
                float strength = Math.Min(1, own / 0.8f) * (1 - life) * (1 - life) * (1 - ring * 0.25f);
                SmoothShapes.Ring(center, Math.Max(0, radius - 1), radius + 1, Gui.WithAlpha(Gui.AccentColor, 0.38f * strength * alpha));
            }
        }
    }

    // 並んだ点が、2つの方向からの波で大きくなったり小さくなったりする
    private static void DrawDots(float time, float alpha)
    {
        for (int y = 24; y < 1080; y += 48)
            for (int x = 24; x < 1920; x += 48)
            {
                float far = Vector2.Distance(new(x, y), new(1500, 1150));
                float wave = 0.5f + 0.25f * MathF.Sin(far / 120f - time * 0.7f) + 0.25f * MathF.Sin((x + y * 0.6f) / 210f + time * 0.35f);
                wave *= wave;
                float size = 2 + 5 * wave;
                Raylib.DrawRectanglePro(new(x, y, size, size), new(size / 2, size / 2), 45, Gui.WithAlpha(wave > 0.35f ? Gui.AccentColor : Gui.TextColor, (0.05f + 0.15f * wave) * alpha));
            }
    }

    // 小さい光が、ゆらゆらしながらゆっくり上がる
    private static void DrawLights(float time, float alpha)
    {
        for (int i = 0; i < 46; i++)
        {
            float speed = 14 + 22 * Random(i, 1), size = 2 + 4 * Random(i, 2);
            float y = 1100 - (time * speed + 1140 * Random(i, 3)) % 1140;
            float x = 1920 * Random(i, 4) + 26 * MathF.Sin(time * (0.2f + 0.3f * Random(i, 5)) + i);
            float edge = Math.Clamp(Math.Min(y, 1080 - y) / 200, 0, 1), blink = 0.65f + 0.35f * MathF.Sin(time * 0.9f + i * 2.1f);
            Color color = i % 3 == 0 ? Gui.SakuraColor : Gui.AccentColor;
            SmoothShapes.Circle(new Vector2(x, y), size * 2.6f, Gui.WithAlpha(color, 0.05f * edge * blink * alpha));
            SmoothShapes.Circle(new Vector2(x, y), size, Gui.WithAlpha(color, 0.20f * edge * blink * alpha));
        }
    }

    // 0〜1 の決まった乱数（同じ番号なら、いつも同じ値）
    private static float Random(int a, int b)
    {
        uint n = (uint)(a * 374761393 + b * 668265263);
        n = (n ^ n >> 13) * 1274126177;
        return ((n ^ n >> 16) & 0xFFFFFF) / (float)0x1000000;
    }
}
