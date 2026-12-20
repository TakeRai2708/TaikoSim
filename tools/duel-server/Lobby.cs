using Microsoft.AspNetCore.Http.Features;
using TakeTaikoSimulator.Online;

// Private relay. Membership and invite tokens travel only in POST bodies or headers.
//   12/16：ルームの処理の本体はゲームと同じ RoomCore（TakeTaikoSimulator/Online/RoomCore.cs）。ここは HTTP との橋渡しだけ
internal static class Lobby
{
    static readonly RoomCore Core = new();

    static IResult Result(RoomCore.Reply reply) => reply.Status == 200
        ? Results.Bytes(reply.Body, "text/plain; charset=utf-8")
        : Results.StatusCode(reply.Status);

    public static void Map(WebApplication app)
    {
        app.MapPost("/rooms/v1", async (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var size = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (size != null) size.MaxRequestBodySize = 2048;
            using var reader = new StreamReader(ctx.Request.Body);
            var fields = (await reader.ReadToEndAsync(ctx.RequestAborted)).Split('\n');
            if (fields.Length != 4) return Results.BadRequest();
            var reply = Core.Handle(fields[0], fields[1], fields[2], fields[3]);
            // 曲のダウンロードだけはバイト列そのまま。ほかは文字
            return reply.Status == 200 && fields[0] == "download"
                ? Results.Bytes(reply.Body) : Result(reply);
        });
        app.MapPost("/rooms/v1/song", (Delegate)Upload);
    }

    static readonly SemaphoreSlim UploadSlot = new(1);
    static async Task<IResult> Upload(HttpContext ctx)
    {
        var request = ctx.Request;
        if (request.ContentLength is null or <= 0 or > RoomCore.SongLimit) return Results.BadRequest();
        string info = request.Headers["X-Song"].ToString();
        if (info.Length is 0 or > 1024) return Results.BadRequest();
        string id = request.Headers["X-Room"].ToString();
        string token = request.Headers["X-Host"].ToString();
        if (!UploadSlot.Wait(0)) return Results.Conflict();
        try
        {
            int check = Core.CheckUpload(id, token, request.ContentLength.Value);
            if (check != 200) return Results.StatusCode(check);
            var size = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (size != null) size.MaxRequestBodySize = RoomCore.SongLimit;
            var data = new byte[request.ContentLength.Value];
            await request.Body.ReadExactlyAsync(data, ctx.RequestAborted);
            return Result(Core.Upload(id, token, info, data));
        }
        finally { UploadSlot.Release(); }
    }
}
