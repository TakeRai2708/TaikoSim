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
    private bool danIntroShown;   // 段位選択の入りの演出（扉 → 道場）は、最初に入ったときだけ（ひとりの段位で、戻ってきたとき出さないのと同じ）

    // BGM は流さない（12/22 たけらい「オンラインはbgm無くてもいいかも」）
    public override string? MenuBgmFile => null;
    public override bool IsOnline => true;
    public bool InRoom => panel.Member;
    public override bool CanOpenSettings => panel.AllowSettingsKey;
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
        if (panel.Launch is var (path, course, match, title, song, category) && panel.Client is { } client)
        {
            panel.ClearLaunch();
            active = new RoomMatch(client, match, () => this, panel.Style.Baton);
            away = true;
            MenuSounds.Don();
            // 曲名は、選曲画面と同じもの（TITLEJA が優先）。板は box.def の色、難易度はスキンの札（12/22）
            SceneManager.ToPlayWithLoading(new PlayScene(path, (CourseType)course) { Match = active, Plates = panel.Plates(), MyNo = panel.MyNo, HideNext = panel.Style.HideNext }, song?.Title ?? title, song?.Subtitle ?? "",
                board: new LoadingBoard(category, (CourseType)course, song?.Courses.Find(c => (int)c.Type == course).Level ?? 0));
            return;
        }
        // みんなで段位が始まった：道場の読み込み画面をはさんで、1曲目へ
        if (panel.LaunchDan is var (json, danMatch) && panel.Client is { } danClient)
        {
            panel.ClearLaunch();
            if (RoomPanel.LoadDan(json) is not { } dan) return;   // 読めない段位は、準備のところで受け取れない
            PlayStyle style = panel.Style;
            active = new RoomMatch(danClient, danMatch, () => this, style.Baton, style.Dan);
            away = true;
            MenuSounds.Don();
            SceneManager.ToDanPlay(new PlayScene(dan) { Match = active, Plates = panel.Plates(), MyNo = panel.MyNo, HideNext = style.HideNext, DanStyle = style }, dan);
            return;
        }
        // 曲の準備ができた：いつもの難易度の画面へ
        if (panel.Choosing is { } choosing)
        {
            panel.ClearChoosing();
            away = true;
            SceneManager.Simple(new SongSelectScene(returningFromDifficulty: true) { Sharing = this, RoomSong = choosing });
            return;
        }
        if (panel.Open) return;
        if (panel.Duel != null)
            SceneManager.ToSongSelectFromMode(new SongSelectScene(fromMode: true) { Duel = panel.Duel });
        else if (panel.Member)
        {
            away = true;
            if (panel.Style.IsDan)
            {
                SceneManager.ToDanSelectFromMode(new DanSelectScene(intro: !danIntroShown) { Sharing = this });
                danIntroShown = true;
            }
            else SceneManager.ToSongSelectFromMode(new SongSelectScene(fromMode: true) { Sharing = this });
        }
        else SceneManager.Simple(new ModeSelectScene());
    }

    // 設定を開いている間も、ルームの通信は続ける（12/22 たけらい「オンライン画面で設定開けないの致命的」）
    //   前は設定を開くと通信が止まって、ルームから外されてしまうので、開けないようにしていた
    public override void UpdateBehindSettings()
    {
        panel.Update(keys: false);
        if (panel.Launch != null || panel.LaunchDan != null) Game.ForceCloseSettings();   // 演奏が始まる：設定を閉じて、次の Update で演奏画面へ
    }

    // Keep the room alive while the picker browses the song library.
    //   match：難易度を選んでいる演奏。ホストが曲を変えた・先に始めたときは、ルームの画面に戻る
    internal void UpdatePicker(string? match = null)
    {
        panel.Update();
        // 選曲中に、選曲担当がほかの人に変わった（ホストが取り戻した・指名した）
        if (match == null && panel.Member && !panel.CanPick) { panel.PickLost(); ReturnFromPicker(); return; }
        if (!panel.Member || match != null && !panel.IsPreparing(match)) ReturnFromPicker();
    }

    internal void ChooseCourse(CourseType type)
    {
        panel.ChooseCourse((int)type);
        SceneManager.Simple(this);
    }

    // 選曲担当が曲と自分の難易度を決めた：曲を配って、ルームの画面へ
    internal void OfferSong(SongEntry song, SongCategory? category, CourseType type)
    {
        string genre = string.IsNullOrWhiteSpace(category?.Genre) ? category?.Title ?? "その他" : category.Genre;
        panel.Offer(song.TjaPath, genre, (int)type);
        SceneManager.Simple(this);
    }

    // 選曲担当が段位を決めた
    internal void OfferDan(DanCourse dan)
    {
        panel.OfferDan(dan);
        SceneManager.Simple(this);
    }

    internal void ReturnFromPicker() => SceneManager.Simple(this);

    public override void OnBack() => panel.Back();
    public override void Exit()
    {
        panel.CancelLeaveHold();
        if (!away) panel.Exit();
    }

    public override void Draw()
    {
        Gui.BeginFrame();
        panel.Draw();
    }
}
