using System.Numerics;
using Raylib_cs;
using TakeTaikoSimulator.Configs;
using TakeTaikoSimulator.Graphics;

namespace TakeTaikoSimulator.Input
{
    // キー入力の判定係(設定されたキーを見て判定する)
    public static class InputManager
    {
        // 叩く場所が押された瞬間か(登録されたキーのどれか1つでもOK)
        public static bool IsDrumPressed(DrumPart part) => IsDrumPressed(part, TakeTaikoSimulator.Scenes.LocalSession.MenuPlayer);
        //   player は「側」（0 = ひだり、1 = みぎ）。どのキーの組を叩くかは LocalSession.KeySets が決める
        public static bool IsDrumPressed(DrumPart part, int player) => IsKeySetPressed(part, TakeTaikoSimulator.Scenes.LocalSession.KeySets[player]);

        // キーの組（0 = 設定の1Pのキー、1 = 2Pのキー）を直接見る。まだ側が決まっていない人（エントリー・途中参加）用
        public static bool IsKeySetPressed(DrumPart part, int keySet)
        {
            part = (DrumPart)((int)part % 4 + keySet * 4);
            if (!ConfigManager.Key.DrumKeys.TryGetValue(part, out List<KeyboardKey>? keys)) return false;

            foreach (KeyboardKey key in keys)
            {
                if (KeyPresses.IsPressed(key)) return true;
            }
            return false;
        }

        public static bool IsKeySetDonPressed(int keySet) => IsKeySetPressed(DrumPart.LeftDon, keySet) || IsKeySetPressed(DrumPart.RightDon, keySet);

        // 演奏・演奏オプションで、押されたキーを同じプレイヤーの太鼓に割り当てる。
        internal static bool TryGetDrumPart(KeyboardKey key, int player, out DrumPart part)
        {
            int offset = TakeTaikoSimulator.Scenes.LocalSession.KeySets[player] * 4;
            for (int i = 0; i < 4; i++)
            {
                if (ConfigManager.Key.DrumKeys.TryGetValue((DrumPart)(i + offset), out List<KeyboardKey>? keys) && keys.Contains(key))
                {
                    part = (DrumPart)i;
                    return true;
                }
            }

            part = default;
            return false;
        }

        // ドン(左面か右面)が押された瞬間か
        public static bool IsDonPressed()
        {
            return IsDrumPressed(DrumPart.LeftDon) || IsDrumPressed(DrumPart.RightDon);
        }

        public static bool IsDonPressed(int player) => IsDrumPressed(DrumPart.LeftDon, player) || IsDrumPressed(DrumPart.RightDon, player);

        // カッ(左縁か右縁)が押された瞬間か
        public static bool IsKaPressed()
        {
            return IsDrumPressed(DrumPart.LeftKa) || IsDrumPressed(DrumPart.RightKa);
        }

        // システムキーが押された瞬間か(未割り当てなら常に false)
        public static bool IsSystemPressed(SystemAction action)
        {
            if (!ConfigManager.Key.SystemKeys.TryGetValue(action, out KeyboardKey key)) return false;
            if (key == KeyboardKey.Null) return false;
            return KeyPresses.IsPressed(key);
        }

        private static readonly EscapeHold escape = new();
        private static KeyboardKey previousHoldKey;
        private static bool back;

        internal static bool UpdateEscape(bool allowHold)
        {
            FastOptions? options = ConfigManager.Game.EnabledFast;
            KeyboardKey key = options?.QuitKey ?? KeyConfig.BackKey;
            bool enabled = allowHold && options?.HoldQuit == true && options.Conflict(ConfigManager.Key, key, true) == null;
            if (key != previousHoldKey)
            {
                escape.Update(false, false, false, false, 0);
                previousHoldKey = key;
            }
            bool esc = KeyPresses.IsPressed(KeyConfig.BackKey);
            EscapeAction action = escape.Update(enabled, AppWindow.IsWindowFocused(),
                enabled && KeyPresses.IsPressed(key), enabled && AppWindow.IsKeyDown(key),
                AppWindow.GetTime(), (options?.HoldTenths ?? 30) / 10.0);
            back = enabled && key == KeyConfig.BackKey ? action == EscapeAction.Back : esc;
            return action == EscapeAction.Quit;
        }

        /// <summary>Esc の長押しを数え直す（終わるのをやめて、ゲームに戻ったとき）</summary>
        internal static void ResetEscape()
        {
            escape.Update(false, false, false, false, 0);
            back = false;
        }

        public static bool IsBackPressed() => back;

        // マウスの位置(1920×1080の座標)
        public static Vector2 MousePosition => Screen.GetMousePosition();
    }
}
