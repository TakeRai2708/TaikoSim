using System.Text.Json;
using System.Text.Json.Serialization;

namespace TakeTaikoSimulator.Configs;

// 名札の称号の字の、大きさと場所（12/28 たけらい「文字の大きさと座標変えてそうじゃない？本家は」）
//   場所は、名札（338×80）の左上から測った、字のまん中。幅をこえる長い称号は、幅に収まるまで小さくなる
public sealed record PlateText
{
    public const int MinSize = 10, MaxSize = 32, MinX = 80, MaxX = 320, MinY = 0, MaxY = 40, MinWidth = 60, MaxWidth = 260;
    [JsonPropertyName("size")] public float Size { get; init; }
    [JsonPropertyName("x")] public float X { get; init; }
    [JsonPropertyName("y")] public float Y { get; init; }
    [JsonPropertyName("width")] public float Width { get; init; }

    // 手で書きかえた変な値でも、字が消えたり画面の外へ行ったりしないように
    public PlateText Fixed(PlateText auto)
    {
        static float Fit(float value, float min, float max, float other) => float.IsFinite(value) && value != 0 ? Math.Clamp(value, min, max) : other;
        return new()
        {
            Size = Fit(Size, MinSize, MaxSize, auto.Size),
            X = Fit(X, MinX, MaxX, auto.X),
            Y = float.IsFinite(Y) ? Math.Clamp(Y, MinY, MaxY) : auto.Y,
            Width = Fit(Width, MinWidth, MaxWidth, auto.Width),
        };
    }
}

// スキン名 → 名札の番号 → 字の大きさと場所
public sealed class PlateTextFile
{
    [JsonPropertyName("skins")] public Dictionary<string, Dictionary<string, PlateText>> Skins { get; set; } = new();
}

// 名札ごとに変えた値を Config/PlateText.json に置く。スキンのファイルは書きかえない（スキンを入れ直しても残る）
//   着せ替えで動かしている間は、覚えているだけ。「適用」で Save、やめたら Revert
public static class PlateTextStore
{
    public const string FileName = "PlateText.json";
    public static string FilePath => Path.Combine(ConfigManager.ConfigFolder, FileName);
    private static PlateTextFile? data;
    private static bool unreadable;   // 壊れていて読めなかった（元のファイルを上書きしないため、保存もしない）
    public static bool Dirty { get; private set; }

    private static PlateTextFile Data
    {
        get
        {
            if (data != null) return data;
            unreadable = false;
            try
            {
                if (File.Exists(FilePath))
                    data = SafeFile.ReadJson(FilePath, text =>
                    {
                        var file = JsonSerializer.Deserialize(text, AppJsonContext.Default.PlateTextFile);
                        if (file?.Skins == null || file.Skins.Values.Any(skin => skin == null || skin.Values.Any(value => value == null)))
                            throw new JsonException("名札の文字の設定が空です");
                        return file;
                    }, "名札の文字の設定");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                unreadable = true;
                Console.WriteLine($"[NamePlate] 名札の文字の設定を読めませんでした（自動の大きさと位置で出します）：{ex.Message}");
            }
            return data ??= new();
        }
    }

    public static PlateText? Get(string skin, string plate) =>
        Data.Skins.TryGetValue(skin, out var plates) && plates.TryGetValue(plate, out var text) ? text : null;

    // null なら、自動に戻す
    public static void Set(string skin, string plate, PlateText? text)
    {
        if (Get(skin, plate) == text) return;
        if (text != null)
        {
            if (!Data.Skins.TryGetValue(skin, out var plates)) Data.Skins[skin] = plates = new();
            plates[plate] = text;
        }
        else if (Data.Skins.TryGetValue(skin, out var plates))
        {
            plates.Remove(plate);
            if (plates.Count == 0) Data.Skins.Remove(skin);
        }
        Dirty = true;
    }

    public static void Save()
    {
        if (!Dirty) return;
        if (unreadable) throw new JsonException($"{FileName} が壊れているため、名札の文字を保存できません。Config フォルダの {FileName} を消すと、保存できるようになります");
        SafeFile.Write(FilePath, JsonSerializer.Serialize(Data, AppJsonContext.Default.PlateTextFile), flush: true);
        Dirty = false;
    }

    // 保存していない変更を捨てる（次に使うときに、ファイルから読み直す）
    public static void Revert()
    {
        if (Dirty || unreadable) data = null;
        Dirty = false;
    }
}
