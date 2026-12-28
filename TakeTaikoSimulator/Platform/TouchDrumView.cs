using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.Platform;

// スマホの下の太鼓の形と絵。画面の太鼓（mobile/Game/TouchDrum.cs）と、設定の「見え方」で同じものを使う
//   位置と大きさは、もらったスクショ（2340×1080）を測った：ふちの上が 628、半径 569、面の半径 547
public static class TouchDrumView
{
    private const float Rim = 569, Face = 547, Below = 117;   // Below：中心は、画面の下のはしより 117px 下

    // center：画面の下のはしの真ん中（bottom）から見た、太鼓の中心
    public static Vector2 Center(Vector2 bottom, float scale, GameConfig config) => bottom + new Vector2(0, (Below - config.TouchDrumUp) * scale);
    public static float FaceRadius(float scale, GameConfig config) => Face * scale * config.TouchDrumSize / 100f;
    public static float RimRadius(float scale, GameConfig config) => Rim * scale * config.TouchDrumSize / 100f;

    // 後ろの絵（踊り子など）が見えるように、うすく出す。light は 左カッ・左ドン・右ドン・右カッ の光（0〜1）
    public static void Draw(Vector2 bottom, float scale, GameConfig config, ReadOnlySpan<float> light)
    {
        Vector2 c = Center(bottom, scale, config);
        float face = FaceRadius(scale, config), rim = RimRadius(scale, config), a = config.TouchDrumAlpha / 100f;
        float edge = a <= 0 ? 0.25f : Math.Min(1, a + 0.18f);   // 濃さ 0 でも、ふちだけは少し見えるように
        SmoothShapes.Circle(c, face, new Color(255, 240, 214, (int)(255 * a)));
        SmoothShapes.Ring(c, face, rim, new Color(40, 26, 20, (int)(255 * edge)));
        for (int i = -9; i <= 9; i++)   // ふちのびょう
        {
            float angle = i * 6.4f * MathF.PI / 180;
            SmoothShapes.Circle(c + new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * (face + rim) / 2, (rim - face) * 0.32f, new Color(255, 226, 160, (int)(255 * edge)));
        }
        Raylib.DrawRectangleRec(new Rectangle(c.X - 1.5f * scale, c.Y - face, 3 * scale, face), new Color(60, 40, 30, (int)(150 * a)));
        DrawLight(bottom, scale, config, light);
    }

    // 叩いた所の光だけ
    public static void DrawLight(Vector2 bottom, float scale, GameConfig config, ReadOnlySpan<float> light)
    {
        if (light.Length < 4) return;
        Vector2 c = Center(bottom, scale, config);
        float face = FaceRadius(scale, config), rim = RimRadius(scale, config);
        Color red = new(226, 58, 91, 255), blue = new(84, 180, 205, 255);
        Half(0, face, true, red, light[1]); Half(0, face, false, red, light[2]);
        Half(face, rim + 46 * scale, true, blue, light[0]); Half(face, rim + 46 * scale, false, blue, light[3]);

        void Half(float inner, float outer, bool left, Color color, float alpha)
        {
            if (alpha > 0) SmoothShapes.Ring(c, inner, outer, left ? 90 : -90, left ? 270 : 90, 64, Raylib.ColorAlpha(color, alpha * 0.6f));
        }
    }
}
