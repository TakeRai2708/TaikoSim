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
    static bool loggedIn;
    static long deadline;
    static int attempt;
    // 12/16：Tick でエラーになって終了処理（Shutdown）をしたあとは、同じ起動の中では初期化し直せない
    //   （SDK 1.20.1.3 の説明：Initialize は1回だけ。Shutdown のあとに SDK を呼ぶと動作は保証されない）。再起動を案内する
    static bool halted;

    static void Finish(string message, bool success = false)
    {
        loggedIn = success;
        deadline = 0;
        attempt++;
        Status = message;
    }

    static bool Prepare()
    {
        if (platform != null) return true;
        var values = OnlineSettings.Read(true, out bool bundled);
        string[] keys = ["ProductId", "SandboxId", "DeploymentId", "ClientId", "ClientSecret"];
        foreach (string key in keys)
            if (string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)))
            {
                Status = bundled ? "EOS の配布設定に不足があります" : $@"%LOCALAPPDATA%\TakeTaiko\eos.txt に {key} を設定してください";
                return false;
            }

        AotMarshalling.Keep();   // 配布版（AOT）で、受け取るデータを読めるように（tools/eos/AotMarshalling.cs。12/24）
        if (!initialized)
        {
            var init = new InitializeOptions { ProductName = "TakeTaiko", ProductVersion = "1.0" };
            var result = PlatformInterface.Initialize(ref init);
            if (result != Result.Success)
            {
                Status = $"EOS を初期化できませんでした　{result}";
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
        if (platform == null)
        {
            Status = "EOS を起動できませんでした。設定をご確認ください";
            return false;
        }
        // ログインには期限がある。切れる少し前に知らせが来るので、同じ端末IDでログインし直す（長く遊んでもルームが切れないように）
        var connect = platform.GetConnectInterface();
        var expiration = new AddNotifyAuthExpirationOptions();
        connect.AddNotifyAuthExpiration(ref expiration, null, (ref AuthExpirationCallbackInfo _) => Refresh(connect));
        var changed = new AddNotifyLoginStatusChangedOptions();
        connect.AddNotifyLoginStatusChanged(ref changed, null, (ref LoginStatusChangedCallbackInfo info) =>
        {
            if (info.CurrentStatus == LoginStatus.NotLoggedIn && loggedIn) Lost();
        });
        return true;
    }

    static LoginOptions DeviceLogin() => new()
    {
        Credentials = new Credentials { Type = ExternalCredentialType.DeviceidAccessToken },
        UserLoginInfo = new UserLoginInfo { DisplayName = "TakeTaiko" }
    };

    static void Refresh(ConnectInterface connect)
    {
        var login = DeviceLogin();
        connect.Login(ref login, null, (ref LoginCallbackInfo logged) =>
        {
            if (logged.ResultCode != Result.Success && loggedIn) Lost();
        });
    }

    // ルームの通信（P2P）と、公開ルームの一覧
    static void OpenRooms(ProductUserId user)
    {
        EosPacketChannel.Open(platform!, user);
        EosRoomBoard.Open(platform!, user);
    }

    static void Lost() => Finish("EOS からログアウトしました。「EOSに再接続」を押してください");
#endif

    // ログインが済んでいるか（ルームの画面が、つながったときに気づくため）
    public static bool LoggedIn
    {
        get
        {
#if TAKE_EOS
            return loggedIn;
#else
            return false;
#endif
        }
    }

    // この版に EOS が入っているか（入っていなければ、オンライン画面に EOS の文を出さない。12/16）
    public static bool Available
    {
        get
        {
#if TAKE_EOS
            return true;
#else
            return false;
#endif
        }
    }

    public static bool CanRetry
    {
        get
        {
#if TAKE_EOS
            return !loggedIn && deadline == 0 && !halted;
#else
            return false;
#endif
        }
    }

    public static void Start()
    {
#if TAKE_EOS
        if (loggedIn || deadline != 0) return;
        if (halted)
        {
            Status = "EOS でエラーが発生しました。利用するにはゲームを再起動してください";
            return;
        }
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
                    Finish($"EOS 端末IDを作成できませんでした　{created.ResultCode}");
                    return;
                }
                Status = "EOS ログイン中…";
                var login = DeviceLogin();
                connect.Login(ref login, null, (ref LoginCallbackInfo logged) =>
                {
                    if (current != attempt) return;
                    if (logged.ResultCode != Result.InvalidUser || logged.ContinuanceToken == null)
                    {
                        // ログインできたら、ルーム用の P2P を開く（Online/EosPacketChannel.cs）
                        if (logged.ResultCode == Result.Success) OpenRooms(logged.LocalUserId);
                        Finish(logged.ResultCode == Result.Success ? "EOS にログインしました" : $"EOS にログインできませんでした　{logged.ResultCode}", logged.ResultCode == Result.Success);
                        return;
                    }
                    Status = "EOS ゲスト作成中…";
                    var user = new CreateUserOptions { ContinuanceToken = logged.ContinuanceToken };
                    connect.CreateUser(ref user, null, (ref CreateUserCallbackInfo registered) =>
                    {
                        if (current == attempt && registered.ResultCode == Result.Success)
                            OpenRooms(registered.LocalUserId);
                        if (current == attempt)
                            Finish(registered.ResultCode == Result.Success ? "EOS にゲストとしてログインしました" : $"EOS ゲストを作成できませんでした　{registered.ResultCode}", registered.ResultCode == Result.Success);
                    });
                });
            });
        }
        catch (Exception e) { Finish($"EOS 起動エラー　{e.GetType().Name}"); }
#else
        // EOS なしの版では何も出さない（ルーム・対戦は EOS なしで使える）
        Status = "";
#endif
    }

    public static void Tick()
    {
#if TAKE_EOS
        if (platform == null) return;
        try
        {
            platform.Tick();
            EosPacketChannel.Instance?.Tick();
            EosRoomBoard.Instance?.Tick();
            if (deadline != 0 && Environment.TickCount64 >= deadline) Finish("EOS への接続がタイムアウトしました");
        }
        catch (Exception e)
        {
            Finish($"EOS 通信エラー（{e.GetType().Name}）。利用するにはゲームを再起動してください");
            Shutdown();
            halted = true;
        }
#endif
    }

    public static void Shutdown()
    {
#if TAKE_EOS
        attempt++;
        deadline = 0;
        loggedIn = false;
        EosRoomBoard.Instance?.Close();
        EosPacketChannel.Instance?.Close();
        platform?.Release();
        platform = null;
        if (initialized) PlatformInterface.Shutdown();
        initialized = false;
#endif
    }
}
