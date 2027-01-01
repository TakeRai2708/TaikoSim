namespace TakeTaikoSimulator.Graphics;

// 1周の時間は変えず、60fps（軽くする設定なら 15fps）で使うコマを元画像の中から均等に選ぶ。
// 表示と先読みの両方で同じ対応を使う。素材の枚数が少ないときは全コマを使う。
internal readonly record struct CharaFrames(int Count, int Steps, int Index, bool Hold)
{
    internal static int Samples(int count, double seconds, int fps = 60) =>
        !double.IsFinite(seconds) || seconds <= 0 ? count :
        (int)Math.Clamp(Math.Round(seconds * fps), 1, count);

    public static CharaFrames At(int count, double seconds, double phase, bool hold = false, int fps = 60)
    {
        int steps = Samples(count, seconds, fps);
        int index = (int)Math.Clamp(Math.Floor(phase * steps + 1e-9), 0, hold ? steps : steps - 1);
        return new(count, steps, index, hold);
    }

    public int Frame(int offset)
    {
        int i = Index + offset;
        if (Hold && i >= Steps) return Count - 1;
        i = (i % Steps + Steps) % Steps;
        return (int)((long)i * Count / Steps);
    }
}
