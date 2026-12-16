using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;

// Private relay. Membership and invite tokens travel only in POST bodies or headers.
internal sealed class Lobby
{
    const int Limit = 34 * 1024 * 1024;
    static readonly Dictionary<string, Lobby> Rooms = new();
    static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    readonly string host = Token();
    readonly string id = Token();
    readonly string name, mode, password;
    readonly Dictionary<string, long> members = new();
    string invite = "";
    byte[]? song;
    string digest = "", info = "";

    Lobby(string name, string mode, string password)
    {
        this.name = name;
        this.mode = mode;
        this.password = password;
        members.Add(host, Environment.TickCount64);
    }

    string Summary => $"{id} {members.Count} {name}";
    string Session(string key) => $"{id}\n{key}\n{name}\n{mode}";

    static void Expire()
    {
        long now = Environment.TickCount64;
        foreach (var (id, room) in Rooms)
        {
            foreach (var (token, seen) in room.members)
                if (now - seen > 90000) room.members.Remove(token);
            if (!room.members.ContainsKey(room.host)) Rooms.Remove(id);
        }
    }

    public static void Map(WebApplication app)
    {
        app.MapPost("/rooms/v1", async (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var request = ctx.Request;
            var size = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (size != null) size.MaxRequestBodySize = 2048;
            using var reader = new StreamReader(request.Body);
            var fields = (await reader.ReadToEndAsync(ctx.RequestAborted)).Split('\n');
            if (fields.Length != 4) return Results.BadRequest();
            lock (Rooms)
            {
                Expire();
                return Handle(fields[0], fields[1], fields[2], fields[3]);
            }
        });
        app.MapPost("/rooms/v1/song", (Delegate)Upload);
    }

    static IResult Handle(string op, string arg, string key, string value)
    {
        if (op == "list")
            return Results.Text(string.Join("\n", Rooms.Values.Where(r => r.mode == "public").Select(r => r.Summary)));
        if (op == "create")
        {
            if (Rooms.Count >= 64 || arg.Trim().Length is < 1 or > 24 || arg.Any(char.IsControl)
                || key is not ("public" or "password" or "invite")
                || (key == "password" && value.Length != 64)) return Results.BadRequest();
            var created = new Lobby(arg.Trim(), key, value);
            Rooms.Add(created.id, created);
            return Results.Text(created.Session(created.host));
        }
        if (!Rooms.TryGetValue(arg, out var room)) return Results.NotFound();
        if (op == "join")
        {
            if (room.members.Count >= 8) return Results.Conflict();
            if (room.mode == "invite")
            {
                if (room.invite.Length == 0 || room.invite != value) return Results.Unauthorized();
                room.invite = "";
            }
            if (room.mode == "password" && room.password != value) return Results.Unauthorized();
            string token = Token();
            room.members.Add(token, Environment.TickCount64);
            return Results.Text(room.Session(token));
        }
        if (!room.members.ContainsKey(key)) return Results.Unauthorized();
        room.members[key] = Environment.TickCount64;
        switch (op)
        {
            case "invite" when key == room.host && room.mode == "invite":
                room.invite = Token();
                return Results.Text(room.id + "." + room.invite);
            case "status": return Results.Text($"{room.members.Count}\n{room.digest}\n{room.info}");
            case "download" when room.song != null && value == room.digest: return Results.Bytes(room.song);
            case "leave":
                room.members.Remove(key);
                if (room.host == key) Rooms.Remove(arg);
                return Results.Ok();
            default: return Results.BadRequest();
        }
    }

    static readonly SemaphoreSlim UploadSlot = new(1);
    static async Task<IResult> Upload(HttpContext ctx)
    {
        var request = ctx.Request;
        if (request.ContentLength is null or <= 0 or > Limit) return Results.BadRequest();
        string info = request.Headers["X-Song"].ToString();
        if (info.Length is 0 or > 1024) return Results.BadRequest();
        string id = request.Headers["X-Room"].ToString();
        string token = request.Headers["X-Host"].ToString();
        if (!UploadSlot.Wait(0)) return Results.Conflict();
        try
        {
            lock (Rooms)
            {
                Expire();
                if (!Rooms.TryGetValue(id, out var room) || room.host != token) return Results.Unauthorized();
                if (Rooms.Values.Where(r => r.id != id).Sum(r => r.song?.Length ?? 0) + request.ContentLength > 128 * 1024 * 1024)
                    return Results.Conflict();
            }
            var size = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (size != null) size.MaxRequestBodySize = Limit;
            var data = new byte[request.ContentLength.Value];
            await request.Body.ReadExactlyAsync(data, ctx.RequestAborted);
            string hash = Convert.ToHexString(SHA256.HashData(data));
            lock (Rooms)
            {
                if (!Rooms.TryGetValue(id, out var room)) return Results.NotFound();
                room.song = data;
                room.info = info;
                room.digest = hash;
                return Results.Text(hash);
            }
        }
        finally { UploadSlot.Release(); }
    }
}
