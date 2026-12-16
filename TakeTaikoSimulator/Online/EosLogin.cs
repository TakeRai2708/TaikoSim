#if TAKE_EOS
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using Epic.OnlineServices.Platform;
#endif

namespace TakeTaikoSimulator.Online;

// EOS callbacks run during Tick on the game thread. Do not log options or tokens.
internal static class EosLogin
{
    public static string Status { get; private set; } = "";

#if TAKE_EOS
    static PlatformInterface? platform;
    static bool initialized;
    static long deadline;
    static int attempt;

    static void Finish(string message)
    {
        deadline = 0;
        attempt++;
        Status = message;
    }

    static bool Prepare()
    {
        if (platform != null) return true;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TakeTaiko");
        string path = Path.Combine(folder, "eos.txt");
        Directory.CreateDirectory(folder);
        if (!File.Exists(path))
        {
            using var output = new StreamWriter(new FileStream(path, FileMode.CreateNew));
            output.WriteLine("ProductId=\nSandboxId=\nDeploymentId=\nClientId=\nClientSecret=");
        }
        var values = File.ReadLines(path).Select(s => s.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
        string[] keys = ["ProductId", "SandboxId", "DeploymentId", "ClientId", "ClientSecret"];
        foreach (string key in keys)
            if (string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)))
            {
                Status = $@"%LOCALAPPDATA%\TakeTaiko\eos.txt に {key} を設定してください";
                return false;
            }

        if (!initialized)
        {
            var init = new InitializeOptions { ProductName = "TakeTaiko", ProductVersion = "1.0" };
            var result = PlatformInterface.Initialize(ref init);
            if (result != Result.Success)
            {
                Status = $"EOS 初期化失敗　{result}";
                return false;
            }
            initialized = true;
        }
        var options = new Options
        {
            ProductId = values["ProductId"], SandboxId = values["SandboxId"],
            DeploymentId = values["DeploymentId"],
            ClientCredentials = new ClientCredentials
            {
                ClientId = values["ClientId"], ClientSecret = values["ClientSecret"]
            },
            Flags = PlatformFlags.DisableOverlay
        };
        platform = PlatformInterface.Create(ref options);
        if (platform == null) Status = "EOS 起動失敗　設定を確認してください";
        return platform != null;
    }
#endif

    public static void Start()
    {
#if TAKE_EOS
        if (deadline != 0) return;
        try
        {
            if (!Prepare()) return;
            var connect = platform!.GetConnectInterface();
            int current = ++attempt;
            deadline = Environment.TickCount64 + 45000;
            Status = "EOS 端末IDを確認中…";
            var device = new CreateDeviceIdOptions { DeviceModel = "Windows PC" };
            connect.CreateDeviceId(ref device, null, (ref CreateDeviceIdCallbackInfo created) =>
            {
                if (current != attempt) return;
                if (created.ResultCode != Result.Success && created.ResultCode != Result.DuplicateNotAllowed)
                {
                    Finish($"EOS 端末ID作成失敗　{created.ResultCode}");
                    return;
                }
                Status = "EOS ログイン中…";
                var login = new LoginOptions
                {
                    Credentials = new Credentials { Type = ExternalCredentialType.DeviceidAccessToken },
                    UserLoginInfo = new UserLoginInfo { DisplayName = "TakeTaiko" }
                };
                connect.Login(ref login, null, (ref LoginCallbackInfo logged) =>
                {
                    if (current != attempt) return;
                    if (logged.ResultCode != Result.InvalidUser || logged.ContinuanceToken == null)
                    {
                        Finish(logged.ResultCode == Result.Success ? "EOS ログイン成功" : $"EOS ログイン失敗　{logged.ResultCode}");
                        return;
                    }
                    Status = "EOS ゲスト作成中…";
                    var user = new CreateUserOptions { ContinuanceToken = logged.ContinuanceToken };
                    connect.CreateUser(ref user, null, (ref CreateUserCallbackInfo registered) =>
                    {
                        if (current == attempt)
                            Finish(registered.ResultCode == Result.Success ? "EOS ゲスト作成・ログイン成功" : $"EOS ゲスト作成失敗　{registered.ResultCode}");
                    });
                });
            });
        }
        catch (Exception e) { Finish($"EOS 起動エラー　{e.GetType().Name}"); }
#else
        Status = "EOS SDK を配置してリビルドしてください";
#endif
    }

    public static void Tick()
    {
#if TAKE_EOS
        if (platform == null) return;
        try
        {
            platform.Tick();
            if (deadline != 0 && Environment.TickCount64 >= deadline) Finish("EOS 接続タイムアウト");
        }
        catch (Exception e)
        {
            Finish($"EOS 通信エラー　{e.GetType().Name}");
            Shutdown();
        }
#endif
    }

    public static void Shutdown()
    {
#if TAKE_EOS
        attempt++;
        deadline = 0;
        platform?.Release();
        platform = null;
        if (initialized) PlatformInterface.Shutdown();
        initialized = false;
#endif
    }
}
