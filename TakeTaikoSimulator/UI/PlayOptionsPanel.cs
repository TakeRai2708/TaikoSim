using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Input;
using TakeTaikoSimulator.Scenes;

namespace TakeTaikoSimulator.UI
{
    // 演奏オプションの板(難易度選択の「オプション」・F2 で開く)
    //
    // 見た目：A-Style の 02.SongSelect/Option/ の画像で描く(無ければプログラムで同じ形を描く)
    //   TaikøNauts の動画(10/18 の 2026-10-18_00-27-01.mp4 の 50〜58秒)を 1/60秒ずつ測った：
    //   ・板(Background.png 432×614)は原寸で (0, 465)。8項目ぶんの大きさ。TakeTaikoSimulator の項目の数に合わせて、1項目 61px ずつ縦に伸ばす・縮める(下の端はそのまま)
    //   ・左上に 1P の印(PlayerSide.png の左の 64×64 を 54px で (36, 28))、その右に「演奏オプション」(白い字に黒い縁)
    //   ・項目の帯(Option_Base.png 364×52)は板の (32, 94) から 61px ずつ。ふだんは白を半分だけ重ねる(うすい黄緑に見える)、選んでいる帯はこい黄色 (254,255,0)
    //   ・項目の名前は白い字に黒い縁(帯の左から 11px)。値は白い箱(Option_Value_Base.png 180×40 を帯の (178, 6))に、黒っぽい字に白い縁
    //   ・選んでいる帯は値の箱を出さずに、◀ 値 ▶(矢印は帯の (186, 10) と (326, 10))
    //   ・ON/OFF は「する」「しない」
    //
    // 操作(OpenTaiko の CActPlayOption と同じ)：
    //   カッ・←→ … 選んでいる項目の値を変える
    //   ドン・Enter … 次の項目へ。最後の項目でドンを押すと閉じる(開ききるまではドンを受け付けない)
    //   ↑↓ … 項目を選ぶ(上と下はつながっている)
    //   数字キー … 数字の項目に直接入力(Enter で決定)
    //   Esc・F2 … 閉じる(SongSelectScene から呼ぶ)
    //   マウス … 板の中をクリックすると、クリック用の横長の板に変わる（PlayOptionsPanel.Wide.cs）。ホイールで次のページ、板の外をクリックで閉じる
    //
    // 動き(TaikøNauts の動画を測った。OpenTaiko の式とは少しちがった)：
    //   開く：画面の下から 1秒に 3000px で上がってきて、60px 行きすぎたところ(0.22秒くらい)から 0.07秒で戻る
    //   閉じる：0.04秒で 54px 上がって、0.04秒で戻り、そこから 1秒に 3100px で下へ落ちていく
    public sealed partial class PlayOptionsPanel
    {
        // ===== 置き場所(1920×1080) =====
        private const string Folder = "Image/02.SongSelect/Option/";
        private const float PanelX = 0f, PanelWidth = 432f;
        private const float BaseTop = 465f, BaseHeight = 614f, BaseRows = 8f;   // TaikøNauts の板(8項目)
        private const float RowX = 32f, RowTop = 93f, RowStep = 61f, RowWidth = 364f, RowHeight = 52f; // 板の左上から
        private static readonly Rectangle ValueBox = new Rectangle(178, 7, 180, 40);   // 項目の帯の左上から
        private static readonly Rectangle LeftArrow = new Rectangle(184, 10, 28, 32);
        private static readonly Rectangle RightArrow = new Rectangle(324, 10, 28, 32);
        private static readonly Rectangle SideMark = new Rectangle(32, 22, 64, 64);     // 板の左上から（12/25 の TaikøNauts のスクショに合わせて、絵の大きさのまま。前は 54）
        private const float TitleX = 106f, TitleCenterY = 54f, TitleSize = 29.7f;   // 字の大きさも 12/25 のスクショと並べて合わせた（前は 32・26）
        private const float LabelSize = 24.4f, ValueSize = 24.4f;

        // 項目の数に合わせて、板を縦に伸ばす(下の端はそのまま、上へ伸ばす)
        //   11/12 たけらい「オプション画面は8まで表示だからそれ以上あったら次に行くように」
        //   → 8項目までは今までどおり。9項目から先は次のページ（板は8項目ぶんの大きさのまま。右上に「1/2」）
        private const int PageRows = 8;
        private int VisibleRows => Math.Min(items.Length, PageRows);
        private int PageCount => (items.Length + PageRows - 1) / PageRows;
        private int Page => cursor / PageRows;
        private float PanelHeight => wide ? WideHeight : BaseHeight + (VisibleRows - BaseRows) * RowStep;
        private float PanelTop => wide ? WideTop : BaseTop - (VisibleRows - BaseRows) * RowStep;

        private static readonly Color Ink = Color.Black;
        private static readonly Color ValueInk = new Color(16, 16, 16, 255);   // 入力中のカーソル
        private static readonly Color DisabledInk = new Color(128, 128, 128, 255);   // 選べない項目の字
        private static readonly Color DisabledRowTint = new Color(128, 128, 128, 191);   // 選べない項目の帯
        private static readonly Color SelectedRowTint = new Color(254, 255, 0, 255);  // 選んでいる項目の帯(こい黄色)
        private static readonly Color RowTint = new Color(255, 255, 255, 128);        // ふだんの帯(白を半分)
        private static readonly Color ErrorColor = new Color(255, 70, 60, 255);

        // ===== 開く・閉じる動き(秒・px) =====
        private const float RiseSpeed = 3000f, Overshoot = 60f, SettleSeconds = 0.07f;
        private const float CloseUp = 54f, CloseUpSeconds = 0.04f, FallSpeed = 3100f;
        private float openTime = -1f, closeTime = -1f;   // -1 なら動いていない

        public bool IsOpen { get; private set; }
        private bool Closing => closeTime >= 0f;
        private float RiseSeconds => (Screen.Height - PanelTop + Overshoot) / RiseSpeed;     // 画面の下から、行きすぎるところまで
        private bool Opened => openTime >= RiseSeconds + SettleSeconds;                      // 開ききった(ドンを受け付ける)
        private bool CloseDone => closeTime >= CloseUpSeconds * 2f + (Screen.Height - PanelTop) / FallSpeed;

        // 入力した数字がだめなときの説明(選曲画面の一番下のヒントに出す)。だめでなければ null
        public string? ErrorMessage => editRow >= 0 && editInvalid ? ErrorText(items[editRow]) : null;

        // 数字を入力中か(入力中は、ドン・カッ・Enter を入力の方に使う)
        public bool IsTyping => editRow >= 0;

        // ===== 項目 =====
        //   Choice：決まった選択肢から選ぶ（GetInt / SetInt が何番目か）。Disabled：まだ作っていない項目（灰色で、選べない）
        private enum Kind { Toggle, HiSpeed, AutoRoll, Percent, HitSound, Choice, Disabled }
        private sealed class Item
        {
            public string Label = "";
            public Kind Kind;
            public Func<bool> GetBool = () => false;
            public Action<bool> SetBool = _ => { };
            public Func<int> GetInt = () => 0;
            public Action<int> SetInt = _ => { };
            public string[] Choices = Array.Empty<string>();
            public bool Wrap = true;   // Choice で、端まで行ったら反対の端に回るか
        }

        private static GameConfig? reading;   // 初めの値の文字を調べている間だけ使う
        private static GameConfig Cfg => reading ?? LocalSession.OptionsContext ?? ConfigManager.Game;

        // 変えた値を保存する
        //   1人プレイ：いつもの設定に保存（今遊んでいる人のデータにも書かれる）
        //   2人プレイ：その人のデータの設定にだけ保存（11/12 たけらい「プレイヤーデータごとに設定」）
        private static void SaveOptions()
        {
            if (LocalSession.OptionsContext is not GameConfig own) { ConfigManager.SaveAll(); return; }
            int side = LocalSession.MenuPlayer;
            PlayerSettings.Save(LocalSession.Profiles[side], own);
        }

        // 11/12 たけらい：並びは TaikøNauts の板に合わせた（1ページ目 8個、2ページ目 4個）
        //   ・演奏スキップ：素材がまだ無いので、行だけ出して灰色（選べない）
        //   ・音符位置調整：オフセットのことなので出さない（設定画面にある）
        //   ・オート連打・毎回同じ出方：TaikøNauts には無い、TakeTaikoSimulator の項目。2ページ目の後ろに置く
        private static readonly string[] PlaySpeedTexts =
            GameConfig.PlaySpeeds.Select(s => s.ToString("0.0", CultureInfo.InvariantCulture)).ToArray();
        private readonly Item[] items =
        {
            // ----- 1ページ目 -----
            new Item { Label = "はやさ", Kind = Kind.HiSpeed },  // TJA の SCROLL に掛ける倍率(本家の「はやさ」)
            new Item { Label = "ドロン", Kind = Kind.Toggle,     // 音符の絵を消す（下の文字だけ流れる）
                GetBool = () => Cfg.Doron, SetBool = v => Cfg.Doron = v },
            new Item { Label = "あべこべ", Kind = Kind.Toggle,   // ドン⇔カッ を全部入れかえる
                GetBool = () => Cfg.Abekobe, SetBool = v => Cfg.Abekobe = v },
            new Item { Label = "ランダム", Kind = Kind.Choice, Choices = new[] { "しない", "きまぐれ", "でたらめ" },
                GetInt = () => (int)Cfg.Random, SetInt = v => Cfg.Random = (NoteRandom)v },
            new Item { Label = "演奏スキップ", Kind = Kind.Disabled },
            new Item { Label = "ボイス", Kind = Kind.Toggle,     // 演奏中のコンボの声
                GetBool = () => Cfg.ComboVoice, SetBool = v => Cfg.ComboVoice = v },
            new Item { Label = "音色", Kind = Kind.HitSound },  // ドン・カッの音(Audio/HitSounds.cs。本家の「音色」)
            new Item { Label = "オートプレイ", Kind = Kind.Toggle,
                GetBool = () => Cfg.AutoPlay, SetBool = v => Cfg.AutoPlay = v },
            // ----- 2ページ目 -----
            new Item { Label = "演奏速度", Kind = Kind.Choice, Choices = PlaySpeedTexts, Wrap = false,   // 曲そのものの速さ
                GetInt = () => Math.Max(0, Array.FindIndex(GameConfig.PlaySpeeds, s => Math.Abs(s - Cfg.PlaySpeed) < 0.001f)),
                SetInt = v => Cfg.PlaySpeed = GameConfig.PlaySpeeds[v] },
            new Item { Label = "演奏情報表示", Kind = Kind.Toggle,   // 良・可・不可・連打数の板（前の名前は「判定の板」）
                GetBool = () => Cfg.ShowScoreboard, SetBool = v => Cfg.ShowScoreboard = v },
            new Item { Label = "オート連打", Kind = Kind.AutoRoll,
                GetInt = () => Cfg.AutoRollPerSecond, SetInt = v => Cfg.AutoRollPerSecond = v },
            new Item { Label = "毎回同じ配置", Kind = Kind.Toggle,
                GetBool = () => Cfg.AutoFixedPattern, SetBool = v => Cfg.AutoFixedPattern = v },
        };

        private static bool NoTyping(Kind kind) => kind is Kind.Toggle or Kind.HitSound or Kind.Choice or Kind.Disabled;

        // 選べる項目まで、dir の向きに進む（灰色の項目は飛ばす。上と下はつながっている）
        private int NextRow(int from, int dir)
        {
            int place = PlaceOf(from);
            for (int i = 0; i < items.Length; i++)
            {
                place = (place + dir + items.Length) % items.Length;
                int row = wide ? WideOrder[place] : place;
                if (items[row].Kind != Kind.Disabled) return row;
            }
            return from;
        }

        // 板の中で何番目か（クリック用の板は、並びがちがう）
        private int PlaceOf(int row) => wide ? Array.IndexOf(WideOrder, row) : row;

        // カッで変えるときの段階
        //   HS倍率は OpenTaiko と同じ(0.5, 1.0〜2.0 は 0.1 ずつ, 2.5〜4.0 は 0.5 ずつ)
        //   オート連打と精度は OpenTaiko に無いので、TakeTaikoSimulator で決めた
        internal static readonly float[] HiSpeedSteps =
            { 0.5f, 1.0f, 1.1f, 1.2f, 1.3f, 1.4f, 1.5f, 1.6f, 1.7f, 1.8f, 1.9f, 2.0f, 2.5f, 3.0f, 3.5f, 4.0f };
        private static readonly int[] AutoRollSteps = { 0, 5, 8, 10, 12, 15, 18, 20, 25, 30, 40, 50, 60, 80, 100 };
        private const int PercentStep = 5;

        private int cursor;            // 選んでいる項目
        private const float AutoNoticeX = 490f, AutoNoticeY = 830f;   // お知らせの帯の絵の左上（前は 板の右どなり, 950）
        private string noticeText = InfoBar.AutoOnText;
        private float autoNoticeAge = -1f;   // 「オートプレイ中は記録されません」を出してからの秒（-1 なら出していない）
        private const float AutoNoticeSeconds = 4f;
        private int editRow = -1;      // 数字を入力中の項目(-1 ならしていない)
        private readonly TextInputBuffer editInput = new();
        private bool editSelectAll, editInvalid;
        private float caretTimer;

        private enum OptionAction { None, Select, Decrease, Increase, Up, Down, PreviousPage, NextPage }
        private readonly record struct OptionPress(KeyboardKey Key, OptionAction Action, DrumPart? Drum = null,
            long CollectedAt = 0, WindowsKeyEvent? Native = null);

        private readonly DrumInputScheduler inputScheduler = new();
        private readonly WindowsKeyCapture windowsInput = new();
        private bool keyboardUsed;
        private int soundGeneration = -1, soundSkin = -1;
        private string? soundKey;
        private SoundEffect? optionDon, optionKa;

        // ===== 開く・閉じる =====

        public void Open()
        {
            if (IsOpen && !Closing) return;
            IsOpen = true;
            // マウスで「オプション」を押して開いた（どの画面も、押したコマのうちに Open を呼ぶ）
            //   スマホは、いつもこっち（さわって選ぶ。12/30）
            wide = Phone || AppWindow.IsMouseButtonPressed(MouseButton.Left);
            wideKeys = false;
            undoReset = null;
            openTime = 0f;
            closeTime = -1f;
            cursor = 0;
            editRow = -1;
            caretTimer = 0f;
            autoNoticeAge = -1f;
            inputScheduler.Reset();
            windowsInput.Reset();
            windowsInput.CaptureEnabled = windowsInput.Start();
            EnsureOptionSounds();
            MenuSounds.Option();
        }

        // 閉じる動きを始める(入力中の数字は決定する。だめな数字なら元に戻す)
        public void Close()
        {
            if (!IsOpen || Closing) return;
            FinishEdit();
            inputScheduler.Reset();
            windowsInput.Dispose();
            closeTime = 0f;
        }

        // すぐ閉じる(画面を出るとき・難易度の板を閉じるとき)
        public void CloseNow()
        {
            if (!IsOpen) return;
            Close();
            ReleaseOptionSounds();
            IsOpen = false;
            openTime = closeTime = -1f;
        }

        // ===== 毎フレーム(キーの入力) =====

        public void Update(float dt)
        {
            if (!IsOpen) return;
            keyboardUsed = false;
            float step = Math.Min(dt, 1f / 30f);
            caretTimer += dt;
            if (autoNoticeAge >= 0f) autoNoticeAge += dt;

            if (Closing)
            {
                closeTime += step;
                if (CloseDone) CloseNow();
                return;
            }

            openTime += step;
            if (!Opened || Game.IsSettingsOpen)
            {
                while (KeyPresses.Next() != 0) { }
                DiscardTypedChars();
                windowsInput.Reset();
                return;
            }

            UpdateKeyboard();
        }

        private void UpdateKeyboard()
        {
            long frameClock = Stopwatch.GetTimestamp();
            double nowMs = Stopwatch.GetElapsedTime(0, frameClock).TotalMilliseconds;
            windowsInput.Drain(null, 0, nowMs);
            OptionPress press = ReadPress(KeyPresses.Next, LocalSession.MenuPlayer);

            if (editRow >= 0)
            {
                windowsInput.Reset();
                UpdateEdit();
                return;
            }

            if (press.Action == OptionAction.None)
            {
                int c;
                while ((c = AppWindow.GetCharPressed()) > 0)
                {
                    if (!NoTyping(items[cursor].Kind)
                        && (char.IsAsciiDigit((char)c) || (c == '.' && items[cursor].Kind == Kind.HiSpeed)))
                    {
                        BeginEdit(cursor, selectAll: false);
                        editInput.Reset(((char)c).ToString());
                    }
                }
                if (editRow >= 0) return;
            }
            else
            {
                DiscardTypedChars();
            }

            if (press.Drum is DrumPart part)
            {
                long pressedAt = press.Native?.CapturedAt ?? press.CollectedAt;
                double elapsed = Stopwatch.GetElapsedTime(pressedAt, frameClock).TotalMilliseconds;
                inputScheduler.Enqueue(new DrumInputEvent(part, press.Key, nowMs - Math.Max(0, elapsed),
                    press.CollectedAt, press.Native), InputTimingMode.HighPrecision, DrumInputScheduler.LimitTo60PerSecond);
            }

            inputScheduler.ProcessReady(nowMs, ApplyDrumHit, maxHits: 1);
            if (keyboardUsed || inputScheduler.PendingCount > 0) return;

            if (press.Drum == null && press.Action != OptionAction.None)
            {
                ApplyAction(press.Action);
                return;
            }
            if (press.Action != OptionAction.None) return;

            if (AppWindow.IsKeyPressedRepeat(KeyboardKey.Left)) ApplyAction(OptionAction.Decrease);
            else if (AppWindow.IsKeyPressedRepeat(KeyboardKey.Right)) ApplyAction(OptionAction.Increase);
            else if (AppWindow.IsKeyPressedRepeat(KeyboardKey.Up)) ApplyAction(OptionAction.Up);
            else if (AppWindow.IsKeyPressedRepeat(KeyboardKey.Down)) ApplyAction(OptionAction.Down);
            else if (AppWindow.IsKeyPressedRepeat(KeyboardKey.PageUp)) ApplyAction(OptionAction.PreviousPage);
            else if (AppWindow.IsKeyPressedRepeat(KeyboardKey.PageDown)) ApplyAction(OptionAction.NextPage);
        }

        // 同じ入力ポーリングでドンとカッが来たら、先に届いた有効な1打だけ使う。
        private OptionPress ReadPress(Func<int> nextKey, int player)
        {
            OptionPress first = default;
            int key;
            while ((key = nextKey()) != 0)
            {
                KeyboardKey pressed = (KeyboardKey)key;
                long collected = Stopwatch.GetTimestamp();
                WindowsKeyEvent? native = windowsInput.Match(pressed, collected);
                if (first.Action != OptionAction.None) continue;
                if (InputManager.TryGetDrumPart(pressed, player, out DrumPart part))
                    first = new OptionPress(pressed, DrumAction(part), part, collected, native);
                else
                    first = new OptionPress(pressed, pressed switch
                    {
                        KeyboardKey.Enter or KeyboardKey.KpEnter => OptionAction.Select,
                        KeyboardKey.Left => OptionAction.Decrease,
                        KeyboardKey.Right => OptionAction.Increase,
                        KeyboardKey.Up => OptionAction.Up,
                        KeyboardKey.Down => OptionAction.Down,
                        KeyboardKey.PageUp => OptionAction.PreviousPage,
                        KeyboardKey.PageDown => OptionAction.NextPage,
                        _ => OptionAction.None,
                    });
            }
            return first;
        }

        private static OptionAction DrumAction(DrumPart part) =>
            KeyConfig.IsDon(part) ? OptionAction.Select :
            part == DrumPart.LeftKa ? OptionAction.Decrease : OptionAction.Increase;

        private void ApplyDrumHit(ScheduledDrumHit hit) => ApplyAction(DrumAction(hit.Input.Part));

        private void ApplyAction(OptionAction action)
        {
            keyboardUsed = true;
            wideKeys = true;
            switch (action)
            {
                case OptionAction.Select:
                    PlayOptionSound(don: true);
                    // 次の項目。もう後ろに無ければ閉じる。
                    int next = NextRow(cursor, +1);
                    if (PlaceOf(next) > PlaceOf(cursor)) cursor = next;
                    else Close();
                    break;
                case OptionAction.Decrease:
                case OptionAction.Increase:
                    Change(cursor, action == OptionAction.Decrease ? -1 : +1);
                    break;
                case OptionAction.Up:
                case OptionAction.Down:
                    cursor = NextRow(cursor, action == OptionAction.Up ? -1 : +1);
                    PlayOptionSound(don: false);
                    break;
                case OptionAction.PreviousPage:
                case OptionAction.NextPage:
                    if (wide || PageCount <= 1) break;
                    int page = (Page + (action == OptionAction.NextPage ? 1 : PageCount - 1)) % PageCount;
                    cursor = NextRow((page * PageRows + items.Length - 1) % items.Length, +1);
                    PlayOptionSound(don: false);
                    break;
            }
        }

        private void EnsureOptionSounds()
        {
            string key = Cfg.HitSound;
            if (soundGeneration == AudioManager.Generation && soundSkin == SkinManager.Generation && soundKey == key) return;
            ReleaseOptionSounds();
            (optionDon, optionKa) = HitSounds.LoadPair(key);
            soundGeneration = AudioManager.Generation;
            soundSkin = SkinManager.Generation;
            soundKey = key;
        }

        private void ReleaseOptionSounds()
        {
            // 出力を作り直した時は、古いハンドルを別の音が使っていることがある。
            if (soundGeneration == AudioManager.Generation)
            {
                optionDon?.Dispose();
                optionKa?.Dispose();
            }
            optionDon = optionKa = null;
            soundGeneration = -1;
        }

        private void PlayOptionSound(bool don)
        {
            EnsureOptionSounds();
            optionDon?.Stop();
            optionKa?.Stop();
            SoundConfig sound = ConfigManager.Sound;
            (don ? optionDon : optionKa)?.Play((float)sound.GetFinalVolume(sound.SeVolume));
        }

        // 値を1段変える(dir：-1 で左、+1 で右)
        private void Change(int row, int dir)
        {
            Item item = items[row];
            bool autoBefore = Cfg.AutoPlay, slowBefore = Cfg.PlaySpeed < 0.999f;
            switch (item.Kind)
            {
                case Kind.Disabled:
                    return;
                case Kind.Toggle:
                    item.SetBool(!item.GetBool());
                    break;
                case Kind.Choice:
                {
                    int count = item.Choices.Length, now = item.GetInt();
                    int next = item.Wrap ? ((now + dir) % count + count) % count : Math.Clamp(now + dir, 0, count - 1);
                    if (next == now) return;
                    item.SetInt(next);
                    break;
                }
                case Kind.HitSound:
                {
                    var list = HitSounds.List;
                    int next = (HitSounds.FindIndex(Cfg.HitSound) + dir + list.Count) % list.Count;
                    Cfg.HitSound = list[next].Key;
                    break;
                }
                case Kind.HiSpeed:
                {
                    float now = Cfg.HiSpeed > 0f ? Cfg.HiSpeed : 1f; // 0 は「譜面どおり」＝1.0倍
                    float next = dir > 0
                        ? HiSpeedSteps.FirstOrDefault(s => s > now + 0.0001f, HiSpeedSteps[^1])
                        : HiSpeedSteps.LastOrDefault(s => s < now - 0.0001f, HiSpeedSteps[0]);
                    Cfg.HiSpeed = next;
                    break;
                }
                case Kind.AutoRoll:
                {
                    int now = item.GetInt();
                    int next = dir > 0
                        ? AutoRollSteps.FirstOrDefault(s => s > now, AutoRollSteps[^1])
                        : AutoRollSteps.LastOrDefault(s => s < now, AutoRollSteps[0]);
                    item.SetInt(Math.Clamp(next, GameConfig.AutoRollMin, GameConfig.AutoRollMax));
                    break;
                }
                case Kind.Percent:
                {
                    int now = item.GetInt();
                    // 5 の倍数にそろえながら動かす(7 → 右で 10、左で 5)
                    int next = dir > 0 ? (now / PercentStep + 1) * PercentStep : ((now + PercentStep - 1) / PercentStep - 1) * PercentStep;
                    item.SetInt(Math.Clamp(next, GameConfig.AutoPercentMin, GameConfig.AutoPercentMax));
                    break;
                }
            }
            undoReset = null;
            // オートプレイを「する」にした：記録が残らないことを、板の右に帯で知らせる（UI/InfoBar.cs）
            //   演奏速度を 1.0 より遅くしたときも同じ（12/28）
            bool slow = Cfg.PlaySpeed < 0.999f;
            if (Cfg.AutoPlay && !autoBefore) (autoNoticeAge, noticeText) = (0f, InfoBar.AutoOnText);
            else if (slow && !slowBefore) (autoNoticeAge, noticeText) = (0f, InfoBar.SlowText);
            else if (noticeText == InfoBar.SlowText ? !slow : !Cfg.AutoPlay) autoNoticeAge = -1f;
            SaveOptions();
            PlayOptionSound(don: false);
        }

        // ===== 数字の直接入力 =====

        private void BeginEdit(int row, bool selectAll)
        {
            inputScheduler.Reset();
            editRow = row;
            editInput.Reset(ValueText(items[row]).Replace("%", ""));
            editSelectAll = selectAll;
            editInvalid = false;
            caretTimer = 0f;
        }

        private void UpdateEdit()
        {
            Item item = items[editRow];
            int caretBefore = editInput.Caret;
            bool changed = TextField.TypeNumber(editInput, ref editSelectAll, 7, minus: false, point: item.Kind == Kind.HiSpeed);
            if (changed) editInvalid = false;
            if (changed || editInput.Caret != caretBefore) caretTimer = 0f;
            if (EnterPressed() && CommitEdit()) editRow = -1;
        }

        // 入力した数字を設定に入れる。だめな数字なら false(赤く出す)
        private bool CommitEdit()
        {
            if (editRow < 0) return true;
            Item item = items[editRow];
            string text = editInput.Text.Length == 0 ? "0" : editInput.Text;
            switch (item.Kind)
            {
                case Kind.HiSpeed:
                    if (!float.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float hs)
                        || !float.IsFinite(hs) || hs < 0f || hs > 100f) { editInvalid = true; return false; }
                    Cfg.HiSpeed = hs;
                    break;
                case Kind.AutoRoll:
                    if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int rate)
                        || rate < GameConfig.AutoRollMin || rate > GameConfig.AutoRollMax) { editInvalid = true; return false; }
                    item.SetInt(rate);
                    break;
                case Kind.Percent:
                    if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int percent)
                        || percent < GameConfig.AutoPercentMin || percent > GameConfig.AutoPercentMax) { editInvalid = true; return false; }
                    item.SetInt(percent);
                    break;
            }
            undoReset = null;
            SaveOptions();
            editInvalid = false;
            return true;
        }

        private void FinishEdit()
        {
            if (editRow >= 0) CommitEdit(); // だめな数字なら、設定は前のまま
            editRow = -1;
        }

        private static string ValueText(Item item) => item.Kind switch
        {
            Kind.Toggle => item.GetBool() ? "する" : "しない",
            Kind.Choice => item.Choices[Math.Clamp(item.GetInt(), 0, item.Choices.Length - 1)],
            Kind.Disabled => "しない",
            Kind.HitSound => HitSounds.List.FirstOrDefault(e => e.Key == Cfg.HitSound)?.Name ?? "スキン",
            Kind.HiSpeed => (Cfg.HiSpeed > 0f ? Cfg.HiSpeed : 1f).ToString("0.0##", CultureInfo.InvariantCulture),
            Kind.Percent => item.GetInt().ToString(CultureInfo.InvariantCulture) + "%",
            _ => item.GetInt().ToString(CultureInfo.InvariantCulture),
        };

        // 初めの値から変えてある項目か（値の箱を黄色にする。12/25 の TaikøNauts のスクショで、「ボイス：しない」の箱だけ黄色だった）
        private string[]? defaultTexts;
        private bool IsChanged(int i)
        {
            if (defaultTexts == null)
            {
                reading = new GameConfig();
                try { defaultTexts = items.Select(ValueText).ToArray(); }
                finally { reading = null; }
            }
            return items[i].Kind != Kind.Disabled && ValueText(items[i]) != defaultTexts[i];
        }

        private static string ErrorText(Item item) => item.Kind switch
        {
            Kind.HiSpeed => "0〜100 の数値を入力してください",
            Kind.AutoRoll => "0〜1000 の整数を入力してください",
            _ => "0〜100 の整数を入力してください",
        };

        // ===== 描く(マウスの操作もここで受け取る) =====

        // 開く・閉じる動き(板の y のずれ。TaikøNauts の動画を測った)
        private float SlideY()
        {
            float y = 0f;
            if (openTime >= 0f)
            {
                float start = Screen.Height - PanelTop; // 画面の下にちょうど隠れる場所から
                if (openTime < RiseSeconds) y = start - RiseSpeed * openTime;   // 一定の速さで上がる
                else
                {
                    float u = Math.Clamp((openTime - RiseSeconds) / SettleSeconds, 0f, 1f);
                    y = -Overshoot * (1f - u) * (1f - u);                       // 行きすぎた分を、ゆっくり戻す
                }
            }
            if (closeTime >= 0f)
            {
                float t = closeTime;
                if (t < CloseUpSeconds) { float u = t / CloseUpSeconds; y = -CloseUp * (1f - (1f - u) * (1f - u)); }      // すっと上がる
                else if (t < CloseUpSeconds * 2f) { float u = (t - CloseUpSeconds) / CloseUpSeconds; y = -CloseUp * (1f - u * u); } // 戻る
                else y = FallSpeed * (t - CloseUpSeconds * 2f);                                                        // 下へ落ちる
            }
            return y;
        }

        public void Draw(bool active)
        {
            if (!IsOpen) return;
            float px = wide ? WideX : PanelX, py = PanelTop + SlideY();
            // 開いたクリックを「板の外を押した」と二重処理しない。移動中の板もクリックさせない。
            if (!active)
            {
                inputScheduler.Reset();
                windowsInput.Reset();
            }
            bool input = active && !Closing && Opened && !keyboardUsed && inputScheduler.PendingCount == 0;
            Vector2 mouse = Screen.GetMousePosition();
            bool pressed = input && AppWindow.IsMouseButtonPressed(MouseButton.Left);

            // スマホ：横長の板を 1.5倍にして、画面いっぱいに出す
            if (Phone)
            {
                mouse = (mouse - PhoneShift) / PhoneScale;
                Rlgl.PushMatrix();
                Rlgl.Translatef(PhoneShift.X, PhoneShift.Y, 0);
                Rlgl.Scalef(PhoneScale, PhoneScale, 1);
            }

            Rectangle panel = new Rectangle(px, py, wide ? WideWidth : PanelWidth, PanelHeight);
            // 板の外をクリックしたら閉じる（数字を入力中なら、決定してから）
            if (pressed && !Raylib.CheckCollisionPointRec(mouse, panel))
            {
                Close();
                pressed = false;
            }
            if (wide) DrawWide(panel, mouse, input, pressed);
            else DrawTall(panel, input, mouse, pressed);
            if (Phone) Rlgl.PopMatrix();

            // オートプレイを「する」にしたときのお知らせ。
            // 11/22 たけらいの指定：難易度の板のすぐ下（えらぶ／決定の案内にかぶらない所）。
            // 帯の見えている部分のまん中が、難易度の板のまん中 x≈956・y≈887 に来るようにする
            InfoBar.Draw(AutoNoticeX, Phone ? 962f : AutoNoticeY, noticeText, InfoBar.AlphaAt(autoNoticeAge, AutoNoticeSeconds));
        }

        // ----- 板と、左上の 1P の印 -----
        //   板は大きさに合わせて伸ばす。角や縁がゆがまないように9つに切って伸ばす
        private static void DrawPanelAndMark(Rectangle panel, Rectangle markArea)
        {
            if (!MenuSkin.NPatch(Folder + "Background.png", panel, 60, Color.White))
            {
                float round = 36f / Math.Min(panel.Width, panel.Height);
                SmoothShapes.Rounded(panel, round, 8, new Color(20, 24, 34, 245));
                SmoothShapes.RoundedLines(panel, round, 8, 3f, UiTheme.Dark.Accent);   // スキンの絵の上なので、UI の色（テーマ）には合わせない
            }
            Rectangle mark = Offset(markArea, panel);
            int side = LocalSession.MenuPlayer;
            // 絵は 赤い 1P・青い 1P・青い 2P の順（12/25 まで、2P のときに青い 1P を出していた）
            if (!MenuSkin.Part(Folder + "PlayerSide.png", new Rectangle(side * 128, 0, 64, 64), mark, Color.White))
            {
                SmoothShapes.Circle(new Vector2(mark.X + mark.Width / 2f, mark.Y + mark.Height / 2f), mark.Width / 2f - 2f, side == 0 ? new Color(232, 72, 58, 255) : Color.SkyBlue);
                Gui.DrawCentered($"{side + 1}P", mark, 22, Color.White);
            }
        }

        // 太鼓・キーで開いたときの、縦の板
        private void DrawTall(Rectangle panel, bool input, Vector2 mouse, bool pressed)
        {
            float px = panel.X, py = panel.Y;
            DrawPanelAndMark(panel, SideMark);
            Outlined("演奏オプション", px + TitleX, py + TitleCenterY, TitleSize, Color.White, Ink, centerX: false);
            // 2ページ以上あるときは、右上に「1/2」。ホイールでめくれる（最初と最後で止まる）
            //   12/25 たけらい「クリックで次の項目選べない」：前は、マウスでは9個目から先を選べなかった → 板を押すと、全部見えるクリック用の板に
            if (PageCount > 1)
            {
                Outlined($"{Page + 1}/{PageCount}", px + PanelWidth - 62f, py + TitleCenterY, 24f, Color.White, Ink, centerX: true);
                int turn = input ? -Math.Sign(AppWindow.GetMouseWheelMove()) : 0;
                if (turn != 0 && Page + turn >= 0 && Page + turn < PageCount)
                {
                    FinishEdit();
                    ApplyAction(turn > 0 ? OptionAction.NextPage : OptionAction.PreviousPage);
                }
            }

            // ----- 項目（今のページの分だけ） -----
            int first = Page * PageRows, last = Math.Min(items.Length, first + PageRows);
            for (int i = first; i < last; i++)
            {
                Item item = items[i];
                Rectangle row = RowArea(i, px, py);
                bool selected = i == cursor;
                bool editing = editRow == i;
                if (item.Kind == Kind.Disabled)
                {
                    // まだ作っていない項目：灰色で出すだけ（TaikøNauts の、選べない項目と同じ見た目）
                    Color gray = DisabledRowTint;
                    if (!MenuSkin.Whole(Folder + "Option_Base.png", row, gray)) SmoothShapes.Rounded(row, 0.3f, 8, gray);
                    Outlined(item.Label, row.X + 11, row.Y + RowHeight / 2f, LabelSize, DisabledInk, Ink, centerX: false);
                    Rectangle grayBox = Offset(ValueBox, row);
                    if (!MenuSkin.NPatch(Folder + "Option_Value_Base.png", grayBox, 20, DisabledInk))
                        SmoothShapes.Rounded(grayBox, 1f, 12, DisabledInk);
                    Outlined(ValueText(item), grayBox.X + grayBox.Width / 2f, grayBox.Y + grayBox.Height / 2f, ValueSize, DisabledInk, Ink, centerX: true);
                    continue;
                }
                Color rowTint = selected ? SelectedRowTint : RowTint;
                if (!MenuSkin.Whole(Folder + "Option_Base.png", row, rowTint))
                    SmoothShapes.Rounded(row, 0.3f, 8, rowTint);

                // 項目の名前(白い字に黒い縁)
                Outlined(item.Label, row.X + 11, row.Y + RowHeight / 2f, LabelSize, Color.White, Ink, centerX: false);

                // 値：白い箱の中に、白い字・黒い縁。選んでいる帯は、箱の中の左右に ◀ ▶。初めの値から変えてある項目は、箱が黄色
                //   12/25 たけらい「オプションの文字の感じも」：前は黒い字・白い縁で、選んでいる帯には箱が無かった
                Rectangle box = Offset(ValueBox, row);
                string value = editing ? editInput.Text : ValueText(item);
                Color boxTint = IsChanged(i) ? SelectedRowTint : Color.White;
                if (!MenuSkin.NPatch(Folder + "Option_Value_Base.png", box, 20, boxTint))
                    SmoothShapes.Rounded(box, 1f, 12, boxTint);
                if (editing) DrawEditing(box, value);
                else
                {
                    Outlined(value, box.X + box.Width / 2f, box.Y + box.Height / 2f, ValueSize, Color.White, Ink, centerX: true);
                }
                if (selected && !editing)
                {
                    DrawArrow(Offset(LeftArrow, row), flip: false);
                    DrawArrow(Offset(RightArrow, row), flip: true);
                }

            }

            // 板の中をクリックしたら、その項目を選んで、クリック用の板に
            if (pressed)
            {
                int clicked = Enumerable.Range(first, last - first).Where(i => Raylib.CheckCollisionPointRec(mouse, RowArea(i, px, py))).DefaultIfEmpty(cursor).First();
                SwitchToWide(clicked);
            }
        }

        // 数字を入力中の箱
        private void DrawEditing(Rectangle box, string value)
        {
            if (!MenuSkin.NPatch(Folder + "Option_Value_Base.png", box, 20, Color.White)) SmoothShapes.Rounded(box, 1f, 12, Color.White);
            SmoothShapes.RoundedLines(box, 1f, 12, 3f, editInvalid ? ErrorColor : UiTheme.Dark.Accent);
            Vector2 size = MeasureSkin(value, ValueSize);
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            if (editSelectAll && value.Length > 0)
                Raylib.DrawRectangleRec(new Rectangle(cx - size.X / 2f - 3, cy - size.Y / 2f, size.X + 6, size.Y), new Color(120, 170, 255, 255));
            Outlined(value, cx, cy, ValueSize, Color.White, Ink, centerX: true);
            if (!editSelectAll && caretTimer % 1f < 0.5f)
                Raylib.DrawRectangleRec(new Rectangle(cx - size.X / 2f + MeasureSkin(value[..editInput.Caret], ValueSize).X - 1f, cy - ValueSize * 0.55f, 3f, ValueSize * 1.1f), ValueInk);
        }

        // 入力中にもう一度押したら、押した所にカーソル
        private void MoveCaret(Rectangle box, string value, float mouseX)
        {
            float left = box.X + (box.Width - MeasureSkin(value, ValueSize).X) / 2f;
            editInput.MoveToNearest(mouseX - left, text => MeasureSkin(text, ValueSize).X);
            editSelectAll = false;
            caretTimer = 0f;
        }

        // スキンのフォント(太鼓っぽい太字)で、縁取りした文字を描く。y は文字の上下の真ん中
        private static void Outlined(string text, float x, float centerY, float size, Color fill, Color outline, bool centerX)
        {
            Vector2 m = MeasureSkin(text, size);
            // ふちの太さ：12/25 たけらい「文字の輪郭ちょっと太くない？」。TaikøNauts のスクショで測ると、見出し 4px・ほかの字 3px（前は 4.7px・3.8px）
            float thickness = Math.Min(size > 28f ? 3.8f : Math.Max(2f, size * 0.113f), DynamicFont.MaxOutline(size));
            FontManager.DrawSkinMainOutlined(text, centerX ? x - m.X / 2f : x, centerY - m.Y / 2f, size, fill, outline, thickness);
        }

        private static Vector2 MeasureSkin(string text, float size) => FontManager.MeasureSkinMain(text, size);

        private static Rectangle RowArea(int i, float px, float py) =>
            new Rectangle(px + RowX, py + RowTop + i % PageRows * RowStep, RowWidth, RowHeight);

        private static Rectangle Offset(Rectangle r, Rectangle row) => new Rectangle(row.X + r.X, row.Y + r.Y, r.Width, r.Height);

        private static void DrawArrow(Rectangle area, bool flip)
        {
            if (SkinManager.GetTexture(Folder + "Option_Value_Arrow.png") is Texture2D tex)
            {
                Rectangle source = new Rectangle(0, 0, flip ? -tex.Width : tex.Width, tex.Height); // 幅をマイナスにすると左右反転
                Raylib.DrawTexturePro(tex, source, area, Vector2.Zero, 0f, Color.White);
                return;
            }
            float cx = area.X + area.Width / 2f, cy = area.Y + area.Height / 2f;
            Color c = new Color(60, 170, 230, 255);
            if (flip) SmoothShapes.Triangle(new Vector2(cx + 9, cy), new Vector2(cx - 7, cy - 11), new Vector2(cx - 7, cy + 11), c);
            else SmoothShapes.Triangle(new Vector2(cx - 9, cy), new Vector2(cx + 7, cy + 11), new Vector2(cx + 7, cy - 11), c);
        }

        private static bool EnterPressed() => KeyPresses.IsPressed(KeyboardKey.Enter) || KeyPresses.IsPressed(KeyboardKey.KpEnter);

        private static void DiscardTypedChars()
        {
            while (AppWindow.GetCharPressed() > 0) { }
        }
    }
}

