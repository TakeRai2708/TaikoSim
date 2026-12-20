using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

// ルームで遊ぶ曲（Match は、どの演奏の準備か）
internal sealed record RoomSong(SongEntry Song, SongCategory Category, string Match);

internal sealed class OnlineScene : Scene
{
    private readonly RoomPanel panel = new();
    // 選曲・演奏に出ている間（ルームから抜けない）。戻ってきたら false（12/16：前は選曲のときだけだった）
    private bool away;
    // みんなで演奏の通信（戻ってきたら止める）
    private RoomMatch? active;

    public override string? MenuBgmFile => MenuBgm.EntryFile;
    public override bool CanOpenSettings => false;
    public override bool IsWaitingKey => true;

    public override void Enter()
    {
        away = false;
        active?.Close();
        active = null;
        EosLogin.Start();
        panel.Show();
        if (!SongList.IsScanned && !SongList.IsScanning) SongList.StartScan();
    }

    public override void Update(float dt)
    {
        panel.Update();
        // みんなで演奏が始まった：その難易度で演奏画面へ（終わったら、このルームの画面に戻る）
        if (panel.Launch is var (path, course, match, title) && panel.Client is { } client)
        {
            panel.ClearLaunch();
            active = new RoomMatch(client, match, () => this);
            away = true;
            MenuSounds.Don();
            // title は「ジャンル　曲名」。読み込み画面には曲名だけを出す（12/21）
            SceneManager.ToPlayWithLoading(new PlayScene(path, (CourseType)course) { Match = active }, title.Split('　', 2)[^1], "");
            return;
        }
        // 曲の準備ができた：いつもの難易度の画面へ
        if (panel.Choosing is { } song)
        {
            panel.ClearChoosing();
            away = true;
            SceneManager.Simple(new SongSelectScene(returningFromDifficulty: true) { Sharing = this, RoomSong = song });
            return;
        }
        if (panel.Open) return;
        if (panel.Duel != null)
            SceneManager.ToSongSelectFromMode(new SongSelectScene(fromMode: true) { Duel = panel.Duel });
        else if (panel.Member)
        {
            away = true;
            SceneManager.ToSongSelectFromMode(new SongSelectScene(fromMode: true) { Sharing = this });
        }
        else SceneManager.Simple(new ModeSelectScene());
    }

    // Keep the room alive while the host browses the song library.
    //   match：難易度を選んでいる演奏。ホストが曲を変えた・先に始めたときは、ルームの画面に戻る
    internal void UpdatePicker(string? match = null)
    {
        panel.Update();
        if (!panel.Member || match != null && !panel.IsPreparing(match)) ReturnFromPicker();
    }

    internal void ChooseCourse(CourseType type)
    {
        panel.ChooseCourse((int)type);
        SceneManager.Simple(this);
    }

    internal void ReturnFromPicker(SongEntry? song = null, SongCategory? category = null)
    {
        if (song != null)
        {
            string genre = string.IsNullOrWhiteSpace(category?.Genre) ? category?.Title ?? "その他" : category.Genre;
            panel.Offer(song.TjaPath, genre);
        }
        SceneManager.Simple(this);
    }

    public override void OnBack() => panel.Back();
    public override void Exit()
    {
        if (!away) panel.Exit();
    }

    public override void Draw()
    {
        Gui.BeginFrame();
        panel.Draw();
    }
}
