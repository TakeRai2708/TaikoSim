# テストの流し方（Linux・クラウドの AI 向け）

作成：2026-12-20（Claude Code）。`tools/` のテストは、準備がそれぞれ違う。ここにまとめる。
どれも「画面・音・入力の実機確認」ではない。Windows での確認は別に行い、PDCA-LOG では PASS / FAIL / NOT RUN を区別して書く。

## まとめて流す（12/22〜。NuGet につながらない環境でもよい）

```sh
apt-get install -y dotnet-sdk-10.0   # 無ければ
bash tools/run-checks.sh             # 本体のコンパイル＋テスト13本。最後に合格・不合格の数が出る
```

`tools/build-check` で本体をコンパイルして、一時フォルダのコピーでテストを流す（リポジトリは変えない）。
EOS の部分・Windows の画面と音・AOT は確かめられない。GitHub でも、PR と master への push のたびに同じものが流れる（`.github/workflows/checks.yml`。12/24〜）。下は、1本ずつ流すときの説明。

**Mac では、`record-check`・`nameplate-check` などを1本ずつ直接流さない**（本物の書類/TakeTaiko を触る）。`run-checks.sh` から流すか、先に `export CFFIXED_USER_HOME=<空の一時フォルダ>`（中に `Documents` を作る）をする。この2つは同じ設定フォルダを使うので、同時にも流さない。

## 0. 最初に1回だけ

```sh
apt-get install -y dotnet-sdk-10.0          # Ubuntu のパッケージで .NET 10 SDK（builds.dotnet.microsoft.com はつながらないことがある）
cd TakeTaikoSimulator
dotnet build TakeTaikoSimulator.csproj -p:EnableWindowsTargeting=true              # Debug（ふだんの確認）
dotnet build TakeTaikoSimulator.csproj -c Release -p:EnableWindowsTargeting=true   # Release（下の B のテストが使う）
```

## A. そのまま流せるもの

| テスト | 中身 | 流し方 |
| --- | --- | --- |
| `manage-check` | 曲・スキンの管理画面の中身（見比べ・移動・ごみ箱・元に戻す・上書きしない）。Windows では `--real-bin` で本物のごみ箱 | `dotnet run --project tools/manage-check` |
| `bot-check` | みんなで演奏の AUTO の演奏の計算 | `dotnet run --project tools/bot-check` |
| `search-input-check` | 検索の入力欄 | `dotnet run --project tools/search-input-check` |
| `selection-skip-check` | 選曲のダブルタップ | `dotnet run --project tools/selection-skip-check` |
| `mac-key-check` | 短く押したキー・引っかかったときの連打（**Mac だけ**。小さい窓が少し出る） | `dotnet run --project tools/mac-key-check`。SDL3 の窓は後ろに `-- sdl` |
| `sdl-window-check` | 窓・マウス・文字・日本語入力・全画面と、raylib の窓と同じ絵になるか（**Mac だけ**。先に `tools/macos/get-sdl3.sh`。動いている間は、ほかのアプリを触らない） | `dotnet run --project tools/sdl-window-check -- check raylib`、`-- check sdl`、`-- compare TakeTaikoSimulator` の順。間隔は `-- pace sdl 60 1 5` |

## B. 先に Release でビルドが要るもの（`TaikoSim/bin/Release/net10.0-windows/TakeTaiko.dll` を使う）

| テスト | 中身 | 流し方・注意 |
| --- | --- | --- |
| `chara-check` | どんちゃんのコマの選び方・コンボの節目 | `dotnet run --project tools/chara-check` |
| `display-index-check` | 画面の外の音符を飛ばす計算 | `dotnet run --project tools/display-index-check` |
| `dancer-check` | 踊り子（本物の描画のコードを、画面を出さずに動かす） | **Mesa の EGL が要る**：`apt-get install -y libegl1 libegl-mesa0 libgl1-mesa-dri libgles2`。そのあと `dotnet run --project tools/dancer-check` |

## C. 中継サーバーを起動してから流すもの

```sh
dotnet run --project tools/duel-server --urls http://127.0.0.1:5189 &   # 別の端末でもよい
dotnet run --project tools/duel-check    # 1対1対戦（v2 の成績・v1 の互換・やり直し）
dotnet run --project tools/room-check    # ルーム・配布・みんなで演奏・AUTO（中継サーバー／RoomCore 直接／パケットの3通り）
```

## D. 今は流せないもの（2026-12-22 時点）

| テスト | 理由 |
| --- | --- |
| `font-check`・`record-render-check`・`resolution-check`・`ui-aa-check`・`dancer-check` | 画面を描くので、Linux 用の raylib と Mesa の EGL が要る |
| `rename-check` | 前後2つの dll を引数で渡す道具（単体のテストではない） |
| `latency-check`・`takeaudio` | Windows の音の機器が要る |
| `takeaudio-check` | Windows の本物の BASS が要る（音の機器はいらない）。CI の「Windows 版」で流れる |

## E. EOS の部分の文法チェック（本物の SDK が無いとき）

本物の EOS の SDK は `External/EOS`（Git の外）にしか無い。無い環境では、`TAKE_EOS`・`TAKE_EOS_ROOMS` の部分はコンパイルされない。
本物の SDK でのビルドは、SDK のある PC で `-p:EnableEosRooms=true` を付けて確かめる（`tools/eos/ROOMS-ON-EOS.md`）。
