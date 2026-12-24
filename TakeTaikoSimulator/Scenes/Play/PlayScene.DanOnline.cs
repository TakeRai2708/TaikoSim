using Raylib_cs;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// みんなで段位（12/24 たけらい）
//   ・バトンタッチ：レーン1本を交代で叩く。成績・ゲージは、課題曲ぜんぶを通して1つ（PlayScene.Baton.cs）
//   ・ゲージ共有：全員が全部叩いて、みんなの成績を合わせて合否を決める（Online/DanTeam.cs）
//   ・個別ゲージ：ひとりずつの段位。合否も人ごと
//   どれも、AUTO なし・記録なし。だれかが不合格に決まっても、最後の曲まで全員で遊ぶ
//   時計は、開始のときにそろえたものを最後まで使う（曲と曲の間の長さは、譜面だけで決まるので、全員同じ）
public partial class PlayScene
{
    internal PlayStyle DanStyle { get; init; }
    private bool onlineRunning;        // オンライン：時計が動き出したか
    private DanTeam? danTeam;          // ゲージ共有のときの、合わせた成績
    private PlayStats? danTeamStats;   // 合わせたゲージ（魂ゲージの絵に出す）
    private bool danFinishSent;

    // 条件パネル・合否・結果に使う成績（ゲージ共有なら、みんなの合計）
    private DanPlay? DanView => danTeam?.Play ?? dan;

    private void EnterDanOnline()
    {
        if (dan == null || !IsOnline || DanStyle.Dan != DanMode.Shared || course == null) return;
        danTeam = new DanTeam(dan.Course, DanStyle.Need, DanStyle.Allow);
        danPanel = new DanPanel(danTeam.Play);
        ResetDanTeamGauge();
    }

    // 課題曲が変わるたびに、ゲージの絵の準備をやり直す（中身は UpdateDanTeam が入れる）
    private void ResetDanTeamGauge()
    {
        danTeamStats ??= new PlayStats();
        danTeamStats.Reset(course!, dan!.TotalNotes());
        if (dan.Course.Gauge.Red > 0) danTeamStats.SetNorma((int)dan.Course.Gauge.Red);
    }

    private void UpdateDanTeam()
    {
        if (danTeam == null || dan == null || online == null) return;
        SyncDanLive();
        danTeam.Update(dan, online.Rivals.Where(r => !r.Dropped).Select(r => r.Detail.Hits).ToArray());
        danTeamStats!.SetGauge(danTeam.Play.Gauge);
    }

    // 送る成績：Branch に自分の合否（まだなら 0）、Hits に課題曲ごとの数（DanTeam.Pack）
    private MatchDetail DanDetail()
    {
        SyncDanLive();
        int verdict = danFinishSent && DanStyle.Dan == DanMode.Own ? (int)dan!.Overall() : 0;
        return new MatchDetail(totalRollHits, verdict, DanTeam.Pack(dan!))
        {
            MaxCombo = maxCombo, TapCount = Baton != null ? tapCount : 0, Taps = Baton != null ? tapLog.ToArray() : [],
        };
    }

    // 最後の曲の終わり：合否を決めるのに、ほかの人の成績がそろうまで待つ（true：まだ）
    //   通信が切れた人は、8秒でルームが外す。それでもそろわなければ、12秒であきらめて手元の数字で決める
    private bool WaitDanOnline(double gameMs, double endAt)
    {
        if (!IsOnline || dan is not { IsLastSong: true } || online == null) return false;
        bool timeUp = gameMs >= endAt + 12000;
        if (Baton != null && !FinishBatonDan(timeUp)) return true;
        if (!danFinishSent)
        {
            danFinishSent = true;
            online.Report(CurrentMatchStats(), CurrentMatchDetail());
            online.Finish(CurrentMatchStats());
        }
        if (danTeam == null) return false;
        UpdateDanTeam();
        return !timeUp && online.Rivals.Any(r => !r.Done && !r.Dropped);
    }

    // ===== バトンタッチ：課題曲をまたぐところ =====

    // 終わった課題曲。遅れて届いた判定も、あとから入れて計算し直す
    private sealed record BatonSong(Course Course, int Base, int?[] Judged, int[] Rolls, Func<Note, bool> Active);
    private readonly List<BatonSong> batonSongs = new();
    private readonly List<int> batonArrived = new();   // 届いた判定（課題曲ぜんぶの通し番号）。次の曲の分は残しておく
    private int batonBase, batonTurnsBefore;           // この曲の最初の音符の通し番号／前の曲までに回った番の数
    private double batonShift;                         // 1曲目の時計から、この曲の時計を引いた差（ミリ秒）
    private Course? batonFirst;

    private BatonPlan NewBatonPlan(BatonRule rule)
    {
        batonFirst ??= course!;
        Course first = batonFirst;
        double shift = batonShift;
        return new BatonPlan(course!, rule, batonTurnsBefore, dan == null ? null : ms => BatonPlan.ChartMs(first, ms) - shift);
    }

    // 次の課題曲に入れかえる前に、この曲の判定を取っておく
    private void ArchiveBatonSong()
    {
        if (Baton == null || dan == null || course == null) return;
        batonSongs.Add(new BatonSong(course, batonBase, judges.Select(j => j switch
        {
            Judge.Good => MatchDetail.Good, Judge.Ok => MatchDetail.Ok, Judge.Bad => MatchDetail.Bad, _ => (int?)null,
        }).ToArray(), (int[])rollHits.Clone(), BatonScore.IsHit));
        foreach (var (index, result) in batonWaiting)
            if (BatonScore.IsHit(course.Notes[index])) batonSongs[^1].Judged[index] ??= result;
        batonBase += course.Notes.Count;
        batonTurnsBefore += batonPlan?.Turns ?? 0;
        batonShift += danPrevEndMs + DanNextSongAfterEndMs;
    }

    private bool FileLateHit(int hit)
    {
        BatonSong? song = batonSongs.FindLast(s => hit / 4 >= s.Base);
        int index = hit / 4 - (song?.Base ?? 0);
        if (song == null || index >= song.Judged.Length || song.Judged[index] != null || !BatonScore.IsHit(song.Course.Notes[index])) return false;
        song.Judged[index] = hit % 4;
        return true;
    }

    private bool FileLateRoll(int number, int count)
    {
        BatonSong? song = batonSongs.FindLast(s => number >= s.Base);
        int index = number - (song?.Base ?? 0);
        if (song == null || index >= song.Rolls.Length || count <= song.Rolls[index]) return false;
        song.Rolls[index] = count;
        return true;
    }

    // 前の課題曲までの成績を、譜面の順に計算し直す（段位の条件に使う、曲ごとの数も入れ直す）
    private BatonScore SettleBatonBefore()
    {
        BatonScore total = default;
        if (dan == null) return total;
        for (int i = 0; i < batonSongs.Count && i < dan.Tallies.Length; i++)
        {
            BatonSong song = batonSongs[i];
            long before = total.Score;
            int rolls = song.Rolls.Sum();
            total = BatonScore.Compute(song.Course, n => song.Judged[n], rolls, dan.TotalNotes(), total);
            DanSongTally tally = dan.Tallies[i];
            (tally.Great, tally.Good, tally.Miss, tally.Roll, tally.MaxCombo, tally.Score) =
                (total.Good, total.Ok, total.Bad, rolls, total.MaxCombo, total.Score - before);
        }
        danStartScore = total.Score;
        return total;
    }

    // 最後の曲の終わり：全部の音符の判定がそろったか。時間切れなら、残りは不可にして決める
    private bool FinishBatonDan(bool timeUp)
    {
        if (danFinishSent) return true;
        int[] missing = hittable.Where(i => judges[i] == null && branches.IsActive(course!.Notes[i])).ToArray();
        var before = batonSongs.SelectMany(s => Enumerable.Range(0, s.Judged.Length)
            .Where(i => s.Judged[i] == null && s.Active(s.Course.Notes[i])).Select(i => (Song: s, Index: i))).ToArray();
        bool gone = batonPlan?.Rule.Drops.Length > 0;   // 抜けた人がいると、もう届かない判定がある
        if ((missing.Length > 0 || before.Length > 0) && !timeUp && !(gone && nowMs - AudioOffsetMs > LastNoteMs() + 4000)) return false;
        // 抜けた人の番で、だれも叩けなかった音符は、不可に数えない（残った人のせいではないので）
        if (!gone)
        {
            foreach (int index in missing) judges[index] = Judge.Bad;
            foreach (var (song, index) in before) song.Judged[index] = MatchDetail.Bad;
        }
        SettleBaton();
        SyncDanLive();
        return true;
    }

    // ===== 描く =====

    // みんなの様子（ゲージ共有・個別ゲージ）：レーンの上に、名前とその人のゲージを小さく並べる
    private void DrawDanMates()
    {
        if (!IsOnline || Baton != null || online == null || end.Started || danEnd.Started) return;
        var rivals = online.Rivals;
        for (int i = 0; i < rivals.Count; i++)
        {
            MatchRival rival = rivals[i];
            Rectangle area = new(500 + i % 4 * 206, 20 + i / 4 * 62, 198, 54);
            SmoothShapes.Rectangle(area, 12, new Color(0, 0, 0, 165));
            float width = FontManager.Measure(rival.Name, 20).X;
            FontManager.Draw(rival.Name, area.X + 12, area.Y + 5, width > 112 ? 20 * 112 / width : 20, rival.Dropped ? new Color(150, 150, 150, 255) : Color.White);
            string value = rival.Dropped ? "切断" : $"{rival.Stats.Gauge}%";
            FontManager.Draw(value, area.X + area.Width - 12 - FontManager.Measure(value, 20).X, area.Y + 5, 20, rival.Dropped ? new Color(150, 150, 150, 255) : BatonTurnColor);
            Rectangle bar = new(area.X + 12, area.Y + 36, area.Width - 24, 8);
            SmoothShapes.Rectangle(bar, 4, new Color(255, 255, 255, 50));
            float filled = bar.Width * Math.Clamp(rival.Stats.Gauge, 0, 100) / 100f;
            if (filled > 0 && !rival.Dropped) SmoothShapes.Rectangle(new(bar.X, bar.Y, Math.Max(8, filled), 8), 4, new Color(255, 90, 60, 255));
        }
    }
}
