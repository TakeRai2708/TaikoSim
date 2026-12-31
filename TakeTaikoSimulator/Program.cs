using System.Text;

namespace TakeTaikoSimulator
{
    internal class Program
    {
        // Windowsの「フォルダの選択」画面を使うのに必要
        [STAThread]
        static void Main(string[] args)
        {
            // 本体が裏で動かす、動画だけを作る TakeTaiko（Video/VideoWorker.cs）。更新の確認や、2つ起動しないための鍵より先に分かれる
            if (args.Length > 0 && args[0] == Video.VideoWorker.Mode)
            {
                Environment.ExitCode = Video.VideoWorker.Run(args);
                return;
            }
            if (!Updates.StartupUpdate.TryStartGame(args, out var applicationLock))
                return;
            using var gameLock = applicationLock;
            Start();
        }

        // ゲームの起動（Android 版は、更新の確認をとばしてここから始める）
        internal static void Start()
        {
            // 予想していないエラーで落ちるとき、理由をログに残す
            Diagnostics.CrashLog.Install();

            // データは exe の横に置く。旧保存先からは必要なフォルダーだけ引き継ぐ。
            if (!Platform.MobileHost.Active) Configs.DataPaths.Prepare();

            // 黒い画面(コンソール)に出す内容を、ファイルにも残す
            StartLogFile();
            Configs.DataPaths.WriteBundled(Configs.DataPaths.Root);   // macOS は .app の中に書けないので、データの場所へ

            // ゲームを起動する(中身は Game.cs)
            new Game().Run();
        }

        // exe の横の Logs フォルダに、今回のログのファイルを作る
        private static void StartLogFile()
        {
            try
            {
                // Logs\TaikoSimLog_日付_時間\System\TaikoSim.log（古い起動のフォルダは Diagnostics/LogPaths.cs が片付ける）
                Diagnostics.LogPaths.Tidy();
                string path = Path.Combine(Diagnostics.LogPaths.Folder(Diagnostics.LogPaths.SystemKind), "TaikoSim.log");
                StreamWriter file = new StreamWriter(path, false, new UTF8Encoding(true)) { AutoFlush = true };

                // Console.WriteLine の行き先を「黒い画面とファイルの両方」にする
                Console.SetOut(TextWriter.Synchronized(new TeeWriter(Console.Out, file)));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"[Log] ログのファイルを作れませんでした: {ex.Message}");
            }
        }

        // 書いた文字を2か所に同じように書く係
        private sealed class TeeWriter : TextWriter
        {
            private readonly TextWriter first;
            private readonly TextWriter second;

            public TeeWriter(TextWriter first, TextWriter second)
            {
                this.first = first;
                this.second = second;
            }

            public override Encoding Encoding => Encoding.UTF8;

            public override void Write(char value)
            {
                first.Write(value);
                ToFile(() => second.Write(value));
            }

            // ログを書けない（ディスクがいっぱい・ログの場所が外れた）だけで、ゲームを落とさない
            private bool broken;
            private void ToFile(Action write)
            {
                if (broken) return;
                try { write(); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { broken = true; }
            }

            public override void Write(string? value)
            {
                first.Write(value);
                ToFile(() => second.Write(value));
            }

            public override void WriteLine(string? value)
            {
                first.WriteLine(value);
                ToFile(() => second.WriteLine(value));
                Diagnostics.DebugLog.ConsoleLine(value); // デバッグ記録の events.csv にも「ログ」として残す
            }

            public override void Flush()
            {
                first.Flush();
                ToFile(second.Flush);
            }
        }
    }
}
