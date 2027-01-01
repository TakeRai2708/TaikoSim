using Raylib_cs;

namespace TakeTaikoSimulator.Configs;

// 親スイッチを切っても、詳細設定はそのまま残す。時間は 0.1 秒単位。
public sealed class FastOptions
{
    public bool SkipTransitions { get; set; } = true;
    // 「ランダムにえらぶ」を、ドンで止める（そのとき見えていた曲に決まる。12/23）
    public bool RandomStop { get; set; } = true;
    // 一時停止から戻るときの 3・2・1 を省く（1/2 たけらい「ドパガキ用演奏escから戻るとき秒数がある」）
    public bool InstantResume { get; set; } = true;
    public bool Retry { get; set; } = true;
    public KeyboardKey RetryKey { get; set; } = KeyboardKey.F2;
    public bool QuickBoot { get; set; }
    public bool InstantPreview { get; set; } = true;
    public bool AutoReturn { get; set; }
    public int ReturnTenths { get; set; } = 10;
    public bool SameCourse { get; set; }
    public bool MuteGuidance { get; set; }
    public bool HoldQuit { get; set; } = true;
    public KeyboardKey QuitKey { get; set; } = KeyConfig.BackKey;
    public int HoldTenths { get; set; } = 30;

    public void Fix()
    {
        ReturnTenths = Math.Clamp(ReturnTenths, 1, 100);
        HoldTenths = Math.Clamp(HoldTenths, 10, 100);
        if (!Enum.IsDefined(RetryKey) || RetryKey == KeyboardKey.Null) RetryKey = KeyboardKey.F2;
        if (!Enum.IsDefined(QuitKey) || QuitKey == KeyboardKey.Null) QuitKey = KeyConfig.BackKey;
    }

    // キープリセットをあとから切り替えた場合も、通常の割り当てを優先する。
    public string? Conflict(KeyConfig keys, KeyboardKey key, bool quit)
    {
        if (key is KeyboardKey.Null or KeyboardKey.Enter or KeyboardKey.KpEnter or KeyboardKey.Tab)
            return "決定・操作用のキー";
        if (quit && key == KeyConfig.BackKey) return null;
        if (key == (quit ? RetryKey : QuitKey)) return quit ? "即リトライ" : "長押し終了";
        // F2 のクイックオプションはリザルトでは使わない。
        if (!quit && key == KeyboardKey.F2 && keys.SystemKeys.GetValueOrDefault(SystemAction.QuickOption) == key
            && !keys.DrumKeys.Values.Any(list => list.Contains(key))) return null;
        return keys.FindOwner(key);
    }
}
