# EOS 自動ログインと配布版（Windows x64）

## 開発PCでの準備

1. リポジトリ直下の External/EOS に公式 C# SDK の Source と Bin を置き、TakeTaikoSimulator.slnx をリビルドする。
2. 1人で「モード選択」→「オンライン」を開く。設定済みなら自動でログインする。初回は端末IDを使い、必要に応じて指定のデプロイメントにゲストユーザーを作成する。Live を選ぶと Live に作成される。
3. 未設定ならひな形ができる。Windows キーと R を押して次のコマンドを実行する。

   ```text
   notepad "%LOCALAPPDATA%\TakeTaiko\eos.txt"
   ```

4. 「製品設定」の SDK 認証情報を、各行の等号の右に入力する。引用符は不要。

   | 項目 | ポータルの表示 |
   |---|---|
   | ProductId | 製品ID |
   | SandboxId | サンドボックスID |
   | DeploymentId | 同じサンドボックス内のデプロイメントID |
   | ClientId | ゲーム用クライアントID |
   | ClientSecret | 同じクライアントのクライアントシークレット |

5. 「EOSに再接続」を押す。画面下部に「EOS ログイン成功」または「EOS ゲスト作成・ログイン成功」と表示される。接続試行後に設定を変えた場合はゲームを再起動する。

## 友達に渡す版

配布者だけが作業する。中継サーバーを使わず EOS だけでルームを動かすなら、RelayUrl は書かない（[ROOMS-ON-EOS.md](ROOMS-ON-EOS.md)。PC 2台での確認がまだ）。
中継サーバーを使うときは、次のようにする。
[中継サーバーの説明](../duel-server/README.md)に従って準備し、**開発PCの eos.txt に**次の1行を追加する。ドメインは自分のサーバーに変更する。

```text
RelayUrl=https://duel.example.com
```

RelayUrl は省略可能。省略して組み込むと、ルームは EOS の P2P を使う（合言葉の1対1対戦は使えない）。
配布用のURLにパス、ユーザー情報、クエリ、トークンを含めない。

配布用ビルドでは [インストーラーの手順](../installer/README.md) の dotnet publish に `-p:BundleEos=true` を追加する。例として、ゲーム単体を発行するにはリポジトリ直下で次を実行する。

```powershell
dotnet publish ./TakeTaikoSimulator/TakeTaikoSimulator.csproj -c Release -r win-x64 -p:BundleEos=true -o ./work/publish-eos
```

- 指定時は eos.txt の内容を exe のリソースに組み込む。**exe から読み出せる**ので、配布可能な Peer2Peer のクライアントだけを使う。TrustedServer、管理者用の秘密情報、個人のパスワードを入れない。ファイル自体も共有やコミットをしない。
- 組み込み版は受け取った人の eos.txt や online.txt を参照しない。再設定には再発行が必要。開発時は従来の online.txt の1行目も中継先として使える。
- 配布時は EOSSDK-Win64-Shipping.dll と xaudio2_9redist.dll の両方を同梱する。SDK の配布条件を確認する。配布 ZIP には設定ファイルを含めない。
- 旧版の更新機能は新しい DLL を拒否する。旧版ユーザーには、まずこの変更を含む SDK なしの中間版を `-p:EnableEosSdk=false` で空の出力フォルダーに発行して更新してもらうか、新インストーラーを使う。

## 12/16：EOS の同梱は、EOS を使う機能ができるまで待つ

- 今の EOS はログインの確認だけで、ルーム・対戦は独自の中継サーバーを使っている。なので、**次のリリースは EOS なし**（`-p:EnableEosSdk=false`）で発行する。
- この版から、更新機能は EOS の DLL を受け取れる（`Updates/UpdatePackage.cs` の一覧に入っている）。これが「中間版」になるので、みんながこの版に更新したあとなら、EOS 入りの版を配っても更新が止まらない。
- `tools/installer/New-ReleasePackage.ps1` は、EOS 入りで発行したフォルダーを渡すと止まる。EOS を同梱するときは `-IncludeEos` を付ける。
