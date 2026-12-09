# 消耗品の管理（FlowHub.Consumables）

消耗品、在庫、所在、これまでの動き、装置・ステーション・消耗品の種類・品種・プレートの種類の構成、ストッカーの設定、不足と回収の判断、受け渡しの許可（入れ先・取り出すスロット）、プレート、段取り替えを受け持ちます。ステーションは、仕様が固まるまで、このコンテキストの中で切り離して差し替えられる形にしています。装置とステーションの登録（シリアルナンバー、受け渡しパネル、装置の種類）は、受け渡す相手（`FlowHub.Equipment`）が持ち、ここは消耗品の設定（ストッカー、プレートの置き場所、扱う種類など）を持ちます。2026-12-08 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Consumables`、公開の型 `FlowHub.Consumables.Contracts`
- DB：スキーマ `consumables`。届ける・回収する予約はメモリーにだけ持ちます。
  - 構成：`devices`・`stations`（シリアルナンバーだけ。受け渡しパネルと装置の種類は、スキーマ `equipment` から読む）、`device_stockers`、`device_slot_ranks`、`station_kinds`、`process_types`、`kind_settings`、`varieties`、`plate_types`、`stocker_settings`、`plate_place_settings`、`plate_place_counts`、`settings`（ステーションの選び方、プレートを運ぶキャリアの種類）
  - 消耗品：`consumables`、`outstanding_replenishments`（補充待ち）、`expected_arrivals`（入庫の予定）、`consumable_history`（これまでの動き）
  - プレート：`placed_plates`、`plate_requests`、`empty_plates`、`empty_plates_report_numbers`、`plate_recoveries`、`plate_needed_since`、`refused_stations`（作れないと応答したステーション）

## システム構成

```mermaid
flowchart LR
    ToolPlanning["FlowHub.ToolPlanning<br/>（不足と回収を聞く、予約を付ける、<br/>ステーションに出す ID を頼む）"]
    Api["FlowHub.Api<br/>（画面の操作、構成の編集、画面への様子、<br/>これまでの動きを消すタイマー）"]
    Gateway["FlowHub.Gateway<br/>（装置・ステーションの知らせ）"]
    Simulator["FlowHub.Simulator<br/>（装置・ステーション・上位システムの代わり）"]

    subgraph consumables["FlowHub.Consumables"]
        Contracts["FlowHub.Consumables.Contracts<br/>IConsumablesPlanning、IStationGateway、<br/>IUpstreamGateway、IConsumablesStore、所在、ID、イベント"]
        Service["Application<br/>ConsumablesService（構成、ステーション、装置の知らせ、<br/>手入力、指名、プレート、出す ID、様子）、Subscriptions"]
        Domain["Domain<br/>ConsumableLedger、ConsumablesCatalog、DeviceEvaluator、<br/>StockerEvaluator、SlotPlanner、ReplenishmentBook、<br/>PlateRequestBook、PlatePlaceBook、StationPlateStock"]
        Repo["Infrastructure<br/>DbConsumablesStore、HistoryCodec"]
    end

    Dispatching["FlowHub.Dispatching.Contracts<br/>（受け渡しの完了、許可を出してよいか）"]
    Equipment["FlowHub.Equipment.Contracts<br/>（IDeviceRegistry、IStationRegistry、IEquipmentDirectory、<br/>シリアルナンバー、装置の種類）"]
    Map["FlowHub.Map.Contracts"]
    BB["FlowHub.BuildingBlocks"]
    DB[("スキーマ consumables")]

    ToolPlanning -->|"IConsumablesPlanning"| Contracts
    Api --> Service
    Gateway --> Contracts
    Simulator -.実装：装置・ステーション・上位システムのポート.-> Contracts
    Service -.実装.-> Contracts
    Service --> Domain
    Service --> Dispatching
    Service -->|"構成を変えるとき、先に登録へ書く"| Equipment
    Repo -->|"受け渡しパネルを読む"| Equipment
    Service --> Map
    Service --> BB
    Service --> Repo --> DB
    Dispatching -.イベント（受け渡しの許可を頼む、取りやめた）.-> Service
    Contracts -.イベント（在庫が変わった、食い違い、待っている、詰まり、登録のずれ など）.-> ToolPlanning
    Contracts -.イベント.-> Api
```

- 装置・ステーション・上位システムとのやり取りは、すべてポートを通します。受け渡しの許可と完了は Equipment の受け渡しの窓口（`ITransferDesk`）を、ステーションのほかのやり取りは `IStationGateway`、上位システムは `IUpstreamGateway` を通します（2026-12-09）。本物の通信ができるまでは、シミュレーターが実装しています。
- 外への通信は、ロックを外してから送ります。届かなかったときは、頼んだものとして扱い、出し直さずに画面で知らせます（基本の原則3）。
- 装置・ステーションを加える・変える・消すときは、先に受け渡す相手の登録（`IDeviceRegistry`、`IStationRegistry`）へ書き、そのあと消耗品の設定を保存します。保存に失敗したら登録を戻します。戻すのにも失敗して、登録と消耗品の設定がずれたまま残ったときは、`DeviceRegistrationDiverged`・`StationRegistrationDiverged` を公開し、組み立てがログと画面で知らせます（消すときは、消耗品の設定を消したあと、登録から消せなかったとき）。

## ユースケース

```mermaid
flowchart LR
    Operator["運用（画面）"]
    Maintainer["保守（画面）"]
    Admin["管理者（画面）"]
    DeviceA["装置（知らせ）"]
    StationA["ステーション（知らせ）"]
    Upstream["上位システム"]
    ToolPlanningA["搬送計画"]
    DispatchingA["配車（イベント）"]

    subgraph consumables["FlowHub.Consumables"]
        U1(["ストッカーの設定を変える（段取り替え）"])
        U2(["出庫を頼む・要確認を直す"])
        U3(["届ける消耗品を指名する・取り消す"])
        U4(["在庫を手入力で登録・修正・削除する"])
        U5(["構成を編集する（装置、ステーション、<br/>種類、品種、プレートの種類）。<br/>装置とステーションは、先に受け渡す相手の登録へ書く"])
        U6(["受け渡しの完了・取り込み・廃棄リクエスト・<br/>プレートの置き場所を知らせる"])
        U7(["入庫・空のプレートの枚数・<br/>プレートの応答を知らせる"])
        U8(["入庫の予定（ID と品種）を登録する"])
        U9(["装置の不足と回収を判断する<br/>（詰まっていれば知らせる）"])
        U10(["届ける・回収する予約を付ける・解く"])
        U11(["ステーションに出す ID を頼み、確かめる"])
        U12(["受け渡しの許可を決める<br/>（入れ先・取り出すスロット）"])
        U13(["断った許可を頼み直す"])
        U14(["補充を頼む"])
        U15(["様子とこれまでの動きを見せる"])
        U16(["登録と消耗品の設定がずれたまま残ったら知らせる"])
    end

    Operator --> U1
    Operator --> U2
    Operator --> U3
    Operator --> U13
    Maintainer --> U4
    Admin --> U5
    U5 -.extend.-> U16
    DeviceA --> U6
    StationA --> U7
    Upstream --> U8
    ToolPlanningA --> U9
    ToolPlanningA --> U10
    ToolPlanningA --> U11
    ToolPlanningA --> U14
    DispatchingA --> U12
    Operator --> U15
```

## ドメインモデル

```mermaid
classDiagram
    class ConsumableLedger {
        <<集約：消耗品の台帳>>
        予約（届ける・回収する）
        指名・廃棄リクエスト・出庫の依頼
        入庫した順と日時
    }
    class ConsumableItem {
        ConsumableId Id
        VarietyId? 品種
        ConsumableKind? 種類
        ConsumableCondition 新品／中古品
        ConsumableLocation 所在
        NeedsCheckReason 要確認のわけ
    }
    class ConsumableLocation {
        <<所在>>
        AtStation・OnAgv・AtTransferUnit・InStocker・
        OnPlate・InProcessing・Unknown・Lost・LostInSlot
    }
    class ConsumablesCatalog {
        <<集約：構成>>
    }
    class DeviceLayout {
        DeviceSerialNumber Id
        PanelId 受け渡しパネル（登録から読む）
        int[] ストッカーごとのスロットの数
        int プレートの置き場所の枚数
        スロットの優先順位
    }
    class StationLayout {
        StationSerialNumber Id
        PanelId 受け渡しパネル（登録から読む）
        ConsumableKind[] 扱う種類
    }
    class ConsumableKindSettings {
        ConsumableKind 種類（ピーラー、カッター、砥石）
        ProcessTypeId 加工の種類
        KindCarriage 運び方（キャリア／プレート）
    }
    class DeviceStockerSetting {
        品種ごとの個数
        品種ごとの装置ごとの優先度
        置き場所ごとの設定
    }
    class DeviceEvaluator {
        <<判断：不足と回収と空き>>
    }
    class DeviceNeeds {
        品種ごとの不足
        DeviceRecovery[] 回収するもの
        int 空いているスロット
        bool ストッカーが詰まっている
    }
    class SlotPlanner {
        <<判断：入れ先と取り出すスロット>>
    }
    class ReplenishmentBook {
        品種ごとの補充を頼んだ数
    }
    class PlateRequestBook {
        <<ステーションに頼んだプレート>>
    }
    class PlatePlaceBook {
        <<置き場所のプレート>>
    }
    class StationPlateStock {
        <<空のプレートの枚数>>
    }

    ConsumableLedger "1" *-- "*" ConsumableItem
    ConsumableItem --> ConsumableLocation
    ConsumablesCatalog "1" *-- "*" DeviceLayout
    ConsumablesCatalog "1" *-- "*" StationLayout
    ConsumablesCatalog "1" *-- "*" ConsumableKindSettings
    ConsumablesCatalog "1" *-- "*" DeviceStockerSetting : 装置ごと
    DeviceEvaluator ..> ConsumableLedger
    DeviceEvaluator ..> DeviceStockerSetting
    DeviceEvaluator ..> DeviceNeeds : 返す
    SlotPlanner ..> DeviceLayout
    SlotPlanner ..> ConsumableLedger
    PlateRequestBook ..> StationPlateStock
    PlatePlaceBook ..> DeviceLayout
```

- 判断（不足と回収、入れ先のスロット、プレートを頼む先）は Domain の純粋な関数で行い、外への通信、DB への保存、イベントの公開は `ConsumablesService` が行います。
- `DeviceSerialNumber`・`StationSerialNumber` と装置の種類（`DeviceKind`）は、`FlowHub.Equipment.Contracts` の型です。

## オブジェクト

AA0001（スロット6）に DR-5 を3個置く設定で、1個足りず、ST0001 の T-0101 を届ける予約を付けた瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class dev1["AA0001 : DeviceLayout"] {
        受け渡しパネル = D1
        スロットの数 = 6
    }
    class set1["AA0001 の設定 : DeviceStockerSetting"] {
        DR-5 = 3個（優先度 1）
    }
    class st1["ST0001 : StationLayout"] {
        受け渡しパネル = ST
        扱う種類 = ピーラー
    }
    class c1["T-0101 : ConsumableItem"] {
        品種 = DR-5
        新品
        所在 = AtStation(ST0001)
        予約 = AA0001 へ届ける
    }
    class c2["T-0102 : ConsumableItem"] {
        品種 = DR-5
        新品
        所在 = InStocker(AA0001, 1-1)
    }
    class c3["T-0103 : ConsumableItem"] {
        品種 = DR-5
        中古品
        所在 = InStocker(AA0001, 1-2)
        廃棄リクエスト = AA0001
    }
    class needs["AA0001 の判断 : DeviceNeeds"] {
        不足 = DR-5 が 1個
        回収 = T-0103（廃棄）
        空いているスロット = 3
        詰まっている = false
    }

    dev1 ..> set1
    c2 ..> dev1
    c3 ..> dev1
    c1 ..> st1
    needs ..> dev1
```
