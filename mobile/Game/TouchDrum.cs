using System.Diagnostics;
using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Scenes;

namespace TakeTaiko.Mobile;

// 画面の太鼓とボタン。触れたら、本体の「太鼓のキー」を押したことにする
//   どの画面でも、下にうすい太鼓を出す（12/25 たけらい「こういう下の太鼓を薄く表示してそれで操作でいいんじゃない？」）
//   面がドン、面の外の下のほうは全部カッ。まん中で左右に分ける。太鼓より上は、そのままタップで押せる
//   設定と文字の入力では、下のほうもタップするので太鼓を出さない
//   位置と大きさは、もらったスクショ（2340×1080）を測った：ふちの上が 628、半径 569、面の半径 547
internal static unsafe class TouchDrum
{
    private enum Pad { LeftKa, LeftDon, RightDon, RightKa, Back, Settings, Log, Text, Enter, Erase }

    public static volatile bool Started;
    private static bool visible, hooked;
    private static float width, height;       // 画面の大きさ
    private static bool playing, drum;        // 演奏中か・太鼓を出しているか
    private static string scene = "";
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> typed = new();   // 文字入力の窓で入れた文字
    private static volatile bool asking;
    private static bool wantedText;
    private static int enterIn;   // このコマ数のあとで Enter を押す（文字を入れたのと同じコマだと、決定にならない）
    private static readonly List<(Rectangle Box, Pad Pad, string Text)> pads = [];
    private static readonly Dictionary<int, KeyboardKey> held = [];       // 指 → 押しているキー
    private static readonly List<KeyboardKey> pressedNow = [], releaseNext = [];
    private static readonly float[] light = new float[4];
    private static int touches; private static double delaySum, delayMax;

    // ログのファイルと、Android のログの両方に残す
    private static void Note(string text) { Console.WriteLine(text); Android.Util.Log.Info(TakeActivity.Tag, text); }

    // ===== 初期値 =====
    public static void FixConfig()
    {
        // 太鼓のキーが空だと、初回のキー設定の画面に入ってしまう。よくある D・F・J・K を入れておく（キーボードをつないでも使える）
        KeyboardKey[] first = [KeyboardKey.D, KeyboardKey.F, KeyboardKey.J, KeyboardKey.K];
        DrumPart[] parts = [DrumPart.LeftKa, DrumPart.LeftDon, DrumPart.RightDon, DrumPart.RightKa];
        for (int i = 0; i < 4; i++)
            if (ConfigManager.Key.DrumKeys.GetValueOrDefault(parts[i]) is not { Count: > 0 }) ConfigManager.Key.DrumKeys[parts[i]] = [first[i]];
    }

    private static float Scale => Math.Min(width / 1920f, height / 1080f);
    private const float Rim = 569, Face = 547;
    private static Vector2 DrumCenter => new(width / 2, height + 117 * Scale);
    private static float DonRadius => Face * Scale;
    private static float DrumTop => height - 540 * Scale;   // 演奏のレーンの下から

    // ===== 毎フレーム =====
    public static void Update()
    {
        if (!hooked)
        {
            hooked = true; Started = true;
            Native.TakeHookTouch();
            Note($"[Android] {TakeActivity.Device} / 画面 {Raylib.GetScreenWidth()}x{Raylib.GetScreenHeight()} / {TakeActivity.DisplayModes}Hz / {TakeActivity.AudioInfo}");
        }

        foreach (KeyboardKey key in releaseNext) if (!held.ContainsValue(key)) Native.TakeKey((int)key, 0);
        releaseNext.Clear(); pressedNow.Clear();
        float dt = Raylib.GetFrameTime();
        for (int i = 0; i < 4; i++) light[i] = Math.Max(0, light[i] - dt * 7);

        // 見えている間は、通知を引き下げても動かし続ける。ほかのアプリに切り替えたら止める（演奏中なら一時停止してから）
        bool now = Native.TakeVisible() != 0;
        if (now != visible)
        {
            visible = now;
            if (now) Raylib.SetWindowState(ConfigFlags.AlwaysRunWindow);
            else { Raylib.ClearWindowState(ConfigFlags.AlwaysRunWindow); if (playing) Press(KeyConfig.BackKey, 0); }
            Note(now ? "[Android] 見えている" : "[Android] 裏に回った");
        }

        if (SceneManager.Current?.GetType().Name is string name && name != scene)
        {
            scene = name;
            Note($"[Android] 画面 {scene} / {Summary()}");
        }

        UpdateText();
        Layout();
        Touch touch;
        while (Native.TakeNextTouch(&touch) != 0) OnTouch(touch);
    }

    // 文字の入力欄に入ったら、スマホの文字入力の窓を出す
    private static void UpdateText()
    {
        bool want = WindowsIme.TouchWanted;
        if (want && !wantedText) Ask();
        wantedText = want;
        if (enterIn > 0 && --enterIn == 0 && want) Press(KeyboardKey.Enter, 0);
        if (!typed.TryDequeue(out string? text) || !want) return;
        WindowsIme.AddText(text);
        if (SceneManager.Current is not FeedbackScene) enterIn = 6;   // 長い文を書く画面では、Enter は改行なので押さない
    }

    private static void Ask()
    {
        if (asking) return;
        asking = true;
        Note("[Android] 文字入力の窓");
        TakeActivity.AskText(text => { if (text != null) typed.Enqueue(text); asking = false; });
    }

    private static void Layout()
    {
        width = Raylib.GetScreenWidth(); height = Raylib.GetScreenHeight();
        playing = SceneManager.Current is PlayScene or LocalPlayScene && !Game.IsSettingsOpen;
        drum = !Game.IsSettingsOpen && !wantedText && SceneManager.Current is not (null or LoadingScene or FeedbackScene);
        float side = Math.Max((width - 1920 * Scale) / 2, width * 0.075f), gap = side * 0.06f, w = side - gap * 2, h = height;
        pads.Clear();
        pads.Add((new(gap, h * 0.03f, w, h * 0.13f), Pad.Back, "もどる"));
        if (!playing && wantedText)
        {
            float x = width - side + gap;
            pads.Add((new(x, h * 0.03f, w, h * 0.28f), Pad.Text, "文字"));
            pads.Add((new(x, h * 0.35f, w, h * 0.28f), Pad.Enter, "決定"));
            pads.Add((new(x, h * 0.67f, w, h * 0.28f), Pad.Erase, "けす"));
        }
        else if (Game.IsSettingsOpen) pads.Add((new(width - side + gap, h * 0.03f, w, h * 0.13f), Pad.Log, "ログ"));
        else if (!playing) pads.Add((new(width - side + gap, h * 0.03f, w, h * 0.13f), Pad.Settings, "設定"));

        // ここから始まったタッチは、ゲームの画面のタップにしない
        int nw, nh; Native.TakeWindowSize(&nw, &nh);
        float sx = nw / width, sy = nh / height;
        Span<float> blocks = stackalloc float[(pads.Count + 1) * 4];
        int n = 0;
        foreach (var p in pads) { blocks[n++] = p.Box.X * sx; blocks[n++] = p.Box.Y * sy; blocks[n++] = p.Box.Width * sx; blocks[n++] = p.Box.Height * sy; }
        if (drum) { blocks[n++] = 0; blocks[n++] = DrumTop * sy; blocks[n++] = nw; blocks[n++] = nh; }
        fixed (float* b = blocks) Native.TakeSetBlocks(b, n / 4);
    }

    private static void OnTouch(Touch t)
    {
        if (t.Action == 2) { Press(KeyConfig.BackKey, t.EventNs); return; }
        if (t.Action == 0)
        {
            if (held.Remove(t.Id, out KeyboardKey up)) Release(up);
            return;
        }
        int nw, nh; Native.TakeWindowSize(&nw, &nh);
        if (nw == 0 || nh == 0 || Find(new Vector2(t.X / nw * width, t.Y / nh * height)) is not Pad pad) return;
        switch (pad)
        {
            case Pad.Back: Press(KeyConfig.BackKey, t.EventNs); return;
            case Pad.Settings: if (ConfigManager.Key.SystemKeys.TryGetValue(SystemAction.Settings, out KeyboardKey open)) Press(open, t.EventNs); return;
            case Pad.Text: Ask(); return;
            case Pad.Enter: Press(KeyboardKey.Enter, t.EventNs); return;
            case Pad.Erase: Press(KeyboardKey.Backspace, t.EventNs); return;
            case Pad.Log: Note(TakeActivity.ShareLog() ? "[Android] ログを保存した" : "[Android] ログを保存できなかった"); return;
        }
        light[(int)pad] = 1;
        if (ConfigManager.Key.DrumKeys.GetValueOrDefault((DrumPart)(int)PartOf(pad)) is not { Count: > 0 } keys) return;
        if (held.Remove(t.Id, out KeyboardKey old)) Release(old);
        held[t.Id] = keys[0];
        Press(keys[0], t.EventNs, hold: true);
        double ms = (Native.TakeNowNs() - t.EventNs) / 1e6;
        touches++; delaySum += ms; delayMax = Math.Max(delayMax, ms);
        if (touches <= 5) Note($"[Android] 叩いた {pad} 受け取りまで {ms:0.0}ms");
    }

    private static DrumPart PartOf(Pad pad) => pad switch
    {
        Pad.LeftKa => DrumPart.LeftKa, Pad.LeftDon => DrumPart.LeftDon, Pad.RightDon => DrumPart.RightDon, _ => DrumPart.RightKa,
    };

    private static Pad? Find(Vector2 p)
    {
        foreach (var pad in pads) if (Raylib.CheckCollisionPointRec(p, pad.Box)) return pad.Pad;
        if (!drum || p.Y < DrumTop) return null;
        bool don = Vector2.Distance(p, DrumCenter) <= DonRadius, left = p.X < DrumCenter.X;
        return don ? (left ? Pad.LeftDon : Pad.RightDon) : (left ? Pad.LeftKa : Pad.RightKa);
    }

    // キーを押したことにする。触れた時刻も、判定に使う道へ流す
    private static void Press(KeyboardKey key, long eventNs, bool hold = false)
    {
        long now = Stopwatch.GetTimestamp();
        double ageMs = eventNs == 0 ? 0 : Math.Clamp((Native.TakeNowNs() - eventNs) / 1e6, 0, 500);
        WindowsKeyCapture.AddTouch(key, true, now - (long)(ageMs * Stopwatch.Frequency / 1000), ageMs);
        Native.TakeKey((int)key, 1);
        pressedNow.Add(key);
        if (!hold) releaseNext.Add(key);
    }

    // 同じフレームのうちに離しても、1フレームは押したままにする（すぐ離すと、押したことが見えない）
    private static void Release(KeyboardKey key)
    {
        if (held.ContainsValue(key)) return;
        if (pressedNow.Contains(key)) releaseNext.Add(key); else Native.TakeKey((int)key, 0);
    }

    // ===== 描く（1920×1080 の絵を画面に出したあと） =====
    public static void Draw()
    {
        float s = Scale;
        var red = new Color(226, 58, 91, 255); var blue = new Color(84, 180, 205, 255);
        if (drum)
        {
            // 後ろの絵（踊り子など）が見えるように、うすく出す
            Vector2 c = DrumCenter; float face = DonRadius, rim = Rim * s;
            SmoothShapes.Circle(c, face, new Color(255, 240, 214, 105));
            SmoothShapes.Ring(c, face, rim, new Color(40, 26, 20, 150));
            for (int i = -9; i <= 9; i++)   // ふちのびょう
            {
                float angle = i * 6.4f * MathF.PI / 180;
                SmoothShapes.Circle(c + new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * (face + rim) / 2, 7 * s, new Color(255, 226, 160, 150));
            }
            Raylib.DrawRectangleRec(new Rectangle(c.X - 1.5f * s, c.Y - face, 3 * s, face), new Color(60, 40, 30, 60));
            Half(c, 0, face, true, red, light[1]); Half(c, 0, face, false, red, light[2]);
            Half(c, face, rim + 46 * s, true, blue, light[0]); Half(c, face, rim + 46 * s, false, blue, light[3]);
        }
        foreach (var p in pads)
        {
            SmoothShapes.Rectangle(p.Box, 18 * s, new Color(70, 70, 84, 120));
            float size = Math.Min(34 * s, p.Box.Width * 0.24f);
            Vector2 t = FontManager.Measure(p.Text, size);
            FontManager.Draw(p.Text, p.Box.X + (p.Box.Width - t.X) / 2, p.Box.Y + (p.Box.Height - t.Y) / 2, size, Color.White);
        }
    }

    private static void Half(Vector2 c, float inner, float outer, bool left, Color color, float alpha)
    {
        if (alpha > 0) SmoothShapes.Ring(c, inner, outer, left ? 90 : -90, left ? 270 : 90, 64, Raylib.ColorAlpha(color, alpha * 0.6f));
    }

    public static string Summary() => $"音 {AudioManager.Status} / 曲の遅れの見積もり {AudioManager.MeasuredLatencyMs:0}ms / タッチ {touches}回 受け取りまで 平均 {(touches == 0 ? 0 : delaySum / touches):0.0}ms 最大 {delayMax:0.0}ms / 取りこぼし {Native.TakeDroppedTouches()} / FPS {Raylib.GetFPS()}";
}
