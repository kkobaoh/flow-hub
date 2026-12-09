# 配車（FlowHub.Dispatching）

搬送の要求の受け付け、要求の間の調停（優先度の順、同じなら必要時刻の順）、AGV の割り当て、搬送の実行（状態遷移）、充電の判断、システムの運転状態（停止とスタート）を受け持ちます。**運ぶもの（消耗品やワーク）は知りません。** 2026-12-06 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Dispatching`、公開の型 `FlowHub.Dispatching.Contracts`
- DB：スキーマ `dispatching`（`agv_types`、`agvs`、`charging_defaults`）。AGV の種類の充電の値、AGV のキャリアの種類、充電の既定値を残します。搬送と待ち行列はメモリーにだけ持ちます（再起動したら、頼んだ側が判断し直して頼み直す）。

## システム構成

```mermaid
flowchart LR
    ToolPlanning["FlowHub.ToolPlanning<br/>（消耗品の搬送を頼む・取りやめる）"]
    Consumables["FlowHub.Consumables<br/>（受け渡しの完了を伝える、<br/>許可を出してよいかを読む）"]
    Api["FlowHub.Api<br/>（運転状態、搬送の一覧の操作、<br/>AGV の登録、画面への様子）"]
    Simulator["FlowHub.Simulator"]

    subgraph dispatching["FlowHub.Dispatching"]
        Contracts["FlowHub.Dispatching.Contracts<br/>IDispatchingService、IDispatchingRegistry、<br/>TransportOrder、TransportId、TransportPriority、イベント"]
        Service["Application<br/>DispatchingService、DispatchingRegistry、Subscriptions"]
        Domain["Domain<br/>Transport、TransportQueue、AgvDispatch、AgvCharging、<br/>AgvAssigner、UrgentReassignment、Unassignable、PathDistance"]
        Repo["Infrastructure<br/>DbDispatchingRegistryRepository"]
    end

    Traffic["FlowHub.Traffic.Contracts<br/>（AGV を動かす、AGV の様子）"]
    Map["FlowHub.Map.Contracts"]
    BB["FlowHub.BuildingBlocks"]
    DB[("スキーマ dispatching")]

    ToolPlanning -->|"IDispatchingService"| Contracts
    Consumables --> Contracts
    Api --> Contracts
    Simulator --> Contracts
    Service -.実装.-> Contracts
    Service --> Domain
    Service --> Traffic
    Service --> Map
    Service --> BB
    Service --> Repo --> DB
    Traffic -.イベント（着いた、キャリア、止まった、充電残量など）.-> Service
    Contracts -.イベント（受け渡しの許可、完了、中断、取りやめなど）.-> ToolPlanning
    Contracts -.イベント.-> Consumables
    Contracts -.イベント.-> Api
```

- 要求には、要求元、運ぶものの参照（中身のわからない ID）、搬送元と搬送先、キャリアの種類、優先度、必要時刻を持たせます。公開するイベントには要求元を入れ、各コンテキストは自分の頼んだ搬送のイベントだけを扱います。

## ユースケース

```mermaid
flowchart LR
    ToolPlanningA["搬送計画"]
    ConsumablesA["消耗品の管理"]
    Operator["運用（画面）"]
    TrafficA["交通整理（イベント）"]
    Timer["タイマー"]

    subgraph dispatching["FlowHub.Dispatching"]
        U1(["搬送を頼む（受け渡しパネルから、<br/>積んだまま止まった AGV から）"])
        U2(["割り当て前の搬送を取りやめる"])
        U3(["搬送を取りやめる（割り当てたあとも）"])
        U4(["待ち行列から AGV を割り当てる<br/>（優先度 → 必要時刻、近い AGV）"])
        U5(["運べる AGV がいなければ知らせる"])
        U6(["搬送を進める（移動、キャリア、<br/>受け渡しの許可を頼む）"])
        U7(["受け渡しの完了を受ける"])
        U8(["受け渡しが終わらなければ知らせる"])
        U9(["中断した搬送をやり直す・取りやめる"])
        U10(["充電に向かわせる・空いたポートへ回す"])
        U11(["運転状態をスタート・停止にする<br/>（停止で待機パネルへ止める）"])
        U12(["受け渡しの許可をいま出してよいかを答える"])
        U13(["経路の距離を見積もる"])
    end

    ToolPlanningA --> U1
    ToolPlanningA --> U2
    ToolPlanningA --> U3
    ToolPlanningA --> U13
    ConsumablesA --> U7
    ConsumablesA --> U12
    Operator --> U3
    Operator --> U9
    Operator --> U11
    TrafficA --> U6
    TrafficA --> U10
    U1 -.include.-> U4
    U4 -.extend.-> U5
    Timer --> U8
```

## ドメインモデル

```mermaid
classDiagram
    class Transport {
        <<搬送：状態遷移>>
        TransportId Id
        TransportStage 段階
        AgvSerialNumber? 割り当てた AGV
        TransportStage? 中断した段階
    }
    class TransportRequest {
        string 要求元
        string[] 運ぶものの参照
        TransferPoint 搬送元
        TransferPoint 搬送先
        CarrierTypeId キャリアの種類
        TransportPriority 優先度
        DateTimeOffset 必要時刻
        bool 降ろしたあとも積んだまま
        TransportId? 積んだ搬送（AGV から）
    }
    class TransferPoint {
        PanelId 受け渡しパネル
        string 受け渡しの相手
    }
    class TransportQueue {
        <<待ち行列：優先度 → 必要時刻 → 頼まれた順>>
        割り当てられなければ、急ぎの搬送へ付け替える()
    }
    class TransportStage {
        <<enumeration>>
        Waiting
        MovingToSource
        LoweringAtSource
        TransferringAtSource
        RaisingAtSource
        MovingToDestination
        LoweringAtDestination
        TransferringAtDestination
        RaisingAtDestination
        Completed
        Interrupted
        RaisingForRetry
        Canceled
    }
    class TransportAction {
        <<Transport が返すやること>>
        MoveAgv・LowerCarrier・RaiseCarrier・
        RequestTransferPermission・StopAgv・
        NotifyCompleted・NotifyInterrupted・NotifyCanceled
    }
    class AgvDispatch {
        <<AGV 1台の配車での様子>>
        AgvSerialNumber Id
        CarrierTypeId キャリアの種類
        ChargingPolicy 充電の値
        bool 積んでいる
    }
    class AgvCharging {
        ChargingState 状態
        int? 充電残量
        PanelId? 充電ポート
    }
    class ChargingState {
        <<enumeration>>
        Normal
        PendingAfterTransport
        SeekingPort
        WaitingForPort
        GoingToPort
        Charging
    }
    class TransportPriority {
        <<First・Ranked(n)・Unranked>>
    }
    class TransferReadiness {
        <<enumeration>>
        Ready
        SystemStopped
        Paused
        Interrupted
        NotTransferring
    }

    TransportQueue "1" o-- "*" Transport : 割り当て待ち
    Transport "1" *-- "1" TransportRequest
    TransportRequest --> TransferPoint
    TransportRequest --> TransportPriority
    Transport --> TransportStage
    Transport ..> TransportAction : 状態を進めて返す
    AgvDispatch "1" o-- "0..1" Transport : 割り当てている
    AgvDispatch "1" *-- "1" AgvCharging
    AgvCharging --> ChargingState
    Transport ..> TransferReadiness : 許可を出してよいか
```

- 判断（割り当て、運べる AGV がいるか、充電ポートの選び方、待機パネルの選び方）は Domain の純粋な関数で行い、交通整理への頼みとイベントは `DispatchingService` が行います。

## オブジェクト

ST0001 から AA0001 へ届ける搬送 #12 を AG0001 が運んでいて、搬送 #13 が割り当て待ちの瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class t12["#12 : Transport"] {
        段階 = TransferringAtDestination
        割り当てた AGV = AG0001
    }
    class r12["#12 の頼み : TransportRequest"] {
        要求元 = consumables
        運ぶものの参照 = T-0101
        キャリアの種類 = tool-carrier
        優先度 = Ranked(1)
        必要時刻 = 10:02
    }
    class src12["搬送元 : TransferPoint"] {
        ST / station:ST0001
    }
    class dst12["搬送先 : TransferPoint"] {
        D1 / device:AA0001
    }
    class t13["#13 : Transport"] {
        段階 = Waiting
    }
    class queue["待ち行列 : TransportQueue"]
    class a1["AG0001 : AgvDispatch"] {
        キャリアの種類 = tool-carrier
        積んでいる = true
    }
    class c1["AG0001 : AgvCharging"] {
        状態 = Normal
        充電残量 = 72
    }

    t12 *-- r12
    r12 --> src12
    r12 --> dst12
    a1 o-- t12
    a1 *-- c1
    queue o-- t13
```
