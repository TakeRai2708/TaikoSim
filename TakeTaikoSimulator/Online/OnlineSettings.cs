namespace TakeTaikoSimulator.Online;

// EOS のログインがまだ済んでいない（済んだら使える）
internal sealed class EosNotReadyException : InvalidOperationException;

internal static class OnlineSettings
{
    const string Resource = "TakeTaiko.EosClient";
    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TakeTaiko");

    public static Dictionary<string, string> Read(bool createTemplate, out bool bundled)
    {
        using var embedded = typeof(OnlineSettings).Assembly.GetManifestResourceStream(Resource);
        bundled = embedded != null;
        string text = "";
        if (embedded != null)
        {
            using var reader = new StreamReader(embedded);
            text = reader.ReadToEnd();
        }
        else
        {
            string path = Path.Combine(Folder, "eos.txt");
            if (File.Exists(path)) text = File.ReadAllText(path);
            else if (createTemplate)
            {
                Directory.CreateDirectory(Folder);
                using var output = new StreamWriter(new FileStream(path, FileMode.CreateNew));
                output.WriteLine("ProductId=\nSandboxId=\nDeploymentId=\nClientId=\nClientSecret=");
            }
        }
        return text.Split('\n').Select(s => s.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
    }

    // ルームに EOS の P2P（作った人の PC がホスト。サーバーなし）を使うか（12/17）
    //   eos.txt の RoomBackend（eos / relay）で決める。書いてなければ、中継サーバーの設定が無いときに EOS を使う
    public static bool UsesEos(Dictionary<string, string> settings, bool bundled)
    {
        if (!EosLogin.Available) return false;
        if (settings.TryGetValue("RoomBackend", out string? backend)) return backend.Equals("eos", StringComparison.OrdinalIgnoreCase);
        return !settings.ContainsKey("RelayUrl") && (bundled || !File.Exists(Path.Combine(AppContext.BaseDirectory, "online.txt")));
    }

    public static IRoomConnector Connector()
    {
        var settings = Read(false, out bool bundled);
#if TAKE_EOS
        if (UsesEos(settings, bundled))
            return new PacketRoomConnector(EosPacketChannel.Instance ?? throw new EosNotReadyException(), EosRoomBoard.Instance);
#endif
        return new HttpRoomConnector(Relay());
    }

    public static string Relay()
    {
        var settings = Read(false, out bool bundled);
        if (settings.TryGetValue("RelayUrl", out string? url)) return url;
        if (bundled) throw new InvalidOperationException();
        // Compatibility with the original developer setup. Never distribute its passphrase.
        return File.ReadLines(Path.Combine(AppContext.BaseDirectory, "online.txt")).First().Trim();
    }
}
