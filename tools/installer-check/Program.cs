using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using TakeTaikoSimulator.Updates;

var work = Directory.CreateTempSubdirectory("taketaiko-installer-check-");
try
{
    string game = typeof(UpdatePackage).Assembly.Location;
    Version version = UpdatePackage.ReadVersion(game);
    string zipFile = Path.Combine(work.FullName, "game.zip");
    using (var zip = ZipFile.Open(zipFile, ZipArchiveMode.Create))
    {
        zip.CreateEntryFromFile(game, UpdatePackage.GameExe);
        zip.CreateEntry("bass.dll");
        zip.CreateEntry("raylib.dll");
        zip.CreateEntry("Assets/Fonts/NotoSansJP-Regular.ttf");
    }

    using RSA key = RSA.Create(2048);
    byte[] settings = JsonSerializer.SerializeToUtf8Bytes(new
    {
        manifestUrl = "https://updates.example.invalid/latest.json",
        publicKeyPem = key.ExportSubjectPublicKeyInfoPem()
    });
    byte[] archive = File.ReadAllBytes(zipFile);
    byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = 1,
        product = "TakeTaikoSimulator/win-x64",
        version = version.ToString(4),
        downloadUrl = "https://updates.example.invalid/game.zip",
        size = archive.Length,
        sha256 = Convert.ToHexString(SHA256.HashData(archive)),
        expiresUtc = DateTimeOffset.UtcNow.AddHours(1)
    });
    byte[] signedManifest = JsonSerializer.SerializeToUtf8Bytes(new
    {
        payload,
        signature = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)
    });
    using var http = new HttpClient(new TestFeed(signedManifest, archive));
    var feed = new UpdateFeed(http);

    string fresh = Install("public", game);
    Check(File.Exists(Path.Combine(fresh, UpdatePackage.GameExe)) &&
        !File.Exists(Path.Combine(fresh, UpdatePackage.FeedFile)), "同じ組み込み版は外部JSONなしでインストール");

    string differentSetup = Path.Combine(work.FullName, "different-setup.exe");
    byte[] different = File.ReadAllBytes(game);
    different[^1] ^= 1;
    File.WriteAllBytes(differentSetup, different);
    Check(SavedSettings(Install("different", differentSetup)), "同じ長さで中身が異なるSetupはJSONを保存");
    Check(SavedSettings(Install("missing", Path.Combine(work.FullName, "missing-setup.exe"))),
        "Setupを比較できない場合はJSONを保存");
    string legacy = Install("legacy", null);
    Check(SavedSettings(legacy), "外部設定・非公開・招待で使用する従来の引き継ぎは元のバイト列を保存");

    // 既存利用者と同じように、保存済みの外部JSONで次の署名付き配布を取得し、既存の更新処理を通す。
    string legacyFeed = Path.Combine(legacy, UpdatePackage.FeedFile);
    GameRelease next = await feed.CheckAsync(legacyFeed, CancellationToken.None);
    Check(next.Version == version, "既存の外部JSONで従来形式の署名付きマニフェストを検証");
    string stage = Directory.CreateDirectory(Path.Combine(work.FullName, "upgrade-stage")).FullName;
    string verifiedZip = await feed.DownloadAsync(next, stage, _ => { }, CancellationToken.None);
    UpdatePackage.Extract(verifiedZip, stage, next.Version, install: false, CancellationToken.None);
    File.WriteAllText(Path.Combine(legacy, "user-settings.json"), "keep");
    UpdatePackage.Apply(legacy, stage, install: false);
    Check(SavedSettings(legacy) && File.ReadAllText(Path.Combine(legacy, "user-settings.json")) == "keep",
        "既存の更新処理は外部JSONとユーザー設定を保持");

    string Install(string name, string? setupWithPublicFeed)
    {
        string root = Directory.CreateDirectory(Path.Combine(work.FullName, name)).FullName;
        string stage = Directory.CreateDirectory(Path.Combine(work.FullName, name + "-stage")).FullName;
        UpdatePackage.Extract(zipFile, stage, version, install: true, CancellationToken.None);
        UpdatePackage.StageInstallFeed(stage, settings, setupWithPublicFeed);
        UpdatePackage.Apply(root, stage, install: true);
        return root;
    }

    bool SavedSettings(string root) =>
        File.ReadAllBytes(Path.Combine(root, UpdatePackage.FeedFile)).AsSpan().SequenceEqual(settings);
}
finally
{
    work.Delete(recursive: true);
}

static void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
}

sealed class TestFeed(byte[] manifest, byte[] archive) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(request.RequestUri?.AbsolutePath switch
        {
            "/latest.json" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifest) },
            "/game.zip" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
}
