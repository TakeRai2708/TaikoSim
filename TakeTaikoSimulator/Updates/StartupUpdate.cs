using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TakeTaikoSimulator.Updates;

internal static class StartupUpdate
{
    private const string ApplyMode = "--apply-taketaiko-update";
    private const string RestartMode = "--finish-taketaiko-update";
    private const string WorkerExe = "TakeTaikoUpdateWorker.exe";
    // 見た目を確かめるだけのモード：TakeTaiko.exe --update-ui-preview で、インストーラーと更新の画面を順に出す（何もダウンロードしない）
    private const string PreviewMode = "--update-ui-preview";

    private static void PreviewWindows()
    {
        FreeConsole();
        UpdateDialog.InstallerAppearance = true;
        UpdateDialog.InstallerFooter = ["v1.0.16", "約 34 MB", "GitHub から取得"];
        if (UpdateDialog.ChooseInstallFolder("", @"C:\Users\you\AppData\Local\Programs\TakeTaiko", false) is null) return;
        UpdateDialog.Download(async (progress, token) =>
        {
            for (long bytes = 0; bytes <= 35_000_000; bytes += 700_000)
            {
                progress(bytes);
                await Task.Delay(60, token);
            }
            return true;
        }, 35_000_000);
        UpdateDialog.InstallerStep = 2;
        UpdateDialog.Ask("インストールが完了しました", @"C:\Users\you\AppData\Local\Programs\TakeTaiko", "TakeTaiko を起動しますか？", "起動する", "閉じる", UpdateWindow.IconDone);

        UpdateDialog.InstallerAppearance = false;
        UpdateDialog.Ask("更新があります", "1.0.15 → 1.0.16", "・起動とロード明けのフェード\n・箱の開け閉めアニメ\n・曲のバーに王冠とランク", "更新する", "あとで");
        new UpdateWindow("スキンを更新しますか？", "", "はい", "いいえ", false)
        {
            Subtitle = "TaikoSim-Simple の新しいバージョンがあります",
            Icon = UpdateWindow.IconSkin,
            CheckBoxLabel = "上書きせず、ダウンロードフォルダに保存する"
        }.Show();
        UpdateDialog.Notice("スキンを保存しました", @"C:\Users\you\Downloads\TaikoSim-Simple-1.0.16.0");
        var progress = new Configs.DataPaths.ImportProgress();
        progress.SetTotal(3_000_000_000);
        UpdateDialog.Copying(Task.Run(async () =>
        {
            for (int i = 0; i < 50; i++)
            {
                progress.Stage = i < 5 ? "設定・記録をコピー中（1 / 5）" : i < 35 ? "曲をコピー中（2 / 5）" : "スキンをコピー中（3 / 5）";
                progress.Add(60_000_000);
                await Task.Delay(60);
            }
        }), progress);
    }

    internal static bool TryStartGame(string[] args, out IDisposable? applicationLock)
    {
        applicationLock = null;
        // 自動更新・インストーラーは今は Windows だけ(画面が Win32)。ほかの OS はそのまま起動する
        //   (同時に2つ起動しないための鍵は、どの OS でも同じものを使う)
        if (!OperatingSystem.IsWindows())
        {
            applicationLock = Acquire(Path.TrimEndingDirectorySeparator(Configs.DataPaths.Root), TimeSpan.Zero);
            return applicationLock is not null;
        }
        string root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        bool setup = string.Equals(Path.GetFileName(Environment.ProcessPath), "TakeTaikoSetup.exe", StringComparison.OrdinalIgnoreCase);
        bool ownsStage = false;
        string? stage = null;
        bool restart = args.Length > 0 && args[0] == RestartMode;
        bool worker = args.Length > 0 && args[0] == ApplyMode;
        bool updated = false;
        try
        {
            if (worker)
            {
                RunWorker(root, args);
                return false;
            }
            if (args.Length > 0 && args[0] == PreviewMode)
            {
                PreviewWindows();
                return false;
            }
            if (setup)
            {
                UpdateDialog.InstallerAppearance = true;
                FreeConsole();
                Install(root);
                return false;
            }

            applicationLock = Acquire(root, TimeSpan.Zero);
            if (applicationLock is null)
                return false;

            if (restart)
            {
                stage = GetRestartStage(root, args);
                RemoveStage(stage);
                stage = null;
                // 更新のあとの再起動でも、下でスキンの版を確かめる（1.0.14 → 1.0.15 の人にも新しいスキンを届けるため）
            }

            if (HasInterruptedUpdate(root))
            {
                UpdateDialog.Notice("更新の復旧が必要です",
                    "前回の更新が完了していないため、起動を中止しました。ゲームフォルダの temp 内に、バックアップが残っている場合があります。" + RepairHint);
                applicationLock.Dispose();
                applicationLock = null;
                return false;
            }
            CleanCompletedUpdates(root);

            using var settings = OpenSettings(root);
            if (settings is null)
                return true;

            var installed = UpdatePackage.ReadVersion(Path.Combine(root, UpdatePackage.GameExe));
            using var http = CreateClient();
            var feed = new UpdateFeed(http);
            GameRelease release = ReadLatest(feed, settings);
            if (release.Version <= installed)
            {
                if (release.Version == installed)
                    OfferSimpleSkin(root, feed, release);
                return true;
            }
            if (!UpdateDialog.Ask("更新があります", $"{Short(installed)} → {Short(release.Version)}", Notes(release), "更新する", "あとで"))
                return true;

            stage = CreateStage(root);
            ownsStage = true;
            Download(feed, release, stage, install: false);
            string workerPath = Path.Combine(stage, WorkerExe);
            File.Copy(Path.Combine(root, UpdatePackage.GameExe), workerPath);
            bool restartAfterUpdate = UpdateDialog.Ask("ダウンロードが完了しました", $"{Short(release.Version)} に更新します",
                "更新をダウンロードしました。更新を適用するために再起動が必要です。\n再起動しますか？", "再起動する", "閉じる", UpdateWindow.IconDone);
            using var current = Process.GetCurrentProcess();
            using var child = StartProcess(workerPath, stage, ApplyMode,
                current.Id.ToString(CultureInfo.InvariantCulture), current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                restartAfterUpdate ? "restart" : "exit");
            updated = true;
            return false;
        }
        catch (OperationCanceledException)
        {
            if (setup)
                SafeNotice("インストールを完了できませんでした", "ダウンロードの中止または通信のタイムアウトが発生しました。");
            return !setup && !worker;
        }
        catch (Exception ex) when (ExpectedError(ex))
        {
            if (setup || worker || ownsStage)
                SafeNotice(setup ? "インストールできませんでした" : "更新できませんでした",
                    ex is RollbackFailedExceptionMarker ? "一部のファイルを元に戻せませんでした。temp 内のバックアップは残してあります。" :
                    ex is InvalidDataException ? ex.Message + (setup ? "" : RepairHint) : "配布先への接続、空き容量、書き込み権限をご確認ください。");
            else
                Console.WriteLine("[更新] 更新情報を確認できませんでした。");
            return !setup && !worker;
        }
        finally
        {
            if (ownsStage && !updated && stage is not null)
                RemoveStage(stage);
            if (setup || worker || updated)
            {
                applicationLock?.Dispose();
                applicationLock = null;
            }
        }
    }

    // Simple スキンの版（skin-revision.txt）が、このゲームの版より古いときだけ聞く（11/26 たけらい）
    //   ゲームの更新とは別に、起動したときに確かめる。だから更新の作業をする古いゲームに、この処理が無くても届く
    //   はい → 今のゲームと同じ版の ZIP をもう一回ダウンロードして（署名も確かめる）、スキンだけ入れかえる
    //   はい ＋「上書きせず…」にチェック → ダウンロードフォルダーの TaikoSim-Simple-版 に保存。今のスキンはそのまま
    //   いいえ → この版ではもう聞かない（skin-revision-skipped.txt に覚える）
    private static void OfferSimpleSkin(string root, UpdateFeed feed, GameRelease release)
    {
        string skin = Path.Combine(root, "Skins", "TaikoSim-Simple");
        if (!Directory.Exists(skin) || ReadRevision(Path.Combine(skin, UpdatePackage.SkinRevisionFile)) >= UpdatePackage.SimpleSkinRevision ||
            ReadRevision(Path.Combine(skin, SkippedRevisionFile)) >= UpdatePackage.SimpleSkinRevision)
            return;

        string? stage = null;
        try
        {
            var window = new UpdateWindow("スキンを更新しますか？", "", "はい", "いいえ", false)
            {
                Subtitle = "TaikoSim-Simple の新しいバージョンがあります",
                Icon = UpdateWindow.IconSkin,
                CheckBoxLabel = "上書きせず、ダウンロードフォルダに保存する"
            };
            if (window.Show() != UpdateWindow.Accept)
            {
                RememberSkipped(skin);
                return;
            }

            stage = CreateStage(root);
            Download(feed, release, stage, install: false);
            string files = Path.Combine(stage, UpdatePackage.SkinStageFolder, "Skins", "TaikoSim-Simple");
            if (!Directory.Exists(files))
                throw new InvalidDataException("配布 ZIP にスキンが入っていません。");
            if (window.DesktopShortcut)
            {
                string target = FreeFolder(Path.Combine(DownloadsFolder(), $"TaikoSim-Simple-{release.Version}"));
                CopyFolder(files, target, overwrite: false);
                RememberSkipped(skin);
                SafeNotice("スキンを保存しました", target);
            }
            else
            {
                UpdatePackage.RejectLinks(root, "Skins/TaikoSim-Simple");
                CopyFolder(files, skin, overwrite: true);
            }
        }
        catch (Exception ex) when (ExpectedError(ex) || ex is OperationCanceledException)
        {
            SafeNotice("スキンを更新できませんでした", "ゲームはこのまま起動します。");
        }
        finally
        {
            if (stage is not null)
                RemoveStage(stage);
        }
    }

    private const string SkippedRevisionFile = "skin-revision-skipped.txt";

    // ファイルが無い・読めないときは 1（skin-revision.txt を入れる前の版）
    private static int ReadRevision(string path)
    {
        try
        {
            return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 1; }
    }

    private static void RememberSkipped(string skin)
    {
        try { File.WriteAllText(Path.Combine(skin, SkippedRevisionFile), UpdatePackage.SimpleSkinRevision.ToString(CultureInfo.InvariantCulture)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string FreeFolder(string path)
    {
        string candidate = path;
        for (int i = 2; Directory.Exists(candidate) || File.Exists(candidate); i++)
            candidate = $"{path} ({i})";
        return candidate;
    }

    private static void CopyFolder(string source, string destination, bool overwrite)
    {
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite);
        }
    }

    // Windows の「ダウンロード」フォルダー（場所を変えていてもそこを使う）
    private static string DownloadsFolder()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(ref downloads, 0, 0, out nint path) == 0)
        {
            try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(path) ?? DefaultDownloads(); }
            finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(path); }
        }
        return DefaultDownloads();
    }

    private static string DefaultDownloads() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);

    private static void Install(string setupDirectory)
    {
        using var settings = OpenSettings(setupDirectory);
        if (settings is null)
        {
            SafeNotice("配布先が設定されていません", "配布担当者から受け取った update-feed.json を、インストーラーの隣に置いてください。");
            return;
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local))
            throw new IOException("インストール先を取得できません。");
        using var http = CreateClient();
        var feed = new UpdateFeed(http);
        GameRelease release = ReadLatest(feed, settings);
        settings.Position = 0;
        byte[] installedSettings = new byte[checked((int)settings.Length)];
        settings.ReadExactly(installedSettings);
        string location = Path.Combine(local, "Programs", "TakeTaiko");
        string prompt = "";
        UpdateDialog.InstallerFooter = [$"v{Short(release.Version)}", $"約 {release.Size / 1048576.0:0} MB", "GitHub から取得"];
        bool desktopShortcut = false;
        while (UpdateDialog.ChooseInstallFolder(prompt, location, desktopShortcut) is { } selected)
        {
            desktopShortcut = selected.DesktopShortcut;
            if (!Path.IsPathFullyQualified(selected.Folder))
            {
                SafeNotice("保存先をご確認ください", "ドライブ名から始まるフォルダの場所を指定してください。");
                continue;
            }
            location = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected.Folder));
            string drive = Path.GetPathRoot(location) ?? throw new IOException("インストール先を取得できません。");
            if (location.Equals(drive, StringComparison.OrdinalIgnoreCase))
            {
                SafeNotice("保存先を選び直してください", "ドライブの直下にある空のフォルダを選んでください。");
                continue;
            }

            UpdatePackage.RejectLinks(drive, Path.GetRelativePath(drive, location).Replace('\\', '/'));
            bool repaired = false;
            using (var installLock = Acquire(location, TimeSpan.Zero))
            {
                bool hasFiles = Directory.Exists(location) && Directory.EnumerateFileSystemEntries(location).Any();
                string existingGame = Path.Combine(location, UpdatePackage.GameExe);
                // 12/21 たけらい「setupで修復みたいなのを追加して押したら直すようにする」：
                //   もう TakeTaiko が入っているフォルダーなら、プログラムだけを最新にする（自動更新と同じ入れかえ。曲・記録・設定はさわらない）
                //   チェックするのはこの Setup（新しい版）なので、古い版の自動更新が受け取れないファイル（EOS の DLL）も入れられる
                // 更新の途中で止まって exe が無くなっていても、修復できるようにする
                if (hasFiles && (File.Exists(existingGame) || HasInterruptedUpdate(location)))
                {
                    if (installLock is null)
                    {
                        SafeNotice("TakeTaiko を閉じてください", $"この TakeTaiko は起動中です。ゲームを閉じてから、もう一度選んでください。\n\n{location}");
                        continue;
                    }
                    string current;
                    try { current = "v" + Short(UpdatePackage.ReadVersion(existingGame)); }
                    catch (Exception ex) when (ExpectedError(ex)) { current = "（不明）"; }
                    if (!UpdateDialog.Ask("TakeTaiko はすでにインストールされています", location,
                            $"修復を選ぶと、ゲームのプログラムだけを最新（v{Short(release.Version)}）にします。\n曲・記録・設定はそのまま残ります。\n\n現在のバージョン：{current}",
                            "修復する", "別の場所を選ぶ", UpdateWindow.IconInfo))
                        continue;
                    Repair(feed, release, location, installedSettings);
                    repaired = true;
                }
                else if (installLock is null || hasFiles)
                {
                    SafeNotice("保存先を選び直してください", $"この TakeTaiko フォルダにはすでにファイルがあります。「参照…」で作成場所を選んでください。\n\n{location}");
                    continue;
                }
                else
                {
                    string stage = CreateStage(location);
                    bool keepStage = false;
                    try
                    {
                        Download(feed, release, stage, install: true);
                        File.WriteAllBytes(Path.Combine(stage, "expanded", UpdatePackage.FeedFile), installedSettings);
                        ApplyWithMarker(location, stage, install: true);
                    }
                    catch (RollbackFailedExceptionMarker)
                    {
                        keepStage = true;
                        throw;
                    }
                    finally
                    {
                        if (!keepStage)
                            RemoveStage(stage);
                    }
                }
            }

            CreateStartMenuShortcut(location);
            string game = Path.Combine(location, UpdatePackage.GameExe);
            string launchPrompt = "TakeTaiko を起動しますか？";
            if (desktopShortcut)
            {
                try { ShellShortcut.CreateOnDesktop(game, location); }
                catch (Exception ex) when (ExpectedError(ex))
                {
                    launchPrompt += "\n\nデスクトップのショートカットを作成できませんでした。";
                }
            }
            UpdateDialog.InstallerStep = 2;
            if (UpdateDialog.Ask(repaired ? "修復が完了しました" : "インストールが完了しました", location, launchPrompt, "起動する", "閉じる", UpdateWindow.IconDone))
            {
                try { using var started = StartProcess(game, location); }
                catch (Exception ex) when (ExpectedError(ex))
                {
                    SafeNotice("TakeTaiko を起動できませんでした", $"インストール先から TakeTaiko.exe を開いてください。\n\n{location}");
                }
            }
            return;
        }
    }

    // 12/21 たけらい「必要なファイルが見つかりません、setup.exeを起動して修復してください見たいなあんない」：
    //   自動更新が ZIP の中身で止まったとき（この版が知らないファイルが入っている版に飛んだときなど）、Setup の修復を案内する
    //   1.0.23 以前のゲームにはこの案内は無い（そちらはリリースノートに書く）
    private const string RepairHint =
        "\n\nGitHub のリリースから TakeTaikoSetup.exe をダウンロードして起動し、現在の TakeTaiko のフォルダを選んで［修復する］を押してください。曲・記録・設定はそのまま残ります。";

    // 入っている TakeTaiko を、自動更新と同じやり方（install: false）で最新にする
    //   入れかえるのは exe・DLL・フォントなどだけ。音色（HitSounds）はさわらない
    //   Simple スキンはここでは入れかえない（起動したときに OfferSimpleSkin が版を見て聞く）
    //   update-feed.json が無くなっていたら、この Setup の設定を置いておく
    private static void Repair(UpdateFeed feed, GameRelease release, string location, byte[] installedSettings)
    {
        string stage = CreateStage(location);
        bool keepStage = false;
        try
        {
            Download(feed, release, stage, install: false);
            ApplyWithMarker(location, stage, install: false);
            ClearInterrupted(location);
            string feedPath = Path.Combine(location, UpdatePackage.FeedFile);
            if (!File.Exists(feedPath))
                File.WriteAllBytes(feedPath, installedSettings);
        }
        catch (RollbackFailedExceptionMarker)
        {
            keepStage = true;
            throw;
        }
        finally
        {
            if (!keepStage)
                RemoveStage(stage);
        }
    }

    internal static string InstallLocationUnder(string parent)
    {
        for (int suffix = 1; suffix < 1000; suffix++)
        {
            string candidate = Path.Combine(parent, suffix == 1 ? "TakeTaiko" : $"TakeTaiko ({suffix})");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }
        throw new IOException("TakeTaiko フォルダを作成できる場所が見つかりません。");
    }

    private static void RunWorker(string stage, string[] args)
    {
        if (args.Length != 4 || args[3] is not ("restart" or "exit") || !IsStageName(Path.GetFileName(stage)) ||
            !string.Equals(Path.GetFileName(Environment.ProcessPath), WorkerExe, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新の起動情報が無効です。");

        var temp = Directory.GetParent(stage) ?? throw new InvalidDataException();
        if (!temp.Name.Equals("temp", StringComparison.OrdinalIgnoreCase) || temp.Parent is null)
            throw new InvalidDataException();
        string root = temp.Parent.FullName;
        UpdatePackage.RejectLinks(root, "temp/" + Path.GetFileName(stage));

        WaitForProcess(args[1], args[2]);
        using (Acquire(root, TimeSpan.FromSeconds(20)) ?? throw new IOException("ゲームが起動中です。"))
        {
            if (UpdatePackage.ReadVersion(Path.Combine(stage, "expanded", UpdatePackage.GameExe)) <=
                UpdatePackage.ReadVersion(Path.Combine(root, UpdatePackage.GameExe)))
                throw new InvalidDataException("同じバージョンか、それより新しい版がすでにあります。");
            try { ApplyWithMarker(root, stage, install: false); }
            catch (RollbackFailedExceptionMarker) { throw; }
            catch
            {
                if (!File.Exists(Path.Combine(stage, "applying")))
                    RemoveStage(stage);
                throw;
            }
            // 補助 exe は実行中に消せない。自動再起動しない場合は次回起動時に片付ける。
            if (args[3] == "exit")
            {
                File.WriteAllText(Path.Combine(stage, "completed"), "");
                return;
            }
        }
        using var current = Process.GetCurrentProcess();
        using var game = StartProcess(Path.Combine(root, UpdatePackage.GameExe), root, RestartMode, Path.GetFileName(stage),
            current.Id.ToString(CultureInfo.InvariantCulture), current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
    }

    private static void ApplyWithMarker(string root, string stage, bool install)
    {
        string marker = Path.Combine(stage, "applying");
        File.WriteAllText(marker, "TakeTaikoSimulator");
        try
        {
            UpdatePackage.Apply(root, stage, install);
        }
        catch (UpdatePackage.RollbackFailedException)
        {
            throw new RollbackFailedExceptionMarker();
        }
        catch
        {
            File.Delete(marker);
            throw;
        }
        File.Delete(marker);
    }

    // 修復で全部のファイルが新しくなったので、前に止まった更新の印を「済み」に変える（次の起動で CleanCompletedUpdates が消す）
    //   12/28：印が残ったままで、案内どおり修復しても、また「復旧が必要です」と出て起動できなかった
    internal static void ClearInterrupted(string root)
    {
        string temp = Path.Combine(root, "temp");
        if (!Directory.Exists(temp)) return;
        UpdatePackage.RejectLinks(root, "temp");
        foreach (string old in Directory.GetDirectories(temp))
        {
            string name = Path.GetFileName(old), marker = Path.Combine(old, "applying");
            if (!IsStageName(name) || !File.Exists(marker)) continue;
            UpdatePackage.RejectLinks(root, "temp/" + name);
            File.Move(marker, Path.Combine(old, "completed"), overwrite: true);
        }
    }

    internal static bool HasInterruptedUpdate(string root)
    {
        string temp = Path.Combine(root, "temp");
        if (!Directory.Exists(temp))
            return false;
        UpdatePackage.RejectLinks(root, "temp");
        return Directory.EnumerateDirectories(temp).Any(path =>
            IsStageName(Path.GetFileName(path)) && File.Exists(Path.Combine(path, "applying")));
    }

    private static void CleanCompletedUpdates(string root)
    {
        string temp = Path.Combine(root, "temp");
        if (!Directory.Exists(temp))
            return;
        foreach (string stage in Directory.GetDirectories(temp))
        {
            string name = Path.GetFileName(stage);
            if (!IsStageName(name) || !File.Exists(Path.Combine(stage, "completed")))
                continue;
            UpdatePackage.RejectLinks(root, "temp/" + name);
            RemoveStage(stage);
        }
    }

    private static string GetRestartStage(string root, string[] args)
    {
        if (args.Length != 4 || !IsStageName(args[1]))
            throw new InvalidDataException();
        string relative = "temp/" + args[1];
        UpdatePackage.RejectLinks(root, relative);
        string stage = Path.Combine(root, relative);
        WaitForProcess(args[2], args[3]);
        if (File.Exists(Path.Combine(stage, "applying")))
            throw new IOException("更新が完了していません。");
        return stage;
    }

    private static void WaitForProcess(string pid, string ticks)
    {
        if (!int.TryParse(pid, out int id) || id <= 0 || id == Environment.ProcessId ||
            !long.TryParse(ticks, out long start))
            throw new InvalidDataException();
        try
        {
            using var process = Process.GetProcessById(id);
            if (process.StartTime.ToUniversalTime().Ticks == start && !process.WaitForExit(20000))
                throw new IOException("ゲームが終了していません。");
        }
        catch (ArgumentException) { }
    }

    private static string CreateStage(string root)
    {
        UpdatePackage.RejectLinks(root, "temp");
        string temp = Path.Combine(root, "temp");
        Directory.CreateDirectory(temp);
        string stage = Path.Combine(temp, "TakeTaikoUpdate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        return stage;
    }

    private static bool IsStageName(string name) =>
        name.StartsWith("TakeTaikoUpdate-", StringComparison.Ordinal) && Guid.TryParseExact(name[16..], "N", out _);

    private static void RemoveStage(string stage)
    {
        try
        {
            Directory.Delete(stage, recursive: true);
            string temp = Path.GetDirectoryName(stage)!;
            if (!Directory.EnumerateFileSystemEntries(temp).Any())
                Directory.Delete(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static HttpClient CreateClient() =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };

    private static Stream? OpenSettings(string folder)
    {
        // 配布時に組み込んだ公開鍵と配布先を優先する。
        var embedded = typeof(StartupUpdate).Assembly.GetManifestResourceStream("TakeTaiko.UpdateFeed.json");
        string local = Path.Combine(folder, UpdatePackage.FeedFile);
        var settings = embedded ?? (File.Exists(local) ? File.OpenRead(local) : null);
        if (settings is not null && settings.Length > UpdateFeed.MetadataLimit)
        {
            settings.Dispose();
            throw new InvalidDataException("配布設定が大きすぎます。");
        }
        return settings;
    }

    private static GameRelease ReadLatest(UpdateFeed feed, Stream settings)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        return feed.CheckAsync(settings, timeout.Token).GetAwaiter().GetResult();
    }

    private static void Download(UpdateFeed feed, GameRelease release, string stage, bool install) =>
        UpdateDialog.Download(async (progress, token) =>
        {
            string zip = await feed.DownloadAsync(release, stage, progress, token);
            UpdatePackage.Extract(zip, stage, release.Version, install, token);
            return true;
        }, release.Size);

    // 1.0.15.0 → 1.0.15
    private static string Short(Version version) => $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

    private static string Notes(GameRelease release) =>
        string.IsNullOrWhiteSpace(release.Notes) ? "更新内容の記載はありません。" : release.Notes;

    private static Process StartProcess(string exe, string workingDirectory, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { WorkingDirectory = workingDirectory, UseShellExecute = false };
        foreach (string arg in args)
            start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("プログラムを起動できません。");
    }

    private static IDisposable? Acquire(string root, TimeSpan timeout)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())));
        var mutex = new Mutex(false, @"Local\TakeTaikoSimulator-" + hash);
        try
        {
            if (mutex.WaitOne(timeout))
                return new GameLock(mutex);
        }
        catch (AbandonedMutexException) { return new GameLock(mutex); }
        mutex.Dispose();
        return null;
    }

    private sealed class GameLock(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    private static void CreateStartMenuShortcut(string root)
    {
        // .url はシェルが開けるローカルの exe を指す。インターネットには接続しない。
        string menu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrEmpty(menu))
            return;
        try
        {
            var executable = new Uri(Path.Combine(root, UpdatePackage.GameExe));
            File.WriteAllText(Path.Combine(menu, "TakeTaiko.url"), "[InternetShortcut]\r\nURL=" + executable.AbsoluteUri + "\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool ExpectedError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or Win32Exception or
        CryptographicException or ArgumentException or JsonException or FormatException or InvalidOperationException or
        KeyNotFoundException or ExternalException or EntryPointNotFoundException;

    private static void SafeNotice(string title, string text)
    {
        try { UpdateDialog.Notice(title, text); }
        catch (Exception ex) when (ExpectedError(ex)) { Console.WriteLine($"{title} {text}"); }
    }

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    private sealed class RollbackFailedExceptionMarker : IOException;
}
