namespace TakeTaikoSimulator.Online;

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

    // ルームに使う通信（12/16 B）。eos.txt に RoomBackend=eos と書くと EOS の P2P（作った人の PC がホスト）。それ以外は中継サーバー
    //   EOS の P2P は作りかけ（-p:EnableEosRooms=true でビルドしたときだけ入る。tools/eos/ROOMS-ON-EOS.md）
    public static IRoomConnector Connector()
    {
        var settings = Read(false, out _);
        if (settings.TryGetValue("RoomBackend", out string? backend) && backend.Equals("eos", StringComparison.OrdinalIgnoreCase))
        {
#if TAKE_EOS_ROOMS
            return new PacketRoomConnector(EosPacketChannel.Instance
                ?? throw new InvalidOperationException("EOS にログインしてから使ってください"));
#else
            throw new InvalidOperationException("この版には EOS のルームが入っていません");
#endif
        }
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
