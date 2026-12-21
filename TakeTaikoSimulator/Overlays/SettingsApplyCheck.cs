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
        }

        // ----- それぞれの確かめ -----

        private static ApplyProblem? CheckWindow(GameConfig old)
        {
            GameConfig game = ConfigManager.Game;
            if (game.Fullscreen)
            {
                if (Raylib.IsWindowFullscreen()) return null;
                return new ApplyProblem("全画面", "全画面にできませんでした（ウィンドウのままです）", () => RevertWindow(old));
            }
            int monitor = Raylib.GetCurrentMonitor();
            // モニターと同じ大きさ以上は、わざとモニターにぴったり重ねている（Screen.ApplyWindowMode）。失敗ではない
            if (game.WindowWidth >= Raylib.GetMonitorWidth(monitor) && game.WindowHeight >= Raylib.GetMonitorHeight(monitor)) return null;
            int width = Raylib.GetScreenWidth(), height = Raylib.GetScreenHeight();
            if (width == game.WindowWidth && height == game.WindowHeight) return null;
            return new ApplyProblem("ウィンドウの大きさ",
                $"{game.WindowWidth}×{game.WindowHeight} → {width}×{height}（画面に入りきらないため）", () => RevertWindow(old));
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
            string now = AudioManager.IsAvailable ? $"{AudioManager.GetTypeName(AudioManager.CurrentType)} で鳴らしています" : "音を鳴らせていません";
            return new ApplyProblem("音の出力", $"{AudioManager.GetTypeName(sound.OutputType)} を使えませんでした（{now}）", () =>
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
            return new ApplyProblem("スキン", $"{skin.SkinName} を読み込めませんでした（{SkinManager.CurrentName} を使っています）", () =>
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
            ShowMessage("反映できなかった設定も、選んだ値のまま保存しました（次の起動でもう一度試します）", SuccessColor);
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
