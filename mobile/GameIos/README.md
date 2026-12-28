# TakeTaiko の iPhone・iPad 版（12/26）

本体（`TakeTaikoSimulator`）のコードをそのまま入れて、画面・タッチ・置き場所だけ足したもの。**オンラインはまだ無し**。
iPhone のシミュレーターで、曲選び → 演奏 → 結果まで動いた（12/26）。本物の iPad Pro 11（M4・iPadOS 27.2.1）では、1曲の通しまで動いた（12/26、120 FPS）。TakeAudio と、iPhone の実機は未確認。

## 作って入れる

準備（Xcode 26.6・Apple ID・デベロッパモード）は `mobile/ProbeIos/README.md` の 1 と同じ。先にお試しアプリを入れて、動くのを確かめる。
手順 5 の Bundle Identifier は、こちらは `io.github.takerai2708.taketaiko`。

```bash
./mobile/GameIos/build.sh install
```

`install` を `unsigned` にすると、署名なしで作れるかだけ確かめる。`ipa` にすると、署名なしの `work/TakeTaiko.ipa` を作る（もらった人が AltStore で、自分の Apple ID で入れる。入れ方は `HOW-TO-INSTALL.txt`）。実機用は全部を先に機械語にするので、初回は数分かかる。

## 曲・スキンの入れ方

「ファイル」アプリ →「この iPad 内」→ TakeTaiko に、曲・スキンの zip かフォルダを置いて、TakeTaiko を開き直す。中身を見て Songs・Skins に入れる。
記録・設定・ログも同じ場所にある。

## しくみ

- `Main.cs`：入り口。本体の `MobileHost` につなぐ
- `StartController.cs`：最初の画面。素材（`bundle.zip`）と、置かれた曲・スキンを取り出す（絵は `../Game/StartScreen.cs`。Android と共通）
- `../SharedIos/`：お試しアプリと共通の部分（画面・音・文字入力・ログ・`build.sh`）
- `../Game/TouchDrum.cs`：太鼓とボタン（Android と共通）
- `../native/take_ios.m`：raylib の土台（画面・タッチ）
- 音は、設定 → 音 → 出力方式で BASS（標準）と TakeAudioEngine（Core Audio へ直接）を選べる
