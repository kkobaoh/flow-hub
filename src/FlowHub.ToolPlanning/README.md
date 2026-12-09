# 消耗品の搬送計画（FlowHub.ToolPlanning）

消耗品の搬送を、いつ・何を・どこからどこへ頼むかを決めます。優先度と必要時刻の計算、消耗品の種類でまとめること（1往復）、届ける元のステーションの選び方、返す先、積んだまま止まった AGV のものの行き先、プレートを頼む先と届け先、頼んだ搬送の中身（画面の搬送の一覧のため）を受け持ちます。2026-12-06 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.ToolPlanning`、公開の型 `FlowHub.ToolPlanning.Contracts`
- DB：持ちません。頼んだ搬送の中身はメモリーにだけ持ち、再起動したら判断し直して頼み直します。

## システム構成

```mermaid
flowchart LR
    Api["FlowHub.Api<br/>（出庫・手入力・指名の操作、<br/>画面の搬送の一覧）"]

    subgraph planning["FlowHub.ToolPlanning"]
        Contracts["FlowHub.ToolPlanning.Contracts<br/>TransportDescription、TransportPurpose、<br/>TransportMethod、PlanningDecided"]
        Service["Application<br/>ToolPlanningService、Subscriptions"]
        Domain["Domain<br/>TripPlanner、StationChooser、TripBook、<br/>PlanningRules（NeedClock、TransportPriorities、CarriedPlanner など）"]
    end

    Consumables["FlowHub.Consumables.Contracts<br/>IConsumablesPlanning<br/>（不足と回収、在庫、予約、出す ID）"]
    Dispatching["FlowHub.Dispatching.Contracts<br/>IDispatchingService<br/>（搬送を頼む・取りやめる、距離）"]
    Map["FlowHub.Map.Contracts"]
    BB["FlowHub.BuildingBlocks"]

    Api --> Service
    Service --> Domain
    Service --> Consumables
    Service --> Dispatching
    Service --> Map
    Service --> BB
    Consumables -.イベント（在庫が変わった）.-> Service
    Dispatching -.イベント（完了、取りやめ、スタート）.-> Service
    Contracts -.イベント（判断の理由）.-> Api
```

- 搬送の要求は、運ぶものに依存しない汎用の形（要求元 `consumables`、運ぶものの参照、優先度、必要時刻）で配車に渡します。配車は運ぶものを知りません。
- ワークの搬送は、同じ立場の `FlowHub.WorkPlanning` が受け持ちます（[work-planning.md](../FlowHub.WorkPlanning/README.md)）。

## ユースケース

```mermaid
flowchart LR
    Events["消耗品の管理・配車（イベント）"]
    Operator["運用・保守（画面）"]
    Screen["画面の搬送の一覧"]

    subgraph planning["FlowHub.ToolPlanning"]
        U1(["判断をやり直す<br/>（在庫が変わった、搬送が終わった、スタートした）"])
        U2(["不足を届ける搬送を頼む<br/>（届ける元を選び、1往復にまとめ、<br/>ステーションに出す ID を頼んでから）"])
        U3(["回収する搬送を頼む（返す先を選ぶ）"])
        U4(["積んだまま止まった AGV のものを<br/>要る装置へ届ける・ステーションへ返す"])
        U5(["プレートを頼む・届ける・回収する"])
        U6(["要らなくなった搬送を取りやめる"])
        U7(["補充を頼む（足りないとき）"])
        U8(["出庫・手入力・指名の前に、<br/>割り当て前の搬送を取りやめて出し直す"])
        U9(["頼んだ搬送の中身を答える"])
        U10(["判断の理由を公開する"])
    end

    Events --> U1
    U1 -.include.-> U2
    U1 -.include.-> U3
    U1 -.include.-> U4
    U1 -.include.-> U5
    U1 -.include.-> U6
    U1 -.extend.-> U7
    Operator --> U8
    Screen --> U9
    U2 -.include.-> U10
```

- 順番は、搬送の優先度（装置ごとの優先度。異常の復旧と取りやめの後始末は一番先）、次に必要時刻で決めます（基本の原則6）。
- ステーションが ID を返した届ける要求は、判断のやり直しで出し直しません（同じ不足でステーションへ何度も頼まないため。基本の原則3）。

## ドメインモデル

```mermaid
classDiagram
    class TripBook {
        <<頼んだ搬送の記録>>
    }
    class Trip {
        TripKind 届ける／回収する
        DeviceSerialNumber 装置
        StationSerialNumber ステーション
        CarrierLoad 運び方と1往復の個数
        ConsumableId[] 運ぶもの
        TransportPriority 優先度
        DateTimeOffset 必要時刻
        TransportMethod 方式
        string 選んだわけ
    }
    class CarriedTrip {
        <<積んだまま止まった AGV のもの>>
        CarriedDestination 届ける／返す
    }
    class PlateRecoveryTrip {
        <<装置の置き場所のプレートを回収する>>
    }
    class Shortage {
        DeviceSerialNumber 装置
        VarietyId 品種
        int 個数
        優先度と必要時刻
    }
    class Recovery {
        DeviceSerialNumber 装置
        DeviceRecovery 回収するもの
        StationSerialNumber 返す先
    }
    class TripPlanner {
        <<判断：往復のまとめ方と在庫の割り振り>>
    }
    class StationChooser {
        <<判断：届ける元（近い順／古いものから）と返す先>>
    }
    class NeedClock {
        <<不足と回収を見つけた時刻（必要時刻）>>
    }
    class TransportDescription {
        TransportPurpose 目的
        TransportMethod 方式
        CargoCount[] 品種ごとの数
        TransportPlate プレート
    }
    class TransportMethod {
        <<enumeration>>
        Kanban
        OneTimeKanban
        AbnormalRecovery
    }

    TripBook "1" *-- "*" Trip : 搬送の番号ごと
    TripBook "1" *-- "*" CarriedTrip
    TripBook "1" *-- "*" PlateRecoveryTrip
    TripPlanner ..> Shortage
    TripPlanner ..> Recovery
    TripPlanner ..> StationChooser
    TripPlanner ..> Trip : 返す
    NeedClock ..> Shortage : 必要時刻
    Trip ..> TransportDescription : 画面へ
    TransportDescription --> TransportMethod
```

## オブジェクト

AA0001 で DR-5 が1個足りないと判断して、ST0001 から届ける搬送 #12 を頼んだ瞬間です（値は例）。

```mermaid
classDiagram
    direction LR

    class s1["AA0001 の不足 : Shortage"] {
        品種 = DR-5
        個数 = 1
        優先度 = Ranked(1)
        必要時刻 = 10:02
    }
    class trip["#12 : Trip"] {
        届ける
        装置 = AA0001
        ステーション = ST0001
        運ぶもの = T-0101
        方式 = Kanban
        選んだわけ = 近い順、ST0001 は 3.2m
    }
    class load["運び方 : CarrierLoad"] {
        キャリア = tool-carrier
        1往復 = 4個まで
    }
    class book["記録 : TripBook"]
    class desc["#12 の中身 : TransportDescription"] {
        目的 = Delivery
        方式 = Kanban
        DR-5 = 1個
    }

    s1 ..> trip : もとにして
    trip --> load
    book *-- trip
    trip ..> desc
```
