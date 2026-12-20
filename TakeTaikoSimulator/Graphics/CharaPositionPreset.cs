using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TakeTaikoSimulator.Graphics
{
    // キャラの位置を TakeTaiko のおすすめの値にする／元に戻す（設定の「スキン」のボタン）
    //   12/21 たけらい「どんちゃんはどんちゃん、ほかのキャラはキャラでその座標適応して、だめだったら元に戻すで戻せるようにしよう」
    //   ・スキンの Image/99.Common/Chara/<番号.名前>/Config.json のうち、位置と大きさの項目だけを書きかえる（動きの速さなどはさわらない）
    //   ・おすすめの値＝12/21 時点のたけらいの A-Style の値。どんちゃん・かつちゃん用と、ほかのキャラ用の2種類
    //     （キャラの絵は、元の絵の中で体のある場所がキャラごとにちがうので、全員を同じ値にはしない）
    //   ・書きかえる前の Config.json は Config.json.bak に残す。もう .bak があるときは、いちばん最初のものを残す
    //   ・［元に戻す］は Config.json.bak を Config.json に戻して、.bak を消す
    //   ・エントリーの「どちらの太鼓で」の置き方は EntryScene の決め打ちのまま（ここでは変えない）
    //   JsonNode で読み書きする（Native AOT でも使える。型をリフレクションで調べない）
    internal static class CharaPositionPreset
    {
        private const string ConfigName = "Config.json";
        private const string BackupName = "Config.json.bak";

        // どんちゃん・かつちゃん（フォルダ名が「番号.DonChan」「番号.KatsuChan」）
        private const string DonChanValues = """
            {
              "ensoGameX": [-83, -83], "ensoGameY": [-111, 690], "ensoGameNormalScale": 0.81,
              "ensoGameBalloonX": [213, 213], "ensoGameBalloonY": [-8, 440], "ensoGameBalloonScale": 0.95,
              "songSelectX": [-185, 1300], "songSelectY": [436, 436], "songSelectScale": 1,
              "entryX": [-185, 1300], "entryY": [436, 436], "entryScale": 1,
              "resultX": [-70, 1410], "resultY": [538, 538], "resultScale": 0.75,
              "danSelectX": -190, "danSelectY": 445, "danSelectScale": 1
            }
            """;

        // ほかのキャラ（黒達人・とら・カービィなど）
        private const string OtherValues = """
            {
              "ensoGameX": [-82, -82], "ensoGameY": [-168, 637], "ensoGameNormalScale": 0.79,
              "ensoGameBalloonX": [198, 198], "ensoGameBalloonY": [-84, 361], "ensoGameBalloonScale": 0.95,
              "songSelectX": [-197, 1268], "songSelectY": [348, 348], "songSelectScale": 1,
              "entryX": [-195, 1275], "entryY": [347, 347], "entryScale": 1,
              "resultX": [-59, 1372], "resultY": [497, 497], "resultScale": 0.71,
              "danSelectX": -120, "danSelectY": 475, "danSelectScale": 0.8
            }
            """;

        private static string CharaRoot(string skinPath) => Path.Combine(skinPath, "Image", "99.Common", "Chara");

        // 「01.DonChan」「02.KatsuChan」をどんちゃん側にする（番号は見ない）
        internal static bool IsDonChan(string folderName)
        {
            int dot = folderName.IndexOf('.');
            string name = dot >= 0 ? folderName[(dot + 1)..] : folderName;
            return name.Equals("DonChan", StringComparison.OrdinalIgnoreCase) || name.Equals("KatsuChan", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>おすすめの位置にする。書きかえたキャラの数を返す</summary>
        public static int Apply(string skinPath)
        {
            string root = CharaRoot(skinPath);
            if (!Directory.Exists(root)) return 0;
            JsonObject donChan = (JsonObject)JsonNode.Parse(DonChanValues)!;
            JsonObject other = (JsonObject)JsonNode.Parse(OtherValues)!;
            int count = 0;
            foreach (string folder in Directory.GetDirectories(root).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string config = Path.Combine(folder, ConfigName);
                if (!File.Exists(config)) continue;
                byte[] original = File.ReadAllBytes(config);
                if (JsonNode.Parse(HasBom(original) ? original.AsSpan(3) : original.AsSpan(), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                    is not JsonObject json)
                {
                    Console.WriteLine($"[Chara] {Path.GetFileName(folder)} の Config.json を読めないので飛ばしました");
                    continue;
                }
                JsonObject values = IsDonChan(Path.GetFileName(folder)) ? donChan : other;
                foreach (var (key, value) in values)
                    json[key] = value?.DeepClone();

                string backup = Path.Combine(folder, BackupName);
                if (!File.Exists(backup)) File.WriteAllBytes(backup, original);
                File.WriteAllBytes(config, Write(json, HasBom(original)));
                count++;
            }
            return count;
        }

        /// <summary>Config.json.bak から元に戻す。戻したキャラの数を返す</summary>
        public static int Restore(string skinPath)
        {
            string root = CharaRoot(skinPath);
            if (!Directory.Exists(root)) return 0;
            int count = 0;
            foreach (string folder in Directory.GetDirectories(root))
            {
                string backup = Path.Combine(folder, BackupName);
                if (!File.Exists(backup)) continue;
                File.Copy(backup, Path.Combine(folder, ConfigName), overwrite: true);
                File.Delete(backup);
                count++;
            }
            return count;
        }

        private static bool HasBom(byte[] bytes) => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

        private static byte[] Write(JsonObject json, bool bom)
        {
            using var stream = new MemoryStream();
            if (bom) stream.Write(Encoding.UTF8.GetPreamble());
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                json.WriteTo(writer);
            return stream.ToArray();
        }
    }
}
