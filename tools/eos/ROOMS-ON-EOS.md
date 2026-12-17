# EOS でルームを動かす（サーバーなし）— 作りかけ

作成：2026-12-16（JST）／書いた人：Claude Code
状態：**一部は確認済み・EOS の部分は未確認（作りかけ）**

目的：たけらいの「サーバー立てるのめんどい」を解決する。中継サーバー（`tools/duel-server`）を動かさずに、EOS の P2P でルーム・曲の配布・みんなで演奏をする。

## しくみ

```
ルームを作った人の PC（ホスト）                     ほかの人の PC
┌──────────────────────────────┐                 ┌──────────────────────────┐
│ RoomPanel → RoomClient        │                 │ RoomPanel → RoomClient    │
│   └ LocalRoomTransport ──┐    │                 │   └ PacketRoomTransport   │
│                          ▼    │   EOS の P2P     │       （要求をパケットに分ける）│
│ RoomCore（ルームの処理）◀── RoomHostService ◀────┼──── EosPacketChannel        │
│                               │  （約1KBずつ）    │                          │
└──────────────────────────────┘                 └──────────────────────────┘
```

- **RoomCore**（`TakeTaikoSimulator/Online/RoomCore.cs`）：ルームの処理の本体。中継サーバーもこれを使う（`tools/duel-server/Lobby.cs` は HTTP との橋渡しだけ）。なので、EOS でも中継サーバーでも、ルームの動き（合言葉・招待コード・配布・みんなで演奏）は同じ。
- **ホスト**：ルームを作った人の PC で RoomCore を動かす。ほかの人からの要求に答える（`RoomHostService`）。
- **パケット**：要求・答えを 1100 バイトずつに分けて、番号をつけて送る（`PacketFraming`。EOS の P2P の1パケットの上限は 1170 バイト）。
- **ルームID**：`ホストの ProductUserId.ルームID`（招待制は `ホストの ProductUserId.ルームID.コード`）。「ルームIDをコピー」で、この形でコピーされる。
- **EosPacketChannel**（`TakeTaikoSimulator/Online/EosPacketChannel.cs`）：EOS の P2P で、パケットを実際に送る・受け取る。**ここだけが EOS の SDK を使う。**

## 確かめたこと（2026-12-16、Linux・.NET 10.0.115）

| 項目 | 結果 |
| --- | --- |
| ゲーム本体のビルド（EOS なし） | PASS（エラー0） |
| `tools/room-check`：ルームの全テスト（公開・合言葉・招待制・配布・改ざん検出・みんなで演奏）を、**中継サーバー／サーバーなし（RoomCore を直接）／パケット（PC の中の仮のネットワーク）** の3通りで | PASS |
| `tools/room-check`：パケットの分け方（順番がばらばらでも組み立てる・こわれたものを受け付けない）、ホストの PC がホストになる流れ、約3MB の曲の配布、ホストがいなくなったら約8秒で失敗 | PASS |
| EOS の部分（`EosPacketChannel.cs`・`EosLogin.cs` の追加）を、**Claude が想定した EOS の型**に対してコンパイル | PASS（文法・つじつまだけ。本物の SDK とは未確認） |

## 確かめていないこと

- **本物の EOS SDK でのコンパイル。** EOS の C# SDK の書き方（メソッド名・引数・`ref`/`out` の付き方）は版によって違う。記憶で書いたので、合わないところがあるはず。
- EOS の P2P で実際にパケットが届くか（NAT をこえるか、EOS の中継を使うか）。
- **曲の配布（最大 32MB）を P2P で送る速さ。** 3万個ほどのパケットになる。EOS の P2P に送る量の上限があるかは未確認。遅すぎるなら、配布だけは別の方法（EOS の Player Data Storage など）を考える。
- 送信の列がいっぱいのとき（`LimitExceeded`）の動き。

## 試し方（たけらいの PC で）

1. `External/EOS` に SDK を置いた状態で、`-p:EnableEosRooms=true` を付けてビルドする。
   ```powershell
   dotnet build ./TakeTaikoSimulator/TakeTaikoSimulator.csproj -c Debug -p:EnableEosRooms=true
   ```
   コンパイルエラーが出たら、エラー文をそのまま Claude に貼る（`EosPacketChannel.cs` を本物の SDK に合わせて直す）。
2. `%LOCALAPPDATA%\TakeTaiko\eos.txt` に1行足す。
   ```text
   RoomBackend=eos
   ```
3. **PC を2台**用意する（EOS のログインは PC ごとの「端末ID」なので、同じ PC で2つ起動すると同じ人になって、自分にはつながらない）。
4. 1台目：「オンライン」→ EOS ログイン成功を確認 →「ルームを作る」→「ルームIDをコピー」。
5. 2台目：「ID・招待コードで参加」にそのルームIDを貼って参加する。
6. 曲の配布 → 受信、「みんなで演奏」を試す。ログ（`Logs\TaikoSimLog_…\System\TaikoSim.log`）も保存しておく。

## 今の制限

- **公開ルームの一覧は出ない**（EOS のときは、ルームIDを受け取って入る）。一覧には EOS の Lobby（検索）を使う予定。
- **1対1対戦（合言葉で相手を探す方式）は、まだ中継サーバーだけ。** EOS のときは「1対1対戦」のボタンを出さず、2人のルームで「みんなで演奏」を使うよう案内する（12/17）。合言葉で探すには EOS の Lobby の検索が要る。
- みんなで演奏の AUTO（12/17）は EOS でもそのまま使える（ホストの PC で計算して、ホストの RoomCore に入れるだけ）。
- ホストがゲームを閉じると、そのルームは終わる（ほかの人の問い合わせは約8秒で失敗し、「ルームが終わりました」になる）。
- P2P では、つながった相手どうしに IP アドレスが見えることがある。気になるなら EOS の「中継だけを使う」設定（`SetRelayControl` の ForceRelays）を検討する。

## 次にやること

1. 本物の SDK で `EosPacketChannel.cs` をコンパイルできるように直す。
2. PC 2台で、ルームに入る・配布・みんなで演奏を確かめる。配布の速さを測る。
3. EOS の Lobby で公開ルームの一覧を出す。
4. 1対1対戦も RoomCore の「みんなで演奏」（2人）で動かせば、中継サーバーなしで全部そろう。
5. ここまでできたら、配布物に EOS を入れる（`tools/eos/README.md` の「中間版」の手順のあと）。
