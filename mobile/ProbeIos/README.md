# iPad のお試しアプリ（12/26）

絵・音・タッチが iPad で動くかだけを確かめる小さいアプリ。画面の中身は Android 版（`mobile/Probe`）と同じ。本体はこれが動いてから。
シミュレーターでは起動した（12/26）。本物の iPad Pro 11（M4・iPadOS 27.2.1）でも動いた（12/26、FPS 120）。

## 1. たけらいがやること（1回だけ）

1. <https://developer.apple.com/download/all/> から **Xcode 26.6** を落として「アプリケーション」に入れる。27 は Apple シリコン専用なので、この Mac では使えない
2. Xcode を開いて規約に同意し、**iOS** の部品を入れる
3. Xcode → 設定 → Accounts に Apple ID を足す（無料でよい。入力は必ず自分で）
4. iPad を USB でつないで「信頼」。iPad の 設定 → プライバシーとセキュリティ → デベロッパモード を ON（再起動する）
5. Xcode で新しい iOS App を作る。Bundle Identifier を `io.github.takerai2708.taketaiko.probe`、Team を自分の名前（Personal Team）にして、iPad で1回だけ実行する（これで署名の許可証ができる）
6. iPad で 設定 → 一般 → VPNとデバイス管理 → 自分の Apple ID を「信頼」

無料の Apple ID では 7日で開けなくなるので、同じ手順の 5 と下のコマンドで入れ直す。

## 2. 作って入れる

```bash
./mobile/ProbeIos/build.sh install
```

## 3. 見る所

- 字と太鼓が出るか、FPS（iPad Pro なら 120 前後）、「画面：60Hz」に切り替わるか
- 太鼓を叩いて音が出るか、同時押しの本数、受け取りまでの ms、リズムとのずれ
- ホームに戻る → 開き直しても落ちないか。画面の向きと大きさを変えても絵がずれないか
- 「ログを出す」で共有画面が出るか（「ファイル」アプリの中にも残る）

## しくみ

- `mobile/native/take_ios.m`：raylib は iOS に対応していないので、画面・タッチ・外付けキーボードの土台を足したもの。描画は OpenGL ES 3.0（Apple は非推奨にしているが、まだ使える。消えたら ANGLE に変える）
- ゲームは専用のスレッド。裏に回ったら GPU を使わない所で止める（使うと iOS に止められる）。フォントや画像を長く読んでいる途中だと 3秒で待つのをあきらめるので、本体を入れるときに要確認
- `mobile/SharedIos/workload-xcode26.6.json`：.NET の iOS の部品を Xcode 26.6 用に固定する

## 代わりの方法（Xcode 26.6 で最新の iPadOS に入らないとき）

GitHub Actions の Mac（Apple シリコン・Xcode 27）で署名なしの IPA を作り、Sideloadly で自分の Apple ID の署名をつけて入れる。未確認。
