using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.UI;
using static TakeTaikoSimulator.UI.MenuDraw;

namespace TakeTaikoSimulator.Scenes;

// ジャンルの一覧の「おすすめ曲」（1/2）。選び方は Charts/ChallengeList.cs、譜面の難しさは Charts/ChartPower.cs
public partial class SongSelectScene
{
    private static readonly Color ChallengeColor = new(214, 118, 24, 255);
    private bool challengeWaiting;        // 譜面を調べ終わったら、曲の数を入れる

    // 今日の10曲。まだ調べている・記録が足りないなら空
    private List<(SongEntry Song, SongCategory Category, ChallengePick Pick)> Challenge()
    {
        if (!ChartPower.Ready) return new();
        string today = DateTime.Now.ToString("yyyy-MM-dd");
        List<ChallengePick>? picks = SongHistory.GetChallenge(today);
        // 曲を消した・動かしたときは、選び直す
        if (picks == null || picks.Any(p => !byKey.TryGetValue(p.Key, out var f) || f.Entry.Courses.All(c => c.Type != p.Course)))
        {
            picks = PickChallenge(today);
            if (picks.Count > 0) SongHistory.SetChallenge(today, picks);
        }
        return picks.Select(p => (byKey[p.Key].Entry, byKey[p.Key].Category, p)).ToList();
    }

    private List<ChallengePick> PickChallenge(string today)
    {
        var records = SongHistory.AllRecords().ToList();
        List<ChallengeList.Record> powers = records.Where(r => byKey.ContainsKey(r.Key))
            .Select(r => new ChallengeList.Record(r.Course, r.Clear, ChartPower.Get(byKey[r.Key].Entry, r.Course))).ToList();
        if (ChallengeList.Measure(powers) is not { } now) return new();

        // 好み：お気に入りと最近遊んだ曲の中で、そのジャンルがどれくらいあるか（いちばん多いジャンルが 1）
        string GenreOf(SongCategory c) => string.IsNullOrWhiteSpace(c.Genre) ? c.Title : c.Genre;
        Dictionary<string, int> liked = SongHistory.Favorites.Concat(SongHistory.Recent).Where(byKey.ContainsKey)
            .GroupBy(k => GenreOf(byKey[k].Category)).ToDictionary(g => g.Key, g => g.Count());
        double most = liked.Count == 0 ? 1 : liked.Values.Max();

        // 遊んだことのある曲は出さない（同じ曲の、別のフォルダのものも）
        var played = records.Where(r => now.Plays(r.Course)).Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var playedTitles = played.Where(byKey.ContainsKey).Select(k => byKey[k].Entry.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = byKey.Values.Where(v => !v.Entry.HasError && !played.Contains(v.Entry.Key) && !playedTitles.Contains(v.Entry.Title))
            .Select(v => new ChallengeList.Song(v.Entry.Key, v.Entry.Title, GenreOf(v.Category),
                v.Entry.Courses.Where(c => !v.Entry.Branches.Contains(c.Type)).Select(c => (c.Type, ChartPower.Get(v.Entry, c.Type))).ToList()));   // 分岐のある譜面は、難しさが演奏で変わるので出さない
        int seed = today.Aggregate(SongHistory.ActiveProfile, (h, c) => h * 31 + c);
        Func<float, double> odds = ChallengeList.Odds(now, powers);
        return ChallengeList.Build(now, fresh, g => liked.GetValueOrDefault(g) / most, seed)
            .Select(p => p with { Odds = Math.Clamp((int)Math.Round(odds(ChartPower.Get(byKey[p.Key].Entry, p.Course)) * 20) * 5, 5, 95) }).ToList();   // 記録が少ないので、5% きざみ
    }

    private Item ChallengeGenre()
    {
        int count = Challenge().Count;
        challengeWaiting = !ChartPower.Ready;
        return new Item { Kind = Kind.Genre, Special = Special.Challenge, Title = "おすすめ曲", Color = ChallengeColor, SongCount = count };
    }

    private void UpdateChallenge()
    {
        if (!challengeWaiting || !ChartPower.Ready) return;
        challengeWaiting = false;
        int count = Challenge().Count;
        foreach (Item item in genres) if (item.Special == Special.Challenge) item.SongCount = count;   // 曲の一覧にも同じ物が入っている
    }

    private static string ChallengeEmptyText => !ChartPower.Ready ? $"譜面の難しさを調べています（{ChartPower.Percent}%）"
        : SongHistory.AllRecords().Count(r => r.Clear >= SongClearType.Cleared) < ChallengeList.NeedRecords
            ? $"{ChallengeList.NeedRecords}曲クリアすると、おすすめの曲が出ます" : "おすすめできる曲がありません";

    // 選んでいる曲の、難易度とどれくらい難しいか（ジャンルの「全○曲」と同じ、板の上の吹き出し）
    private void DrawChallengeReason(Item item, ChallengePick pick, Rectangle open, float alpha)
    {
        float a = list.FrameShown ? alpha * Math.Clamp((list.OpenSeconds - BarList.ExpandSeconds) / BalloonFade, 0f, 1f) : 0f;
        if (a <= 0f) return;
        int level = item.Song!.Courses.FirstOrDefault(c => c.Type == pick.Course).Level;
        string text = SongHistory.GetRecord(pick.Key, pick.Course).Clear >= SongClearType.FullCombo ? "フルコンボ達成！"
            : $"フルコン確率 約{pick.Odds}%";   // 1/2 たけらい「やっぱりフルコン確率●●％でもいいかも？」
        Rectangle balloon = DrawBalloon(open, a);
        using (UseOutlineRatio(BalloonOutline / BalloonTextSize))
            CenteredInk($"{Chart.GetCourseName(pick.Course)}★{level}　{text}", new(balloon.X + BalloonWidth / 2f, balloon.Y + BalloonCenterY), BalloonWidth - 120, BalloonTextSize, Fade(Color.White, a), Fade(Color.Black, a));
    }
}
