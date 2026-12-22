namespace TakeTaikoSimulator.Online;

// ボタンと Esc で押した時間は合算しない。短い Esc だけが通常の戻る操作になる。
internal sealed class RoomLeaveHold
{
    internal enum Action { None, Back, Leave }
    internal const double Seconds = 1.5;
    private double? start;
    private bool keyboard;
    public float Progress { get; private set; }

    public void Begin(double now, bool byKey)
    {
        if (start != null) return;
        keyboard = byKey;
        start = now;
    }

    public void Cancel()
    {
        start = null;
        Progress = 0;
    }

    public Action Update(double now, bool allowed, bool keyDown, bool mouseHeld)
    {
        if (start is not double since) return Action.None;
        if (!allowed) { Cancel(); return Action.None; }
        if (!(keyboard ? keyDown : mouseHeld))
        {
            Cancel();
            return keyboard ? Action.Back : Action.None;
        }
        double elapsed = now - since;
        if (elapsed < Seconds)
        {
            Progress = (float)Math.Clamp(elapsed / Seconds, 0, 1);
            return Action.None;
        }
        Cancel();
        return Action.Leave;
    }
}
