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
//   設定と文字の入力では、下のほうもタップするので太鼓を出さない
//   位置と大きさは、もらったスクショ（2340×1080）を測った：ふちの上が 628、半径 569、面の半径 547
internal static unsafe class TouchDrum
{
    private enum Pad { LeftKa, LeftDon, RightDon, RightKa, Back, Settings, Log, Text, Enter, Erase, Extra0, Extra1 }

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

    // ログのファイル（Android は、Android のログにも）に残す
#if ANDROID
    private const string Os = "Android";
    private static void Note(string text) { Console.WriteLine(text); Android.Util.Log.Info(TakeActivity.Tag, text); }
#else
    private const string Os = "iOS";
    private static void Note(string text) => Console.WriteLine(text);
#endif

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
    private static bool Previewing => Game.IsSettingsOpen && MobileHost.DrumPreview != null && Raylib.GetTime() < MobileHost.DrumPreviewUntil;
    private static GameConfig Set => Previewing ? MobileHost.DrumPreview! : ConfigManager.Game;
    private static float DrumScale => Scale * Set.TouchDrumSize / 100f;   // 太鼓は、設定の大きさで伸び縮みする
    private static Vector2 DrumCenter => new(width / 2, height + 117 * DrumScale);
    private static float DonRadius => Face * DrumScale;
    // カッのいちばん上。演奏中は設定の高さ（はじめは 540 の 20% 増し。12/26 たけらい）、メニューでは曲やボタンを押せるように 540 まで
    private static float DrumTop => height - (playing || Previewing ? Set.TouchKaHeight * 10.8f : Math.Min(540, Set.TouchKaHeight * 10.8f)) * Scale;

    // ===== 毎フレーム =====
    public static void Update()
    {
        if (!hooked)
        {
            hooked = true; Started = true;
            Native.TakeHookTouch();
            Native.TakeOwnMouse(1);
            Note($"[{Os}] {TakeActivity.Device} / 画面 {Raylib.GetScreenWidth()}x{Raylib.GetScreenHeight()} / {TakeActivity.DisplayModes}Hz / {TakeActivity.AudioInfo}");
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
            Note(now ? $"[{Os}] 見えている" : $"[{Os}] 裏に回った");
        }

        if (SceneManager.Current?.GetType().Name is string name && name != scene)
        {
            scene = name;
            Note($"[{Os}] 画面 {scene} / {Summary()}");
        }

        UpdateText();
        Layout();
        Touch touch;
        while (Native.TakeNextTouch(&touch) != 0) OnTouch(touch);
        SendMouse(dt);
        LogSpeed(dt);
    }

    // 5秒ごとに、速さと、どこに時間がかかっているかをログに残す（1コマの平均。12/25 設定が 22 FPS だったのを調べる用）
    private static float loudest;   // 曲・BGM の通り道に流れた音の、いちばん大きい所（0〜1。0 なら、アプリが音を流していない）
    private static float speedTime; private static int speedFrames; private static float slowest;
    private static void LogSpeed(float dt)
    {
        speedTime += dt; speedFrames++; slowest = Math.Max(slowest, dt);
        if (AudioManager.Mixer != 0 && AudioManager.CurrentType != AudioOutputType.TakeAudioEngine)   // TakeAudio のミキサーは、測ると音を抜き取ってしまう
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
        Note($"[{Os}] 文字入力の窓");
        TakeActivity.AskText(text => { if (text != null) typed.Enqueue(text); asking = false; });
    }

    private static void Layout()
    {
        width = Raylib.GetScreenWidth(); height = Raylib.GetScreenHeight();
        playing = SceneManager.Current is PlayScene or LocalPlayScene && !Game.IsSettingsOpen;
        drum = !Game.IsSettingsOpen && !wantedText && SceneManager.Current is not (null or LoadingScene or FeedbackScene or PlayScene { TouchPanelOpen: true });
        float side = Math.Max((width - 1920 * Scale) / 2, width * 0.075f), gap = side * 0.06f, w = side - gap * 2, h = height;
        float top = h * 0.03f, tall = h * 0.13f, band = (height - 1080 * Scale) / 2, edge = Edge();
        if (edge > 0) top = h * 0.095f;   // iPhone は画面の角が丸いので、欠けない所まで下げる
        else if (band >= h * 0.06f)       // iPad は上の黒い帯の中に収めて、ゲームの絵にかぶせない
        {
            w = Math.Max(w, width * 0.1f); side = w + gap * 2;
            top = band * 0.08f; tall = Math.Min(tall, band * 0.84f);
        }
        pads.Clear();
        pads.Add((new(gap, top, w, tall), Pad.Back, "もどる"));
        if (!playing && wantedText)
        {
            // iPhone は右にカメラの黒い所（Dynamic Island）が来ることがあるので、その内側に置く
            float x = width - side + gap;
            if (edge > 0) { w = Math.Max(w * 0.8f, width * 0.07f); x = width - edge - w; }
            pads.Add((new(x, h * 0.03f, w, h * 0.28f), Pad.Text, "文字"));
            pads.Add((new(x, h * 0.35f, w, h * 0.28f), Pad.Enter, "決定"));
            pads.Add((new(x, h * 0.67f, w, h * 0.28f), Pad.Erase, "けす"));
        }
        else if (Game.IsSettingsOpen) pads.Add((new(width - side + gap, top, w, tall), Pad.Log, "ログ"));
        else if (SceneManager.Current is { } now)
        {
            if (now.CanOpenSettings) pads.Add((new(width - side + gap, top, w, tall), Pad.Settings, "設定"));
            // 検索・お気に入り・やり直しなど、今の画面で使えるキー（右、左の順）。iPad は上の黒い帯に横に並べる
            extras = now.TouchKeys;
            bool beside = edge <= 0 && band >= h * 0.06f;
            float small = edge > 0 ? h * 0.11f : tall;   // iPhone は、横のまん中にカメラの黒い所があるので、その手前まで
            for (int i = 0; i < Math.Min(2, extras.Length); i++)
            {
                Rectangle box = beside ? new(width - side + gap - (i + 1) * (w + gap * 2), top, w, tall)
                    : new(i == 0 ? width - side + gap : gap, top + tall + h * 0.012f, w, small);
                pads.Add((box, Pad.Extra0 + i, extras[i].Text));
            }
        }
        BakeDrum();
    }

    private static (string Text, KeyboardKey Key)[] extras = [];

    // 画面の左右の、角の丸みやカメラで欠ける幅（iPhone だけ。iPad・Android は 0＝今までの位置）
    private static float Edge()
    {
#if ANDROID
        return 0;
#else
        return Native.TakeSafeSide();
#endif
    }

    // 太鼓の絵は、大きさが変わったときに1枚に描いておく（毎回描くと、丸・ふち・びょうで GPU へ23回送っていた。12/26）
    private static RenderTexture2D baked;
    private static (float Width, float Height, int Size) bakedFor;
    private static Rectangle BakedAt => new(MathF.Floor(DrumCenter.X - baked.Texture.Width / 2f), height - baked.Texture.Height, baked.Texture.Width, baked.Texture.Height);

    private static void BakeDrum()
    {
        if (!drum && !Previewing || bakedFor == (width, height, Set.TouchDrumSize) || width <= 0) return;
        bakedFor = (width, height, Set.TouchDrumSize);
        if (baked.Id != 0) Raylib.UnloadRenderTexture(baked);
        float s = DrumScale, face = DonRadius, rim = Rim * s;
        baked = Screen.LoadTarget((int)MathF.Ceiling(rim * 2) + 4, (int)MathF.Ceiling(height - DrumCenter.Y + rim) + 3);
        Vector2 c = DrumCenter - new Vector2(BakedAt.X, BakedAt.Y);
        Raylib.BeginTextureMode(baked);
        Raylib.ClearBackground(Color.Blank);
        // 透明な所へ描くので、色は濃さを掛けた形でためて、出すときもその形で重ねる
        Rlgl.SetBlendFactorsSeparate(Rlgl.SRC_ALPHA, Rlgl.ONE_MINUS_SRC_ALPHA, Rlgl.ONE, Rlgl.ONE_MINUS_SRC_ALPHA, Rlgl.FUNC_ADD, Rlgl.FUNC_ADD);
        Raylib.BeginBlendMode(BlendMode.CustomSeparate);
        SmoothShapes.Circle(c, face, new Color(255, 240, 214, 105));
        SmoothShapes.Ring(c, face, rim, new Color(40, 26, 20, 150));
        for (int i = -9; i <= 9; i++)   // ふちのびょう
        {
            float angle = i * 6.4f * MathF.PI / 180;
            SmoothShapes.Circle(c + new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * (face + rim) / 2, 7 * s, new Color(255, 226, 160, 150));
        }
        Raylib.DrawRectangleRec(new Rectangle(c.X - 1.5f * s, c.Y - face, 3 * s, face), new Color(60, 40, 30, 60));
        Raylib.EndBlendMode();
        Raylib.EndTextureMode();
    }

    // ===== タップとなぞり（太鼓・ボタン以外の所） =====
    //   離したとき、動いていなければタップ。縦に動いたらスクロール、横に動いたらつまんで動かす（スライダー）
    private enum Gesture { None, Waiting, Scroll, Drag }
    private static Gesture gesture;
    private static int finger;
    private static Vector2 start, at, tapped;   // tapped：タップした所（すぐ次の指が触れても、押す場所が変わらないように）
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
        if (gesture == Gesture.Waiting) { click = 3; tapped = start; speed = 0; }
        gesture = Gesture.None;
    }

    private static float scrolled;   // このコマで指が動いた量
    private static void Scroll(float pixels)
    {
        scrolled += pixels;
        float canvas = pixels / Scale;
        if (Game.IsSettingsOpen && !TakeTaikoSimulator.UI.Gui.IsPopupOpen) { wheel += canvas / TakeTaikoSimulator.Overlays.SettingsOverlay.TouchZoom / 100; return; }   // 設定は 1 で 100px 動く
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
        Vector2 where = click > 1 ? tapped : gesture is Gesture.Drag or Gesture.Scroll ? at : new Vector2(-1000, -1000);
        bool drag = gesture == Gesture.Drag && click <= 1, down = click == 3 || drag;   // タップを押し終わってから、なぞる
        if (drag && !dragging) where = start;
        dragging = drag;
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
            Pointer(t, p);
            return;
        }
        if (Find(p) is not Pad pad) { Pointer(t, p); return; }
        switch (pad)
        {
            case Pad.Back:   // 押している間は押したまま（特訓は長押しで終わる）
                if (held.Remove(t.Id, out KeyboardKey last)) Release(last);
                held[t.Id] = KeyConfig.BackKey;
                Press(KeyConfig.BackKey, t.EventNs, hold: true);
                return;
            case Pad.Settings: if (ConfigManager.Key.SystemKeys.TryGetValue(SystemAction.Settings, out KeyboardKey open)) Press(open, t.EventNs); return;
            case Pad.Extra0 or Pad.Extra1: Press(extras[pad - Pad.Extra0].Key, t.EventNs); return;
            case Pad.Text: Ask(); return;
            case Pad.Enter: Press(KeyboardKey.Enter, t.EventNs); return;
            case Pad.Erase: Press(KeyboardKey.Backspace, t.EventNs); return;
            case Pad.Log: Note(TakeActivity.ShareLog() ? $"[{Os}] ログを保存した" : $"[{Os}] ログを保存できなかった"); return;
        }
        // 読み込みなどで固まっている間に叩いた分は、あとからまとめて入れない（実機で最大 3.2 秒おくれて入っていた）
        if (Native.TakeNowNs() - t.EventNs > 400_000_000) return;
        light[(int)pad] = 1;
        if (ConfigManager.Key.DrumKeys.GetValueOrDefault((DrumPart)(int)PartOf(pad)) is not { Count: > 0 } keys) return;
        if (held.Remove(t.Id, out KeyboardKey old)) Release(old);
        held[t.Id] = keys[0];
        Press(keys[0], t.EventNs, hold: true);
        double ms = (Native.TakeNowNs() - t.EventNs) / 1e6;
        touches++; delaySum += ms; delayMax = Math.Max(delayMax, ms);
        if (touches <= 5) Note($"[{Os}] 叩いた {pad} 受け取りまで {ms:0.0}ms");
    }

    private static DrumPart PartOf(Pad pad) => pad switch
    {
        Pad.LeftKa => DrumPart.LeftKa, Pad.LeftDon => DrumPart.LeftDon, Pad.RightDon => DrumPart.RightDon, _ => DrumPart.RightKa,
    };

    private static Pad? Find(Vector2 p)
    {
        foreach (var pad in pads) if (Raylib.CheckCollisionPointRec(p, pad.Box)) return pad.Pad;
        if (!drum) return null;
        bool don = Vector2.Distance(p, DrumCenter) <= DonRadius, left = p.X < DrumCenter.X;
        if (!don && p.Y < DrumTop) return null;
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
        bool preview = Previewing;
        if (preview)   // 設定で動かしている間は、カッになる範囲も見せる
            Raylib.DrawRectangleRec(new Rectangle(0, DrumTop, width, height - DrumTop), Raylib.ColorAlpha(blue, 0.25f));
        if (drum || preview)
        {
            // 後ろの絵（踊り子など）が見えるように、うすく出す
            Vector2 c = DrumCenter; float face = DonRadius, rim = Rim * DrumScale;
            // メニューでは、下の文字や絵が読めるように、もっとうすくする
            byte strength = (byte)((playing || preview ? 255 : 150) * Set.TouchDrumOpacity / 100);
            Raylib.BeginBlendMode(BlendMode.AlphaPremultiply);
            Raylib.DrawTexturePro(baked.Texture, new Rectangle(0, 0, baked.Texture.Width, -baked.Texture.Height), BakedAt, Vector2.Zero, 0, new Color(strength, strength, strength, strength));
            Raylib.EndBlendMode();
            Half(c, 0, face, true, red, light[1]); Half(c, 0, face, false, red, light[2]);
            Half(c, face, rim + 46 * s, true, blue, light[0]); Half(c, face, rim + 46 * s, false, blue, light[3]);
        }
        foreach (var p in pads)
        {
            SmoothShapes.Rectangle(p.Box, 18 * s, new Color(70, 70, 84, 120));
            float size = Math.Min(Math.Min(42 * s, p.Box.Width * 0.28f), p.Box.Height * 0.5f);
            Vector2 t = FontManager.Measure(p.Text, size);
            if (t.X > p.Box.Width * 0.9f) { size *= p.Box.Width * 0.9f / t.X; t = FontManager.Measure(p.Text, size); }   // 長い字は縮める
            FontManager.Draw(p.Text, p.Box.X + (p.Box.Width - t.X) / 2, p.Box.Y + (p.Box.Height - t.Y) / 2, size, Color.White);
        }
    }

    private static void Half(Vector2 c, float inner, float outer, bool left, Color color, float alpha)
    {
        if (alpha > 0) SmoothShapes.Ring(c, inner, outer, left ? 90 : -90, left ? 270 : 90, 64, Raylib.ColorAlpha(color, alpha * 0.6f));
    }

    public static string Summary() => $"音 {AudioManager.Status} / {TakeActivity.Volume()} / 曲の遅れの見積もり {AudioManager.MeasuredLatencyMs:0}ms / タッチ {touches}回 受け取りまで 平均 {(touches == 0 ? 0 : delaySum / touches):0.0}ms 最大 {delayMax:0.0}ms / 取りこぼし {Native.TakeDroppedTouches()} / FPS {Raylib.GetFPS()}";
}
