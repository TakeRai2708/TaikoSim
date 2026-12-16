using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Online;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Scenes;

internal sealed class OnlineScene : Scene
{
    private readonly RoomPanel panel = new();
    private SongEntry? selected;
    private string genre = "";
    private bool picking;

    public override string? MenuBgmFile => MenuBgm.EntryFile;
    public override bool CanOpenSettings => false;
    public override bool IsWaitingKey => true;

    public override void Enter()
    {
        picking = false;
        EosLogin.Start();
        panel.Show();
        if (!SongList.IsScanned && !SongList.IsScanning) SongList.StartScan();
    }

    public override void Update(float dt)
    {
        panel.Update();
        if (panel.Open) return;
        if (panel.Duel != null)
            SceneManager.ToSongSelectFromMode(new SongSelectScene(fromMode: true) { Duel = panel.Duel });
        else if (panel.Member)
        {
            picking = true;
            SceneManager.ToSongSelectFromMode(new SongSelectScene(fromMode: true) { Sharing = this });
        }
        else SceneManager.Simple(new ModeSelectScene());
    }

    // Keep the room alive while the host browses the song library.
    internal void UpdatePicker()
    {
        panel.Update();
        if (!panel.Member) ReturnFromPicker();
    }

    internal void ReturnFromPicker(SongEntry? song = null, SongCategory? category = null)
    {
        if (song != null)
        {
            selected = song;
            genre = string.IsNullOrWhiteSpace(category?.Genre) ? category?.Title ?? "その他" : category.Genre;
        }
        SceneManager.Simple(this);
    }

    public override void OnBack() => panel.Back();
    public override void Exit()
    {
        if (!picking) panel.Exit();
    }

    public override void Draw()
    {
        Gui.BeginFrame();
        panel.Draw(selected, genre);
    }
}
