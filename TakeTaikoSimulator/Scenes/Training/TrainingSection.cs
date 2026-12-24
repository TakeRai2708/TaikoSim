namespace TakeTaikoSimulator.Scenes;

// 特訓の「ジャンプポイント」と「区間演奏」。番号は小節（0 から）。画面も音も使わないので、tools/training-check で確かめられる
public sealed class TrainingSection
{
    /// <summary>Q・E で動く「区間」の数（曲を同じ小節数くらいに分ける）</summary>
    public const int Divisions = 5;

    public int? Start { get; private set; }
    public int? End { get; private set; }     // この小節も入る
    public bool Enabled { get; private set; }
    public bool Ready => Start != null && End != null;

    /// <summary>次に選ぶのは終わりの小節か</summary>
    public bool PickingEnd => Start != null && End == null;

    /// <summary>小節を選ぶ：1回目が開始、2回目が終わり。終わりまで決まったら区間演奏をオンにする</summary>
    public void Pick(int measure)
    {
        if (!PickingEnd)
        {
            Start = measure;
            End = null;
            Enabled = false;
            return;
        }
        // 開始より前を選んだら、入れかえる
        (Start, End) = (Math.Min(Start!.Value, measure), Math.Max(Start.Value, measure));
        Enabled = true;
    }

    public void Clear()
    {
        Start = End = null;
        Enabled = false;
    }

    /// <summary>区間演奏のオン・オフ。まだ区間が決まっていなければ、何もしないで false</summary>
    public bool Toggle()
    {
        if (!Ready) return false;
        Enabled = !Enabled;
        return true;
    }

    public bool Contains(int measure) => Ready && measure >= Start && measure <= End;

    /// <summary>今の小節から始めるとき、どの小節から演奏するか（区間演奏中に区間の外にいたら、開始へ）</summary>
    public int StartFrom(int current) => Enabled && !Contains(current) ? Start!.Value : current;

    /// <summary>i 番目の区間が始まる小節</summary>
    public static int DivisionStart(int index, int count) => Math.Clamp(index * count / Divisions, 0, Math.Max(0, count - 1));

    /// <summary>1区間もどる（区間の途中なら、その区間の頭）・すすむ（最後の区間なら、最後の小節）</summary>
    public static int MoveDivision(int current, int count, int direction)
    {
        if (direction < 0)
        {
            for (int i = Divisions - 1; i >= 0; i--)
                if (DivisionStart(i, count) < current) return DivisionStart(i, count);
            return 0;
        }
        for (int i = 1; i < Divisions; i++)
            if (DivisionStart(i, count) > current) return DivisionStart(i, count);
        return Math.Max(0, count - 1);
    }
}
