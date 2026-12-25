using System.Diagnostics;
using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Diagnostics;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Platform;
using TakeTaikoSimulator.Scenes;

namespace TakeTaiko.Mobile;

// 画面の太鼓とボタン。触れたら、本体の「太鼓のキー」を押したことにする
//   どの画面でも、下にうすい太鼓を出す（12/25 たけらい「こういう下の太鼓を薄く表示してそれで操作でいいんじゃない？」）
//   面がドン、面の外の下のほうは全部カッ。まん中で左右に分ける。太鼓より上は、そのままタップで押せる
//   設定・着せ替え・文字の入力・演奏や特訓を止めている間は、下のほうもタップするので太鼓を出さない
//   キーボードのファンクションキーの代わりは、左右の黒い所のボタン（12/25 たけらいが見本を見て OK）
//   演奏中の「もどる」「やり直し」は 0.5秒の長押し（まちがってさわっても止まらないように）
//   太鼓の大きさ・濃さ・高さは設定の「太鼓」。形と絵は Platform/TouchDrumView.cs
internal static unsafe class TouchDrum
{
    private enum Pad { LeftKa, LeftDon, RightDon, RightKa, Back, Settings, Text, Enter, Erase, Search, Favorite, Option, Retry, Pause, Apply }

    public static volatile bool Started;
    private static bool visible, hooked;
    private static float width, height;       // 画面の大きさ
    private static bool playing, drum;        // 演奏中か・太鼓を出しているか
    private static string scene = "";
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> typed = new();   // 文字入力の窓で入れた文字
    private static volatile bool asking;
    private static bool wantedText;
    private static int enterIn;   // このコマ数のあとで Enter を押す（文字を入れたのと同じコマだと、決定にならない）
    private static readonly List<(Rectangle Box, Pad Pad, string Text, float Hold)> pads = [];   // Hold：長押しの秒（0 ならさわったらすぐ）
    private const float PlayHold = 0.5f, TrainingHold = 0.8f;   // 特訓の「もどる」は、本体の長押し（0.8秒）と同じ
    private static Pad? holding; private static int holdFinger; private static float holdTime;
    private static bool stopped, wasStopped;   // 演奏・特訓を止めているか
    private static bool favorite, applyReady;   // 絵の色（お気に入りに入っている・着せ替えで変えたものがある）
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
    private static Vector2 DrumCenter => TouchDrumView.Center(new(width / 2, height), Scale, ConfigManager.Game);
    private static float DonRadius => TouchDrumView.FaceRadius(Scale, ConfigManager.Game);
    private static float DrumTop => height - 540 * Scale;   // 演奏のレーンの下から

    // ===== 毎フレーム =====
    public static void Update()
    {
        if (!hooked)
        {
            hooked = true; Started = true;
            Native.TakeHookTouch();
            Native.TakeOwnMouse(1);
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
        UpdateHold(dt);
        SendMouse(dt);
        LogSpeed(dt);
    }

    // 5秒ごとに、速さと、どこに時間がかかっているかをログに残す（1コマの平均。12/25 設定が 22 FPS だったのを調べる用）
    private static float loudest;   // 曲・BGM の通り道に流れた音の、いちばん大きい所（0〜1。0 なら、アプリが音を流していない）
    private static float speedTime; private static int speedFrames; private static float slowest;
    private static void LogSpeed(float dt)
    {
        speedTime += dt; speedFrames++; slowest = Math.Max(slowest, dt);
        if (AudioManager.Mixer != 0)
        {
            int level = ManagedBass.Bass.ChannelGetLevel(AudioManager.Mixer);
            if (level != -1) loudest = Math.Max(loudest, Math.Max(level & 0xffff, (level >> 16) & 0xffff) / 32768f);
        }
        if (speedTime < 5) return;
        string parts = string.Join("・", Enumerable.Range(0, DebugLog.SectionTotal).Where(DebugLog.IsShown).OrderByDescending(i => DebugLog.ShownAvg[i]).Take(6)
            .Select(i => $"{DebugLog.SectionShortName(i)} {DebugLog.ShownAvg[i]:0.0}"));
        Note($"[速さ] {scene}{(Game.IsSettingsOpen ? "＋設定" : "")} {speedFrames / speedTime:0} FPS 最大 {slowest * 1000:0}ms / 作業 {DebugLog.ShownWorkAvg:0.0}ms / {parts} / GPUへ {Native.TakeFlushes() / speedFrames}回 / 確保 {DebugLog.ShownAllocKb:0}KB / 流れた音 {loudest:0.00}・{TakeActivity.Volume()}");
        loudest = 0;
        speedTime = 0; speedFrames = 0; slowest = 0;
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
        Scene? now = SceneManager.Current;
        bool settings = Game.IsSettingsOpen, training = now is TrainingScene;
        playing = now is PlayScene or LocalPlayScene && !settings;
        stopped = now is PlayScene && now.CanOpenSettings;   // 設定を開けるのは、止めているときだけ
        if (stopped != wasStopped) { wasStopped = stopped; Note(stopped ? "[Android] 止まっている" : "[Android] 動いている"); }
        drum = !settings && !wantedText && !stopped && now is not (null or LoadingScene or FeedbackScene or DressingScene);

        float side = Math.Max((width - 1920 * Scale) / 2, width * 0.075f), gap = side * 0.06f, w = side - gap * 2, h = height;
        float right = width - side + gap, y = h * 0.03f;
        pads.Clear();
        bool playingNow = playing && !stopped && !settings;
        float backHold = training && !settings && !((PlayScene)now!).TrainingPanelOpen ? TrainingHold : playingNow && !training ? PlayHold : 0;
        pads.Add((new(gap, y, w, h * (backHold > 0 ? 0.178f : 0.156f)), Pad.Back, "もどる", backHold));
        if (settings) return;
        if (wantedText)
        {
            pads.Add((new(right, h * 0.03f, w, h * 0.28f), Pad.Text, "文字", 0));
            pads.Add((new(right, h * 0.35f, w, h * 0.28f), Pad.Enter, "決定", 0));
            pads.Add((new(right, h * 0.67f, w, h * 0.28f), Pad.Erase, "けす", 0));
            return;
        }
        if (training)
        {
            if (((PlayScene)now!).TrainingPanelOpen) return;   // メニューなどは、直接さわって決める
            Add(Pad.Pause, stopped ? "つづける" : "とめる", 0.222f);
            if (stopped) Add(Pad.Settings, "設定");
            return;
        }
        if (playingNow)
        {
            if (now is PlayScene) Add(Pad.Retry, "やり直し", 0.178f, PlayHold);
            return;
        }
        if (now is DressingScene { TouchApply: bool changed }) { applyReady = changed; Add(Pad.Apply, "適用", 0.222f); return; }
        if (now is null || !now.CanOpenSettings) return;
        Add(Pad.Settings, "設定");
        if (now is not SongSelectScene songs) return;
        if (songs.CanTouchSearch) Add(Pad.Search, "さがす");
        if (songs.TouchFavorite is bool on) { favorite = on; Add(Pad.Favorite, "お気に入り"); }
        if (songs.CanTouchOption) Add(Pad.Option, "オプション");

        void Add(Pad pad, string text, float tall = 0.156f, float hold = 0)
        {
            pads.Add((new(right, y, w, h * tall), pad, text, hold));
            y += h * (tall + 0.0185f);
        }
    }

    // ===== タップとなぞり（太鼓・ボタン以外の所） =====
    //   離したとき、動いていなければタップ。縦に動いたらスクロール、横に動いたらつまんで動かす（スライダー）
    private enum Gesture { None, Waiting, Scroll, Drag }
    private static Gesture gesture;
    private static int finger;
    private static Vector2 start, at;
    private static float wheel, step, speed;   // 今のコマのホイール・1つずつ動く画面用のたまり・指を離したあとの勢い（画面の px/秒）
    private static int click;                   // タップの進み具合（3 押す → 2 離す → 1 マウスを外へ）

    private static void Pointer(Touch t, Vector2 p)
    {
        if (t.Action == 1)
        {
            if (gesture != Gesture.None) return;
            gesture = Gesture.Waiting; finger = t.Id; start = at = p; speed = 0; step = 0;
            return;
        }
        if (gesture == Gesture.None || t.Id != finger) return;
        if (t.Action == 3)
        {
            Vector2 move = p - at, all = p - start;
            if (gesture == Gesture.Waiting && all.Length() > 16 * Scale)
            {
                gesture = MathF.Abs(all.X) > MathF.Abs(all.Y) ? Gesture.Drag : Gesture.Scroll;
                if (gesture == Gesture.Scroll) move = Vector2.Zero;   // 気づくまでの分は動かさない（いきなり飛ばないように）
            }
            at = p;
            if (gesture == Gesture.Scroll) Scroll(move.Y);
            return;
        }
        if (gesture == Gesture.Waiting) { click = 3; speed = 0; }
        gesture = Gesture.None;
    }

    private static float scrolled;   // このコマで指が動いた量
    private static void Scroll(float pixels)
    {
        scrolled += pixels;
        float canvas = pixels / Scale;
        if (Game.IsSettingsOpen || SceneManager.Current is DressingScene) { wheel += canvas / 100; return; }   // 設定は 1 で 100px 動く
        step += canvas;                                    // ほかは、1つずつ動く
        if (MathF.Abs(step) >= 90) { wheel += MathF.Sign(step); step = 0; }
    }

    private static void SendMouse(float dt)
    {
        if (gesture == Gesture.Scroll) { if (dt > 0) speed += (scrolled / dt - speed) * 0.4f; }
        else if (gesture == Gesture.None && MathF.Abs(speed) > 40 * Scale) { Scroll(speed * dt); speed *= MathF.Exp(-dt * 4); }
        else speed = 0;
        scrolled = 0;

        // 横になぞっている間は、触れ始めた所を押してから、指についていく
        Vector2 where = click > 1 ? start : gesture is Gesture.Drag or Gesture.Scroll ? at : new Vector2(-1000, -1000);
        bool down = click == 3 || gesture == Gesture.Drag;
        if (gesture == Gesture.Drag && !dragging) where = start;
        dragging = gesture == Gesture.Drag;
        Native.TakeMouse(where.X, where.Y, down ? 1 : 0, wheel);
        wheel = 0;
        if (click > 0) click--;
    }
    private static bool dragging;

    private static void OnTouch(Touch t)
    {
        if (t.Action == 2) { Press(KeyConfig.BackKey, t.EventNs); return; }
        int nw, nh; Native.TakeWindowSize(&nw, &nh);
        if (nw == 0 || nh == 0) return;
        var p = new Vector2(t.X / nw * width, t.Y / nh * height);
        if (t.Action != 1)
        {
            if (t.Action == 0 && held.Remove(t.Id, out KeyboardKey up)) Release(up);
            if (t.Action == 0 && holding != null && t.Id == holdFinger) holding = null;
            Pointer(t, p);
            return;
        }
        if (Find(p) is not Pad pad) { Pointer(t, p); return; }
        if (pad > Pad.RightKa)
        {
            float hold = pads.Find(x => x.Pad == pad).Hold;
            if (hold > 0)
            {
                if (holding != null) return;
                (holding, holdFinger, holdTime) = (pad, t.Id, 0);
                // 特訓は、キーを押したままにする。さわったら止まり、0.8秒押し続けたら終わる（PC の Esc と同じ）
                if (SceneManager.Current is TrainingScene) { held[t.Id] = KeyConfig.BackKey; Press(KeyConfig.BackKey, t.EventNs, hold: true); }
                return;
            }
            Push(pad, t.EventNs);
            return;
        }
        // 読み込みなどで固まっている間に叩いた分は、あとからまとめて入れない（実機で最大 3.2 秒おくれて入っていた）
        if (Native.TakeNowNs() - t.EventNs > 400_000_000) return;
        light[(int)pad] = 1;
        if (ConfigManager.Game.TouchVibration) TakeActivity.Buzz();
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

    // ボタンの仕事。本体のキーを押したことにする
    private static void Push(Pad pad, long eventNs)
    {
        Note($"[Android] ボタン {pad}");
        SystemAction action;
        switch (pad)
        {
            case Pad.Back: Press(KeyConfig.BackKey, eventNs); return;
            case Pad.Apply: (SceneManager.Current as DressingScene)?.TouchSave(); return;
            case Pad.Text: Ask(); return;
            case Pad.Enter: Press(KeyboardKey.Enter, eventNs); return;
            case Pad.Erase: Press(KeyboardKey.Backspace, eventNs); return;
            case Pad.Settings: action = SystemAction.Settings; break;
            case Pad.Search: action = SystemAction.Search; break;
            case Pad.Favorite: action = SystemAction.Favorite; break;
            case Pad.Option: action = SystemAction.QuickOption; break;
            case Pad.Retry: action = SystemAction.QuickRestart; break;
            case Pad.Pause: action = SystemAction.TrainingPause; break;
            default: return;
        }
        if (ConfigManager.Key.SystemKeys.TryGetValue(action, out KeyboardKey key) && key != KeyboardKey.Null) Press(key, eventNs);
        else Note($"[Android] {action} のキーが空なので使えない");
    }

    // 長押し：決めた時間がたったら動く。途中で離すか、ボタンが無くなったらやめる
    private static void UpdateHold(float dt)
    {
        if (holding is not Pad pad) return;
        int at = pads.FindIndex(x => x.Pad == pad && x.Hold > 0);
        if (at < 0) { holding = null; return; }
        holdTime += dt;
        if (holdTime < pads[at].Hold) return;
        holding = null;
        if (SceneManager.Current is not TrainingScene) Push(pad, 0);   // 特訓は、押したままのキーを本体が見ている
    }

    private static Pad? Find(Vector2 p)
    {
        foreach (var pad in pads) if (Raylib.CheckCollisionPointRec(p, pad.Box)) return pad.Pad;
        if (!drum) return null;
        bool don = Vector2.Distance(p, DrumCenter) <= DonRadius, left = p.X < DrumCenter.X;
        if (p.Y < DrumTop && !(don && playing)) return null;   // 太鼓を大きく・高くしたとき、演奏中はレーンにかかった所も叩ける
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
        if (drum) TouchDrumView.Draw(new(width / 2, height), s, ConfigManager.Game, light);
        foreach (var p in pads)
        {
            Rectangle box = p.Box;
            bool main = p.Pad == Pad.Pause || p.Pad == Pad.Apply && applyReady, icon = p.Pad is not (Pad.Text or Pad.Enter or Pad.Erase);
            float radius = 24 * s;
            SmoothShapes.Rectangle(box, radius, main ? new Color(196, 42, 80, 255) : new Color(35, 38, 45, 255));
            if (holding == p.Pad && p.Hold > 0)   // 押している間、下からたまる
            {
                float up = box.Height * Math.Min(1, holdTime / p.Hold);
                Raylib.BeginScissorMode((int)box.X, (int)(box.Y + box.Height - up), (int)MathF.Ceiling(box.Width), (int)MathF.Ceiling(up));
                SmoothShapes.Rectangle(box, radius, new Color(179, 34, 74, 255));
                Raylib.EndScissorMode();
            }
            float x = box.X + box.Width / 2, size = 31 * s, wide = FontManager.Measure(p.Text, size).X;
            if (wide > box.Width - 12 * s) size *= (box.Width - 12 * s) / wide;
            float small = p.Hold > 0 ? 24 * s : 0, iconSize = icon ? (p.Pad is Pad.Pause or Pad.Apply ? 60 : 48) * s : 0, between = icon ? 10 * s : 0;
            float top = box.Y + (box.Height - iconSize - between - size - (small > 0 ? small + 6 * s : 0)) / 2;
            if (icon) Icon(p.Pad, new(x, top + iconSize / 2), iconSize / 24);
            Centered(p.Text, x, top + iconSize + between, size);
            if (small > 0) Centered("長押し", x, top + iconSize + between + size + 6 * s, small);
        }

        static void Centered(string text, float x, float y, float size) => FontManager.Draw(text, x - FontManager.Measure(text, size).X / 2, y, size, Color.White);
    }

    // ボタンの絵。24×24 の中に描く（u は 1 目盛りの px）
    private static void Icon(Pad pad, Vector2 c, float u)
    {
        Vector2 P(float x, float y) => c + new Vector2(x - 12, y - 12) * u;
        void Line(float x1, float y1, float x2, float y2) => SmoothShapes.Line(P(x1, y1), P(x2, y2), 2 * u, Color.White);
        void Ring(float x, float y, float r, float from = 0, float to = 360) => SmoothShapes.Ring(P(x, y), (r - 1) * u, (r + 1) * u, from, to, 40, Color.White);
        switch (pad)
        {
            case Pad.Back: Line(15, 5, 8, 12); Line(8, 12, 15, 19); break;
            case Pad.Settings: Line(4, 7, 13, 7); Line(19, 7, 20, 7); Ring(16, 7, 3); Line(4, 17, 5, 17); Line(11, 17, 20, 17); Ring(8, 17, 3); break;
            case Pad.Apply: Line(5, 13, 10, 18); Line(10, 18, 19, 7); break;
            case Pad.Search: Ring(11, 11, 6); Line(15.5f, 15.5f, 20, 20); break;
            case Pad.Option: SmoothShapes.Border(new(P(4, 4).X, P(4, 4).Y, 16 * u, 16 * u), 3 * u, 2 * u, Color.White); Line(8, 9, 16, 9); Line(8, 12.5f, 16, 12.5f); Line(8, 16, 13, 16); break;
            case Pad.Retry: Ring(12, 12, 7, -30, 260); Line(18.5f, 3.5f, 18.5f, 8.5f); Line(18.5f, 8.5f, 13.5f, 8.5f); break;
            case Pad.Pause when stopped: SmoothShapes.Triangle(P(7, 4), P(7, 20), P(20, 12), Color.White); break;
            case Pad.Pause: SmoothShapes.Rectangle(new(P(6, 4).X, P(6, 4).Y, 4 * u, 16 * u), u, Color.White); SmoothShapes.Rectangle(new(P(14, 4).X, P(14, 4).Y, 4 * u, 16 * u), u, Color.White); break;
            case Pad.Favorite:
                var gold = new Color(255, 210, 63, 255);
                Vector2 Star(int i) => c + new Vector2(MathF.Sin(i * MathF.PI / 5), -MathF.Cos(i * MathF.PI / 5)) * (i % 2 == 0 ? 10 : 4.4f) * u;
                for (int i = 0; i < 10; i++)
                {
                    if (favorite) SmoothShapes.Triangle(c, Star(i + 1), Star(i), gold);
                    SmoothShapes.Line(Star(i), Star(i + 1), 1.8f * u, favorite ? gold : Color.White);
                }
                break;
        }
    }

    public static string Summary() => $"音 {AudioManager.Status} / {TakeActivity.Volume()} / 曲の遅れの見積もり {AudioManager.MeasuredLatencyMs:0}ms / タッチ {touches}回 受け取りまで 平均 {(touches == 0 ? 0 : delaySum / touches):0.0}ms 最大 {delayMax:0.0}ms / 取りこぼし {Native.TakeDroppedTouches()} / FPS {Raylib.GetFPS()}";
}
