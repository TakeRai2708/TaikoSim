# TakeTaiko PDCA 作業記録・AI引き継ぎ

開発ルール：[PDCA-DEVELOPMENT.md](PDCA-DEVELOPMENT.md)
既知の不具合・調査結果：[KNOWN-ISSUES.txt](KNOWN-ISSUES.txt)

## 使い方

- 作業開始時に、進行中の項目と最新 master を確認し、担当・基点 SHA・対象範囲を記録する。
- 各サイクルは PDCA-DEVELOPMENT.md のテンプレートを使用する。検証結果と次の Plan は必ず残す。
- 完了後も履歴を消さない。次の担当者は未完了・実機確認待ち・ブロックの項目から確認する。
- 現在の課題を選ぶ前に KNOWN-ISSUES.txt の記録が最新コミットにも当てはまるかを確認する。
- このログに秘密鍵・トークン・個人情報・非公開のユーザーデータを記録しない。

## 現在の引き継ぎ

| ID | 対象 | 状態 | 次の作業 |
| --- | --- | --- | --- |
| PDCA-20261130-01 | PDCA開発ルールの導入 | 完了 | 次回の開発依頼からPDCAを適用 |
| REVIEW-20261130-01 | 初回AI相互レビュー | Claude回答待ち | [AI-REVIEW.md](AI-REVIEW.md) に独立評価・反論・次のPlanを記録 |
| PDCA-20261130-02 | TakeAudio Engine 試作 01 | Windows実機確認待ち | 3方式の同条件計測とWindows Native AOT publish。設計・コマンドは [試作README](tools/takeaudio/README.md) |
| PDCA-20261130-03 | TakeAudio比較ツールの測定条件 | Windows実機確認待ち | 同じ出力先が選ばれることと、負荷時の中断条件を実機で確認 |
| PDCA-20261130-04 | 使用中の音声エンジン表示 | Windows実機確認待ち | 設定での切り替えと実機の出力切り替えを確認 |

## サイクル履歴

### PDCA-20261130-01 — PDCA開発ルールの導入

- 日付 (JST)：2026-11-30
- 担当 AI：ChatGPT
- 基点 master：537f873478b725787bbfeda02a2a095e73588295（作業開始時に確認）
- 対象：PDCA-DEVELOPMENT.md、PDCA-LOG.md、AGENTS.md

**P**：複数AIで開発する際、調査・実装・検証・再改善を継続できる共通手順を用意する。ユーザーに不要なデバッグ作業を負担させず、未検証の結果を成功扱いしない。合格基準は、共通ルール、検証基準、記録テンプレート、AGENTS.mdからの参照を用意すること。

**D**：PDCA開発ルールと引き継ぎ記録を追加し、AGENTS.mdの入口から読める構成にする。ゲームのコード、既存不具合の状態、リリースは変更しない。

**C**：masterから3ファイルを再取得し、AGENTS.mdの必読リンク、PDCAの4段階とテンプレート、初回記録、既存Git権限ルールの維持を確認（PASS）。ゲームのビルド・実機検証は文書のみの変更のため N/A。

**A**：次回の具体的な開発依頼からPDCAを開始する。既存課題は最新のコード・証拠を確認してから採用する。まだ新たなゲーム修正や測定は開始していない。

### PDCA-20261130-02 — TakeAudio Engine 試作 01

- 日付 (JST)：2026-11-30
- 担当 AI：Codex
- 状態：Windows実機確認待ち
- 優先度：P1
- 基点 master SHA：`176eb4677bffd17a8d8b6f7e180abe5805d6fbbc` / 作業ブランチ：`codex/takeaudio-prototype`
- 対象：`tools/takeaudio/`、本記録、`AI-REVIEW.md`、`KNOWN-ISSUES.txt` の追記
- 関連課題：`AUDIO-TAKEAUDIO-001`、`TEST-RECORD-20261130`

**P**
- BASSの完全撤廃に向け、本体から独立した低遅延のWASAPI共有出力を作る。本体のBASS通常は伴奏をBASSmix・打音を直接サンプル再生、WASAPI共有は両方をBASSmixで混ぜてBASSWASAPIへ渡している。これを比較条件にする。
- 作業開始時のツリーに既存変更はなく、GitHub APIに開いているPRはなかった。11/26〜27の録画測定は対象コードと条件が異なるため、今回の比較値は取り直す。
- 試作の暫定合格基準は、依存を本体へ導入せずビルドと自動試験が通り、Windowsで同じ合成音の欠落・内部発音遅延・CPU負荷を比較できること。実測で次段階へ進む基準は [試作README](tools/takeaudio/README.md#windowsでのbass比較) に記録。

**D**
- BASSを参照しないエンジンを追加。WASAPI直接呼び出し、約3 msの要求周期と標準周期へのフォールバック、MMCSS、固定長のPCMミキサー、IAudioClockの時刻を実装。
- 比較ツールに、TakeAudio・BASS通常・BASSのWASAPI共有の3経路と、同じQPC軸のループバック測定を追加。PCM、周期、キューの並行処理・割り当て、出力変換、ABI、打音検出を合計13項目でセルフテストする。
- 本体のプロジェクト・コード・旧設定・同梱DLLには差分がない。

**C**

| 検証項目 | 変更前 | 変更後 | 結果・証拠 |
| --- | --- | --- | --- |
| 試作Releaseビルド | 試作なし | 0エラー / 0警告 | PASS / Linux x64、SDK 10.0.404、`-warnaserror` |
| 試作のセルフテスト | 試作なし | 13/13 | PASS / JIT。合成PCMレンダーのみを1万回呼んだ測定区間は0 B割り当て |
| Linux x64 Native AOT | 試作なし | ELF生成、13/13 | PASS / SDK 10.0.404、GCC。MSBuildのILLink子タスク起動に失敗したため、一時ターゲットで `ComputeManagedAssemblies` を同じプロセスに登録して再実行。リポジトリにこの回避設定は追加していない |
| Windows x64向け通常publish | 試作なし | 0エラー / 0警告、x64 EXE生成 | PASS / Linuxから生成。比較用BASS DLL 3点は本体配布元とバイト一致 |
| ゲーム本体 Windowsターゲット | 0エラー | 0エラー / 既存警告3件 | PASS / SDK 10.0.404、`EnableWindowsTargeting=true`。本体コードに差分なし |
| `tools/training-check` | 本体コード同一 | 54項目 | PASS / Linuxソースビルドの部品テスト |
| `tools/record-check` | CS0117 | 同じCS0117 | FAIL / `LocalSession.Don` が現行APIに存在せず、基点の別worktreeでも同じ行で失敗 |
| Windows x64 Native AOT | 試作なし | LinuxからのpublishはSDKが停止 | NOT RUN（実機） / `Cross-OS native compilation is not supported`。WindowsとC++ツールチェーンが必要 |
| 同条件のBASS比較・Windows実発音 | 比較未実施 | 実測未取得 | NOT RUN / Windows実機・音声端末なし。ループバックと実際の聴感はそれぞれ未確認 |

**A**
- OS判定の解析警告で厳格ビルドが止まったため、Windows専用注釈を実行時ガードの内側へ移した。その後0警告を確認。レビューで、要求を取り込む直前にレンダー時刻を取得すると、並行投入で待ち時間が負になり得ることを見つけた。取り込む要求を確定してから時刻を採るよう修正し、並行試験に時刻順序の検査を追加した。
- 残る課題は `AUDIO-TAKEAUDIO-001` を参照。次は同じ機器で通常版とAOT版を起動し、3経路のループバック、無録音でのプロセスCPU、負荷時の音切れ、端末の切断を検証する。その結果を基に、既存の曲時計、デコード、シーク、速度変更、設定の互換性を設計する。
- 作業はローカルブランチ。リモートへのpush、masterへのmerge、配布は未実施。

### PDCA-20261130-03 — TakeAudio比較ツールの測定条件

- 日付 (JST)：2026-11-30
- 担当 AI：Codex
- 状態：Windows実機確認待ち
- 優先度：P2
- 作業ブランチ：`codex/takeaudio-prototype`
- 基点：添付の試作コミット `b6cc8d0`。GitHub上の同一ツリーは `aa7d093`
- 対象：`tools/takeaudio/Probe/`、試作README、引き継ぎ記事。関連課題 `AUDIO-TAKEAUDIO-001`

**P**
- 再生機器IDを取得できない場合にループバックが照合を飛ばす。BASSの既定出力の別名を避け、実際の出力機器を照合する。
- 測定スレッドが止まると、期限を過ぎた打音要求が連続で送られる。発音要求の間隔を保つため、タイマーが予定から25 msを超えて遅れた場合は測定を中断する。

**D**
- BASS通常モードは起動時に既定の実機を開く。再生機器IDが空、未取得、または録音機器と異なる場合はループバックを開始しない。
- 発音要求の直前に予定との差を確認し、25 msを超えていれば終了コード1で中断する。機器IDの比較と時刻の境界を実コードのセルフテストに追加。

**C**
| 検証項目 | 変更前 | 変更後 | 結果 |
| --- | --- | --- | --- |
| Releaseビルドと通常版セルフテスト | 0エラー / 0警告、13/13 | 0エラー / 0警告、15/15 | PASS / Linux、SDK 10.0.404 |
| Linux x64 Native AOT セルフテスト | 13/13 | 15/15 | PASS / SDK 10.0.404、GCC、PDCA-20261130-02と同じ一時MSBuildターゲット |
| Windows x64向け通常版の生成 | 生成済み | 生成済み | PASS / Linuxからのクロスビルド |
| 3経路の出力と発音遅延、Windows Native AOT | 未実施 | 未実施 | NOT RUN / Windowsと音声機器が必要 |

**A**
- Windowsの既定出力が固定されるか3経路で確認し、負荷時の中断率も記録する。25 msは測定を打ち切るための暫定基準とし、BASSとTakeAudioの発音遅延の比較には有効な試行を使う。
- パッチとソースZIPを照合し、試作16ファイルをGitHub上のブランチへ復元。測定ツールの修正を同ブランチに追加する。

### PDCA-20261130-04 — 使用中の音声エンジン表示

- 日付 (JST)：2026-11-30
- 担当 AI：Codex
- 状態：Windows実機確認待ち
- 作業ブランチ：`codex/takeaudio-prototype`（基点 `3036036`）
- 対象：`GameConfig`、`SettingsOverlay`、`Game`、`AudioManager`

**P**
- デバッグ中にゲーム画面で使用中のエンジンと出力方式を確認できるようにする。選んだ方式の初期化に失敗した場合はフォールバック後の方式を表示する。
- 設定を保存でき、従来の設定ファイルでは既定でOFF。右上に表示し、既存の負荷表示と重ならないようにする。

**D**
- 設定の「デバッグ → 画面に出す」に「使用中の音声エンジンを表示」を追加。設定内にも現在の状態を表示する。
- ゲーム画面のラベルは `IsAvailable`、`CurrentType`、`LowLatencySharedActive` から表示する。フルスクリーン設定中は設定内の表示を使う。TakeAudio試作は引き続き比較ツールで再生する。

**C**

| 項目 | 結果 |
| --- | --- |
| ゲーム本体のWindowsターゲットReleaseビルド | PASS / 変更前後とも0エラー、既存警告3件 |
| 設定の保存互換、全出力方式、フォールバック、利用不可のラベル | PASS / 12項目。実際の管理クラスとソース生成JSONを使用 |
| 1080p・720p・540pでの描画、ON/OFF、負荷表示との間隔 | PASS / Linux EGL・Raylib 18項目。720p・540pでは本体キャンバスを縮小する工程も再現 |
| Windows実機の設定操作・描画・音声、Windows Native AOT | NOT RUN / Linux検証環境 |

**A**
- 右上表示と負荷表示の間隔を画素で確認。既存の画面構成では全画面設定が開ききってから `IsFullScreen` が有効になり、小さいウィンドウでは1080pキャンバスを最後に縮小する。そのため描画検証側の設定状態と縮小手順を本体に合わせて再試験した。
- Windows実機では設定の切り替えと出力変更後のラベルを確認する。TakeAudioを本体に接続する段階で `CurrentEngineLabel` が実際に選ばれたエンジンを示すように更新する。
