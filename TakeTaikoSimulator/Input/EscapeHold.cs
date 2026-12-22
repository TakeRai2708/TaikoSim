namespace TakeTaikoSimulator.Input;

internal enum EscapeAction { None, Back, Quit }

internal sealed class EscapeHold
{
    private double? started;

    public EscapeAction Update(bool enabled, bool focused, bool pressed, bool down, double now, double seconds = 3)
    {
        if (!focused || !enabled)
        {
            started = null;
            return (!enabled || focused) && pressed ? EscapeAction.Back : EscapeAction.None;
        }

        // フォーカス復帰時に押されたままのキーでは計測を始めない。
        if (pressed) started = now;
        if (started is not double start) return EscapeAction.None;
        if (!down)
        {
            started = null;
            return EscapeAction.Back;
        }
        if (now - start < seconds) return EscapeAction.None;
        started = null;
        return EscapeAction.Quit;
    }
}
