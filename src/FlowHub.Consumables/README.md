# 消耗品の管理（FlowHub.Consumables）

消耗品、在庫、所在、これまでの動き、消耗品の種類・品種・プレートの種類の構成、ストッカーの設定、不足と回収の判断、受け渡しの許可の中身（入れ先・取り出すスロット、プレートの置き場所）、プレート、段取り替えを受け持ちます。ステーションは、仕様が固まるまで、このコンテキストの中に置いています。ステーションとのやり取り（知らせ、頼み、受け渡しの許可の中身、頼んだプレートの記録）は `StationDesk` の1か所に集めてあり、仕様が決まったらそこを差し替えます（外へ出す通信は `IStationGateway`）。装置とステーションの登録（シリアルナンバー、受け渡しパネル、装置の種類）は、受け渡す相手（[FlowHub.Equipment](../FlowHub.Equipment/README.md)）が持ち、ここは消耗品の設定（ストッカー、プレートの置き場所、扱う種類など）を持ちます。2026-12-09 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Consumables`、公開の型 `FlowHub.Consumables.Contracts`
- 参照してよい相手は、[docs/architecture.md](../../docs/architecture.md) の依存の図にあります（決まりのもとは `tests/FlowHub.ArchitectureTests/ContextRules.cs`）。
- 全体の中での位置は [docs/diagrams/](../../docs/diagrams/README.md)、仕様は [docs/domain/consumables.md](../../docs/domain/consumables.md)（「消耗品」「ステーション」「装置のストッカー」「プレート」）と [docs/domain/dispatching.md](../../docs/domain/dispatching.md)（「搬送の優先度」）を見ます。ここには、このプロジェクトの中身だけを書きます。

## システム構成

```mermaid
flowchart LR
    ToolPlanning["FlowHub.ToolPlanning<br/>（不足と回収を聞く、予約を付ける、<br/>ステーションに出す ID とプレートを頼む）"]
    Api["FlowHub.Api<br/>（画面の操作、構成の編集、画面への様子、<br/>これまでの動きを消すタイマー、<br/>シミュレーターの知らせを渡す）"]
    Simulator["FlowHub.Simulator<br/>（ステーション・上位システムの代わり）"]
    HostLink["FlowHub.HostLink<br/>（消耗品のスタンダード：入れ物の搬送の頼み、<br/>所在の報告）"]

    subgraph consumables["FlowHub.Consumables"]
        Containers["Application（消耗品のスタンダード）<br/>ContainerLedger（入れ物の記録と受け渡し）、<br/>ContainerSubscriptions。Domain：ContainerBook、ContainerSites"]
        Contracts["FlowHub.Consumables.Contracts<br/>IConsumablesLayout、IConsumablesStock、<br/>IConsumableRecordDesk、IPlateTransports、<br/>IStationGateway、IUpstreamGateway、<br/>IConsumablesStore、所在、ID、受け渡しの中身、イベント"]
        Service["Application<br/>ConsumablesService（入り口）、ConsumablesState（状態とロック）、<br/>役割ごとのクラス（StationDesk ほか）、ConsumablesSubscriptions"]
        Domain["Domain<br/>ConsumableLedger、ConsumablesCatalog、DeviceEvaluator、<br/>StockerEvaluator、SlotPlanner、ReplenishmentBook、<br/>PlateRequestBook、PlatePlaceBook、StationPlateStock、<br/>PlateMaking、PlateNeedFinder"]
        Repo["Infrastructure<br/>ConsumablesDatabase、DbConsumablesStore、HistoryCodec"]
    end

    Dispatching["FlowHub.Dispatching.Contracts<br/>（IDispatchingService：受け渡しの完了を伝える、<br/>許可を出してよいかを聞く）"]
    Equipment["FlowHub.Equipment.Contracts<br/>（ITransferDesk、IDeviceRegistry、IStationRegistry、<br/>IEquipmentDirectory、シリアルナンバー、装置の種類）"]
    Map["FlowHub.Map.Contracts<br/>（PanelId）"]
    BB["FlowHub.BuildingBlocks"]
    DB[("スキーマ consumables")]

    ToolPlanning -->|"構成、在庫と予約、人の操作、プレートの4つの口"| Contracts
    Api --> Service
    Simulator -.実装：ステーションと上位システムのポート.-> Contracts
    Service -.実装.-> Contracts
    Service --> Domain
    Service -->|"完了を伝える、状態を聞く"| Dispatching
    Service -->|"受け渡しの許可を出す。<br/>構成を変えるとき、先に登録へ書く"| Equipment
    Repo -->|"受け渡しパネルを読む"| Equipment
    Service --> Map
    Service --> BB
    Service --> Repo --> DB
    Dispatching -.イベント（受け渡しの許可を頼む、取りやめた）.-> Service
    Equipment -.イベント（受け渡しの完了 TransferReported）.-> Service
    Contracts -.イベント（在庫が変わった）.-> ToolPlanning
    Contracts -.イベント（食い違い、待っている、詰まり、登録のずれ など）.-> Api
    HostLink -->|"IContainerLedger"| Contracts
    Containers -.実装.-> Contracts
    Containers -->|"許可に入れ物の ID を添える"| Equipment
    Containers --> Repo
    Contracts -.イベント（入れ物の所在が変わった、取り除いた、照合の食い違い）.-> HostLink
```

- 装置・ステーション・上位システムとのやり取りは、すべてポートを通します。
  - 受け渡しの許可は、Equipment の受け渡しの窓口（`ITransferDesk.GrantAsync`）から出します。完了は、窓口が公開するイベント `TransferReported` で受けます（要求元が `consumables` のものだけ）。装置へ直接つなぐポート（`IDeviceGateway`）は、もうありません。
  - ステーションのほかのやり取り（出庫を頼む、プレートを頼む、出す ID を頼む）は `IStationGateway`、上位システム（補充、段取り替えのエラー）は `IUpstreamGateway` です（空のプレートの不足は、上位へは送らず、画面で知らせるだけ。`PlateShortageNoticed`。2026-12-17）。本物の通信ができるまでは、シミュレーターが実装しています。
- 装置とステーションからの知らせ（取り込んだ、ストッカーに入れた、入庫した、など）は、`ConsumablesService` の `Report…Async` を呼んで渡します（中では、装置の知らせは `DeviceReports`、ステーションの知らせは `StationDesk` が受けます）。今は、組み立て（`FlowHub.Api` の `ConsumablesSimulationTarget`）がシミュレーターの知らせを渡しています。
- 外への通信は、ロックを外してから送ります。届かなかったときは、頼んだものとして扱い、出し直さずに `ExternalCallFailed` で知らせます（基本の原則3、5）。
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
    EquipmentA["受け渡しの窓口（イベント）"]
    Timer["タイマー"]

    subgraph consumables["FlowHub.Consumables"]
        U1(["ストッカーの設定を変える（段取り替え）"])
        U2(["出庫を頼む・取り消す、<br/>要確認を直す"])
        U3(["届ける消耗品を指名する・取り消す"])
        U4(["在庫を手入力で登録・修正・削除する"])
        U5(["構成を編集する（装置、ステーション、<br/>種類、品種、プレートの種類、入庫の予定）。<br/>装置とステーションは、先に受け渡す相手の登録へ書く"])
        U6(["取り込み・ストッカーに入れた・戻した・<br/>照合のエラー・廃棄リクエスト・<br/>プレートの回収の指示・段取り替えのリクエストを知らせる"])
        U7(["入庫・出庫・廃棄品の排出・空のプレートの枚数・<br/>プレートの応答とできた知らせを知らせる"])
        U8(["入庫の予定（ID と品種）を登録する"])
        U9(["装置の不足と回収を判断する<br/>（詰まっていれば知らせる）"])
        U10(["届ける・回収する予約を付ける・解く"])
        U11(["ステーションに出す ID を頼み、確かめる"])
        U12(["受け渡しの許可を決めて、窓口から出す<br/>（入れ先・取り出すスロット、置き場所）"])
        U13(["断った許可を頼み直す"])
        U14(["補充を頼む"])
        U15(["様子とこれまでの動きを見せる"])
        U16(["登録と消耗品の設定がずれたまま残ったら知らせる"])
        U17(["受け渡しの完了で所在を変え、配車に伝える"])
        U18(["プレートを頼む・届け先を変える・回収を決める"])
        U19(["受け渡しの途中で取りやめた搬送のものを所在不明にする"])
        U20(["プレートの応答がなければ知らせる"])
        U21(["古いこれまでの動きを消す"])
        U22(["入れ物の記録を作る・取り除く・所在を直す<br/>（消耗品のスタンダード）"])
        U23(["入れ物の ID を添えて許可を出し、<br/>完了で照合して所在を変える（スタンダード）"])
    end

    HostLinkA["上位との連携（スタンダード）"]
    HostLinkA --> U22
    Operator --> U22
    DispatchingA --> U23
    EquipmentA --> U23

    Operator --> U1
    Operator --> U2
    Operator --> U3
    Operator --> U13
    Operator --> U15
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
    ToolPlanningA --> U18
    DispatchingA --> U12
    DispatchingA --> U19
    EquipmentA --> U17
    Timer --> U20
    Timer --> U21
```

- 出庫、手入力（登録・直す・消す）、指名は、画面からは搬送計画（`ToolPlanningService`）を通ります。割り当て前の搬送（プレートの回収も）を取りやめてから、ここを呼ぶためです。
- 受け渡しの流れは、次の順です。
  1. 配車が `TransferPermissionRequested` を公開する。
  2. ロックの中で許可の中身を決める（`SlotPlanner`）。出せなければ `TransferPermissionRefused` を公開し、断ったことを覚える（画面から頼み直せる）。
  3. ロックを外してから、窓口（`ITransferDesk`）へ許可を出す。
  4. 相手が完了を知らせると、窓口が `TransferReported` を公開する。
  5. 知らせの ID を正として所在を変え、配車に完了を伝え、`StockChanged` を公開する。頼んだ中身と違えば `TransferMismatched` も公開する。

## ドメインモデル

```mermaid
classDiagram
    class ConsumableLedger {
        <<集約：消耗品の台帳>>
        予約（届ける・回収する）
        指名・廃棄リクエスト・出庫の依頼
        入庫した順と日時、出したステーション
        変わった消耗品の覚え（保存のため）
        +InDevice(device)
        +InStation(station)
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
        OnPlate・InProcessing・LostLocation・LostInSlot
    }
    class ConsumablesCatalog {
        <<集約：構成>>
        加工の種類・プレートの種類・品種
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
        ConsumableKind 種類（グラインダーホイール、ダイシングブレード、プリカットボード）
        ProcessTypeId 加工の種類
        KindCarriage 運び方（キャリア／プレート）
    }
    class DeviceStockerSetting {
        品種ごとの個数
        品種ごとの装置ごとの優先度
        置き場所ごとの設定 PlatePlaceSetting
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
    class PendingTransfer {
        <<許可を出して、完了を待つ受け渡し>>
        TransferEnd 相手（ストッカー／置き場所／ステーション）
        TransferSide 積む／降ろす
        ConsumableId[] 頼んだもの
    }
    class ReplenishmentBook {
        品種ごとの補充を頼んだ数
        入庫の予定（ID と品種）
    }
    class PlateRequestBook {
        <<ステーションに頼んだプレート>>
        PlateRequestRecord 段階は Requested・Accepted・Made
    }
    class PlatePlaceBook {
        <<置き場所のプレート>>
        置いてあるプレート、要るようになった時刻、
        回収すると決めたこと、確かめてください
    }
    class StationPlateStock {
        <<空のプレートの枚数>>
        知らせの番号、作れないと応答したステーション
    }
    class PlateMaking {
        <<判断：ステーションで作れるか、足りないわけ>>
    }
    class PlateNeedFinder {
        <<判断：プレートの要る置き場所、届け先>>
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
    SlotPlanner ..> PendingTransfer : ふさがったスロットを読む
    PlateMaking ..> ConsumableLedger
    PlateMaking ..> PlateRequestBook
    PlateMaking ..> StationPlateStock
    PlateNeedFinder ..> ConsumablesCatalog
    PlateNeedFinder ..> PlateRequestBook
    PlateNeedFinder ..> PlatePlaceBook
```

- 判断（不足と回収、入れ先のスロット、プレートを作れるか、プレートの要る置き場所）は Domain の副作用のない関数で行い、外への通信、DB への保存、イベントの公開、タイマーは Application の役割ごとのクラス（下の「主な型と入り口」）が行います。
- `DeviceSerialNumber`・`StationSerialNumber` と装置の種類（`DeviceKind`）は、`FlowHub.Equipment.Contracts` の型です。ID は、どれも値の型です（`ConsumableId`、`VarietyId`、`ProcessTypeId`、`PlateTypeId`、`PlateRequestId`、`SlotRef`）。
- 配車に渡す文字の参照は、型の中に閉じ込めています。受け渡しの相手は Equipment の `TransferPartnerReference`（ここでは `Endpoints` が包む）、プレートの荷は `PlateCargo`（`plate:番号`）と `PlacedPlateCargo`（`placed-plate:置き場所:装置`）です。

消耗品のスタンダードの入れ物の記録（2026-12-16。下の「消耗品のスタンダードの入れ物の記録」）は、上の消耗品の記録とは別の集約です。

```mermaid
classDiagram
    direction LR
    class ContainerLedger {
        <<Application>>
        Containers()
        RegisterFoundAsync()
        RemoveAsync()
        CorrectPlaceAsync()
        OnTransferPermissionRequestedAsync()
        OnTransferReportedAsync()
        OnTransportCanceledAsync()
    }
    class ContainerBook {
        <<Domain・集約>>
        Restore() 再起動で AGV の中を所在不明に
        Register() Remove() Move()
        CheckTransfer() Grant() Decide() Complete() Abandon()
    }
    class ContainerSites {
        <<Domain>>
        Setup(構成, プレートを運ぶキャリア)
    }
    class ContainerRecord {
        <<Contracts>>
        ContainerId Id
        PlateTypeId Kind
        ContainerLocation Location
    }
    class ContainerLocation {
        <<Contracts>>
        ContainerAt(ContainerPlace) ステーションか装置
        ContainerInAgv(TransportId)
        ContainerLost(わけ)
    }
    ContainerLedger --> ContainerBook
    ContainerLedger ..> ContainerSites
    ContainerBook "1" o-- "*" ContainerRecord
    ContainerRecord --> ContainerLocation
```

## オブジェクト

AA0001（スロット6）に DR-5 を3個置く設定で、1個足りず、ST0001 の T-0101 を届ける予約を付けた瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class dev1["AA0001 : DeviceLayout"] {
        受け渡しパネル = D1
        スロットの数 = 6
        置き場所の枚数 = 0
    }
    class set1["AA0001 の設定 : DeviceStockerSetting"] {
        DR-5 = 3個（優先度 1）
    }
    class st1["ST0001 : StationLayout"] {
        受け渡しパネル = ST
        扱う種類 = グラインダーホイール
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

消耗品のスタンダードで、上位の頼み C-1（入れ物 P-1 を ST0001 から AA0001 へ）の搬送 #31 が、ST0001 で積み終えた瞬間です（値は例）。

```mermaid
classDiagram
    direction LR
    class p1["P-1 : ContainerRecord"] {
        種類 = BLADE-PLATE
        所在 = ContainerInAgv(#31)
    }
    class p3["P-3 : ContainerRecord"] {
        種類 = BLADE-PLATE
        所在 = ContainerLost(idMismatch)
    }
    class grant["#31 の降ろす許可 : 覚え"] {
        入れ物 = P-1
        相手 = 装置 AA0001
    }
    class site["AA0001 : ContainerSite"] {
        受け渡しパネル = D1
        受ける種類 = BLADE-PLATE
    }
    grant ..> p1
    grant ..> site
```

## 主な型と入り口

### Application（`FlowHub.Consumables/Application`）

入り口は `ConsumablesService` の1つだけです（公開のメンバーはここに並び、中身は役割ごとのクラスへ渡すだけ）。役割ごとのクラスは、どれも1つの状態（`ConsumablesState`）を、その1つのロックの下で読み書きします。

```mermaid
classDiagram
    direction LR
    class ConsumablesService {
        <<入り口。搬送計画に見せる4つの口>>
    }
    class ConsumablesState {
        <<状態とロック>>
        構成・台帳・受け渡し待ち・プレートの記録 など
        Locked / LockedAsync（外す前に後始末）
        読み方と、これまでの動きに残す変え方
    }
    class ConsumablesOutbound {
        <<外への通信とイベント>>
    }
    class StationDesk {
        <<ステーションの役割>>
    }
    class PlateLogistics
    class TransferPermissions
    class DeviceReports
    class ConfigurationEditor
    class EquipmentEditor
    class StatusReader
    class ManualEntries
    class PlanningDesk

    ConsumablesService --> StationDesk
    ConsumablesService --> PlateLogistics
    ConsumablesService --> TransferPermissions
    ConsumablesService --> DeviceReports
    ConsumablesService --> ConfigurationEditor
    ConsumablesService --> EquipmentEditor
    ConsumablesService --> StatusReader
    ConsumablesService --> ManualEntries
    ConsumablesService --> PlanningDesk
    TransferPermissions --> PlateLogistics
    TransferPermissions --> StationDesk
    PlateLogistics --> StationDesk
    PlateLogistics --> PlanningDesk
    DeviceReports --> PlateLogistics
    ConfigurationEditor --> PlateLogistics
    ConfigurationEditor --> StationDesk
    EquipmentEditor --> ConfigurationEditor
    StationDesk ..> ConsumablesState
    StationDesk ..> ConsumablesOutbound
```

- 図では、どの役割も使う `ConsumablesState` と `ConsumablesOutbound` への線を、`StationDesk` のほかは省いています。
- 役割どうしの呼び出しは、図の矢印の向きだけです（循環しません）。どれもロックの中で呼ぶ部品（許可を決める、プレートの記録を変える、など）で、ロックを取り直しません。

| クラス | 受け持ち |
|---|---|
| `ConsumablesService` | 入り口。組み立て（`FlowHub.Api`）と搬送計画が呼ぶ公開のメンバー、購読者が呼ぶ `On…Async` |
| `ConsumablesState` | 状態（構成、台帳、受け渡し待ち、完了した受け渡し、補充、プレートの記録、断った許可、知らせたことの覚え、段取り替えのエラー）とロック。ロックを外す前の後始末。状態の読み方（使われているか、届けられるか、など）と、これまでの動きに残す変え方（`Put`・`Drop`・`MarkLost`）。ステーションに在庫が増えたときの `NoteStockArrived`（プレートを作れないと応答したステーションに、また頼めるようにする。入庫・読み取り・降ろした完了・要確認を直した・手入力・プレートを返した、のどれでも呼ぶ） |
| `ConsumablesOutbound` | 外への通信（ためてからロックの外で送る。時間切れと失敗の知らせ）と、イベントの公開 |
| `StationDesk` | **ステーションの役割**。ステーションの知らせ（ID の読み取りによる入庫、出庫、廃棄品の排出、空のプレートの枚数、プレートの応答とできた知らせ）、要確認を直す、ステーションへの頼み（出庫、出す ID、プレート）、ステーションとの受け渡しの許可の中身（`GrantTransfer`）、頼んだプレートの記録の変わり方（`Apply`）と応答待ちのタイマー、作れるステーション。未決事項 #1・#2（ステーションの仕様、外部機器とのやり取りの方式）が決まったら、ここを差し替える |
| `PlateLogistics` | プレートの要る置き場所、作れないときの知らせ、届け先、置き場所の設定が変わったとき、プレートの受け渡し（装置の側）と完了・中断、回収（回収するプレートを扱うステーションは、載っているものの種類で決める。わからなければ、そのプレートの種類を使う消耗品の種類をすべて扱うステーションだけ。2026-12-10） |
| `TransferPermissions` | 受け渡しの許可（ストッカーのスロットを決める）と頼み直し、取りやめ、完了で所在を変えて配車に伝える。受け渡しの途中で中断した搬送の打ち切り（`AbandonTransferAsync`）は、取りやめの知らせを受けた消耗品の管理と搬送計画のどちらが先に呼んでも同じ結果になる（購読の登録の順に頼らない） |
| `DeviceReports` | 装置の知らせ（取り込み、ストッカーに入れた・戻した、プレートに戻した、照合のエラー、交換、廃棄リクエスト、段取り替えのリクエスト） |
| `ConfigurationEditor` | 起動のときの読み込み（`LoadConfiguration`）、登録、ストッカーの設定、加工の種類・消耗品の種類・プレートの種類・品種・入庫の予定の編集、構成を変える包み（`ChangeConfigurationAsync`） |
| `EquipmentEditor` | 装置とステーションを加える・変える・消す（先に Equipment の登録へ書く） |
| `StatusReader` | 画面に出す様子（`ReadStatuses`、`ReadConsumables`、`ReadConfiguration`）と、これまでの動き |
| `ManualEntries` | 在庫の手入力（登録、直す、消す）と、届ける消耗品の指名 |
| `PlanningDesk` | 搬送計画への口（構成と消耗品の参照、不足と回収の判断、ステーションの在庫、予約、補充、待っている・詰まりの知らせ） |
| `ReplenishmentWatch` | 補充の待ちの見張り。まだ入庫されていない数が 0 から増えたら（待ちはじめ）タイマーをかけ、`ReplenishmentOverdueAfter`（既定 60分）たってもまだ残っていれば、品種ごとに1回 `ReplenishmentOverdue` を公開する。0 になったら待ちを終える。変わったことは、ロックを外す前の後始末（`ConsumablesState.SaveNow`。DB に残せたあと）から受け取る。待ちはじめた時刻は DB に残し、起動のときに戻した数は、その時刻から数える（`Restored`。もう過ぎていれば、すぐ知らせる） |
| `ShipmentWatch` | 出庫の待ちの見張り。出庫を頼んだ時刻（DB に残す）から `ShipmentOverdueAfter`（既定 60分）たっても出なければ、消耗品ごとに1回 `ShipmentOverdue` を公開する |
| `OverdueWatch<TKey>` | 上の2つの見張りの共通の部分（待ちごとのタイマー、1回だけ知らせる、古いタイマーの見分け） |
| `PickRetry` | ステーションが出す ID を返さなかった（この回は届けないとした）品種の判断し直し。ステーションと品種ごとに、`PickRetryAfter`（既定 1分）のあとに1回だけ `StockChanged` を公開する（搬送計画が判断をやり直す）。それでもだめなら、そのステーションと品種でうまくいくまで、もう判断し直さない（ほかの変化を待つ）。うまくいったら止め、また1回判断し直せるようにする。覚えはメモリーにだけ持つ |
| `ConsumablesTimers` | タイマー（プレートの応答待ち、補充の待ち、出す ID の判断し直し）の、時間が過ぎたときの処理を走らせる包み。交通整理・配車のタイマーと同じ扱いで、何かをしたら組み立てがつないだ後始末（`AttachAfterBackgroundWork`）を呼び、例外は組み立てがつないだ口（`AttachTimerFailures`）へ、どの処理かを添えて渡してから後始末を呼ぶ（自動ではやり直さない）。走っている処理は `WhenTimersIdleAsync` で待てる |

- `ConsumablesSubscriptions`（`Subscriptions.cs`）：購読の登録。購読するのは、配車の `TransferPermissionRequested`・`TransportCanceled` と、Equipment の `TransferReported` です。
- `ConfigurationOutcome`：構成を変えた結果（ふつうの結果か、登録とのずれが残ったか）を、ロックの中から後始末へ渡す型です。
- 設定できる時間：`ExternalCallTimeout`（外への通信。既定 10秒）、`PickTimeout`（ステーションが ID を返すまで。既定 30秒）、`PlateAnswerTimeout`（プレートの応答がないと知らせるまで。既定 5分）、`ShipmentOverdueAfter`（出庫が終わらないと知らせるまで。既定 60分）、`ReplenishmentOverdueAfter`（補充が入庫されないと知らせるまで。既定 60分）、`PickRetryAfter`（ステーションが出す ID を返さなかったときに、判断し直すまで。既定 1分）。

### Domain（`FlowHub.Consumables/Domain`）

| 型 | 受け持ち |
|---|---|
| `ConsumableLedger`、`ConsumableItem` | 消耗品の記録、予約、指名、廃棄リクエスト、出庫の依頼、入庫した順。変わった ID を覚えておき、保存のときに渡す |
| `ConsumablesCatalog`、`DeviceStockerSetting`、`VarietySetting` | 構成と、互いの決まりの確かめ（ストッカーの設定を断るわけ `Refusal` など） |
| `DeviceEvaluator`、`StockerEvaluator` | 不足・回収・空き・詰まりの判断（`DeviceNeeds` を返す） |
| `SlotPlanner`、`PendingTransfer`、`TransferEnd` | 入れ先と取り出すスロットの決め方、許可を出した受け渡しと、完了のあとの所在 |
| `ReplenishmentBook` | 補充を頼んでまだ入庫されていない数、入庫の予定、未登録で入庫したもの |
| `PlateRequestBook`、`PlateRequestChange` | ステーションに頼んだプレートの段階。変わり方（`Saved`・`Removed`・`Unchanged`）を返し、`Commit` で反映する |
| `PlatePlaceBook`、`StationPlateStock`、`PlateMaking`、`PlateNeedFinder`（`PlateStock.cs`） | 置き場所のプレート、空のプレートの枚数、作れるかの判断、プレートの要る置き場所と届け先 |
| `PlateEntry` | 手入力で、プレートの置き場所に入れられるかの判断（プレートがあるか、確認待ちか、種類、混ざり、個数） |
| `CompletedTransfers` | 完了を受けた搬送の覚え（新しいほうから 1,000 件。重なった知らせを見分ける） |
| `HandledPermissionRequests` | 許可の頼みを受けた、搬送と積むか降ろすかの組の覚え（新しいほうから 1,000 件。同じ頼みが2回届いたら、2回目は何もしない。基本の原則3） |
| `HistoryChanges` | 前と後の様子から、これまでの動きに残す変わり方を作る |
| `DeviceKinds`、`RegistrationResults` | 装置の種類の決め方、登録の結果を構成の結果に写す |

### Infrastructure と本体の直下

- `ConsumablesDatabase.OpenAsync`：DB を開く入り口（公開）。`IEquipmentDirectory` を受け取り、受け渡しパネルは登録から読みます。
- `DbConsumablesStore`（`IConsumablesStore`）：保存と読み込み。`HistoryCodec`：これまでの動きを、種類と JSON にして残します。
- `NoDiscardedConsumables`：DB を使わないときの、何も残さない、「廃棄した」記録の保存先です。
- `NoConsumableHistory`：DB を使わないときの、何も残さない、これまでの動きの保存先です（構成と記録は、保存先を渡さなければ `PendingWrites` が捨てます）。

## 公開しているもの（Contracts）

- **窓口**：搬送計画に見せる口は、役割ごとに4つです。`IConsumablesLayout`（構成）、`IConsumablesStock`（不足と回収の判断、在庫、予約、補充、出す ID、待っている・詰まりの知らせ）、`IConsumableRecordDesk`（人の操作：指名、手入力、出庫）、`IPlateTransports`（プレート）。実装は、どれも `ConsumablesService` です。
- **ポート**：`IStationGateway`（出庫を頼む、プレートを頼む、出す ID を頼む）、`IUpstreamGateway`（補充、段取り替えのエラー）、`IConsumablesPersistence`・`IConsumableHistoryStore`・`IConsumablesStore`（保存先）。
- **受け渡しの中身**（Equipment の窓口に渡す）：`StockerTransferContents`、`StationTransferContents`、`DevicePlateTransferContents`、`StationPlateTransferContents`。完了で届く中身は `ConsumablesTransferred` です。
- **通信をためる入れ物**：`OutboundCalls`。呼ぶ側（搬送計画）が自分のロックを外してから `SendAsync` で送ります。
- **イベント**（どれも `ConsumablesEvents.cs` と `StationPicks.cs`）：

| イベント | いつ |
|---|---|
| `StockChanged` | 判断にかかわる在庫・設定が変わった（搬送計画が判断をやり直す） |
| `TransferPermissionRefused` | 受け渡しの許可を出せなかった（空きが足りない、ストッカーにない） |
| `TransferMismatched`、`DeviceReportMismatched`、`StationReportMismatched`、`PlateContentsMismatched` | 知らせが、記録や頼んだ中身と食い違った |
| `UnrecordedPlateReported` | 記録にないプレートについて、装置から知らせが来た |
| `ExternalCallFailed` | 外への通信が失敗した、時間切れになった |
| `StationPickFailed` | ステーションが、届けられる ID を返さなかった |
| `PlateRequestUnanswered` | 頼んだプレートの応答が、決まった時間なかった |
| `ReplenishmentOverdue` | 補充を頼んでから、決まった時間たっても入庫されない（品種ごとに、待ちはじめから1回） |
| `ShipmentOverdue` | 出庫を頼んでから、決まった時間たっても出ない（消耗品ごとに、頼んだ時刻から1回） |
| `ConsumableTransportWaiting`、`PlateTransportWaiting`、`PlateShortageNoticed`、`StockerJammed` | 搬送を頼めずに待っている、作れない、詰まっている（基本の原則5） |
| `DeviceRegistrationDiverged`、`StationRegistrationDiverged` | 登録と消耗品の設定が、ずれたまま残った |
| `ContainerLocationChanged`、`ContainerRemoved` | 消耗品のスタンダード：入れ物の所在が変わった、記録から外した（`Containers.cs`） |
| `ContainerTransferMismatched`、`ContainerTransferNotGranted`、`ContainerTransferGrantFailed` | 消耗品のスタンダード：完了の ID が約束と違った、許可を出さなかった、許可を送れなかった |

## DB のテーブル

スキーマは `consumables` です（SQLite ではファイル名）。届ける・回収する予約は、メモリーにだけ持ちます。

- 構成：`devices`・`stations`（シリアルナンバーだけ。受け渡しパネルと装置の種類は、スキーマ `equipment` から読む）、`device_stockers`、`device_slot_ranks`、`station_kinds`、`process_types`、`kind_settings`、`varieties`、`plate_types`、`stocker_settings`、`plate_place_settings`、`plate_place_counts`、`settings`（ステーションの選び方、プレートを運ぶキャリアの種類）
- 消耗品：`consumables`、`outstanding_replenishments`（補充待ち）、`expected_arrivals`（入庫の予定）、`consumable_history`（これまでの動き）、`discarded_consumables`（「廃棄した」記録。たまり続けるので起動では読まず、メモリーに持たない。要るときに `IDiscardedConsumableStore` で読む）
- プレート：`placed_plates`、`plate_requests`、`empty_plates`、`empty_plates_report_numbers`、`plate_recoveries`、`plate_needed_since`、`refused_stations`（作れないと応答したステーション）
- 段取り替え：`setup_errors`（装置と、ストッカーの設定になかった品種。品種の表とはつながない。装置を消すと一緒に消える。2026-12-17）
- 消耗品のスタンダードの入れ物：`containers`（入れ物の ID、種類、所在の種類、ステーションか装置のシリアルナンバー、積んだ搬送、所在不明のわけ、記録を作った時刻。マイグレーション `InitialConsumables`）

マイグレーションは `Infrastructure/Migrations` にあります（PostgreSQL 用だけ）。

## ロックと後始末

- ロックは `ConsumablesState` の `_gate`（`SemaphoreSlim`）の1つだけです。どの役割も、`ConsumablesState` の `Locked`・`LockedAsync` を通ってロックを取ります（構成を変えるときは、`ConfigurationEditor.ChangeConfigurationAsync` が `LockedAsync` を使います）。
- ロックを外すところは `ConsumablesState.ReleaseGate` の1か所です。**ロックの中で書いたもの（構成、プレートの記録、段取り替えのエラーなど `ConsumablesState.Save` へ渡した書き込み）は、その場では残さず、`PendingWrites` にためます。** ロックを外すとき（`SaveNow`）に、変わった消耗品（台帳の `TakeChanged`）と補充待ち、これまでの動きと一緒に、**1つの束（`IConsumablesPersistence.SaveTogether`。DB では1つのトランザクション）で残します**（変わったものの束を1回で渡す。R13。2026-12-21）。
- ロックに入るとき（と束を残せたとき）に、状態の写し（各台帳の `Snapshot`。メモリーにだけ持つ、許可を待っている受け渡しや知らせた印も含む）を取ります。**束を残せなければ、写しに戻し、ためたものを捨てて、例外を返します**（処理を失敗にして状態を変えない。docs/domain/system.md「状態を変える処理の順番」。R8 の #19。2026-12-21）。中の値は変えられない record なので、写しは入れ物を写すだけです。
- その場で残せたかを確かめたい所は、`SaveNow` を呼んでその場で束を残します（装置とステーションの設定を、登録より先に残すとき。受け渡しの完了の `SaveOrRollBack`）。受け渡しの完了を残せなければ、写しに戻して、これまでの動きも書かずに例外を返します。許可は出したままなので、同じ完了がもう一度届いたら、はじめから扱います（2026-12-10 に決定）。
- 受け渡しの完了では、プレートの記録も、所在と同じ束で、完了を受けた印（`CompletedTransfers`）より先に残します。配車へ「受け渡しが済んだ」と伝えられなければ、記録は残したまま、伝えていない印（`UnrelayedTransfers`）を付けて、ログと画面で知らせ（`TransferCompletionNotRelayed`）、例外を返します。受け渡しの窓口が同じ完了を届け直したら、記録は変えずに配車へ伝え直します（R8 の #33。2026-12-21 にユーザーが決定）。
- 外への通信は、ロックの中では決めるだけにして（`OutboundCall` をためる）、ロックを外してから `SendAsync` で送ります。時間切れは `ExternalCallTimeout` で、`TimeProvider` のタイマーで切ります。
- イベントは、ロックを外してから公開します。保存が先、イベントがあとです。
- ロックを取る順番は、搬送計画 → 消耗品の管理 → Equipment・配車です。構成を変えるときだけ、ロックの中で Equipment の登録へ書くのを待ちます。頼み直しのときは、ロックの中で配車の状態（`TransferReadinessOf`）を読みます。
- 同じ知らせが重なっても、結果が変わらないようにしています（受け渡しの許可の頼みは `HandledPermissionRequests`、受け渡しの完了は `CompletedTransfers` と向き（受け渡しの窓口が同じ完了を届け直すので、積み込みの完了が降ろしの許可のあとに届いても、降ろしの完了としない）、空のプレートの枚数は知らせの番号、プレートの応答は段階で見分けます）。

## 再起動

- 起動のとき、`IConsumablesStore.LoadAsync` で読んだ `ConsumablesConfiguration` を `LoadConfiguration` に渡します。
- 残すもの：構成、ストッカーの設定、消耗品の記録（所在、指名、廃棄リクエスト、出庫の依頼、入庫した順）、補充待ち、入庫の予定、プレートの頼み・置いたプレート・回収の決定・空のプレートの枚数・「確かめてください」の置き場所（`plate_places_to_check`）、段取り替えのエラー（`setup_errors`。2026-12-17。`ConsumablesState.AddSetupError`・`ClearSetupErrors` が、DB に残してから覚え、DB から消してから忘れる）、これまでの動き。
- 残さないもの：届ける・回収する予約、許可を出して完了を待つ受け渡し、断った許可、知らせたことの覚え。搬送が残らないので、スタートしたら搬送計画が判断し直します。
- 記録で AGV の中にあった消耗品は、どこにあるか決まらないので、所在不明にして人の確認を待ちます（基本の原則2）。
- 届ける搬送を頼んでいたプレートの頼みは、まだ積んでいなければ「搬送を頼んでいない」に戻して頼み直し、積んでいたら（載っているものが AGV の中）頼みを終えます（D9）。終えた頼みは `PlatesLostOnRestart` で返し、組み立てがログと画面で知らせます。終えた頼みの届け先の置き場所は「確かめてください」にし（DB にも残す）、人が装置の画面で解く（`ResolvePlaceCheckAsync`）まで、プレートを頼みません（RX-21）。

## 消耗品のスタンダードの入れ物の記録（2026-12-16）

消耗品のスタンダード（docs/domain/host-link.md「消耗品のスタンダード」）では、上位が入れ物（プレート）を1つずつの ID で運ぶよう頼みます。このときだけ使う、消耗品の記録とは別の集約です（組み立てが `ConsumablesDatabase.OpenContainerLedgerAsync` か `InMemoryContainers.CreateAsync` で開きます。インテグレーテッドでは開きません）。

- **持つもの**：入れ物の ID・種類（プレートの種類）・所在（ステーションか装置、AGV の中、所在不明とわけ）だけ。載っている消耗品は知りません。
- **入り口**（`IContainerLedger`。使うのは上位との連携と、組み立ての画面の窓口）：`Containers`、`Setup`（運ぶために要る構成の写し：受けられる種類、受け渡しパネル、プレートを運ぶキャリア。決め方は `ContainerSites`）、`RegisterFoundAsync`（知らない ID を、添えた搬送元に記録する）、`RemoveAsync`（取り除いた・外へ出た）、`CorrectPlaceAsync`（所在不明か AGV の中の入れ物の所在を直す）。
- **受け渡し**：配車の `TransferPermissionRequested` で、上位の頼みの搬送（要求元 `hostlink-consumables`）なら、記録と合うかを確かめて、入れ物の ID を添えた許可（`ContainerTransferContents`）を窓口から出します。合わなければ出さずに `ContainerTransferNotGranted`、送れなければ `ContainerTransferGrantFailed`。完了（`TransferReported` の `ContainerTransferred`）で、知らせた ID を照合し、合えば所在を変え（積んだら AGV の中、降ろしたら相手）、違えば約束した入れ物を所在不明にして `ContainerTransferMismatched` を公開します。受け渡しの途中で取りやめた入れ物は所在不明にします。
- **ロック** は `ContainerLedger` の中の1つで、消耗品の記録のロックとは別です（構成の写しを読むときだけ、消耗品の管理のロックを取ります。順番は、入れ物 → 消耗品の管理）。保存してからメモリーを変え、ロックを外してからイベントを公開し、許可を送ります。
- **再起動**：AGV の中にあった入れ物は、所在不明（`restarted`）にして残し直し、組み立てがログと画面で知らせます（`LostOnRestart`）。
- テスト：`ContainerBookTests`、`ContainerSitesTests`、`ContainerLedgerTests`、`ContainerSubscriptionsTests`、`ContainerStoreTests`。

## 置き場所の「確かめてください」（RX-21）

- プレートが所在不明になった置き場所（再起動で積んでいたプレートの頼みを終えた、受け渡しの途中で中断した `AbandonPlateTransfer`）を、`PlatePlaceBook` で「確かめてください」にします。
- `PlateNeedFinder.Find`（プレートの要る置き場所）と `DestinationsFor`（積んだプレートの届け先）から外し、`AwaitingCheck`（`IPlateTransports.PlatePlacesAwaitingCheck`）で搬送計画に見せます。搬送計画は、待っているわけ `PlateWaitReason.PlaceNeedsCheck` を知らせます。
- 解くのは `ResolvePlaceCheckAsync`（`PlaceCheckResult.Resolved` か `NotNeedingCheck`）。解いたら `StockChanged` を公開します。プレートを置いても、回収しても、自動では解きません。
- あるあいだは、その置き場所を減らせず（`IsPlaceOccupied`）、装置は使われている（`IsDeviceInUse`）ものとします。装置の様子の `PlatePlaceLine.NeedsCheck` で画面に出します。
- プレートの応答待ちのタイマーは、頼んだ時刻から数え続けます。

## テスト

`tests/FlowHub.Consumables.Tests` にあります。DB を使うテストは SQLite です。

```
dotnet test --project tests/FlowHub.Consumables.Tests
```

- Domain の関数と台帳（I/O なし）：`StockerEvaluatorTests`、`DeviceEvaluatorTests`、`SlotPlannerTests`、`ConsumableLedgerTests`、`ConsumablesCatalogTests`、`ReplenishmentBookTests`、`PlateRequestBookTests`、`PlateStockTests`、`HistoryChangesTests`
- 値の型と参照：`ConsumableIdsTests`、`LocationsTests`、`TransferEndpointNamesTests`
- 窓口（偽物のポートと `ConsumablesService`）：`ConsumablesServiceTests`（受け渡し）、`ConsumablesPlanningTests`、`ConsumablesStationTests`、`ConsumablesStationKindTests`、`ConsumablesStationPickTests`、`ConsumablesDeviceNotificationsTests`、`ConsumablesDesignationTests`、`ConsumablesManualEntryTests`、`ConsumablesStatusTests`、`ConsumablesHistoryTests`、`ConsumablesConfigurationTests`、`ConsumablesEquipmentConfigurationTests`、`ConsumablesPlatePlaceTests`、`ConsumablesPlateRequestTests`、`ConsumablesPlateTransferTests`
- 購読と DB：`ConsumablesSubscriptionsTests`、`ConsumablesStoreTests`
- 共通の偽物：`TestDoubles.cs`（`NoDispatching`、`RecordingStations`、`RecordingUpstream`、`IgnoringReplenishment`、`RecordingPersistence` など）、`RecordingTransferDesk.cs`。時刻は公式の `FakeTimeProvider`（進めるとタイマーも動く）。準備は `ConsumablesFixture.cs`
- マイグレーションやテーブルの作りを変えたときは、PostgreSQL の統合テスト（`tests/FlowHub.IntegrationTests`）も流します。流し方は [AGENTS.md](../../AGENTS.md) にあります。
