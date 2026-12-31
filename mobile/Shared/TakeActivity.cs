using System.Runtime.InteropServices;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;
using Android.Provider;
using Android.Util;
using Android.Views;
using ManagedBass;
using Stream = System.IO.Stream;

namespace TakeTaiko.Mobile;

// お試しアプリとゲームで共通の部分：画面の準備・120Hz・作り直しへの対応・ログを出す
public abstract class TakeActivity : NativeActivity
{
    internal const string Tag = "TakeTaiko";
    internal static string Device = "", DisplayModes = "", AudioInfo = "";
    private static TakeActivity? current;

    // ゲームの中身（ゲーム用のスレッドで呼ばれる）
    protected abstract void RunGame();
    // 起動の前に、画面のスレッドで1回だけ
    protected virtual void Prepare() { }
    // 「ログを出す」で出す文
    protected abstract string LogText();
    // raylib の窓ができたか（できる前に閉じられると、お互いに待って固まるので）
    protected abstract bool WindowReady { get; }

    protected override unsafe void OnCreate(Bundle? state)
    {
        current = this;
        Device = $"{Build.Manufacturer} {Build.Model} / Android {Build.VERSION.Release}";

        // 音の遅れに関係する、この端末の値
        if (GetSystemService(AudioService) is AudioManager audio)
            AudioInfo = $"音 {audio.GetProperty(AudioManager.PropertyOutputSampleRate)}Hz・1回 {audio.GetProperty(AudioManager.PropertyOutputFramesPerBuffer)}コマ"
                + $"・低遅延 {(PackageManager!.HasSystemFeature(PackageManager.FeatureAudioLowLatency) ? "あり" : "なし")}・プロ向け {(PackageManager.HasSystemFeature(PackageManager.FeatureAudioPro) ? "あり" : "なし")}";

        // カメラの穴の横まで使う・画面を消さない
        if (Window is Window window)
        {
            window.AddFlags(WindowManagerFlags.KeepScreenOn);
            if (window.Attributes is { } at) { at.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges; window.Attributes = at; }
        }

        VolumeControlStream = Android.Media.Stream.Music;   // 音量ボタンで、いつもゲームの音量を変える
        Prepare();
        // NativeActivity が libraylib.so を読んで動かし始める前に、ゲーム本体を登録しておく
        Java.Lang.JavaSystem.LoadLibrary("raylib");
        Native.TakeSetEntry(&Entry);
        base.OnCreate(state);
        HideBars();
        SetHighRefresh(true);
    }

    // raylib の main()。ゲーム用のスレッドで呼ばれる
    [UnmanagedCallersOnly]
    private static void Entry()
    {
        try { current!.RunGame(); }
        catch (Exception ex) { Log.Error(Tag, "止まった: " + ex); SaveLog(current!.LogText() + "\n止まった: " + ex); }
        Java.Lang.JavaSystem.Exit(0);   // C# と raylib の状態が残ったまま開き直さないように、アプリごと終わる
    }

    // いちばん速い画面モード（120Hz など）か、60Hz に近いモードを頼む。選ぶのは Android なので、結果は実測で見る
    internal static void SetHighRefresh(bool high)
    {
        if (current is not TakeActivity me) return;
        me.RunOnUiThread(() =>
        {
#pragma warning disable CA1422
            Display? display = OperatingSystem.IsAndroidVersionAtLeast(30) ? me.Display : me.WindowManager?.DefaultDisplay;
#pragma warning restore CA1422
            if (display?.GetMode() is not Display.Mode now || display.GetSupportedModes() is not { } modes || me.Window?.Attributes is not { } at) return;
            var same = modes.Where(m => m.PhysicalWidth == now.PhysicalWidth && m.PhysicalHeight == now.PhysicalHeight).ToArray();
            DisplayModes = string.Join("・", same.Select(m => $"{m.RefreshRate:0}").Distinct());
            var best = high ? same.MaxBy(m => m.RefreshRate) : same.MinBy(m => Math.Abs(m.RefreshRate - 60));
            if (best == null) return;
            at.PreferredDisplayModeId = best.ModeId;
            me.Window.Attributes = at;
        });
    }

    // ログを「ダウンロード」に保存する（Android 10 以上は、自分のファイルを置くだけなら許可はいらない）
    private static Android.Net.Uri? SaveLog(string text)
    {
        try
        {
            if (current?.ContentResolver is not { } files) return null;
            using var about = new ContentValues();
            about.Put("_display_name", $"TakeTaiko-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            about.Put("mime_type", "text/plain");
            if (files.Insert(MediaStore.Downloads.ExternalContentUri, about) is not { } uri) return null;
            using Stream? to = files.OpenOutputStream(uri);
            if (to == null) return null;
            to.Write(System.Text.Encoding.UTF8.GetBytes(text));
            return uri;
        }
        catch (Exception ex) { Log.Error(Tag, "ログを保存できない: " + ex); return null; }
    }

    // 絵（PNG のファイル）を「写真」の Pictures/TakeTaiko に入れて、元のファイルを消す。入れられたら true
    internal static bool SavePicture(string path)
    {
        try
        {
            if (current?.ContentResolver is not { } files || MediaStore.Images.Media.ExternalContentUri is not { } where) return false;
            using var about = new ContentValues();
            about.Put("_display_name", Path.GetFileName(path));
            about.Put("mime_type", "image/png");
            if (OperatingSystem.IsAndroidVersionAtLeast(29)) about.Put("relative_path", "Pictures/TakeTaiko");
            if (files.Insert(where, about) is not { } uri) return false;
            try
            {
                using Stream to = files.OpenOutputStream(uri) ?? throw new IOException("書く所を開けない");
                using FileStream from = File.OpenRead(path);
                from.CopyTo(to);
            }
            catch { files.Delete(uri, null, null); throw; }   // 途中までの絵を残さない
            File.Delete(path);
            Log.Info(Tag, "[Android] 写真に入れた");
            return true;
        }
        catch (Exception ex) { Log.Error(Tag, "写真に入れられない: " + ex); return false; }
    }

    // 動画（mp4 のファイル）を「写真」の Movies/TakeTaiko に入れて、元のファイルを消す。返すのは、あとで開くときの名前
    internal static string? SaveVideo(string path)
    {
        try
        {
            if (current?.ContentResolver is not { } files || MediaStore.Video.Media.ExternalContentUri is not { } where) return null;
            bool pending = OperatingSystem.IsAndroidVersionAtLeast(29);
            using var about = new ContentValues();
            about.Put("_display_name", Path.GetFileName(path));
            about.Put("mime_type", "video/mp4");
            if (pending) { about.Put("relative_path", "Movies/TakeTaiko"); about.Put("is_pending", 1); }   // 写し終わるまで、ほかのアプリに見せない
            if (files.Insert(where, about) is not { } uri) return null;
            try
            {
                using (Stream to = files.OpenOutputStream(uri) ?? throw new IOException("書く所を開けない"))
                using (FileStream from = File.OpenRead(path)) from.CopyTo(to, 1 << 20);
                if (pending)
                {
                    using var done = new ContentValues();
                    done.Put("is_pending", 0);
                    files.Update(uri, done, null, null);
                }
            }
            catch { files.Delete(uri, null, null); throw; }
            File.Delete(path);
            Log.Info(Tag, "[Android] 動画を写真に入れた");
            return uri.ToString();
        }
        catch (Exception ex) { Log.Error(Tag, "動画を写真に入れられない: " + ex); return null; }
    }

    // 「写真」に入れた動画を見る・ほかのアプリに送る
    internal static void OpenVideo(string name, bool share)
    {
        if (current is not TakeActivity me) return;
        me.RunOnUiThread(() =>
        {
            try
            {
                Android.Net.Uri uri = Android.Net.Uri.Parse(name)!;
                Intent open = share ? new Intent(Intent.ActionSend).SetType("video/mp4") : new Intent(Intent.ActionView).SetDataAndType(uri, "video/mp4");
                if (share) { open.PutExtra(Intent.ExtraStream, uri); open.ClipData = ClipData.NewRawUri("", uri); }
                open.AddFlags(ActivityFlags.GrantReadUriPermission);
                me.StartActivity(share ? Intent.CreateChooser(open, "動画を共有") : open);
            }
            catch (Exception ex)
            {
                Log.Error(Tag, "動画を開けない: " + ex);
                Android.Widget.Toast.MakeText(me, "動画を開けませんでした", Android.Widget.ToastLength.Short)?.Show();
            }
        });
    }

    // ログを、ダウンロードに保存・コピー・共有画面を開く。保存できたら true
    internal static bool ShareLog()
    {
        string text = current?.LogText() ?? "";
        Android.Net.Uri? uri = SaveLog(text);
        if (current is not TakeActivity me) return false;
        me.RunOnUiThread(() =>
        {
            try
            {
                if (me.GetSystemService(ClipboardService) is ClipboardManager clip) clip.PrimaryClip = ClipData.NewPlainText("TakeTaiko log", text);
                var send = new Intent(Intent.ActionSend).SetType("text/plain");
                if (uri == null) send.PutExtra(Intent.ExtraText, text);
                else { send.PutExtra(Intent.ExtraStream, uri); send.AddFlags(ActivityFlags.GrantReadUriPermission); }
                me.StartActivity(Intent.CreateChooser(send, "ログを共有"));
            }
            catch (Exception ex) { Log.Error(Tag, "共有画面を開けない: " + ex); }
        });
        return uri != null;
    }

    // 叩いたときの短い振動。頼むのに時間がかかっても演奏が遅れないように、専用のスレッドでやる
    private static readonly AutoResetEvent buzz = new(false);
    private static Thread? buzzer;
    internal static void Buzz()
    {
        if (buzzer == null)
        {
            buzzer = new Thread(BuzzLoop) { IsBackground = true, Name = "TakeBuzz" };
            buzzer.Start();
        }
        buzz.Set();
    }
    private static void BuzzLoop()
    {
        try
        {
#pragma warning disable CA1422, CS0618
            if (current?.GetSystemService(VibratorService) is not Vibrator vibrator || !vibrator.HasVibrator) { Log.Info(Tag, "[Android] 振動が無い端末"); return; }
#pragma warning restore CA1422, CS0618
            using VibrationEffect effect = VibrationEffect.CreatePredefined(VibrationEffect.EffectClick)!;
            Log.Info(Tag, "[Android] 振動を使う");
            while (true) { buzz.WaitOne(); vibrator.Vibrate(effect); }
        }
        catch (Exception ex) { Log.Error(Tag, "振動を使えない: " + ex); }
    }

    // メディアの音量（ログ用。0 なら音は出ない）
    internal static string Volume() => current?.GetSystemService(AudioService) is AudioManager audio
        ? $"スマホの音量 {audio.GetStreamVolume(Android.Media.Stream.Music)}/{audio.GetStreamMaxVolume(Android.Media.Stream.Music)}{(audio.IsStreamMute(Android.Media.Stream.Music) ? "（消音中）" : "")}"
            + $" 出口 {string.Join("・", (audio.GetDevices(GetDevicesTargets.Outputs) ?? []).Select(d => d.Type.ToString()).Distinct())}" : "";

    // 文字入力の窓を出す（日本語も入れられる）。［決定］で入れた文字、やめたら null を渡す（画面のスレッドから呼ばれる）
    internal static void AskText(string now, bool lines, Action<string?> done)
    {
        if (current is not TakeActivity me) { done(null); return; }
        me.RunOnUiThread(() =>
        {
            var box = new Android.Widget.EditText(me) { InputType = Android.Text.InputTypes.ClassText };
            if (lines) { box.InputType |= Android.Text.InputTypes.TextFlagMultiLine; box.SetMinLines(3); box.SetMaxLines(3); box.Gravity = GravityFlags.Top; }
            else box.SetSingleLine(true);
            box.Text = now;                    // 今の字。全部選んでおくので、打てば入れかわるし、カーソルを動かせば直せる
            if (lines) box.SetSelection(box.Text?.Length ?? 0); else box.SetSelectAllOnFocus(true);   // 長い文は、続きから書く
            box.ImeOptions = (Android.Views.InputMethods.ImeAction)Android.Views.InputMethods.ImeFlags.NoExtractUi | (lines ? Android.Views.InputMethods.ImeAction.None : Android.Views.InputMethods.ImeAction.Done);
            bool sent = false;
            void Send(string? text) { if (sent) return; sent = true; done(text); }
            AlertDialog? dialog = new AlertDialog.Builder(me)
                .SetTitle("文字を入力")!.SetView(box)!
                .SetPositiveButton("決定", (_, _) => Send(box.Text ?? ""))!
                .SetNegativeButton("キャンセル", (_, _) => Send(null))!.Create();
            if (dialog == null) { Send(null); return; }
            dialog.DismissEvent += (_, _) => { Send(null); me.HideBars(); };
            if (!lines) box.EditorAction += (_, e) => { Send(box.Text ?? ""); e.Handled = true; dialog.Dismiss(); };
            dialog.Window?.SetSoftInputMode(SoftInput.StateAlwaysVisible);
            dialog.Show();
            HideBars(dialog.Window);           // 窓を出している間も、下のバーを出さない
            box.RequestFocus();
        });
    }

    // 上下のバー（時計・ナビゲーションバー）を隠す。はしからなぞったときだけ、少しの間うかんで出て、自分で消える
    //   12/30 たけらい「android のシステムのナビバーが干渉する」（S25・Android 17）：新しいやり方（WindowInsetsController）でも頼む
    private void HideBars()
    {
        HideBars(Window);
        // キーボードが閉じる動きの途中だと、頼んでも出たままになることがあるので、少しあとにもう一度
        Window?.DecorView.PostDelayed(() => HideBars(Window), 600);
        // 左右のはしの「戻る」のなぞりを、ゲームの上では使わない（はしのボタンや太鼓をさわったときに、バーが出ないように）
        if (Window?.DecorView is { Width: > 0 } view)
            view.SystemGestureExclusionRects = [new Android.Graphics.Rect(0, 0, view.Width, view.Height)];
    }

    private static void HideBars(Window? window)
    {
        if (window == null) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && window.InsetsController is { } bars)
        {
            bars.SystemBarsBehavior = 2;   // BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            bars.Hide(WindowInsets.Type.SystemBars());
        }
#pragma warning disable CA1422, CS0618
        window.DecorView.SystemUiFlags = SystemUiFlags.ImmersiveSticky | SystemUiFlags.HideNavigation | SystemUiFlags.Fullscreen
            | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation | SystemUiFlags.LayoutStable;
#pragma warning restore CA1422, CS0618
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) HideBars();
    }

    // テーマが変わったときなどに、Android が画面だけを作り直すことがある。raylib は作り直しに対応していなくて、
    // 「ゲームの終わりを待つ Android」と「画面ができるのを待つ raylib」で固まる。固まる前にアプリごと終わって、開き直してもらう
    protected override void OnDestroy()
    {
        if (IsChangingConfigurations || !WindowReady)
        {
            Log.Info(Tag, "画面の作り直し：アプリごと開き直す");
            // 先に「もう一度開いて」と頼んでおく（終わるだけだと、閉じたままになる）。ユーザーが自分で閉じたときは頼まない
            if (IsChangingConfigurations && PackageManager?.GetLaunchIntentForPackage(PackageName!) is { } again)
                StartActivity(again.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTask));
            Process.KillProcess(Process.MyPid());
        }
        base.OnDestroy();
    }

    // ほかのアプリに切り替えている間は音を止める
    //   OnPause ではなく OnStop：手前に小さい窓が出ただけ（Discord の画面共有など）でも OnPause は来る。
    //   画面はまだ見えていてゲームも動いているのに、音だけ止まって、曲に合わせている譜面も止まっていた（12/31）
    protected override void OnStop() { Background(true); base.OnStop(); }
    protected override void OnStart() { base.OnStart(); Background(false); }
    protected override void OnResume() { base.OnResume(); Background(false); }
    internal static Action<bool> Background = hidden => { if (hidden) Bass.Pause(); else Bass.Start(); };
}
