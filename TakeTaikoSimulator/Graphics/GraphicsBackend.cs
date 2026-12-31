using System.Reflection;
using System.Runtime.InteropServices;
using Raylib_cs;

namespace TakeTaikoSimulator.Graphics
{
    // 描画方式（設定の「描画方式」）
    //   OpenGL    … 今までどおり。Raylib-cs についてくる raylib.dll（OpenGL 3.3）
    //   DirectX11 … ANGLE で OpenGL ES 3.0 を DirectX 11 に変換して出す
    //   Vulkan    … ANGLE で OpenGL ES 3.0 を Vulkan に変換して出す
    //   ※ DirectX 12 は ANGLE に無いので選べない（ANGLE の出し先は D3D9 / D3D11 / OpenGL / Vulkan / Metal）
    public enum GraphicsBackendType
    {
        OpenGL = 0,
        DirectX11 = 1,
        Vulkan = 2,
    }

    // 起動したときに、どの raylib を使うかを決める係。
    //   ANGLE のときは、自分でビルドした raylib_angle.dll（raylib 6.0 を OpenGL ES 3.0 でビルドしたもの。tools/angle-build）を
    //   raylib.dll の代わりに読ませる。exe の横に libEGL.dll・libGLESv2.dll（ANGLE。Electron 43.10.0 から）が要る。
    //   1回のプロセスでは raylib を入れ替えられないので、変えたら再起動。
    public static class GraphicsBackend
    {
        public const string AngleRaylibFile = "raylib_angle.dll";
        private static readonly string[] AngleFiles = { AngleRaylibFile, "libEGL.dll", "libGLESv2.dll" };

        // 前の起動が「ANGLE で窓を出す前後」で止まったかを見る印（最初の1枚を出せたら消す）
        private static string MarkerPath => Configs.DataPaths.Data("Config", "GraphicsStarting.txt");

        /// <summary>今回の起動で実際に使っている描画方式</summary>
        public static GraphicsBackendType Active { get; private set; } = GraphicsBackendType.OpenGL;
        public static bool IsAngle => Active != GraphicsBackendType.OpenGL;

        /// <summary>今回 OpenGL にもどした理由（無ければ null）。設定画面に出す</summary>
        public static string? FallbackReason { get; private set; }

        // 窓を作れなかったときに、もう一度 OpenGL で起動し直す。そのとき理由を次の起動へ渡すファイル
        private static string NotePath => Configs.DataPaths.Data("Config", "GraphicsFallback.txt");

        // GLFW の ANGLE の出し先の番号（glfw3.h の GLFW_ANGLE_PLATFORM_TYPE_*）
        private const int GlfwAngleD3D11 = 0x00037005;
        private const int GlfwAngleVulkan = 0x00037007;

        [DllImport("raylib_angle", EntryPoint = "TakeTaikoSetAnglePlatform")]
        private static extern void SetAnglePlatform(int glfwAnglePlatformType);

        /// <summary>
        /// Raylib を初めて呼ぶ前に1回だけ呼ぶ。wanted が使えなければ OpenGL にする。
        /// 前の起動が ANGLE で止まっていたら、今回は OpenGL で起動する（もう一度選べば ANGLE に戻る）
        /// </summary>
        public static void Select(GraphicsBackendType wanted)
        {
            Active = GraphicsBackendType.OpenGL;
            bool worker = Video.VideoWorker.Active;   // 裏で動画を作る方は、本体の「起動の印」に触らない
            try
            {
                // 前の起動が「窓を作れなかったので OpenGL で起動し直した」なら、その理由を設定画面に出す
                if (!worker && File.Exists(NotePath)) { FallbackReason = File.ReadAllText(NotePath).Trim(); File.Delete(NotePath); }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            if (FallbackReason != null) Console.WriteLine($"[Graphics] {FallbackReason}");
            if (wanted == GraphicsBackendType.OpenGL) { DeleteMarker(); Console.WriteLine("[Graphics] OpenGL で起動します"); return; }
            if (!OperatingSystem.IsWindows()) { FallbackReason = "Windows 以外の環境のため、OpenGL で起動しました"; return; }

            if (!worker && File.Exists(MarkerPath))
            {
                // 前回、窓を出して最初の1枚を描く前に落ちた（または固まった）
                DeleteMarker();
                // 設定も OpenGL にもどす（そのままだと、次の起動でまた落ちて、OpenGL と交互になる）
                Configs.ConfigManager.Game.GraphicsBackend = GraphicsBackendType.OpenGL;
                Configs.ConfigManager.SaveAll();
                FallbackReason = $"前回 {Name(wanted)} で起動できなかったため、OpenGL に戻しました";
                Console.WriteLine($"[Graphics] {FallbackReason}");
                return;
            }
            string? missing = AngleFiles.FirstOrDefault(f => !File.Exists(Path.Combine(AppContext.BaseDirectory, f)));
            if (missing != null)
            {
                FallbackReason = $"{missing} が見つからないため、OpenGL で起動しました";
                Console.WriteLine($"[Graphics] {FallbackReason}");
                return;
            }

            try
            {
                // Raylib-cs の "raylib" を、raylib_angle.dll に読みかえる
                NativeLibrary.SetDllImportResolver(typeof(Raylib).Assembly, ResolveRaylib);
                SetAnglePlatform(wanted == GraphicsBackendType.Vulkan ? GlfwAngleVulkan : GlfwAngleD3D11);
                Active = wanted;
                WriteMarker(wanted);
                Console.WriteLine($"[Graphics] {Name(wanted)}（ANGLE）で起動します");
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is BadImageFormatException || ex is InvalidOperationException)
            {
                FallbackReason = $"ANGLE を読み込めなかったため、OpenGL で起動しました（{ex.GetType().Name}）";
                Console.WriteLine($"[Graphics] {FallbackReason}: {ex.Message}");
                Active = GraphicsBackendType.OpenGL;
            }
        }

        [DllImport("libGLESv2", EntryPoint = "glGetString")]
        private static extern IntPtr GlGetString(int name);
        private const int GlRenderer = 0x1F01;
        private const int GlVersion = 0x1F02;
        private static bool broken;

        /// <summary>
        /// InitWindow のすぐ後に呼ぶ。ANGLE の描き先がちゃんと使えるかを確かめて、ログに出す。
        /// 名前が取れない（ANGLE の文脈が無い）ときは、起動できた印を残して、次の起動を OpenGL にする
        /// （11/22：raylib_angle.dll が opengl32.dll にもつながっていて、真っ黒なのに動き続けた。こういうのを拾う）
        /// </summary>
        public static void CheckAfterInit()
        {
            if (!IsAngle) return;
            IntPtr renderer = IntPtr.Zero;
            try { renderer = GlGetString(GlRenderer); }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) { }
            if (renderer == IntPtr.Zero)
            {
                broken = true;
                Console.WriteLine($"[Graphics] {Name(Active)}（ANGLE）の画面が使えません。次の起動は OpenGL にします");
                return;
            }
            Console.WriteLine($"[Graphics] {Marshal.PtrToStringAnsi(renderer)}");
            // GL_RENDERER には版が含まれない場合がある。実際のコンテキストから取得する。
            string? version = Marshal.PtrToStringAnsi(GlGetString(GlVersion));
            Console.WriteLine($"[Graphics] {Name(Active)} GL_VERSION = {version ?? "取得できません"}");
        }

        /// <summary>
        /// InitWindow で窓を作れなかったとき（raylib は落ちずに、すぐ終わる）。ANGLE なら設定を OpenGL にもどして true を返す。
        /// 呼んだ側は、終わったあとにもう一度起動する（11/22：Vulkan で起動すると黒い画面が一瞬出て終わるだけだった）
        /// </summary>
        public static bool FallBackAfterWindowFailure()
        {
            if (!IsAngle) return false;
            FallBackForNextStart($"{Name(Active)} で画面を作成できなかったため、OpenGL に戻しました");
            DeleteMarker();
            return true;
        }

        /// <summary>
        /// ANGLE（DirectX 11 / Vulkan）で問題が見つかったとき、次の起動から OpenGL にする（今の起動はそのまま続ける）。
        /// 理由は次の起動の設定画面に出る。1回の起動で1回だけ。OpenGL のときは何もしない
        /// </summary>
        public static void FallBackForNextStart(string reason)
        {
            if (!IsAngle || fellBack || Video.VideoWorker.Active) return;
            fellBack = true;
            Console.WriteLine($"[Graphics] {reason}");
            Configs.ConfigManager.Game.GraphicsBackend = GraphicsBackendType.OpenGL;
            Configs.ConfigManager.SaveAll();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(NotePath)!);
                File.WriteAllText(NotePath, reason);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
        private static bool fellBack;

        // 12/9：友達の PC（RTX 4060 Ti）で、DirectX 11 のときだけ起動中に「応答なし」になった（OpenGL では出ない）。
        //   Windows は、ウィンドウが約5秒メッセージを受け取らないと「応答なし」にする。
        //   ウィンドウを作り始めてから最初の1枚を出すまでが5秒をこえたら、次の起動は OpenGL にする
        private const double SlowFirstFrameMs = 5000.0;
        private static long windowStartedAt;

        /// <summary>InitWindow を呼ぶ直前に呼ぶ（最初の1枚までの時間を測るため）</summary>
        public static void WindowCreating() => windowStartedAt = System.Diagnostics.Stopwatch.GetTimestamp();

        /// <summary>最初の1枚を画面に出せたら呼ぶ（起動できた印を消す。最初の1枚までの時間をログに出す）</summary>
        public static void FirstFrameShown()
        {
            if (!broken) DeleteMarker();
            if (windowStartedAt == 0) return;
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(windowStartedAt).TotalMilliseconds;
            Console.WriteLine($"[起動] ウィンドウを作り始めてから最初の画面まで {ms:0} ms（{Name(Active)}）");
            if (ms > SlowFirstFrameMs)
                FallBackForNextStart($"{Name(Active)} で最初の画面を表示するまでに {ms / 1000.0:0.0} 秒かかったため、次回の起動から OpenGL に切り替えます");
        }

        /// <summary>シェーダー（#version 330 で書いたもの）を、今の描画方式で読める形にする</summary>
        public static string Glsl(string fragment) => !IsAngle && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS() ? fragment
            : fragment.Replace("#version 330", "#version 300 es\nprecision highp float;");

        public static string Name(GraphicsBackendType type) => type switch
        {
            GraphicsBackendType.DirectX11 => "DirectX 11",
            GraphicsBackendType.Vulkan => "Vulkan",
            _ => "OpenGL",
        };

        private static IntPtr ResolveRaylib(string name, Assembly assembly, DllImportSearchPath? path)
        {
            if (name != "raylib") return IntPtr.Zero;
            return NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, AngleRaylibFile));
        }

        private static void WriteMarker(GraphicsBackendType type)
        {
            if (Video.VideoWorker.Active) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath)!);
                File.WriteAllText(MarkerPath, $"{type} {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        private static void DeleteMarker()
        {
            if (Video.VideoWorker.Active) return;
            try { if (File.Exists(MarkerPath)) File.Delete(MarkerPath); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}
