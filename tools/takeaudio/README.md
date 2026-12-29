# TakeAudio Engine 試作 01

TakeTaiko専用の音声エンジン。最初の試作は本体から独立して動作する。エンジンのプロジェクトに NuGet の音声ライブラリ依存はなく、BASS は比較ツールの BASS モードが使う。本体の設定、音声、判定、更新資産は従来の経路で動く。

## 設計

- **出力**はWindows の既定のマルチメディア用出力を選ぶ。端末のミックス形式で `IAudioClient3` のイベント駆動共有ストリームを開き、約3 msを要求する。機器の基本周期の整数倍へ切り上げ、許容範囲に収める。初期化の HRESULT が失敗なら新しい `IAudioClient` で標準共有に戻る。
- **ミックス**では出力と同レートのステレオPCMを先にメモリへ用意する。1つのミキサーでループ音と打音を最大32声まで混ぜる。63件まで待てる固定長キューを通し、音声スレッドはロックを取らず、次に書けるブロックの先頭から発音する。同時発音枠を使い切ったときは新しい要求を落とす。
- **レンダー**ではCOMを専用スレッド内で生成・解放する。MMCSSの `Pro Audio` に登録し、登録結果を計測に残す。初回は無音で供給し、その後は空きフレームにだけ書く。端末出力は32ビットfloatと16ビットPCM。モノラルは左右を平均し、前方左右を持つ多チャンネル形式では前方2chだけに出す。
- **時間**を追跡するために、`IAudioClock` の位置、周波数、同時刻のQPCを記録する。打音マーカーは `ReleaseBuffer` が成功してから公開する。要求受付、ミックス開始、書き込み成功の時刻を別々に記録する。実際に鳴った時刻の照合にはデバイス時計とループバックを使う。
- キャンセルと**エラー**のどちらでも要求受付を閉じ、未書き込みの打音を終了として通知する。`Ready` は初期化、`Completion` は通常停止または異常終了を示す。端末変更時の自動復帰は統合前に実装と検証が必要。
- `outputGain` はミックス後の固定ゲイン。既定は1で、比較の音量は従来どおり。最終保護で切り詰めたサンプル数を `clipped_samples` に記録する。
- **Native AOT**に向けて、COMのvtableを直接呼び、Win32への呼び出しは `LibraryImport` で生成する。エンジンではランタイムマーシャリングを無効にしている。Windows実行の状況は [PDCAの検証結果](../../PDCA-LOG.md) を参照。

Microsoftの該当仕様：[WASAPIの低遅延化](https://learn.microsoft.com/windows-hardware/drivers/audio/low-latency-audio)、[IAudioClient3](https://learn.microsoft.com/windows/win32/api/audioclient/nn-audioclient-iaudioclient3)、[IAudioClock::GetPosition](https://learn.microsoft.com/windows/win32/api/audioclient/nf-audioclient-iaudioclock-getposition)、[ループバック](https://learn.microsoft.com/windows/win32/coreaudio/loopback-recording)。

## ビルド・セルフテスト

リポジトリのルートで実行する。.NET 10 SDK が必要。

```powershell
$probe = "./tools/takeaudio/Probe/TakeAudio.Probe.csproj"
dotnet build $probe -c Release -warnaserror
dotnet run --project $probe -c Release --no-build -- self-test
```

PCM、キュー、周期選択、COM ABIの配置、ループバック検出器はLinuxでもセルフテストできる。Windows x64のNative AOT実行ファイルを作るには、WindowsのVisual Studio C++デスクトップツールチェーンを使用する。

```powershell
dotnet publish $probe -c Release -r win-x64 -p:PublishAot=true -warnaserror -o ./tools/takeaudio/Probe/bin/aot
./tools/takeaudio/Probe/bin/aot/TakeAudio.Probe.exe self-test
```

## WindowsでのBASS比較

1秒周期の110 Hzの伴奏に、15 msの2 kHzマーカーを毎秒4回重ねる。3方式とも同じ式で作った16ビットPCMを使う。BASS通常モードのミキサーは本体と同じ44.1 kHzで、共有の2方式は機器のレートを使う。レート変換の影響も外したい場合は、Windowsのミックス形式を44.1 kHzにそろえて測る。

| コマンド | 再生経路 |
| --- | --- |
| `takeaudio` | TakeAudio Engine の直接WASAPI共有。同じミキサーで伴奏と打音を出す |
| `bass-shared` | 本体の「WASAPI 共有」に対応。BASSmix + BASSWASAPI。約3 msのイベント方式を試し、失敗時は標準共有 |
| `bass` | 本体の「BASS」に対応。伴奏はBASSmix、打音はBASSの直接サンプル再生 |

同じ既定出力、音量、サンプルレート、負荷で順に実行する。ブラウザーなどの音が混ざると検出値が変わるので、測定中は他の音を止める。`--loopback` は Windows 10 1703 以降。ASIO、排他、DirectSound は今回の比較範囲外。BASS通常モードは起動時に既定の実機を開く。ループバック計測は再生と録音の機器IDが一致する場合に実行する。

```powershell
$probe = "./tools/takeaudio/Probe/TakeAudio.Probe.csproj"
foreach ($mode in "takeaudio", "bass-shared", "bass") {
    dotnet run --project $probe -c Release --no-build -- $mode 30 --loopback > "$mode.csv" 2> "$mode-summary.txt"
    if ($LASTEXITCODE -ne 0) { throw "$mode の測定が失敗しました。$mode-summary.txt を確認してください。" }
}
```

- 3方式とも高精度の待機タイマーを優先する。要約の `high_resolution_timer` で使用状況、`timer_fallback_error` で作成失敗時のWin32エラーを確認できる。250 msごとの発音要求には同じ0〜19 msのずれを付け、10 msなどの周期の同じ位置ばかりを測らない。
- **内部遅延**は要約の `request_to_loopback_ms` の中央値、p95、p99、最大値を比較する。2 kHzの成分と減衰を確認し、打音と認識したら最初のしきい値越えのQPCを使用する。キャプチャ側の読み出し時刻は使わない。`queue_to_mix_ms` と `mix_to_submit_ms` で、ミックス待ちと書き込み時間を追える。CSVには要求と観測を1行に記録する。`trigger_lateness_ms` は発音要求の予定時刻との差で、内部遅延に含めない。発音要求が予定より25 msを超えて遅れた場合や、未検出、余計な検出、録音の異常、発音拒否、飽和があった場合は終了コード1。同じ測定版・音量で比較する。
- **CPU負荷**は `--loopback` を外して別々のプロセスで測る。出力が落ち着くまで約1秒待ち、各プロセスの `process_cpu_ms / wall_ms` を比べる。これはプロセス内のCPU時間になる。Windowsのオーディオサービスを含めた比較には同条件のETWを追加する。
- **安定性**は、比較順を交代しながら30秒を各3回、普段の負荷で30分を実行。試作は `gaps_over_two_periods` と `max_event_gap_ms` を記録する。`empty_padding_writes` はパディングなしで書いた回数であり、機器の音切れの件数には使わない。停止・再起動、出力端末の切断・再接続も確認する。
- ループバックはWindows内部の比較。**機器から聞こえる遅延**にDAC、Bluetooth、ヘッドホンを含める場合は、発音要求と同期した基準パルスと物理出力を同じレコーダーの2chに入れて別に採る。譜面と曲の同期は本体へ接続した段階で [既存の遅延測定](../latency-check/README.md) と併用する。
- `takeaudio ... --default-period` で標準周期との再比較ができる。`bass` / `bass-shared` は `--bass-buffer-ms N` が使える（0は本体同様に自動、共有側が短周期で開けない場合に指定値を使う）。機器、音量、周期、バッファ、Windowsのバージョン、バックグラウンド負荷を結果とともに残す。

### 演奏中の短い先読み（1周期分）を測る

- `takeaudio 30 --loopback --trim-queue`（2周期分）と `takeaudio 30 --loopback --short-queue`（1周期分）を続けて測り、`request_to_loopback_ms` を比べる。`dropouts` が音切れの回数、`short_queue_fallbacks` が元の長さに戻した回数。

### TakeAudioの周期と先読みを確認する

- `period_range_rate_hz` と `min_period_frames`、`fundamental_period_frames`、`default_period_frames`、`max_period_frames` が出力形式の許容周期。`requested_period_frames` が選んだ要求値で、`active_period_frames` と `active_period_rate_hz` は開始直後に取得した実周期。取得できない場合は実周期の欄が空になり、`period_ms` は従来の推定値を使う。初期化や取得の結果は `fallback_hresult` と `active_period_query_hresult` で確認する。
- `--trim-queue` を付けると、取得した実周期の2回分を上限に先読みする。48 kHz・10 ms周期・1056フレームの機器なら目標は960フレーム（20 ms）。取得できないときは既定容量で再生する。パディングが一度でも空になれば、その試行中は既定容量に戻る。`queue_target_frames` と `queue_final_frames` を見て、`queue_trim_reverted=True` の試行は先読みを縮めたまま完走できなかったものとして記録する。

```powershell
dotnet run --project $probe -c Release --no-build -- takeaudio 30 --loopback --trim-queue > "takeaudio-trim.csv" 2> "takeaudio-trim-summary.txt"
```

発音要求タイマーを変更した版では、BASS共有とTakeAudioの通常・先読み短縮をすべて同じ版で測る。Windowsの [許容周期](https://learn.microsoft.com/windows/win32/api/audioclient/nf-audioclient-iaudioclient3-getsharedmodeengineperiod)、[実周期](https://learn.microsoft.com/windows/win32/api/audioclient/nf-audioclient-iaudioclient3-getcurrentsharedmodeengineperiod)、[高精度タイマー](https://learn.microsoft.com/windows/win32/api/synchapi/nf-synchapi-createwaitabletimerexw) のAPI仕様を参照。

次の試作へ進む暫定基準は、主比較の `bass-shared` と同条件で30秒×3回すべて欠落0、TakeAudioの内部遅延p99（3回の中央値）がBASS共有のp99（3回の中央値）を1 ms超上回らないこと。30分の負荷試験で欠落・聞こえる音切れ・クラッシュが0件であることも確認する。これらは設計時に置いた目標値で、Windowsの実測によって見直す。

## Claudeへの引き継ぎ

実測から決めた構成、遅延の内訳、音質と安定性の基準は [基本設計](ARCHITECTURE.md) を参照。本体は [試験導入手順](GAME-INTEGRATION.md) に沿って、生成PCMの曲時計と停止・再開から着手する。

- `Engine/WasapiNative.cs` がWindows ABI、`Engine/WasapiEngine.cs` が出力とクロック、`Engine/PcmMixer.cs` がPCM混合。変更後はまず `self-test` を実行し、Windowsでは実ファイルのNative AOT publishと3経路の比較も行う。
- 試作のPCMはオンメモリで、任意のサンプルレートからの変換、OGG/MP3/WAVなどのファイル読み込み、曲のストリーミング、シーク・一時停止・速度変更は次段階。組み込み音、音色、スキン音源、メニューBGM、プレビュー、段位曲間、特訓、演奏2P、オフセットの互換性をテスト項目にする。
- 本体の試験設定は、既存の出力方式の列挙値・保存形式を維持したまま追加する。排他・ASIOも含む互換性と移行基準を確認し、BASS依存の完全撤廃に進む。
