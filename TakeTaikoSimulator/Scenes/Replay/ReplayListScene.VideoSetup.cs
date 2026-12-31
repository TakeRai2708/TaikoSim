using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.UI;
using TakeTaikoSimulator.Video;

namespace TakeTaikoSimulator.Scenes;

// 「動画にする」を押したあとの、動画の設定（12/31）。選んだものは GameConfig に残って、次も同じになる
public sealed partial class ReplayListScene
{
    private enum SetupRow { Fps, Quality, Size, Music, Se, Result, Scoreboard }
    private static readonly SetupRow[] PcRows = Enum.GetValues<SetupRow>();
    private static readonly SetupRow[] PhoneRows = PcRows.Where(r => r != SetupRow.Size).ToArray();   // スマホは 1080p だけ（端末によって作れないので）
    private static SetupRow[] SetupRows => Phone ? PhoneRows : PcRows;

    private (ReplayData Replay, string Song)? setup;
    private VideoOptions setupOptions;
    private int setupRow;
    private float setupShown;

    private bool VideoOpen => video != null || setup != null;   // どちらかの板が出ている（後ろは押せない）

    private static Rectangle SetupPanel => Phone ? new(280, 20, 1360, 1040) : new(480, 90, 960, 900);
    private static float SetupX => SetupPanel.X + (Phone ? 70 : 60);
    private static float SetupWidth => SetupPanel.Width - (Phone ? 140 : 120);
    private static float SetupTop => SetupPanel.Y + (Phone ? 152 : 124);
    private static float SetupStep => Phone ? 98 : 74;

    private void OpenSetup(ReplayData replay, string song)
    {
        setup = (replay, song);
        setupOptions = SavedVideoOptions();
        setupRow = 0;
        setupShown = 0f;
    }

    // 前に選んだ設定。音量をまだ決めていなければ、今の音量のバランスのまま、大きい方を 80 にする
    //   （ゲームの音量は、人によって 25% などに下げてあるので、そのままだと動画の音が小さい）
    private static VideoOptions SavedVideoOptions()
    {
        GameConfig game = ConfigManager.Game;
        SoundConfig sound = ConfigManager.Sound;
        int music = game.VideoMusicVolume, se = game.VideoSeVolume;
        if (music < 0 || se < 0)
        {
            float loud = Math.Max(sound.MusicVolume, sound.SeVolume);
            (music, se) = loud <= 0 ? (80, 80) : ((int)MathF.Round(sound.MusicVolume * 80 / loud), (int)MathF.Round(sound.SeVolume * 80 / loud));
        }
        VideoOptions options = new VideoOptions(game.VideoFps, game.VideoMbps, game.VideoHeight, music, se, game.VideoResult, game.VideoScoreboard).Fixed();
        return Phone ? options with { Height = 1080 } : options;
    }

    private void KeepVideoOptions()
    {
        GameConfig game = ConfigManager.Game;
        bool louder = setupOptions.Music != SavedVideoOptions().Music || setupOptions.Se != SavedVideoOptions().Se;
        (game.VideoFps, game.VideoMbps, game.VideoResult, game.VideoScoreboard) = (setupOptions.Fps, setupOptions.Mbps, setupOptions.Result, setupOptions.Scoreboard);
        if (!Phone) game.VideoHeight = setupOptions.Height;
        if (louder) (game.VideoMusicVolume, game.VideoSeVolume) = (setupOptions.Music, setupOptions.Se);   // さわっていなければ、ゲームの音量に合わせ続ける
        ConfigManager.SaveAll();
    }

    private void StartVideo()
    {
        if (setup is not { } wanted) return;
        MenuSounds.Don();
        KeepVideoOptions();
        setup = null;
        bool wait = VideoQueue.Busy;
        VideoJob job = VideoQueue.Add(wanted.Replay, wanted.Song, setupOptions);
        if (Phone) { ShowVideo(job); return; }
        Say(wait ? "動画の順番待ちに追加しました" : "動画を作り始めました。ほかの画面に移っても続きます");
    }

    // できた動画・だめだった動画を、設定を変えてもう一度
    private void RemakeVideo()
    {
        if (video is not { } old) return;
        MenuSounds.Don();
        CloseVideo();
        OpenSetup(old.Replay, old.Song);
    }

    private bool SetupBack()
    {
        if (setup == null) return false;
        setup = null;
        MenuSounds.Ka();
        return true;
    }

    // 板が出ている間は true
    private bool UpdateSetup(float dt, bool decide, int side)
    {
        if (setup == null) return false;
        setupShown = Math.Min(1f, setupShown + dt / 0.18f);
        if (decide) { StartVideo(); return true; }
        int move = (Hit(KeyboardKey.Down) ? 1 : 0) - (Hit(KeyboardKey.Up) ? 1 : 0);
        if (move != 0) { setupRow = (setupRow + move + SetupRows.Length) % SetupRows.Length; MenuSounds.Ka(); }
        else if (side != 0) ChangeSetup(SetupRows[setupRow], Math.Sign(side));
        return true;
    }

    private void ChangeSetup(SetupRow row, int by)
    {
        VideoOptions o = setupOptions, before = o;
        static int Next(int[] choices, int now, int by) => choices[Math.Clamp(Array.IndexOf(choices, now) + by, 0, choices.Length - 1)];
        // 音量のバーにマウスが乗っているときは、バーの方が ←→ を使う（Gui.Slider）
        if (row is SetupRow.Music or SetupRow.Se && Gui.IsMouseOver(SetupControl(Array.IndexOf(SetupRows, row)))) return;
        setupOptions = row switch
        {
            SetupRow.Fps => o with { Fps = Next(VideoOptions.FpsChoices, o.Fps, by) },
            SetupRow.Quality => o with { Mbps = Next(VideoOptions.MbpsChoices, o.Mbps, by) },
            SetupRow.Size => o with { Height = Next(VideoOptions.HeightChoices, o.Height, by) },
            SetupRow.Music => o with { Music = Math.Clamp(o.Music + by * 5, 0, 100) },
            SetupRow.Se => o with { Se = Math.Clamp(o.Se + by * 5, 0, 100) },
            SetupRow.Result => o with { Result = by < 0 },
            _ => o with { Scoreboard = by < 0 },
        };
        setupOptions = setupOptions.Limited(row == SetupRow.Size);
        if (setupOptions != before) MenuSounds.Ka();
    }

    // ===== 描画 =====

    private static Rectangle SetupControl(int row)
    {
        float label = Phone ? 330 : 236, height = Phone ? 80 : 56;
        return new(SetupX + label, SetupTop + row * SetupStep, SetupWidth - label, height);
    }

    private void DrawSetup()
    {
        if (setup is not { } wanted) return;
        float ease = 1f - MathF.Pow(1f - setupShown, 3f);
        Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, new Color(0, 0, 0, (int)(170 * ease)));
        Gui.SetClip(setupShown >= 1f ? SetupPanel : new(0, 0, 0, 0));
        Rlgl.PushMatrix();
        Rlgl.Translatef(0, 24f * (1f - ease), 0);
        UiTheme.FillPanel(SetupPanel, 22);
        SmoothShapes.Border(SetupPanel, 22, 1.5f, Gui.BorderColor);
        ReplayData replay = wanted.Replay;
        FontManager.Draw("動画の設定", SetupX, SetupPanel.Y + 24, Phone ? 46 : 36, Gui.SakuraColor);
        FontManager.Draw(Fit($"{replay.Title}　{Chart.GetCourseName(replay.Course)}　{replay.Score}", SetupWidth, VideoText(22)), SetupX, SetupPanel.Y + (Phone ? 84 : 70), VideoText(22), Gui.SubTextColor);

        VideoOptions before = setupOptions;
        for (int i = 0; i < SetupRows.Length; i++) DrawSetupRow(i);
        if (setupOptions != before && AppWindow.IsMouseButtonPressed(MouseButton.Left)) MenuSounds.Ka();

        // 下：大きさのめやすと、選んでいるものの説明
        float y = SetupTop + SetupRows.Length * SetupStep + (Phone ? 0 : 4), line = Phone ? 42 : 32, text = Phone ? 28 : 22;
        double seconds = (replay.Hits.Count > 0 ? replay.Hits[^1].JudgeMs / 1000 / Math.Max(0.1, replay.PlaySpeed) : 60) + 5 + (setupOptions.Result ? 8.6 : 0);
        FontManager.Draw($"長さ 約{VideoTime(seconds)}　大きさ 約{seconds * setupOptions.BytesPerSecond / 1048576:0} MB", SetupX, y, text, Gui.TextColor);
        FontManager.Draw(Fit(SetupHelp(SetupRows[setupRow]), SetupWidth, text), SetupX, y + line, text, Gui.SubTextColor);
        FontManager.Draw(Phone ? "できるまで、画面を開いたままにしてください" : "演奏中は一時停止します。演奏が終わると、続きから作ります", SetupX, y + line * 2, text, Gui.SakuraColor);

        float height = Phone ? 100 : 66, gap = 14, half = (SetupWidth - gap) / 2, bottom = SetupPanel.Y + SetupPanel.Height - height - (Phone ? 26 : 32);
        if (Gui.PrimaryButton(new(SetupX, bottom, half, height), "動画を作る", VideoText(26))) StartVideo();
        if (Gui.Button(new(SetupX + half + gap, bottom, half, height), "キャンセル", VideoText(26))) SetupBack();
        Rlgl.PopMatrix();
        Gui.ResetClip();
    }

    private void DrawSetupRow(int index)
    {
        SetupRow row = SetupRows[index];
        Rectangle area = SetupControl(index);
        if (Gui.IsMouseOver(new(SetupX, area.Y - 8, SetupWidth, SetupStep)) && AppWindow.GetMouseDelta() != Vector2.Zero) setupRow = index;   // 乗せた行の説明を出す
        bool on = index == setupRow;
        float size = Phone ? 34 : 25;
        if (on) SmoothShapes.Rectangle(new(SetupX - 20, area.Y + 6, 5, area.Height - 12), 2.5f, Gui.AccentColor);
        string label = row switch
        {
            SetupRow.Fps => "なめらかさ", SetupRow.Quality => "画質（Mbps）", SetupRow.Size => "大きさ", SetupRow.Music => "曲の音量",
            SetupRow.Se => "打音の音量", SetupRow.Result => "リザルト", _ => "良・可・不可の表示",
        };
        float width = FontManager.Measure(label, size).X, room = area.X - SetupX - 16;
        if (width > room) size *= room / width;
        FontManager.Draw(label, SetupX, area.Y + (area.Height - size) / 2 - 2, size, on ? Gui.TextColor : Gui.SubTextColor);

        VideoOptions o = setupOptions;
        int Pick(int[] choices, int now, string[] names) => choices[Math.Max(0, Gui.Segmented($"videoSetup:{row}", area, names, Array.IndexOf(choices, now)))];
        bool YesNo(bool now, string yes, string no) => Gui.Segmented($"videoSetup:{row}", area, [yes, no], now ? 0 : 1) == 0;
        int Volume(int now)
        {
            float box = Phone ? 120 : 84;
            int value = Gui.Slider($"videoSetup:{row}", new(area.X + 14, area.Y + (area.Height - 34) / 2, area.Width - box - 50, 34), new(area.X + area.Width - box, area.Y + (area.Height - 46) / 2, box, 46), now, 0, 100);
            // マウスがバーに乗っているだけのとき、ほかの行を選んで ←→ を押しても、音量は動かさない
            return on || AppWindow.IsMouseButtonDown(MouseButton.Left) || !Hit(KeyboardKey.Left) && !Hit(KeyboardKey.Right) ? value : now;
        }
        setupOptions = row switch
        {
            SetupRow.Fps => o with { Fps = Pick(VideoOptions.FpsChoices, o.Fps, ["30fps", "60fps", "120fps"]) },
            SetupRow.Quality => o with { Mbps = Pick(VideoOptions.MbpsChoices, o.Mbps, ["標準 12", "高 24", "最高 40", "特大 80"]) },
            SetupRow.Size => o with { Height = Pick(VideoOptions.HeightChoices, o.Height, ["1080p", "1440p", "4K"]) },
            SetupRow.Music => o with { Music = Volume(o.Music) },
            SetupRow.Se => o with { Se = Volume(o.Se) },
            SetupRow.Result => o with { Result = YesNo(o.Result, "入れる", "入れない") },
            _ => o with { Scoreboard = YesNo(o.Scoreboard, "出す", "消す") },
        };
        setupOptions = setupOptions.Limited(row == SetupRow.Size);
    }

    private string SetupHelp(SetupRow row) => row switch
    {
        SetupRow.Fps when setupOptions.Fps == 120 => "120fps：YouTube では 60fps になります。作る時間は約2倍。4K とは一緒に選べません",
        SetupRow.Fps => "60fps がおすすめです。30fps は、作る時間と大きさを減らしたいときに",
        SetupRow.Quality when setupOptions.Mbps < 24 && setupOptions.Height > 1080 => "1440p・4K には、24 以上がおすすめです",
        SetupRow.Quality => "数字が大きいほど、動きの速い所がきれいになり、ファイルも大きくなります",
        SetupRow.Size when setupOptions.Height == 2160 => "4K は 60fps までです（120fps は選べません）。作る時間は長くなります",
        SetupRow.Size when setupOptions.Height > 1080 => "YouTube に上げたときの画質が落ちにくくなります。作る時間は長くなります",
        SetupRow.Size => "スキンの画像は 1080p 用なので、ふつうは 1080p で十分です",
        SetupRow.Music or SetupRow.Se => "この動画だけの音量です。ゲームの音量は変わりません",
        SetupRow.Result => "演奏のあとのリザルト画面も、動画に入れるかどうか",
        _ => "演奏画面の左下にある、良・可・不可・連打数の表示",
    };
}
