# 実解像度への描画確認

`tools/build-check/Check.csproj`をビルドしてから実行します。LinuxのMesa/EGLとLinux用Raylibが必要です。

```sh
dotnet run --project tools/resolution-check/ResolutionCheck.csproj -- /path/to/libraylib.so /path/to/font.otf
```

Windowsも画面サーバーも使わず、実際のScreen.BeginCanvas/EndCanvas・フォント・シェーダーを実行します。
内部の解像度指定入口をテストからだけ呼び、実際のウィンドウの代わりに描画先のサイズを渡します。
7種類のウィンドウサイズで、通常時の内部解像度（最低1920×1080）とANGLE軽量描画時の1280×720への切り替えを確認します。
描画方式の選択だけをテスト内で切り替え、描画自体はMesaのOpenGLを使います。WindowsのANGLEの速度は測定しません。

文字生成サイズ、画素への整列、描画先サイズ、論理座標の切り取り、画面外の通知への倍率リセット、
黒帯を、描画先からの画素読み戻しを含めて検証します。
一時スキンで踊り子の先読み・ゲージによる表示切り替え・静止画と通常時の背景のコマ数も確認します。
ゲームの判定、Windowsの入力・音声・IME、実際のモニターでの可読性やNative AOT publishのテストではありません。
