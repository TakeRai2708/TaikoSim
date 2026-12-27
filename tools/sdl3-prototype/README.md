# SDL3（Metal）の試作（2026-12-26）

raylib をやめて SDL3 にする価値があるかを、本体を変えずに確かめる道具。同じ場面を raylib（OpenGL）と SDL3 の GPU 機能（Mac では Metal）で描いて比べる。
絵はシンプルスキンだけ。画像の読み込みと文字の形は両方で同じものを使い、描く部分だけを比べる。

## 動かし方（Mac）

1. [SDL 公式](https://github.com/libsdl-org/SDL/releases/tag/release-3.4.22) の `SDL3-3.4.22.dmg` から `SDL3.xcframework/macos-arm64_x86_64/SDL3.framework` を `work/sdl3-prototype/sdk/` に置く（Git には入れない）。
   SHA-256：`9f5e89a9280b25ed82fc74f647d56fc75e5aac10da3e79851db43c9725365231`
2. `export TAKE_ROOT=<リポジトリ>` のあと、`dotnet build -c Release --artifacts-path $TAKE_ROOT/work/sdl3-prototype/build`
3. できた `Sdl3Prototype` を動かす。測る間は、ほかのアプリを閉じて、1つずつ動かす。
   - 絵：`shot raylib 1`・`shot sdl 1` のあと `compare 1`
   - 描く速さ：`bench raylib 1.5`・`bench sdl 1.5`
   - 間隔とキー：`pace raylib 1.5 Cap60 2 8`・`pace sdl 1.5 VSync 2 8`（方式・先に送る枚数・秒）。raylib の上限は `TAKE_FPS=124` で変えられる

## 結果（M5・内蔵 60Hz・キャンバス 2880×1620）

- 絵：1920×1080 と 2880×1620 の両方で、差は最大 1/255。
- 1枚を描く時間（2回測ってほぼ同じ）

| 場面 | raylib | SDL3 |
| --- | --- | --- |
| 音符30 | 1.0 ms | 0.3〜0.4 ms |
| 音符30・縁取り文字60個を追加 | 7.8 ms | 0.3 ms |
| 音符2000 | 4.2 ms | 3.5 ms |
| 音符2000・文字300個を追加 | 43 ms | 3.7 ms |

- 画面に出す間隔（各6〜8秒）。「絵なし」は、画面の更新1回の間に新しい絵が無かった回数。キーは、押してから、それが入った絵を送るまで（画面が光るまでではない）

| 方式 | FPS | 絵なし | キー（中央） |
| --- | --- | --- | --- |
| raylib・上限60（今のゲームの初期値） | 58.4 | 14/479 | 25.0 ms |
| raylib・上限124 | 120.0 | 0/359 | 13.0 ms |
| raylib・垂直同期 | 120.0（間隔が 4〜12ms で揺れる） | 0/479 | 12.4 ms |
| SDL3・垂直同期・先送り2 | 60.0 | 0/479 | 24.9 ms |
| SDL3・垂直同期・先送り1 | 60.0 | 0/479 | 20.6 ms |

## 分かっていないこと

- 画面が光るまでの遅れ（カメラが要る）。Windows・iPhone・Android での SDL3。
- raylib で文字が遅い原因。文字ごとに GPU へ送り直しているのが重い。Android 版の raylib に入れた変更（`glBufferData`）で速くなるかは試していない。
- 実際のゲームの画面全体。この試作は場面を1つ描くだけで、窓・全画面・日本語入力・画像の作成などは入っていない。
