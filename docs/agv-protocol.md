# AGV との通信の仕様

システム（サーバー）と AGV の間のやり取りの形式です。考え方は [domain/traffic.md](domain/traffic.md) の「AGV との通信（コマンドの受け渡し）」「AGV からの完了の通知」「AGV のエラー」に従います。

既存の AGV の通信仕様書はないので、この形式はこのシステムで決めたものです。既存の AGV とはそのままではつながりません。シミュレーターと、この形式に合わせた AGV が使います。既存の AGV やシステムと統合するときは、統合する側で形式を合わせます。

## 共通

| 項目 | 決めごと |
|---|---|
| 方式 | HTTP。AGV からシステムへ、リクエストを送る（システムから AGV へ送る経路はない） |
| データの形式 | JSON（UTF-8）。項目の名前は camelCase |
| AGV の名乗り方 | URL の中に AGV のシリアルナンバーを入れる（`/agv/{agvSerialNumber}/...`） |
| 指示の番号 | JSON の整数（64 ビット）。1 から1つずつ増える。AGV が番号を持っていないときは `-1` |
| 通知の連番 | JSON の整数（64 ビット）。AGV が付ける。1 から、すべての通知で1つずつ増える。省略できる（下の「通知の連番」） |
| 距離 | 整数、mm |
| 角度 | 整数、度。絶対角度で 0〜359 |
| パネル | パネルの ID（文字列） |
| 認証 | なし（工場内の閉じたネットワークで使う前提。2026-12-22 にユーザーが、認証は足さず、ネットワークを分けて守ると決定。守り方は docs/service.md「ファイアウォール」） |

### 応答の状態コード

| コード | 意味 |
|---|---|
| 200 | 成功（中身あり） |
| 204 | 成功（中身なし）。通知は、重複や古い通知として無視したときも 204 を返す（AGV は気にしなくてよい） |
| 400 | 形式が読めない（知らない種類、項目が足りない、壊れた内容。URL の AGV のシリアルナンバーが空白だけのときも。2026-12-21）。システムはログに残す |
| 404 | 登録されていない AGV からの通知。コマンドと位置の GET では、未登録の AGV を種類を決めないまま登録し（画面で知らせる）、種類とキャリアの種類が入るまでは切り離しの AGV と同じに答える（コマンドは空の並び、位置は 204、通知は受けて無視して 204）。自動で登録した AGV は、切り離しと同じで予約を持たず、**現場に置かれたまま動かない前提** で扱う（動かすのは、人が種類を入れ、位置リセットで切り離しから戻してから） |

## やり取りの流れ（例）

システムから AGV へ送る経路はないので、コマンドはいつも、AGV が取りに来た GET の応答で渡します。

```mermaid
sequenceDiagram
    participant AGV
    participant System as システム

    AGV->>System: GET /agv/{agvSerialNumber}/commands?lastReceived=11
    Note over System: 渡すコマンドがなければ、25秒待って空の配列を返す
    System-->>AGV: 200 commands: [ 12 motion（B へ前進、C へ前進、90度へ回転） ]
    AGV->>System: GET …/commands?lastReceived=12（次を取りに来る）
    AGV->>System: POST …/notifications motionReceived（12）
    AGV->>System: POST …/notifications moved（12、forward、B）
    AGV->>System: POST …/notifications moved（12、forward、C）
    AGV->>System: POST …/notifications rotated（12、90）
    Note over System: 最後の動作の完了で、コマンド 12 を終えたとわかる

    Note over System: 緊急停止を決めた
    System-->>AGV: 200 commands: [ 13 emergencyStop ]（取りに来ている GET に、すぐ返す）
    AGV->>System: POST …/notifications error（serverRequestedStop）
    Note over AGV: 緊急停止には完了の通知がない。かわりにアラームを発報し、エラーを通知する
```

- 再起動した AGV は、`lastReceived=-1` で取りに来て、`GET /agv/{agvSerialNumber}/position` で位置を聞きます。システムは、走りかけだった動作コマンドを渡し直しません（[domain/traffic.md](domain/traffic.md) の「動作コマンドの受信の確認」）。

## 1. コマンドを取りに来る（ロングポーリング）

```
GET /agv/{agvSerialNumber}/commands?lastReceived={番号}
```

- `lastReceived`：前回受け取ったコマンドの番号。初めて動かすときと、再起動したあとは `-1`。
- 渡すコマンドがあれば、**できたタイミングで、すぐに** 返す。
- 渡すコマンドがなければ、**25秒**（既定値。設定で変えられる）待って、空の配列を返す。
- AGV は、応答を受け取ったら、また GET を送る。

応答（200）：

```json
{
  "commands": [
    { "number": 12, "type": "motion", "steps": [
      { "action": "forward", "distanceMm": 800, "panel": "B" },
      { "action": "forward", "distanceMm": 800, "panel": "C" },
      { "action": "rotate", "heading": 90 }
    ] },
    { "number": 13, "type": "emergencyStop" }
  ]
}
```

- 1回の応答で、複数のコマンドを **番号の小さい順** に渡す。

### コマンドの種類

| `type` | 項目 | 内容 |
|---|---|---|
| `motion` | `steps` | 動作コマンド（1つの区間ぶんの動作の配列） |
| `emergencyStop` | なし | 緊急停止 |
| `alarmClear` | なし | アラームクリア |
| `positionReset` | `panel`、`heading` | 位置リセット（パネルと絶対角度を上書きする） |
| `lowerCarrier` | `heightMm`（省略できる） | キャリアを下げる。`heightMm` がなければ、AGV が高さを測る |
| `raiseCarrier` | なし | キャリアを上げる |

### 動作（`steps` の要素）

| `action` | 項目 | 内容 |
|---|---|---|
| `forward` | `distanceMm`、`panel` | 前進。次の十字のラインまでの距離と、移動先のパネル |
| `backward` | `distanceMm`、`panel` | 後退。項目は前進と同じ |
| `rotate` | `heading` | その場での回転。回転後の絶対角度 |
| `rotate_free` | `heading` | 角度を指定した、その場での回転（マニュアルで使う）。ラインを読まずに、回転後の絶対角度（0〜359度）まで回る。区間には、これ1つだけで入れる。終えたときの通知は `rotated` |
| `forward_special` | `distanceMm`、`panel` | 特殊な前進。特殊消耗品受け渡しパネルを出発するか、そこに着く前進。項目は前進と同じ。終えたときの通知は `moved`（`direction` は `forward`） |
| `backward_special` | `distanceMm`、`panel` | 特殊な後退。項目は後退と同じ。終えたときの通知は `moved`（`direction` は `backward`） |
| `rotate_special` | `heading` | 特殊消耗品受け渡しパネルで、キャリアを下ろす角度などへの、その場での回転。回転後の絶対角度（0〜359度）。`rotate_free` とは別の動作。終えたときの通知は `rotated` |

## 2. 位置を取りに来る（再起動したとき）

```
GET /agv/{agvSerialNumber}/position
```

応答（200）：システムが最後に把握していた位置。

```json
{ "panel": "A", "heading": 90 }
```

- 位置がわからない（まだ位置リセットしていない）ときは、204 を返す。

## 3. 通知（完了、エラー、充電残量）

AGV からの通知は、すべて **同じ URL** に POST する。どの通知かは、JSON の `type` で分ける。

```
POST /agv/{agvSerialNumber}/notifications
```

```json
{ "number": 12, "type": "moved", "direction": "forward", "panel": "B" }
```

- 応答は 204。

### 通知の連番（2026-12-16 に決定）

どの通知にも、**連番**（`sequence`）を添えられます（VDA 5050 の `headerId` と同じ考え方）。エラーと充電残量の通知には、コマンドの番号がないので、古いもの・同じものを見分けるのに使います。

```json
{ "type": "error", "kind": "bumperPressed", "sequence": 42 }
```

- `sequence` は 64 ビットの整数で、**1 から、AGV ごとに、すべての通知で1つずつ増やします**（通知の種類ごとには分けません）。届かなかった通知を送り直すときは、**同じ連番** で送ります。
- **省略できます**（連番を送らない AGV）。省略した通知は、今までどおりに扱います（古いものを見分けません）。添えてあって読めない（整数でない、1 より小さい）ときは、通知ごと読めないものとして 400 を返します。
- システムは、AGV ごとに、受けた連番を覚え、次の通知を **捨てます**（応答は 204。ログに残すだけで、画面では知らせません）。
  - **充電残量**：受けた充電残量と同じ連番（重なり）か、それより前の連番（古い）。
  - **エラー**：受けたエラーと同じ連番（重なり）か、それより前の連番か、**エラーを解いた通知（`alarmCleared`、`positionResetCompleted`）より前の連番**（解いたあとに、古いエラーで止めないため）。
  - 完了の通知（`moved` など）は、今までどおり、コマンドの番号で照らし合わせます（連番では捨てません）。エラーを解いた通知の連番は、覚えるだけに使います。
- **連番が戻ったとき（AGV を再起動した）**：次のどちらかで、覚えを捨てて数え直します（もと確認待ち C15-a。推奨で決定（2026-12-17。覆せます））。
  - 連番 `1` の通知が届いた（受けて、そこから数え直す）。
  - 前回受け取った番号なし（`lastReceived=-1`）で、コマンドを取りに来た（再起動した AGV は、こうして取りに来る）。
- 覚えは、メモリーにだけ持ちます。システムを再起動したら、まだ何も受けていないところから数えます（再起動の前の通知は、届いても古いかを見分けられないので、受けます）。

### 完了の通知

| `type` | 項目 | 内容 |
|---|---|---|
| `motionReceived` | `number` | 動作コマンドを受け取った（受信の完了） |
| `moved` | `number`、`direction`（`forward` / `backward`）、`panel` | 前進・後退を1つ終えた。着いたパネル |
| `rotated` | `number`、`heading` | 回転を終えた。回転後の絶対角度 |
| `carrierLowered` | `number` | キャリアが下がった |
| `carrierRaised` | `number` | キャリアが上がった |
| `carrierHeightMeasured` | `number`、`heightMm` | キャリアを下げる高さを測った |
| `alarmCleared` | `number` | アラームクリアを終えた |
| `positionResetCompleted` | `number` | 位置リセットを終えた |

- `number` には、そのコマンドの番号を入れる。

### エラーの通知

```json
{ "type": "error", "kind": "bumperPressed" }
```

| `kind` | エラー |
|---|---|
| `crossMissed` | 十字の検出漏れ |
| `crossFalselyDetected` | 十字の誤検出 |
| `bumperPressed` | バンパースイッチが押された |
| `communicationLost` | 通信が切れた（通信が戻ったときに通知する） |
| `batteryDepleted` | 充電切れ |
| `motorDriverError` | モーターのドライバーのエラー |
| `hardwareError` | ハードウェアのエラー |
| `serverRequestedStop` | サーバー要求エラー停止（緊急停止を受けたとき） |

### 充電残量の通知

```json
{ "type": "battery", "percent": 57, "charging": true }
```

- 残量か、充電しているかが変わったときに送る。`percent` は 0〜100 の整数。
- `charging` は、充電ピンから充電している（電流が流れている）か（2026-12-09 に追加。docs/domain/dispatching.md「充電しているかの見分け方」）。省略できる（改修前の AGV）。省略したら、システムは充電しているかを「わからない」として扱い、前に届いた値も使わない。
