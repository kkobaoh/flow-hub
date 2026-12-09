# ワークの搬送計画（FlowHub.WorkPlanning）

ワークの搬送を、どのワークを・どこからどこへ頼むかを決めます。運ぶ先と運ぶワークの選び方、優先度と必要時刻、運ぶキャリアの種類、頼めずに待っているわけの知らせを受け持ちます。2026-12-09 時点のコードから描いています（受け渡しと、届け終えたあとの記録は、これから。docs/plan.md「ワーク搬送」の WK-9e）。

- プロジェクト：本体 `FlowHub.WorkPlanning`、公開の型 `FlowHub.WorkPlanning.Contracts`
- DB：持ちません。頼んだ搬送はメモリーにだけ持ちます。知らせの予約はワークの管理が持ち、これも DB に残しません。再起動したら、知らせはまだ使っていないに戻り、選び直して頼み直します。

## システム構成

```mermaid
flowchart LR
    Api["FlowHub.Api<br/>（組み立て、判断の理由のログ、<br/>待っているわけの知らせ）"]

    subgraph planning["FlowHub.WorkPlanning"]
        Contracts["FlowHub.WorkPlanning.Contracts<br/>WorkTransports、WorkTransportRequested、<br/>WorkTransportWaiting"]
        Service["Application<br/>WorkPlanningService、Subscriptions"]
        Domain["Domain<br/>WorkTripPlanner"]
    end

    Works["FlowHub.Works.Contracts<br/>IWorkLedger、IWorkSettings<br/>（ワーク、知らせ、予約、キャリアの種類）"]
    Equipment["FlowHub.Equipment.Contracts<br/>IEquipmentDirectory、TransferPartnerReference<br/>（受け渡しパネル、相手の参照）"]
    Dispatching["FlowHub.Dispatching.Contracts<br/>IDispatchingService<br/>（搬送を頼む、距離）"]
    BB["FlowHub.BuildingBlocks"]

    Api --> Service
    Service --> Domain
    Service --> Works
    Service --> Equipment
    Service --> Dispatching
    Service --> BB
    Works -.イベント（待っているワークか知らせが変わった）.-> Service
    Dispatching -.イベント（取りやめ、スタート）.-> Service
    Contracts -.イベント（判断の理由、待っているわけ）.-> Api
```

- 搬送の要求は、運ぶものに依存しない汎用の形（要求元 `works`、運ぶものの参照はワークの ID、優先度、必要時刻）で配車に渡します。
- 受け渡しの相手の参照（`device:…`、`loader:…`）の書き方は、Equipment の `TransferPartnerReference` にだけあります。

## ユースケース

```mermaid
flowchart LR
    Events["ワークの管理・配車（イベント）"]

    subgraph planning["FlowHub.WorkPlanning"]
        U1(["選び直す<br/>（知らせ、加工が終わった、指定、優先度、<br/>予約を解いた、スタートした）"])
        U2(["運ぶ先と運ぶワークを選ぶ<br/>（ワークの順に、一番近い受け入れできる運ぶ先）"])
        U3(["知らせを予約してから、搬送を頼む"])
        U4(["頼めなかったら、予約を戻す"])
        U5(["割り当て前に取りやめたら、予約を解く"])
        U6(["頼めずに待っているわけを、<br/>待ち始めたときに1回知らせる"])
        U7(["判断の理由を公開する"])
    end

    Events --> U1
    U1 -.include.-> U2
    U2 -.include.-> U3
    U3 -.extend.-> U4
    U1 -.extend.-> U6
    Events --> U5
    U3 -.include.-> U7
```

- 「受け入れできる」の知らせ1回で、ワークを1個運びます。停止中は選びません。
- 知らせるわけは、キャリアの種類を決めていない、行ける運ぶ先がない、いる場所か運ぶ先が登録にない、の3つです。受け入れできる運ぶ先がないだけの待ちは、知らせません。

## ドメインモデル

```mermaid
classDiagram
    class WorkTripPlanner {
        <<判断：運ぶ先と運ぶワーク>>
    }
    class WaitingWork {
        WorkId ワーク
        WorkPriority 優先度
        DateTimeOffset 待ち始めた時刻
        DateTimeOffset 入庫した時刻
        WorkAcceptor[] 運ぶ先の候補
    }
    class DestinationPull {
        WorkAcceptor 運ぶ先
        DateTimeOffset 知らせた時刻
    }
    class PlannedWorkTrip {
        WorkId ワーク
        WorkAcceptor 運ぶ先
        TransportPriority 優先度
        DateTimeOffset 必要時刻
        int 距離
        DateTimeOffset 運ぶ先が知らせた時刻
    }
    class UnplannedWork {
        WorkId ワーク
        WorkNotPlannedReason わけ
    }
    class WorkNotPlannedReason {
        <<enumeration>>
        NoDestinationAccepting
        DestinationsUnreachable
    }

    WorkTripPlanner ..> WaitingWork
    WorkTripPlanner ..> DestinationPull
    WorkTripPlanner ..> PlannedWorkTrip : 返す
    WorkTripPlanner ..> UnplannedWork : 返す
    UnplannedWork --> WorkNotPlannedReason
```

## オブジェクト

ローダー LD0001 に入庫したワーク W-1（レシピ R1、優先度 2）を、受け入れできると知らせた FR0001 へ運ぶ搬送 #3 を頼んだ瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class w1["W-1 : WaitingWork"] {
        優先度 = Rank(2)
        待ち始めた時刻 = 09:00
        運ぶ先の候補 = FR0001
    }
    class pull["FR0001 : DestinationPull"] {
        知らせた時刻 = 09:05
    }
    class trip["#3 : PlannedWorkTrip"] {
        運ぶ先 = FR0001
        優先度 = Rank(2)
        必要時刻 = 09:00
        距離 = 3200 mm
    }
    class reservation["予約 : WorkReservation"] {
        ワーク = W-1
        相手 = FR0001
    }

    w1 ..> trip : もとにして
    pull ..> trip
    trip ..> reservation : 頼む前に取る
```
