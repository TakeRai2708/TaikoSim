# ぷちキャラの試し方

スキンを有効にして「モード選択」→「着せ替え」→「ぷちキャラ」を開く。上下で「もちリーフ」に合わせると、名札の上で試着できる。ドンか Enter で適用する。「なし」で外せる。既存プレイヤーは自動で装着しない。

## 素材の追加

ゲームを閉じて次のいずれかにキャラ名のフォルダを作る。同じ名前がある場合は上から優先される。

- スキン内の `Image/99.Common/PuchiChara/`
- スキン内の `Image/99.Common/Cosmetic/PuchiChara/`
- exe の横の `Global/PuchiChara/`

フォルダに透過 PNG を入れる。1枚か横並びなら `Chara.png`、連番なら同じサイズの `0.png`、`1.png`…の順に隙間なく置く（最大240枚）。両方ある場合は Chara.png 優先。512×256 は [OpenTaiko の標準画像仕様](https://github.com/0auBSQ/OpenTaiko/blob/main/OpenTaiko/docs/guides/puchicharas.md) に合わせて横2コマとする。Metadata.json、解禁条件、能力、音声は読み込まない。

任意で同じ場所に `Config.json` を置ける。例は横2コマ用。

```json
{
  "charaImageCount": 2,
  "charaSizeWidth": 256,
  "charaSizeHeight": 256,
  "ensoGameX": [77, 77],
  "ensoGameY": 107,
  "ensoGameScale": 0.66,
  "motion": 1,
  "fps": 4
}
```

- 512×256 を1枚で使うときは charaImageCount だけを 1 にしてサイズ指定を省く。
- 座標は1920×1080基準の左上。省略すると、どんちゃんの左に少し重なって立つ。X・Y・Scale の前は sideSelect、entry、songSelect、ensoGame、result、localResult、danSelect、danResult。数値1つで共通、配列で1P・2P個別。試着は着せ替え画面専用の位置。
- motion は0で静止、1で通常。fps はメニューのコマ送り速度（最大60）。省略時は1秒で1周。演奏中は直前の有効な小節線とそのBPMで1拍1周。3・4レーンで自分の段が上に動くときは非表示。通信相手の素材は共有しない。
- スキンなし、システムスキンでは非表示。試作素材「もちリーフ」はこのプロジェクト用に作成。

## 確認

Linux で本体の Release ビルド後、リポジトリ直下から `dotnet run --project tools/puchi-check -c Release`。末尾に `-- 出力先フォルダ` を追加すると120 BPM相当の通常・ゴーゴー・コンボ・ミスを各60枚、合計240枚の PNG に出力する。確認用に背景、影、拡大を加える。Windows実機では試着と保存、再起動、1P・2P、特訓の一時停止、段位の曲切り替えを確認する。
