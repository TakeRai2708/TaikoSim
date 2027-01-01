using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Charts;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Platform;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Overlays;

// スマホ用の設定（12/25 たけらいが見本を見て OK）。画面いっぱいに出して、左でページを選び、右の大きい行をさわる
//   スマホで使わない物（キー・解像度・全画面・描画方式・Discord・フォルダ選択など）は出さない
//   変えたらすぐ効く。ファイルへの保存は、閉じたとき（F1 のパネルと同じ FinishClose）
//   確認の小窓（初期化・適用できなかったとき など）は、PC と同じものを使う
public partial class SettingsOverlay
{
    private static readonly string[] PhoneTabs = { "太鼓", "画面", "音", "演奏", "曲", "スキン", "データ" };
    private int phoneTab;
    private float phoneScroll, phoneHeight, phoneY;       // スクロール量・中身の高さ・次の行の位置
    private float phoneX, phoneWidth;                     // 行の左はしと幅
    private string? phoneDrag;                            // 動かしているつまみ
    private readonly Dictionary<(string, float, float), List<string>> phoneWraps = new();

    private const float PhoneSide = 330, PhoneLeft = PhoneSide + 36, PhoneRight = 1884, PhoneGap = 16, PhonePad = 32;

    private void DrawPhone()
    {
        bool moving = IsAnimating;
        bool dialog = confirmOpen || unsavedOpen || restartOpen || applyProblems != null || resetStep != 0;
        Gui.SetMouseInputEnabled(!moving);
        Gui.BeginFrame();
        float open = OpenAmount(), slide = Screen.Width * (1f - open);
        if (moving) Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, new Color(0, 0, 0, (int)(205 * open)));
        Rlgl.PushMatrix();
        Rlgl.Translatef(slide, 0f, 0f);
        UiTheme.FillBackground(new Rectangle(0, 0, Screen.Width, Screen.Height));

        if (dialog) Gui.SetClip(NoClickArea);
        DrawPhoneTabs();

        // 指で動かすので、なめらかに追いかけずにそのまま動かす（勢いは TouchDrum がつける）
        Rectangle content = new(PhoneSide, 0, Screen.Width - PhoneSide, Screen.Height);
        float max = Math.Max(0, phoneHeight - content.Height);
        if (!dialog && !moving) phoneScroll -= AppWindow.GetMouseWheelMove() * 100f;
        phoneScroll = Math.Clamp(phoneScroll, 0, max);
        if (!AppWindow.IsMouseButtonDown(MouseButton.Left)) phoneDrag = null;

        Screen.BeginScissorMode((int)(content.X + slide), 0, (int)content.Width, (int)content.Height);
        Screen.BeginCull(0, Screen.Height);
        phoneX = PhoneLeft; phoneWidth = PhoneRight - PhoneLeft; phoneY = 30 - phoneScroll;
        switch (PhoneTabs[phoneTab])
        {
            case "太鼓": PhoneDrumPage(); break;
            case "画面": PhoneScreenPage(); break;
            case "音": PhoneSoundPage(); break;
            case "演奏": PhonePlayPage(); break;
            case "曲": PhoneSongPage(); break;
            case "スキン": PhoneSkinPage(); break;
            default: PhoneDataPage(); break;
        }
        Screen.EndCull();
        Screen.EndScissorMode();
        phoneHeight = phoneY + phoneScroll + 14;
        if (max > 0)
        {
            float thumb = content.Height * content.Height / phoneHeight;
            SmoothShapes.Rectangle(new Rectangle(1900, (content.Height - thumb) * phoneScroll / max, 8, thumb), 4, Gui.AccentColor);
        }

        Gui.ResetClip();
        if (messageTimer > 0f && toastAge < 0f)   // うまくいかなかったお知らせ（うまくいった方はトースト）
        {
            Rectangle bar = new(PhoneLeft, 960, PhoneRight - PhoneLeft, 90);
            SmoothShapes.Rectangle(bar, 20, Gui.BackgroundColor);
            SmoothShapes.Border(bar, 20, 2, messageColor);
            Gui.DrawCentered(message, bar, 32, messageColor);
        }
        if (resetStep != 0) DrawResetDialog();
        else if (confirmOpen) DrawConfirmDialog();
        else if (unsavedOpen) DrawUnsavedDialog();
        else if (applyProblems != null) DrawApplyProblemsDialog();
        else if (restartOpen) DrawRestartDialog();
        Rlgl.PopMatrix();
        DrawToast();
        Gui.SetMouseInputEnabled(true);
    }

    private void DrawPhoneTabs()
    {
        Raylib.DrawRectangleRec(new Rectangle(0, 0, PhoneSide, Screen.Height), Gui.WithAlpha(Gui.PanelColor, 0.7f));
        for (int i = 0; i < PhoneTabs.Length; i++)
        {
            Rectangle area = new(22, 46 + i * 145, PhoneSide - 44, 129);
            bool on = i == phoneTab;
            if (on) SmoothShapes.Rectangle(area, 24, Gui.AccentColor);
            FontManager.Draw(PhoneTabs[i], area.X + 40, area.Y + 43, 38, on ? Gui.OnAccentColor : Gui.TextColor);
            if (!on && Gui.Clicked(area)) { phoneTab = i; phoneScroll = 0; phoneDrag = null; MenuSounds.Ka(); }
        }
    }

    // ===== ページ =====

    private void PhoneDrumPage()
    {
        GameConfig game = ConfigManager.Game;
        // 左に見え方（演奏の画面を小さくしたもの）。右の行を動かすと、すぐ変わる
        const float width = 640, height = 360, scale = width / 1920f;
        FontManager.Draw("表示の確認（変更はすぐに反映されます）", PhoneLeft, 36, 30, Gui.SakuraColor);
        Rectangle view = new(PhoneLeft, 92, width, height);
        Screen.BeginScissorMode((int)view.X, (int)view.Y, (int)width, (int)height);
        Raylib.DrawRectangleRec(view, new Color(70, 48, 92, 255));
        Raylib.DrawRectangleRec(new Rectangle(view.X, view.Y + 276 * scale, width, 264 * scale), new Color(38, 38, 42, 255));
        Raylib.DrawRectangleRec(new Rectangle(view.X, view.Y + 276 * scale, 498 * scale, 264 * scale), new Color(150, 36, 46, 255));
        Raylib.DrawRectangleRec(new Rectangle(view.X, view.Y + 540 * scale, width, 540 * scale), new Color(48, 42, 66, 255));
        for (int i = 0; i < 7; i++)
        {
            Vector2 note = new(view.X + (620 + i * 200) * scale, view.Y + 386 * scale);
            SmoothShapes.Circle(note, 52 * scale, Color.White);
            SmoothShapes.Circle(note, 46 * scale, i is 1 or 3 or 6 ? new Color(58, 172, 220, 255) : new Color(232, 72, 58, 255));
        }
        // 演奏中にカッになる所（面の外）
        Raylib.DrawRectangleRec(new Rectangle(view.X, view.Y + height * (1 - game.TouchKaHeight / 100f), width, height * game.TouchKaHeight / 100f), new Color(84, 180, 205, 60));
        TouchDrumView.Draw(new Vector2(view.X + width / 2, view.Y + height), scale, game, default);
        Screen.EndScissorMode();
        SmoothShapes.Border(view, 4, 2, Gui.BorderColor);
        if (Gui.Button(new Rectangle(PhoneLeft, 480, 400, 104), "太鼓を初期設定に戻す", 34))
        {
            var first = new GameConfig();
            (game.TouchDrumSize, game.TouchDrumAlpha, game.TouchDrumUp, game.TouchKaHeight) = (first.TouchDrumSize, first.TouchDrumAlpha, first.TouchDrumUp, first.TouchKaHeight);
        }

        phoneX = PhoneLeft + width + 36; phoneWidth = PhoneRight - phoneX;
        game.TouchDrumSize = PhoneSlider("大きさ", game.TouchDrumSize, GameConfig.TouchSizeMin, GameConfig.TouchSizeMax, 5, "%");
        game.TouchDrumAlpha = PhoneSlider("不透明度", game.TouchDrumAlpha, 0, 100, 5, "%");
        game.TouchDrumUp = PhoneSlider("高さ", game.TouchDrumUp, GameConfig.TouchUpMin, GameConfig.TouchUpMax, 10, "");
        game.TouchKaHeight = PhoneSlider("カッの高さ", game.TouchKaHeight, GameConfig.TouchKaMin, GameConfig.TouchKaMax, 5, "%");
        if (MobileHost.CanVibrate) game.TouchVibration = PhoneToggle("叩いたときの振動", game.TouchVibration);
    }

    private void PhoneScreenPage()
    {
        GameConfig game = ConfigManager.Game;
        int now = (int)UiTheme.Parse(game.UiTheme), theme = PhoneChoice("UIカラー", UiThemeNames, now);
        if (theme != now) { game.UiTheme = ((UiThemeKind)theme).ToString(); UiTheme.Apply(game); }
        game.StillPlayBackground = PhoneChoice("演奏中の背景", PlayBackgroundNames, game.StillPlayBackground ? 1 : 0) == 1;
        game.PlayChara = (PlayCharaMode)PhoneChoice("演奏中のどんちゃん", PlayCharaNames, (int)game.PlayChara);
        game.ShowFps = PhoneToggle("FPS表示", game.ShowFps, "1秒あたりの描画回数を左上に表示します");
        game.DemoScreen = PhoneToggle("デモ画面", game.DemoScreen, DemoScene.HasMaterial ? "起動したときと、最初の画面で1分間さわらないときに、スキンのアニメを再生します" : "今のスキンには、デモ画面の素材がありません");
        PhoneNote("リザルトの自動スクリーンショット", "結果の画面を「写真」に保存します。オートと1倍未満の速度のフルコンボは保存しません");
        game.ResultShotBest = PhoneToggle("　自己ベストを更新したとき", game.ResultShotBest, "　初めて演奏した曲では保存しません");
        game.ResultShotFullCombo = PhoneToggle("　フルコンボしたとき", game.ResultShotFullCombo);
        game.ResultShotDonda = PhoneToggle("　ドンダフルコンボしたとき", game.ResultShotDonda);
        game.ResultShotEvery = PhoneToggle("　すべてのリザルト", game.ResultShotEvery);
    }

    private void PhoneSoundPage()
    {
        int before = HashCode.Combine(volumeMaster, volumeSe, volumeMusic, volumeBgm, volumeVoice);
        volumeMaster = PhoneSlider("全体", volumeMaster, 0, 100, 1, "");
        volumeSe = PhoneSlider("効果音", volumeSe, 0, 100, 1, "");
        volumeMusic = PhoneSlider("曲", volumeMusic, 0, 100, 1, "");
        volumeBgm = PhoneSlider("BGM", volumeBgm, 0, 100, 1, "");
        volumeVoice = PhoneSlider("声", volumeVoice, 0, 100, 1, "");
        if (before != HashCode.Combine(volumeMaster, volumeSe, volumeMusic, volumeBgm, volumeVoice)) ApplyVolumes();

        SoundConfig sound = ConfigManager.Sound;
        if (InPlay) PhoneNote("バッファ", InPlayNote);
        else
        {
            int engine = PhoneChoice("出力方式", new[] { "BASS", "TakeAudio" }, sound.OutputType == AudioOutputType.TakeAudioEngine ? 1 : 0);
            sound.OutputType = engine == 1 ? AudioOutputType.TakeAudioEngine : AudioOutputType.Bass;
            if (engine == 1) PhoneNote("TakeAudio（試作）", $"音の出口（{TakeAudioOutput.ApiName}）へ直接出して、遅れを減らします。使えないときは BASS に戻ります");
            else sound.BassBufferMs = PhoneSlider("バッファ", sound.BassBufferMs, AudioManager.BufferMin, AudioManager.BufferMax, 1, "ms",
                "小さいほど遅延が減ります。音が途切れる場合は大きくしてください");
            if (AudioOutputPending(sound) && PhoneButton("未反映の変更があります", "適用", "適用すると、音声を再初期化します", main: true)) ApplyAudioOutput();
        }
        PhoneNote("今の出力", AudioManager.Status);
    }

    private void PhonePlayPage()
    {
        GameConfig game = ConfigManager.Game;
        if (!InPlay && PhoneButton("タイミング調整", "測定する", "太鼓を叩いて、音のずれを測定します"))
        {
            Close();
            SceneManager.Simple(new TimingCalibrationScene());
        }
        game.AudioOffsetMs = PhoneSlider("音オフセット", game.AudioOffsetMs, GameConfig.OffsetMin, GameConfig.OffsetMax, 1, "ms", "判定と音のタイミングを調整します。マイナスで早く、プラスで遅くなります");
        game.ChartOffsetMs = PhoneSlider("譜面オフセット", game.ChartOffsetMs, GameConfig.OffsetMin, GameConfig.OffsetMax, 1, "ms", "音符の表示位置だけを調整します。判定は変わりません");
        game.MiniTaikoKaOnTop = PhoneChoice("ミニ太鼓の光", new[] { "ドンが上", "カッが上" }, game.MiniTaikoKaOnTop ? 1 : 0) == 1;

        // PC で出す説明の小窓は、Esc キーの話なので出さない
        game.DopagakiMode = PhoneToggle("ドパガキ仕様", game.DopagakiMode, "待ち時間や演出を短縮します");
        if (!game.DopagakiMode) return;
        FastOptions f = game.Fast;   // キーで使う物（即リトライ・長押しで終了）は、スマホでは出さない
        f.SkipTransitions = PhoneToggle("　移行アニメーション省略", f.SkipTransitions);
        f.RandomStop = PhoneToggle("　ランダム選曲をドンで止める", f.RandomStop);
        f.InstantResume = PhoneToggle("　一時停止からすぐ再開", f.InstantResume, "　「3・2・1」を省略します");
        f.QuickBoot = PhoneToggle("　爆速起動", f.QuickBoot, "　起動後、前回のプレイヤーで選曲画面に進みます");
        f.InstantPreview = PhoneToggle("　即プレビュー", f.InstantPreview);
        f.SameCourse = PhoneToggle("　前回の難易度で即演奏", f.SameCourse);
        f.AutoReturn = PhoneToggle("　リザルト自動スキップ", f.AutoReturn);
        if (f.AutoReturn) f.ReturnTenths = PhoneSlider("　待ち時間", f.ReturnTenths, 1, 100, 1, "秒", tenths: true);
        f.MuteGuidance = PhoneToggle("　案内ボイス省略", f.MuteGuidance);
    }

    private void PhoneSongPage()
    {
        string state = SongList.IsScanning
            ? (SongList.ScanTotal < 0 ? "曲ファイルを探しています…" : $"読み込み中…　{SongList.ScanDone} / {SongList.ScanTotal}")
            : $"{SongList.SongCount}曲" + (SongList.ErrorCount > 0 ? $"（読み込みエラー {SongList.ErrorCount}）" : "");
        if (PhoneButton("曲の一覧", "再読み込み", state) && !SongList.IsScanning)
        {
            if (InPlay) ShowMessage(InPlayNote, ErrorColor);
            else { SongList.StartScan(); ShowMessage("曲を再読み込みしています", SuccessColor); }
        }
        GameConfig game = ConfigManager.Game;
        game.RecordGroup = (RecordGroup)PhoneChoice("王冠・ランクの集計", new[] { "かんたん", "ふつう", "むずかしい", "おに", "おに＋裏" }, (int)game.RecordGroup, tall: true);
        PhoneNote("曲を足すとき", MobileHost.AddSongs);
    }

    private void PhoneSkinPage()
    {
        if (InPlay) { PhoneNote($"今のスキン：{SkinManager.CurrentName}", InPlayNote); return; }
        SkinConfig skin = ConfigManager.Skin;
        foreach (string name in visibleSkinNames)
        {
            bool current = name == skin.SkinName;
            if (PhoneButton(name, current ? "使用中" : "使う", current ? "現在使用しているスキン" : "", main: current) && !current)
            {
                skin.SkinName = name;
                ApplySkinNow(skin);
                return;
            }
        }
        if (PhoneButton("スキンの一覧", "再読み込み", $"{visibleSkinNames.Count}件")) { RefreshSkins(); return; }
        if (SkinManager.SystemSkin || SkinManager.CurrentPath == null) return;
        List<NoteImages.Choice> notes = NoteImages.Choices(SkinManager.CurrentPath);
        if (notes.Count > 1)
        {
            int now = Math.Max(0, notes.FindIndex(c => c.Key == skin.NoteImage));
            int picked = PhoneChoice("ノーツの絵", notes.Select(c => c.Name).ToArray(), now, tall: true);
            if (picked != now && picked >= 0) PickNoteImage(skin, notes[picked]);
        }
        if (PhoneButton("キャラクターの位置", "おすすめ", "キャラクターの位置と大きさを、おすすめの値に調整します")) RunCharaPositionPreset(apply: true);
        if (PhoneButton("キャラクターの位置を元に戻す", "元に戻す")) RunCharaPositionPreset(apply: false);
    }

    private void PhoneDataPage()
    {
        PhoneNote("TakeTaiko", AppVersionText);
        if (MobileHost.SaveLog != null && PhoneButton("ログ", "保存して共有", OperatingSystem.IsIOS() ? "不具合を報告するときに使用します。「ファイル」アプリの TakeTaiko にも保存されます" : "不具合を報告するときに使用します。「ダウンロード」にも保存されます"))
        {
            if (MobileHost.SaveLog()) ShowMessage("ログを保存しました", SuccessColor);
            else ShowMessage("ログを保存できませんでした", ErrorColor);
        }
        string[] names = Enumerable.Range(1, 3).Select(slot => PlayerDataStore.HasName(slot) ? $"{slot}：{PlayerDataStore.DisplayName(slot)}" : $"{slot}：なし").ToArray();
        resetSlot = PhoneChoice("初期化するデータ", names, resetSlot - 1, tall: true) + 1;
        if (InPlay) return;
        if (PhoneButton("項目を選んで初期化", "選ぶ", "削除する項目を選択します。実行前に確認画面が表示されます")) { resetAll = false; resetParts = PlayerDataParts.None; resetStep = 1; Gui.Reset(); }
        if (PhoneButton("すべて初期化", "初期化", "削除したデータは元に戻せません")) { resetAll = true; resetParts = PlayerDataParts.All; resetStep = 2; Gui.Reset(); }
    }

    // ===== 行 =====

    // 行の箱と、左の名前・説明。controls は右の部品の幅。せまいページと tall では、部品は名前の下に置く
    private Rectangle PhoneRow(string label, string note, float controls, bool tall = false)
    {
        bool below = tall || phoneWidth < 1000 && controls > 300;
        float textWidth = phoneWidth - PhonePad * 2 - (below ? 0 : controls + 30);
        if (!phoneWraps.TryGetValue((note, textWidth, 28f), out List<string>? lines))
        {
            if (phoneWraps.Count > 200) phoneWraps.Clear();
            phoneWraps[(note, textWidth, 28f)] = lines = note.Length == 0 ? new() : SettingTexts.Wrap(note, textWidth, 28f);
        }
        float text = 46 + lines.Count * 36, height = below ? text + 156 : Math.Max(144, text + 48);
        Rectangle row = new(phoneX, phoneY, phoneWidth, height);
        phoneY += height + PhoneGap;
        SmoothShapes.Rectangle(row, 24, Gui.WithAlpha(UiTheme.P.Card, 1f));
        float y = below ? row.Y + 24 : row.Y + (height - text) / 2;
        float size = 36, wide = FontManager.Measure(label, size).X;
        FontManager.Draw(label, row.X + PhonePad, y, wide > textWidth ? size * textWidth / wide : size, Gui.TextColor);
        for (int i = 0; i < lines.Count; i++) FontManager.Draw(lines[i], row.X + PhonePad, y + 50 + i * 36, 28, Gui.SubTextColor);
        float w = below ? phoneWidth - PhonePad * 2 : controls;
        return new Rectangle(row.X + row.Width - PhonePad - w, below ? row.Y + height - 128 : row.Y + (height - 104) / 2, w, 104);
    }

    private void PhoneNote(string label, string note) => PhoneRow(label, note, 0);

    private bool PhoneButton(string label, string button, string note = "", bool main = false)
    {
        Rectangle area = PhoneRow(label, note, 290);
        return main ? Gui.PrimaryButton(area, button, 34) : Gui.Button(area, button, 34);
    }

    private bool PhoneToggle(string label, bool value, string note = "")
    {
        Rectangle area = PhoneRow(label, note, 168);
        float on = Gui.Approach("phone:" + label, value ? 1 : 0, 22);
        Rectangle track = new(area.X, area.Y + 4, 168, 96);
        SmoothShapes.Rectangle(track, 48, Gui.Lerp(Gui.TrackColor, Gui.AccentColor, on));
        Vector2 knob = new(track.X + 48 + 72 * on, track.Y + 48);
        if (UiTheme.P.KnobEdge.A > 0) SmoothShapes.Circle(knob, 40, UiTheme.P.KnobEdge);
        SmoothShapes.Circle(knob, 38, Gui.Lerp(Color.White, Gui.OnAccentColor, on));
        if (!Gui.Clicked(new Rectangle(phoneX, area.Y - 20, phoneWidth, 144))) return value;   // 行のどこをさわっても変わる
        MenuSounds.Ka();
        return !value;
    }

    // 横に並べて、1回で選ぶ
    private int PhoneChoice(string label, string[] options, int selected, bool tall = false)
    {
        Rectangle area = PhoneRow(label, "", options.Length * 230 + (options.Length - 1) * 12, tall);
        float w = (area.Width - (options.Length - 1) * 12) / options.Length;
        for (int i = 0; i < options.Length; i++)
        {
            Rectangle box = new(area.X + i * (w + 12), area.Y, w, area.Height);
            if (i == selected ? Gui.PrimaryButton(box, options[i], 32) : Gui.Button(box, options[i], 32)) selected = i;
        }
        return selected;
    }

    // − つまみ ＋ 数字
    private int PhoneSlider(string label, int value, int min, int max, int step, string unit, string note = "", bool tenths = false)
    {
        Rectangle area = PhoneRow(label, note, 900);
        Rectangle minus = new(area.X, area.Y, 104, 104), plus = new(area.X + area.Width - 104 - 170, area.Y, 104, 104);
        Rectangle bar = new(minus.X + 104 + 34, area.Y, plus.X - minus.X - 104 - 68, 104);
        if (Gui.Button(minus, "−", 48)) value -= step;
        if (Gui.Button(plus, "＋", 48)) value += step;
        if (Gui.Clicked(new Rectangle(bar.X - 24, bar.Y, bar.Width + 48, bar.Height))) phoneDrag = label;
        if (phoneDrag == label)
            value = min + (int)MathF.Round(Math.Clamp((Screen.GetMousePosition().X - bar.X) / bar.Width, 0, 1) * (max - min) / step) * step;
        value = Math.Clamp(value, min, max);

        float at = bar.X + bar.Width * (value - min) / (max - min), middle = bar.Y + bar.Height / 2;
        SmoothShapes.Rectangle(new Rectangle(bar.X, middle - 7, bar.Width, 14), 7, Gui.TrackColor);
        SmoothShapes.Rectangle(new Rectangle(bar.X, middle - 7, Math.Max(14, at - bar.X), 14), 7, Gui.FillColor);
        SmoothShapes.Circle(new Vector2(at, middle), phoneDrag == label ? 27 : 22, Gui.AccentColor);
        string text = (tenths ? $"{value / 10f:0.0}" : value.ToString()) + unit;
        Vector2 size = FontManager.Measure(text, 36);
        FontManager.Draw(text, area.X + area.Width - size.X, middle - size.Y / 2, 36, Gui.TextColor);
        return value;
    }
}
