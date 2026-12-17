# Windows x64 用 ANGLE の更新

[Electron 43.10.0 win32-x64](https://github.com/electron/electron/releases/download/v43.10.0/electron-v43.10.0-win32-x64.zip) の直下から次の3本をそのまま取り出す。
[公式 SHASUMS256.txt](https://github.com/electron/electron/releases/download/v43.10.0/SHASUMS256.txt) で ZIP を検証する。
45.6.2 の同名プラットフォーム用 ZIP には ANGLE の2本がない。

| ファイル | 版 | SHA-256 |
| --- | --- | --- |
| libEGL.dll | ANGLE 2.1.28111 (2302f94ed489) | 1913c958a74d6f705efa6b78eb133954aa35dceb78770e89646d8955b40ebf4a |
| libGLESv2.dll | ANGLE 2.1.28111 (2302f94ed489) | 61be6b44fe6a990f78cc561a19a094b11322671272438e4148f704e7aef0626f |
| vulkan-1.dll | Vulkan Loader 1.4.352.0 | 24860dc537bbd28ff4585715d1ba92e81ec79888132255fd9aac1bc73ddce68a |

3本は TakeTaikoSimulator に置き、更新処理の RuntimeFiles に合わせて名前を維持する。
raylib_angle.dll は既存の raylib 6.0 ES3 版を使用する。リポジトリ直下で
`bash tools/angle-build/check-imports.sh` を実行し、GNU objdump で名前を照合する。
候補の libGLESv2.dll のパスも引数に指定できる。今回の合格値は imports=94 missing=0。
再ビルドが必要な場合のみ `bash tools/angle-build/build.sh "$PWD/TakeTaikoSimulator/libGLESv2.dll"` を使う。

## Windows での確認

通常のPCと症状が出たPCで、各方式を個別に試す。

1. 「設定」→「画面」→「描画方式」で DirectX 11 を選び、適用して再起動する。
2. 起動中の応答なしの有無、最初の画面までの時間を記録する。ログの `[Graphics]` で描画先が Direct3D11、GL_VERSION が ANGLE 2.1.28111 を含むことを確認する。
3. 選曲の移動・決定・戻ると演奏中の面・縁の反応を確認する。再起動時に OpenGL へ戻った場合は理由を記録する。
4. Vulkan に切り替えて同じ確認を行う。描画先が Vulkan になっているか確認する。OpenGL で起動した結果は対象方式の成功に数えない。
