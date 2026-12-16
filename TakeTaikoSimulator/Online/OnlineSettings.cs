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

    public static string Relay()
    {
        var settings = Read(false, out bool bundled);
        if (settings.TryGetValue("RelayUrl", out string? url)) return url;
        if (bundled) throw new InvalidOperationException();
        // Compatibility with the original developer setup. Never distribute its passphrase.
        return File.ReadLines(Path.Combine(AppContext.BaseDirectory, "online.txt")).First().Trim();
    }
}
