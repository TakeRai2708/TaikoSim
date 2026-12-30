using System.Text.Json;
using System.Text.Json.Nodes;
using Raylib_cs;
using TakeTaikoSimulator.Audio;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;
using TakeTaikoSimulator.Scenes;
using TakeTaikoSimulator.UI;

namespace TakeTaikoSimulator.Overlays
{
    // 設定を［適用］したあと、反映できなかったものを知らせる（F1 とモード選択の「設定」の両方）
    //   12/21 たけらい「一つでも設定が適応できてなかったらできてない奴を表示して…するか適応しないかするかを表示する」
    //   「元に戻す」は反映できなかったものだけ（A）。確かめるのは押さないと反映されないものだけ（B）：
    //     ・ウィンドウの大きさ・全画面（全画面の設定の［適用］）
    //     ・音の出力（［適用］）
    //     ・スキン（［適用］・［スキンを適用］）
    //   描画方式は再起動が要るだけで失敗ではないので、ここでは見ない（今までどおり「再起動しますか？」）
    //   演奏中にあと回しにしたもの（スキン・音の出力）も見ない
    public partial class SettingsOverlay
    {
        private sealed record ApplyProblem(string Label, string Detail, Action Revert);

        private List<ApplyProblem>? applyProblems;   // null でないあいだ「反映できなかった設定があります」を出す
        private Func<List<ApplyProblem>>? pendingApplyCheck;
        private int applyCheckWait;
        private bool closeAfterApplyCheck;   // ［適用して閉じる］：確かめ終わったら閉じる

        // 確かめるのを予約する。before は［適用］する前の設定（そのぶんだけ見る。null なら見ない）
        private void ScheduleApplyCheck(GameConfig? beforeGame, SoundConfig? beforeSound, SkinConfig? beforeSkin,
            bool window, bool audio, bool skin)
        {
            GameConfig? oldGame = beforeGame != null ? ConfigManager.Copy(beforeGame) : null;
            SoundConfig? oldSound = beforeSound != null ? ConfigManager.Copy(beforeSound) : null;
            SkinConfig? oldSkin = beforeSkin != null ? ConfigManager.Copy(beforeSkin) : null;
            pendingApplyCheck = () =>
            {
                var problems = new List<ApplyProblem>();
                if (window && oldGame != null && CheckWindow(oldGame) is { } w) problems.Add(w);
                if (audio && oldSound != null && CheckAudio(oldSound) is { } a) problems.Add(a);
                if (skin && oldSkin != null && CheckSkin(oldSkin) is { } k) problems.Add(k);
                return problems;
            };
            applyCheckWait = window ? 2 : 0;   // ウィンドウは次のフレームの最初に変わる
        }

        private void UpdateApplyCheck()
        {
            if (pendingApplyCheck == null) return;
            if (applyCheckWait-- > 0) return;
            List<ApplyProblem> problems = pendingApplyCheck();
            pendingApplyCheck = null;
            if (problems.Count > 0) applyProblems = problems;
            else CloseIfWaiting();
        }

        private void CloseIfWaiting()
        {
            if (!closeAfterApplyCheck) return;
            closeAfterApplyCheck = false;
            if (!restartOpen) RequestClose(checkPending: false);
        }

        // ----- それぞれの確かめ -----

        private static ApplyProblem? CheckWindow(GameConfig old)
        {
            GameConfig game = ConfigManager.Game;
            if (game.Fullscreen)
            {
                if (AppWindow.IsWindowFullscreen()) return null;
                return new ApplyProblem("フルスクリーン", "フルスクリーンに切り替えられませんでした（ウィンドウ表示のままです）", () => RevertWindow(old));
            }
            int monitor = AppWindow.GetCurrentMonitor();
            // モニターと同じ大きさ以上は、わざとモニターにぴったり重ねている（Screen.ApplyWindowMode）。失敗ではない
            if (game.WindowWidth >= AppWindow.GetMonitorWidth(monitor) && game.WindowHeight >= AppWindow.GetMonitorHeight(monitor)) return null;
            int width = AppWindow.GetScreenWidth(), height = AppWindow.GetScreenHeight();
            if (width == game.WindowWidth && height == game.WindowHeight) return null;
            return new ApplyProblem("ウィンドウサイズ",
                $"{game.WindowWidth}×{game.WindowHeight} → {width}×{height}（画面に収まらないため）", () => RevertWindow(old));
        }

        private static void RevertWindow(GameConfig old)
        {
            ConfigManager.Game.WindowWidth = old.WindowWidth;
            ConfigManager.Game.WindowHeight = old.WindowHeight;
            ConfigManager.Game.Fullscreen = old.Fullscreen;
            ConfigManager.SaveGame();
            Screen.RequestApply();
        }

        private static ApplyProblem? CheckAudio(SoundConfig old)
        {
            SoundConfig sound = ConfigManager.Sound;
            if (AudioManager.IsAvailable && AudioManager.CurrentType == sound.OutputType) return null;
            string now = AudioManager.IsAvailable ? $"{AudioManager.GetTypeName(AudioManager.CurrentType)} で再生しています" : "音声を再生できていません";
            return new ApplyProblem("音の出力", $"{AudioManager.GetTypeName(sound.OutputType)} を使用できませんでした（{now}）", () =>
            {
                ConfigManager.Sound.OutputType = old.OutputType;
                ConfigManager.Sound.BassBufferMs = old.BassBufferMs;
                ConfigManager.Sound.WasapiBufferMs = old.WasapiBufferMs;
                ConfigManager.Sound.AsioDevice = old.AsioDevice;
                ConfigManager.SaveSound();
                AudioManager.Restart();
                SceneManager.Current?.ApplyVolume();
            });
        }

        private static ApplyProblem? CheckSkin(SkinConfig old)
        {
            SkinConfig skin = ConfigManager.Skin;
            if (string.IsNullOrEmpty(skin.SkinName) || SkinManager.CurrentName == skin.SkinName) return null;
            return new ApplyProblem("スキン", $"{skin.SkinName} を読み込めませんでした（{SkinManager.CurrentName} を使用しています）", () =>
            {
                ConfigManager.Skin.SkinsFolder = old.SkinsFolder;
                ConfigManager.Skin.SkinName = old.SkinName;
                ConfigManager.SaveSkin();
                SkinManager.Reload();
            });
        }

        // ----- ボタン -----

        // 反映できなかったものも、選んだ値のまま保存しておく（次に起動したときにまた試す）
        private void KeepApplyProblems()
        {
            applyProblems = null;
            if (!fullScreen && savedSound != null) CopyOutput(ConfigManager.Sound, savedSound);   // 閉じるときに、もう一度聞かない
            ShowMessage("反映できなかった設定も、選択した値で保存しました（次回の起動時に再度適用します）", SuccessColor);
            CloseIfWaiting();
        }

        // 反映できなかったものだけ、［適用］する前の値に戻す
        private void RevertApplyProblems()
        {
            if (applyProblems == null) return;
            foreach (ApplyProblem problem in applyProblems) problem.Revert();
            applyProblems = null;
            // 設定画面の中のコピーも、いまの本番の設定に合わせる（戻した値が画面に出るように）
            if (savedGame != null) savedGame = ConfigManager.Copy(ConfigManager.Game);
            if (savedSound != null) savedSound = ConfigManager.Copy(ConfigManager.Sound);
            if (savedSkin != null) savedSkin = ConfigManager.Copy(ConfigManager.Skin);
            if (draftGame != null) draftGame = ConfigManager.Copy(ConfigManager.Game);
            if (draftSound != null) draftSound = ConfigManager.Copy(ConfigManager.Sound);
            if (draftSkin != null) draftSkin = ConfigManager.Copy(ConfigManager.Skin);
            ShowMessage("反映できなかった設定を元に戻しました", SuccessColor);
            CloseIfWaiting();
        }

        // ----- ［適用］していない設定の一覧（閉じるときのダイアログ用。12/21 たけらい「適応せず画面を閉じたときの処理」） -----

        private List<string> PendingChangeLines()
        {
            var lines = new List<string>();
            if (fullScreen)
            {
                if (draftGame == null || savedGame == null || draftSound == null || savedSound == null
                    || draftKey == null || savedKey == null || draftSkin == null || savedSkin == null) return lines;
                if (draftGame.WindowWidth != savedGame.WindowWidth || draftGame.WindowHeight != savedGame.WindowHeight)
                    lines.Add($"ウィンドウサイズ：{savedGame.WindowWidth}×{savedGame.WindowHeight} → {draftGame.WindowWidth}×{draftGame.WindowHeight}");
                if (draftGame.Fullscreen != savedGame.Fullscreen)
                    lines.Add($"フルスクリーン：{OnOff(savedGame.Fullscreen)} → {OnOff(draftGame.Fullscreen)}");
                if (draftGame.GraphicsBackend != savedGame.GraphicsBackend)
                    lines.Add($"描画方式：{GraphicsBackend.Name(savedGame.GraphicsBackend)} → {GraphicsBackend.Name(draftGame.GraphicsBackend)}");
                if (draftGame.WindowSystem != savedGame.WindowSystem)
                    lines.Add($"ウィンドウ・入力方式：{AppWindow.Name(savedGame.WindowSystem)} → {AppWindow.Name(draftGame.WindowSystem)}");
                int game = CountDiffs(JsonSerializer.SerializeToNode(savedGame, AppJsonContext.Default.GameConfig),
                    JsonSerializer.SerializeToNode(draftGame, AppJsonContext.Default.GameConfig), "WindowWidth", "WindowHeight", "Fullscreen", "GraphicsBackend", "WindowSystem");
                if (game > 0) lines.Add($"画面・演奏などの設定（{game}件）");

                if (draftSound.OutputType != savedSound.OutputType)
                    lines.Add($"音の出力：{AudioManager.GetTypeName(savedSound.OutputType)} → {AudioManager.GetTypeName(draftSound.OutputType)}");
                int sound = CountDiffs(JsonSerializer.SerializeToNode(savedSound, AppJsonContext.Default.SoundConfig),
                    JsonSerializer.SerializeToNode(draftSound, AppJsonContext.Default.SoundConfig), "OutputType");
                if (sound > 0) lines.Add($"音量・音の設定（{sound}件）");

                int keys = CountDiffs(JsonSerializer.SerializeToNode(savedKey, AppJsonContext.Default.KeyConfig),
                    JsonSerializer.SerializeToNode(draftKey, AppJsonContext.Default.KeyConfig));
                if (keys > 0) lines.Add($"キー設定（{keys}件）");

                if (draftSkin.SkinName != savedSkin.SkinName)
                    lines.Add($"スキン：{savedSkin.SkinName} → {draftSkin.SkinName}");
                else if (draftSkin.SkinsFolder != savedSkin.SkinsFolder) lines.Add("スキンフォルダ");
                if (draftSkin.NoteImage != savedSkin.NoteImage) lines.Add("ノーツの絵");
            }
            else
            {
                // F1：すぐ反映されるものは聞かない。［適用］が要る音の出力とスキンだけ
                //   音の出力は、このパネルで変えたときだけ。機器が無くてほかの方式で鳴っているだけなら聞かない
                //   （12/25：何も変えていないのに、閉じるたびに「BASS → BASS」と聞いていた）
                if (AudioOutputPending(ConfigManager.Sound) && (savedSound == null || !SameOutput(savedSound, ConfigManager.Sound)))
                    lines.Add($"音の出力：{AudioManager.GetTypeName(AudioManager.CurrentType)} → {AudioManager.GetTypeName(ConfigManager.Sound.OutputType)}");
                if (!InPlay && !SameSkinPath(ConfigManager.Skin.GetCurrentSkinPath(), SkinManager.CurrentPath))
                    lines.Add($"スキン：{SkinManager.CurrentName} → {ConfigManager.Skin.SkinName}");
            }
            return lines;
        }

        // 2つの設定（JSON にしたもの）で、値が違う項目の数（skip の項目は数えない）
        private static int CountDiffs(JsonNode? before, JsonNode? after, params string[] skip)
        {
            if (before is not JsonObject a || after is not JsonObject b) return 0;
            int count = 0;
            foreach (string key in a.Select(p => p.Key).Union(b.Select(p => p.Key)))
            {
                if (skip.Contains(key)) continue;
                if (!JsonNode.DeepEquals(a[key], b[key])) count++;
            }
            return count;
        }

        private static string OnOff(bool value) => value ? "オン" : "オフ";

        private static bool SameOutput(SoundConfig a, SoundConfig b) => a.OutputType == b.OutputType
            && a.BassBufferMs == b.BassBufferMs && a.WasapiBufferMs == b.WasapiBufferMs && a.AsioDevice == b.AsioDevice;

        // 音の出力の項目（方式・バッファ・ASIO の機器）だけを写す
        private static void CopyOutput(SoundConfig from, SoundConfig to)
        {
            to.OutputType = from.OutputType;
            to.BassBufferMs = from.BassBufferMs;
            to.WasapiBufferMs = from.WasapiBufferMs;
            to.AsioDevice = from.AsioDevice;
        }

        private void DrawApplyProblemsDialog()
        {
            if (applyProblems == null) return;
            Raylib.DrawRectangle(0, 0, Screen.Width, Screen.Height, new Color(0, 0, 0, 175));
            float height = 250 + applyProblems.Count * 44;
            Rectangle box = new Rectangle(460, (Screen.Height - height) / 2f, 1000, height);
            UiTheme.FillPanel(box, 20);
            SmoothShapes.Border(box, 20, 1.5f, Gui.BorderColor);

            FontManager.Draw("反映できなかった設定があります", box.X + 50, box.Y + 40, 36, ErrorColor);
            float y = box.Y + 104;
            foreach (ApplyProblem problem in applyProblems)
            {
                FontManager.Draw(FitText($"・{problem.Label}：{problem.Detail}", box.Width - 100, 24), box.X + 50, y, 24, Gui.TextColor);
                y += 44;
            }

            Rectangle keep = new Rectangle(box.X + 42, box.Y + height - 95, 440, 65);
            Rectangle revert = new Rectangle(box.X + box.Width - 482, box.Y + height - 95, 440, 65);
            if (Gui.Button(keep, "このまま保存")) KeepApplyProblems();
            else if (Gui.PrimaryButton(revert, "元に戻す")) RevertApplyProblems();
        }
    }
}
