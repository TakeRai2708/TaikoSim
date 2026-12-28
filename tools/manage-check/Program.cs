// 曲・スキンの管理画面の中身の試験（Manage/Library.cs・Platform/RecycleBin.cs）
//   いつもは、ごみ箱の代わりのフォルダを使う。--real-bin を付けると、Windows の本物のごみ箱で試す（CI の Windows で動かす）
using System.Reflection;
using System.Text;
using TakeTaikoSimulator.Manage;
using TakeTaikoSimulator.Platform;

int bad = 0;
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) bad++; }
string top = Path.Combine(Path.GetTempPath(), "manage-check-" + Guid.NewGuid().ToString("N")[..8]);
string used = Path.Combine(top, "使用中"), old = Path.Combine(top, "TakeTaiko", "Songs");
bool real = args.Contains("--real-bin");
if (!real) RecycleBin.TestFolder = Path.Combine(top, "ごみ箱");

void Put(string root, string path, string text) { string full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, text); }
string Tja(string title, string wave = "a.ogg", string extra = "") => $"TITLE:{title}\nSUBTITLE:--だれか\nWAVE:{wave}\nCOURSE:Oni\nLEVEL:8\n{extra}#START\n1010,\n#END\nCOURSE:Easy\nLEVEL:2 // ためし\n#START\n1,\n#END\n";
void Song(string root, string folder, string title, string sound = "おと", string extra = "") { Put(root, folder + "/a.tja", Tja(title, extra: extra)); Put(root, folder + "/a.ogg", sound); }
ManageItem Find(Library l, string name) => l.Items.Single(i => i.Name == name);
bool Has(string root, string path) => File.Exists(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
string Tree(string root) => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => Path.GetRelativePath(root, f) + "=" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));

try
{
    Put(used, "01 アニメ/box.def", "#TITLE:アニメ\n#GENRE:アニメ");
    Put(old, "05 anime/box.def", "#TITLE:アニメ");
    Put(old, "09 新しい箱/box.def", "#TITLE:新しい箱");
    Song(used, "01 アニメ/同じ曲", "同じ曲"); Song(old, "05 anime/同じ曲", "同じ曲");
    Song(used, "01 アニメ/音ちがい", "音ちがい", "おと1"); Song(old, "05 anime/音ちがい", "音ちがい", "おと2");   // 大きさは同じ
    Song(used, "01 アニメ/譜面ちがい", "譜面ちがい"); Song(old, "05 anime/譜面ちがい", "譜面ちがい", extra: "BPM:200\n");
    Song(used, "01 アニメ/ある曲", "ある曲"); Put(used, "01 アニメ/音なし/a.tja", Tja("音なし"));
    Song(old, "05 anime/ない曲", "ない曲"); Song(old, "09 新しい箱/箱ごと", "箱ごと"); Song(old, "直に置いた曲", "直に置いた曲");
    Put(old, "05 anime/まとめ/x.tja", Tja("まとめX", "x.ogg")); Put(old, "05 anime/まとめ/x.ogg", "X");
    Put(old, "05 anime/まとめ/中/y.tja", Tja("まとめY", "y.ogg")); Put(old, "05 anime/まとめ/中/y.ogg", "Y");
    Put(old, "段位/dan.def", "#TITLE:段位"); Put(old, "段位/初段/dan.json", "{}"); Put(old, "段位/初段/d.tja", Tja("段位の曲"));

    int told = 0;
    Library l = Library.Scan(true, used, old, n => told = Math.Max(told, n));
    Check(l.UsedCount == 5 && l.OldCount == 8 && told == 13, $"数：使用中 {l.UsedCount}・未使用 {l.OldCount}・進み具合 {told}");
    Check(l.Items.All(i => !i.Name.Contains("段位")), "段位道場の曲は出さない");
    Check(Find(l, "同じ曲").State == ItemState.Duplicate, "同じ曲 → 重複（ジャンルのフォルダ名が違っても）");
    Check(Find(l, "音ちがい").State == ItemState.Duplicate, "音ちがい → 大きさが同じなので、一覧ではまだ重複");
    Check(Find(l, "譜面ちがい").State == ItemState.Different, "譜面ちがい → 内容が異なる");
    Check(Find(l, "ある曲").State == ItemState.Used && Find(l, "音なし").State == ItemState.Broken, "使用中・読み込みエラー");
    Check(new[] { "ない曲", "箱ごと", "直に置いた曲", "まとめX", "まとめY" }.All(n => Find(l, n).State == ItemState.Only), "未追加");
    Check(Find(l, "ない曲").Shown.Tags.SequenceEqual(["かんたん ★2", "おに ★8"]) && Find(l, "ない曲").Kind == "アニメ", "難易度とジャンル");
    Check(!Find(l, "まとめX").Target.WholeFolder && Find(l, "まとめX").Target.Files.Count == 2 && Find(l, "まとめY").Target.WholeFolder, "下に別の曲があるフォルダは、丸ごと動かさない");
    Check(Library.Compare(Find(l, "音ちがい").Used!, Find(l, "音ちがい").Old!).Single().Name == "a.ogg", "違うファイルだけを出す");

    // 移動 → 元に戻す
    string before = Tree(top);
    Library.Done moved = l.Move(new[] { "ない曲", "箱ごと", "直に置いた曲", "まとめX", "同じ曲" }.Select(n => Find(l, n)).ToList());
    Check(moved.Count == 4 && moved.Problems.Count == 1, $"4曲を移し、重複は断る：{string.Join(" / ", moved.Problems)}");
    Check(Has(used, "01 アニメ/ない曲/a.tja") && !Has(old, "05 anime/ない曲/a.tja"), "同じ名前のジャンルの中に入る");
    Check(Has(used, "09 新しい箱/box.def") && Has(used, "09 新しい箱/箱ごと/a.ogg"), "無いジャンルは、box.def ごと作る");
    Check(Has(used, "直に置いた曲/a.tja") && Has(used, "01 アニメ/まとめ/x.ogg") && Has(old, "05 anime/まとめ/中/y.tja"), "1曲だけ取り出して、ほかの曲は残す");
    Library after = Library.Scan(true, used, old);
    Check(Find(after, "ない曲").State == ItemState.Used, "移したあとは「使用中」");
    Library.Done undo = Library.Undo(moved);
    File.Delete(Path.Combine(used, "09 新しい箱", "box.def"));
    Check(undo.Problems.Count == 0 && Tree(top) == before, "元に戻すと、全部のファイルが前と同じ");

    // 上書きしない
    Song(used, "01 アニメ/ない曲", "別の曲", "べつ");
    Library.Done clash = l.Move([Find(l, "ない曲")]);
    Check(clash.Count == 0 && clash.Problems.Count == 1 && File.ReadAllText(Path.Combine(used, "01 アニメ", "ない曲", "a.ogg")) == "べつ" && Has(old, "05 anime/ない曲/a.tja"), $"同じ名前があったら断る：{clash.Problems[0]}");
    Directory.Delete(Path.Combine(used, "01 アニメ", "ない曲"), true);

    // 別のドライブへ（コピーして確かめてから消す）
    string far = Path.Combine(top, "遠く", "ない曲");
    Library.MoveSafely(Path.Combine(old, "05 anime", "ない曲"), far, forceCopy: true);
    Check(File.ReadAllText(Path.Combine(far, "a.ogg")) == "おと" && !Directory.Exists(Path.Combine(old, "05 anime", "ない曲")) && Directory.GetDirectories(Path.GetDirectoryName(far)!).Length == 1, "別のドライブ：コピーして元を消す・途中のフォルダを残さない");
    Library.MoveSafely(far, Path.Combine(old, "05 anime", "ない曲"), forceCopy: true);
    Directory.Delete(Path.Combine(top, "遠く"), true);

    // ごみ箱 → 元に戻す
    before = Tree(used) + Tree(old);
    Library.Done trash = l.Trash(new[] { "同じ曲", "音ちがい", "譜面ちがい", "音なし", "まとめX" }.Select(n => Find(l, n)).ToList(), null);
    Check(trash.Count == 4 && trash.Problems.Count == 1 && trash.Problems[0].StartsWith("音ちがい"), $"4曲をごみ箱へ。中身が違った「重複」は残す：{string.Join(" / ", trash.Problems)}");
    Check(Has(used, "01 アニメ/同じ曲/a.tja") && !Has(old, "05 anime/同じ曲/a.tja") && Has(old, "05 anime/音ちがい/a.ogg"), "重複は、未使用の方だけ消える");
    Check(Has(used, "01 アニメ/譜面ちがい/a.tja") && !Has(used, "01 アニメ/音なし/a.tja") && Has(old, "05 anime/まとめ/中/y.tja"), "ほかの曲は残る");
    undo = Library.Undo(trash);
    Check(undo.Problems.Count == 0 && Tree(used) + Tree(old) == before, $"ごみ箱から元に戻すと、全部のファイルが前と同じ {string.Join(" / ", undo.Problems)}");

    // 12/28：一部だけ戻せなかったとき、残りをもう一度戻せる
    before = Tree(used) + Tree(old);
    l = Library.Scan(true, used, old);
    trash = l.Trash(new[] { "同じ曲", "譜面ちがい" }.Select(n => Find(l, n)).ToList(), null);
    string blocked = trash.Trashed[0];
    Directory.CreateDirectory(blocked);
    undo = Library.Undo(trash);
    Check(undo.Problems.Count == 1 && undo.Count == 1 && undo.Left?.Trashed.SequenceEqual([blocked]) == true, $"一部だけ戻せなかったら、その分を覚えておく：{string.Join(" / ", undo.Problems)}");
    Directory.Delete(blocked);
    undo = Library.Undo(undo.Left!);
    Check(undo.Problems.Count == 0 && undo.Left == null && Tree(used) + Tree(old) == before, "もう一度戻すと、全部のファイルが前と同じ");

    // 12/29：たくさんまとめて入れる（1つだめでも、ほかは入る。戻すと全部そろう）
    {
        string many = Path.Combine(top, "たくさん"), manyOld = Path.Combine(top, "たくさん未使用");
        int count = real ? 200 : 70;
        for (int i = 0; i < count; i++)
        {
            Song(many, $"曲{i:000}", $"曲{i:000}", $"おと{i:000}"); Song(manyOld, $"曲{i:000}", $"曲{i:000}", i == 40 ? "ちがう" : $"おと{i:000}");
            if (real) foreach (string root in new[] { many, manyOld }) File.WriteAllBytes(Path.Combine(root, $"曲{i:000}", "b.ogg"), new byte[3_000_000]);
        }
        File.WriteAllText(Path.Combine(manyOld, "曲040", "a.ogg"), "おと999");   // 大きさは同じで、中身が違う
        string all = Tree(manyOld);
        Library m = Library.Scan(true, many, manyOld);
        List<ManageItem> target = m.Items.OrderBy(i => i.Name, StringComparer.Ordinal).ToList();
        FileStream? hold = real ? File.OpenRead(Path.Combine(manyOld, "曲050", "a.ogg")) : null;   // 本物のごみ箱：使用中のファイル
        List<int> steps = new();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Library.Done sent = m.Trash(target, null, steps.Add);
        double together = watch.Elapsed.TotalMilliseconds;
        hold?.Dispose();
        int stay = real ? 2 : 1;
        Check(sent.Count == count - stay && sent.Problems.Count == stay && sent.Trashed.Count == sent.Count && Directory.GetDirectories(manyOld).Length == stay
            && Has(manyOld, "曲040/a.ogg") && (!real || Has(manyOld, "曲050/a.ogg")), $"{count}曲をまとめてごみ箱へ。だめな {stay} 曲だけ残る：{string.Join(" / ", sent.Problems)}");
        Check(steps[^1] == count && steps.SequenceEqual(steps.Order()) && steps.Count == (count + 31) / 32, $"進み具合：{string.Join(" ", steps)}");
        undo = Library.Undo(sent);
        Check(undo.Problems.Count == 0 && Tree(manyOld) == all, $"まとめて入れたものも、全部元に戻せる {string.Join(" / ", undo.Problems)}");
        if (real)
        {
            string[] left = Directory.GetDirectories(manyOld);
            watch.Restart();
            foreach (string folder in left) RecycleBin.Send(folder);
            double single = watch.Elapsed.TotalMilliseconds;
            Console.WriteLine($"計測：1つずつ {single / count:0.0} ms/曲（見比べなし）　まとめて {together / count:0.0} ms/曲（見比べ込み）　{count}曲");
        }
        Directory.Delete(many, true); Directory.Delete(manyOld, true);
        if (real)
        {
            // ごみ箱にたくさん入っているときの速さ
            int next = 0;
            string Small() { string folder = $"小{next++:0000}"; Song(manyOld, folder, folder); return Path.Combine(manyOld, folder); }
            double Time(Action<List<string>> send, int n) { List<string> list = Enumerable.Range(0, n).Select(_ => Small()).ToList(); watch.Restart(); send(list); return watch.Elapsed.TotalMilliseconds / n; }
            foreach (int fill in new[] { 0, 1500, 1500 })
            {
                if (fill > 0) Time(list => { foreach (string[] part in list.Chunk(32)) RecycleBin.SendAll(part); }, fill);
                watch.Restart(); RecycleBin.ForgetDrives(); RecycleBin.SendAll([Small()]); double first = watch.Elapsed.TotalMilliseconds;
                double old1 = Time(list => { foreach (string p in list) { RecycleBin.ForgetDrives(); RecycleBin.Send(p); } }, 64), one1 = Time(list => { foreach (string p in list) RecycleBin.Send(p); }, 64),
                    new1 = Time(list => { foreach (string[] part in list.Chunk(32)) RecycleBin.SendAll(part); }, 64);
                Console.WriteLine($"計測：ごみ箱に約{next}曲あるとき　前のやり方 {old1:0.0}　数え直しなし {one1:0.0}　まとめて {new1:0.0} ms/曲（最初の1曲 {first:0} ms）");
            }
            Directory.Delete(manyOld, true);
        }
    }

    // 別のドライブへの移動が途中で終わって残ったものは、一覧に出さない
    Song(used, "01 アニメ/とちゅう" + Library.MovingSuffix, "とちゅう", "お");
    Check(Library.Scan(true, used, old).Items.All(i => i.Name != "とちゅう"), "コピーの途中のものは一覧に出さない");
    Directory.Delete(Path.Combine(used, "01 アニメ", "とちゅう" + Library.MovingSuffix), true);

    // スキン
    string skins = Path.Combine(top, "スキン"), oldSkins = Path.Combine(top, "TakeTaiko", "Skins");
    void Skin(string root, string name, string image = "え") { Put(root, name + "/SkinConfig.json", "{}"); Put(root, name + "/Image/04.EnsoGame/Notes/JudgementFrame.png", image); Put(root, name + "/Sound/a.ogg", "お"); }
    Skin(skins, "今のスキン"); Skin(oldSkins, "今のスキン"); Skin(oldSkins, "ちがうスキン", "あ"); Skin(skins, "ちがうスキン", "ああ"); Skin(oldSkins, "TaikoSim-Simple"); Skin(oldSkins, "ないスキン", "ながいえ");
    Put(skins, "からのスキン/SkinConfig.json", "{}"); Put(skins, "スキンじゃない/a.txt", "x");
    Library s = Library.Scan(false, skins, oldSkins);
    Check(string.Join(" ", s.Items.OrderBy(i => i.Name, StringComparer.Ordinal).Select(i => i.Name + i.State)) == "TaikoSim-SimpleStandard からのスキンBroken ちがうスキンDifferent ないスキンOnly 今のスキンDuplicate", "スキンの状態");
    Library.Done kept = s.Trash([Find(s, "TaikoSim-Simple")], null);
    Check(kept.Count == 0 && Has(oldSkins, "TaikoSim-Simple/SkinConfig.json"), "標準スキンは消さない");
    kept = s.Trash([Find(s, "からのスキン")], Path.Combine(skins, "からのスキン"));
    Check(kept.Count == 0 && kept.Problems[0].Contains("現在使用"), "使っているスキンは消さない");
    Check(s.Move([Find(s, "ないスキン")]).Count == 1 && Has(skins, "ないスキン/Sound/a.ogg"), "スキンの移動");

    Library.Done skinMove = new(); skinMove.Moved.Add((Path.Combine(oldSkins, "ないスキン"), Path.Combine(skins, "ないスキン")));
    undo = Library.Undo(skinMove, Path.Combine(skins, "ないスキン"));
    Check(undo.Problems.Count == 1 && Has(skins, "ないスキン/Sound/a.ogg"), $"移動したスキンを使っている間は、元に戻さない：{string.Join(" / ", undo.Problems)}");
    Check(Library.Undo(undo.Left!).Problems.Count == 0 && Has(oldSkins, "ないスキン/Sound/a.ogg"), "別のスキンに変えたら、元に戻せる");

    // 同じ場所・入れ子
    Library one = Library.Scan(true, used, used);
    Check(one.SameRoot && one.OldCount == 0 && one.Items.All(i => i.State is ItemState.Used or ItemState.Broken), "場所を選んでいないとき");
    Check(Library.Scan(true, top, old).OldCount == 0, "片方が中に入っているときは、2回数えない");
    Check(Library.Scan(true, Path.Combine(top, "ない場所"), old).UsedCount == 0, "フォルダが無くても落ちない");

    // Windows のごみ箱の記録の読み方
    byte[] Record(string path) => [.. BitConverter.GetBytes(2L), .. BitConverter.GetBytes(5L), .. BitConverter.GetBytes(99L), .. BitConverter.GetBytes(path.Length + 1), .. Encoding.Unicode.GetBytes(path + "\0")];
    string bin = Path.Combine(top, "bin", "S-1");
    Directory.CreateDirectory(Path.Combine(bin, "$RAAA")); Directory.CreateDirectory(Path.Combine(bin, "$RBBB"));
    byte[] older = Record(@"D:\太鼓\曲"), newer = Record(@"D:\太鼓\曲"); BitConverter.GetBytes(100L).CopyTo(newer, 16);
    File.WriteAllBytes(Path.Combine(bin, "$IAAA"), newer); File.WriteAllBytes(Path.Combine(bin, "$IBBB"), older);
    File.WriteAllBytes(Path.Combine(bin, "$ICCC"), Record(@"D:\太鼓\中身なし")); File.WriteAllBytes(Path.Combine(bin, "$IDDD"), [1, 2]);
    Dictionary<string, (string Content, string Record, long Time)> index = new(StringComparer.OrdinalIgnoreCase);
    RecycleBin.ReadBin(Path.Combine(top, "bin"), index);
    Check(index.Count == 1 && index[@"d:\太鼓\曲"].Content.EndsWith("$RAAA"), "ごみ箱の一覧：同じ場所なら新しい方・中身が無いものは数えない");
    Check(RecycleBin.ReadRecord(Record(@"D:\太鼓\曲")) is (@"D:\太鼓\曲", 99), "ごみ箱の記録（$I）を読む");
}
finally { try { Directory.Delete(top, true); } catch (IOException) { } }
Console.WriteLine(bad == 0 ? $"全部 PASS{(real ? "（本物のごみ箱）" : "")}" : $"FAIL {bad} 件");
return bad == 0 ? 0 : 1;
