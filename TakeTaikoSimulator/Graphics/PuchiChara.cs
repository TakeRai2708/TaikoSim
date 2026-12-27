using System.Numerics;
using System.Text.Json;
using Raylib_cs;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Graphics;

public static class PuchiChara
{
    public static string[] Roots => ["Image/99.Common/PuchiChara", "Image/99.Common/Cosmetic/PuchiChara"];
    private sealed record Art(string[] Images, JsonElement Config)
    {
        public readonly Dictionary<(string Scene, int Side), Layout> Layouts = new();
    }
    private readonly record struct Layout(float X, float Y, float Scale, float Motion, float Fps, int Count, float Width, float Height);
    private static readonly Dictionary<(string, int), Art?> assets = new();
    private static int generation = -1;

    // スキンの既存 ID を優先。共通素材は exe の隣の Global/PuchiChara から読む。
    public static string[] Choices()
    {
        if (SkinManager.CurrentPath is not string skin) return [];
        return Roots.Append(DataPaths.Data("Global", "PuchiChara")).SelectMany(root =>
        {
            string dir = Path.Combine(skin, root);
            return CosmeticCatalog.Folders(dir, "Chara.png").Concat(CosmeticCatalog.Folders(dir, "0.png"))
                .Select(id => Path.Combine(root, id));
        }).DistinctBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static Art? Load(string id, int index)
    {
        string[] choices = Choices();
        string? path = choices.FirstOrDefault(p => Path.GetFileName(p) == id);
        if (path == null && id.Length == 0 && index >= 0 && index < choices.Length) path = choices[index];
        if (path == null) return null;
        try
        {
            string dir = Path.Combine(SkinManager.CurrentPath!, path);
            string file = Path.Combine(dir, "Config.json");
            using var doc = JsonDocument.Parse(File.Exists(file) ? File.ReadAllText(file) : "{}");
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            List<string> images = [];
            if (File.Exists(Path.Combine(dir, "Chara.png"))) images.Add(Path.Combine(path, "Chara.png"));
            else
            {
                for (int i = 0; i < 240 && File.Exists(Path.Combine(dir, $"{i}.png")); i++)
                    images.Add(Path.Combine(path, $"{i}.png"));
            }
            return images.Count == 0 ? null : new(images.ToArray(), doc.RootElement.Clone());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    public static void DrawPlayers(string scene)
    {
        for (int side = 0; side < 2; side++)
            if (LocalSession.Joined[side]) Draw(LocalSession.Profiles[side], side, scene);
    }

    public static void Draw(int slot, int side, string scene, double? beat = null, bool goGo = false, float reaction = 0)
    {
        if (SkinManager.SystemSkin || SkinManager.CurrentPath == null) return;
        PlayerAppearanceConfig cfg;
        try { cfg = PlayerDataStore.Appearance(slot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return; }
        if (cfg.IsUsePuchiChara) DrawAppearance(cfg, side, scene, beat, goGo, reaction);
    }

    internal static void DrawAppearance(PlayerAppearanceConfig cfg, int side, string scene,
        double? beat = null, bool goGo = false, float reaction = 0, (float CenterX, float Size)? preview = null)
    {
        if (!cfg.IsUsePuchiChara || SkinManager.SystemSkin || SkinManager.CurrentPath == null) return;
        if (generation != SkinManager.Generation) { assets.Clear(); generation = SkinManager.Generation; }
        var key = (cfg.PuchiCharaId ?? "", cfg.PuchiCharaType);
        if (!assets.TryGetValue(key, out var art)) assets[key] = art = Load(key.Item1, key.Item2);
        if (art == null) return;

        bool playing = beat.HasValue;
        if (!art.Layouts.TryGetValue((scene, side), out Layout layout))
        {
            layout = ReadLayout(art, scene, side);
            art.Layouts[(scene, side)] = layout;
        }
        double time = beat ?? AppWindow.GetTime();
        if (!double.IsFinite(time)) time = 0;
        double phase = time - Math.Floor(time);
        int Frame(int count)
        {
            if (count == 1 || layout.Motion == 0) return 0;
            if (!playing && layout.Fps > 0) return (int)(Math.Floor(time * layout.Fps) % count);
            return (int)(phase * count);
        }
        if (SkinManager.GetTexture(art.Images[Frame(art.Images.Length)]) is not Texture2D texture) return;
        // OpenTaiko 標準は 256×256 の横2コマ。Config.json で別の分割数も指定できる。
        int defaultCount = texture.Width == 512 && texture.Height == 256 ? 2 : 1;
        int count = art.Images.Length > 1 ? 1 : Math.Clamp(layout.Count > 0 ? layout.Count : defaultCount, 1, texture.Width);
        float width = Math.Clamp(layout.Width > 0 ? layout.Width : texture.Width / count, 1, texture.Width);
        float height = Math.Clamp(layout.Height > 0 ? layout.Height : texture.Height, 1, texture.Height);
        int frame = Frame(Math.Min(count, (int)(texture.Width / width)));
        var place = Place(scene, side);
        var (previewX, previewSize) = preview ?? (LayoutAdjustments.Dressing.CharacterCenterX, 184f);
        float scale = scene == "preview" ? previewSize / Math.Max(width, height) :
            layout.Scale > 0 ? layout.Scale : Math.Min(1, place.Size / Math.Max(width, height));
        float w = width * scale, h = height * scale;
        float x = scene == "preview" ? previewX - w / 2 : float.IsNaN(layout.X) ? place.CenterX - w / 2 : layout.X;
        float y = scene == "preview" ? LayoutAdjustments.Dressing.CharacterBottom - h : float.IsNaN(layout.Y) ? place.Bottom - h : layout.Y;

        // 足元を軸にする。演奏中は譜面の時計を使うので一時停止・速度変更にも追従する。
        float arc = MathF.Sin((float)phase * MathF.PI);
        float jump = arc * arc;
        float lift = (goGo ? .32f : playing ? .19f : .10f) * jump + .22f * Math.Max(0, reaction);
        float stretch = .07f * (2 * jump - 1) + .14f * Math.Min(0, reaction);
        float tilt = 5 * MathF.Sin((float)phase * MathF.Tau) + 10 * reaction;
        lift *= layout.Motion;
        stretch *= layout.Motion;
        tilt *= layout.Motion;
        float dw = w * (1 - stretch * .65f), dh = h * (1 + stretch);
        Raylib.DrawTexturePro(texture, new(frame * width, 0, width, height),
            new(x + w / 2, y + h - lift * h, dw, dh), new Vector2(dw / 2, dh), tilt, Color.White);
    }

    // Config.json に位置が無いときの置き場所（1コマの まん中の X・下の Y・大きさ）
    //   どんちゃんの左に、体に少し重なって前に立つ（12/23 たけらい「大体は左側に立つよ」。本家ニジイロのスクショ2枚を測った：
    //   まん中は、どんちゃんの幅の 30% 左。背の高さは、どんちゃんの約 76%。足は、どんちゃんの足より少し上）
    //   メニューのどんちゃんは正面を向いているので、顔にかぶらないように、顔のすぐ左に小さめに立たせる
    //   （12/23 たけらいの段位選択のスクショ：顔は x 125〜275・足は y 930 くらい。ほかの画面は、どんちゃんの位置と大きさから計算）
    //   どんちゃんの場所は CharaPositionPreset（どんちゃん・かつちゃん）の値。どんちゃんを出さない画面は、前のまま
    private static (float CenterX, float Bottom, float Size) Place(string scene, int side) => scene switch
    {
        "ensoGame" => (162f, 277f, 170f),
        "songSelect" or "entry" => (side == 0 ? 66f : 1553f, 922f, 150f),
        "result" => (side == 0 ? 112f : 1592f, 902f, 125f),
        "danSelect" => (66f, 922f, 150f),   // どんちゃんと同じく、選曲に合わせる（12/24）
        "sideSelect" => (795f, 576f, 150f),
        "localResult" => (552f + side * 960, 909f, 124f),
        _ => (side == 0 ? 412f : 1512f, 870f, 124f)
    };

    private static Layout ReadLayout(Art art, string scene, int side)
    {
        float Read(string name, float fallback)
        {
            if (!art.Config.TryGetProperty(name, out var value)) return fallback;
            if (value.ValueKind == JsonValueKind.Array)
            {
                if (value.GetArrayLength() == 0) return fallback;
                value = value.GetArrayLength() > side ? value[side] : value[0];
            }
            return value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out float n) && float.IsFinite(n) ? n : fallback;
        }

        return new(Read(scene + "X", float.NaN), Read(scene + "Y", float.NaN), Math.Clamp(Read(scene + "Scale", 0), 0, 10),
            Math.Clamp(Read("motion", 1), 0, 1), Math.Clamp(Read("fps", 0), 0, 60),
            (int)Read("charaImageCount", 0), Read("charaSizeWidth", 0), Read("charaSizeHeight", 0));
    }
}
