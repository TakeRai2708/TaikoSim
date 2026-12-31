using System.Globalization;

namespace TakeTaikoSimulator.Video;

/// <summary>動画1本の設定（12/31 たけらい「画質設定も入れたいな。120fps,60fps,ビットレート設定とか」）</summary>
/// <param name="Fps">1秒のコマ数</param>
/// <param name="Mbps">映像のビットレート</param>
/// <param name="Height">高さ（横は 16:9）</param>
/// <param name="Music">曲の音量（0〜100）</param>
/// <param name="Se">打音・効果音の音量（0〜100）</param>
/// <param name="Result">リザルトも入れるか</param>
/// <param name="Scoreboard">左下の 良・可・不可・連打数 の板を出すか</param>
internal readonly record struct VideoOptions(int Fps, int Mbps, int Height, int Music, int Se, bool Result, bool Scoreboard)
{
    public static readonly int[] FpsChoices = [30, 60, 120], MbpsChoices = [12, 24, 40, 80], HeightChoices = [1080, 1440, 2160];
    public static readonly VideoOptions Default = new(60, 24, 1080, 80, 80, true, true);
    public const int AudioKbps = 192;

    public int Width => Height * 16 / 9;
    /// <summary>1秒あたりのだいたいの大きさ（バイト）</summary>
    public double BytesPerSecond => (Mbps * 1000.0 + AudioKbps) * 1000 / 8;

    // H.264 で決まっている上限（レベル 5.2）：4K は 64fps くらいまで。4K の 120fps は、作り始めで断られる（0xC00D36B4）
    private bool TooFast => Height == 2160 && Fps == 120;
    /// <summary>4K と 120fps は一緒に選べないので、今選んだ方を残して、もう片方を1つ下げる</summary>
    public VideoOptions Limited(bool keepSize) => !TooFast ? this : keepSize ? this with { Fps = 60 } : this with { Height = 1440 };

    /// <summary>選べない値（設定ファイルを手で変えたときなど）を、初めの値にする</summary>
    public VideoOptions Fixed() => (this with
    {
        Fps = FpsChoices.Contains(Fps) ? Fps : Default.Fps, Mbps = MbpsChoices.Contains(Mbps) ? Mbps : Default.Mbps,
        Height = HeightChoices.Contains(Height) ? Height : Default.Height, Music = Math.Clamp(Music, 0, 100), Se = Math.Clamp(Se, 0, 100),
    }).Limited(true);

    // 裏の TakeTaiko へ渡す形
    public string ToText() => string.Join(',', new[] { Fps, Mbps, Height, Music, Se, Result ? 1 : 0, Scoreboard ? 1 : 0 }.Select(n => n.ToString(CultureInfo.InvariantCulture)));

    public static VideoOptions? Parse(string text)
    {
        string[] parts = text.Split(',');
        int[] n = new int[7];
        if (parts.Length != n.Length) return null;
        for (int i = 0; i < n.Length; i++) if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return null;
        return new VideoOptions(n[0], n[1], n[2], n[3], n[4], n[5] != 0, n[6] != 0).Fixed();
    }
}
