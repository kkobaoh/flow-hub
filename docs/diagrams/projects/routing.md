# ルーティング（FlowHub.Routing）

1台の AGV の経路探索と、移動コスト（所要時間）の計算だけを受け持ちます。状態を持たない計算で、ほかのコンテキストにも BuildingBlocks にも依存しません。2026-12-06 時点のコードから描いています。

- プロジェクト：本体 `FlowHub.Routing`、公開の型 `FlowHub.Routing.Contracts`
- DB：持ちません。

## システム構成

```mermaid
flowchart LR
    subgraph callers["使う側"]
        Traffic["FlowHub.Traffic<br/>（区間の組み立て、移動コストの見積もり）"]
        TrafficC["FlowHub.Traffic.Contracts<br/>（Pose、MotionProfile を公開の型に使う）"]
        Dispatching["FlowHub.Dispatching<br/>（AGV の姿勢 Pose を使う）"]
        Api["FlowHub.Api<br/>（RoutePlanner を作って渡す）"]
    end

    subgraph routing["FlowHub.Routing"]
        Contracts["FlowHub.Routing.Contracts<br/>IRoutePlanner、RouteGraph、RouteRequest、RouteResult、<br/>Pose、MotionProfile"]
        Planner["RoutePlanner<br/>（姿勢を状態にした最小コストの探索）"]
    end

    Traffic -->|"IRoutePlanner.Plan"| Contracts
    TrafficC --> Contracts
    Dispatching --> Contracts
    Api --> Planner
    Planner -.実装.-> Contracts
```

- マップは引数で受け取ります。マップのスナップショットからルーティング専用のグラフ（`RouteGraph`）に変えるのは、呼び出す側（交通整理の `RouteGraphFactory`）です。
- 「避けるパネル」は入力に含めません。避けたいパネルは、呼び出す側がグラフから取り除いてから渡します。安全は、交通整理の予約で守ります（ルーティングは効率にだけ関わる）。
- 既存システムのルート計算に差し替えられるように、`IRoutePlanner` の形で受け渡します。

## ユースケース

```mermaid
flowchart LR
    TrafficA["交通整理"]

    subgraph routing["FlowHub.Routing"]
        U1(["今の姿勢から行き先までの経路を求める<br/>（着いたときの向きの指定つき）"])
        U2(["経路の移動コスト（所要時間）を求める"])
        U3(["経路が見つからないわけを返す<br/>（知らないノード、経路がない）"])
    end

    TrafficA --> U1
    U1 -.include.-> U2
    U1 -.extend.-> U3
```

- 移動コスト ＝ 前進の距離 ÷ 前進速度 ＋ 後退の距離 ÷ 後退速度 ＋ 回転の角度（近い回り）÷ 回転速度。
- 移動コストが同じなら、回転の少ないほう、それも同じなら後退の少ないほうを選びます。

## ドメインモデル

```mermaid
classDiagram
    class IRoutePlanner {
        <<interface>>
        Plan(RouteRequest) RouteResult
    }
    class RoutePlanner
    class RouteRequest {
        RouteGraph Graph
        Pose Start
        string GoalNodeId
        GoalHeading GoalHeading
        MotionProfile Motion
    }
    class RouteGraph {
        <<マップから変えた、ルーティング専用のグラフ>>
    }
    class RouteNode {
        string Id
        bool CanRotate
        bool ForwardEntryOnly
        bool BackwardExitOnly
    }
    class RouteEdge {
        string From
        string To
        int DistanceMm
        int Heading
        bool OneWay
    }
    class Pose {
        string NodeId
        int Heading
    }
    class MotionProfile {
        double 前進の速さ mm/秒
        double 後退の速さ mm/秒
        double 回転の速さ 度/秒
    }
    class GoalHeading {
        <<AnyGoalHeading か ExactGoalHeading>>
    }
    class RouteResult {
        bool Found
        TimeSpan Cost
        RouteFailure Failure
    }
    class RouteStep {
        <<MoveStep か RotateStep>>
        Pose After
    }
    class MoveStep {
        MoveDirection 前進／後退
        string From
        string To
        int DistanceMm
    }
    class RotateStep {
        string NodeId
        int ToHeading
    }

    RoutePlanner ..|> IRoutePlanner
    IRoutePlanner ..> RouteRequest
    IRoutePlanner ..> RouteResult
    RouteRequest --> RouteGraph
    RouteRequest --> Pose : Start
    RouteRequest --> GoalHeading
    RouteRequest --> MotionProfile
    RouteGraph "1" *-- "*" RouteNode
    RouteGraph "1" *-- "*" RouteEdge
    RouteResult "1" *-- "*" RouteStep
    RouteStep <|-- MoveStep
    RouteStep <|-- RotateStep
```

## オブジェクト

AGV が P1 で東（90度）を向いていて、D1 へ行く経路を求めたときです（値は例。800mm 進むのに 1.6秒、90度回るのに 1秒）。

```mermaid
classDiagram
    direction LR

    class req["頼み : RouteRequest"] {
        GoalNodeId = D1
    }
    class start["今の姿勢 : Pose"] {
        NodeId = P1
        Heading = 90
    }
    class goal["着いたときの向き : AnyGoalHeading"]
    class motion["速さ : MotionProfile"] {
        前進 = 500
        後退 = 250
        回転 = 90
    }
    class result["結果 : RouteResult"] {
        Found = true
        Cost = 4.2秒
        Failure = None
    }
    class s1["1 : MoveStep"] {
        前進 P1 → P2（800mm）
    }
    class s2["2 : RotateStep"] {
        P2 で 180度へ
    }
    class s3["3 : MoveStep"] {
        前進 P2 → D1（800mm）
    }

    req --> start
    req --> goal
    req --> motion
    result *-- s1
    result *-- s2
    result *-- s3
```
