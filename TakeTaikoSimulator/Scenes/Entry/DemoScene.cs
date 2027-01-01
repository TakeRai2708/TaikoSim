using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Diagnostics;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Platform;

namespace TakeTaikoSimulator.Scenes;

// デモ画面（12/29 たけらい「デモ画面ほしいね。でもそれは設定でオンオフできるように。ドパガキじゃなく普通に」）
//
//   ・起動したら、まずこの画面（1/2 たけらい「デモは起動したときにほしい」。LoadScene.DemoOrEntry）
//   ・エントリーの黄色い板で 60秒さわらないと始まる（EntryScene）。何か押す・クリックするとエントリーに戻る
//   ・中身はスキンの Image/00.Demo/Animes/番号/Anime.aup2 を、番号の順にくり返す。音は aup2 に書いてあるもの
//   ・素材が無いスキンでは始まらず、エントリーのまま（12/30 たけらい「デモの素材がない場合はもうエントリー画面」）
//   ・00.Demo/Banner.png（お知らせの板）は左上（12/30 たけらい「これは左上にあるやつ」）。上の帯（Header.png）が出ている間だけ一緒に出す
//     細かい位置は推測：左上の小さいバージョンの字（y 25 まで）の下で、右の「1プレイ1曲」の札と高さの真ん中（y 91）をそろえた
//   ・ほかのウィンドウに切り替えたらエントリーに戻る（見ていないのに音だけ鳴り続けないように）
public sealed class DemoScene : Scene
{
    public const float IdleSeconds = 60f;
    private const string Folder = "Image/00.Demo/Animes";
    //   Banner_2.png・Banner_3.png … も置いてあれば、順番に入れ替える（12/30 たけらい「順番に回そ！」）
    private const string BannerFolder = "Image/00.Demo/";
    private const float BannerSeconds = 8f, BannerFade = 0.5f;
    private const float BannerX = 8f, BannerCenterY = 95f;
    private const float SoundAheadFrames = 90f;   // 音は、鳴らす 1.5秒前から裏で読んでおく

    // 素材があるのに1つも出せなかったスキン（何度も始めて、すぐ戻るのをくり返さないため）
    private static int brokenGeneration = -1;

    private readonly string[] files;
    private int nextFile;
    private Task<Aup2?>? loading;
    private Aup2? anime, upcoming;
    private float seconds;          // 今のアニメが始まってからの秒
    private float shown;            // 描くコマ。絵の用意が間に合わないときは、前のコマのまま待つ
    private int failures;           // 続けて出せなかった数
    private readonly List<string> banners = new();
    private float bannerTime;       // 板が出ていた秒の合計（板の順番に使う）
    private bool leaving;
    private float fade = 1f;        // 戻るときに、音も一緒に小さくする
    private readonly List<Playing> sounds = new();

    private sealed class Playing(Aup2.SoundCue cue)
    {
        public readonly Aup2.SoundCue Cue = cue;
        public Task<Song?>? Loading;
        public int Audio;
        public Song? Song;
        public bool Started, Done;
    }

    private DemoScene(string[] files) => this.files = files;

    public override bool TouchDrumHidden => true;    // スマホ：太鼓は出さない。どこをさわってもエントリーに戻る
    public override bool CanOpenSettings => false;   // 設定のキーでも、まずエントリーに戻る

    /// <summary>今のスキンのデモ画面。素材が無ければ null</summary>
    public static DemoScene? Create()
    {
        string[] files = Files();
        return files.Length == 0 || brokenGeneration == SkinManager.Generation ? null : new DemoScene(files);
    }

    // 設定の画面が毎フレーム聞くので、スキンごとに1回だけ調べる
    private static int materialGeneration = -1;
    private static bool material;
    public static bool HasMaterial
    {
        get
        {
            if (materialGeneration == SkinManager.Generation) return material;
            materialGeneration = SkinManager.Generation;
            return material = Files().Length > 0;
        }
    }

    private static string[] Files()
    {
        if (SkinManager.SystemSkin || SkinManager.CurrentPath is not string skin) return [];
        string root = Path.Combine(skin, Folder.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(root)) return [];
        try
        {
            return Directory.EnumerateDirectories(root).Select(d => (Path: Path.Combine(d, "Anime.aup2"), Name: Path.GetFileName(d)))
                .Where(d => File.Exists(d.Path))
                .OrderBy(d => int.TryParse(d.Name, out int n) ? n : int.MaxValue).ThenBy(d => d.Name, StringComparer.Ordinal)
                .Select(d => d.Path).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public override void Enter()
    {
        // 板は小さいので、始まる前（暗い間）に全部読んでおく
        AddBanner("Banner.png");
        for (int i = 2; AddBanner($"Banner_{i}.png"); i++) { }
        StartLoading();
    }

    private bool AddBanner(string name)
    {
        if (SkinManager.GetTexture(BannerFolder + name) == null) return false;
        banners.Add(BannerFolder + name);
        return true;
    }

    private void StartLoading()
    {
        string file = files[nextFile];
        nextFile = (nextFile + 1) % files.Length;
        loading = Task.Run(() => Aup2.Load(file) is { HasAnyImage: true, LastFrame: > 0 } loaded ? loaded : null);
    }

    public override void Exit()
    {
        StopSounds();
        anime?.Unload();
        upcoming?.Unload();
        anime = upcoming = null;
    }

    // 暗くなっていく間（戻るとき）：絵は動かしたまま、音を小さくする
    public override void UpdateBlocked(float dt)
    {
        if (leaving) fade = Math.Max(0f, fade - dt / 0.3f);
        // 起動のとき：読み込み画面が消えるまでは、最初の絵で止めておく（音も出さない）
        Advance(SceneManager.IntroPlaying ? 0f : dt);
    }

    public override void Update(float dt)
    {
        if (AnyInput() || !AppWindow.IsWindowFocused()) { Leave(); return; }
        Advance(dt);
    }

    public override void OnBack() => Leave();

    // 何か押したか（スクショのキーは、デモを撮れるように数えない）
    public static bool AnyInput() => KeyPresses.Any && !InputManager.IsSystemPressed(SystemAction.Screenshot)
        || AppWindow.IsMouseButtonPressed(MouseButton.Left) || AppWindow.IsMouseButtonPressed(MouseButton.Right);

    private void Leave()
    {
        if (leaving) return;
        leaving = true;
        SceneManager.Simple(new EntryScene());
    }

    private void Advance(float dt)
    {
        // 次のアニメを裏で読む（文字のファイルなので、読むだけなら軽い。画像は出番の少し前から）
        if (loading is { IsCompleted: true } done)
        {
            loading = null;
            upcoming = done.IsCompletedSuccessfully ? done.Result : null;
            if (upcoming != null) { failures = 0; upcoming.StartStreaming(); }
            else if (++failures >= files.Length)
            {
                Console.WriteLine("[デモ] 出せるアニメが無いので、エントリーに戻ります");
                brokenGeneration = SkinManager.Generation;
                Leave();
                return;
            }
            else StartLoading();
        }

        if (anime != null)
        {
            seconds += dt;
            float frame = seconds * Aup2.FramesPerSecond;
            float inside = Math.Min(frame, anime.LastFrame);
            anime.UpdateStreaming(inside, shown);
            if (anime.CanDraw(inside)) shown = inside;
            if (anime.IsShowing("Header.png", shown)) bannerTime += dt;
            UpdateSounds(frame);
            if (frame <= anime.LastFrame) { if (frame >= anime.LastFrame - 60f) upcoming?.UpdateStreaming(0f, 0f); return; }
        }
        // 終わった：次の画像の最初のところがそろったら入れ替える（それまでは最後の絵のまま）
        if (upcoming == null || !upcoming.UpdateStreaming(0f, 0f)) return;
        StopSounds();
        anime?.Unload();
        anime = upcoming;
        upcoming = null;
        seconds = shown = 0f;
        foreach (Aup2.SoundCue cue in anime.Sounds) sounds.Add(new Playing(cue));
        DebugLog.Event("デモ", $"{anime.LastFrame + 1}コマ・音{anime.Sounds.Count}つ");
        StartLoading();
        UpdateSounds(0f);
    }

    private float Volume(Playing p) => (float)ConfigManager.Sound.GetFinalVolume(ConfigManager.Sound.BgmVolume) * p.Cue.Volume * fade;

    private void UpdateSounds(float frame)
    {
        if (SceneManager.IntroPlaying) return;
        foreach (Playing p in sounds)
        {
            if (p.Done) continue;
            if (frame > p.Cue.End + 1f) { Stop(p); continue; }
            if (frame < p.Cue.Start - SoundAheadFrames) continue;
            if (!p.Started && p.Loading == null && p.Song == null)
            {
                if (!AudioManager.IsAvailable || !File.Exists(p.Cue.Path)) { p.Done = true; continue; }
                p.Audio = AudioManager.Generation;
                p.Loading = Task.Run(() => Song.Load(p.Cue.Path, out _));
            }
            // 音の出力を準備し直したら、前の音はもう使えない（片付けもしない）
            if (p.Audio != AudioManager.Generation) { p.Song = null; p.Loading = null; p.Done = true; continue; }
            if (p.Loading is { IsCompleted: true } done)
            {
                p.Loading = null;
                p.Song = done.IsCompletedSuccessfully ? done.Result : null;
                if (p.Song == null) { p.Done = true; continue; }
            }
            if (p.Song == null || frame < p.Cue.Start) continue;
            p.Song.SetVolume(Volume(p));
            if (p.Started) continue;
            p.Started = true;
            // 読むのが遅れたときは、その分だけ先から鳴らす（絵とずれないように）
            p.Song.Play((p.Cue.Offset + (frame - p.Cue.Start) / Aup2.FramesPerSecond) * 1000.0);
        }
    }

    private static void Stop(Playing p)
    {
        p.Done = true;
        int audio = p.Audio;
        p.Loading?.ContinueWith(t => { if (t.IsCompletedSuccessfully && audio == AudioManager.Generation) t.Result?.Dispose(); });
        p.Loading = null;
        if (p.Song != null && audio == AudioManager.Generation) p.Song.Dispose();
        p.Song = null;
    }

    private void StopSounds()
    {
        foreach (Playing p in sounds) if (!p.Done) Stop(p);
        sounds.Clear();
    }

    public override void ApplyVolume()
    {
        foreach (Playing p in sounds) if (p.Started && !p.Done && p.Audio == AudioManager.Generation) p.Song?.SetVolume(Volume(p));
    }

    public override void Draw()
    {
        Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, Color.Black);
        anime?.Draw(shown, new Vector2((Screen.Width - anime.Width) / 2f, (Screen.Height - anime.Height) / 2f), 1f, holdLast: true);
        if (anime?.IsShowing("Header.png", shown) == true) DrawBanners();
    }

    private void DrawBanners()
    {
        if (banners.Count == 0) return;
        int turn = (int)(bannerTime / BannerSeconds);
        DrawBanner(turn, 1f);
        // 最後の0.5秒で、次の板を上から重ねて濃くしていく（どれも同じ形なので、すける所は出ない）
        float left = BannerSeconds - bannerTime % BannerSeconds;
        if (banners.Count > 1 && left < BannerFade) DrawBanner(turn + 1, 1f - left / BannerFade);
    }

    private void DrawBanner(int turn, float alpha)
    {
        if (SkinManager.GetTexture(banners[turn % banners.Count]) is Texture2D banner)
            Raylib.DrawTextureV(banner, new Vector2(BannerX, BannerCenterY - banner.Height / 2f), Raylib.Fade(Color.White, alpha));
    }
}
