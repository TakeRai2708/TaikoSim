using System.Text;

namespace TakeTaikoSimulator.Online;

internal sealed class RoomClient
{
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = 34 * 1024 * 1024
    };
    readonly Uri endpoint;
    public Uri Server => endpoint;
    string token = "";
    public string Id { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Mode { get; private set; } = "";
    public bool Host { get; private set; }
    public RoomClient(string address)
    {
        var uri = new Uri(address);
        if (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) throw new UriFormatException();
        endpoint = new Uri(uri, "/rooms/v1");
    }

    async Task<byte[]> Send(string op, string arg, string key, string value)
    {
        string[] fields = [op, arg, key, value];
        if (fields.Any(f => f.Any(char.IsControl))) throw new InvalidDataException();
        using var body = new StringContent(string.Join('\n', fields));
        using var response = await Http.PostAsync(endpoint, body);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync();
    }

    async Task<string> Text(string op, string arg, string key, string value = "") =>
        Encoding.UTF8.GetString(await Send(op, arg, key, value));

    public Task<string> List() => Text("list", "", "");
    public Task<string> Invite() => Text("invite", Id, token);
    public Task<string> Status() => Text("status", Id, token);
    public Task<byte[]> Download(string hash) => Send("download", Id, token, hash);
    public Task Leave() => Text("leave", Id, token);

    static string Password(string value) => SharedSong.Hash(Encoding.UTF8.GetBytes(value));

    public async Task Enter(bool create, string input, string mode, string secret)
    {
        var code = input.Trim().Split('.', 2);
        string result = create
            ? await Text("create", input.Trim(), mode, mode == "password" ? Password(secret) : "")
            : await Text("join", code[0], "", code.Length == 2 ? code[1] : Password(secret));
        var fields = result.Split('\n');
        if (fields.Length != 4 || fields[0].Length != 32 || fields[1].Length != 32) throw new InvalidDataException();
        (Id, token, Name, Mode, Host) = (fields[0], fields[1], fields[2], fields[3], create);
    }

    public async Task Upload(byte[] song)
    {
        using var content = new ByteArrayContent(song);
        content.Headers.Add("X-Room", Id);
        string info = string.Join('\n', SharedSong.Describe(song));
        content.Headers.Add("X-Song", Convert.ToBase64String(Encoding.UTF8.GetBytes(info)));
        content.Headers.Add("X-Host", token);
        using var result = await Http.PostAsync(new Uri(endpoint + "/song"), content);
        result.EnsureSuccessStatusCode();
        if (await result.Content.ReadAsStringAsync() != SharedSong.Hash(song)) throw new InvalidDataException();
    }
}
