namespace TakeTaikoSimulator.Input;

// WindowsKeyCapture が使う名前だけ（記録はしない）
public sealed class InputDiagnostics { public void RecordWindowsEvent(long frame, double gameMs, WindowsKeyEvent item) { } }
