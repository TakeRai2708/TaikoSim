using TakeTaikoSimulator.Online;
using System.Net;

var server = args.FirstOrDefault() ?? "http://127.0.0.1:5189";
RoomClient Client() => new(server);
static void Check(bool ok)
{
    if (!ok) throw new Exception("Assertion failed");
}
static async Task Denied(Task request, HttpStatusCode status = HttpStatusCode.Unauthorized)
{
    try { await request; }
    catch (HttpRequestException e) when (e.StatusCode == status) { return; }
    throw new Exception("Access should have been denied");
}

foreach (string mode in new[] { "public", "password", "invite" })
{
    var host = Client();
    var guest = Client();
    await host.Enter(true, "テスト ルーム", mode, "ひみつ");
    Check((await guest.List()).Contains(host.Id) == (mode == "public"));
    if (mode != "public") await Denied(guest.Enter(false, host.Id, "", "wrong"));
    var code = mode == "invite" ? await host.Invite() : host.Id;
    await guest.Enter(false, code, "", "ひみつ");
    if (mode == "invite") await Denied(Client().Enter(false, code, "", ""));
    Check(guest.Name == host.Name && guest.Mode == mode);
    if (mode == "public")
    {
        for (int i = 2; i < 8; i++) await Client().Enter(false, code, "", "");
        await Denied(Client().Enter(false, code, "", ""), HttpStatusCode.Conflict);
        Check((await host.Status()).StartsWith("8\n"));
    }
    var root = Directory.CreateTempSubdirectory();
    try
    {
        string songs = Path.Combine(root.FullName, "Songs");
        string tja = Path.Combine(root.FullName, "sample.tja");
        File.WriteAllText(tja, "TITLE:Test\nWAVE:music.wav\nBPM:120\n#START\n1,\n#END");
        File.WriteAllBytes(Path.Combine(root.FullName, "music.wav"), "RIFF0000WAVE"u8.ToArray());
        var pack = SharedSong.Pack(tja, "アニメ");
        await Denied(guest.Upload(pack));
        await host.Upload(pack);
        var state = (await guest.Status()).Split('\n');
        var hash = state[1];
        var info = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(state[2])).Split('\n');
        Check(info[3] == "アニメ　Test" && !SharedSong.Owned([], info));
        var received = await guest.Download(hash);
        Check(received.SequenceEqual(pack));
        if (mode == "public")
        {
            Directory.CreateDirectory(Path.Combine(songs, "02"));
            File.WriteAllText(Path.Combine(songs, "02/box.def"), "#GENRE:アニメ");
        }
        Check(SharedSong.Save(songs, [], received, hash));
        var existing = Directory.GetFiles(songs, "*.tja", SearchOption.AllDirectories);
        Check(SharedSong.Owned(existing, info));
        Check(existing.Length == 1 && !SharedSong.Save(songs, existing, received, hash));
        Check(File.ReadAllBytes(existing[0]).SequenceEqual(File.ReadAllBytes(tja)));
        var category = Directory.GetParent(existing[0])!.Parent!;
        Check(File.ReadAllText(Path.Combine(category.FullName, "box.def")).Contains("#GENRE:アニメ"));
        if (mode == "public") Check(category.Name == "02");
        received[^1] ^= 1;
        try { SharedSong.Save(songs, [], received, hash); throw new Exception("tamper"); }
        catch (InvalidDataException) { }
        File.WriteAllText(tja, "WAVE:../music.wav");
        try { SharedSong.Pack(tja, "アニメ"); throw new Exception("path"); }
        catch (InvalidDataException) { }
    }
    finally { root.Delete(true); }
    await host.Leave();
    await Denied(guest.Status(), HttpStatusCode.NotFound);
    Console.WriteLine($"PASS: {mode}, admission, transfer, categorization, duplicate and tamper checks");
}
