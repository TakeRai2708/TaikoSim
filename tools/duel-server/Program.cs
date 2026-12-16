var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 256);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
var app = builder.Build();
var rooms = new Dictionary<string, Room>();
long sweep = 0;

// Plain text keeps the Windows Native AOT client independent of reflection.
app.MapPost("/duel/v1", async (HttpRequest request) =>
{
    using var reader = new StreamReader(request.Body);
    var fields = (await reader.ReadToEndAsync(request.HttpContext.RequestAborted)).Split(' ');
    if (fields.Length != 6 || fields.Take(3).Any(x => x.Length != 64 || !x.All(char.IsAsciiHexDigit))
        || !long.TryParse(fields[4], out long score) || score < 0
        || fields[5] is not ("play" or "done" or "leave")) return Results.BadRequest();
    lock (rooms)
    {
        long now = Environment.TickCount64;
        if (now >= sweep)
        {
            foreach (var (id, old) in rooms)
                if (old.Expired(now)) rooms.Remove(id);
            sweep = now + 1000;
        }

        string key = fields[0], player = fields[1], chart = fields[2], match = fields[3];
        if (rooms.TryGetValue(key, out var room) && room.Expired(now))
        {
            rooms.Remove(key);
            room = null;
        }
        if (match == "-")
        {
            if (fields[5] != "play" || score != 0) return Results.BadRequest();
            if (room == null)
            {
                if (rooms.Count >= 512) return Results.Text("full");
                rooms[key] = room = new Room(chart, now);
            }
            if (room.Chart != chart) return Results.Text("different");
            if (!room.Players.ContainsKey(player))
            {
                if (room.Players.Count == 2) return Results.Text("full");
                room.Players.Add(player, new Player(now));
                if (room.Players.Count == 2) room.Start = now + 3000;
            }
        }
        if (room == null || (match != "-" && room.Id != match)
            || !room.Players.TryGetValue(player, out var me)) return Results.Text("gone");

        if (fields[5] == "leave" && !me.Done)
        {
            rooms.Remove(key);
            return Results.Text("gone");
        }
        if (now < room.Start && (score != 0 || fields[5] == "done")) return Results.BadRequest();
        me.Seen = now;
        if (!me.Done)
        {
            me.Score = score;
            me.Done = fields[5] == "done";
        }
        var other = room.Players.Values.FirstOrDefault(p => p != me);
        if (other == null) return Results.Text($"{room.Id} wait");
        if (other.Done && me.Done) room.End ??= now;
        return Results.Text($"{room.Id} {room.Start - now} {other.Score} {(other.Done ? 1 : 0)}");
    }
});
Lobby.Map(app);
app.Run();

sealed class Player(long now)
{
    public long Seen = now, Score;
    public bool Done;
}

sealed class Room(string chart, long created)
{
    public readonly string Chart = chart, Id = Guid.NewGuid().ToString("N");
    public readonly Dictionary<string, Player> Players = new();
    public long Start = long.MaxValue;
    public long? End;
    public bool Expired(long now) => End.HasValue ? now - End.Value > 5000 :
        now - created > (Players.Count == 1 ? 120000 : 3600000)
        || Players.Values.Any(p => !p.Done && now - p.Seen > 8000);
}
