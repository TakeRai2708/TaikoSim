using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.UI;

// クリアしていない印：スキンの王冠と同じ形の、輪郭だけの絵（12/31 たけらい「未クリアは輪郭だけ」「各スキンに合わせたい」）
//   スキンの王冠の絵（クリアの王冠）の、色が付いている所のふちを、線にする。スキンが変わったら作り直す
internal static class CrownOutline
{
    private const int Fine = 4;             // 元の絵を4倍に広げてから、ふちを取る（線をなめらかにする）
    private const float Thickness = 1.4f;   // 線の太さ（元の絵の画素）
    private static Texture2D texture;
    private static int generation = -1;

    /// <summary>描けたら true（スキンに王冠の絵が無ければ false）</summary>
    public static bool Draw(string image, int index, int columns, Rectangle dest, Color color)
    {
        if (generation != SkinManager.Generation)
        {
            generation = SkinManager.Generation;
            if (texture.Id != 0) Raylib.UnloadTexture(texture);
            texture = Make(image, index, columns);
        }
        if (texture.Id == 0) return false;
        Raylib.DrawTexturePro(texture, new Rectangle(0, 0, texture.Width, texture.Height), dest, Vector2.Zero, 0f, color);
        return true;
    }

    private static unsafe Texture2D Make(string image, int index, int columns)
    {
        if (SkinManager.FullPathOf(image) is not string path || !File.Exists(path) || ImagePrefetch.Decode(path) is not Image sheet) return default;
        Image cell = Raylib.ImageFromImage(sheet, new Rectangle(sheet.Width / columns * index, 0, sheet.Width / columns, sheet.Height));
        Raylib.UnloadImage(sheet);
        Raylib.ImageFormat(ref cell, PixelFormat.UncompressedR8G8B8A8);
        Raylib.ImageResize(ref cell, cell.Width * Fine, cell.Height * Fine);
        int width = cell.Width, height = cell.Height, reach = (int)MathF.Ceiling(Thickness * Fine) + 1;
        byte* pixels = (byte*)cell.Data;
        var inside = new float[width * height];
        // 王冠のまわりの暗いふちは形に入れない（入れると、ほかの王冠よりひと回り大きく見える）
        float Light(int i) => (pixels[i * 4] * 0.3f + pixels[i * 4 + 1] * 0.59f + pixels[i * 4 + 2] * 0.11f) / 255f * (pixels[i * 4 + 3] / 255f);
        float brightest = 0f;
        for (int i = 0; i < inside.Length; i++) brightest = Math.Max(brightest, Light(i));
        if (brightest < 0.05f) { Raylib.UnloadImage(cell); return default; }
        for (int i = 0; i < inside.Length; i++) inside[i] = Math.Clamp((Light(i) / brightest - 0.3f) / 0.3f, 0f, 1f);
        bool any = false;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                // 形の中で、外までの近さが線の太さより小さい所だけを残す
                float here = inside[y * width + x], near = reach;
                if (here > 0.02f)
                    for (int dy = -reach; dy <= reach; dy++)
                        for (int dx = -reach; dx <= reach; dx++)
                        {
                            int px = x + dx, py = y + dy;
                            if (px >= 0 && py >= 0 && px < width && py < height && inside[py * width + px] >= 0.5f) continue;
                            near = Math.Min(near, MathF.Sqrt(dx * dx + dy * dy));
                        }
                float line = Math.Clamp(Thickness * Fine - near + 0.5f, 0f, 1f) * Math.Clamp(here * 2f, 0f, 1f);
                any |= line > 0.5f;
                pixels[(y * width + x) * 4] = pixels[(y * width + x) * 4 + 1] = pixels[(y * width + x) * 4 + 2] = 255;
                pixels[(y * width + x) * 4 + 3] = (byte)(line * 255f);
            }
        Texture2D made = any ? Raylib.LoadTextureFromImage(cell) : default;
        Raylib.UnloadImage(cell);
        if (made.Id == 0) return default;
        Raylib.GenTextureMipmaps(ref made);
        Raylib.SetTextureFilter(made, TextureFilter.Trilinear);
        return made;
    }
}
