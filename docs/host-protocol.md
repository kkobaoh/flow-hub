# 上位システムとの通信の仕様

システム（サーバー）と上位システム（MES など）の間の、搬送の頼みと報告のやり取りの形式です。考え方は [domain/host-link.md](domain/host-link.md) の「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」（「上位からの搬送の頼み」「上位への報告」「上位との通信の方式」）に従います。

半導体の上位システムと搬送システムの間の規格（SEMI E82）の考え方を参考に、**このシステムの言葉で決めた形式** です（規格どおりではありません）。今あるのは、**ワークの搬送（スタンダードと、コネクテッドの「知らせを受けて待たせる」）** のぶんです。コネクテッドは、スタンダードと同じ URL と形に、待っているわけを2つ足しただけです。消耗品の搬送のぶんは、まだありません（作業計画の M2c）。

通信の形は、外部との窓口（`FlowHub.Gateway` の `HostSystem/`）に閉じ込めています。上位との連携（`FlowHub.HostLink`）は、この形式を知りません。

## 共通

| 項目 | 決めごと |
|---|---|
| 方式 | HTTP。**上位 → システム**（搬送の頼み、取りやめ、物が外へ出た知らせ、問い合わせ）は、このシステムの窓口（`/host/...`）へ送る。**システム → 上位**（報告、確かめ）は、設定した上位の URL（`HostLink:HostUrl`）へ POST する |
| データの形式 | JSON（UTF-8）。項目の名前は camelCase。知らない項目は読み飛ばす |
| 添えなくてよい項目 | 項目を省くか、JSON の `null` にする（どちらも「添えていない」） |
| コマンド ID | 文字列。上位が、頼みごとに付ける。前後の空白は落とす。100 文字まで |
| ワークの ID | 文字列。前後の空白は落とす |
| 装置とローダー | `{ "kind": "device" | "loader", "serialNumber": "FR0001" }`（シリアルナンバーで見分ける） |
| 時刻 | ISO 8601 の文字列。**時差（`+09:00` の形）か `Z` を付ける**（付いていない時刻は、読めない頼み）。システムが送る時刻は UTC（`2026-12-14T09:00:05.0000000+00:00` の形） |
| 優先度 | 1 以上の整数（1 が一番先）。省いたら順位なし |
| 認証 | 上位 → システムは、設定したキーを HTTP のヘッダーに付ける（下の「認証」）。システム → 上位には、キーを付けない |
| タイムアウト | システム → 上位の返事を待つ時間は、外部との通信の決まり（`External:CallTimeout`。既定 10秒）と同じ |

### 認証

- 上位は、すべての頼みと問い合わせに、**ヘッダー `X-FlowHub-Key`** で、設定したキー（`HostLink:ApiKey`）を付けます。
- キーが合わない（ヘッダーがない、を含む）頼みは、**中身を読まずに 401** で断ります。ログに残し、画面で知らせます（画面のメッセージは、続けて届いても 1分に1回。ログには毎回）。送ってきたキーは、ログにも画面にも出しません。
- キーは、時間が一定の比較で比べます。
- ワークの搬送のモードがスタンダードかコネクテッドなのに、キーが設定になければ、起動を止めて知らせます。上位の URL（`HostLink:HostUrl`）がないか読めないときも同じです。
  - 開発で、仮の上位（`Simulator:UseHost`）を使うときは、キーも URL もなくて起動できます。キーがなければ、窓口はすべて 401 で断ります（確認待ち。docs/open-issues.md の C10）。
- 工場内の閉じたネットワークで使う前提です。通信の暗号化（https）は、上位の URL と、このシステムを公開する側の設定で決めます。

### 応答の状態コード（上位 → システム）

| コード | 意味 |
|---|---|
| 200 | 受け付けて、答えを返した（頼みを **断った** ときも 200。答えの `result` と `reason` で見分ける） |
| 400 | 形式が読めない（JSON でない、項目が足りない、値の型や範囲が違う）。答えは `{ "result": "refused", "reason": "unreadable" }`。システムはログに残し、画面で知らせる |
| 401 | キーが合わない。中身は読まない。答えの中身はない |
| 409 | ワークの搬送が、上位と連携していない（モードが「インテグレーテッド」）。答えは `{ "result": "refused", "reason": "notLinked" }`。どの URL でも同じ |

- 断るわけ（`reason`）のうち、状態コードが 200 でないのは、`unreadable`（400）と `notLinked`（409）だけです。

## やり取りの流れ（例）

```mermaid
sequenceDiagram
    participant Host as 上位システム
    participant System as システム

    Host->>System: POST /host/works/transports（C-1：W-1 を LD0001 から FR0001 へ）
    System-->>Host: 200 result: accepted
    System->>Host: POST（上位の URL）1 workLocation（W-1：outside → LD0001）
    System->>Host: POST 2 transportProgress（C-1 accepted）
    System->>Host: POST 3 transportProgress（C-1 agvAssigned）
    System->>Host: POST 4 transportProgress（C-1 loaded）
    System->>Host: POST 5 workLocation（W-1：LD0001 → agv）
    System->>Host: POST 6 transportProgress（C-1 unloaded）
    System->>Host: POST 7 workLocation（W-1：agv → FR0001）
    System->>Host: POST 8 transportProgress（C-1 completed）
    Note over System: 送る報告がないあいだは、30秒ごとに確かめを送る
    System->>Host: POST type: check（連番なし）

    Note over Host: 上位が止まった
    System-xHost: POST 9 alarm（届かない）
    Note over System: 「切れている」にして画面で知らせる。<br/>報告はためて、10秒ごとに、同じ連番で送り直す
    System->>Host: POST 9 alarm（届いた）
    Note over System: 「届いている」に戻して画面で知らせる
    Host->>System: GET /host/works/transports ほか（今の様子と突き合わせる）
```

- 連番 1 の「outside → LD0001」は、システムがまだ知らない ID を、添えた搬送元にあるものとして記録したときの報告です。

## 上位 → システム

### 1. 搬送を頼む

```
POST /host/works/transports
```

```json
{
  "commandId": "C-1",
  "workId": "W-1",
  "destination": { "kind": "device", "serialNumber": "FR0001" },
  "source": { "kind": "loader", "serialNumber": "LD0001" },
  "priority": 2,
  "neededBy": "2026-12-14T10:30:00+09:00"
}
```

| 項目 | 要るか | 内容 |
|---|---|---|
| `commandId` | 要る | コマンド ID |
| `workId` | 要る | 運ぶワークの ID（1往復ぶんを1つの頼みにする。ワークは1個） |
| `destination` | 要る | 搬送先（装置かローダー） |
| `source` | 添えなくてよい | 搬送元。添えなければ、システムが持つ所在から決める。添えてあれば、所在と合うかを確かめる。システムがまだ知らない ID は、搬送元を添えた頼みなら、そこにあるものとして記録を作って運ぶ |
| `priority` | 添えなくてよい | 優先度（1 以上の整数。省いたら順位なし） |
| `neededBy` | 添えなくてよい | 必要時刻（省いたら、頼みを受けた時刻） |

答え（200）：

```json
{ "result": "accepted" }
```

```json
{ "result": "accepted", "waiting": "operationStopped" }
```

```json
{ "result": "refused", "reason": "sourceMismatch" }
```

- **同じコマンド ID の頼みがもう一度届いたら**、中身が同じなら、2度運ばずに前の答えを返します（返事が届かなかったときは、同じ頼みを送り直せます）。中身が違えば `commandIdReused` で断ります。
- **断った頼みは覚えません**。原因を直してから、同じコマンド ID で頼み直せます。
- 運転状態が停止のあいだの頼みは、受け付けて待たせます（`waiting` が `operationStopped`）。
- **コネクテッド**（`HostLink:WorkMode=Connected`）では、このシステムも、装置とローダーの知らせを受けるだけ受けます。搬送先の装置が「受け入れできる」と知らせていない頼みと、搬送元の装置から「加工が終わった」がまだ来ていない頼みは、受け付けて、**積まずに待たせます**（`waiting` が `destinationNotAccepting`、`sourceNotFinished`。ワークは搬送元に置いたまま）。知らせが来たら運びます。知らせを一度も送ってこない装置と、ローダーについては、待たせません（スタンダードと同じ）。
  - 両方に当たるときは、`sourceNotFinished` を先に答えます。運転状態が停止でも、この2つを先に答えます。
  - 待っているあいだの頼みも、取りやめられます（結果は `canceled`）。
  - **待たせる時間には、期限があります**（`HostLink:HoldLimit`。既定 30分。**頼みを受けた時刻から** 数えます。2026-12-15 に決定）。期限を過ぎても知らせが来なければ、知らせを待たずに、**スタンダードと同じに運びます**（受け渡しの許可を装置が出さなければ、そこで待ちます）。このとき、警報 `holdLimitPassed` を報告し、続けて、待ちが解けたときと同じ進み具合（`accepted`。運転状態が停止なら `waiting` の `operationStopped`）を報告します。

#### 待っているわけ（`waiting`）

| `waiting` | わけ |
|---|---|
| `operationStopped` | 運転状態が停止（スタートにしたら運ぶ） |
| `noAgvForCarrier` | そのキャリアの種類で、システムが動かせる AGV が1台もいない |
| `noAgvForSpecialTransfer` | そのキャリアの種類の AGV はいるが、特殊消耗品受け渡しパネルを走れるものがいない |
| `noRoute` | 運べる AGV はいるが、位置のわかるどの AGV からも、搬送元へ行けない |
| `destinationNotAccepting` | コネクテッドだけ。搬送先の装置が「受け入れできる」と知らせていない（知らせが来たら運ぶ） |
| `sourceNotFinished` | コネクテッドだけ。搬送元の装置から、そのワークの「加工が終わった」がまだ来ていない（知らせが来たら運ぶ） |

#### 断るわけ（`reason`）

| `reason` | 状態コード | わけ |
|---|---|---|
| `unreadable` | 400 | 読めない頼み |
| `notLinked` | 409 | その種類の搬送は、上位と連携していない |
| `commandIdReused` | 200 | 同じコマンド ID で、中身が違う |
| `unknownWorkWithoutSource` | 200 | 知らない ID で、搬送元を添えていない |
| `sourceMismatch` | 200 | 添えた搬送元が、所在と合わない |
| `workNotTransportable` | 200 | 運ぶものが、所在不明・要確認、または AGV の中 |
| `alreadyInTransport` | 200 | 同じものを運ぶ搬送が、もうある |
| `destinationNotRegistered` | 200 | 搬送先が登録にない（受け渡しパネルか、ワークの設定がない） |
| `destinationCannotAccept` | 200 | 搬送先が、そのワークを受けられない（形が合わない。搬送先が、今いるところと同じ） |
| `tooManyOrMixed` | 200 | キャリアに入らない数、種類の混ざった頼み（ワークは1個ずつなので、ワークの頼みでは返さない） |
| `sourceNotRegistered` | 200 | 搬送元が登録にない（受け渡しパネルか、ワークの設定がないので、ワークの形がわからない） |
| `carrierNotDecided` | 200 | そのワークの形を運ぶキャリアの種類を、まだ決めていない |

### 2. 搬送を取りやめる

```
POST /host/works/cancellations
```

```json
{ "commandId": "C-1" }
```

答え（200）。画面の取りやめと同じ決まりで受け、**5つの結果を、そのまま** 返します。

```json
{ "result": "canceled" }
```

| `result` | 結果 |
|---|---|
| `canceled` | 取りやめた |
| `stoppingAfterTransfer` | 受け渡しの途中なので、受け渡しを終えてから（キャリアを上げたところで）止める。止まったら、報告（`canceled`）が届く |
| `completingTransport` | 搬送先で受け渡しの許可を出したあとなので、止められない。最後まで終えて完了にする（ものが搬送先に届く。報告は `completed`） |
| `notCancelable` | 取りやめられない（中断した、終わった、取りやめた搬送） |
| `unknownCommand` | 知らない頼み（そのコマンド ID の頼みを受けていない） |

- コマンド ID がないか読めなければ、400（`unreadable`）です。

### 3. 物が外へ出たと知らせる

ワークがシステムの外へ出た（ローダーから取り出された、など）ことを、上位が知らせます。システムは、記録から外します。

```
POST /host/works/removals
```

```json
{ "workId": "W-1" }
```

答え（200）：

| `result` | 結果 |
|---|---|
| `removed` | 記録から外した（所在の変化として、報告も届く） |
| `unknownWork` | その ID のワークは、記録にない |

### 4. 問い合わせる

上位は、いつでも問い合わせられます（上位との通信が切れたあと、今の様子と突き合わせるのにも使います）。

#### 今ある搬送の一覧

```
GET /host/works/transports
```

```json
{
  "transports": [
    {
      "commandId": "C-1", "workId": "W-1",
      "source": { "kind": "loader", "serialNumber": "LD0001" },
      "destination": { "kind": "device", "serialNumber": "FR0001" },
      "progress": "waiting", "waiting": "noRoute"
    }
  ]
}
```

- 受けて、まだ終わっていない頼みを、受けた順に返します。`progress` は、報告の進み具合（下の表）と同じです。`waiting` は、`progress` が `waiting` のときだけ付きます。

#### 物の所在の一覧

```
GET /host/works/locations
```

```json
{
  "works": [
    { "workId": "W-1", "place": { "kind": "device", "serialNumber": "FR0001" } },
    { "workId": "W-2", "place": { "kind": "agv" } },
    { "workId": "W-3", "place": { "kind": "unknown" } }
  ]
}
```

| `kind` | いるところ |
|---|---|
| `loader` | ローダーの上（`serialNumber` が付く） |
| `device` | 装置の上（`serialNumber` が付く） |
| `agv` | AGV の中 |
| `unknown` | 所在不明 |
| `outside` | システムの外（記録にない。報告の「前の所在」「今の所在」にだけ出る） |

#### AGV の一覧

```
GET /host/agvs
```

```json
{
  "agvs": [
    { "serialNumber": "AG0001", "panel": "A", "heading": 90, "state": "moving", "control": "auto", "batteryPercent": 57, "charging": "notCharging", "contactMaybeLost": false },
    { "serialNumber": "AG0002", "state": "unregistered", "control": "detached", "charging": "unknown", "contactMaybeLost": true }
  ]
}
```

- 登録しているすべての AGV（切り離しも）を返します。どの頼みを運んでいるかは、入れません。

| 項目 | 内容 |
|---|---|
| `panel`、`heading` | 今の位置（パネルの ID と、絶対角度 0〜359）。位置がわからなければ、どちらも付かない |
| `state` | `unregistered`（位置がわからない）、`resettingPosition`（位置リセットの完了待ち）、`idle`（待機中）、`moving`（走行中）、`emergencyStopped`（緊急停止中）、`error`（異常。位置リセットが必要） |
| `control` | コントロールステータス。`auto`、`assignmentPaused`（割り当て停止）、`manual`、`locked`、`detached`（切り離し） |
| `batteryPercent` | 最後に届いた充電残量（0〜100）。まだ届いていなければ付かない |
| `charging` | `charging`（充電している）、`notCharging`、`failed`（充電できていない）、`unknown`（AGV が知らせていない） |
| `contactMaybeLost` | AGV との通信が切れているおそれがあるか |

#### 全体の状態

```
GET /host/status
```

```json
{ "operation": "started" }
```

- `operation` は、運転状態（`started` か `stopped`）です。

## システム → 上位

報告と確かめは、すべて、設定した上位の URL（`HostLink:HostUrl`）へ POST します。どの報告かは、JSON の `type` で分けます。

```
POST {HostLink:HostUrl}
```

```json
{ "sequence": 12, "at": "2026-12-14T09:00:05.0000000+00:00", "type": "transportProgress", "commandId": "C-1", "progress": "loaded" }
```

- 上位は、**成功の状態コード（2xx）** を返します（答えの中身は読みません）。ほかの状態コード、つながらない、決めた時間のうちに返事がない、は「届かなかった」として扱います。

### 連番と重なりの扱い

- どの報告にも、**連番**（`sequence`。64 ビットの整数。1 から1つずつ増える。再起動しても続きから）と **時刻**（`at`。報告を作った時刻）を付けます。
- 報告は、**順番どおりに、1件ずつ、届くまで** 送ります。届かなかったら、そこで止めて、決めた間隔（`HostLink:ReportRetryAfter`。既定 10秒）のあとに、**同じ報告を同じ連番で** 送り直します（あとの報告が、追い越すことはありません）。
- 上位に届いたのに、システムが返事を受け取れなかった報告は、同じ連番でもう一度届きます。**上位は、もう受けた連番の報告を捨ててください**（受けた一番大きい連番を覚えておけば足ります）。
- 送る前の報告は DB に残すので、システムが再起動しても失いません。
- 上位との通信が切れているあいだは、報告をためます。ためる上限（`HostLink:ReportCapacity`。既定 10,000 件）を超えたら、**古いものから捨てます**（画面で知らせます）。このとき、上位に届く連番が飛びます。連番が飛んだら、問い合わせ（上の 4）で、今の様子と突き合わせてください。

### 報告の種類

| `type` | 項目 | 内容 |
|---|---|---|
| `transportProgress` | `commandId`、`progress`、`waiting`（`progress` が `waiting` のときだけ） | 搬送の進み具合 |
| `workLocation` | `workId`、`before`、`after` | 所在の変化（前の所在と、今の所在。形は「物の所在の一覧」の `place` と同じ） |
| `idMismatch` | `commandId`、`expectedWorkId`、`reportedWorkId` | ID の照合の結果：受け渡しで、約束と違う ID が届いた（約束したワークは、所在不明にした） |
| `alarm` | `alarm`、`detail` | 警報（画面で警告しているもの）。`detail` は、人が読む文 |
| `operation` | `state`（`started` か `stopped`） | 全体の状態（運転のスタートと停止） |

進み具合（`progress`）：

| `progress` | 進み具合 |
|---|---|
| `accepted` | 受けた。コネクテッドで、装置の知らせを待っていた頼み（`destinationNotAccepting`、`sourceNotFinished`）の **待ちが解けて運びはじめるとき**（知らせが来た、または、待たせる期限を過ぎた）にも、もう一度送る（そのとき運転状態が停止なら、代わりに `waiting` の `operationStopped` を送る）。期限を過ぎて運ぶときは、その前に、警報 `holdLimitPassed` を送る |
| `waiting` | 待っている（`waiting` に、わけを添える。値は、頼みの答えの「待っているわけ」と同じ）。待っているわけが変わったら、新しいわけで、もう一度送る |
| `agvAssigned` | AGV を割り当てた（AGV の ID は添えない。急ぎの搬送への付け替えで AGV を外されても、報告しない） |
| `loaded` | 積んだ |
| `unloaded` | 降ろした |
| `completed` | 終わった |
| `interrupted` | 中断した（AGV の異常などで止まった。再起動で、終わっていなかった頼みも、これで終わりにする） |
| `canceled` | 取りやめた |

- `completed`、`canceled` と、再起動のときの `interrupted` で、その頼みは終わりです（今ある搬送の一覧から消えます）。
- 積んだまま止まったもの、所在不明・要確認になったものは、報告して、上位の次の頼みを待ちます（勝手に返したり届けたりしません）。

警報（`alarm`）：

| `alarm` | 警報 |
|---|---|
| `transferOverdue` | 受け渡しが、決めた時間を過ぎても終わらない |
| `transferNotGranted` | 記録と合わないので、受け渡しの許可を出さなかった（搬送は、受け渡し待ちのまま止まる） |
| `transferGrantFailed` | 装置かローダーへ、受け渡しの許可を送れなかった |
| `agvError` | AGV が「異常」になった（位置リセットが必要） |
| `agvEmergencyStopped` | AGV が緊急停止中になった |
| `agvContactLost` | AGV との通信が切れているおそれがある |
| `holdLimitPassed` | コネクテッドだけ。装置の知らせを待たせていた頼みが、待たせる期限（`HostLink:HoldLimit`）を過ぎたので、知らせを待たずに、スタンダードと同じに運ぶ。`detail` に、コマンド ID と、待っていた知らせを入れる（別の項目にはしていない） |

- 警報は、起きたときに1回報告します。消えたことは報告しません（今の様子は、AGV の一覧の問い合わせで答えます）。

### 確かめ（生存確認）

```json
{ "type": "check", "at": "2026-12-14T09:30:00.0000000+00:00" }
```

- 送る報告がないあいだ、決めた間隔（`HostLink:CheckInterval`。既定 30秒）で、**中身のない確かめ** を、報告と同じ URL へ POST します。上位は、成功の状態コード（2xx）を返すだけです。
- 確かめには、**連番を付けません**（報告の連番を使いません。DB にも残しません）。`at` は、送った時刻です。
- 確かめの間隔は、最後に報告か確かめを送り終えたところから数えます。報告が届かず、送り直しを待っているあいだは、確かめを送りません。

### 上位との通信が切れているかの判断

- **報告か確かめが届かなかったら「切れている」**、届いたら戻します。切れたとき・戻ったときに、画面のメッセージで1回ずつ知らせ、画面の頭にも出します。
- 切れているあいだも、もう受けた搬送は最後まで運び、報告はためておいて、つながったら順に送ります。勝手にスタンドアロンへは切り替えません。
- 上位からの頼みが届くかどうかは、判断に使いません（上位の窓口が動いていても、報告の先が止まっていれば「切れている」です）。

## 設定（appsettings の項目）

| 項目 | 中身 | 既定 |
|---|---|---|
| `HostLink:WorkMode` | ワークの搬送のモード。`Standard` か `Connected` で、この通信を使う（`Connected` は、装置とローダーの知らせも受けて、頼みを待たせる） | `Integrated` |
| `HostLink:HostUrl` | 報告と確かめを送る先の、上位の URL（http か https の、絶対の URL）。スタンダード・コネクテッドで、ないか読めなければ、起動を止める | なし |
| `HostLink:ApiKey` | 上位からの窓口を守るキー。スタンダード・コネクテッドで、なければ、起動を止める。なければ、窓口はすべて 401 | なし |
| `HostLink:ReportRetryAfter` | 届かなかった報告を、送り直すまでの間隔 | 10秒 |
| `HostLink:CheckInterval` | 送る報告がないあいだ、確かめを送る間隔。0 以下か読めない値なら、既定で動き、起動したときにログと画面で知らせる | 30秒 |
| `HostLink:ReportCapacity` | 上位へ届く前の報告を、ためておく上限（件数） | 10,000 |
| `HostLink:HoldLimit` | コネクテッドで、装置の知らせを待たせる期限（頼みを受けた時刻から数える）。過ぎたら、知らせを待たずに運び、警報 `holdLimitPassed` を報告する。0 以下か読めない値なら、既定で動き、起動したときにログと画面で知らせる | 30分 |
| `External:CallTimeout` | 上位の返事を待つ時間（外部との通信の決まりと同じ） | 10秒 |
| `Simulator:UseHost` | 上位の代わりに、プロセスの中の仮の上位（`FlowHub.Simulator` の `HostSimulator`）へ報告を送る（開発用）。`true` なら、上位の URL は使わず、キーもなくてよい | `false` |

## まだ決めていないこと

- 消耗品の搬送の頼みと報告（作業計画の M2c）。
- 確認の前に、安全な側に倒して仮に決めたものは、[open-issues.md](open-issues.md) の「確認待ち」の C10 にあります（状態コードの割り当て、連携していないときの答え、時刻の時差、キーのないときの窓口、起動してすぐの確かめ、など）。
