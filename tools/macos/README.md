# TakeTaiko の macOS 版を作る

Mac（Hackintosh でもOK）で `TakeTaiko.app` を作る手順です。

## 1. 準備（最初の1回だけ）

1. **.NET 10 SDK** を入れる
   - https://dotnet.microsoft.com/download/dotnet/10.0 から macOS 用のインストーラーをダウンロードして入れる
   - Intel の Mac・Hackintosh は「x64」、Apple シリコン（M1〜M5）は「Arm64」を選ぶ
   - ターミナルで `dotnet --version` と打って、10.0.○ と出ればOK
2. **BASS の Mac 版**を用意する（音を鳴らす部品）
   - https://www.un4seen.com/ から `bass24-osx.zip` と、Add-ons の `bassmix24-osx.zip` をダウンロード
   - 中の `libbass.dylib` と `libbassmix.dylib` を、リポジトリの `TakeTaikoSimulator` フォルダ（`.csproj` がある所）に置く
   - この2つは Git に入れない（自分の Mac でだけ使う）
3. （Native AOT でビルドしたいときだけ）Xcode のコマンドラインツール
   - ターミナルで `xcode-select --install`

## 2. ビルド

リポジトリのいちばん上のフォルダで、ターミナルからこう打つ：

```
./tools/macos/build-app.sh
```

- この Mac に合わせて Intel 用か Apple シリコン用かを自動で選ぶ
- 別の種類を作りたいときは `./tools/macos/build-app.sh arm64`（Apple シリコン用）や `./tools/macos/build-app.sh x64`（Intel 用）
- Native AOT（逆コンパイル対策）でビルドするときは `AOT=1 ./tools/macos/build-app.sh`

できあがりは `work/macos/TakeTaiko.app`。

## 3. 起動

- `TakeTaiko.app` をダブルクリック
- 「開発元を確認できないため開けません」と出たら：
  1. アプリを**右クリック → 開く**
  2. 出てきた画面でもう一回「開く」
  3. それでもだめなら「システム設定 → プライバシーとセキュリティ」の下のほうにある「このまま開く」

## 4. データの場所

- 曲・設定・スキン・ログは **書類/TakeTaiko**（`~/Documents/TakeTaiko`）に作られる
- 曲は `書類/TakeTaiko/Songs` に入れる
- Simple スキンと音色は、最初の起動のときにアプリの中からコピーされる
- 曲が手元に無いとき：`python3 tools/macos/make-test-song.py` で、音とキーを確かめる用の自作の曲（約36秒・かんたんとおに）ができる

## 5. Mac 版でできないこと（今のところ）

- 自動更新・インストーラー（Windows だけ）
- 音の出力方式は「BASS（標準）」だけ（DirectSound・WASAPI・ASIO は Windows の仕組み）
- 描画方式は OpenGL だけ（DirectX 11・Vulkan は Windows だけ）

## うまくいかないとき

- **起動してすぐ落ちる**：`書類/TakeTaiko/Logs` の一番新しいフォルダの `System/TaikoSim.log` を見る
- **`libraylib.dylib` が見つからない**：Raylib-cs のパッケージに Mac 用が入っていない可能性がある（未確認）。ログを送ってくれれば対応する
- **Hackintosh で画面がおかしい**：グラボのドライバーが公式じゃないので、ふつうの Mac と違う動きになることがある。ふつうの Mac（MacBook Air など）でも確かめる

## Mac の Claude Code で続きをやるとき（12/25）

ブランチ `claude/macos-app`。11/26 の `claude/platform-split` を今の master（Android 版の入ったもの）に入れ直したもの。

**クラウド（Linux）で確かめたこと**
- `dotnet build -c Release -r osx-arm64 -p:EnableEosSdk=false`：エラー0
- `dotnet publish -r osx-arm64 --self-contained true -p:PublishAot=false`：`TakeTaiko`・`libraylib.dylib`（Raylib-cs 8.1.0 の osx-arm64）・`Assets`・`Skins`・`HitSounds` ができる
- Windows 向けのビルド（`-p:OS=Windows_NT`）もエラー0。`fast-check` 65項目 PASS

**Mac で確かめること（上から順に。12/26 に Intel の Mac・macOS 26.7.3 で一通り確認。結果は PDCA-LOG の PDCA-20261226-01）**
1. `./tools/macos/build-app.sh` で `work/macos/TakeTaiko.app` ができるか
2. 起動して、名前 → モード → 選曲 → 演奏 → 結果まで行けるか。画面・キー・音（BASS の `libbass.dylib`・`libbassmix.dylib` を置いたとき）
3. データが `~/Documents/TakeTaiko` にでき、Simple スキン・音色・`Assets/SkinSounds`・`Global/PuchiChara/もちリーフ` が最初の起動でそこへコピーされるか
4. 設定画面：出力方式は BASS だけ、描画方式は OpenGL だけになっているか。フォルダ選択（Mac は osascript）
5. Discord の「プレイ中」（Discord を起動しておく）
6. `AOT=1 ./tools/macos/build-app.sh`（Xcode のコマンドラインツールが要る）

**気をつけること**
- master で、データの場所が「exe の横」に変わった（12/24）。Mac だけは .app の中に書けないので `DataPaths.Root` = 書類/TakeTaiko にしている。exe の中から取り出すファイル（`DataPaths.WriteBundled`）も Root へ出す。`MenuSounds` の自作の音は Root の `Assets/SkinSounds` から読む（Windows は Root = exe の横なので変わらない）。
- EOS（オンライン）は Windows だけ。`build-app.sh` は `-p:EnableEosSdk=false` を付けている。
- **テストは `bash tools/run-checks.sh` から流す**。Mac はデータの場所が書類/TakeTaiko なので、`dotnet run --project tools/record-check` などを直接流すと、本物の設定・記録を触る（`run-checks.sh` は書類の場所を一時フォルダに変える）。
- 1つ直したら PDCA-LOG に PASS / FAIL / NOT RUN を書く。master に入れるのは、たけらいの OK のあと。
