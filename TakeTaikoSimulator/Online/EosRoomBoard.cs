#if TAKE_EOS
using Epic.OnlineServices;
using Epic.OnlineServices.Lobby;
using Epic.OnlineServices.Platform;

namespace TakeTaikoSimulator.Online;

// 公開ルームの一覧（12/24）：EOS の Lobby に、公開ルームの1行（RoomCore の list と同じ）だけを載せる
//   ・Lobby は掲示板としてだけ使う。人は Lobby には入らない（入るのは、今までどおりホストの PC へ P2P で）
//   ・ルームID の宛先は、載っている文字ではなく Lobby の持ち主の ID を使う（ほかの人になりすませないように）
//   ・EOS の SDK は画面のスレッドからだけ呼ぶので、頼みごとは Tick で順番に進める
internal sealed class EosRoomBoard : IRoomBoard
{
    public static EosRoomBoard? Instance { get; private set; }

    const string Bucket = "TakeTaiko:rooms:1", Key = "ROOM";
    const long LookMs = 1000, UpdateGapMs = 4000, RetryMs = 15000, FindLimitMs = 12000;

    readonly LobbyInterface lobby;
    readonly ProductUserId local;
    readonly string self;
    volatile Func<string>? hosting;
    volatile TaskCompletionSource<(string, string)[]>? wantFind;
    TaskCompletionSource<(string, string)[]>? finding;
    LobbySearch? search;
    long nextLook, nextWrite, findUntil;
    string wanted = "", written = "";
    Utf8String? lobbyId;
    bool busy, closed;

    public string Problem { get; private set; } = "";

    public static void Open(PlatformInterface platform, ProductUserId localUser)
    {
        if (Instance?.self == localUser.ToString()) return;
        Instance?.Close();
        Instance = new EosRoomBoard(platform.GetLobbyInterface(), localUser);
    }

    EosRoomBoard(LobbyInterface lobby, ProductUserId localUser) => (this.lobby, local, self) = (lobby, localUser, localUser.ToString());

    public void Host(Func<string>? line) => hosting = line;

    public Task<(string Owner, string Line)[]> Find()
    {
        var request = new TaskCompletionSource<(string, string)[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        // 前の問い合わせがまだ始まっていなければ、それは取り消して新しいほうだけ聞く
        Interlocked.Exchange(ref wantFind, request)?.TrySetCanceled();
        return request.Task;
    }

    public void Tick()
    {
        long now = Environment.TickCount64;
        TickFind(now);
        if (busy || now < nextLook) return;
        nextLook = now + LookMs;
        wanted = hosting?.Invoke() ?? "";
        if (now < nextWrite) return;
        if (lobbyId == null) { if (wanted.Length > 0) Create(); }
        else if (wanted.Length == 0) Destroy();
        else if (wanted != written) Write();
    }

    // 終わりの知らせを受け取ったとき。うまくいかなければ、少し待ってからやり直す
    void Done(Result result, string what)
    {
        busy = false;
        nextWrite = Environment.TickCount64 + (result == Result.Success ? UpdateGapMs : RetryMs);
        Problem = result == Result.Success ? "" : $"公開ルームの一覧：{what}（{result}）";
    }

    void Create()
    {
        busy = true;
        var options = new CreateLobbyOptions
        {
            LocalUserId = local, MaxLobbyMembers = 2, PermissionLevel = LobbyPermissionLevel.Publicadvertised,
            BucketId = Bucket, DisableHostMigration = true,
        };
        lobby.CreateLobby(ref options, null!, (ref CreateLobbyCallbackInfo info) =>
        {
            Done(info.ResultCode, "ルームを掲載できませんでした");
            if (info.ResultCode != Result.Success) return;
            (lobbyId, written) = (info.LobbyId, "");
            nextWrite = 0;   // すぐに中身を書く。待っている間に解散していたら、次の Tick で消す
        });
    }

    void Write()
    {
        string line = wanted;
        var options = new UpdateLobbyModificationOptions { LocalUserId = local, LobbyId = lobbyId! };
        Result result = lobby.UpdateLobbyModification(ref options, out LobbyModification change);
        if (result != Result.Success) { Failed(result); return; }
        try
        {
            var attribute = new LobbyModificationAddAttributeOptions
            {
                Attribute = new AttributeData { Key = Key, Value = line }, Visibility = LobbyAttributeVisibility.Public,
            };
            result = change.AddAttribute(ref attribute);
            if (result != Result.Success) { Failed(result); return; }
            busy = true;
            var update = new UpdateLobbyOptions { LobbyModificationHandle = change };
            lobby.UpdateLobby(ref update, null!, (ref UpdateLobbyCallbackInfo info) =>
            {
                // 変わっていない（NoChange）は、載っているのと同じ
                bool ok = info.ResultCode is Result.Success or Result.NoChange;
                Done(ok ? Result.Success : info.ResultCode, "ルームを掲載できませんでした");
                if (ok) written = line;
                else if (info.ResultCode == Result.NotFound) lobbyId = null;   // 消えていた：作り直す
            });
        }
        finally { change.Release(); }
        void Failed(Result why) { Done(why, "ルームを掲載できませんでした"); if (why == Result.NotFound) lobbyId = null; }
    }

    void Destroy()
    {
        busy = true;
        var options = new DestroyLobbyOptions { LocalUserId = local, LobbyId = lobbyId! };
        lobby.DestroyLobby(ref options, null!, (ref DestroyLobbyCallbackInfo info) =>
        {
            bool gone = info.ResultCode is Result.Success or Result.NotFound;
            Done(gone ? Result.Success : info.ResultCode, "ルームの掲載が残っています");
            if (gone) (lobbyId, written, nextWrite) = (null, "", 0);
        });
    }

    void TickFind(long now)
    {
        if (finding != null)
        {
            if (now >= findUntil) EndFind(null, "時間切れ");
            return;
        }
        if (Interlocked.Exchange(ref wantFind, null) is not { } request) return;
        finding = request;
        findUntil = now + FindLimitMs;
        var options = new CreateLobbySearchOptions { MaxResults = 50 };
        Result result = lobby.CreateLobbySearch(ref options, out LobbySearch made);
        if (result != Result.Success) { EndFind(null, result.ToString()); return; }
        search = made;
        var bucket = new LobbySearchSetParameterOptions
        {
            Parameter = new AttributeData { Key = LobbyInterface.SEARCH_BUCKET_ID, Value = Bucket }, ComparisonOp = ComparisonOp.Equal,
        };
        result = made.SetParameter(ref bucket);
        if (result != Result.Success) { EndFind(null, result.ToString()); return; }
        var find = new LobbySearchFindOptions { LocalUserId = local };
        made.Find(ref find, null!, (ref LobbySearchFindCallbackInfo info) =>
        {
            if (closed || !ReferenceEquals(search, made)) return;   // もう時間切れで片付けた
            // ここは EOS から呼ばれるので、例外を外へ出すとゲームごと落ちる（12/24 の 1.1.0）。一覧が出ないだけにする
            try
            {
                // 1つも無いときは NotFound が返る
                if (info.ResultCode is Result.Success or Result.NotFound) EndFind(info.ResultCode == Result.Success ? Collect(made) : [], "");
                else EndFind(null, info.ResultCode.ToString());
            }
            catch (Exception e)
            {
                Console.WriteLine($"[EOS] 公開ルームの一覧を読めませんでした: {e}");
                EndFind(null, e.GetType().Name);
            }
        });
    }

    static (string, string)[] Collect(LobbySearch found)
    {
        var rooms = new List<(string, string)>();
        var count = new LobbySearchGetSearchResultCountOptions();
        uint total = found.GetSearchResultCount(ref count);
        for (uint i = 0; i < total; i++)
        {
            var at = new LobbySearchCopySearchResultByIndexOptions { LobbyIndex = i };
            if (found.CopySearchResultByIndex(ref at, out LobbyDetails details) != Result.Success) continue;
            try
            {
                var infoOptions = new LobbyDetailsCopyInfoOptions();
                var key = new LobbyDetailsCopyAttributeByKeyOptions { AttrKey = Key };
                if (details.CopyInfo(ref infoOptions, out LobbyDetailsInfo? info) != Result.Success || info?.LobbyOwnerUserId is not { } owner) continue;
                if (details.CopyAttributeByKey(ref key, out Epic.OnlineServices.Lobby.Attribute? attribute) != Result.Success) continue;
                if (attribute?.Data?.Value.AsUtf8 is { } line) rooms.Add((owner.ToString(), line.ToString()));
            }
            finally { details.Release(); }
        }
        return rooms.ToArray();
    }

    void EndFind((string, string)[]? rooms, string why)
    {
        search?.Release();
        search = null;
        var request = finding;
        finding = null;
        if (rooms != null) request?.TrySetResult(rooms);
        else request?.TrySetException(new HttpRequestException("公開ルームの一覧：" + why));
    }

    public void Close()
    {
        closed = true;
        EndFind(null, "終了");
        // 載せたままゲームを閉じても、つながりが切れると EOS が消す（DisableHostMigration）
        if (lobbyId != null && !busy) Destroy();
        if (Instance == this) Instance = null;
    }
}
#endif
