# 上位システムとの通信の仕様

システム（サーバー）と上位システム（MES など）の間の、搬送の頼みと報告のやり取りの形式です。考え方は [domain/host-link.md](domain/host-link.md) の「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」（「上位からの搬送の頼み」「上位への報告」「上位との通信の方式」）に従います。

半導体の上位システムと搬送システムの間の規格（SEMI E82）の考え方を参考に、**このシステムの言葉で決めた形式** です（規格どおりではありません）。今あるのは、**ワークの搬送（スタンダードと、コネクテッドの「知らせを受けて待たせる」）** のぶんと、**ワークのインテグレーテッドで上位とつなぐときの、セルとしての窓口**（下の「セルとしての窓口（インテグレーテッドで上位とつなぐ）」。2026-12-15）です。コネクテッドは、スタンダードと同じ URL と形に、待っているわけを2つ足しただけです。**消耗品の搬送のスタンダード**（入れ物を1つずつの ID で運ぶ。2026-12-16。下の「消耗品の入れ物の搬送（消耗品のスタンダード）」）も、ワークと同じ並びの URL と形です。

通信の形は、外部との窓口（`FlowHub.Gateway` の `HostSystem/`）に閉じ込めています。上位との連携（`FlowHub.HostLink`）は、この形式を知りません。

この文書の、URL と項目の名前、読み方（時刻の時差、省いた項目、知らない項目）、状態コードの割り当て、連携していないときの答え、キーのないときの窓口、確かめを送る時期、警報の中身は、確認待ち（C10・C11）だったものを、2026-12-15 に、推奨の案で決めたものです（覆せます）。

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
- キーを入れ替えるあいだだけ、前のキーも受け付けられます（設定 `HostLink:PreviousApiKey`。2026-12-22。手順は docs/service.md「上位とのキーを入れ替える」）。
- ワークの搬送のモードがスタンダードかコネクテッドなのに、キーが設定になければ、起動を止めて知らせます。上位の URL（`HostLink:HostUrl`）がないか読めないときも同じです。
  - 開発で、仮の上位（`Simulator:UseHost`）を使うときは、キーも URL もなくて起動できます。キーがなければ、窓口はすべて 401 で断ります。
- 工場内の閉じたネットワークで使う前提です。通信の暗号化（https）は、上位の URL と、このシステムを公開する側の設定で決めます。

### 応答の状態コード（上位 → システム）

| コード | 意味 |
|---|---|
| 200 | 受け付けて、答えを返した（頼みを **断った** ときも 200。答えの `result` と `reason` で見分ける） |
| 400 | 形式が読めない（JSON でない、項目が足りない、値の型や範囲が違う）。答えは `{ "result": "refused", "reason": "unreadable" }`。システムはログに残し、画面で知らせる |
| 401 | キーが合わない。中身は読まない。答えの中身はない |
| 409 | その種類の搬送が、上位と連携していない（モードが「インテグレーテッド」）。`/host/works/…` はワークの、`/host/consumables/…` は消耗品のモードで決める。`/host/agvs` と `/host/status` は、どちらかが連携していれば答える。答えは `{ "result": "refused", "reason": "notLinked" }`。どの URL でも同じ |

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
    Note over System: 送る報告がないあいだは、30秒ごとに確かめを送る（起動したときは、すぐ1回）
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
- 上位との通信が切れているあいだは、報告をためます。ためる上限（`HostLink:ReportCapacity`。既定 10,000 件）を超えたら、**古いものから捨てます**（画面で知らせます）。このとき、上位に届く連番が飛びます。連番は、システムの DB をバックアップから戻したときにも、大きく飛びます（2026-12-21）。連番が飛んだら、問い合わせ（上の 4）で、今の様子と突き合わせてください。

### 報告の種類

| `type` | 項目 | 内容 |
|---|---|---|
| `transportProgress` | `commandId`、`progress`、`waiting`（`progress` が `waiting` のときだけ） | 搬送の進み具合 |
| `workLocation` | `workId`、`before`、`after` | 所在の変化（前の所在と、今の所在。形は「物の所在の一覧」の `place` と同じ） |
| `idMismatch` | `commandId`、`expectedWorkId`、`reportedWorkId` | ID の照合の結果：受け渡しで、約束と違う ID が届いた（約束したワークは、所在不明にした） |
| `workRenamed` | `previousWorkId`、`workId` | 人が、ワークの仮の ID（`TMP-…`。ID を読めなかった、同じ ID があった）を、本当の ID に直した（2026-12-16）。上位は、`previousWorkId` で受けた報告を、`workId` に読み替える。同じ報告は、セルとしての窓口（下の「セルとしての窓口」）でも送る |
| `alarm` | `alarm`、`detail` | 警報（画面で警告しているもの）。`detail` は、人が読む文 |
| `operation` | `state`（`started` か `stopped`） | 全体の状態（運転のスタートと停止。起動したときは、いつも停止から始めるので、最初に `stopped` を送る） |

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
- **起動したら、間隔を待たずに、すぐ1回送ります**（2026-12-16 に決定）。上位へ届く前の報告が残っていればそれを送り、なければ確かめを1回送ります。そのあとは、上のとおり、決めた間隔で送ります。

### 上位との通信が切れているかの判断

- **報告か確かめが届かなかったら「切れている」**、届いたら戻します。切れたとき・戻ったときに、画面のメッセージで1回ずつ知らせ、画面の頭にも出します。
- 起動してすぐ、最初の報告か確かめの結果が出るまでは「まだわからない」とし、画面には「切れている」を出しません（`hostConnection` は `connected` と同じに送ります）。結果が届かなければ、そこで「切れている」にして知らせます。起動してから初めて届いたときは、「戻った」とは知らせません。
- 切れているあいだも、もう受けた搬送は最後まで運び、報告はためておいて、つながったら順に送ります。勝手にスタンドアロンへは切り替えません。
- 上位からの頼みが届くかどうかは、判断に使いません（上位の窓口が動いていても、報告の先が止まっていれば「切れている」です）。

## 消耗品の入れ物の搬送（消耗品のスタンダード）

消耗品の搬送のモードがスタンダード（`HostLink:ConsumableMode=Standard`）のときの口です（2026-12-16。作業計画の M2c。考え方は [domain/host-link.md](domain/host-link.md)「消耗品のスタンダード」）。上位は、**入れ物（プレート）を1つずつの ID で** 運ぶよう頼みます。システムが持つのは、入れ物の ID・種類（プレートの種類）・所在だけで、入れ物に載っている消耗品は知りません。

- 共通の決めごと（JSON、キー、状態コード、同じコマンド ID の扱い、取りやめの結果、報告の連番と送り直し、確かめ、切れたかの判断、運転状態が停止のあいだの待たせ方）は、ワークの搬送の頼みと同じです。上の節が、そのまま当てはまります。**報告の連番は、ワークと消耗品で1つにつながります**（どちらもスタンダードなら、報告の帳面を分け合う）。
- URL は、ワークの `/host/works/…` と同じ並びで、`/host/consumables/…` です。消耗品のモードがインテグレーテッドなら、どの URL も 409（`notLinked`）です。AGV の一覧（`/host/agvs`）と全体の状態（`/host/status`）は共通です。
- 置き場所は、ステーションか装置です：`{ "kind": "station" | "device", "serialNumber": "ST0001" }`。所在の報告と一覧では、ほかに `agv`（AGV の中）、`unknown`（所在不明）、`outside`（システムの外）を使います（ワークと同じ言葉）。
- この節の、URL と項目の名前、結果の言葉は、確認の前に仮に決め、2026-12-16 に推奨で決定としたものです（覆せます。domain/host-link.md「消耗品のスタンダード」）。

| 上位 → システム | URL | 中身と答え |
|---|---|---|
| 搬送を頼む | `POST /host/consumables/transports` | 下のとおり |
| 取りやめる | `POST /host/consumables/cancellations` | `{ "commandId": "C-1" }`。結果はワークと同じ（`canceled`、`stoppingAfterTransfer`、`completingTransport`、`notCancelable`、`unknownCommand`。上の「2. 搬送を取りやめる」） |
| 物が外へ出た | `POST /host/consumables/removals` | `{ "containerId": "P-1" }`。結果は `removed`（記録から外し、`containerLocation` の `after` を `outside` で報告する）か `unknownContainer` |
| 今ある搬送の一覧 | `GET /host/consumables/transports` | `{ "transports": [ { "commandId", "containerId", "kind", "source", "destination", "progress", "waiting" } ] }` |
| 入れ物の所在の一覧 | `GET /host/consumables/locations` | `{ "containers": [ { "containerId", "kind", "place" } ] }` |

```json
{
  "commandId": "C-1",
  "containerId": "P-1",
  "kind": "BLADE-PLATE",
  "destination": { "kind": "device", "serialNumber": "AA0001" },
  "source": { "kind": "station", "serialNumber": "ST0001" },
  "priority": 2,
  "neededBy": "2026-12-16T10:30:00+09:00"
}
```

| 項目 | 要るか | 内容 |
|---|---|---|
| `commandId` | 要る | コマンド ID（1つの頼みで、入れ物1つ） |
| `containerId` | 要る | 運ぶ入れ物の ID（前後の空白は落とす。100 文字まで） |
| `kind` | 要る | 入れ物の種類（消耗品の構成の、プレートの種類の ID） |
| `destination` | 要る | 搬送先（ステーションか装置） |
| `source` | 添えなくてよい | 搬送元。ワークと同じ（知らない ID は、搬送元を添えた頼みなら、そこにあるものとして記録を作って運ぶ） |
| `priority`・`neededBy` | 添えなくてよい | ワークと同じ |

断るわけ（`reason`）は、ワークと同じ言葉に、次を足し、2つを入れ物の言葉に読み替えます。

| `reason` | わけ |
|---|---|
| `unknownKind` | 入れ物の種類（`kind`）が、プレートの種類の登録にない |
| `kindMismatch` | 入れ物の種類が、記録してある種類と違う |
| `unknownContainerWithoutSource` | 知らない ID で、搬送元を添えていない（ワークの `unknownWorkWithoutSource`） |
| `containerNotTransportable` | 入れ物が、所在不明か AGV の中（ワークの `workNotTransportable`） |
| `destinationCannotAccept` | 搬送先が、その種類の入れ物を受けられない（ステーションは、扱う消耗品の種類が使うプレートの種類だけ。装置は、プレートの置き場所が 1つ以上あれば、どの種類も）。搬送先が、今あるところと同じ |
| `carrierNotDecided` | 入れ物を運ぶキャリアの種類（消耗品の構成の、プレートを運ぶキャリア）を、まだ決めていない |

報告（システム → 上位）の `type` は、ワークと同じ並びで、ワークの ID の代わりに入れ物の ID を添えます。

| `type` | 項目 | 内容 |
|---|---|---|
| `transportProgress` | `commandId`、`containerId`、`progress`、`waiting` | 搬送の進み具合（言葉はワークと同じ） |
| `containerLocation` | `containerId`、`before`、`after` | 所在の変化 |
| `idMismatch` | `commandId`、`expectedContainerId`、`reportedContainerId` | ID の照合の結果：受け渡しの完了で、相手が約束と違う入れ物の ID を知らせた（約束した入れ物は、所在不明にした。知らせた ID の記録は作らない） |
| `alarm`・`operation` | ワークと同じ | 受け渡しの3つの警報は、入れ物の搬送のものも報告する。AGV の警報と全体の状態は、ワークもスタンダードかコネクテッドなら、ワークの側から1回だけ報告する |

- 受け渡しの許可を相手（ステーション・装置）へ出すときは、**入れ物の ID を添えます**。相手は、受け渡しの完了に、実際に受け渡した入れ物の ID を添えて返します（相手との通信の形は、まだ決めていません。今は、仮の装置・仮のステーションとだけやり取りします）。

## セルとしての窓口（インテグレーテッドで上位とつなぐ）

ワークのモードがインテグレーテッドで、上位とつなぐ設定（`HostLink:WorkHost` が `Linked`）のときの口です（2026-12-15。作業計画の M7。考え方は [domain/host-link.md](domain/host-link.md)「インテグレーテッドで上位と通信する（1台の装置として）」）。このシステムを **1台の大きな装置（製造セル）** に見立てます。上位は、ワークごとのレシピ・サイズ・優先度を指定し、システムは、ワークの入りと出、工程の進み具合、セルの中の搬送の様子、警報、全体の状態を報告します。

- 共通の決めごと（JSON、キー、状態コード、報告の連番と送り直し、確かめ、切れたかの判断）は、搬送の頼みの窓口と同じです。上の「共通」「連番と重なりの扱い」「確かめ」「上位との通信が切れているかの判断」が、そのまま当てはまります。
- **窓口は、役割ごとに分けています。** 搬送の頼みの窓口（上の `/host/works/…`、`/host/agvs`、`/host/status`。スタンダード・コネクテッド）と、セルとしての窓口（`/host/cell/…`。上位とつなぐインテグレーテッド）です。**選んでいないほうの窓口は、どの URL も 409（`{ "result": "refused", "reason": "notLinked" }`）** で断ります（上位とつながないインテグレーテッドのときは、両方）。
- 名前（ワークの ID、レシピの名前、サイズ）は、前後の空白を落として 100 文字までです。超えたら、読めない頼み（400）です。
- この節の、URL と項目の名前、結果の言葉は、確認の前に仮に決めたもの（確認待ち C13）を、2026-12-17 に推奨で決定したものです（覆せます。domain/host-link.md「確認待ちから推奨で決定したもの」）。

### やり取りの流れ（例）

```mermaid
sequenceDiagram
    participant Host as 上位システム
    participant System as システム（1台の装置として）
    participant Cell as セルの中（ローダー、装置、AGV）

    Cell->>System: 入庫した（W-1）
    System->>Host: 報告 workEntered（awaitingDesignation）
    Host->>System: POST /host/cell/designations（D-1、W-1、レシピ R1）
    System-->>Host: accepted（designated）
    System->>Host: 報告 workDesignated（by host）
    Note over System,Cell: 運ぶ先と順番は、システムが決める
    System->>Host: 報告 cellTransport（loaded）、workLocation
    System->>Host: 報告 cellTransport（unloaded）、workLocation、processStep（1 started）
    System->>Host: 報告 cellTransport（completed）
    Cell->>System: 加工が終わった
    System->>Host: 報告 processStep（1 finished）
    Note over System,Cell: 次の工程も、同じ流れ
    System->>Host: 報告 workReadyToExit（ローダーへ戻した）
    Cell->>System: 取り出された
    System->>Host: 報告 workLocation（外へ）、workTakenOut
```

### C1. 入庫の指定をする

```
POST /host/cell/designations
```

```json
{ "commandId": "D-1", "workId": "W-1", "recipe": "R1", "size": "12インチ", "priority": 2 }
```

| 項目 | 必須 | 内容 |
|---|---|---|
| `commandId` | ○ | コマンド ID（同じ ID・同じ中身の指定がもう一度届いたら、前の答えを返す。2度は当てない） |
| `workId` | ○ | ワークの ID。**まだ入庫していない ID でもよい**（覚えておき、入庫したら当てる） |
| `recipe` | ○ | レシピの名前（レシピそのものは、システムの画面で登録しておく） |
| `size` | ○ | サイズ（システムの画面で登録してあるサイズ） |
| `priority` | | 優先度（1 以上の整数）。省いたら順位なし |

答え（受けた）：

```json
{ "result": "accepted", "state": "designated" }
```

| `state` | 内容 |
|---|---|
| `designated` | 入庫しているワークに、その場で当てた（報告 `workDesignated` も届く） |
| `awaitingEntry` | まだ入庫していない ID なので、覚えた（DB に残す。期限はなく、取り消すまで覚えている。ワークの一覧の問い合わせの `pendingDesignations` で見える。入庫したら当てて、`workEntered` の `designated` と `workDesignated` を報告する。当てられなかったら、`designationRefused` を報告する） |

答え（断った。状態コードは 200）：

```json
{ "result": "refused", "reason": "recipeNotFound" }
```

| `reason` | 断るわけ |
|---|---|
| `unreadable` | 読めない指定（状態コードは 400） |
| `notLinked` | セルとしての窓口がない（状態コードは 409） |
| `commandIdReused` | 同じコマンド ID で、中身が違う |
| `designatedOnScreen` | この現場では、画面で指定する（入庫の指定をするもとが「画面」） |
| `recipeNotFound` | 知らないレシピ |
| `sizeNotFound` | 知らないサイズ |
| `alreadyDesignated` | もう指定してある（指定の済んだワーク。入庫の前に覚えた、ほかのコマンド ID の指定がもうあるワークも） |
| `inputFormMismatch` | レシピの最初の工程の装置が受け取る形が、ワークの形と合わない |
| `outputFormMismatch` | レシピの最後の工程の装置が出す形が、入庫したローダーの出庫する形と合わない |
| `entrySourceNotLoader` | 入庫のもとがローダーでない（出庫先が決まらない） |
| `temporaryWorkId` | 仮の ID のワーク（ID を読めなかった、同じ ID があった）。上位からは指定しない。人が ID を直すと、報告 `workRenamed` が届くので、新しい ID で指定し直す（2026-12-16） |

- 断るわけを確かめる順は、上の表の `commandIdReused` から `alreadyDesignated` までの順、そのあとに `temporaryWorkId`、最後にワークの記録の確かめ（`alreadyDesignated`、`inputFormMismatch`、`outputFormMismatch`、`entrySourceNotLoader`）です。
- 断った指定は、覚えません。原因を直してから、同じコマンド ID で指定し直せます。
- 取り消した指定（下の C2）と、入庫のときに当てられなかった指定のコマンド ID には、同じ中身なら、前の答えを返します（もう一度は当てません）。指定し直すときは、新しいコマンド ID を使います。

### C2. 指定を取り消す

```
POST /host/cell/designations/cancellations
```

```json
{ "workId": "W-1" }
```

```json
{ "result": "canceled" }
```

| `result` | 内容 |
|---|---|
| `canceled` | 取り消した（入庫の前に覚えた指定は捨てた。入庫しているワークは「指定を待っている」に戻した。指定し直せる） |
| `notDesignated` | 取り消す指定がない（知らないワークで、覚えた指定もない。まだ指定を待っている） |
| `alreadyMoving` | もう運び始めたので、取り消さない（運ぶ先の装置の「受け入れできる」の知らせを予約して、搬送を頼むところから） |
| `designatedOnScreen` | この現場では、画面で指定する（上位からは、取り消さない） |

### C3. 優先度を変える

```
POST /host/cell/works/priority
```

```json
{ "workId": "W-1", "priority": 1 }
```

- `priority` を省くか `null` にすると、順位なしに変えます。これから頼む搬送から効きます（画面の操作と同じ決まり）。
- 答えの `result` は、`saved`、`workNotFound`（そのワークがない）、`notDesignated`（まだ指定を待っている）です。入庫の指定をするもとが「画面」の現場でも、受けます。

### C4. 運転をスタート・停止にする

```
POST /host/cell/operation/start
POST /host/cell/operation/stop
```

- 中身は要りません（読みません）。
- **停止** は、いつでも受けます。答えは `{ "result": "accepted" }` です（もう停止でも）。
- **スタート** の答えの `result`：

| `result` | 内容 |
|---|---|
| `accepted` | スタートにした（もうスタートなら、そのまま） |
| `stoppedOnScreen` | **人が画面で止めた（起動のときの停止も）ので、上位からはスタートできない**。画面からスタートする |
| `mapPublishing` | マップを公開している途中 |
| `mapNeedsRepublish` | 公開中のマップが、今の決まりに合わない（公開し直してから） |
| `mapNotPublished` | マップが、まだ公開されていない |

- 上位が止めたものは、上位からも画面からもスタートできます。上位が止めたあとに、人が画面で停止を押したら、人が止めたものになります。

### C5. 問い合わせる

```
GET /host/cell/works
```

```json
{
  "works": [
    { "workId": "W-1", "place": { "kind": "device", "serialNumber": "FR0001" }, "state": "processing", "recipe": "R1", "size": "12インチ", "priority": 3, "completedSteps": 0, "totalSteps": 2 },
    { "workId": "W-2", "place": { "kind": "loader", "serialNumber": "LD0001" }, "state": "awaitingDesignation" }
  ],
  "pendingDesignations": [
    { "commandId": "D-9", "workId": "W-9", "recipe": "R1", "size": "12インチ", "priority": 1 }
  ]
}
```

- `works` は、ワークの一覧（ID の順）です。`place` は、物の所在の一覧と同じ形です。`recipe`・`size`・`priority`（順位なしなら付かない）・`completedSteps`（終わった工程の数）・`totalSteps`（レシピの工程の数）は、指定の済んだワークにだけ付きます。
- `pendingDesignations` は、入庫の前に覚えた指定（まだ当てていないもの。受けた順）です。

| `state` | ワークの様子 |
|---|---|
| `awaitingDesignation` | 入庫して、指定を待っている |
| `waitingForTransport` | ローダーの上で、最初の工程へ運ばれるのを待っている |
| `inTransport` | AGV が運んでいる |
| `processing` | 装置の上で、加工している |
| `processingFinished` | 装置の上で、加工が終わって、取りに来るのを待っている |
| `needsCheck` | 装置の上で、要確認（加工のリクエストを断られたか、返事がなかった） |
| `readyToExit` | すべての工程が終わって、ローダーへ戻した（取り出されるのを待っている） |
| `lost` | 所在不明 |

```
GET /host/cell/devices
```

```json
{ "devices": [{ "serialNumber": "DC0001", "accepting": true, "works": [] }, { "serialNumber": "FR0001", "accepting": false, "works": ["W-1"] }] }
```

- ワークの設定のある装置（シリアルナンバーの順）です。`accepting` は、まだ使っていない「受け入れできる」の知らせがあるか、`works` は、装置の上のワークの ID です（加工の段階は、ワークの一覧の `state`）。

```
GET /host/cell/agvs
GET /host/cell/status
```

- `agvs` は、搬送の頼みの窓口の「AGV の一覧」と同じ形です。
- `status` は、運転状態と、だれが止めたかです：`{ "operation": "started" }`、`{ "operation": "stopped", "stoppedBy": "screen" }`（人が画面で止めた。起動のときの停止も）、`{ "operation": "stopped", "stoppedBy": "host" }`（上位が止めた）。

### セルとしての報告（システム → 上位）

送り方（URL、連番、時刻、送り直し、確かめ）は、上の「システム → 上位」と同じです。`type` は、次のものです。

| `type` | 項目 | 内容 |
|---|---|---|
| `workEntered` | `workId`、`loader`、`designation`（`awaitingDesignation` か `designated`） | 入庫した。`designated` は、入庫の前に覚えた指定を当てたとき。仮の ID を付けたワークは、仮の ID で報告する |
| `workDesignated` | `workId`、`recipe`、`by`（`host` か `screen`） | 指定を受けた（ワークに当てた）。`screen` は、画面で人が指定した（画面で指定する現場。または、上位との通信が切れているあいだ） |
| `designationRefused` | `commandId`、`workId`、`reason` | 指定を断った：入庫の前に覚えた指定を、入庫したとき（仮の ID を直したときも）に当てられなかった（`reason` は、C1 の断るわけ）。ワークは、指定を待っている |
| `workRenamed` | `previousWorkId`、`workId` | 人が、仮の ID を本当の ID に直した（搬送の頼みの窓口と同じ形。2026-12-16）。入庫の前に覚えた指定が、直したあとの ID にあれば、続けて当てて `workDesignated` を送る（当てられなければ `designationRefused`） |
| `processStep` | `workId`、`step`（何番めの工程か。1 から）、`device`、`state`（`started` か `finished`） | 工程の進み具合。始まったのは、AGV が装置に降ろし終えたとき。終わったのは、装置が「加工が終わった」と知らせたとき |
| `workReadyToExit` | `workId`、`loader` | 出庫できる：すべての工程が終わって、入庫したローダーへ戻した |
| `workTakenOut` | `workId` | 取り出された：ローダーから取り出された・人が画面で取り除いた（システムの外へ出た）。直前に、`workLocation`（今の所在が `outside`）も届く |
| `cellTransport` | `transportId`（このシステムの搬送の番号）、`workId`、`progress` | セルの中の搬送の様子。`progress` は、`loaded`・`unloaded`・`completed`・`interrupted`・`canceled`（言葉は、搬送の進み具合と同じ）。**積んだ搬送から報告する**（積む前に取りやめた・中断した搬送は、報告しない） |
| `workLocation` | `workId`、`before`、`after` | 所在の変化（搬送の頼みの窓口と同じ形） |
| `alarm` | `alarm`、`detail` | 警報。搬送の頼みの窓口と同じもの（`transferOverdue`、`transferNotGranted`、`transferGrantFailed`、`agvError`、`agvEmergencyStopped`、`agvContactLost`。`detail` には、コマンド ID の代わりに、搬送の番号を入れる）と、`workNeedsCheck`（ワークが、装置の上で要確認になった）、`workLost`（ワークが、所在不明になった） |
| `operation` | `state`（`started` か `stopped`） | 全体の状態（運転のスタートと停止。だれが止めたかは、C5 の全体の状態の問い合わせで答える） |

- 1つの出来事で、いくつかの報告が続けて届きます。たとえば、装置に降ろし終えたら、`cellTransport`（`unloaded`）、`workLocation`、`processStep`（`started`）の順です。
- 優先度の変更と、指定の取り消しは、報告しません（答えで返します）。

## 設定（appsettings の項目）

キーと既定値の表は、[FlowHub.Api の README「設定」](../src/FlowHub.Api/README.md#設定appsettings-の項目) の1か所にあります。上位との通信に関わるのは、次のキーです。

- どの窓口を使うか：`HostLink:WorkMode`（`Standard`・`Connected` で搬送の頼みの窓口 `/host/works/…`）、`HostLink:ConsumableMode`（`Standard` で入れ物の搬送の頼みの窓口 `/host/consumables/…`。ワークのモードとは別に選べる）、`HostLink:WorkHost`（ワークのインテグレーテッドで `Linked` ならセルとしての窓口 `/host/cell/…`）。
- 相手とキー：`HostLink:HostUrl`（報告と確かめを送る先）、`HostLink:ApiKey`（ヘッダー `X-FlowHub-Key`。なければ窓口はすべて 401）。
- 報告の送り方：`HostLink:ReportRetryAfter`、`HostLink:CheckInterval`、`HostLink:ReportCapacity`、上位の返事を待つ時間 `External:CallTimeout`。
- コネクテッドの待たせる期限：`HostLink:HoldLimit`（過ぎたら、知らせを待たずに運び、警報 `holdLimitPassed` を報告する）。
- コネクテッドの先回り：`HostLink:PrepositionGiveUpAfter`（加工が終わる見込みの時刻を過ぎてから、先回りをやめるまで）、`HostLink:PickupWaitRetentionDays`（装置から取りに来るまで待った時間の記録を残す日数）。
- 仮の上位：`Simulator:UseHost`（上位の URL とキーなしで、プロセスの中の仮の上位を使う）。
- 期限の数え始めと、過ぎたときの扱いの決まりは docs/domain/system.md「期限の共通の決まり」、どの設定の誤りで起動を止めるかは「設定の誤りの基準」です。
- 開発用：`Simulator:UseHost`（上位の代わりに、プロセスの中の仮の上位へ報告を送る）。

## まだ決めていないこと

- 入れ物の ID を添えた受け渡しの、ステーション・装置との本物の通信の形（今は、仮の装置・仮のステーションだけ）。
- インテグレーテッドの消耗品が、1台の装置として、上位へ補充を頼む・在庫の様子を知らせる口（未決事項 #8。今は、domain/host-link.md「上位システムとの連携」の3つだけ。2026-12-17 に決定）。