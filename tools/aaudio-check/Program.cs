// Android の音の出口（AAudioEngine）が、こわれても自分で直るか（12/31：Discord の画面共有で、譜面と音が止まった）
//   曲の時計（OutputClock）が本当の時間と同じ速さで進めば、譜面も進む
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using TakeAudio;

const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
typeof(AAudioEngine).GetProperty("AllowAnyOs", All)!.SetValue(null, true);
NativeLibrary.SetDllImportResolver(typeof(AAudioEngine).Assembly, (name, _, _) =>
    name == "aaudio" ? NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "libaaudio.so")) : IntPtr.Zero);
IntPtr fake = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "libaaudio.so"));
var Break = Marshal.GetDelegateForFunctionPointer<Action1>(NativeLibrary.GetExport(fake, "fake_break"));
var Next = Marshal.GetDelegateForFunctionPointer<Action1>(NativeLibrary.GetExport(fake, "fake_next"));
var Opened = Marshal.GetDelegateForFunctionPointer<Func0>(NativeLibrary.GetExport(fake, "fake_opened"));
var Shared = Marshal.GetDelegateForFunctionPointer<Func0>(NativeLibrary.GetExport(fake, "fake_shared"));

int bad = 0;
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}"); if (!ok) bad++; }

var engine = new AAudioEngine();
var stop = new CancellationTokenSource();
var thread = new Thread(() => { try { engine.Run(stop.Token); } catch (OperationCanceledException) { } }) { IsBackground = true };
thread.Start();
if (!engine.Ready.Wait(3000)) { Console.WriteLine("FAIL 始まらない"); return 1; }
var clockField = typeof(OutputEngine).GetField("outputClock", All)!;
double Heard()
{
    var clock = (OutputClock)clockField.GetValue(engine)!;
    clock.TryRead(out var r);
    ulong now = SongClock.NowQpc100ns();
    return r.PlayedFrames / 48.0 + Math.Min(10, now > r.Qpc100ns ? (now - r.Qpc100ns) / 10000.0 : 0);
}
// wait 秒おいてから2秒間、時計が本当の時間とどれだけずれるか（ms）
double Drift(double wait)
{
    Thread.Sleep((int)(wait * 1000));
    double from = Heard(); var watch = Stopwatch.StartNew(); double worst = 0;
    while (watch.Elapsed.TotalSeconds < 2) { Thread.Sleep(20); worst = Math.Max(worst, Math.Abs(Heard() - from - watch.Elapsed.TotalMilliseconds)); }
    return worst;
}

double d = Drift(0.3);
Check(d < 15, $"ふつう：時計のずれ {d:0.0}ms");
int before = Opened();
Break(1);
d = Drift(0.4);
Check(d < 25, $"位置が進まなくなっても、時計は進む：ずれ {d:0.0}ms");
Thread.Sleep(800);
Check(Opened() == before + 1, $"そのままなら開き直す（{engine.Reopened}回）");
d = Drift(0.3);
Check(d < 15, $"開き直したあと：ずれ {d:0.0}ms");

Break(2);
Thread.Sleep(1300);
Check(Opened() == before + 2, "音を取りに来なくなったら、開き直す");
Check(Shared() >= 1, "続けてこわれたら、独り占めをやめて共有で開く");
d = Drift(0.2);
Check(d < 15, $"そのあと：ずれ {d:0.0}ms");

Break(3);
Thread.Sleep(500);
Check(Opened() == before + 3, "使えなくなったと言われたら、すぐ開き直す");

int count = Opened();
engine.Pause();
double held = Heard();
Thread.Sleep(1500);
Check(Opened() == count && Math.Abs(Heard() - held) < 15, "裏にいる間は、止まったまま待つ");
engine.Resume();
Thread.Sleep(250);
Check(Opened() == count + 1, "裏から戻ったら、開き直す");
d = Drift(0.1);
Check(d < 15, $"戻ったあと：ずれ {d:0.0}ms");
engine.Resume();
Thread.Sleep(400);
Check(Opened() == count + 1, "もう動いているときは、何もしない");
Thread.Sleep(11000);
int calm = Opened();
Check(calm == count + 1, "ふつうに動いている間は、開き直さない");

// 開き直しても、ずっと位置が進まない端末（音が何度も切れないように、2回であきらめる）
Next(1); Break(1);
Thread.Sleep(7000);
Check(Opened() == calm + 2, $"何度開き直しても位置が進まないなら、2回でやめる（{Opened() - calm}回）");
d = Drift(5);
Check(d < 25 && Opened() == calm + 2, $"そのままでも、時計は進む：ずれ {d:0.0}ms");
Next(0);
stop.Cancel();
Check(thread.Join(2000), "終われる");
Console.WriteLine(bad == 0 ? "全部PASS" : $"FAIL {bad}個");
return bad;

delegate void Action1(int mode);
delegate int Func0();
